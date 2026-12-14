using System.Security.Cryptography;
using System.Text.Json;
using LetsLearn.API.Hubs;
using LetsLearn.Core.Entities;
using LetsLearn.Infrastructure.Data;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LetsLearn.API.Services;

public sealed record BattleCreateRequest(string CourseId, int QuestionCount = 10, int SecondsPerQuestion = 30, string Difficulty = "mixed", IReadOnlyList<Guid>? QuestionIds = null);
public sealed record BattleChoiceDto(Guid Id, string Text);
public sealed record BattleQuestionDto(int Index, string Text, IReadOnlyList<BattleChoiceDto> Choices);
public sealed record BattleReviewDto(int QuestionIndex, string Question, string Difficulty, string? YourAnswer, string CorrectAnswer,
    bool? IsCorrect, string? Explanation);
public sealed record BattlePlayerDto(Guid UserId, string Username, string? Avatar, int Score, int AnsweredCount, int Streak, bool RocketUsed, bool IsHost);
public sealed record BattleAnswerRequest(int QuestionIndex, Guid? ChoiceId, bool UseRocket = false);
public sealed record BattleAdvanceRequest(int ExpectedQuestionIndex);
public sealed record BattleAnswerDto(int QuestionIndex, Guid? ChoiceId, bool Correct, int Points, int Score);
public sealed record BattleResultDto(Guid UserId, string Username, string? Avatar, int Score, int CorrectCount, long TotalAnswerMilliseconds, int Rank);
public sealed record BattlePlayerReviewDto(Guid UserId, string Username, IReadOnlyList<BattleReviewDto> Answers);
public sealed record LeaderboardRowDto(Guid UserId, string Username, string? Avatar, long Points, int Rank);
public sealed record BattleStateDto(Guid Id, Guid HostId, string JoinCode, string Status, int QuestionCount, int DurationSeconds,
    string Difficulty, DateTime CreatedAt, DateTime? StartedAt, DateTime? CompletedAt, DateTime ServerNow, int CurrentQuestionIndex,
    DateTime? Deadline, bool Finished, int AnswersThisQuestion, bool AnsweredCurrentQuestion, Guid? MyAnswerChoiceId,
    IReadOnlyList<BattleQuestionDto> Questions,
    IReadOnlyList<BattlePlayerDto> Players, IReadOnlyList<BattleResultDto>? Results,
    IReadOnlyList<BattleReviewDto>? Review, Guid? RematchBattleId, IReadOnlyList<BattlePlayerReviewDto>? PlayerReviews);

public sealed class QuizBattleService(LetsLearnContext db, IHubContext<QuizBattleHub> hub,
    TimeProvider clock, ILogger<QuizBattleService> logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    // The existing column stores each question's timer for migration compatibility.
    private static string Room(Guid id) => $"quiz-battle:{id:N}";

    public async Task<BattleStateDto> CreateAsync(Guid userId, BattleCreateRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.CourseId)) throw new ArgumentException("CourseId is required.");
        if (request.SecondsPerQuestion is < 5 or > 300) throw new ArgumentException("SecondsPerQuestion must be between 5 and 300.");
        if (request.QuestionIds is not { Count: > 0 } && request.QuestionCount is < 1 or > 100)
            throw new ArgumentException("Choose between 1 and 100 questions.");
        var difficulty = NormalizeBattleDifficulty(request.Difficulty);
        await EnsureCourseOwnerAsync(request.CourseId, userId, ct);
        var questions = await db.Questions.AsNoTracking().Include(q => q.Choices)
            .Where(q => q.CourseId == request.CourseId && q.DeletedAt == null && !q.Multiple).ToListAsync(ct);
        var usable = questions.Where(q => IsBattleReady(q.Status)
            && (q.Type?.Trim().ToLowerInvariant() is "choice" or "choices answer" or "multiple choice")
            && !string.IsNullOrWhiteSpace(q.QuestionText ?? q.QuestionName)
            && q.Choices.Count >= 2 && q.Choices.All(c => !string.IsNullOrWhiteSpace(c.Text))
            && q.Choices.Count(c => c.GradePercent == 100) == 1 && q.Choices.Count(c => c.GradePercent > 0) == 1).ToList();
        var usableById = usable.ToDictionary(q => q.Id);
        var selectedQuestions = request.QuestionIds is { Count: > 0 }
            ? request.QuestionIds.Distinct().Where(usableById.ContainsKey).Select(id => usableById[id]).ToList()
            : SelectQuestions(usable, request.QuestionCount, difficulty);
        var questionCount = request.QuestionIds is { Count: > 0 } ? request.QuestionIds.Distinct().Count() : request.QuestionCount;
        if (questionCount is < 1 or > 100) throw new ArgumentException("Choose between 1 and 100 questions.");
        if (selectedQuestions.Count != questionCount)
        {
            var available = difficulty == "mixed" ? usable.Count : usable.Count(q => NormalizeQuestionDifficulty(q.Difficulty) == difficulty);
            throw new InvalidOperationException(difficulty == "mixed"
                ? $"This course has {available} usable single-answer questions across all difficulties; {questionCount} are required."
                : $"This course has {available} usable {difficulty} single-answer questions; {questionCount} are required.");
        }
        var snapshots = selectedQuestions
            .Select(q => new QuestionSnapshot(q.QuestionText ?? q.QuestionName!, q.Choices
                .Select(c => new ChoiceSnapshot(c.Id, c.Text!, c.GradePercent == 100, c.Feedback)).ToList(),
                q.FeedbackOfTrue, q.FeedbackOfFalse, NormalizeQuestionDifficulty(q.Difficulty))).ToList();
        var battle = new QuizBattle
        {
            Id = Guid.NewGuid(), HostId = userId, CourseId = request.CourseId,
            Difficulty = difficulty,
            QuestionCount = questionCount, SecondsPerQuestion = request.SecondsPerQuestion,
            QuestionsJson = JsonSerializer.Serialize(snapshots, JsonOptions), CreatedAt = Now,
            Participants = new List<QuizBattleParticipant>()
        };
        db.QuizBattles.Add(battle);
        for (var attempt = 0; attempt < 5; attempt++)
        {
            battle.JoinCode = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
            try { await db.SaveChangesAsync(ct); return await GetAsync(battle.Id, userId, ct); }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_QuizBattles_JoinCode" })
            { /* The unique index reserves the code, including concurrent creates. Retry with a new code. */ }
        }
        throw new InvalidOperationException("Could not reserve a battle code; try again.");
    }

    public async Task<BattleStateDto> JoinAsync(Guid userId, string code, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Trim().Length != 6 || !code.Trim().All(char.IsAsciiDigit))
            throw new ArgumentException("Enter a six-digit battle code.");
        var id = await db.QuizBattles.Where(b => b.JoinCode == code.Trim()).Select(b => (Guid?)b.Id).SingleOrDefaultAsync(ct)
            ?? throw new KeyNotFoundException("Battle code not found.");
        await WithBattleLockAsync(id, async battle =>
        {
            if (battle.Participants.Any(p => p.UserId == userId)) return true;
            if (battle.Status == "completed") throw new InvalidOperationException("This battle has ended.");
            if (battle.Status == "active") throw new InvalidOperationException("This battle has already started.");
            await EnsureCourseAccessAsync(battle.CourseId, userId, ct);
            // Explicitly mark the new participant Added. Discovering a preassigned generated
            // GUID through an existing battle's navigation can mark it Modified instead.
            db.QuizBattleParticipants.Add(new QuizBattleParticipant
            {
                Id = Guid.NewGuid(), BattleId = id, UserId = userId, JoinedAt = Now
            });
            return true;
        }, ct);
        await PublishAsync(id, "PlayerJoined");
        return await GetAsync(id, userId, ct);
    }

    public async Task<BattleStateDto> StartAsync(Guid battleId, Guid userId, CancellationToken ct)
    {
        await WithBattleLockAsync(battleId, battle =>
        {
            if (battle.HostId != userId) throw new UnauthorizedAccessException("Only the host can start the battle.");
            // Retrying a successful start must never reset the clock.
            if (battle.Status != "waiting") return Task.FromResult(false);
            if (battle.Participants.Count < 1) throw new InvalidOperationException("At least one player must join before the battle starts.");
            battle.Status = "active";
            battle.StartedAt = Now.AddSeconds(3);
            battle.CurrentQuestionIndex = 0;
            battle.QuestionStartedAt = battle.StartedAt;
            return Task.FromResult(true);
        }, ct);
        await PublishAsync(battleId, "BattleStarted");
        return await GetAsync(battleId, userId, ct);
    }

    public async Task<BattleStateDto> AdvanceAsync(Guid battleId, Guid userId, int expectedQuestionIndex, CancellationToken ct)
    {
        var advanced = await WithBattleLockAsync(battleId, async battle =>
        {
            if (battle.HostId != userId) throw new UnauthorizedAccessException("Only the host can advance questions.");
            // A repeated or delayed click applies only to the question the teacher saw.
            // Once another request advances it, the same request becomes a no-op.
            if (battle.Status != "active" || battle.CurrentQuestionIndex != expectedQuestionIndex) return false;
            if (!battle.QuestionStartedAt.HasValue || Now < battle.QuestionStartedAt.Value) throw new InvalidOperationException("The question has not started yet.");
            await ResetMissedStreaksAsync(battle, ct);
            AdvanceQuestion(battle, Now);
            return true;
        }, ct);
        var state = await GetAsync(battleId, userId, ct);
        if (advanced) await PublishAsync(battleId, state.Status == "completed" ? "BattleCompleted" : "BattleQuestionChanged");
        return state;
    }

    public async Task<BattleStateDto> EndEarlyAsync(Guid battleId, Guid userId, CancellationToken ct)
    {
        await WithBattleLockAsync(battleId, battle =>
        {
            if (battle.HostId != userId) throw new UnauthorizedAccessException("Only the host can end the battle early.");
            if (battle.Status == "completed") return Task.FromResult(false);
            if (battle.Status != "active") throw new InvalidOperationException("Start the battle before ending it.");
            battle.Status = "completed";
            battle.CompletedAt = Now;
            return Task.FromResult(true);
        }, ct);
        await PublishAsync(battleId, "BattleCompleted");
        return await GetAsync(battleId, userId, ct);
    }

    public async Task<BattleStateDto> RematchAsync(Guid battleId, Guid userId, CancellationToken ct)
    {
        Guid rematchId = Guid.Empty;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                rematchId = await WithBattleLockAsync(battleId, async source =>
                {
                    if (source.HostId != userId) throw new UnauthorizedAccessException("Only the host can start a rematch.");
                    if (source.Status != "completed") throw new InvalidOperationException("A rematch is available after the battle ends.");

                    var existingId = await db.QuizBattles.AsNoTracking()
                        .Where(b => b.RematchOfBattleId == battleId)
                        .Select(b => (Guid?)b.Id).SingleOrDefaultAsync(ct);
                    if (existingId.HasValue) return existingId.Value;

                    var rematch = new QuizBattle
                    {
                        Id = Guid.NewGuid(),
                        JoinCode = await NewJoinCodeAsync(ct),
                        HostId = source.HostId,
                        CourseId = source.CourseId,
                        Difficulty = source.Difficulty,
                        Status = "waiting",
                        QuestionCount = source.QuestionCount,
                        SecondsPerQuestion = source.SecondsPerQuestion,
                        QuestionsJson = source.QuestionsJson,
                        RematchOfBattleId = source.Id,
                        CreatedAt = Now,
                        Participants = source.Participants.Select(p => new QuizBattleParticipant
                        {
                            Id = Guid.NewGuid(), UserId = p.UserId, JoinedAt = Now
                        }).ToList()
                    };
                    db.QuizBattles.Add(rematch);
                    return rematch.Id;
                }, ct);
                break;
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException
                { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_QuizBattles_JoinCode" })
            {
                // Join codes are prechecked, but concurrent rematches can still reserve one
                // between the check and insert. Retry the whole transaction with a fresh code.
                if (attempt == 4) throw new InvalidOperationException("Could not reserve a battle code; try again.", ex);
            }
        }

        await PublishAsync(battleId, "RematchCreated");
        return await GetAsync(rematchId, userId, ct);
    }

    public async Task<object> LeaveAsync(Guid battleId, Guid userId, CancellationToken ct)
    {
        var closed = await WithBattleLockAsync(battleId, battle =>
        {
            if (battle.Status != "waiting") throw new InvalidOperationException("Players cannot leave after a battle has started.");
            if (battle.HostId == userId) db.QuizBattles.Remove(battle);
            else db.QuizBattleParticipants.Remove(RequireParticipant(battle, userId));
            return Task.FromResult(battle.HostId == userId);
        }, ct);
        await PublishAsync(battleId, closed ? "RoomClosed" : "PlayerLeft");
        return new { closed };
    }

    public async Task<BattleStateDto> GetAsync(Guid battleId, Guid userId, CancellationToken ct)
    {
        // Room reads are frequent during a battle. Avoid taking FOR UPDATE for every
        // poll; only contend for the row when a timer actually needs to advance.
        var preflight = await db.QuizBattles.AsNoTracking().Where(b => b.Id == battleId)
            .Select(b => new { b.HostId, b.Status, b.QuestionStartedAt, b.SecondsPerQuestion }).SingleOrDefaultAsync(ct)
            ?? throw new KeyNotFoundException("Battle not found.");
        if (preflight.HostId != userId
            && !await db.QuizBattleParticipants.AsNoTracking().AnyAsync(p => p.BattleId == battleId && p.UserId == userId, ct))
            throw new UnauthorizedAccessException("You are not in this battle.");
        var advanced = false;
        if (preflight.Status == "active" && preflight.QuestionStartedAt.HasValue
            && Now >= preflight.QuestionStartedAt.Value.AddSeconds(preflight.SecondsPerQuestion))
        {
            advanced = await WithBattleLockAsync(battleId, battle =>
                CompleteIfReadyAsync(battle, Now, ct), ct);
        }

        var battleState = await db.QuizBattles.AsNoTracking().Include(b => b.Participants)
            .SingleOrDefaultAsync(b => b.Id == battleId, ct) ?? throw new KeyNotFoundException("Battle not found.");
        if (battleState.HostId != userId && !battleState.Participants.Any(p => p.UserId == userId))
            throw new UnauthorizedAccessException("You are not in this battle.");
        var now = Now;
        var users = await UsersAsync(battleState, ct);
        var finished = battleState.Status == "completed";
        var index = battleState.Status == "active" && now >= battleState.StartedAt!.Value
            && battleState.CurrentQuestionIndex < battleState.QuestionCount ? battleState.CurrentQuestionIndex : -1;
        var answerCounts = await db.QuizBattleAnswers.AsNoTracking().Where(a => a.BattleId == battleId)
            .GroupBy(a => a.UserId).Select(g => new { UserId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.UserId, g => g.Count, ct);
        var answersThisQuestion = await db.QuizBattleAnswers.AsNoTracking()
            .CountAsync(a => a.BattleId == battleId && a.QuestionIndex == battleState.CurrentQuestionIndex, ct);
        var currentAnswer = index >= 0
            ? await db.QuizBattleAnswers.AsNoTracking().SingleOrDefaultAsync(a => a.BattleId == battleId
                && a.UserId == userId && a.QuestionIndex == index, ct)
            : null;
        // Hosts can review live submissions; learners receive their own review only at the end.
        var answers = battleState.HostId == userId || finished
            ? await db.QuizBattleAnswers.AsNoTracking().Where(a => a.BattleId == battleId).ToListAsync(ct)
            : new List<QuizBattleAnswer>();
        var myAnswers = finished && battleState.HostId != userId
            ? answers.Where(a => a.UserId == userId).OrderBy(a => a.QuestionIndex).ToList()
            : new List<QuizBattleAnswer>();
        IReadOnlyList<BattleQuestionDto> questions = Array.Empty<BattleQuestionDto>();
        if (index >= 0)
        {
            var question = Snapshots(battleState)[index];
            questions = new[] { new BattleQuestionDto(index, question.Text, question.Choices.Select(c => new BattleChoiceDto(c.Id, c.Text)).ToList()) };
        }
        var players = battleState.Participants.OrderByDescending(p => p.Score).ThenBy(p => p.JoinedAt).ThenBy(p => p.UserId).Select(p =>
            new BattlePlayerDto(p.UserId, users[p.UserId].Username, users[p.UserId].Avatar, p.Score,
                answerCounts.GetValueOrDefault(p.UserId), p.Streak, p.RocketUsed, false)).ToList();
        var review = finished && battleState.HostId != userId ? BuildReview(battleState, myAnswers) : null;
        var playerReviews = battleState.HostId == userId
            ? battleState.Participants.Select(participant => new BattlePlayerReviewDto(participant.UserId,
                users[participant.UserId].Username,
                BuildPlayerReview(battleState, answers.Where(a => a.UserId == participant.UserId).ToList(), finished)))
                .OrderBy(row => users[row.UserId].Username, StringComparer.OrdinalIgnoreCase).ToList()
            : null;
        var rematchBattleId = finished
            ? await db.QuizBattles.AsNoTracking().Where(b => b.RematchOfBattleId == battleState.Id)
                .Select(b => (Guid?)b.Id).SingleOrDefaultAsync(ct)
            : null;
        var state = new BattleStateDto(battleState.Id, battleState.HostId, battleState.JoinCode, battleState.Status,
            battleState.QuestionCount, battleState.SecondsPerQuestion, battleState.Difficulty, battleState.CreatedAt,
            battleState.StartedAt, battleState.CompletedAt, now, index,
            battleState.Status == "active" && battleState.QuestionStartedAt.HasValue
                ? battleState.QuestionStartedAt.Value.AddSeconds(battleState.SecondsPerQuestion) : null,
            finished, answersThisQuestion, currentAnswer != null, currentAnswer?.ChoiceId, questions, players,
            finished ? RankResults(battleState, users, answers) : null, review, rematchBattleId, playerReviews);
        if (advanced) await PublishAsync(battleId, state.Status == "completed" ? "BattleCompleted" : "BattleQuestionChanged");
        return state;
    }

    public async Task<BattleAnswerDto> AnswerAsync(Guid battleId, Guid userId, BattleAnswerRequest request, CancellationToken ct)
    {
        var receipt = await WithAnswerLockAsync(battleId, userId, async (battle, participant) =>
        {
            var previous = await db.QuizBattleAnswers.SingleOrDefaultAsync(a => a.BattleId == battleId
                && a.UserId == userId && a.QuestionIndex == request.QuestionIndex, ct);
            if (previous != null)
            {
                if (previous.ChoiceId != request.ChoiceId) throw new InvalidOperationException("Your answer is already locked.");
                return Receipt(battle, previous, participant.Score);
            }
            var now = Now;
            if (battle.Status != "active" || !battle.StartedAt.HasValue || now < battle.StartedAt.Value)
                throw new InvalidOperationException("Battle is not active yet.");
            var index = battle.CurrentQuestionIndex;
            if (index >= battle.QuestionCount) throw new InvalidOperationException("You have completed all questions.");
            if (request.QuestionIndex != index) throw new InvalidOperationException("That question is not currently active.");
            if (!battle.QuestionStartedAt.HasValue || now >= battle.QuestionStartedAt.Value.AddSeconds(battle.SecondsPerQuestion)) throw new InvalidOperationException("Time for this question has ended.");
            if (request.UseRocket && participant.RocketUsed) throw new InvalidOperationException("Your rocket boost has already been used.");
            if (await db.QuizBattleAnswers.AnyAsync(a => a.BattleId == battleId && a.UserId == userId && a.QuestionIndex == index, ct))
                throw new InvalidOperationException("Your answer is already locked.");
            var elapsedMs = (long)(now - battle.QuestionStartedAt.Value).TotalMilliseconds;
            var choice = Snapshots(battle)[index].Choices.FirstOrDefault(c => c.Id == request.ChoiceId)
                ?? throw new ArgumentException("Select a choice belonging to this question.");
            var answer = new QuizBattleAnswer
            {
                Id = Guid.NewGuid(), BattleId = battleId, UserId = userId, QuestionIndex = index,
                ChoiceId = choice.Id, IsCorrect = choice.IsCorrect,
                AnswerMilliseconds = elapsedMs, SubmittedAt = now
            };
            db.QuizBattleAnswers.Add(answer);
            participant.Streak = answer.IsCorrect ? participant.Streak + 1 : 0;
            var points = answer.IsCorrect ? 100 + Math.Min(participant.Streak - 1, 10) * 10 + (request.UseRocket ? 50 : 0) : 0;
            if (request.UseRocket) participant.RocketUsed = true;
            answer.PointsAwarded = points;
            participant.Score += points;
            if (index + 1 == battle.QuestionCount)
                participant.TotalAnswerMilliseconds = (long)(now - battle.StartedAt.Value).TotalMilliseconds;
            return new BattleAnswerDto(index, answer.ChoiceId, answer.IsCorrect, points, participant.Score);
        }, ct);
        await PublishAsync(battleId, "AnswerReceived");
        return receipt;
    }

    // Answers from different learners share the battle row lock and lock only their own
    // participant row. Advances take FOR UPDATE, so they wait for in-flight answers while
    // submissions from the rest of the room can commit concurrently.
    private async Task<T> WithAnswerLockAsync<T>(Guid battleId, Guid userId,
        Func<QuizBattle, QuizBattleParticipant, Task<T>> action, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var battleQuery = db.Database.IsNpgsql()
            ? db.QuizBattles.FromSqlInterpolated($"SELECT * FROM \"QuizBattles\" WHERE \"Id\" = {battleId} FOR SHARE")
            : db.QuizBattles.Where(b => b.Id == battleId);
        var battle = await battleQuery.SingleOrDefaultAsync(ct) ?? throw new KeyNotFoundException("Battle not found.");
        var participantQuery = db.Database.IsNpgsql()
            ? db.QuizBattleParticipants.FromSqlInterpolated($"SELECT * FROM \"QuizBattleParticipants\" WHERE \"BattleId\" = {battleId} AND \"UserId\" = {userId} FOR UPDATE")
            : db.QuizBattleParticipants.Where(p => p.BattleId == battleId && p.UserId == userId);
        var participant = await participantQuery.SingleOrDefaultAsync(ct)
            ?? throw new UnauthorizedAccessException("You are not in this battle.");
        var result = await action(battle, participant);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return result;
    }

    public Task<IReadOnlyList<BattleResultDto>> ResultsAsync(Guid battleId, Guid userId, CancellationToken ct) =>
        WithBattleLockAsync(battleId, async battle =>
        {
            if (battle.HostId != userId) RequireParticipant(battle, userId);
            await CompleteIfReadyAsync(battle, Now, ct);
            if (battle.Status != "completed") throw new InvalidOperationException("Results are available after the battle ends.");
            return RankResults(battle, await UsersAsync(battle, ct),
                await db.QuizBattleAnswers.AsNoTracking().Where(a => a.BattleId == battleId).ToListAsync(ct));
        }, ct);

    public async Task<IReadOnlyList<LeaderboardRowDto>> LeaderboardAsync(string period, string? courseId, Guid userId, CancellationToken ct)
    {
        courseId = string.IsNullOrWhiteSpace(courseId) ? null : courseId.Trim();
        if (courseId != null) await EnsureCourseAccessAsync(courseId, userId, ct);
        var now = Now;
        var since = period?.ToLowerInvariant() switch
        {
            "week" => now.AddDays(-7), "month" => now.AddDays(-30), "all" => (DateTime?)null,
            _ => throw new ArgumentException("Period must be all, week, or month.")
        };
        // Award an activity only on its first occurrence, then apply the ranking window.
        var activityLogs = db.LearningActivityLogs.AsNoTracking()
            .Where(a => a.TopicId != null && (a.EventType == "topic_completed" || a.EventType == "quiz_submitted" || a.EventType == "assignment_submitted"));
        if (courseId != null) activityLogs = activityLogs.Where(a => a.CourseId == courseId);
        var firstActivities = activityLogs
            .GroupBy(a => new { a.UserId, a.TopicId, a.EventType })
            .Select(g => new { g.Key.UserId, g.Key.EventType, OccurredAt = g.Min(a => a.OccurredAt) })
            .Where(a => a.OccurredAt <= now);
        if (since.HasValue) firstActivities = firstActivities.Where(a => a.OccurredAt >= since.Value);
        var activities = await firstActivities.GroupBy(a => a.UserId)
            .Select(g => new { UserId = g.Key, Points = g.Sum(a => a.EventType == "quiz_submitted" ? 15L : 10L) }).ToListAsync(ct);
        var battles = from p in db.QuizBattleParticipants.AsNoTracking()
                      join b in db.QuizBattles.AsNoTracking() on p.BattleId equals b.Id
                      where b.Status == "completed" && b.CompletedAt <= now
                      select new { p.UserId, p.Score, b.CompletedAt, b.CourseId };
        if (courseId != null) battles = battles.Where(b => b.CourseId == courseId);
        if (since.HasValue) battles = battles.Where(b => b.CompletedAt >= since.Value);
        var battlePoints = await battles.GroupBy(p => p.UserId)
            .Select(g => new { UserId = g.Key, Points = g.Sum(p => (long)p.Score) }).ToListAsync(ct);
        var scores = activities.ToDictionary(a => a.UserId, a => a.Points);
        foreach (var row in battlePoints) scores[row.UserId] = scores.GetValueOrDefault(row.UserId) + row.Points;
        var top = scores.Where(s => s.Value > 0).OrderByDescending(s => s.Value).ThenBy(s => s.Key).Take(50).ToList();
        var ids = top.Select(s => s.Key).ToList();
        var users = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, ct);
        var rows = new List<LeaderboardRowDto>();
        var rank = 0;
        foreach (var item in top.Where(s => users.ContainsKey(s.Key)))
        {
            if (rows.Count == 0 || rows[^1].Points != item.Value) rank = rows.Count + 1;
            rows.Add(new(item.Key, users[item.Key].Username, users[item.Key].Avatar, item.Value, rank));
        }
        return rows;
    }

    // Finishing a battle must not depend on a browser staying open.
    public async Task CompleteDueBattlesAsync(CancellationToken ct)
    {
        var now = Now;
        var ids = await db.QuizBattles.AsNoTracking().Where(b => b.Status == "active" && b.StartedAt.HasValue
            && b.QuestionStartedAt.HasValue && b.QuestionStartedAt.Value.AddSeconds(b.SecondsPerQuestion) <= now)
            .OrderBy(b => b.StartedAt).Select(b => b.Id).Take(100).ToListAsync(ct);
        foreach (var id in ids)
        {
            try
            {
                var status = await WithBattleLockAsync(id, async b =>
                {
                    if (b.Status != "active" || !b.QuestionStartedAt.HasValue || Now < b.QuestionStartedAt.Value.AddSeconds(b.SecondsPerQuestion)) return null;
                    await ResetMissedStreaksAsync(b, ct);
                    AdvanceQuestion(b, b.QuestionStartedAt.Value.AddSeconds(b.SecondsPerQuestion));
                    return b.Status;
                }, ct);
                if (status != null) await PublishAsync(id, status == "completed" ? "BattleCompleted" : "BattleQuestionChanged");
            }
            catch (KeyNotFoundException) { /* Host/account deletion raced the scan. */ }
        }
    }

    private async Task<T> WithBattleLockAsync<T>(Guid id, Func<QuizBattle, Task<T>> action, CancellationToken ct)
    {
        // Each operation owns its unit of work. Discard old tracked state before waiting for the database lock.
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var query = db.Database.IsNpgsql()
            ? db.QuizBattles.FromSqlInterpolated($"SELECT * FROM \"QuizBattles\" WHERE \"Id\" = {id} FOR UPDATE")
            : db.QuizBattles.Where(b => b.Id == id);
        var battle = await query.SingleOrDefaultAsync(ct) ?? throw new KeyNotFoundException("Battle not found.");
        await db.Entry(battle).Collection(b => b.Participants).LoadAsync(ct);
        var result = await action(battle);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return result;
    }

    private async Task EnsureCourseAccessAsync(string courseId, Guid userId, CancellationToken ct)
    {
        var course = await db.Courses.AsNoTracking().SingleOrDefaultAsync(c => c.Id == courseId && c.IsPublished, ct)
            ?? throw new KeyNotFoundException("Published course not found.");
        if (course.CreatorId != userId && !await db.Enrollments.AnyAsync(e => e.CourseId == courseId && e.StudentId == userId, ct))
            throw new UnauthorizedAccessException("Join the course before entering this battle.");
    }

    private async Task EnsureCourseOwnerAsync(string courseId, Guid userId, CancellationToken ct)
    {
        var course = await db.Courses.AsNoTracking().SingleOrDefaultAsync(c => c.Id == courseId && c.IsPublished, ct)
            ?? throw new KeyNotFoundException("Published course not found.");
        if (course.CreatorId != userId)
            throw new UnauthorizedAccessException("Only the course teacher can create a Quiz Battle.");
    }

    private static QuizBattleParticipant RequireParticipant(QuizBattle battle, Guid userId) =>
        battle.Participants.FirstOrDefault(p => p.UserId == userId) ?? throw new UnauthorizedAccessException("You are not in this battle.");

    // Older bank rows may not have a status; the client presents those as Ready.
    private static bool IsBattleReady(string? status) => string.IsNullOrWhiteSpace(status)
        || status.Trim().ToLowerInvariant() is "ready" or "active" or "published";

    private Task<Dictionary<Guid, User>> UsersAsync(QuizBattle battle, CancellationToken ct)
    {
        var ids = battle.Participants.Select(p => p.UserId).ToList();
        return db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, ct);
    }

    private async Task<bool> CompleteIfReadyAsync(QuizBattle battle, DateTime now, CancellationToken ct)
    {
        if (battle.Status != "active" || !battle.QuestionStartedAt.HasValue || now < battle.QuestionStartedAt.Value.AddSeconds(battle.SecondsPerQuestion)) return false;
        await ResetMissedStreaksAsync(battle, ct);
        AdvanceQuestion(battle, battle.QuestionStartedAt.Value.AddSeconds(battle.SecondsPerQuestion));
        return true;
    }

    private async Task ResetMissedStreaksAsync(QuizBattle battle, CancellationToken ct)
    {
        var correctIds = await db.QuizBattleAnswers.AsNoTracking()
            .Where(a => a.BattleId == battle.Id && a.QuestionIndex == battle.CurrentQuestionIndex && a.IsCorrect)
            .Select(a => a.UserId).ToListAsync(ct);
        var correct = correctIds.ToHashSet();
        foreach (var participant in battle.Participants.Where(p => !correct.Contains(p.UserId))) participant.Streak = 0;
    }

    private static void AdvanceQuestion(QuizBattle battle, DateTime at)
    {
        if (battle.Status != "active") return;
        if (battle.CurrentQuestionIndex + 1 >= battle.QuestionCount)
        {
            battle.Status = "completed";
            battle.CompletedAt = at;
            return;
        }
        battle.CurrentQuestionIndex++;
        battle.QuestionStartedAt = at;
    }

    private static int Points(QuizBattle b, QuizBattleAnswer a) => a.PointsAwarded > 0 ? a.PointsAwarded : a.IsCorrect ? 100 : 0;
    private static BattleAnswerDto Receipt(QuizBattle b, QuizBattleAnswer a, int score) =>
        new(a.QuestionIndex, a.ChoiceId, a.IsCorrect, Points(b, a), score);

    private static IReadOnlyList<BattleResultDto> RankResults(QuizBattle battle, Dictionary<Guid, User> users, List<QuizBattleAnswer> answers)
    {
        // Equal scores are resolved by completion time measured from the common start.
        var sorted = battle.Participants.Select(p => new
        {
            Player = p,
            Correct = answers.Count(a => a.UserId == p.UserId && a.IsCorrect),
            Time = answers.Count(a => a.UserId == p.UserId) >= battle.QuestionCount
                ? p.TotalAnswerMilliseconds : (long)battle.SecondsPerQuestion * battle.QuestionCount * 1000L
        }).OrderByDescending(r => r.Player.Score).ThenBy(r => r.Time).ThenBy(r => r.Player.UserId).ToList();
        var result = new List<BattleResultDto>();
        var rank = 0;
        for (var i = 0; i < sorted.Count; i++)
        {
            var row = sorted[i];
            if (i == 0 || row.Player.Score != sorted[i - 1].Player.Score || row.Time != sorted[i - 1].Time) rank = i + 1;
            var user = users[row.Player.UserId];
            result.Add(new(row.Player.UserId, user.Username, user.Avatar, row.Player.Score, row.Correct, row.Time, rank));
        }
        return result;
    }

    private static IReadOnlyList<BattleReviewDto> BuildReview(QuizBattle battle, List<QuizBattleAnswer> myAnswers)
    {
        var snapshots = Snapshots(battle);
        return snapshots.Select((question, index) =>
        {
            var submitted = myAnswers.FirstOrDefault(a => a.QuestionIndex == index);
            var selected = submitted == null ? null : question.Choices.FirstOrDefault(c => c.Id == submitted.ChoiceId);
            var correct = question.Choices.First(c => c.IsCorrect);
            var explanation = submitted == null ? null
                : !string.IsNullOrWhiteSpace(selected?.Feedback) ? selected.Feedback
                : !string.IsNullOrWhiteSpace(correct.Feedback) ? correct.Feedback
                : submitted.IsCorrect ? question.FeedbackOfTrue : question.FeedbackOfFalse;
            return new BattleReviewDto(index, question.Text, NormalizeQuestionDifficulty(question.Difficulty), selected?.Text, correct.Text,
                submitted == null ? null : submitted.IsCorrect, explanation);
        }).ToList();
    }

    private static IReadOnlyList<BattleReviewDto> BuildPlayerReview(QuizBattle battle,
        List<QuizBattleAnswer> playerAnswers, bool finished)
    {
        var snapshots = Snapshots(battle);
        var visibleCount = finished ? battle.QuestionCount : battle.CurrentQuestionIndex + 1;
        var answersByQuestion = playerAnswers.ToDictionary(answer => answer.QuestionIndex);
        return snapshots.Select((question, index) => (question, index))
            .Where(item => item.index < visibleCount && (finished || answersByQuestion.ContainsKey(item.index)))
            .Select(item =>
            {
                answersByQuestion.TryGetValue(item.index, out var submitted);
                var selected = submitted == null ? null : item.question.Choices.FirstOrDefault(c => c.Id == submitted.ChoiceId);
                var correct = item.question.Choices.First(c => c.IsCorrect);
                var explanation = submitted == null ? null
                    : !string.IsNullOrWhiteSpace(selected?.Feedback) ? selected.Feedback
                    : !string.IsNullOrWhiteSpace(correct.Feedback) ? correct.Feedback
                    : submitted.IsCorrect ? item.question.FeedbackOfTrue : item.question.FeedbackOfFalse;
                return new BattleReviewDto(item.index, item.question.Text, NormalizeQuestionDifficulty(item.question.Difficulty),
                    selected?.Text, correct.Text, submitted?.IsCorrect, explanation);
            }).ToList();
    }

    private async Task<string> NewJoinCodeAsync(CancellationToken ct)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var code = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
            if (!await db.QuizBattles.AsNoTracking().AnyAsync(b => b.JoinCode == code, ct)) return code;
        }
        throw new InvalidOperationException("Could not reserve a battle code; try again.");
    }

    private async Task PublishAsync(Guid id, string eventName)
    {
        // A failed notification cannot roll back a committed command. Only invalidations go to groups:
        // membership can change while an old connection remains subscribed.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try { await hub.Clients.Group(Room(id)).SendAsync(eventName, new { battleId = id }, timeout.Token); }
        catch (Exception ex) { logger.LogWarning(ex, "Quiz Battle notification {Event} failed for {BattleId}; REST sync will recover", eventName, id); }
    }

    private static List<QuestionSnapshot> Snapshots(QuizBattle b) => JsonSerializer.Deserialize<List<QuestionSnapshot>>(b.QuestionsJson, JsonOptions)!;
    private static string NormalizeBattleDifficulty(string? difficulty) => difficulty?.Trim().ToLowerInvariant() switch
    {
        null or "" or "mixed" => "mixed",
        "easy" => "easy",
        "medium" => "medium",
        "hard" => "hard",
        _ => throw new ArgumentException("Difficulty must be easy, medium, hard, or mixed.")
    };
    private static string NormalizeQuestionDifficulty(string? difficulty) => difficulty?.Trim().ToLowerInvariant() switch
    {
        "easy" => "easy",
        "hard" => "hard",
        _ => "medium"
    };
    private static List<Question> SelectQuestions(List<Question> questions, int count, string difficulty)
    {
        var random = questions.OrderBy(_ => RandomNumberGenerator.GetInt32(int.MaxValue)).ToList();
        if (difficulty != "mixed") return random.Where(q => NormalizeQuestionDifficulty(q.Difficulty) == difficulty).Take(count).ToList();

        var selected = new List<Question>(count);
        var buckets = new[] { "easy", "medium", "hard" }
            .Select(level => random.Where(q => NormalizeQuestionDifficulty(q.Difficulty) == level).ToList()).ToList();
        var baseTarget = count / buckets.Count;
        var remainder = count % buckets.Count;
        for (var i = 0; i < buckets.Count; i++)
            selected.AddRange(buckets[i].Take(baseTarget + (i < remainder ? 1 : 0)));
        if (selected.Count < count)
        {
            var selectedIds = selected.Select(q => q.Id).ToHashSet();
            selected.AddRange(random.Where(q => !selectedIds.Contains(q.Id)).Take(count - selected.Count));
        }
        return selected.OrderBy(_ => RandomNumberGenerator.GetInt32(int.MaxValue)).ToList();
    }
    private sealed record QuestionSnapshot(string Text, List<ChoiceSnapshot> Choices,
        string? FeedbackOfTrue = null, string? FeedbackOfFalse = null, string? Difficulty = "medium");
    private sealed record ChoiceSnapshot(Guid Id, string Text, bool IsCorrect, string? Feedback = null);
}

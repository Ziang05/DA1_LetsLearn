using System.Text.Json;
using LetsLearn.Core.Entities;
using LetsLearn.Core.Shared;
using LetsLearn.Infrastructure.Data;
using LetsLearn.UseCases.DTOs;
using LetsLearn.UseCases.ServiceInterfaces;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace LetsLearn.API.DevData;

/// <summary>
/// Adds repeatable, clearly named demo records to a Development database.
/// The seed is additive and uses stable emails/course IDs so API restarts do not duplicate it.
/// </summary>
public static class DemoDataSeeder
{
    private const string DemoPassword = "LetsLearn123!";
    private const int StudentCount = 30;
    private const int TeacherCount = 6;

    private static readonly (string Title, string Category, string Level, string Description)[] CourseCatalog =
    [
        ("Demo · English A2 Speaking Lab", "Speaking", "A2", "Luyện phản xạ giao tiếp qua tình huống gần gũi, mẫu câu và bài nói ngắn."),
        ("Demo · Everyday English Grammar", "Grammar", "A2–B1", "Củng cố các cấu trúc nền tảng và dùng chúng trong ngữ cảnh thực tế."),
        ("Demo · Vocabulary for Real Life", "Vocabulary", "A2–B1", "Mở rộng vốn từ theo chủ đề sinh hoạt, công việc và học tập."),
        ("Demo · IELTS Speaking Foundations", "IELTS", "B1–B2", "Luyện phát triển ý, diễn đạt tự nhiên và trả lời có cấu trúc."),
        ("Demo · Listening for Daily Conversations", "Listening", "A2–B1", "Nghe hội thoại ngắn, nhận diện ý chính và luyện ghi chú."),
        ("Demo · English for Study and Work", "Communication", "B1", "Thực hành email, thảo luận nhóm và trình bày quan điểm bằng tiếng Anh.")
    ];

    private static readonly string[] SectionNames =
    [
        "Bắt đầu và làm quen",
        "Thực hành có hướng dẫn",
        "Dùng tiếng Anh trong tình huống thật",
        "Ôn tập và tự đánh giá"
    ];

    private static readonly string[] QuizNames =
    [
        "Kiểm tra nhanh kiến thức nền",
        "Chọn cách diễn đạt tự nhiên",
        "Ôn tập từ vựng và cấu trúc",
        "Tự đánh giá cuối chủ đề"
    ];

    public static async Task SeedAsync(IServiceProvider services, ILogger logger, CancellationToken cancellationToken = default)
    {
        var db = services.GetRequiredService<LetsLearnContext>();
        var auth = services.GetRequiredService<IAuthService>();
        var teachers = new List<User>(TeacherCount);
        var students = new List<User>(StudentCount);

        for (var index = 1; index <= TeacherCount; index++)
        {
            teachers.Add(await EnsureUserAsync(db, auth, $"demo.teacher{index:00}@letslearn.test", $"Demo Teacher {index:00}", AppRoles.Teacher, cancellationToken));
        }

        for (var index = 1; index <= StudentCount; index++)
        {
            students.Add(await EnsureUserAsync(db, auth, $"demo.student{index:00}@letslearn.test", $"Demo Learner {index:00}", AppRoles.Student, cancellationToken));
        }

        var demoCourses = new List<Course>(CourseCatalog.Length);
        var courseTopics = new Dictionary<string, List<Topic>>(StringComparer.Ordinal);
        var courseAssignments = new Dictionary<string, List<Topic>>(StringComparer.Ordinal);
        var now = DateTime.UtcNow;

        for (var courseIndex = 0; courseIndex < CourseCatalog.Length; courseIndex++)
        {
            var catalog = CourseCatalog[courseIndex];
            var courseId = $"demo-course-{courseIndex + 1:00}";
            var course = await db.Courses.Include(item => item.Sections).ThenInclude(section => section.Topics)
                .FirstOrDefaultAsync(item => item.Id == courseId, cancellationToken);
            if (course is null)
            {
                course = CreateCourse(courseId, catalog, teachers[courseIndex], courseIndex);
                db.Courses.Add(course);
                await db.SaveChangesAsync(cancellationToken);
                await AddTopicResourcesAsync(db, course, now, cancellationToken);
            }

            demoCourses.Add(course);
            var topics = course.Sections.SelectMany(section => section.Topics).ToList();
            courseTopics[course.Id] = topics;
            courseAssignments[course.Id] = topics.Where(topic => string.Equals(topic.Type, "Assignment", StringComparison.OrdinalIgnoreCase)).ToList();
        }

        foreach (var (course, courseIndex) in demoCourses.Select((course, index) => (course, index)))
        {
            var enrolledStudents = students.Where((_, studentIndex) => studentIndex == 0 || (studentIndex + courseIndex) % 4 != 0).ToList();
            var enrollmentIds = await db.Set<Enrollment>().Where(enrollment => enrollment.CourseId == course.Id)
                .Select(enrollment => enrollment.StudentId).ToListAsync(cancellationToken);
            var existingEnrollmentIds = enrollmentIds.ToHashSet();
            foreach (var student in enrolledStudents.Where(student => !existingEnrollmentIds.Contains(student.Id)))
            {
                db.Set<Enrollment>().Add(new Enrollment { StudentId = student.Id, CourseId = course.Id, JoinDate = now.AddDays(-((student.Id.GetHashCode() & int.MaxValue) % 45)) });
            }
            course.TotalJoined = Math.Max(course.TotalJoined, enrolledStudents.Count);

            var topics = courseTopics[course.Id];
            foreach (var student in enrolledStudents)
            {
                var salt = Math.Abs(student.Id.GetHashCode() % 5);
                var completed = 2 + salt;
                var progressExists = await db.LearningProgresses.AnyAsync(item => item.StudentId == student.Id && item.CourseId == course.Id, cancellationToken);
                if (!progressExists)
                {
                    db.LearningProgresses.Add(new LearningProgress
                    {
                        Id = Guid.NewGuid(), StudentId = student.Id, CourseId = course.Id,
                        CompletedTopicCount = completed, TotalTopicCount = topics.Count,
                        ProgressPercent = decimal.Round(completed * 100m / topics.Count, 1),
                        StartedAt = now.AddDays(-14), LastActivityAt = now.AddHours(-salt - 1), UpdatedAt = now.AddHours(-salt - 1)
                    });
                }

                var progressRows = await db.TopicProgresses.Where(item => item.StudentId == student.Id && item.CourseId == course.Id)
                    .Select(item => item.TopicId).ToListAsync(cancellationToken);
                var progressTopicIds = progressRows.ToHashSet();
                for (var topicIndex = 0; topicIndex < Math.Min(completed, topics.Count); topicIndex++)
                {
                    var topic = topics[topicIndex];
                    if (progressTopicIds.Add(topic.Id))
                    {
                        db.TopicProgresses.Add(new TopicProgress
                        {
                            Id = Guid.NewGuid(), StudentId = student.Id, CourseId = course.Id, TopicId = topic.Id,
                            Status = "completed", FirstAccessedAt = now.AddDays(-10), LastAccessedAt = now.AddDays(-2),
                            CompletedAt = now.AddDays(-2), CompletionSource = "demo_seed", UpdatedAt = now.AddDays(-2)
                        });
                    }
                }
                if (topics.Count > completed)
                {
                    var activeTopic = topics[completed];
                    if (progressTopicIds.Add(activeTopic.Id))
                    {
                        db.TopicProgresses.Add(new TopicProgress
                        {
                            Id = Guid.NewGuid(), StudentId = student.Id, CourseId = course.Id, TopicId = activeTopic.Id,
                            Status = "in_progress", FirstAccessedAt = now.AddHours(-3), LastAccessedAt = now.AddHours(-1), UpdatedAt = now.AddHours(-1)
                        });
                    }
                }
            }

            var assignmentIndex = 0;
            foreach (var topic in courseAssignments[course.Id])
            {
                var submitters = enrolledStudents.Take(10).ToList();
                foreach (var (student, responseIndex) in submitters.Select((student, index) => (student, index)))
                {
                    if (await db.AssignmentResponses.AnyAsync(response => response.TopicId == topic.Id && response.StudentId == student.Id, cancellationToken)) continue;
                    var graded = responseIndex % 3 != 0;
                    db.AssignmentResponses.Add(new AssignmentResponse
                    {
                        Id = Guid.NewGuid(), StudentId = student.Id, TopicId = topic.Id,
                        SubmittedAt = now.AddDays(-((responseIndex + assignmentIndex) % 6 + 1)),
                        Note = "Dữ liệu demo: em đã hoàn thành phần luyện tập và ghi lại các ví dụ của mình.",
                        Mark = graded ? 6.5m + (responseIndex % 4) * 0.75m : null,
                        TeacherFeedback = graded ? "Bài làm có ý rõ ràng. Hãy bổ sung thêm ví dụ và chú ý cách dùng thì." : null,
                        GradedAt = graded ? now.AddDays(-1) : null,
                        GradedBy = graded ? teachers[courseIndex].Id : null
                    });
                }
                assignmentIndex++;
            }
        }

        await SeedRecommendationQuizAttemptsAsync(db, demoCourses[1], students[0], now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);

        var conversationCount = 0;
        var messageCount = 0;
        for (var courseIndex = 0; courseIndex < demoCourses.Count; courseIndex++)
        {
            var course = demoCourses[courseIndex];
            var courseStudents = students.Where((_, studentIndex) => studentIndex == 0 || (studentIndex + courseIndex) % 4 != 0).Take(12).ToList();
            foreach (var (student, studentIndex) in courseStudents.Select((student, index) => (student, index)))
            {
                var conversation = await EnsureConversationAsync(db, teachers[courseIndex], student, cancellationToken);
                if (conversation is null) continue;
                conversationCount++;
                var hasMessages = await db.Messages.AnyAsync(message => message.ConversationId == conversation.Id, cancellationToken);
                if (hasMessages) continue;

                var exchange = new[]
                {
                    (teachers[courseIndex].Id, $"Chào {student.Username}, bạn đang học đến phần nào của khóa {course.Title.Replace("Demo · ", string.Empty)} rồi?"),
                    (student.Id, "Em đang ôn lại bài và muốn hỏi thêm về cách áp dụng mẫu câu vào hội thoại."),
                    (teachers[courseIndex].Id, "Bạn thử viết một câu ngắn theo tình huống của mình trước nhé. Mình sẽ góp ý cụ thể."),
                    (student.Id, "Dạ, em sẽ gửi câu trả lời sau khi hoàn thành bài luyện tập hôm nay."),
                    (teachers[courseIndex].Id, "Rất tốt. Cứ ưu tiên diễn đạt rõ ý, sau đó mình cùng chỉnh ngữ pháp."),
                    (student.Id, "Em hiểu rồi, cảm ơn thầy/cô ạ!")
                };
                var messageStart = now.AddDays(-(studentIndex % 5 + 1));
                for (var index = 0; index < exchange.Length; index++)
                {
                    db.Messages.Add(new Message
                    {
                        Id = Guid.NewGuid(), ConversationId = conversation.Id, SenderId = exchange[index].Item1,
                        Content = exchange[index].Item2, Timestamp = messageStart.AddMinutes(index * 8)
                    });
                    messageCount++;
                }
                conversation.UpdatedAt = messageStart.AddMinutes((exchange.Length - 1) * 8);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Demo learning data is ready: {AccountCount} accounts, {CourseCount} courses, {TopicCount} topics, {ConversationCount} conversations, {MessageCount} chat messages. Demo password: {Password}",
            TeacherCount + StudentCount, demoCourses.Count, courseTopics.Values.Sum(topics => topics.Count), conversationCount, messageCount, DemoPassword);
    }

    private static async Task SeedRecommendationQuizAttemptsAsync(
        LetsLearnContext db,
        Course course,
        User student,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var quizTopics = course.Sections
            .OrderBy(section => section.Position)
            .SelectMany(section => section.Topics)
            .Where(topic => string.Equals(topic.Type, "Quiz", StringComparison.OrdinalIgnoreCase))
            .Take(2)
            .ToList();

        var attemptPlans = new[]
        {
            new[]
            {
                (Id: Guid.Parse("d2000000-0000-4000-8000-000000000001"), DaysAgo: 6, CorrectAnswers: 4),
                (Id: Guid.Parse("d2000000-0000-4000-8000-000000000002"), DaysAgo: 3, CorrectAnswers: 2),
                (Id: Guid.Parse("d2000000-0000-4000-8000-000000000003"), DaysAgo: 1, CorrectAnswers: 1)
            },
            new[]
            {
                (Id: Guid.Parse("d2000000-0000-4000-8000-000000000004"), DaysAgo: 21, CorrectAnswers: 5)
            }
        };

        for (var quizIndex = 0; quizIndex < Math.Min(quizTopics.Count, attemptPlans.Length); quizIndex++)
        {
            var topic = quizTopics[quizIndex];
            var quiz = await db.TopicQuizzes.FirstOrDefaultAsync(item => item.TopicId == topic.Id, cancellationToken);
            if (quiz is null) continue;

            // A 3/5 pass mark makes the demo recommendation threshold easy to understand.
            quiz.GradeToPass = 3m;
            quiz.AttemptAllowed = "10";

            var questions = await db.TopicQuizQuestions
                .Where(question => question.TopicQuizId == topic.Id)
                .Include(question => question.Choices)
                .ToListAsync(cancellationToken);
            if (questions.Count == 0) continue;

            var questionSnapshots = questions.Select(question =>
            {
                var choices = question.Choices.ToList();
                var correctIndex = choices.FindIndex(choice => choice.GradePercent >= 100m);
                var incorrectIndex = choices.FindIndex(choice => choice.GradePercent < 100m);
                return new
                {
                    Snapshot = new Question
                    {
                        Id = question.Id,
                        QuestionName = question.QuestionName,
                        QuestionText = question.QuestionText,
                        Type = question.Type,
                        DefaultMark = question.DefaultMark,
                        Multiple = question.Multiple ?? false,
                        Choices = choices.Select(choice => new QuestionChoice
                        {
                            Id = choice.Id,
                            QuestionId = question.Id,
                            Text = choice.Text,
                            GradePercent = choice.GradePercent,
                            Feedback = choice.Feedback
                        }).ToList()
                    },
                    CorrectIndex = correctIndex,
                    IncorrectIndex = incorrectIndex
                };
            }).ToList();

            if (questionSnapshots.Any(item => item.CorrectIndex < 0 || item.IncorrectIndex < 0 || item.Snapshot.DefaultMark is null))
                continue;

            foreach (var plan in attemptPlans[quizIndex])
            {
                if (await db.QuizResponses.AnyAsync(response => response.Id == plan.Id, cancellationToken)) continue;

                var completedAt = now.AddDays(-plan.DaysAgo);
                var response = new QuizResponse
                {
                    Id = plan.Id,
                    StudentId = student.Id,
                    TopicId = topic.Id,
                    Status = "Finished",
                    StartedAt = completedAt.AddMinutes(-5),
                    CompletedAt = completedAt
                };

                for (var questionIndex = 0; questionIndex < questionSnapshots.Count; questionIndex++)
                {
                    var question = questionSnapshots[questionIndex];
                    var isCorrect = questionIndex < plan.CorrectAnswers;
                    response.Answers.Add(new QuizResponseAnswer
                    {
                        Id = Guid.NewGuid(),
                        QuizResponseId = response.Id,
                        Question = JsonSerializer.Serialize(question.Snapshot),
                        Answer = (isCorrect ? question.CorrectIndex : question.IncorrectIndex).ToString()
                    });
                }

                db.QuizResponses.Add(response);
            }
        }
    }

    private static async Task<User> EnsureUserAsync(LetsLearnContext db, IAuthService auth, string email, string username, string role, CancellationToken cancellationToken)
    {
        var user = await db.Users.FirstOrDefaultAsync(item => item.Email == email, cancellationToken);
        if (user is not null) return user;

        await auth.RegisterAsync(new SignUpRequest { Username = username, Email = email, Password = DemoPassword, Role = role }, new DefaultHttpContext());
        return await db.Users.FirstAsync(item => item.Email == email, cancellationToken);
    }

    private static Course CreateCourse(string id, (string Title, string Category, string Level, string Description) catalog, User teacher, int courseIndex)
    {
        var course = new Course
        {
            Id = id, CreatorId = teacher.Id, Title = catalog.Title, Description = catalog.Description,
            Category = catalog.Category, Level = catalog.Level, Price = courseIndex % 3 == 1 ? 199_000m : 0m,
            IsPublished = true, TotalJoined = 0
        };

        for (var sectionIndex = 0; sectionIndex < SectionNames.Length; sectionIndex++)
        {
            var section = new Section
            {
                Id = Guid.NewGuid(), CourseId = id, Position = sectionIndex + 1,
                Title = SectionNames[sectionIndex],
                Description = $"Bài học {sectionIndex + 1}: học qua ví dụ ngắn, thực hành có hướng dẫn và tự kiểm tra."
            };
            section.Topics.Add(new Topic { Id = Guid.NewGuid(), SectionId = section.Id, Title = $"{sectionIndex + 1}.1 · Useful phrases and examples", Type = "Page" });
            section.Topics.Add(new Topic { Id = Guid.NewGuid(), SectionId = section.Id, Title = $"{sectionIndex + 1}.2 · {QuizNames[sectionIndex]}", Type = "Quiz" });
            section.Topics.Add(new Topic { Id = Guid.NewGuid(), SectionId = section.Id, Title = $"{sectionIndex + 3}.1 · Guided practice", Type = "Assignment" });
            section.Topics.Add(new Topic { Id = Guid.NewGuid(), SectionId = section.Id, Title = $"{sectionIndex + 3}.2 · Listening and extra practice", Type = "Link" });
            section.Topics.Add(new Topic { Id = Guid.NewGuid(), SectionId = section.Id, Title = $"{sectionIndex + 3}.3 · Reflection notes", Type = "Page" });
            course.Sections.Add(section);
        }
        return course;
    }

    private static async Task AddTopicResourcesAsync(LetsLearnContext db, Course course, DateTime now, CancellationToken cancellationToken)
    {
        var pages = new List<TopicPage>();
        var quizzes = new List<TopicQuiz>();
        var assignments = new List<TopicAssignment>();
        var links = new List<TopicLink>();

        foreach (var (section, sectionIndex) in course.Sections.Select((section, index) => (section, index)))
        {
            foreach (var topic in section.Topics)
            {
                switch (topic.Type)
                {
                    case "Page":
                        pages.Add(new TopicPage
                        {
                            TopicId = topic.Id,
                            Description = "Bài đọc ngắn kèm ví dụ thực tế.",
                            Content = $"<h2>{topic.Title}</h2><p>Hãy đọc các ví dụ, chú ý cách dùng từ trong ngữ cảnh và thử tạo một câu của riêng bạn.</p><ul><li>Nghe hoặc đọc toàn bộ ví dụ trước.</li><li>Ghi lại cụm từ mới và ý nghĩa theo ngữ cảnh.</li><li>Đọc thành tiếng một lần để tự kiểm tra độ tự nhiên.</li></ul><p>Gợi ý: luyện tập ít phút mỗi ngày sẽ hiệu quả hơn học dồn.</p>"
                        });
                        break;
                    case "Quiz":
                        var quiz = new TopicQuiz
                        {
                            TopicId = topic.Id, Description = "Bài kiểm tra demo gồm câu hỏi lựa chọn; có thể làm lại để luyện tập.",
                            Open = now.AddDays(-30), Close = now.AddDays(30), TimeLimit = 15, TimeLimitUnit = "minutes",
                            GradeToPass = 5, GradingMethod = "highest", AttemptAllowed = "3"
                        };
                        for (var questionIndex = 0; questionIndex < 5; questionIndex++)
                        {
                            var question = new TopicQuizQuestion
                            {
                                Id = Guid.NewGuid(), TopicQuizId = topic.Id,
                                QuestionName = $"Question {questionIndex + 1}",
                                QuestionText = questionIndex % 2 == 0 ? "Choose the most natural response: 'Would you like to join us?'" : "Choose the correct sentence for a daily conversation.",
                                Type = "Multiple Choice", DefaultMark = 1, Multiple = false
                            };
                            question.Choices.Add(new TopicQuizQuestionChoice { Id = Guid.NewGuid(), QuizQuestionId = question.Id, Text = "Yes, that sounds great.", GradePercent = 100, Feedback = "A natural and relevant response." });
                            question.Choices.Add(new TopicQuizQuestionChoice { Id = Guid.NewGuid(), QuizQuestionId = question.Id, Text = "Yesterday at the station.", GradePercent = 0, Feedback = "This does not answer the invitation." });
                            question.Choices.Add(new TopicQuizQuestionChoice { Id = Guid.NewGuid(), QuizQuestionId = question.Id, Text = "I am agree with you.", GradePercent = 0, Feedback = "Try the correct verb form: 'I agree'." });
                            question.Choices.Add(new TopicQuizQuestionChoice { Id = Guid.NewGuid(), QuizQuestionId = question.Id, Text = "At seven o'clock kitchen.", GradePercent = 0, Feedback = "This is not a complete response." });
                            quiz.Questions.Add(question);
                        }
                        quizzes.Add(quiz);
                        break;
                    case "Assignment":
                        assignments.Add(new TopicAssignment
                        {
                            TopicId = topic.Id,
                            Description = "Write a short response (80–120 words) based on the lesson. Include three useful phrases and one example from your own experience.",
                            Open = now.AddDays(-21), Close = now.AddDays(21 + sectionIndex), MaximumFile = 3,
                            MaximumFileSize = "10 MB", RemindToGrade = now.AddDays(25)
                        });
                        break;
                    case "Link":
                        links.Add(new TopicLink { TopicId = topic.Id, Description = "Nguồn luyện nghe và giao tiếp bổ sung.", Url = "https://learnenglish.britishcouncil.org/skills/speaking" });
                        break;
                }
            }
        }

        if (pages.Count > 0) db.TopicPages.AddRange(pages);
        if (quizzes.Count > 0) db.TopicQuizzes.AddRange(quizzes);
        if (assignments.Count > 0) db.TopicAssignments.AddRange(assignments);
        if (links.Count > 0) db.TopicLinks.AddRange(links);
        await db.SaveChangesAsync(cancellationToken);
    }

    private static async Task<Conversation?> EnsureConversationAsync(LetsLearnContext db, User teacher, User student, CancellationToken cancellationToken)
    {
        var existing = await db.Conversations.FirstOrDefaultAsync(conversation =>
            (conversation.User1Id == teacher.Id && conversation.User2Id == student.Id)
            || (conversation.User1Id == student.Id && conversation.User2Id == teacher.Id), cancellationToken);
        if (existing is not null) return existing;

        var conversation = new Conversation { Id = Guid.NewGuid(), User1Id = teacher.Id, User2Id = student.Id, UpdatedAt = DateTime.UtcNow };
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync(cancellationToken);
        return conversation;
    }
}

using LetsLearn.Core.Entities;
using LetsLearn.Core.Interfaces;
using LetsLearn.UseCases.DTOs;
using LetsLearn.UseCases.ServiceInterfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace LetsLearn.UseCases.Services.QuizResponseService
{
    public class QuizResponseService : IQuizResponseService
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly ILearningProgressService _learningProgressService;
        private readonly ICourseFinalExamService? _courseFinalExamService;

        public QuizResponseService(
            IUnitOfWork unitOfWork,
            ILearningProgressService learningProgressService,
            ICourseFinalExamService? courseFinalExamService = null)
        {
            _unitOfWork = unitOfWork;
            _learningProgressService = learningProgressService;
            _courseFinalExamService = courseFinalExamService;
        }

        private QuizResponseDTO ToDto(QuizResponse entity, bool hideAnswerKey = false)
        {
            return new QuizResponseDTO
            {
                Id = entity.Id,
                TopicId = entity.TopicId,
                StudentId = entity.StudentId,
                Data = new QuizResponseData
                {
                    Status = entity.Status,
                    StartedAt = entity.StartedAt,
                    CompletedAt = entity.CompletedAt,
                    Answers = entity.Answers.Select(a =>
                    {
                        var questionEntity = JsonSerializer.Deserialize<Question>(a.Question!)!;
                        return new QuizResponseAnswerDTO
                        {
                            TopicQuizQuestionId = questionEntity.Id,
                            Question = CreateQuestionDTO(questionEntity, hideAnswerKey),
                            Answer = a.Answer,
                            Mark = a.Mark
                        };
                    }).ToList()
                }
            };
        }

        private QuestionDTO CreateQuestionDTO(Question questionEntity, bool hideAnswerKey = false)
        {
            var questionDto = new QuestionDTO
            {
                Id = questionEntity.Id,
                Type = questionEntity.Type,
                QuestionText = questionEntity.QuestionText,
                DefaultMark = questionEntity.DefaultMark
            };

            // Handle different question types with specific data structures
            switch (questionEntity.Type?.ToLower()?.Trim())
            {
                case "choices answer":
                case "choice":
                case "multiple choice":
                    questionDto.Data = new QuestionDataDTO
                    {
                        Multiple = questionEntity.Multiple,
                        Choices = questionEntity.Choices?.Select(c => new QuestionChoiceDTO
                        {
                            Id = c.Id.ToString(),
                            Text = c.Text,
                            GradePercent = hideAnswerKey ? null : c.GradePercent,
                            Feedback = hideAnswerKey ? null : c.Feedback
                        }).ToList() ?? new List<QuestionChoiceDTO>()
                    };
                    break;

                case "true/false":
                case "truefalse":
                case "boolean":
                    questionDto.Data = new QuestionDataDTO
                    {
                        CorrectAnswer = hideAnswerKey ? null : questionEntity.CorrectAnswer,
                        FeedbackOfTrue = hideAnswerKey ? null : questionEntity.FeedbackOfTrue,
                        FeedbackOfFalse = hideAnswerKey ? null : questionEntity.FeedbackOfFalse
                    };
                    break;

                case "short answer":
                case "shortanswer":
                case "text":
                    questionDto.Data = new QuestionDataDTO
                    {
                        Choices = questionEntity.Choices?.Select(c => new QuestionChoiceDTO
                        {
                            Id = c.Id.ToString(),
                            Text = c.Text,
                            GradePercent = hideAnswerKey ? null : c.GradePercent,
                            Feedback = hideAnswerKey ? null : c.Feedback
                        }).ToList() ?? new List<QuestionChoiceDTO>()
                    };
                    break;

                default:
                    questionDto.Data = new QuestionDataDTO
                    {
                        Multiple = questionEntity.Multiple,
                        Choices = questionEntity.Choices?.Select(c => new QuestionChoiceDTO
                        {
                            Id = c.Id.ToString(),
                            Text = c.Text,
                            GradePercent = hideAnswerKey ? null : c.GradePercent,
                            Feedback = hideAnswerKey ? null : c.Feedback
                        }).ToList() ?? new List<QuestionChoiceDTO>()
                    };
                    break;
            }

            return questionDto;
        }

        // Test Case Estimation:
        // Decision points (D):
        // - if TopicQuizQuestion not found: +1
        // - foreach answer → serialization / mapping per item: +1
        // - DbUpdateException when CommitAsync: +1
        // D = 3 => Minimum Test Cases = D + 1 = 4
        public async Task<QuizResponseDTO> CreateQuizResponseAsync(QuizResponseRequest dto, Guid studentId, CancellationToken ct = default)
        {
            if (_courseFinalExamService != null)
                await _courseFinalExamService.EnsureCanAttemptAsync(dto.TopicId, studentId, ct);
            var isFinalExam = _courseFinalExamService != null && await _courseFinalExamService.IsFinalExamTopicAsync(dto.TopicId, ct);
            var quiz = await _unitOfWork.TopicQuizzes.GetWithQuestionsAsync(dto.TopicId)
                ?? throw new KeyNotFoundException($"Quiz topic {dto.TopicId} not found.");

            var now = DateTime.UtcNow;
            if (quiz.Open.HasValue && now < AsUtc(quiz.Open.Value))
                throw new ArgumentException("This quiz is not open yet.");
            if (quiz.Close.HasValue && now >= AsUtc(quiz.Close.Value))
                throw new ArgumentException("The quiz deadline has passed.");

            var attempts = await _unitOfWork.QuizResponses.FindByTopicIdAndStudentIdAsync(dto.TopicId, studentId, ct);
            if (attempts.Any(response => !string.Equals(response.Status, "Finished", StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("You already have a quiz attempt in progress.");

            if (!isFinalExam && int.TryParse(quiz.AttemptAllowed, out var attemptLimit) && attemptLimit > 0 && attempts.Count >= attemptLimit)
                throw new ArgumentException("You have used all allowed quiz attempts.");

            var entity = new QuizResponse
            {
                Id = Guid.NewGuid(),
                TopicId = dto.TopicId,
                StudentId = studentId,
                Status = "In Progress",
                StartedAt = now,
                CompletedAt = null,
                Answers = new List<QuizResponseAnswer>()
            };

            foreach (var a in dto.Data.Answers)
            {
                var topicQuestionEntity = quiz.Questions.FirstOrDefault(question => question.Id == a.TopicQuizQuestionId)
                    ?? throw new ArgumentException($"Question {a.TopicQuizQuestionId} does not belong to quiz {dto.TopicId}.");
                var fullQuestion = CreateQuizQuestionSnapshot(topicQuestionEntity);

                entity.Answers.Add(new QuizResponseAnswer
                {
                    Id = Guid.NewGuid(),
                    QuizResponseId = entity.Id,
                    Question = JsonSerializer.Serialize(fullQuestion),
                    Answer = a.Answer,
                    Mark = QuizAnswerScorer.CalculateMark(fullQuestion, a.Answer) ?? 0m
                });
            }

            await _unitOfWork.QuizResponses.AddAsync(entity);
            await _unitOfWork.LearningActivityLogs.AddAsync(new LearningActivityLog
            {
                Id = Guid.NewGuid(),
                UserId = studentId,
                CourseId = await ResolveCourseIdByTopicAsync(dto.TopicId, ct),
                TopicId = dto.TopicId,
                EventType = string.Equals(entity.Status, "Finished", StringComparison.OrdinalIgnoreCase)
                    ? "quiz_submitted"
                    : "quiz_attempt_started",
                EventSource = "quiz_response",
                Metadata = JsonSerializer.Serialize(new
                {
                    quizResponseId = entity.Id,
                    status = entity.Status,
                    answerCount = entity.Answers.Count,
                    completedAt = entity.CompletedAt
                }),
                OccurredAt = DateTime.UtcNow
            });
            await _unitOfWork.CommitAsync();
            if (string.Equals(entity.Status, "Finished", StringComparison.OrdinalIgnoreCase))
            {
                await _learningProgressService.MarkTopicCompletedAsync(dto.TopicId, studentId, "submit_quiz", ct);
            }

            return ToDto(entity, isFinalExam);
        }

        private async Task<string?> ResolveCourseIdByTopicAsync(Guid topicId, CancellationToken ct)
        {
            var topic = await _unitOfWork.Topics.GetByIdAsync(topicId, ct);
            if (topic == null)
            {
                return null;
            }

            var section = await _unitOfWork.Sections.GetByIdAsync(topic.SectionId, ct);
            return section?.CourseId;
        }

        // Test Case Estimation:
        // Decision points (D):
        // - if quizResponse not found: +1
        // - if TopicQuizQuestion not found during update: +1
        // - if old answers exist → DeleteRangeAsync: +1
        // - foreach new answer → add item: +1
        // - DbUpdateException when CommitAsync: +1
        // D = 5 => Minimum Test Cases = D + 1 = 6
        public async Task<QuizResponseDTO> UpdateQuizResponseByIdAsync(Guid id, QuizResponseRequest dto, Guid studentId, CancellationToken ct = default)
        {
            var entity = await _unitOfWork.QuizResponses.GetByIdTrackedWithAnswersAsync(id,ct);
            if (entity == null)
                throw new Exception("Quiz response not found");
            if (entity.StudentId != studentId)
                throw new UnauthorizedAccessException("You can only update your own quiz attempt.");
            if (entity.TopicId != dto.TopicId)
                throw new ArgumentException("The quiz topic cannot be changed for an existing attempt.");

            var quiz = await _unitOfWork.TopicQuizzes.GetWithQuestionsAsync(entity.TopicId)
                ?? throw new KeyNotFoundException($"Quiz topic {entity.TopicId} not found.");
            var isFinalExam = _courseFinalExamService != null && await _courseFinalExamService.IsFinalExamTopicAsync(entity.TopicId, ct);

            if (string.Equals(entity.Status, "Finished", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("This quiz attempt has already been submitted.");

            var now = DateTime.UtcNow;
            var deadline = GetDeadline(quiz, entity.StartedAt);
            if (deadline.HasValue && now >= deadline.Value)
            {
                // Keep the last answers saved before the deadline; do not accept a late payload.
                entity.Status = "Finished";
                entity.CompletedAt = deadline.Value;
                await _unitOfWork.CommitAsync();
                if (!isFinalExam) await _learningProgressService.MarkTopicCompletedAsync(entity.TopicId, studentId, "submit_quiz", ct);
                if (isFinalExam && _courseFinalExamService != null) await _courseFinalExamService.OnAttemptSubmittedAsync(entity, ct);
                return ToDto(entity, isFinalExam);
            }

            var shouldFinish = string.Equals(dto.Data.Status, "Finished", StringComparison.OrdinalIgnoreCase);
            if (shouldFinish && isFinalExam && (dto.Data.Answers.Count != quiz.Questions.Count || dto.Data.Answers.Select(a => a.TopicQuizQuestionId).Distinct().Count() != quiz.Questions.Count))
                throw new ArgumentException("Answer every final exam question before submitting.");
            entity.Status = shouldFinish ? "Finished" : "In Progress";
            entity.CompletedAt = shouldFinish ? now : null;

            await _unitOfWork.QuizResponseAnswers.DeleteRangeAsync(entity.Answers);
            entity.Answers.Clear();

            foreach (var a in dto.Data.Answers)
            {
                var questionEntity = quiz.Questions.FirstOrDefault(question => question.Id == a.TopicQuizQuestionId)
                    ?? throw new ArgumentException($"Question {a.TopicQuizQuestionId} does not belong to quiz {entity.TopicId}.");
                var fullQuestion = CreateQuizQuestionSnapshot(questionEntity);

                entity.Answers.Add(new QuizResponseAnswer
                {
                    Id = Guid.NewGuid(),
                    QuizResponseId = entity.Id,
                    Question = JsonSerializer.Serialize(fullQuestion),
                    Answer = a.Answer,
                    Mark = QuizAnswerScorer.CalculateMark(fullQuestion, a.Answer) ?? 0m
                });
            }

            await _unitOfWork.CommitAsync();

            if (string.Equals(entity.Status, "Finished", StringComparison.OrdinalIgnoreCase))
            {
                if (!isFinalExam) await _learningProgressService.MarkTopicCompletedAsync(entity.TopicId, studentId, "submit_quiz", ct);
                if (isFinalExam && _courseFinalExamService != null) await _courseFinalExamService.OnAttemptSubmittedAsync(entity, ct);
            }

            return ToDto(entity, isFinalExam);
        }

        private static DateTime AsUtc(DateTime value) => value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
        };

        private static DateTime? GetDeadline(TopicQuiz quiz, DateTime? startedAt)
        {
            DateTime? deadline = quiz.Close.HasValue ? AsUtc(quiz.Close.Value) : null;
            if (startedAt.HasValue && quiz.TimeLimit is > 0)
            {
                var unit = quiz.TimeLimitUnit?.Trim().ToLowerInvariant();
                var duration = unit?.StartsWith("hour") == true
                    ? TimeSpan.FromHours(quiz.TimeLimit.Value)
                    : unit?.StartsWith("second") == true
                        ? TimeSpan.FromSeconds(quiz.TimeLimit.Value)
                        : TimeSpan.FromMinutes(quiz.TimeLimit.Value);
                var timeLimitDeadline = AsUtc(startedAt.Value).Add(duration);
                deadline = deadline.HasValue && deadline.Value < timeLimitDeadline ? deadline : timeLimitDeadline;
            }

            return deadline;
        }

        private static Question CreateQuizQuestionSnapshot(TopicQuizQuestion topicQuestion) => new()
        {
            Id = topicQuestion.Id,
            QuestionName = topicQuestion.QuestionName,
            QuestionText = topicQuestion.QuestionText,
            Type = topicQuestion.Type,
            DefaultMark = topicQuestion.DefaultMark,
            FeedbackOfTrue = topicQuestion.FeedbackOfTrue,
            FeedbackOfFalse = topicQuestion.FeedbackOfFalse,
            CorrectAnswer = topicQuestion.CorrectAnswer ?? false,
            Multiple = topicQuestion.Multiple ?? false,
            Choices = topicQuestion.Choices.Select(choice => new QuestionChoice
            {
                Id = choice.Id,
                QuestionId = topicQuestion.Id,
                Text = choice.Text,
                GradePercent = choice.GradePercent,
                Feedback = choice.Feedback
            }).ToList()
        };

        // Test Case Estimation:
        // Decision points (D):
        // - if quizResponse not found: +1
        // D = 1 => Minimum Test Cases = D + 1 = 2
        public async Task<QuizResponseDTO> GetQuizResponseByIdAsync(Guid id, CancellationToken ct = default)
        {
            var entity = await _unitOfWork.QuizResponses.GetByIdTrackedWithAnswersAsync(id,ct);
            if (entity == null)
            {
                throw new Exception("Quiz response not found");
            }

            var hideAnswerKey = _courseFinalExamService != null && await _courseFinalExamService.IsFinalExamTopicAsync(entity.TopicId, ct);
            return ToDto(entity, hideAnswerKey);
        }

        // Test Case Estimation:
        // Decision points (D):
        // - No branching logic: +0
        // D = 0 => Minimum Test Cases = D + 1 = 1
        public async Task<IEnumerable<QuizResponseDTO>> GetAllQuizResponsesByTopicIdAsync(Guid topicId, CancellationToken ct = default)
        {
            var entities = await _unitOfWork.QuizResponses.FindAllByTopicIdWithAnswersAsync(topicId, ct);
            var hideAnswerKey = _courseFinalExamService != null && await _courseFinalExamService.IsFinalExamTopicAsync(topicId, ct);
            return entities.Select(entity => ToDto(entity, hideAnswerKey)).ToList();
        }

        // Test Case Estimation:
        // Decision points (D):
        // - No branching logic: +0
        // D = 0 => Minimum Test Cases = D + 1 = 1
        public async Task<IEnumerable<QuizResponseDTO>> GetAllQuizResponsesByTopicIdOfStudentAsync(Guid topicId, Guid studentId, CancellationToken ct = default)
        {
            var entities = await _unitOfWork.QuizResponses.FindByTopicIdAndStudentIdWithAnswersAsync(topicId, studentId, ct);
            var hideAnswerKey = _courseFinalExamService != null && await _courseFinalExamService.IsFinalExamTopicAsync(topicId, ct);
            return entities.Select(entity => ToDto(entity, hideAnswerKey)).ToList();
        }

        //public async Task DeleteQuizResponseByIdAsync(Guid id)
        //{
        //    var entity = await _unitOfWork.QuizResponses.GetByIdAsync(id);
        //    if (entity == null) throw new Exception("Quiz response not found");

        //    await _unitOfWork.QuizResponses.DeleteAsync(entity);
        //    await _unitOfWork.CommitAsync();
        //}
    }
}

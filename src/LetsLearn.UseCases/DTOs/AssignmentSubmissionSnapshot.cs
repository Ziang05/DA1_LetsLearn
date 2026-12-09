namespace LetsLearn.UseCases.DTOs
{
    public sealed class AssignmentSubmissionSnapshot
    {
        public string Text { get; init; } = string.Empty;
        public string ContentHash { get; init; } = string.Empty;
        public int FileCount { get; init; }
        public IReadOnlyList<AssignmentExtractionSegment> Segments { get; init; } = Array.Empty<AssignmentExtractionSegment>();
        public IReadOnlyList<AssignmentExtractionDocument> Documents { get; init; } = Array.Empty<AssignmentExtractionDocument>();
    }

    public sealed class AssignmentExtractionSegment
    {
        public Guid SourceId { get; init; }
        public Guid DocumentId { get; init; }
        public string FileName { get; init; } = string.Empty;
        public string RelativePath { get; init; } = string.Empty;
        public string FileType { get; init; } = string.Empty;
        public int? PageNumber { get; init; }
        public string Text { get; init; } = string.Empty;
        public string ExtractionMethod { get; init; } = "direct_text";
        public string Quality { get; init; } = "good";
        public decimal? OcrConfidence { get; init; }
        public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    }

    public sealed class AssignmentExtractionDocument
    {
        public Guid DocumentId { get; init; }
        public Guid SourceId { get; init; }
        public string FileName { get; init; } = string.Empty;
        public string RelativePath { get; init; } = string.Empty;
        public string FileType { get; init; } = string.Empty;
        public string ContentHash { get; init; } = string.Empty;
        public string Status { get; init; } = "succeeded";
        public string? ErrorCode { get; init; }
        public string? ErrorMessage { get; init; }
        public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
        public IReadOnlyList<int> Pages { get; init; } = Array.Empty<int>();
    }

    public sealed class AssignmentExtractionProgress
    {
        public string Stage { get; init; } = string.Empty;
        public int? Current { get; init; }
        public int? Total { get; init; }
        public string? RelativePath { get; init; }
    }

    public sealed class AssignmentExtractionSettings
    {
        public int MaxUploadFileSizeMb { get; init; } = 25;
        public int MaxDocumentsInZip { get; init; } = 20;
        public int MaxZipEntries { get; init; } = 100;
        public int MaxExpandedZipMb { get; init; } = 100;
        public int MaxExpandedFileMb { get; init; } = 25;
        public int MaxPdfPages { get; init; } = 30;
        public int MaxOcrPages { get; init; } = 50;
        public int MinimumOcrConfidence { get; init; } = 45;
        public int MaxExtractedTextLength { get; init; } = 100_000;
        public int TimeoutSeconds { get; init; } = 300;
        public int DownloadTimeoutSeconds { get; init; } = 30;
        public int MaxOcrConcurrency { get; init; } = 2;
    }

    public sealed class AssignmentGradingInput
    {
        public Guid AssignmentResponseId { get; init; }
        public string SubmissionText { get; init; } = string.Empty;
        public IReadOnlyList<AssignmentExtractionSegment> SourceSegments { get; init; } = Array.Empty<AssignmentExtractionSegment>();
        public string AssignmentDescription { get; init; } = string.Empty;
        public Guid RubricId { get; init; }
        public int RubricVersion { get; init; }
        public string RubricJson { get; init; } = string.Empty;
        public string PromptVersion { get; init; } = string.Empty;
        public string Model { get; init; } = string.Empty;
    }

    public static class AssignmentGradingInputHasher
    {
        public static string SerializeRubric(LetsLearn.Core.Entities.AssignmentRubric rubric)
        {
            ArgumentNullException.ThrowIfNull(rubric);
            var snapshot = new
            {
                rubric.Id,
                rubric.Version,
                rubric.MaxScore,
                TeacherGuidance = rubric.TeacherGuidance ?? string.Empty,
                Criteria = rubric.Criteria.OrderBy(criterion => criterion.SortOrder).ThenBy(criterion => criterion.Id)
                    .Select(criterion => new
                    {
                        criterion.Id,
                        criterion.Name,
                        criterion.Description,
                        criterion.MaxScore,
                        criterion.SortOrder
                    })
            };
            return System.Text.Json.JsonSerializer.Serialize(snapshot);
        }

        public static string ComputeSubmissionHash(string normalizedSubmissionText)
        {
            ArgumentNullException.ThrowIfNull(normalizedSubmissionText);
            return Hash(normalizedSubmissionText);
        }

        public static string ComputeRequestHash(
            LetsLearn.Core.Entities.AssignmentResponse submission,
            string assignmentDescription,
            string rubricJson,
            string promptVersion,
            string model)
        {
            ArgumentNullException.ThrowIfNull(submission);
            var values = new List<string>
            {
                submission.Id.ToString("D"),
                submission.SubmittedAt?.ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
                assignmentDescription,
                rubricJson,
                promptVersion,
                model
            };
            values.AddRange(submission.Files.OrderBy(file => file.Id).Select(file =>
                $"{file.Id:D}|{file.Name ?? string.Empty}|{file.DownloadUrl ?? string.Empty}"));
            return Hash(string.Concat(values.Select(value => $"{value.Length}:{value}")));
        }

        public static string ComputeInputHash(AssignmentGradingInput input)
        {
            ArgumentNullException.ThrowIfNull(input);

            // Length-prefix every component so delimiter characters inside document text
            // cannot make two distinct grading inputs produce the same canonical payload.
            var values = new[]
            {
                input.AssignmentResponseId.ToString("D"),
                input.SubmissionText,
                input.AssignmentDescription,
                input.RubricId.ToString("D"),
                input.RubricVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
                input.RubricJson,
                input.PromptVersion,
                input.Model
            };
            var canonical = string.Concat(values.Select(value => $"{value.Length}:{value}"));
            return Hash(canonical);
        }

        private static string Hash(string value) =>
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    }

    public sealed class AssignmentSubmissionExtractionException : Exception
    {
        public AssignmentSubmissionExtractionException(string code, string message, Exception? innerException = null, string? manifestJson = null)
            : base(message, innerException)
        {
            Code = code;
            ManifestJson = manifestJson;
        }

        public string Code { get; }
        public string? ManifestJson { get; }
    }
}

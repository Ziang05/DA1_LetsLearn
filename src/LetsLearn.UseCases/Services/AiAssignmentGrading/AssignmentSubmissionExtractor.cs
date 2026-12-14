using System.IO.Compression;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LetsLearn.Core.Entities;
using LetsLearn.UseCases.DTOs;
using LetsLearn.UseCases.ServiceInterfaces;
using Microsoft.Extensions.Configuration;
using UglyToad.PdfPig;

namespace LetsLearn.UseCases.Services.AiAssignmentGrading
{
    public sealed class AssignmentSubmissionExtractor : IAssignmentSubmissionExtractor
    {
        private const string HttpClientName = "AssignmentSubmissionStorage";
        private const string ExtractorVersion = "assignment-extractor-v2";
        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly IDocumentTextExtractor _documentTextExtractor;
        private readonly IAssignmentPdfOcrProvider _ocrProvider;
        private readonly string _cloudName;
        private readonly AssignmentExtractionSettings _settings;
        private readonly string _ocrEngineVersion;
        private readonly string _ocrLanguages;

        public AssignmentSubmissionExtractor(
            IHttpClientFactory httpClientFactory,
            IDocumentTextExtractor documentTextExtractor,
            IConfiguration configuration)
            : this(httpClientFactory, documentTextExtractor, new TesseractAssignmentPdfOcrProvider(configuration), configuration)
        {
        }

        public AssignmentSubmissionExtractor(
            IHttpClientFactory httpClientFactory,
            IDocumentTextExtractor documentTextExtractor,
            IAssignmentPdfOcrProvider ocrProvider,
            IConfiguration configuration)
        {
            _httpClientFactory = httpClientFactory;
            _documentTextExtractor = documentTextExtractor;
            _ocrProvider = ocrProvider;
            _cloudName = configuration["Cloudinary:CloudName"] ?? string.Empty;
            _ocrEngineVersion = configuration["AIGrading:Extraction:OcrEngineVersion"] ?? "deployment-managed";
            _ocrLanguages = configuration["AIGrading:Extraction:OcrLanguages"] ?? "vie+eng";
            _settings = new AssignmentExtractionSettings
            {
                MaxUploadFileSizeMb = Positive(configuration["AIGrading:Extraction:MaxUploadFileSizeMb"], 25),
                MaxDocumentsInZip = Positive(configuration["AIGrading:Extraction:MaxDocumentsInZip"], 20),
                MaxZipEntries = Positive(configuration["AIGrading:Extraction:MaxZipEntries"], 100),
                MaxExpandedZipMb = Positive(configuration["AIGrading:Extraction:MaxExpandedZipMb"], 100),
                MaxExpandedFileMb = Positive(configuration["AIGrading:Extraction:MaxExpandedFileMb"], 25),
                MaxPdfPages = Positive(configuration["AIGrading:Extraction:MaxPdfPages"], 30),
                MaxOcrPages = Positive(configuration["AIGrading:Extraction:MaxOcrPages"], 50),
                MinimumOcrConfidence = Positive(configuration["AIGrading:Extraction:MinimumOcrConfidence"], 45),
                MaxExtractedTextLength = Positive(configuration["AIGrading:Extraction:MaxExtractedTextLength"] ?? configuration["AIGrading:MaxExtractedTextLength"], 100_000),
                TimeoutSeconds = Positive(configuration["AIGrading:Extraction:TimeoutSeconds"], 300),
                DownloadTimeoutSeconds = Positive(configuration["AIGrading:Extraction:DownloadTimeoutSeconds"], 30),
                MaxOcrConcurrency = Positive(configuration["AIGrading:Extraction:MaxOcrConcurrency"], 2)
            };
        }

        public async Task<AssignmentSubmissionSnapshot> ExtractAsync(
            AssignmentResponse submission,
            CancellationToken ct = default,
            Func<AssignmentExtractionProgress, CancellationToken, Task>? progress = null)
        {
            ArgumentNullException.ThrowIfNull(submission);
            if (submission.Files == null || submission.Files.Count == 0)
                throw new AssignmentSubmissionExtractionException("submission_file_missing", "Bài nộp không có tệp để trích xuất.");

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(_settings.TimeoutSeconds));
            var token = timeout.Token;
            var documents = new List<AssignmentExtractionDocument>();
            var segments = new List<AssignmentExtractionSegment>();
            var seenContentHashes = new HashSet<string>(StringComparer.Ordinal);
            var totalExpandedBytes = 0L;
            var ocrPages = 0;
            await ReportAsync("downloading", null, null, null, progress, token);

            foreach (var uploadedFile in submission.Files.OrderBy(file => file.Id))
            {
                var name = SafeDisplayName(uploadedFile.Name);
                var extension = Path.GetExtension(name).ToLowerInvariant();
                if (extension is not (".pdf" or ".docx" or ".txt" or ".zip"))
                {
                    documents.Add(NewDocument(uploadedFile.Id, string.Empty, name, extension, "unsupported", "unsupported_file_type", "Định dạng này không được hỗ trợ."));
                    throw Failure("unsupported_file_type", "Chỉ hỗ trợ PDF, ZIP, DOCX và TXT.", documents, segments: segments);
                }

                Uri uri;
                try { uri = ValidateStoredUrl(uploadedFile.DownloadUrl, extension); }
                catch (AssignmentSubmissionExtractionException ex)
                {
                    documents.Add(NewDocument(uploadedFile.Id, string.Empty, name, extension, "failed", ex.Code, ex.Message));
                    throw Failure(ex.Code, ex.Message, documents, ex, segments);
                }

                string sourceTemp;
                try { sourceTemp = await DownloadAsync(uri, extension, token); }
                catch (AssignmentSubmissionExtractionException ex)
                {
                    documents.Add(NewDocument(uploadedFile.Id, string.Empty, name, extension, "failed", ex.Code, ex.Message));
                    throw Failure(ex.Code, ex.Message, documents, ex, segments);
                }
                try
                {
                    await VerifySignatureAsync(sourceTemp, extension, token);
                    if (extension == ".zip")
                    {
                        await ProcessZipAsync(sourceTemp, name, uploadedFile.Id, documents, segments, seenContentHashes,
                            bytes => totalExpandedBytes = checked(totalExpandedBytes + bytes),
                            () => totalExpandedBytes, () => ocrPages, value => ocrPages = value, progress, token);
                    }
                    else
                    {
                        var info = new FileInfo(sourceTemp);
                        if (info.Length > MaxFileBytes()) throw Failure("file_too_large", "Tệp bài nộp vượt giới hạn 25 MB.", documents);
                        if (!TryRegisterHash(sourceTemp, seenContentHashes, out var hash))
                        {
                            documents.Add(new AssignmentExtractionDocument
                            {
                                DocumentId = StableId(uploadedFile.Id, name), SourceId = uploadedFile.Id,
                                FileName = name, RelativePath = name, FileType = extension.TrimStart('.'),
                                ContentHash = hash, Status = "duplicate", ErrorCode = "duplicate_content",
                                ErrorMessage = "Nội dung trùng với tài liệu khác trong bài nộp."
                            });
                            continue;
                        }
                        await ReportAsync("extracting_document", 1, 1, name, progress, token);
                        await ProcessDocumentAsync(sourceTemp, name, name, uploadedFile.Id, hash, documents, segments,
                            () => ocrPages, value => ocrPages = value, progress, token);
                    }
                }
                catch (AssignmentSubmissionExtractionException ex) when (ex.ManifestJson == null)
                {
                    documents.Add(new AssignmentExtractionDocument
                    {
                        DocumentId = StableId(uploadedFile.Id, name), SourceId = uploadedFile.Id,
                        FileName = name, RelativePath = name, FileType = extension.TrimStart('.'),
                        Status = "failed", ErrorCode = ex.Code, ErrorMessage = ex.Message
                    });
                    throw Failure(ex.Code, ex.Message, documents, ex, segments);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    documents.Add(new AssignmentExtractionDocument
                    {
                        DocumentId = StableId(uploadedFile.Id, name), SourceId = uploadedFile.Id,
                        FileName = name, RelativePath = name, FileType = extension.TrimStart('.'),
                        Status = "failed", ErrorCode = "document_corrupt", ErrorMessage = "Tài liệu bị hỏng hoặc không thể đọc."
                    });
                    throw Failure("document_corrupt", "Tài liệu bị hỏng hoặc không thể đọc.", documents, ex, segments);
                }
                finally { DeleteFile(sourceTemp); }
            }

            if (documents.All(document => document.Status != "succeeded"))
                throw Failure("no_supported_documents", "Không tìm thấy tài liệu phù hợp để AI chấm.", documents, segments: segments);
            if (documents.Any(document => document.Status == "failed"))
                throw Failure("document_extraction_failed", "Một hoặc nhiều tài liệu được hỗ trợ không đọc được. Hãy kiểm tra danh sách tài liệu trước khi chấm.", documents, segments: segments);

            var content = BuildPromptText(segments);
            if (content.Length > _settings.MaxExtractedTextLength)
                throw Failure("extracted_text_too_long", $"Tổng văn bản trích xuất vượt giới hạn {_settings.MaxExtractedTextLength} ký tự.", documents, segments: segments);
            if (string.IsNullOrWhiteSpace(content))
                throw Failure("empty_extracted_text", "Không tìm thấy văn bản phù hợp để AI chấm.", documents, segments: segments);

            var normalized = Normalize(content);
            await ReportAsync("ready_for_grading", documents.Count, documents.Count, null, progress, token);
            return new AssignmentSubmissionSnapshot
            {
                Text = normalized,
                ContentHash = AssignmentGradingInputHasher.ComputeSubmissionHash(normalized),
                FileCount = documents.Count(document => document.Status == "succeeded"),
                Segments = segments,
                Documents = documents
            };
        }

        private async Task ProcessZipAsync(
            string zipPath, string archiveName, Guid sourceId,
            List<AssignmentExtractionDocument> documents, List<AssignmentExtractionSegment> segments,
            HashSet<string> seenContentHashes, Action<long> addExpandedBytes, Func<long> getExpandedBytes,
            Func<int> getOcrPages, Action<int> setOcrPages,
            Func<AssignmentExtractionProgress, CancellationToken, Task>? progress, CancellationToken ct)
        {
            ZipArchive archive;
            try
            {
                archive = ZipFile.OpenRead(zipPath);
            }
            catch (InvalidDataException ex)
            {
                throw Failure("zip_invalid_or_encrypted", "Không thể mở ZIP. Tệp có thể bị hỏng hoặc được mã hóa bằng mật khẩu.", documents, ex);
            }

            using (archive)
            {
                if (archive.Entries.Count > _settings.MaxZipEntries)
                    throw Failure("zip_entry_limit_exceeded", $"ZIP vượt giới hạn {_settings.MaxZipEntries} entries.", documents);
                var entries = archive.Entries.OrderBy(entry => NormalizeZipPath(entry.FullName), StringComparer.Ordinal).ToList();
                foreach (var entry in entries) ValidateZipEntry(entry);
                var normalizedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (entries.Any(entry => !normalizedPaths.Add(NormalizeZipPath(entry.FullName))))
                    throw Failure("zip_duplicate_path", "ZIP chứa nhiều entry có cùng đường dẫn sau chuẩn hóa.", documents);

                var supportedEntries = entries.Where(entry => !IsDirectory(entry) && IsSupported(Path.GetExtension(entry.FullName))).ToList();
                if (supportedEntries.Count > _settings.MaxDocumentsInZip)
                    throw Failure("zip_document_limit_exceeded", $"ZIP vượt giới hạn {_settings.MaxDocumentsInZip} tài liệu.", documents);

                await ReportAsync("validating_zip", null, entries.Count, archiveName, progress, ct);
                var index = 0;
                foreach (var entry in entries)
                {
                ct.ThrowIfCancellationRequested();
                index++;
                var relative = NormalizeZipPath(entry.FullName);
                if (IsDirectory(entry)) continue;
                if (IsSystemEntry(relative))
                {
                    documents.Add(new AssignmentExtractionDocument
                    {
                        DocumentId = StableId(sourceId, relative), SourceId = sourceId, FileName = Path.GetFileName(relative),
                        RelativePath = $"{archiveName}/{relative}", FileType = Path.GetExtension(relative).TrimStart('.'),
                        Status = "skipped", ErrorCode = "system_file", ErrorMessage = "Tệp hệ thống được bỏ qua."
                    });
                    continue;
                }

                var extension = Path.GetExtension(relative).ToLowerInvariant();
                if (extension is ".zip" or ".7z" or ".rar")
                {
                    documents.Add(NewDocument(sourceId, archiveName, relative, extension, "unsupported", "nested_archive_unsupported", "Tệp nén lồng nhau chưa được hỗ trợ."));
                    continue;
                }
                if (!IsSupported(extension))
                {
                    documents.Add(NewDocument(sourceId, archiveName, relative, extension, "skipped", "unsupported_file_type", "Định dạng này không được hỗ trợ và không được thực thi."));
                    continue;
                }

                await ReportAsync("extracting_document", index, entries.Count, $"{archiveName}/{relative}", progress, ct);
                var tempPath = Path.Combine(Path.GetTempPath(), $"letslearn-entry-{Guid.NewGuid():N}{extension}");
                try
                {
                    var hash = await CopyZipEntryBoundedAsync(entry, tempPath, addExpandedBytes, getExpandedBytes, ct);
                    if (!seenContentHashes.Add(hash))
                    {
                        documents.Add(new AssignmentExtractionDocument
                        {
                            DocumentId = StableId(sourceId, relative), SourceId = sourceId, FileName = Path.GetFileName(relative),
                            RelativePath = $"{archiveName}/{relative}", FileType = extension.TrimStart('.'), ContentHash = hash,
                            Status = "duplicate", ErrorCode = "duplicate_content", ErrorMessage = "Nội dung trùng với tài liệu khác trong bài nộp."
                        });
                        continue;
                    }
                    await VerifySignatureAsync(tempPath, extension, ct);
                    await ProcessDocumentAsync(tempPath, Path.GetFileName(relative), $"{archiveName}/{relative}", sourceId,
                        hash, documents, segments, getOcrPages, setOcrPages, progress, ct);
                }
                catch (AssignmentSubmissionExtractionException ex) when (ex.ManifestJson == null)
                {
                    documents.Add(NewDocument(sourceId, archiveName, relative, extension, "failed", ex.Code, ex.Message));
                }
                catch (InvalidDataException)
                {
                    documents.Add(NewDocument(sourceId, archiveName, relative, extension, "failed", "document_corrupt", "Tài liệu bị hỏng hoặc không thể đọc."));
                }
                finally { DeleteFile(tempPath); }
                }
            }
        }

        private async Task ProcessDocumentAsync(
            string path, string fileName, string relativePath, Guid sourceId, string hash,
            List<AssignmentExtractionDocument> documents, List<AssignmentExtractionSegment> segments,
            Func<int> getOcrPages, Action<int> setOcrPages,
            Func<AssignmentExtractionProgress, CancellationToken, Task>? progress, CancellationToken ct)
        {
            var extension = Path.GetExtension(fileName).ToLowerInvariant();
            var documentId = StableId(sourceId, relativePath);
            var localSegments = new List<AssignmentExtractionSegment>();
            var warnings = new List<string>();
            var pages = new List<int>();
            if (extension == ".pdf")
            {
                using var pdf = PdfDocument.Open(path);
                if (pdf.NumberOfPages > _settings.MaxPdfPages)
                    throw new AssignmentSubmissionExtractionException("pdf_page_limit_exceeded", $"PDF vượt giới hạn {_settings.MaxPdfPages} trang.");
                foreach (var page in pdf.GetPages())
                {
                    ct.ThrowIfCancellationRequested();
                    await ReportAsync("extracting_page", page.Number, pdf.NumberOfPages, relativePath, progress, ct);
                    var directText = Normalize(page.Text);
                    var hasImages = page.NumberOfImages > 0;
                    if (string.IsNullOrWhiteSpace(directText) && !hasImages)
                    {
                        pages.Add(page.Number);
                        localSegments.Add(new AssignmentExtractionSegment
                        {
                            SourceId = sourceId, DocumentId = documentId, FileName = fileName, RelativePath = relativePath,
                            FileType = "pdf", PageNumber = page.Number, Text = string.Empty,
                            ExtractionMethod = "direct_text", Quality = "blank", Warnings = new[] { "blank_page" }
                        });
                        continue;
                    }

                    var needsOcr = hasImages || directText.Length < 40;
                    if (!needsOcr)
                    {
                        pages.Add(page.Number);
                        localSegments.Add(new AssignmentExtractionSegment
                        {
                            SourceId = sourceId, DocumentId = documentId, FileName = fileName, RelativePath = relativePath,
                            FileType = "pdf", PageNumber = page.Number, Text = directText, ExtractionMethod = "direct_text"
                        });
                        continue;
                    }

                    if (getOcrPages() >= _settings.MaxOcrPages)
                        throw new AssignmentSubmissionExtractionException("ocr_page_limit_exceeded", $"Bài nộp vượt giới hạn {_settings.MaxOcrPages} trang OCR.");
                    setOcrPages(getOcrPages() + 1);
                    await ReportAsync("ocr_page", getOcrPages(), _settings.MaxOcrPages, relativePath, progress, ct);
                    PdfOcrResult ocr;
                    try { ocr = await _ocrProvider.RecognizePageAsync(path, page.Number, ct); }
                    catch (InvalidOperationException ex)
                    {
                        var code = ex.Message is "ocr_not_configured" or "ocr_unavailable" ? "ocr_unavailable" : "ocr_failed";
                        throw new AssignmentSubmissionExtractionException(code, "Không thể OCR trang PDF. Cấu hình Poppler/Tesseract hoặc thử lại sau.", ex);
                    }
                    var recognized = Normalize(ocr.Text);
                    if (string.IsNullOrWhiteSpace(recognized))
                        throw new AssignmentSubmissionExtractionException("ocr_no_text", $"Không nhận dạng được nội dung ở trang {page.Number}.");
                    var segmentWarnings = new List<string>();
                    var lowConfidence = ocr.Confidence.HasValue && ocr.Confidence.Value < _settings.MinimumOcrConfidence;
                    if (lowConfidence)
                    {
                        segmentWarnings.Add("low_ocr_confidence");
                        warnings.Add($"low_ocr_confidence_page_{page.Number}");
                    }
                    if (hasImages && !string.IsNullOrWhiteSpace(directText))
                        segmentWarnings.Add("mixed_text_and_image_ocr_full_page");
                    pages.Add(page.Number);
                    localSegments.Add(new AssignmentExtractionSegment
                    {
                        SourceId = sourceId, DocumentId = documentId, FileName = fileName, RelativePath = relativePath,
                        FileType = "pdf", PageNumber = page.Number, Text = recognized, ExtractionMethod = "ocr",
                        Quality = lowConfidence ? "low" : segmentWarnings.Count == 0 ? "good" : "warning",
                        OcrConfidence = ocr.Confidence, Warnings = segmentWarnings
                    });
                    if (lowConfidence)
                    {
                        segments.AddRange(localSegments);
                        throw new AssignmentSubmissionExtractionException("ocr_low_confidence", $"Cháº¥t lÆ°á»£ng OCR trang {page.Number} tháº¥p hÆ¡n ngÆ°á»¡ng cho phÃ©p.");
                    }
                }
            }
            else
            {
                var extracted = await _documentTextExtractor.ExtractAsync(fileName, path, ct);
                var text = Normalize(extracted.Text);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    localSegments.Add(new AssignmentExtractionSegment
                    {
                        SourceId = sourceId, DocumentId = documentId, FileName = fileName, RelativePath = relativePath,
                        FileType = extension.TrimStart('.'), Text = text, ExtractionMethod = "direct_text"
                    });
                }
            }

            if (!localSegments.Any(segment => !string.IsNullOrWhiteSpace(segment.Text)))
                throw new AssignmentSubmissionExtractionException("empty_extracted_text", "Không tìm thấy văn bản trong tài liệu.");
            segments.AddRange(localSegments);
            documents.Add(new AssignmentExtractionDocument
            {
                DocumentId = documentId, SourceId = sourceId, FileName = fileName, RelativePath = relativePath,
                FileType = extension.TrimStart('.'), ContentHash = hash, Status = "succeeded", Warnings = warnings,
                Pages = pages
            });
        }

        private async Task<string> DownloadAsync(Uri uri, string extension, CancellationToken ct)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(_settings.DownloadTimeoutSeconds));
            var client = _httpClientFactory.CreateClient(HttpClientName);
            try
            {
                using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (response.StatusCode is >= HttpStatusCode.MovedPermanently and <= HttpStatusCode.PermanentRedirect)
                    throw new AssignmentSubmissionExtractionException("storage_redirect_rejected", "Nguồn lưu trữ trả về redirect; không tải theo URL chuyển hướng.");
                if (!response.IsSuccessStatusCode)
                    throw new AssignmentSubmissionExtractionException("stored_file_unavailable", "Không thể tải tệp bài nộp từ Cloudinary.");
                if (response.Content.Headers.ContentLength is long length && length > MaxFileBytes())
                    throw new AssignmentSubmissionExtractionException("file_too_large", "Tệp tải lên vượt giới hạn 25 MB.");

                var path = Path.Combine(Path.GetTempPath(), $"letslearn-source-{Guid.NewGuid():N}{extension}");
                try
                {
                    await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
                    await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                    var buffer = new byte[81920];
                    var total = 0L;
                    int read;
                    while ((read = await input.ReadAsync(buffer.AsMemory(), timeout.Token)) > 0)
                    {
                        total += read;
                        if (total > MaxFileBytes()) throw new AssignmentSubmissionExtractionException("file_too_large", "Tệp tải lên vượt giới hạn 25 MB.");
                        await output.WriteAsync(buffer.AsMemory(0, read), timeout.Token);
                    }
                    if (total == 0) throw new AssignmentSubmissionExtractionException("empty_file", "Tệp bài nộp rỗng.");
                    return path;
                }
                catch { DeleteFile(path); throw; }
            }
            catch (AssignmentSubmissionExtractionException) { throw; }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new AssignmentSubmissionExtractionException("stored_file_timeout", "Tải tệp từ kho lưu trữ vượt quá thời gian cho phép.");
            }
            catch (HttpRequestException ex)
            {
                throw new AssignmentSubmissionExtractionException("stored_file_unavailable", "Không thể tải tệp bài nộp từ Cloudinary.", ex);
            }
        }

        private async Task<string> CopyZipEntryBoundedAsync(ZipArchiveEntry entry, string targetPath, Action<long> addBytes, Func<long> getBytes, CancellationToken ct)
        {
            if (entry.Length > MaxExpandedFileBytes()) throw new AssignmentSubmissionExtractionException("expanded_file_limit_exceeded", "Tài liệu sau giải nén vượt giới hạn 25 MB.");
            if (entry.CompressedLength == 0 && entry.Length > 0 || entry.CompressedLength > 0 && entry.Length / (double)entry.CompressedLength > 1000)
                throw new AssignmentSubmissionExtractionException("zip_suspicious_compression_ratio", "ZIP có tỷ lệ nén bất thường và đã bị từ chối.");
            await using var input = entry.Open();
            await using var output = new FileStream(targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long copied = 0;
            int read;
            while ((read = await input.ReadAsync(buffer.AsMemory(), ct)) > 0)
            {
                copied += read;
                if (copied > MaxExpandedFileBytes() || getBytes() + read > MaxExpandedZipBytes())
                    throw new AssignmentSubmissionExtractionException("zip_expanded_size_limit_exceeded", "Dữ liệu sau giải nén vượt giới hạn 100 MB.");
                addBytes(read);
                hash.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), ct);
            }
            if (copied != entry.Length) throw new InvalidDataException("ZIP entry length does not match actual bytes.");
            return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        }

        private void ValidateZipEntry(ZipArchiveEntry entry)
        {
            var path = NormalizeZipPath(entry.FullName);
            var normalizedPath = IsDirectory(entry) ? path.TrimEnd('/') : path;
            var pathSegments = normalizedPath.Split('/');
            if (path.Length == 0 || path.StartsWith("/", StringComparison.Ordinal) || Path.IsPathRooted(path)
                || pathSegments.Any(segment => string.IsNullOrWhiteSpace(segment) || segment is ".." or ".")
                || path.Contains(':') || path.Contains('\0'))
                throw new AssignmentSubmissionExtractionException("zip_path_invalid", "ZIP chứa đường dẫn không hợp lệ.");
            var unixType = (entry.ExternalAttributes >> 16) & 0xF000;
            var windowsAttributes = (FileAttributes)(entry.ExternalAttributes & 0xFFFF);
            if (unixType == 0xA000 || windowsAttributes.HasFlag(FileAttributes.ReparsePoint))
                throw new AssignmentSubmissionExtractionException("zip_symlink_unsupported", "ZIP chứa symbolic link; tệp đã bị từ chối.");
        }

        private Uri ValidateStoredUrl(string? rawUrl, string expectedExtension)
        {
            if (string.IsNullOrWhiteSpace(_cloudName) || !Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri)
                || uri.Scheme != Uri.UriSchemeHttps || !string.Equals(uri.Host, "res.cloudinary.com", StringComparison.OrdinalIgnoreCase)
                || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
                throw new AssignmentSubmissionExtractionException("invalid_storage_reference", "Tệp không trỏ tới kho Cloudinary được cấu hình.");
            var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
            if (segments.Length < 6 || !string.Equals(segments[0], _cloudName, StringComparison.Ordinal)
                || !string.Equals(segments[1], "raw", StringComparison.Ordinal) || !string.Equals(segments[2], "upload", StringComparison.Ordinal)
                || !segments.Skip(4).Any(segment => segment == "LetsLearn")
                || segments.Any(segment => segment is "." or ".." || segment.Contains('/') || segment.Contains('\\'))
                || !string.Equals(Path.GetExtension(segments[^1]), expectedExtension, StringComparison.OrdinalIgnoreCase))
                throw new AssignmentSubmissionExtractionException("invalid_storage_reference", "Đường dẫn tệp không khớp kho lưu trữ bài nộp đã cấp.");
            return uri;
        }

        private static async Task VerifySignatureAsync(string path, string extension, CancellationToken ct)
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 8, useAsync: true);
            var header = new byte[8];
            var read = await stream.ReadAsync(header.AsMemory(), ct);
            var valid = extension switch
            {
                ".pdf" => read >= 5 && header.Take(5).SequenceEqual(new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2d }),
                ".zip" or ".docx" => read >= 4 && header[0] == 0x50 && header[1] == 0x4b
                    && ((header[2] == 0x03 && header[3] == 0x04) || (header[2] == 0x05 && header[3] == 0x06) || (header[2] == 0x07 && header[3] == 0x08)),
                ".txt" => read > 0 && !header.Take(read).Contains((byte)0),
                _ => false
            };
            if (!valid) throw new AssignmentSubmissionExtractionException("file_type_mismatch", "Nội dung tệp không khớp với định dạng được khai báo.");
        }

        private static string BuildPromptText(IEnumerable<AssignmentExtractionSegment> segments) => string.Join("\n\n", segments
            .Where(segment => !string.IsNullOrWhiteSpace(segment.Text))
            .Select(segment => segment.Text));

        private static string Normalize(string? text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var normalized = text.Normalize(NormalizationForm.FormC).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
            return string.Join('\n', normalized.Split('\n').Select(line => string.Join(' ', line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))).Trim();
        }

        private static string NormalizeZipPath(string path) => path.Replace('\\', '/').Normalize(NormalizationForm.FormC);
        private static string SafeDisplayName(string? name) => Path.GetFileName((name ?? "submission").Replace('\\', '/')).Normalize(NormalizationForm.FormC);
        private static bool IsDirectory(ZipArchiveEntry entry) => entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');
        private static bool IsSystemEntry(string path) => path.Equals(".DS_Store", StringComparison.OrdinalIgnoreCase)
            || path.Split('/').Any(part => part.Equals("__MACOSX", StringComparison.OrdinalIgnoreCase) || part.Equals(".DS_Store", StringComparison.OrdinalIgnoreCase));
        private static bool IsSupported(string extension) => extension.ToLowerInvariant() is ".pdf" or ".docx" or ".txt";
        private static string ComputeHash(string path)
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }
        private static bool TryRegisterHash(string path, HashSet<string> hashes, out string hash)
        {
            hash = ComputeHash(path);
            return hashes.Add(hash);
        }
        private static Guid StableId(Guid sourceId, string path)
        {
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{sourceId:D}:{path.Normalize(NormalizationForm.FormC)}"));
            return new Guid(bytes.AsSpan(0, 16));
        }
        private static AssignmentExtractionDocument NewDocument(Guid sourceId, string archive, string relative, string extension, string status, string code, string message) => new()
        {
            DocumentId = StableId(sourceId, relative), SourceId = sourceId, FileName = Path.GetFileName(relative),
            RelativePath = string.IsNullOrEmpty(archive) ? relative : $"{archive}/{relative}", FileType = extension.TrimStart('.'), Status = status,
            ErrorCode = code, ErrorMessage = message
        };
        private AssignmentSubmissionExtractionException Failure(
            string code, string message, IEnumerable<AssignmentExtractionDocument> documents,
            Exception? inner = null, IEnumerable<AssignmentExtractionSegment>? segments = null) =>
            new(code, message, inner, JsonSerializer.Serialize(new
            {
                extractorVersion = ExtractorVersion,
                ocrEngine = _ocrProvider.GetType().Name,
                ocrEngineVersion = _ocrEngineVersion,
                ocrLanguages = _ocrLanguages,
                documents,
                segments = segments ?? Array.Empty<AssignmentExtractionSegment>()
            }, JsonOptions));
        private static async Task ReportAsync(string stage, int? current, int? total, string? path,
            Func<AssignmentExtractionProgress, CancellationToken, Task>? callback, CancellationToken ct)
        {
            if (callback != null) await callback(new AssignmentExtractionProgress { Stage = stage, Current = current, Total = total, RelativePath = path }, ct);
        }
        private long MaxFileBytes() => (long)_settings.MaxUploadFileSizeMb * 1024 * 1024;
        private long MaxExpandedZipBytes() => (long)_settings.MaxExpandedZipMb * 1024 * 1024;
        private long MaxExpandedFileBytes() => (long)_settings.MaxExpandedFileMb * 1024 * 1024;
        private static int Positive(string? configured, int fallback) => int.TryParse(configured, out var value) && value > 0 ? value : fallback;
        private static void DeleteFile(string path) { try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }
}

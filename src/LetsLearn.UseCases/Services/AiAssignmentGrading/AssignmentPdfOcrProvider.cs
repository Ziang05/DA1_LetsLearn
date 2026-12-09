using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Extensions.Configuration;

namespace LetsLearn.UseCases.Services.AiAssignmentGrading
{
    public sealed record PdfOcrResult(string Text, decimal? Confidence);

    public interface IAssignmentPdfOcrProvider
    {
        Task<PdfOcrResult> RecognizePageAsync(string pdfPath, int pageNumber, CancellationToken ct = default);
    }

    /// <summary>
    /// Runs the locally installed Poppler and Tesseract executables. No student document is sent to a hosted OCR service.
    /// Both executable locations and OCR languages are configurable so deployments can replace the provider.
    /// </summary>
    public sealed class TesseractAssignmentPdfOcrProvider : IAssignmentPdfOcrProvider
    {
        private readonly string _renderer;
        private readonly string _tesseract;
        private readonly string _languages;
        private readonly bool _enabled;
        private readonly int _timeoutSeconds;
        private readonly SemaphoreSlim _ocrSlots;

        public TesseractAssignmentPdfOcrProvider(IConfiguration configuration)
        {
            _renderer = configuration["AIGrading:Extraction:PdfRendererPath"] ?? "pdftoppm";
            _tesseract = configuration["AIGrading:Extraction:TesseractPath"] ?? "tesseract";
            _languages = configuration["AIGrading:Extraction:OcrLanguages"] ?? "vie+eng";
            _enabled = bool.TryParse(configuration["AIGrading:Extraction:OcrEnabled"], out var enabled) && enabled;
            _timeoutSeconds = int.TryParse(configuration["AIGrading:Extraction:OcrTimeoutSeconds"], out var timeout) && timeout > 0
                ? Math.Clamp(timeout, 5, 300)
                : 60;
            var concurrency = int.TryParse(configuration["AIGrading:Extraction:MaxOcrConcurrency"], out var configured) && configured > 0
                ? Math.Clamp(configured, 1, 8)
                : 2;
            _ocrSlots = new SemaphoreSlim(concurrency, concurrency);
        }

        public async Task<PdfOcrResult> RecognizePageAsync(string pdfPath, int pageNumber, CancellationToken ct = default)
        {
            if (!_enabled)
                throw new InvalidOperationException("ocr_not_configured");

            await _ocrSlots.WaitAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(_timeoutSeconds));
            var token = timeout.Token;
            var directory = Path.Combine(Path.GetTempPath(), $"letslearn-ocr-{Guid.NewGuid():N}");
            var prefix = Path.Combine(directory, "page");
            var imagePath = prefix + ".png";
            try
            {
                Directory.CreateDirectory(directory);
                await RunAsync(_renderer, new[] { "-f", pageNumber.ToString(CultureInfo.InvariantCulture), "-l", pageNumber.ToString(CultureInfo.InvariantCulture), "-r", "180", "-png", "-singlefile", pdfPath, prefix }, token);
                if (!File.Exists(imagePath) || new FileInfo(imagePath).Length == 0)
                    throw new InvalidOperationException("ocr_render_failed");

                var tsv = await RunAsync(_tesseract, new[] { imagePath, "stdout", "-l", _languages, "--psm", "3", "tsv" }, token);
                return ParseTsv(tsv);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw new InvalidOperationException("ocr_timeout");
            }
            catch (InvalidOperationException)
            {
                throw;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new InvalidOperationException("ocr_unavailable", ex);
            }
            finally
            {
                try { Directory.Delete(directory, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                _ocrSlots.Release();
            }
        }

        private static async Task<string> RunAsync(string executable, IEnumerable<string> arguments, CancellationToken ct)
        {
            var startInfo = new ProcessStartInfo(executable)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
            using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            try
            {
                if (!process.Start()) throw new InvalidOperationException("ocr_unavailable");
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                throw new InvalidOperationException("ocr_unavailable", ex);
            }

            using var registration = ct.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            });
            var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
            var stderrTask = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            var stdout = await stdoutTask;
            _ = await stderrTask;
            if (process.ExitCode != 0) throw new InvalidOperationException("ocr_process_failed");
            return stdout;
        }

        private static PdfOcrResult ParseTsv(string tsv)
        {
            var lines = tsv.Split('\n');
            var text = new StringBuilder();
            var confidence = new List<decimal>();
            foreach (var line in lines.Skip(1))
            {
                var columns = line.TrimEnd('\r').Split('\t', 12);
                if (columns.Length < 12 || columns[0] != "5") continue;
                var value = columns[11].Trim();
                if (value.Length == 0) continue;
                if (text.Length > 0) text.Append(' ');
                text.Append(value);
                if (decimal.TryParse(columns[10], NumberStyles.Float, CultureInfo.InvariantCulture, out var score) && score >= 0)
                    confidence.Add(score);
            }

            decimal? average = confidence.Count == 0 ? null : confidence.Average();
            return new PdfOcrResult(text.ToString().Normalize(NormalizationForm.FormC), average);
        }
    }
}

using System.Diagnostics;

namespace RowadUmrahSystem.Web.Services.Ocr
{
    /// <summary>
    /// Writes a warning in the logs at startup when the OCR cannot work: Tesseract missing, "eng" or "ara" missing,
    /// or "OcrData/mrz.traineddata" absent. It never stops the application.
    /// </summary>
    public sealed class OcrStartupCheck : IHostedService
    {
        private readonly IConfiguration _configuration;
        private readonly IWebHostEnvironment _environment;
        private readonly ILogger<OcrStartupCheck> _logger;

        public OcrStartupCheck(IConfiguration configuration, IWebHostEnvironment environment, ILogger<OcrStartupCheck> logger)
        {
            _configuration = configuration;
            _environment = environment;
            _logger = logger;
        }

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            try
            {
                await CheckAsync(cancellationToken);
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "The OCR startup check failed; the application starts anyway.");
            }
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        private async Task CheckAsync(CancellationToken cancellationToken)
        {
            string model = _configuration["Tesseract:MrzModel"] ?? Path.Combine(_environment.ContentRootPath, "OcrData", "mrz.traineddata");
            if (!File.Exists(model)) _logger.LogWarning("OCR: MRZ model not found at {Path}. Passports will be read less reliably.", model);

            string executable = _configuration["Tesseract:ExecutablePath"] ?? "tesseract";
            var startInfo = new ProcessStartInfo(executable)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add("--list-langs");

            string text;
            try
            {
                using var process = Process.Start(startInfo)!;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                var output = process.StandardOutput.ReadToEndAsync();
                var error = process.StandardError.ReadToEndAsync();
                await process.WaitForExitAsync(timeout.Token);
                text = await output + "\n" + await error;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                _logger.LogWarning("OCR: Tesseract was not found ({Executable}). Passport and ID reading will not work.", executable);
                return;
            }

            var languages = text.Split('\n').Select(line => line.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (string language in new[] { "eng", "ara" })
                if (!languages.Contains(language))
                    _logger.LogWarning("OCR: Tesseract language '{Language}' is missing (found: {Found}). Check TESSDATA_PREFIX and the tessdata folder.", language, string.Join(", ", languages.Where(l => l.Length is >= 3 and <= 12 && !l.Contains(' '))));
        }
    }
}

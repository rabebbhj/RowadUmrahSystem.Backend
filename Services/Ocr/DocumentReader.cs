using System.Diagnostics;
using Docnet.Core;
using Docnet.Core.Models;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace RowadUmrahSystem.Web.Services.Ocr
{
    /// <summary>
    /// Opens a document (photo, scan or PDF), improves the picture and reads it with Tesseract:
    /// first the MRZ strip alone, then the page around it, straightened.
    /// </summary>
    public sealed class DocumentReader
    {
        // Longest side kept in memory: enough for 300 DPI, bounded for very large scans.
        private const int MaxSide = 3400;
        private static readonly TimeSpan ProcessTimeout = TimeSpan.FromSeconds(25);
        private static readonly TimeSpan MrzBudget = TimeSpan.FromSeconds(20);
        // Tesseract uses one core per process: no more processes than cores for the whole site.
        private static readonly SemaphoreSlim Slots = new(Math.Max(2, Environment.ProcessorCount));

        private readonly string _executable;
        private readonly string? _mrzModel;

        /// <param name="executable">Tesseract program.</param>
        /// <param name="mrzModel">Path of "mrz.traineddata", trained on the OCR-B characters of the MRZ; English is used without it.</param>
        public DocumentReader(string executable, string? mrzModel)
        {
            _executable = executable;
            _mrzModel = mrzModel != null && File.Exists(mrzModel) ? mrzModel : null;
        }

        /// <summary>MRZ found on a page: the values, the page turned upright, and where the strip is.</summary>
        public sealed record MrzResult(MrzData Data, OcrImage Upright, OcrImage.Strip Strip, int Turns);

        public static List<OcrImage> Load(string path)
        {
            if (string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase)) return LoadPdf(path);

            using var image = Image.Load<Rgb24>(path);
            // Phones store the photo sideways with a rotation flag.
            image.Mutate(context => context.AutoOrient());
            var pixels = new byte[image.Width * image.Height];
            for (int y = 0; y < image.Height; y++)
                for (int x = 0; x < image.Width; x++)
                    pixels[y * image.Width + x] = OcrImage.Ink(image[x, y].R, image[x, y].G, image[x, y].B);
            return new List<OcrImage> { Limit(new OcrImage(image.Width, image.Height, pixels)) };
        }

        private static List<OcrImage> LoadPdf(string path)
        {
            var pages = new List<OcrImage>();
            // The page is fitted in this box, whatever its size in points (a photo saved as PDF can be huge).
            using var document = DocLib.Instance.GetDocReader(path, new PageDimensions(2400, MaxSide));
            for (int index = 0; index < Math.Min(document.GetPageCount(), 3); index++)
            {
                using var page = document.GetPageReader(index);
                int width = page.GetPageWidth(), height = page.GetPageHeight();
                byte[] pixels = page.GetImage();
                if (width > 0 && height > 0 && pixels.Length >= width * height * 4) pages.Add(Limit(OcrImage.FromBgra(width, height, pixels)));
            }
            if (pages.Count == 0) throw new InvalidOperationException("ملف PDF لا يحتوي على صفحات قابلة للقراءة.");
            return pages;
        }

        private static OcrImage Limit(OcrImage image) => image.Scale(Math.Min(1, (double)MaxSide / Math.Max(image.Width, image.Height)));

        /// <summary>
        /// Looks for the MRZ in the four directions. Each strip is read with several treatments of the
        /// picture until the check digits agree, so a dark, blurred or shaded photo gets more attempts.
        /// </summary>
        public async Task<MrzResult?> ReadMrzAsync(OcrImage image, Func<IEnumerable<string>, MrzData?> parse)
        {
            var watch = Stopwatch.StartNew();
            var candidates = new List<(OcrImage Upright, OcrImage.Strip Strip, int Turns, List<string> Readings)>();
            for (int turns = 0; turns < 4; turns++)
            {
                var upright = image.Rotate(turns);
                foreach (var strip in upright.FindTextStrips()) candidates.Add((upright, strip, turns, new List<string>()));
                // Strip not detected (very low contrast): the bottom of the page, where an MRZ always is.
                if (turns == 0) candidates.Add((upright, new OcrImage.Strip(upright.Width / 2.0, upright.Height * 0.84, upright.Width, upright.Height * 0.32, 0, 0), 0, new List<string>()));
            }
            // Strips made of two or three long lines first.
            candidates = candidates.OrderByDescending(item => item.Strip.Lines).ThenBy(item => item.Turns % 2).ToList();

            (MrzData Data, int Index)? best = null;
            for (int treatment = 0; treatment < Treatments.Length; treatment++)
            {
                // After the first pass, only the strips that look like an MRZ are worth other attempts.
                var selected = Enumerable.Range(0, candidates.Count);
                if (treatment > 0) selected = selected.Where(i => MrzLikeness(candidates[i].Readings) >= 6).OrderByDescending(i => MrzLikeness(candidates[i].Readings)).Take(treatment < 3 ? 3 : 2);
                if (best != null) selected = new[] { best.Value.Index };

                // Several strips at a time: the search is over as soon as one of them gives an MRZ.
                foreach (var batch in selected.Chunk(3))
                {
                    if (watch.Elapsed > MrzBudget) break;
                    int current = treatment;
                    var texts = await Task.WhenAll(batch.Select(i =>
                        Task.Run(() => RunTesseractAsync(Treatments[current](candidates[i].Upright, candidates[i].Strip), "eng", "6", true))));
                    for (int j = 0; j < batch.Length; j++) candidates[batch[j]].Readings.Add(texts[j]);

                    var hits = batch.Select(i => (Data: parse(candidates[i].Readings), Index: i)).Where(hit => hit.Data != null)
                        .OrderByDescending(hit => hit.Data!.ValidCount).ToList();
                    if (hits.Count == 0) continue;
                    best = (hits[0].Data!, hits[0].Index);
                    var data = best.Value.Data;
                    // Names have no check digit: three identical readings are needed.
                    if ((data.IsComplete || (data.CivilId.Length > 0 && data.ValidCount >= 2)) && data.NameVotes >= 3) return Result();
                    break;
                }
                if (watch.Elapsed > MrzBudget) break;
            }
            return best == null ? null : Result();

            MrzResult Result() => new(best!.Value.Data, candidates[best.Value.Index].Upright, candidates[best.Value.Index].Strip, candidates[best.Value.Index].Turns);
        }

        // Different scales on purpose: a character misread at one size is usually right at another.
        private static readonly Func<OcrImage, OcrImage.Strip, OcrImage>[] Treatments =
        {
            (image, strip) => Cut(image, strip, 1400).Normalize(45).Pad(20),
            (image, strip) => Cut(image, strip, 1100).Normalize(35).Pad(20),
            (image, strip) => Cut(image, strip, 1700).Normalize(55).Sharpen(3, 1.2).Pad(20),
            (image, strip) => Cut(image, strip, 1400).Normalize(45).Binarize().Pad(20),
            (image, strip) => Cut(image, strip, 1500).Sharpen(5, 3).Normalize(50).Pad(20),
            (image, strip) => Cut(image, strip, 1250).Normalize(20).Blur(1).Pad(20),
            (image, strip) => Cut(image, strip, 2000).Sharpen(8, 4).Normalize(60).Blur(1).Pad(20)
        };

        private static OcrImage Cut(OcrImage image, OcrImage.Strip strip, int width) =>
            image.CropStraight(strip.CenterX, strip.CenterY, strip.Width, strip.Height, strip.Angle, width);

        private static double MrzLikeness(List<string> readings) => readings.SelectMany(MrzParser.Lines)
            .Where(line => line.Length >= 20)
            .Select(line => line.Count(c => c == '<') + (line.Contains("<<") ? 4 : 0) + (System.Text.RegularExpressions.Regex.IsMatch(line, "[0-9]{6}.{1,3}[0-9]{6}") ? 6 : 0))
            .DefaultIfEmpty(0).Max();

        /// <summary>Reads the printed part above the MRZ, straightened and without the facing page.</summary>
        public async Task<OcrPage> ReadPageAboveMrzAsync(MrzResult mrz, double heightRatio, string language)
        {
            var strip = mrz.Strip;
            double height = strip.Width * heightRatio, offset = height / 2 - strip.Height * 0.4;
            // "Up" in the tilted picture.
            double x = strip.CenterX + Math.Sin(strip.Angle) * offset, y = strip.CenterY - Math.Cos(strip.Angle) * offset;
            var page = mrz.Upright.CropStraight(x, y, strip.Width * 1.1, height, strip.Angle, 2100);
            return await ReadWordsAsync(page.Normalize(60), language);
        }

        /// <summary>Reads a whole page without MRZ, trying the other directions when few known words are found.</summary>
        public async Task<OcrPage> ReadWholePageAsync(OcrImage image, string language, Func<OcrPage, int> score, int enough)
        {
            OcrPage? best = null;
            int bestScore = -1;
            foreach (int turns in new[] { 0, 1, 3, 2 })
            {
                var upright = image.Rotate(turns);
                double factor = Math.Clamp(1700.0 / Math.Min(upright.Width, upright.Height * 1.6), 0.3, 4.5);
                factor = Math.Min(factor, 4200.0 / Math.Max(upright.Width, upright.Height));
                var strips = upright.FindTextStrips();
                double angle = strips.Count > 0 && Math.Abs(strips[0].Angle) > 0.012 ? strips[0].Angle : 0;
                var straight = upright.CropStraight(upright.Width / 2.0, upright.Height / 2.0, upright.Width, upright.Height, angle, (int)(upright.Width * factor));
                var page = await ReadWordsAsync(straight.Normalize((int)Math.Clamp(28 * factor, 30, 70)), language);
                int value = score(page);
                if (value > bestScore) { best = page; bestScore = value; }
                if (bestScore >= enough) break;
            }
            return best!;
        }

        private async Task<OcrPage> ReadWordsAsync(OcrImage image, string language)
        {
            // Automatic layout, and sparse text for the isolated values of a form.
            var outputs = await Task.WhenAll(
                RunTesseractAsync(image, language, "11", false),
                RunTesseractAsync(image, language, "4", false),
                // With two languages, a Latin word is sometimes read as Arabic letters.
                language == "eng" ? Task.FromResult(string.Empty) : RunTesseractAsync(image, "eng", "11", false));
            var words = OcrPage.ParseTsv(outputs[0]);
            var others = OcrPage.ParseTsv(outputs[1])
                .Concat(OcrPage.ParseTsv(outputs[2]).Where(word => word.Confidence > 55 && System.Text.RegularExpressions.Regex.IsMatch(word.Text, "^[A-Za-z0-9/:.\\-]{2,}$")));
            foreach (var word in others)
            {
                // The other passes only add words, or replace the ones they read with more certainty.
                var same = words.Where(other => Overlap(other, word) > 0.5).ToList();
                if (same.Count > 1 || same.Any(other => other.Confidence >= word.Confidence)) continue;
                foreach (var other in same) words.Remove(other);
                words.Add(word);
            }
            return new OcrPage(words.Where(word => word.Height < 160));

            static double Overlap(OcrPage.Word a, OcrPage.Word b)
            {
                double w = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left), h = Math.Min(a.Top + a.Height, b.Top + b.Height) - Math.Max(a.Top, b.Top);
                return w <= 0 || h <= 0 ? 0 : w * h / Math.Min((double)a.Width * a.Height, (double)b.Width * b.Height);
            }
        }

        private async Task<string> RunTesseractAsync(OcrImage image, string language, string mode, bool mrz)
        {
            string path = Path.Combine(Path.GetTempPath(), $"rowad-ocr-{Guid.NewGuid():N}.pgm");
            await Slots.WaitAsync();
            try
            {
                await image.SavePgmAsync(path);
                var arguments = new List<string> { path, "stdout", "-l", language, "--oem", "1", "--psm", mode, "--dpi", "300" };
                if (mrz)
                {
                    if (_mrzModel != null)
                    {
                        arguments[3] = Path.GetFileNameWithoutExtension(_mrzModel);
                        arguments.AddRange(new[] { "--tessdata-dir", Path.GetDirectoryName(Path.GetFullPath(_mrzModel))! });
                    }
                    // Only the characters an MRZ can contain, and no dictionary: these are not words.
                    foreach (string option in new[] { "tessedit_char_whitelist=ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789<", "load_system_dawg=0", "load_freq_dawg=0" })
                        arguments.AddRange(new[] { "-c", option });
                }
                else
                {
                    // A parameter, not the "tsv" config file: it does not depend on tessdata/configs.
                    arguments.AddRange(new[] { "-c", "tessedit_create_tsv=1" });
                }
                string output = await RunAsync(arguments);
                if (!mrz && output.Trim().Length > 0 && !output.TrimStart().StartsWith("level", StringComparison.Ordinal))
                    throw new InvalidOperationException("Tesseract did not return TSV output (expected a header starting with \"level\"). Check the Tesseract installation and its tessdata folder.");
                return output;
            }
            finally
            {
                Slots.Release();
                try { File.Delete(path); } catch (IOException) { /* The system cleans its temporary folder. */ }
            }
        }

        private async Task<string> RunAsync(List<string> arguments)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = _executable,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                // Without this, Arabic is lost on a server whose console is not UTF-8.
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (string argument in arguments) startInfo.ArgumentList.Add(argument);
            startInfo.Environment["OMP_THREAD_LIMIT"] = "1";

            using var process = new Process { StartInfo = startInfo };
            try
            {
                process.Start();
            }
            catch (System.ComponentModel.Win32Exception exception)
            {
                throw new InvalidOperationException("Tesseract OCR is not installed.", exception);
            }

            // Both outputs are read together: reading one after the other can block for ever.
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(ProcessTimeout);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(true);
                return string.Empty;
            }
            if (process.ExitCode != 0) throw new InvalidOperationException($"Tesseract OCR failed: {(await error).Trim()}");
            return await output;
        }
    }
}

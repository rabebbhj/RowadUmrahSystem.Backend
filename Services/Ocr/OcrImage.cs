namespace RowadUmrahSystem.Web.Services.Ocr
{
    /// <summary>
    /// Grey picture and the operations that make a hard-to-read document readable: background and
    /// shadow removal, contrast stretch, sharpening, straightening, search of the MRZ strip.
    /// </summary>
    public sealed class OcrImage
    {
        public OcrImage(int width, int height, byte[] pixels)
        {
            Width = width;
            Height = height;
            Pixels = pixels;
        }

        public int Width { get; }
        public int Height { get; }
        public byte[] Pixels { get; }

        /// <summary>A strip of text lines: centre, size and tilt, in pixels of the source image.</summary>
        public sealed record Strip(double CenterX, double CenterY, double Width, double Height, double Angle, int Lines);

        /// <summary>
        /// Grey level of a colour pixel. The red channel weighs the most: the red watermark «نسخة هويتي» and
        /// the orange and pink backgrounds of the documents fade away, and the black ink stays black.
        /// </summary>
        public static byte Ink(byte red, byte green, byte blue) => (byte)((red * 205 + green * 40 + blue * 11) >> 8);

        /// <summary>BGRA pixels of a PDF page. Transparent areas are paper: they must be white, not black.</summary>
        public static OcrImage FromBgra(int width, int height, byte[] bgra)
        {
            var grey = new byte[width * height];
            for (int i = 0, p = 0; i < grey.Length; i++, p += 4)
            {
                int alpha = bgra[p + 3];
                int value = Ink(bgra[p + 2], bgra[p + 1], bgra[p]);
                grey[i] = (byte)((value * alpha + 255 * (255 - alpha)) / 255);
            }
            return new OcrImage(width, height, grey);
        }

        public OcrImage Rotate(int quarterTurns)
        {
            quarterTurns = ((quarterTurns % 4) + 4) % 4;
            if (quarterTurns == 0) return this;
            int w = quarterTurns == 2 ? Width : Height, h = quarterTurns == 2 ? Height : Width;
            var target = new byte[w * h];
            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    int tx = quarterTurns == 1 ? Height - 1 - y : quarterTurns == 2 ? Width - 1 - x : y;
                    int ty = quarterTurns == 1 ? x : quarterTurns == 2 ? Height - 1 - y : Width - 1 - x;
                    target[ty * w + tx] = Pixels[y * Width + x];
                }
            }
            return new OcrImage(w, h, target);
        }

        public OcrImage Scale(double factor)
        {
            if (Math.Abs(factor - 1) < 0.01) return this;
            int w = Math.Max(1, (int)Math.Round(Width * factor)), h = Math.Max(1, (int)Math.Round(Height * factor));
            // Averaging before a reduction avoids aliasing on thin strokes.
            var source = factor < 0.67 ? Blur((int)Math.Round(0.5 / factor)) : this;
            var target = new byte[w * h];
            Parallel.For(0, h, y =>
            {
                for (int x = 0; x < w; x++)
                    target[y * w + x] = source.Sample((x + 0.5) / factor - 0.5, (y + 0.5) / factor - 0.5);
            });
            return new OcrImage(w, h, target);
        }

        /// <summary>Cuts a tilted rectangle out of the picture and returns it straight, at the requested width.</summary>
        public OcrImage CropStraight(double centerX, double centerY, double width, double height, double angle, int targetWidth)
        {
            double factor = targetWidth / width;
            var source = factor < 0.67 ? Blur((int)Math.Round(0.5 / factor)) : this;
            int w = targetWidth, h = Math.Max(8, (int)Math.Round(height * factor));
            double cos = Math.Cos(angle), sin = Math.Sin(angle);
            var target = new byte[w * h];
            Parallel.For(0, h, y =>
            {
                double v = (y + 0.5) / factor - height / 2;
                for (int x = 0; x < w; x++)
                {
                    double u = (x + 0.5) / factor - width / 2;
                    target[y * w + x] = source.Sample(centerX + u * cos - v * sin, centerY + u * sin + v * cos);
                }
            });
            return new OcrImage(w, h, target);
        }

        private byte Sample(double x, double y)
        {
            x = Math.Clamp(x, 0, Width - 1);
            y = Math.Clamp(y, 0, Height - 1);
            int x0 = (int)x, y0 = (int)y, x1 = Math.Min(x0 + 1, Width - 1), y1 = Math.Min(y0 + 1, Height - 1);
            double fx = x - x0, fy = y - y0;
            double top = Pixels[y0 * Width + x0] * (1 - fx) + Pixels[y0 * Width + x1] * fx;
            double bottom = Pixels[y1 * Width + x0] * (1 - fx) + Pixels[y1 * Width + x1] * fx;
            return (byte)(top * (1 - fy) + bottom * fy + 0.5);
        }

        /// <summary>Box blur, computed with a summed-area table (same cost for any radius).</summary>
        public OcrImage Blur(int radius)
        {
            if (radius < 1) return this;
            var sums = Integral(Pixels, null);
            var target = new byte[Pixels.Length];
            ForEachWindow(radius, (i, a, b, c, d, count) => target[i] = (byte)((sums[d] - sums[b] - sums[c] + sums[a]) / count));
            return new OcrImage(Width, Height, target);
        }

        /// <summary>
        /// Divides by the local paper brightness, which removes shadows, dark photos and faded prints,
        /// then stretches the contrast so that ink is black and paper is white.
        /// </summary>
        public OcrImage Normalize(int radius)
        {
            var mean = Blur(radius);
            // Paper only: the pixels brighter than their neighbourhood.
            var paper = new byte[Pixels.Length];
            var mask = new byte[Pixels.Length];
            for (int i = 0; i < Pixels.Length; i++)
            {
                if (Pixels[i] < mean.Pixels[i]) continue;
                paper[i] = Pixels[i];
                mask[i] = 1;
            }
            var paperSum = Integral(paper, null);
            var maskSum = Integral(mask, null);
            var flat = new byte[Pixels.Length];
            ForEachWindow(radius, (i, a, b, c, d, _) =>
            {
                long count = maskSum[d] - maskSum[b] - maskSum[c] + maskSum[a];
                double level = count > 0 ? (double)(paperSum[d] - paperSum[b] - paperSum[c] + paperSum[a]) / count : 255;
                flat[i] = (byte)Math.Min(255, Pixels[i] * 230.0 / Math.Max(1, level));
            });
            return new OcrImage(Width, Height, Stretch(flat));
        }

        private static byte[] Stretch(byte[] values)
        {
            var histogram = new int[256];
            foreach (byte value in values) histogram[value]++;
            int low = Percentile(histogram, values.Length * 0.015), high = Percentile(histogram, values.Length * 0.55);
            if (high - low < 10) return values;
            var table = new byte[256];
            for (int i = 0; i < 256; i++) table[i] = (byte)Math.Clamp((i - low) * 255.0 / (high - low), 0, 255);
            var target = new byte[values.Length];
            for (int i = 0; i < values.Length; i++) target[i] = table[values[i]];
            return target;
        }

        private static int Percentile(int[] histogram, double count)
        {
            double seen = 0;
            for (int i = 0; i < 256; i++)
            {
                seen += histogram[i];
                if (seen >= count) return i;
            }
            return 255;
        }

        /// <summary>Unsharp mask: recovers the edges of a blurred photo.</summary>
        public OcrImage Sharpen(int radius, double amount)
        {
            var soft = Blur(radius).Blur(radius);
            var target = new byte[Pixels.Length];
            for (int i = 0; i < target.Length; i++)
                target[i] = (byte)Math.Clamp(Pixels[i] + (Pixels[i] - soft.Pixels[i]) * amount, 0, 255);
            return new OcrImage(Width, Height, target);
        }

        /// <summary>Black and white, with the threshold that best separates ink from paper (Otsu).</summary>
        public OcrImage Binarize()
        {
            var histogram = new int[256];
            foreach (byte value in Pixels) histogram[value]++;
            double total = Pixels.Length, sum = 0, sumLow = 0, countLow = 0, best = -1;
            int threshold = 128;
            for (int i = 0; i < 256; i++) sum += i * (double)histogram[i];
            for (int i = 0; i < 256; i++)
            {
                countLow += histogram[i];
                if (countLow == 0) continue;
                double countHigh = total - countLow;
                if (countHigh == 0) break;
                sumLow += i * (double)histogram[i];
                double gap = sumLow / countLow - (sum - sumLow) / countHigh, between = countLow * countHigh * gap * gap;
                if (between > best) { best = between; threshold = i; }
            }
            var target = new byte[Pixels.Length];
            for (int i = 0; i < target.Length; i++) target[i] = Pixels[i] > threshold ? (byte)255 : (byte)0;
            return new OcrImage(Width, Height, target);
        }

        /// <summary>White border: Tesseract misses characters that touch the edge.</summary>
        public OcrImage Pad(int margin)
        {
            int w = Width + margin * 2;
            var target = new byte[w * (Height + margin * 2)];
            Array.Fill(target, (byte)255);
            for (int y = 0; y < Height; y++) Array.Copy(Pixels, y * Width, target, (y + margin) * w + margin, Width);
            return new OcrImage(w, Height + margin * 2, target);
        }

        public async Task SavePgmAsync(string path)
        {
            await using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
            await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes($"P5\n{Width} {Height}\n255\n"));
            await stream.WriteAsync(Pixels);
        }

        /// <summary>
        /// Finds the long lines of evenly spaced characters (the MRZ, wherever it is on the picture)
        /// and groups neighbouring lines. The most likely strips come first.
        /// </summary>
        public List<Strip> FindTextStrips()
        {
            double factor = 1000.0 / Width;
            var small = Scale(factor);
            int w = small.Width, h = small.Height;
            var mean = small.Blur(12);
            var lines = new List<Line>();
            foreach (int gap in new[] { 20, 30 })
            {
                foreach (var line in FindLines(small, mean, w, h, gap))
                {
                    if (!lines.Any(other => Math.Abs(other.CenterY - line.CenterY) < 5 && Math.Abs(other.Width - line.Width) < 40 && Math.Abs(other.CenterX - line.CenterX) < 30))
                        lines.Add(line);
                }
            }

            var strips = new List<(double Score, Strip Strip)>();
            foreach (var first in lines)
            {
                // Lines under this one, of about the same width.
                var group = new List<Line> { first };
                foreach (var next in lines.OrderBy(line => line.CenterY))
                {
                    var last = group[^1];
                    double step = next.CenterY - last.CenterY;
                    if (group.Count < 3 && step > last.Thickness * 0.8 && step < Math.Max(last.Thickness, next.Thickness) * 4 + 6 &&
                        Math.Abs(next.CenterX - last.CenterX) < w * 0.12 && next.Width > last.Width * 0.7 && next.Width < last.Width * 1.45)
                        group.Add(next);
                }

                double angle = group.OrderByDescending(line => line.Width).First().Angle;
                double cos = Math.Cos(angle), sin = Math.Sin(angle), minU = 1e9, maxU = -1e9, minV = 1e9, maxV = -1e9;
                foreach (var (y, x0, x1) in group.SelectMany(line => line.Runs))
                {
                    foreach (int x in new[] { x0, x1 })
                    {
                        double u = x * cos + y * sin, v = -x * sin + y * cos;
                        minU = Math.Min(minU, u); maxU = Math.Max(maxU, u);
                        minV = Math.Min(minV, v); maxV = Math.Max(maxV, v);
                    }
                }
                double cu = (minU + maxU) / 2, cv = (minV + maxV) / 2;
                double thickness = group.Average(line => line.Thickness);
                double width = (maxU - minU) * 1.05 + 14, height = maxV - minV + thickness * 1.5 + 8;
                double score = Math.Min(group.Count, 3) * 1.2 + (maxU - minU) / w * 2 + cv / h * 0.4 - Math.Max(0, thickness / 40 - 1);
                strips.Add((score, new Strip((cu * cos - cv * sin) / factor, (cu * sin + cv * cos) / factor, width / factor, height / factor, angle, group.Count)));
            }

            var chosen = new List<Strip>();
            foreach (var (_, strip) in strips.OrderByDescending(item => item.Score))
            {
                // Skip a strip already contained in a better one.
                if (!chosen.Any(other => Math.Abs(other.CenterY - strip.CenterY) < other.Height / 2 && strip.Width < other.Width * 1.25))
                    chosen.Add(strip);
            }
            return chosen.Take(5).ToList();
        }

        private sealed class Line
        {
            public List<(int Y, int X0, int X1)> Runs { get; } = new();
            public double CenterX, CenterY, Width, Thickness, Angle;
        }

        private static List<Line> FindLines(OcrImage small, OcrImage mean, int w, int h, int gap)
        {
            var runs = new List<(int Y, int X0, int X1)>();
            var rows = new int[h + 1];
            for (int y = 0; y < h; y++)
            {
                rows[y] = runs.Count;
                int start = -1, last = -1;
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x, level = mean.Pixels[i];
                    if (level - small.Pixels[i] <= Math.Max(6, level * 0.13)) continue;
                    if (start >= 0 && x - last > gap)
                    {
                        if (last - start >= 45) runs.Add((y, start, last));
                        start = -1;
                    }
                    if (start < 0) start = x;
                    last = x;
                }
                if (start >= 0 && last - start >= 45) runs.Add((y, start, last));
            }
            rows[h] = runs.Count;

            var parent = Enumerable.Range(0, runs.Count).ToArray();
            int Find(int i)
            {
                while (parent[i] != i) i = parent[i] = parent[parent[i]];
                return i;
            }
            for (int y = 1; y < h; y++)
                for (int a = rows[y]; a < rows[y + 1]; a++)
                    for (int b = rows[y - 1]; b < rows[y]; b++)
                        if (runs[a].X0 <= runs[b].X1 && runs[b].X0 <= runs[a].X1) parent[Find(a)] = Find(b);

            var result = new List<Line>();
            foreach (var group in Enumerable.Range(0, runs.Count).GroupBy(Find))
            {
                var line = new Line();
                line.Runs.AddRange(group.Select(i => runs[i]));
                int minX = line.Runs.Min(run => run.X0), maxX = line.Runs.Max(run => run.X1);
                line.Width = maxX - minX;
                if (line.Width < w * 0.3) continue;

                // Least squares over every pixel of the line gives its tilt.
                double n = 0, sx = 0, sy = 0, sxx = 0, sxy = 0;
                foreach (var (y, x0, x1) in line.Runs)
                {
                    for (int x = x0; x <= x1; x += 4) { n++; sx += x; sy += y; sxx += (double)x * x; sxy += (double)x * y; }
                }
                double slope = (n * sxy - sx * sy) / Math.Max(1, n * sxx - sx * sx);
                line.Angle = Math.Atan(slope);
                line.CenterX = (minX + maxX) / 2.0;
                line.CenterY = sy / n + slope * (line.CenterX - sx / n);
                line.Thickness = n * 4 / line.Width;
                if (line.Thickness is < 4 or > 60 || line.Width / line.Thickness < 9 || Math.Abs(line.Angle) > 0.35) continue;
                result.Add(line);
            }
            return result;
        }

        private long[] Integral(byte[] values, long[]? reuse)
        {
            int w = Width + 1;
            var sums = reuse ?? new long[w * (Height + 1)];
            for (int y = 0; y < Height; y++)
            {
                long row = 0;
                for (int x = 0; x < Width; x++)
                {
                    row += values[y * Width + x];
                    sums[(y + 1) * w + x + 1] = sums[y * w + x + 1] + row;
                }
            }
            return sums;
        }

        private delegate void WindowAction(int index, int topLeft, int topRight, int bottomLeft, int bottomRight, int count);

        private void ForEachWindow(int radius, WindowAction action)
        {
            int w = Width + 1;
            Parallel.For(0, Height, y =>
            {
                int y0 = Math.Max(0, y - radius), y1 = Math.Min(Height, y + radius + 1);
                for (int x = 0; x < Width; x++)
                {
                    int x0 = Math.Max(0, x - radius), x1 = Math.Min(Width, x + radius + 1);
                    action(y * Width + x, y0 * w + x0, y0 * w + x1, y1 * w + x0, y1 * w + x1, (x1 - x0) * (y1 - y0));
                }
            });
        }
    }
}

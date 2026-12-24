using System.Globalization;
using System.Text.RegularExpressions;

namespace RowadUmrahSystem.Web.Services.Ocr
{
    /// <summary>
    /// The words of a page with their position. A value is searched where it is printed, to the right
    /// of its label or just under it, instead of "the text that follows" which mixes the columns.
    /// </summary>
    public sealed class OcrPage
    {
        public sealed record Word(string Text, double Confidence, int Left, int Top, int Width, int Height)
        {
            public int Right => Left + Width;
            public double CenterY => Top + Height / 2.0;
            public bool IsArabic => Regex.IsMatch(Text, "[\u0621-\u064A]");
        }

        private readonly List<List<Word>> _rows = new();

        public OcrPage(IEnumerable<Word> words)
        {
            // Rows of the page, whatever the blocks chosen by the OCR engine.
            foreach (var word in words.OrderBy(word => word.CenterY))
            {
                var row = _rows.AsEnumerable().Reverse().Take(6)
                    .Select(candidate => (Row: candidate, Near: candidate.OrderBy(other => Math.Abs(other.Left - word.Left)).First()))
                    .Select(item => (item.Row, Gap: Math.Abs(item.Near.CenterY - word.CenterY) / Math.Max(item.Near.Height, word.Height)))
                    .Where(item => item.Gap < 0.62).OrderBy(item => item.Gap).FirstOrDefault().Row;
                if (row == null) _rows.Add(row = new List<Word>());
                row.Add(word);
            }
            foreach (var row in _rows) row.Sort((a, b) => a.Left.CompareTo(b.Left));
            _rows.Sort((a, b) => a.Average(word => word.CenterY).CompareTo(b.Average(word => word.CenterY)));
        }

        public IReadOnlyList<List<Word>> Rows => _rows;
        public string Text => string.Join("\n", _rows.Select(row => string.Join(" ", row.Select(word => word.Text))));

        /// <summary>Tesseract "tsv" output.</summary>
        public static List<Word> ParseTsv(string tsv)
        {
            var words = new List<Word>();
            foreach (string line in tsv.Split('\n'))
            {
                var cells = line.TrimEnd('\r').Split('\t');
                if (cells.Length < 12 || cells[0] != "5" || string.IsNullOrWhiteSpace(cells[11])) continue;
                if (!double.TryParse(cells[10], NumberStyles.Float, CultureInfo.InvariantCulture, out double confidence)) continue;
                words.Add(new Word(cells[11].Trim(), confidence, int.Parse(cells[6]), int.Parse(cells[7]), int.Parse(cells[8]), int.Parse(cells[9])));
            }
            return words;
        }

        /// <summary>Plain text (Azure): each line is a row, the position of a word is its place in the line.</summary>
        public static OcrPage FromText(string text)
        {
            var words = new List<Word>();
            int top = 0;
            foreach (string line in text.Split('\n'))
            {
                foreach (Match match in Regex.Matches(line, @"\S+")) words.Add(new Word(match.Value, 90, match.Index * 12, top, match.Length * 12, 20));
                top += 30;
            }
            return new OcrPage(words);
        }

        /// <summary>Texts found next to a label, the closest first: on its right, then under it.</summary>
        public IEnumerable<string> ValuesOf(string labelPattern, bool sameRowOnly = false)
        {
            var label = new Regex(@"(?<![A-Z])(?:" + labelPattern + ")(?![A-Z])", RegexOptions.IgnoreCase);
            for (int r = 0; r < _rows.Count; r++)
            {
                var row = _rows[r];
                var (text, starts) = Join(row);
                foreach (Match match in label.Matches(text))
                {
                    int first = IndexAt(starts, match.Index), last = IndexAt(starts, match.Index + match.Length - 1);
                    var from = row[first];
                    // "Profession:TEACHER" is a single word.
                    string glued = text[(match.Index + match.Length)..].TrimStart();
                    if (glued.StartsWith(':') && last + 1 < row.Count + 1)
                    {
                        string value = Regex.Match(glued, @"^:\s*([A-Z0-9][A-Z0-9 .,\-]+)").Groups[1].Value.Trim();
                        if (value.Length > 1) yield return value;
                    }

                    var right = new List<Word>();
                    int edge = row[last].Right;
                    foreach (var word in row.Skip(last + 1))
                    {
                        if (word.Left - edge > from.Height * (right.Count == 0 ? 14 : 2.2)) break;
                        right.Add(word);
                        edge = word.Right;
                    }
                    if (right.Count > 0) yield return Clean(right);
                    if (sameRowOnly) continue;

                    for (int below = r + 1; below < Math.Min(_rows.Count, r + 4); below++)
                    {
                        var words = _rows[below].Where(word => word.Left > from.Left - from.Height * 1.5 && word.CenterY - from.CenterY < from.Height * 4.2).ToList();
                        if (words.Count == 0 || words[0].Left - row[last].Right > from.Height * 3) continue;
                        var under = new List<Word> { words[0] };
                        foreach (var word in words.Skip(1))
                        {
                            if (word.Left - under[^1].Right > Math.Max(from.Height, under[^1].Height) * 1.7) break;
                            under.Add(word);
                        }
                        yield return Clean(under);
                    }
                }
            }
        }

        /// <summary>Text of the rows that contain a label and of the next rows: for a value that is not next to its label.</summary>
        public IEnumerable<string> RowsFrom(string labelPattern, int below)
        {
            var label = new Regex(@"(?<![A-Z])(?:" + labelPattern + ")(?![A-Z])", RegexOptions.IgnoreCase);
            for (int r = 0; r < _rows.Count; r++)
            {
                if (!label.IsMatch(Join(_rows[r]).Text)) continue;
                for (int k = 0; k <= below && r + k < _rows.Count; k++) yield return Join(_rows[r + k]).Text;
            }
        }

        private static (string Text, List<int> Starts) Join(List<Word> row)
        {
            var starts = new List<int>();
            string text = string.Empty;
            foreach (var word in row)
            {
                if (text.Length > 0) text += " ";
                starts.Add(text.Length);
                text += ArabicNames.RemoveAccents(word.Text) is var plain && plain.Length == word.Text.Length ? plain : word.Text;
            }
            return (text, starts);
        }

        private static int IndexAt(List<int> starts, int position) => Math.Max(0, starts.FindLastIndex(start => start <= position));

        private static string Clean(IEnumerable<Word> words) => string.Join(" ", words.Select(word => word.Text)).Trim(' ', ':', '/', '-', '.', '|', '_');

        /// <summary>Upper-case Latin words of the page, as documents print names.</summary>
        public HashSet<string> LatinWords() => _rows.SelectMany(row => row)
            .SelectMany(word => Regex.Matches(ArabicNames.RemoveAccents(word.Text), "[A-Z]{2,}").Select(match => match.Value)).ToHashSet();

        /// <summary>Arabic words of each row, in reading order (right to left).</summary>
        public List<List<string>> ArabicRows()
        {
            var result = new List<List<string>>();
            foreach (var row in _rows)
            {
                var words = row.Where(word => word.IsArabic && word.Confidence >= 25).OrderByDescending(word => word.Left)
                    .Select(word => ArabicNames.Clean(word.Text)).Where(word => word.Length > 1).ToList();
                // «عبد الرزاق» is one name.
                for (int i = 0; i + 1 < words.Count; i++)
                {
                    if (words[i] != "عبد" || !words[i + 1].StartsWith("ال")) continue;
                    words[i] = "عبد " + words[i + 1];
                    words.RemoveAt(i + 1);
                }
                if (words.Count > 0) result.Add(words);
            }
            return result;
        }

        /// <summary>Arabic value after an Arabic label on the same row: «المهنة: مدرس».</summary>
        public string ArabicValueOf(params string[] labels)
        {
            foreach (var row in _rows)
            {
                var words = row.OrderByDescending(word => word.Left).ToList();
                int index = words.FindIndex(word => labels.Any(label => word.Text.Contains(label) || ArabicNames.Clean(word.Text).EndsWith(label)));
                if (index < 0) continue;
                var value = new List<string>();
                int edge = words[index].Left;
                foreach (var word in words.Skip(index + 1))
                {
                    if (edge - word.Right > word.Height * 3 || !(word.IsArabic || word.Text is "/" or ":") || value.Count > 4) break;
                    if (ArabicNames.Clean(word.Text).Length > 1) value.Add(ArabicNames.Clean(word.Text));
                    edge = word.Left;
                }
                if (value.Count > 0) return string.Join(" ", value);
            }
            return string.Empty;
        }
    }
}

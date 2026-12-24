using System.Text.RegularExpressions;

namespace RowadUmrahSystem.Web.Services.Ocr
{
    /// <summary>What the machine readable zone says, and which of its values are proven by their check digit.</summary>
    public sealed class MrzData
    {
        public string DocumentNumber { get; set; } = string.Empty;
        public bool DocumentNumberValid { get; set; }
        public string Nationality { get; set; } = string.Empty;
        public string Gender { get; set; } = string.Empty;
        public DateTime? DateOfBirth { get; set; }
        public bool DateOfBirthValid { get; set; }
        public DateTime? ExpiryDate { get; set; }
        public bool ExpiryDateValid { get; set; }
        public bool CompositeValid { get; set; }
        public string Surname { get; set; } = string.Empty;
        public List<string> GivenNames { get; set; } = new();
        /// <summary>The name fills the whole line: its end is cut and must be completed from the page.</summary>
        public bool NameTruncated { get; set; }
        /// <summary>How many separate readings gave exactly this name.</summary>
        public int NameVotes { get; set; }
        /// <summary>Kuwait civil ID number, proven by its own check digit.</summary>
        public string CivilId { get; set; } = string.Empty;

        public int ValidCount => (DocumentNumberValid ? 1 : 0) + (DateOfBirthValid ? 1 : 0) + (ExpiryDateValid ? 1 : 0);
        public bool HasName => Surname.Length > 0 || GivenNames.Count > 0;
        public bool IsComplete => DocumentNumberValid && DateOfBirthValid && ExpiryDateValid && Nationality.Length > 0 && Gender.Length > 0;
    }

    /// <summary>
    /// Reads passports (TD3), visas and Kuwait civil IDs (TD1) from noisy OCR text. A value is
    /// accepted as certain only when its ICAO 9303 check digit agrees. Nothing is ever invented.
    /// </summary>
    public static class MrzParser
    {
        private const string Digit = "[0-9OQDUILZSGBT]";

        // nationality, birth + check, sex, expiry + check: the part every MRZ data line shares.
        private static readonly Regex Td3Core = new(
            $"(?=([A-Z0-9<]{{3}})({Digit}{{6}})({Digit})([A-Z0-9<])({Digit}{{6}})({Digit}))", RegexOptions.Compiled);
        private static readonly Regex Td1Line2 = new(
            $"^.{{0,2}}?({Digit}{{6}})({Digit})([A-Z0-9<])({Digit}{{6}})({Digit})([A-Z0-9<]{{3}})", RegexOptions.Compiled);

        /// <summary>Lines of OCR text as MRZ characters only.</summary>
        public static List<string> Lines(string text) => (text ?? string.Empty)
            .Split('\n', '\r')
            .Select(line => Regex.Replace(line.ToUpperInvariant().Replace("«", "<<").Replace('‹', '<').Replace('>', '<'), "[^A-Z0-9<]", ""))
            .Where(line => line.Length > 0)
            .ToList();

        /// <summary>Best reading of a passport (type P) or a visa (type V) among several OCR passes; null when no MRZ is there.</summary>
        public static MrzData? ParsePassport(IEnumerable<string> readings, char type = 'P')
        {
            var data = new List<MrzData>();
            var names = new List<(string Surname, List<string> Given, bool Truncated, int Weight)>();

            foreach (string reading in readings)
            {
                var lines = Lines(reading);
                foreach (string line in lines)
                {
                    var name = ParseTd3Name(line, type);
                    if (name != null) names.Add(name.Value);
                    if (line.Length >= 27) data.AddRange(ParseTd3Data(line));
                }
            }

            // Two agreeing check digits cannot come from ordinary text.
            var result = Merge(data.Where(item => item.ValidCount >= 2));
            if (result == null) return null;
            ApplyBestName(result, names);
            return result;
        }

        /// <summary>Best reading of the back of a Kuwait civil ID (three lines of 30 characters).</summary>
        public static MrzData? ParseCivilId(IEnumerable<string> readings)
        {
            var data = new List<MrzData>();
            var names = new List<(string Surname, List<string> Given, bool Truncated, int Weight)>();
            var civilIds = new List<string>();

            foreach (string reading in readings)
            {
                var lines = Lines(reading);
                for (int i = 0; i < lines.Count; i++)
                {
                    var match = Td1Line2.Match(lines[i]);
                    if (lines[i].Length < 18 || !match.Success) continue;
                    string nationality = Country(match.Groups[6].Value);
                    // One character inserted by the reader before the code: "1IND".
                    if (nationality.Length == 0 && lines[i].Length > match.Length + 1) nationality = Country(lines[i].Substring(match.Length - 2, 3));
                    var item = new MrzData { Nationality = nationality, Gender = Gender(match.Groups[3].Value) };
                    SetDates(item, match.Groups[1].Value, match.Groups[2].Value, match.Groups[4].Value, match.Groups[5].Value);
                    if (item.ValidCount < 2) continue;
                    data.Add(item);

                    // Line 1: IDKWT, card serial (9) + check, then the civil ID number (12).
                    if (i > 0)
                    {
                        string digits = ToDigits(lines[i - 1]);
                        for (int start = 0; start + 12 <= digits.Length; start++)
                        {
                            string candidate = digits.Substring(start, 12);
                            if (KuwaitCivilId.IsValid(candidate) && KuwaitCivilId.BirthDate(candidate) == item.DateOfBirth) civilIds.Add(candidate);
                        }
                    }
                    if (i + 1 < lines.Count && ParseName(lines[i + 1], 30) is { } name) names.Add(name);
                }
            }

            var result = Merge(data);
            if (result == null) return null;
            result.CivilId = civilIds.GroupBy(id => id).OrderByDescending(group => group.Count()).FirstOrDefault()?.Key ?? string.Empty;
            ApplyBestName(result, names);
            return result;
        }

        private static IEnumerable<MrzData> ParseTd3Data(string line)
        {
            foreach (Match match in Td3Core.Matches(line))
            {
                if (match.Index < 5) continue;
                string nationality = Country(match.Groups[1].Value);
                if (nationality.Length == 0) continue;
                var item = new MrzData { Nationality = nationality, Gender = Gender(match.Groups[4].Value) };
                SetDates(item, match.Groups[2].Value, match.Groups[3].Value, match.Groups[5].Value, match.Groups[6].Value);
                if (!item.DateOfBirthValid && !item.ExpiryDateValid) continue;

                SetNumber(item, line[..match.Index]);
                if (item.DocumentNumberValid)
                {
                    // Composite check digit (last character), when the whole line was read.
                    string fields = item.DocumentNumber.PadRight(9, '<') + CheckDigit(item.DocumentNumber.PadRight(9, '<')) +
                        ToDigits(match.Groups[2].Value + match.Groups[3].Value) + ToDigits(match.Groups[5].Value + match.Groups[6].Value);
                    string tail = line[(match.Index + match.Groups[1].Length + 15)..];
                    if (tail.Length > 0 && tail.Length <= 17)
                    {
                        // Lost fillers do not change the sum: only their number has to be restored.
                        string last = ToDigits(tail[^1..]), optional = tail[..^1];
                        int missing = 15 - optional.Length, filler = optional.LastIndexOf('<');
                        if (missing > 0 && filler >= 0) optional = optional.Insert(filler, new string('<', missing));
                        item.CompositeValid = optional.Length == 15 && last == CheckDigit(fields + optional).ToString();
                    }
                }
                yield return item;
            }
        }

        private static void SetNumber(MrzData item, string prefix)
        {
            // The nine characters of the number and their check digit stand just before the nationality.
            var candidates = new List<(string Number, char Check)>();
            if (prefix.Length >= 10) candidates.Add((prefix.Substring(prefix.Length - 10, 9), prefix[^1]));
            // "U022277<<8" read as "U022277<8" or "U0222778": put the lost fillers back.
            if (prefix.Length is >= 6 and < 10) candidates.Add((prefix[..^1].TrimEnd('<').PadRight(9, '<'), prefix[^1]));
            // Fillers read as letters: "U022277KK8".
            if (prefix.Length >= 10 && Regex.Match(prefix[^10..^1], "^([A-Z0-9]{6,8}?)[KCLXSE<]{1,3}$") is { Success: true } filled)
                candidates.Add((filled.Groups[1].Value.PadRight(9, '<'), prefix[^1]));

            foreach (var (number, check) in candidates)
            {
                if (Regex.IsMatch(number.TrimEnd('<'), "^[A-Z0-9]{5,9}$") && ToDigits(check.ToString()) == CheckDigit(number).ToString())
                {
                    item.DocumentNumber = number.TrimEnd('<');
                    item.DocumentNumberValid = true;
                    return;
                }
            }

            // One look-alike character (0/O, 1/I, 5/S…) may be wrong: accepted when a single repair satisfies the check digit.
            foreach (var (number, check) in candidates)
            {
                var repairs = new HashSet<string>();
                for (int i = 0; i < number.Length; i++)
                {
                    foreach (char other in LookAlikes(number[i]))
                    {
                        string repaired = number[..i] + other + number[(i + 1)..];
                        if (ToDigits(check.ToString()) == CheckDigit(repaired).ToString()) repairs.Add(repaired);
                    }
                }
                string digitsOnly = number[..1] + ToDigits(number[1..]);
                if (ToDigits(check.ToString()) == CheckDigit(digitsOnly).ToString()) repairs = new HashSet<string> { digitsOnly };
                repairs.RemoveWhere(value => !Regex.IsMatch(value.TrimEnd('<'), "^[A-Z]{0,3}[0-9]{5,9}$"));
                if (repairs.Count == 1 && item.DateOfBirthValid && item.ExpiryDateValid)
                {
                    item.DocumentNumber = repairs.First().TrimEnd('<');
                    item.DocumentNumberValid = true;
                    return;
                }
            }

            // Kept, but not proven: the caller asks the traveler to check it.
            string best = candidates.Select(candidate => candidate.Number.TrimEnd('<')).FirstOrDefault(value => Regex.IsMatch(value, "^[A-Z0-9]{5,9}$")) ?? string.Empty;
            item.DocumentNumber = best;
        }

        private static void SetDates(MrzData item, string birth, string birthCheck, string expiry, string expiryCheck)
        {
            birth = ToDigits(birth);
            expiry = ToDigits(expiry);
            item.DateOfBirth = ParseDate(birth, true);
            item.DateOfBirthValid = item.DateOfBirth.HasValue && ToDigits(birthCheck) == CheckDigit(birth).ToString();
            item.ExpiryDate = ParseDate(expiry, false);
            item.ExpiryDateValid = item.ExpiryDate.HasValue && ToDigits(expiryCheck) == CheckDigit(expiry).ToString();
        }

        /// <summary>
        /// Vote between the readings of one document. A check digit alone is right by chance one time in ten,
        /// so a value is proven when the composite digit confirms it too, or when two readings agree on it.
        /// </summary>
        private static MrzData? Merge(IEnumerable<MrzData> items)
        {
            var list = items.ToList();
            if (list.Count == 0) return null;
            int Weight(MrzData item, bool valid) => !valid ? 0 : item.CompositeValid ? 4 : 2;

            var result = new MrzData();
            var number = list.Where(item => item.DocumentNumber.Length > 0).GroupBy(item => item.DocumentNumber)
                .Select(group => (group.Key, Score: group.Sum(item => Weight(item, item.DocumentNumberValid)))).OrderByDescending(item => item.Score).FirstOrDefault();
            result.DocumentNumber = number.Key ?? string.Empty;
            result.DocumentNumberValid = number.Score >= 4;
            var birth = list.GroupBy(item => item.DateOfBirth).Select(group => (group.Key, Score: group.Sum(item => Weight(item, item.DateOfBirthValid)))).OrderByDescending(item => item.Score).First();
            result.DateOfBirth = birth.Key;
            result.DateOfBirthValid = birth.Score >= 4;
            var expiry = list.GroupBy(item => item.ExpiryDate).Select(group => (group.Key, Score: group.Sum(item => Weight(item, item.ExpiryDateValid)))).OrderByDescending(item => item.Score).First();
            result.ExpiryDate = expiry.Key;
            result.ExpiryDateValid = expiry.Score >= 4;
            result.CompositeValid = list.Any(item => item.CompositeValid && item.DocumentNumber == result.DocumentNumber);
            // Neither the sex nor the nationality has a check digit of its own: majority of the readings.
            result.Gender = Majority(list.Select(item => item.Gender)) ?? string.Empty;
            result.Nationality = Majority(list.Select(item => item.Nationality)) ?? string.Empty;
            return result;
        }

        private static string? Majority(IEnumerable<string> values) =>
            values.Where(value => value.Length > 0).GroupBy(value => value).OrderByDescending(group => group.Count()).FirstOrDefault()?.Key;

        private static void ApplyBestName(MrzData result, List<(string Surname, List<string> Given, bool Truncated, int Weight)> names)
        {
            var best = names
                .GroupBy(name => name.Surname + "<<" + string.Join("<", name.Given))
                .OrderByDescending(group => group.Sum(name => name.Weight)).ThenBy(group => group.Key.Length)
                .FirstOrDefault();
            if (best == null) return;
            var chosen = best.First();
            result.Surname = chosen.Surname;
            result.GivenNames = chosen.Given;
            result.NameTruncated = best.Count(name => name.Truncated) * 2 > best.Count();
            result.NameVotes = best.Count();
        }

        private static (string, List<string>, bool, int)? ParseTd3Name(string line, char type)
        {
            // Type, subtype (P<, PN, PP, V<…), issuing country, then the name.
            var match = Regex.Match(line, type == 'P' ? "^.{0,2}?P[A-Z<]([A-Z0-9<]{3})(.{6,})$" : "^.{0,2}?V[A-Z<]([A-Z0-9<]{3})(.{6,})$");
            if (!match.Success || Country(match.Groups[1].Value).Length == 0 || !match.Groups[2].Value.Contains('<')) return null;
            return ParseName(match.Groups[2].Value, 39);
        }

        private static (string Surname, List<string> Given, bool Truncated, int Weight)? ParseName(string field, int length)
        {
            if (!field.Contains('<')) return null;
            field = ToLetters(field);
            bool truncated = field.Length >= length - 1 && !field.EndsWith('<') && !Regex.IsMatch(field, "<{3,}|([KCSLXEG])\\1{3,}");

            int separator = field.IndexOf("<<", StringComparison.Ordinal);
            string surname = separator > 0 ? field[..separator] : field;
            string given = separator > 0 ? field[(separator + 2)..].TrimStart('<') : string.Empty;
            int end = given.IndexOf("<<", StringComparison.Ordinal);
            if (end >= 0) given = given[..end];
            // Fillers read as letters: four times the same one is never part of a name.
            given = Regex.Replace(given, "([KCSLXEG])\\1{3,}.*$", "");
            if (separator < 0) surname = Regex.Replace(surname, "([KCSLXEG])\\1{3,}.*$", "");

            var givenNames = Words(given);
            // Trailing garbage: words made only of filler look-alikes.
            while (givenNames.Count > 1 && Regex.IsMatch(givenNames[^1], "^[KCSLXEG]{1,}$") && givenNames[^1].Distinct().Count() <= 2 && !truncated) givenNames.RemoveAt(givenNames.Count - 1);
            string family = string.Join(" ", Words(surname));
            if (family.Length < 2 && givenNames.Count == 0) return null;
            int weight = 2 + (field.Length > 0 && family.Length > 1 ? 1 : 0);
            return (family, givenNames, truncated, weight);
        }

        private static List<string> Words(string value) => value.Split('<', StringSplitOptions.RemoveEmptyEntries).ToList();

        private static string Country(string raw)
        {
            string code = ToLetters(raw).TrimEnd('<');
            if (Countries.IsCode(code)) return code;
            // One look-alike letter: "ECY" is EGY, "TUM" is TUN.
            foreach (var (from, to) in new[] { ('C', 'G'), ('M', 'N'), ('H', 'N'), ('V', 'Y'), ('E', 'F'), ('F', 'E'), ('U', 'L'), ('L', 'I'), ('Q', 'O') })
            {
                for (int i = 0; i < code.Length; i++)
                {
                    if (code[i] != from) continue;
                    string repaired = code[..i] + to + code[(i + 1)..];
                    if (Countries.IsCode(repaired) && Countries.CountryName(repaired).Length > 0) return repaired;
                }
            }
            return string.Empty;
        }

        private static string Gender(string raw) => raw is "M" or "F" ? raw : string.Empty;

        public static DateTime? ParseDate(string digits, bool birth)
        {
            if (digits.Length != 6 || !digits.All(char.IsAsciiDigit)) return null;
            int year = 2000 + int.Parse(digits[..2]), month = int.Parse(digits[2..4]), day = int.Parse(digits[4..]);
            if (month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month)) return null;
            var date = new DateTime(year, month, day);
            if (!birth || date <= DateTime.UtcNow.Date) return date;
            return year - 100 is var past && day <= DateTime.DaysInMonth(past, month) ? new DateTime(past, month, day) : null;
        }

        public static int CheckDigit(string value)
        {
            int sum = 0;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                int number = char.IsAsciiDigit(c) ? c - '0' : c is >= 'A' and <= 'Z' ? c - 'A' + 10 : 0;
                sum += number * (i % 3 == 0 ? 7 : i % 3 == 1 ? 3 : 1);
            }
            return sum % 10;
        }

        public static string ToDigits(string value) => string.Concat(value.Select(c => c switch
        {
            'O' or 'Q' or 'D' or 'U' => '0',
            'I' or 'L' => '1',
            'Z' => '2',
            'S' => '5',
            'G' => '6',
            'T' => '7',
            'B' => '8',
            _ => c
        }));

        private static string ToLetters(string value) => string.Concat(value.Select(c => c switch
        {
            '0' => 'O', '1' => 'I', '2' => 'Z', '4' => 'A', '5' => 'S', '6' => 'G', '8' => 'B', _ => c
        }));

        private static string LookAlikes(char c) => c switch
        {
            'O' or 'Q' or 'D' or 'U' => "0", '0' => "OD", 'I' or 'L' => "1", '1' => "I", 'Z' => "2", '2' => "Z",
            'S' => "5", '5' => "S", 'G' => "6", '6' => "G", 'B' => "8", '8' => "B", '4' => "A", 'A' => "4", 'T' => "7", _ => ""
        };
    }

    /// <summary>
    /// Kuwait civil ID number: century (2 = 1900s, 3 = 2000s), birth date YYMMDD, serial, check digit.
    /// </summary>
    public static class KuwaitCivilId
    {
        private static readonly int[] Weights = { 2, 1, 6, 3, 7, 9, 10, 5, 8, 4, 2 };

        public static bool IsValid(string value)
        {
            if (value.Length != 12 || !value.All(char.IsAsciiDigit) || BirthDate(value) == null) return false;
            int sum = 0;
            for (int i = 0; i < 11; i++) sum += (value[i] - '0') * Weights[i];
            return 11 - sum % 11 == value[11] - '0';
        }

        public static DateTime? BirthDate(string value)
        {
            if (value.Length != 12 || value[0] is not ('2' or '3')) return null;
            int year = (value[0] == '2' ? 1900 : 2000) + int.Parse(value[1..3]), month = int.Parse(value[3..5]), day = int.Parse(value[5..7]);
            if (month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month)) return null;
            var date = new DateTime(year, month, day);
            return date <= DateTime.UtcNow ? date : null;
        }

        /// <summary>First valid number found in a text, with any kind of digits.</summary>
        public static string Find(string text)
        {
            foreach (string line in ArabicNames.ToLatinDigits(text).Split('\n'))
            {
                foreach (Match match in Regex.Matches(line, @"[0-9][0-9 ]{10,}[0-9]"))
                {
                    string digits = match.Value.Replace(" ", "");
                    for (int i = 0; i + 12 <= digits.Length; i++)
                        if (IsValid(digits.Substring(i, 12))) return digits.Substring(i, 12);
                }
            }
            return string.Empty;
        }
    }
}

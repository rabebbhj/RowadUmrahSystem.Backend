using Azure;
using Azure.AI.DocumentIntelligence;
using RowadUmrahSystem.Web.Services.Ocr;
using System.Text.RegularExpressions;

namespace RowadUmrahSystem.Web.Services
{
    public class PassportOcrResult
    {
        public string PassportNumber { get; set; } = string.Empty;
        public string FullName { get; set; } = string.Empty;
        public string FirstNameArabic { get; set; } = string.Empty;
        public string FatherNameArabic { get; set; } = string.Empty;
        public string GrandFatherNameArabic { get; set; } = string.Empty;
        public string FamilyNameArabic { get; set; } = string.Empty;
        public string FirstNameEnglish { get; set; } = string.Empty;
        public string FatherNameEnglish { get; set; } = string.Empty;
        public string GrandFatherNameEnglish { get; set; } = string.Empty;
        public string FamilyNameEnglish { get; set; } = string.Empty;
        public string Nationality { get; set; } = string.Empty;
        public string Gender { get; set; } = string.Empty;
        public string Profession { get; set; } = string.Empty;
        public string BirthCountry { get; set; } = string.Empty;
        public string BirthCity { get; set; } = string.Empty;
        public string MaritalStatus { get; set; } = string.Empty;
        public DateTime? DateOfBirth { get; set; }
        public string ResidenceNumber { get; set; } = string.Empty;
        public DateTime? ResidenceExpiryDate { get; set; }
        public DateTime? PassportExpiryDate { get; set; }

        /// <summary>
        /// Fields the traveler must check, in camelCase as in the API: read, but not proven by a check
        /// digit or by a second reading, or not found at all.
        /// </summary>
        public List<string> UncertainFields { get; set; } = new();
    }

    public class CivilIdOcrResult : PassportOcrResult
    {
        public string CivilId { get; set; } = string.Empty;
    }

    /// <summary>Data read from a visa: number, validity, and the passport it was issued for.</summary>
    public class VisaOcrResult
    {
        public string VisaNumber { get; set; } = string.Empty;
        public string PassportNumber { get; set; } = string.Empty;
        public DateTime? ValidFrom { get; set; }
        public DateTime? ValidUntil { get; set; }
    }

    public class PassportImageValidationResult
    {
        public bool IsValid { get; set; }
        public string Message { get; set; } = string.Empty;
    }

    public class PassportOcrService
    {
        private const long MaxFileSize = 15 * 1024 * 1024;

        private readonly IConfiguration _configuration;
        private readonly IWebHostEnvironment _environment;
        private readonly ILogger<PassportOcrService> _logger;

        public PassportOcrService(
            IConfiguration configuration,
            IWebHostEnvironment environment,
            ILogger<PassportOcrService> logger)
        {
            _configuration = configuration;
            _environment = environment;
            _logger = logger;
        }

        public PassportImageValidationResult ValidateImage(IFormFile image)
        {
            if (image == null)
            {
                return new PassportImageValidationResult
                {
                    IsValid = false,
                    Message = "لم يتم اختيار صورة."
                };
            }

            string extension = Path.GetExtension(image.FileName).ToLowerInvariant();

            string[] allowed =
            {
                ".jpg",
                ".jpeg",
                ".png",
                ".webp",
                ".pdf"
            };

            if (!allowed.Contains(extension))
            {
                return new PassportImageValidationResult
                {
                    IsValid = false,
                    Message = "نوع الملف غير مدعوم. الرجاء رفع ملف بصيغة JPG أو JPEG أو PNG أو PDF."
                };
            }

            if (image.Length == 0 || image.Length > MaxFileSize)
            {
                return new PassportImageValidationResult
                {
                    IsValid = false,
                    Message = image.Length == 0 ? "الملف فارغ. الرجاء اختيار ملف آخر." : "حجم الملف كبير جداً. الحد الأقصى 15 ميغابايت."
                };
            }

            return new PassportImageValidationResult
            {
                IsValid = true
            };
        }

        // ---------------------------------------------------------------- Passport

        public Task<PassportOcrResult> ReadPassportAsync(string imagePath) =>
            ReadPassportFileAsync(ToPhysicalPath(imagePath, "Passport image was not found."));

        /// <summary>
        /// The MRZ gives the number, dates, sex and nationality, proven by check digits. The printed page
        /// gives what the MRZ has not: the Arabic name, the full name when cut, profession, place of birth.
        /// </summary>
        public async Task<PassportOcrResult> ReadPassportFileAsync(string physicalPath)
        {
            MrzData? mrz = null;
            OcrPage? page = null;

            string? azureText = await ReadAzureTextAsync(physicalPath);
            if (azureText != null)
            {
                mrz = MrzParser.ParsePassport(new[] { azureText });
                if (mrz is { IsComplete: true }) page = OcrPage.FromText(azureText);
            }

            if (page == null)
            {
                var reader = CreateReader();
                string language = Language("PassportLanguage");
                var pages = DocumentReader.Load(physicalPath);
                DocumentReader.MrzResult? found = null;
                foreach (var image in pages)
                {
                    var candidate = await reader.ReadMrzAsync(image, readings => MrzParser.ParsePassport(readings));
                    if (candidate != null && (found == null || candidate.Data.ValidCount > found.Data.ValidCount)) found = candidate;
                    if (found is { Data.IsComplete: true }) break;
                }

                if (found != null)
                {
                    mrz = found.Data;
                    page = await reader.ReadPageAboveMrzAsync(found, 0.74, language);
                }
                else
                {
                    page = await reader.ReadWholePageAsync(pages[0], language, CountPassportWords, 3);
                }
            }

            return BuildPassport(mrz, page);
        }

        private static int CountPassportWords(OcrPage page) => Regex.Matches(ArabicNames.RemoveAccents(page.Text).ToUpperInvariant(),
            @"\b(PASSPORT|PASSEPORT|SURNAME|GIVEN|NATIONALITY|NATIONALITE|BIRTH|NAISSANCE|EXPIRY|EXPIRATION|REPUBLIC|REPUBLIQUE)\b|جواز|الجنسية|تاريخ").Count;

        private static PassportOcrResult BuildPassport(MrzData? mrz, OcrPage page)
        {
            var result = new PassportOcrResult();
            var uncertain = new HashSet<string>();
            string nationality;

            if (mrz != null)
            {
                result.PassportNumber = mrz.DocumentNumber;
                if (!mrz.DocumentNumberValid)
                {
                    // The number printed at the top may be readable when the one of the MRZ is damaged.
                    result.PassportNumber = FirstNonEmpty(PrintedPassportNumber(page), mrz.DocumentNumber);
                    uncertain.Add("passportNumber");
                }
                nationality = mrz.Nationality;
                result.DateOfBirth = mrz.DateOfBirth;
                if (!mrz.DateOfBirthValid) uncertain.Add("dateOfBirth");
                result.PassportExpiryDate = mrz.ExpiryDate;
                if (!mrz.ExpiryDateValid) uncertain.Add("passportExpiryDate");
                result.Gender = mrz.Gender;
                if (mrz.Gender.Length == 0)
                {
                    result.Gender = PrintedGender(page);
                    uncertain.Add("gender");
                }
            }
            else
            {
                // No MRZ: printed values only, all to be checked by the traveler.
                result.PassportNumber = PrintedPassportNumber(page);
                nationality = PrintedNationality(page);
                result.DateOfBirth = PrintedDate(page, BirthLabels, false);
                result.PassportExpiryDate = PrintedDate(page, ExpiryLabels, true);
                result.Gender = PrintedGender(page);
                uncertain.UnionWith(new[] { "passportNumber", "nationality", "dateOfBirth", "passportExpiryDate", "gender" });
            }

            ApplyNames(result, uncertain, mrz, page);

            // Syrian passports print the father's name apart: it is not in the MRZ.
            if (result.FatherNameEnglish.Length == 0)
            {
                string father = page.ValuesOf(@"FATHER\s*NAME(\s*/\s*NOM DU PERE)?|NOM DU PERE").Select(LatinName).FirstOrDefault(value => value.Length > 1) ?? string.Empty;
                if (father.Length > 0)
                {
                    result.FatherNameEnglish = father;
                    if (result.FatherNameArabic.Length == 0) result.FatherNameArabic = ToArabicName(father, page);
                }
            }

            result.Profession = FirstNonEmpty(page.ArabicValueOf("المهنة"), PrintedText(page, @"PROFESSION(\s*/\s*PROFESSION)?|OCCUPATION"));
            result.BirthCity = PrintedText(page, @"(\S+\s*DE\s*\S+\s*/\s*)?PLACE\s*OF\s*BIRTH\w?|BIRTH\s*PLACE(\s*/\s*LIEU DE NAISSANCE)?|LIEU DE NAISSANCE");
            result.BirthCity = Regex.Replace(result.BirthCity, @"[,\s]+[A-Z]{3}$", match => Countries.IsCode(match.Value.Trim(' ', ',')) ? "" : match.Value);
            // Nothing on the document proves these two: small print, no check digit.
            if (result.Profession.Length > 0) uncertain.Add("profession");
            if (result.BirthCity.Length > 0) uncertain.Add("birthCity");
            result.BirthCountry = Countries.CountryName(nationality);
            Finish(result, nationality, uncertain);
            return result;
        }

        // ---------------------------------------------------------------- Civil ID

        public Task<CivilIdOcrResult> ReadCivilIdAsync(string imagePath) =>
            ReadCivilIdFileAsync(ToPhysicalPath(imagePath, "Civil ID image was not found."));

        /// <summary>Kuwait civil ID: front, back, or both on the same picture («هويتي» screenshot, two-page PDF).</summary>
        public async Task<CivilIdOcrResult> ReadCivilIdFileAsync(string physicalPath)
        {
            var reader = CreateReader();
            string language = Language("CivilIdLanguage");
            MrzData? mrz = null;
            var pages = new List<OcrPage>();

            foreach (var image in DocumentReader.Load(physicalPath))
            {
                var found = await reader.ReadMrzAsync(image, MrzParser.ParseCivilId);
                mrz ??= found?.Data;
                pages.Add(await reader.ReadWholePageAsync(found?.Upright ?? image, language, CountCivilIdWords, found != null ? 0 : 3));
            }

            return BuildCivilId(mrz, pages);
        }

        private static int CountCivilIdWords(OcrPage page) => (KuwaitCivilId.Find(page.Text).Length > 0 ? 3 : 0) +
            Regex.Matches(page.Text.ToUpperInvariant(), @"\b(KUWAIT|CIVIL|NAME|NATIONALITY|SEX|BIRTH|EXPIRY|PASSPORT|SERIAL)\b|المدني|الجنسية|الميلاد|العنوان").Count;

        private static CivilIdOcrResult BuildCivilId(MrzData? mrz, List<OcrPage> pages)
        {
            var result = new CivilIdOcrResult();
            var uncertain = new HashSet<string>();
            string Best(Func<OcrPage, string> read) => pages.Select(read).FirstOrDefault(value => value.Length > 0) ?? string.Empty;
            DateTime? BestDate(Func<OcrPage, DateTime?> read) => pages.Select(read).FirstOrDefault(value => value.HasValue);

            // The number carries its own check digit, on both sides of the card.
            result.CivilId = FirstNonEmpty(mrz?.CivilId, Best(page => KuwaitCivilId.Find(page.Text)));
            if (result.CivilId.Length == 0)
            {
                result.CivilId = Best(page => Regex.Match(ArabicNames.ToLatinDigits(page.Text), @"(?<!\d)[23]\d{11}(?!\d)").Value);
                uncertain.Add("civilId");
            }
            result.ResidenceNumber = result.CivilId;

            // The number also contains the birth date.
            result.DateOfBirth = mrz is { DateOfBirthValid: true } ? mrz.DateOfBirth
                : KuwaitCivilId.IsValid(result.CivilId) ? KuwaitCivilId.BirthDate(result.CivilId)
                : BestDate(page => PrintedDate(page, BirthLabels, false));
            if (mrz is not { DateOfBirthValid: true } && !KuwaitCivilId.IsValid(result.CivilId)) uncertain.Add("dateOfBirth");

            // Expiry of the card. It is NOT the expiry of the passport, which this card does not show.
            result.ResidenceExpiryDate = mrz is { ExpiryDateValid: true } ? mrz.ExpiryDate : BestDate(page => PrintedDate(page, ExpiryLabels, true));
            if (mrz is not { ExpiryDateValid: true }) uncertain.Add("residenceExpiryDate");

            string nationality = mrz?.Nationality ?? string.Empty;
            if (nationality.Length == 0)
            {
                nationality = Best(PrintedNationality);
                uncertain.Add("nationality");
            }
            result.Gender = FirstNonEmpty(mrz?.Gender, Best(PrintedGender));
            if (string.IsNullOrEmpty(mrz?.Gender)) uncertain.Add("gender");

            // Only a number printed after «Passport No»: the other numbers of the card are not a passport.
            result.PassportNumber = Best(PrintedPassportNumber);
            if (result.PassportNumber == result.CivilId) result.PassportNumber = string.Empty;
            if (result.PassportNumber.Length > 0) uncertain.Add("passportNumber");

            var front = pages.FirstOrDefault(page => PrintedCardName(page).Length > 0) ?? pages[0];
            ApplyNames(result, uncertain, mrz, front, PrintedCardName(front));
            // The card MRZ only has a short, cut name: without the printed full name, the traveler must complete it.
            if (PrintedCardName(front).Length == 0 && result.FirstNameEnglish.Length > 0) uncertain.Add("fullName");

            result.Profession = Best(page => page.ArabicValueOf("المهنة"));
            if (result.Profession.Length > 0) uncertain.Add("profession");
            Finish(result, nationality, uncertain);
            uncertain.Remove("passportExpiryDate");
            if (result.PassportNumber.Length == 0) uncertain.Remove("passportNumber");
            result.UncertainFields = uncertain.ToList();
            return result;
        }

        /// <summary>English name of the front, printed on one or two rows.</summary>
        private static string PrintedCardName(OcrPage page)
        {
            for (int r = 0; r < page.Rows.Count; r++)
            {
                var row = page.Rows[r];
                int label = row.FindIndex(word => Regex.IsMatch(word.Text, @"^Name\b", RegexOptions.IgnoreCase));
                if (label < 0) continue;
                var from = row[label];
                var words = row.Skip(label + 1).ToList();
                int left = words.Count > 0 ? words[0].Left : from.Right;
                // Second row, before the next label.
                foreach (var next in page.Rows.Skip(r + 1).Take(2))
                {
                    if (next.Any(word => Regex.IsMatch(word.Text, "Passport|Nationality|^Sex|Birth", RegexOptions.IgnoreCase))) break;
                    words.AddRange(next.Where(word => word.Left > left - from.Height * 2 && word.CenterY - from.CenterY < from.Height * 4));
                }
                string name = LatinName(string.Join(" ", words.Where(word => word.Confidence > (word.Text.Length == 1 ? 75 : 20)).Select(word => word.Text)));
                if (name.Contains(' ')) return name;
            }
            return string.Empty;
        }

        // ---------------------------------------------------------------- Visa

        /// <summary>Visa number and validity; missing values are typed by the traveler.</summary>
        public Task<VisaOcrResult> ReadVisaAsync(string imagePath) =>
            ReadVisaFileAsync(ToPhysicalPath(imagePath, "Visa image was not found."));

        public async Task<VisaOcrResult> ReadVisaFileAsync(string physicalPath)
        {
            var reader = CreateReader();
            string language = Language("VisaLanguage");
            MrzData? mrz = null;
            var texts = new List<string>();
            foreach (var image in DocumentReader.Load(physicalPath))
            {
                var found = await reader.ReadMrzAsync(image, readings => MrzParser.ParsePassport(readings, 'V'));
                mrz ??= found?.Data;
                var page = await reader.ReadWholePageAsync(found?.Upright ?? image, language, CountVisaWords, found != null ? 0 : 2);
                texts.Add(page.Text);
            }
            return ParseVisa(string.Join("\n", texts), mrz);
        }

        private static int CountVisaWords(OcrPage page) =>
            Regex.Matches(page.Text.ToUpperInvariant(), @"\b(VISA|PASSPORT|VALID|ENTRY|DURATION|UMRAH|EXPIRY)\b|تأشيرة|التأشيرة|صالحة|الجواز|تاريخ").Count;

        public static VisaOcrResult ParseVisaText(string text) => ParseVisa(text, MrzParser.ParsePassport(new[] { text }, 'V'));

        private static VisaOcrResult ParseVisa(string text, MrzData? mrz)
        {
            text = ArabicNames.ToLatinDigits(text);
            var result = new VisaOcrResult { ValidUntil = mrz is { ExpiryDateValid: true } ? mrz.ExpiryDate : null };

            var number = Regex.Match(text,
                @"(?:VISA\s*(?:NO|NUMBER|NUM|#|N[°º]?)|رقم\s*(?:التأشيرة|التاشيرة|تأشيرة)|N[°º]\s*(?:DE\s*)?VISA)[^0-9]{0,40}([0-9]{6,15})", RegexOptions.IgnoreCase);
            if (number.Success) result.VisaNumber = number.Groups[1].Value;

            var passport = Regex.Match(text,
                @"(?:PASSPORT\s*(?:NO|NUMBER|N[°º]?)|رقم\s*(?:الجواز|جواز السفر))[^A-Z0-9]{0,30}([A-Z]{0,2}\s?[0-9]{6,9})\b", RegexOptions.IgnoreCase);
            if (passport.Success) result.PassportNumber = Regex.Replace(passport.Groups[1].Value.ToUpperInvariant(), @"\s", "");
            // A visa MRZ holds the visa number or the passport number, as each country chooses. It is
            // reported as a passport only when it cannot be the visa number.
            else if (mrz is { DocumentNumberValid: true } && result.VisaNumber.Length > 0 && !result.VisaNumber.EndsWith(mrz.DocumentNumber.TrimStart('0'), StringComparison.Ordinal))
                result.PassportNumber = mrz.DocumentNumber;

            result.ValidFrom = LabelledDate(text, "VALID FROM", "DATE OF ISSUE", "ISSUE DATE", "ISSUED", "DATE D'EMISSION", "صالحة من", "صالحة اعتبارا من", "تاريخ الإصدار", "تاريخ الاصدار", "تاريخ اصدار");
            result.ValidUntil ??= LabelledDate(text, "VALID UNTIL", "VALID TO", "DATE OF EXPIRY", "EXPIRY DATE", "EXPIRATION", "DATE D'EXPIRATION", "صالحة حتى", "صالحة لغاية", "تاريخ الانتهاء");

            // Two labels on a row and two dates on the next one: both labels point at the first date.
            if (result.ValidFrom.HasValue && result.ValidFrom == result.ValidUntil)
            {
                var following = DateText.All(text, true).SkipWhile(date => date != result.ValidFrom).Skip(1).FirstOrDefault();
                if (following > result.ValidFrom) result.ValidUntil = following;
                else if (following != default) result.ValidFrom = following;
            }
            // No guess from the other dates of the page: the last one is often the passport's expiry.
            return result;
        }

        private static DateTime? LabelledDate(string text, params string[] labels)
        {
            foreach (string label in labels)
            {
                int index = text.IndexOf(label, StringComparison.OrdinalIgnoreCase);
                if (index < 0) continue;
                var date = DateText.First(text.Substring(index + label.Length, Math.Min(110, text.Length - index - label.Length)), true);
                if (date is { Year: >= 2000 }) return date;
            }
            return null;
        }

        // ---------------------------------------------------------------- Names

        private static void ApplyNames(PassportOcrResult result, HashSet<string> uncertain, MrzData? mrz, OcrPage page, string printedFullName = "")
        {
            var pageWords = page.LatinWords();
            string surname = mrz?.Surname ?? string.Empty;
            var given = mrz?.GivenNames.ToList() ?? new List<string>();
            bool certain = mrz is { HasName: true, NameVotes: >= 2 };

            if (given.Count > 0 || surname.Length > 0)
            {
                given = given.Where((word, index) => index == 0 || word.Length > 1 || pageWords.Count == 0 || !"KCSLXE".Contains(word)).Select(word => Repair(word, pageWords)).ToList();
                surname = string.Join(" ", surname.Split(' ').Select(word => Repair(word, pageWords)));
                if (mrz!.NameTruncated && given.Count > 0)
                {
                    // "YOUSS" cut by the end of the line is "YOUSSEF" on the page.
                    string last = given[^1];
                    var full = pageWords.Where(word => word.Length > last.Length && word.StartsWith(last, StringComparison.Ordinal)).ToList();
                    if (full.Count == 1) given[^1] = full[0];
                    else if (!pageWords.Contains(last)) certain = false;
                }
            }

            // The printed name confirms the MRZ. A word it contradicts is shown to the traveler.
            var read = given.Concat(surname.Split(' ')).Where(word => word.Length > 2).ToList();
            int confirmed = read.Count(word => word.Split(' ').All(pageWords.Contains));
            if (confirmed < read.Count && (confirmed > 0 || mrz is not { NameVotes: >= 3 })) certain = false;

            string printed = printedFullName;
            if (printed.Length == 0)
            {
                string printedSurname = page.ValuesOf(@"(NOM\s*/\s*)?SURNAME(\s*/\s*NOM)?|FAMILY\s*NAME").Select(LatinName).FirstOrDefault(value => value.Length > 1) ?? string.Empty;
                string printedGiven = page.ValuesOf(@"(PRENOMS?\s*/\s*)?GIVEN\s*NAMES?(\(S\))?(\s*/\s*PRENOMS?)?").Select(LatinName).FirstOrDefault(value => value.Length > 1) ?? string.Empty;
                if (mrz is not { HasName: true } && printedSurname.Length > 0 && printedGiven.Length > 0)
                {
                    surname = printedSurname;
                    given = printedGiven.Split(' ').ToList();
                }
                else if (mrz is not { HasName: true })
                {
                    printed = page.ValuesOf(@"FULL\s*NAME").Select(LatinName).FirstOrDefault(value => value.Contains(' ')) ?? string.Empty;
                }
            }

            // Card front: it shows the complete name when the MRZ only has the first and last ones.
            if (printed.Length > 0)
            {
                var words = printed.Split(' ').ToList();
                bool agrees = given.Count == 0 || (words.Contains(given[0]) && surname.Split(' ').All(words.Contains));
                if (agrees && words.Count >= 2 && words.Count >= given.Count + surname.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length)
                {
                    int familyWords = Math.Max(1, surname.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length);
                    certain &= given.Count > 0;
                    surname = string.Join(" ", words.TakeLast(familyWords));
                    given = words.SkipLast(familyWords).ToList();
                }
            }

            if (!certain) uncertain.Add("fullName");
            result.FirstNameEnglish = given.ElementAtOrDefault(0) ?? string.Empty;
            result.FatherNameEnglish = given.ElementAtOrDefault(1) ?? string.Empty;
            result.GrandFatherNameEnglish = string.Join(" ", given.Skip(2));
            result.FamilyNameEnglish = surname;

            // The Arabic name is only trusted when it is printed on the page; a conversion of the Latin name is a proposal to check.
            if (!ApplyArabicNames(result, given, surname, page) && result.FullName.Length + result.FirstNameEnglish.Length + result.FamilyNameEnglish.Length > 0) uncertain.Add("arabicName");
        }

        /// <summary>Corrects a word of the MRZ with the words printed on the page, only when they prove it.</summary>
        private static string Repair(string word, HashSet<string> pageWords)
        {
            if (word.Length < 3 || pageWords.Contains(word)) return word;
            // Separator read as a letter: "MOHAMEDKALI" when the page has MOHAMED and ALI.
            for (int i = 2; i < word.Length - 2; i++)
                if ("KCSLXE".Contains(word[i]) && pageWords.Contains(word[..i]) && pageWords.Contains(word[(i + 1)..])) return word[..i] + " " + word[(i + 1)..];
            // Filler glued at the end: "ARAMAK" when the page has ARAMA.
            string trimmed = word.TrimEnd('K', 'C', 'S', 'L', 'X', 'E');
            for (int length = word.Length - 1; length >= Math.Max(3, trimmed.Length); length--)
                if (pageWords.Contains(word[..length])) return word[..length];
            // One letter differs: "AHRED" when the page has AHMED, and nothing else close to it.
            if (word.Length < 4) return word;
            var close = pageWords.Where(other => other.Length == word.Length && other.Zip(word).Count(pair => pair.First != pair.Second) == 1).ToList();
            return close.Count == 1 ? close[0] : word;
        }

        /// <summary>True when the Arabic name was found printed on the page; false when it is only a conversion of the Latin one.</summary>
        private static bool ApplyArabicNames(PassportOcrResult result, List<string> given, string surname, OcrPage page)
        {
            var rows = page.ArabicRows();
            var family = surname.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            var latin = given.Concat(family).ToList();

            // The row of the Arabic name is the one that agrees with the most Latin names.
            var row = rows.Select(words => (Words: words, Count: latin.Count(name => ArabicNames.FindMatch(name, words) >= 0)))
                .OrderByDescending(item => item.Count).ThenBy(item => item.Words.Count).FirstOrDefault();
            if (row.Count >= 2 && given.Count > 0 && family.Count > 0)
            {
                int first = ArabicNames.FindMatch(given[0], row.Words), last = -1;
                for (int i = row.Words.Count - 1; i > first && last < 0; i--)
                    if (ArabicNames.FindMatch(family[^1], new[] { row.Words[i] }) >= 0) last = i;
                if (first >= 0 && last > first)
                {
                    // Complete name on one row: it may contain names the MRZ does not have.
                    int familyStart = last;
                    for (int f = family.Count - 2; f >= 0 && familyStart - 1 > first && ArabicNames.FindMatch(family[f], new[] { row.Words[familyStart - 1] }) >= 0; f--) familyStart--;
                    var middle = row.Words.Skip(first + 1).Take(familyStart - first - 1).SkipWhile(word => word is "بن" or "بنت").ToList();
                    if (middle.Count >= given.Count - 1 && middle.Count <= Math.Max(4, given.Count))
                    {
                        // Known names get their usual spelling, the others keep the printed one.
                        if (middle.Count == given.Count - 1)
                            for (int i = 0; i < middle.Count; i++)
                                if (ArabicNames.FindMatch(given[i + 1], new[] { middle[i] }) >= 0) middle[i] = ArabicNames.Spelling(given[i + 1], middle[i]);
                        result.FirstNameArabic = ArabicNames.Spelling(given[0], row.Words[first]);
                        result.FatherNameArabic = middle.ElementAtOrDefault(0) ?? string.Empty;
                        result.GrandFatherNameArabic = string.Join(" ", middle.Skip(1));
                        result.FamilyNameArabic = string.Join(" ", row.Words.Skip(familyStart).Take(last - familyStart + 1));
                        return middle.Count == given.Count - 1;
                    }
                }
            }

            result.FirstNameArabic = ToArabicName(result.FirstNameEnglish, page);
            result.FatherNameArabic = ToArabicName(result.FatherNameEnglish, page);
            result.GrandFatherNameArabic = ToArabicName(result.GrandFatherNameEnglish, page);
            result.FamilyNameArabic = ToArabicName(result.FamilyNameEnglish, page);
            var printedWords = page.ArabicRows().SelectMany(words => words).ToList();
            return latin.SelectMany(name => name.Split(' ', StringSplitOptions.RemoveEmptyEntries)).All(name => ArabicNames.FindMatch(name, printedWords) >= 0);
        }

        private static string ToArabicName(string latin, OcrPage page)
        {
            var words = page.ArabicRows().SelectMany(row => row).ToList();
            return string.Join(" ", latin.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(name =>
                ArabicNames.FindMatch(name, words) is >= 0 and var index ? ArabicNames.Spelling(name, words[index]) : ArabicNames.FromLatin(name)));
        }

        // ---------------------------------------------------------------- Printed values

        private const string BirthLabels = @"DATE\s*OF\s*BIRTH|BIRTH\s*DATE|DATE\s*DE\s*NAISSANCE|تاريخ الميلاد|تاريخ الولادة";
        private const string ExpiryLabels = @"DATE\s*OF\s*EXPIRY|EXPIRY\s*DATE|DATE\s*D.?\s?EXPIRATION|EXPIRATION\s*DATE|EXPIRY|تاريخ الانتهاء|تاريخ انتهاء";

        private static string PrintedPassportNumber(OcrPage page) => page
            .ValuesOf(@"PASS?E?PORT\s*(NO|N[°ºo.]*|NUMBER)\.?|NO\.?\s*(DU\s*)?PASSEPORT|رقم الجواز|رقم جواز السفر")
            .SelectMany(value => Regex.Matches(value.ToUpperInvariant(), @"(?<![A-Z0-9])([A-Z]{0,2}\s?[0-9]{6,9})(?![A-Z0-9])"))
            .Select(match => match.Value.Replace(" ", "")).FirstOrDefault() ?? string.Empty;

        private static string PrintedNationality(OcrPage page) => page
            .ValuesOf(@"(NATIONALITE\s*/\s*)?NATIONALITY(\s*/\s*NATIONALITE)?|الجنسية").Select(Countries.CodeFrom).FirstOrDefault(code => code.Length > 0) ?? string.Empty;

        private static string PrintedGender(OcrPage page) => page
            .ValuesOf(@"(SEXE\s*/\s*)?SEX(\s*/\s*SEXE)?|SEXE|الجنس|النوع").Select(NormalizeGender).FirstOrDefault(value => value.Length > 0) ?? string.Empty;

        private static DateTime? PrintedDate(OcrPage page, string labels, bool future)
        {
            var date = page.ValuesOf(labels).Select(value => DateText.First(value, future)).FirstOrDefault(value => value.HasValue);
            // The label can be misread ("Expiry 0846"), and then its value is not next to it: look in the following rows,
            // only for a date that has not happened yet (an expiry date), and only when the page has a single one.
            if (date == null && future)
            {
                var dates = page.RowsFrom(labels, 2).Select(text => DateText.First(text, true)).Where(value => value.HasValue).Select(value => value!.Value).Distinct().ToList();
                if (dates.Count == 1) date = dates[0];
            }
            return date;
        }

        private static string PrintedText(OcrPage page, string labels) => page.ValuesOf(labels)
            .Select(value => Regex.Match(ArabicNames.RemoveAccents(value), @"^[A-Z][A-Z .,'\-]{2,}").Value.Trim(' ', ',', '.', '-'))
            .FirstOrDefault(value => value.Length >= 4 && !Regex.IsMatch(value, "^(DATE|PLACE|SEX|NINA)")) ?? string.Empty;

        /// <summary>Upper-case Latin words only: labels are printed in lower case.</summary>
        private static string LatinName(string value)
        {
            var words = Regex.Matches(ArabicNames.RemoveAccents(value), @"[\p{L}0-9'\-]+").Select(match => match.Value).TakeWhile(word => Regex.IsMatch(word, @"^[A-Z][A-Z'\-]*$"));
            return string.Join(" ", words).Replace("-", " ").Replace("'", " ").Trim();
        }

        private static string NormalizeGender(string value)
        {
            value = value.Trim().ToUpperInvariant();
            // The first letter, never "contains M": FEMALE and FEMININ contain one.
            if (Regex.IsMatch(value, @"^(F|FEMALE|FEMININ|FEMME)(\W|$)") || Regex.IsMatch(value, @"أنثى|انثى|أنثي|انثي")) return "F";
            if (Regex.IsMatch(value, @"^(M|MALE|MASCULIN|HOMME)(\W|$)") || value.Contains("ذكر")) return "M";
            return string.Empty;
        }

        // ---------------------------------------------------------------- Common

        private static void Finish(PassportOcrResult result, string nationality, HashSet<string> uncertain)
        {
            result.Nationality = Countries.NationalityName(nationality);
            result.Gender = result.Gender switch { "M" => "ذكر", "F" => "أنثى", _ => string.Empty };
            result.FullName = string.Join(" ", new[] { result.FirstNameArabic, result.FatherNameArabic, result.GrandFatherNameArabic, result.FamilyNameArabic }.Where(value => value.Length > 0));
            if (result.PassportNumber.Length == 0) uncertain.Add("passportNumber");
            if (result.FirstNameEnglish.Length == 0 && result.FamilyNameEnglish.Length == 0) uncertain.Add("fullName");
            if (result.Nationality.Length == 0) uncertain.Add("nationality");
            if (result.Gender.Length == 0) uncertain.Add("gender");
            if (!result.DateOfBirth.HasValue) uncertain.Add("dateOfBirth");
            if (!result.PassportExpiryDate.HasValue) uncertain.Add("passportExpiryDate");
            result.UncertainFields = uncertain.ToList();
        }

        /// <summary>Text read by Azure when it is configured; null when it is not, or when it fails.</summary>
        private async Task<string?> ReadAzureTextAsync(string physicalPath)
        {
            string? endpoint = _configuration["AzureDocumentIntelligence:Endpoint"];
            string? key = _configuration["AzureDocumentIntelligence:Key"];
            if (string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(key)) return null;

            try
            {
                var client = new DocumentIntelligenceClient(new Uri(endpoint), new AzureKeyCredential(key));
                var data = BinaryData.FromBytes(await File.ReadAllBytesAsync(physicalPath));
                Operation<AnalyzeResult> operation = await client.AnalyzeDocumentAsync(WaitUntil.Completed, "prebuilt-idDocument", data);
                return operation.Value.Content;
            }
            catch (Exception exception)
            {
                // Quota, network or unsupported format: the local reader takes over.
                _logger.LogWarning(exception, "Azure document reading failed, using the local reader.");
                return null;
            }
        }

        private DocumentReader CreateReader()
        {
            string model = _configuration["Tesseract:MrzModel"] ?? Path.Combine(_environment.ContentRootPath, "OcrData", "mrz.traineddata");
            if (!File.Exists(model)) _logger.LogWarning("MRZ model not found at {Path}: passports are read with the English model, less reliably.", model);
            return new DocumentReader(_configuration["Tesseract:ExecutablePath"] ?? "tesseract", model);
        }

        private string Language(string key) => _configuration[$"Tesseract:{key}"] ?? _configuration["Tesseract:Language"] ?? "eng+ara";

        private string ToPhysicalPath(string imagePath, string message)
        {
            string physicalPath = Path.Combine(_environment.WebRootPath, imagePath.TrimStart('/').Replace("/", Path.DirectorySeparatorChar.ToString()));
            return File.Exists(physicalPath) ? physicalPath : throw new FileNotFoundException(message, physicalPath);
        }

        private static string FirstNonEmpty(params string?[] values) => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? string.Empty;
    }
}

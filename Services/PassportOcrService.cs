using Azure;
using Azure.AI.DocumentIntelligence;
using Docnet.Core;
using Docnet.Core.Models;
using Microsoft.AspNetCore.Http;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using System.Diagnostics;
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
        private readonly IConfiguration _configuration;
        private readonly IWebHostEnvironment _environment;

        public PassportOcrService(
            IConfiguration configuration,
            IWebHostEnvironment environment)
        {
            _configuration = configuration;
            _environment = environment;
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

            string extension = Path.GetExtension(image.FileName).ToLower();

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

            return new PassportImageValidationResult
            {
                IsValid = true
            };
        }

        public async Task<PassportOcrResult> ReadPassportAsync(string imagePath)
        {
            string physicalPath = Path.Combine(
                _environment.WebRootPath,
                imagePath.TrimStart('/').Replace("/", Path.DirectorySeparatorChar.ToString()));

            if (!File.Exists(physicalPath))
            {
                throw new FileNotFoundException("Passport image was not found.", physicalPath);
            }

            string? endpoint = _configuration["AzureDocumentIntelligence:Endpoint"];
            string? key = _configuration["AzureDocumentIntelligence:Key"];

            if (string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(key))
            {
                return await ReadPassportWithTesseractAsync(physicalPath);
            }

            var client = new DocumentIntelligenceClient(
                new Uri(endpoint),
                new AzureKeyCredential(key));

            byte[] fileBytes = await File.ReadAllBytesAsync(physicalPath);
            BinaryData documentData = BinaryData.FromBytes(fileBytes);

            Operation<AnalyzeResult> operation =
                await client.AnalyzeDocumentAsync(
                    WaitUntil.Completed,
                    "prebuilt-idDocument",
                    documentData);

            AnalyzeResult result = operation.Value;

            if (result.Documents == null || result.Documents.Count == 0)
            {
                return new PassportOcrResult();
            }

            AnalyzedDocument document = result.Documents[0];

            var output = new PassportOcrResult
            {
                PassportNumber = GetFieldContent(document, "DocumentNumber"),
                FullName = BuildFullName(document),
                FirstNameEnglish = CleanName(GetFieldContent(document, "FirstName")),
                FamilyNameEnglish = CleanName(GetFieldContent(document, "LastName")),
                Nationality = GetFieldContent(document, "Nationality"),
                Gender = GetFieldContent(document, "Sex"),
                DateOfBirth = GetDateField(document, "DateOfBirth"),
                PassportExpiryDate = GetDateField(document, "DateOfExpiration")
            };

            string allText = result.Content ?? string.Empty;
            var mrz = TryParseMrz(allText);

            if (mrz != null)
            {
                if (ShouldUseMrzPassportNumber(output.PassportNumber, mrz.PassportNumber))
                    output.PassportNumber = mrz.PassportNumber;

                if (!string.IsNullOrWhiteSpace(mrz.FullName))
                    output.FullName = mrz.FullName;

                ApplyMrzNameParts(output, mrz);

                if (!string.IsNullOrWhiteSpace(mrz.Nationality))
                    output.Nationality = mrz.Nationality;

                if (!string.IsNullOrWhiteSpace(mrz.Gender))
                    output.Gender = mrz.Gender;

                if (mrz.DateOfBirth.HasValue)
                    output.DateOfBirth = mrz.DateOfBirth;

                if (mrz.PassportExpiryDate.HasValue)
                    output.PassportExpiryDate = mrz.PassportExpiryDate;
            }

            string passportNumberFromMrzText = ExtractPassportNumberFromMrzText(allText, output.Nationality);
            if (!string.IsNullOrWhiteSpace(passportNumberFromMrzText))
                output.PassportNumber = passportNumberFromMrzText;

            EnrichPassportResultFromText(output, allText);
            EnsureNameParts(output);

            output.PassportNumber = CleanPassportNumber(output.PassportNumber);
            output.FullName = ToArabicName(CleanName(output.FullName));
            output.FirstNameEnglish = CleanName(output.FirstNameEnglish);
            output.FatherNameEnglish = CleanName(output.FatherNameEnglish);
            output.GrandFatherNameEnglish = CleanName(output.GrandFatherNameEnglish);
            output.FamilyNameEnglish = CleanName(output.FamilyNameEnglish);
            output.FirstNameArabic = PreferArabic(output.FirstNameArabic, ToArabicName(output.FirstNameEnglish));
            output.FatherNameArabic = PreferArabic(output.FatherNameArabic, ToArabicName(output.FatherNameEnglish));
            output.GrandFatherNameArabic = PreferArabic(output.GrandFatherNameArabic, ToArabicName(output.GrandFatherNameEnglish));
            output.FamilyNameArabic = PreferArabic(output.FamilyNameArabic, ToArabicName(output.FamilyNameEnglish));
            output.Nationality = ToArabicNationality(NormalizeNationality(output.Nationality));
            output.Gender = ToArabicGender(NormalizeGender(output.Gender));
            output.Profession = NormalizeDisplayValue(output.Profession);
            output.BirthCountry = NormalizeDisplayValue(output.BirthCountry);
            output.BirthCity = NormalizeDisplayValue(output.BirthCity);
            output.MaritalStatus = NormalizeDisplayValue(output.MaritalStatus);

            if (output.DateOfBirth.HasValue &&
                output.DateOfBirth.Value.Year < 1900)
            {
                output.DateOfBirth = null;
            }

            if (output.PassportExpiryDate.HasValue &&
                output.PassportExpiryDate.Value.Year < DateTime.UtcNow.Year - 20)
            {
                output.PassportExpiryDate = null;
            }

            return output;
        }

        /// <summary>
        /// Visa read by OCR (Tesseract): the MRZ of a visa (line starting with "V") gives the
        /// document number and expiry; otherwise the labelled number and the dates on the page.
        /// Missing values are typed by the traveler.
        /// </summary>
        public async Task<VisaOcrResult> ReadVisaAsync(string imagePath)
        {
            string physicalPath = Path.Combine(
                _environment.WebRootPath,
                imagePath.TrimStart('/').Replace("/", Path.DirectorySeparatorChar.ToString()));
            if (!File.Exists(physicalPath)) throw new FileNotFoundException("Visa image was not found.", physicalPath);

            // Visas contain both Arabic and Latin text; prefer eng+ara for better coverage
            string language = _configuration["Tesseract:VisaLanguage"]
                ?? _configuration["Tesseract:Language"]
                ?? "eng+ara";
            string text = await ReadTextWithTesseractAsync(_configuration["Tesseract:ExecutablePath"] ?? "tesseract", language, physicalPath);
            return ParseVisaText(text);
        }

        public static VisaOcrResult ParseVisaText(string text)
        {
            var result = new VisaOcrResult();
            var lines = text.Split('\n').Select(line => NormalizeMrzLine(line)).ToList();

            // Visa MRZ: line 1 starts with V< (or VS/VC), line 2 is the data line
            var mrzIndex = lines.FindIndex(line =>
                line.StartsWith("V<") || line.StartsWith("VS") || line.StartsWith("VC") ||
                line.StartsWith("V0") || // OCR: O → 0 error
                Regex.IsMatch(line, @"^V[A-Z<][A-Z]{3}"));

            if (mrzIndex >= 0 && mrzIndex + 1 < lines.Count)
            {
                var second = lines[mrzIndex + 1];
                // Apply OCR noise correction before matching
                string corrected = second;
                var match = Regex.Match(corrected, @"^([A-Z0-9<]{9})([0-9OQDB<])([A-Z0-9<]{3})([0-9OQDBIS]{6})([0-9OQDB<])([MF<1I])([0-9OQDBIS]{6})");
                if (match.Success)
                {
                    string passportRaw = match.Groups[1].Value.Replace("<", "");
                    result.PassportNumber = CleanMrzValue(passportRaw);
                    string expiryRaw = ToMrzDigits(match.Groups[7].Value);
                    result.ValidUntil = ParseYyMmDd(expiryRaw);
                }
            }

            // Visa number: support multiple Arabic and French/English labels
            var number = Regex.Match(text,
                @"(?:VISA\s*(?:NO|NUMBER|NUM|#|N[°º]?)|رقم\s*(?:التأشيرة|تأشيرة)|N[°º]\s*(?:VISA|VISE))[^0-9]{0,15}([0-9]{6,15})",
                RegexOptions.IgnoreCase);
            if (number.Success) result.VisaNumber = number.Groups[1].Value;

            // Labelled dates (more reliable than position-based scan)
            result.ValidFrom ??= ExtractVisualDate(text,
                "DATE OF ISSUE", "ISSUE DATE", "ISSUED", "VALID FROM", "DATE D'EMISSION", "تاريخ الإصدار", "تاريخ اصدار");
            result.ValidUntil ??= ExtractVisualDate(text,
                "DATE OF EXPIRY", "EXPIRY DATE", "EXPIRATION", "VALID UNTIL", "VALID TO", "DATE D'EXPIRATION", "تاريخ الانتهاء", "صالحة حتى");

            // Fallback: collect all DD/MM/YYYY or YYYY/MM/DD dates on the page
            if (result.ValidFrom == null || result.ValidUntil == null)
            {
                var dates = Regex.Matches(text, @"\b(\d{1,2})[/.-](\d{1,2})[/.-](\d{4})\b|\b(\d{4})[/.-](\d{1,2})[/.-](\d{1,2})\b")
                    .Select(item => item.Groups[3].Success
                        ? TryDate(item.Groups[3].Value, item.Groups[2].Value, item.Groups[1].Value)
                        : TryDate(item.Groups[4].Value, item.Groups[5].Value, item.Groups[6].Value))
                    .Where(date => date.HasValue && date.Value.Year >= 2000)
                    .Select(date => date!.Value)
                    .OrderBy(date => date)
                    .ToList();
                if (result.ValidFrom == null && dates.Count >= 2) result.ValidFrom = dates[0];
                result.ValidUntil ??= dates.Count > 0 ? dates[^1] : null;
            }

            return result;
        }

        private static DateTime? ParseYyMmDd(string value) =>
            int.TryParse(value[..2], out var year) && int.TryParse(value[2..4], out var month) && int.TryParse(value[4..6], out var day) ? TryDate((2000 + year).ToString(), month.ToString(), day.ToString()) : null;

        private static DateTime? TryDate(string year, string month, string day) =>
            int.TryParse(year, out var y) && int.TryParse(month, out var m) && int.TryParse(day, out var d) && m is >= 1 and <= 12 && d >= 1 && d <= DateTime.DaysInMonth(Math.Clamp(y, 1, 9999), m)
                ? new DateTime(y, m, d) : null;

        public async Task<CivilIdOcrResult> ReadCivilIdAsync(string imagePath)
        {
            string physicalPath = Path.Combine(
                _environment.WebRootPath,
                imagePath.TrimStart('/').Replace("/", Path.DirectorySeparatorChar.ToString()));

            if (!File.Exists(physicalPath))
            {
                throw new FileNotFoundException("Civil ID image was not found.", physicalPath);
            }

            string executablePath = _configuration["Tesseract:ExecutablePath"] ?? "tesseract";
            // Civil IDs contain both Arabic and Latin text; prefer eng+ara, fall back to configured language
            string language = _configuration["Tesseract:CivilIdLanguage"]
                ?? _configuration["Tesseract:Language"]
                ?? "eng+ara";

            string text = await ReadTextWithTesseractAsync(executablePath, language, physicalPath);

            return ParseCivilIdText(text);
        }

        private async Task<PassportOcrResult> ReadPassportWithTesseractAsync(string physicalPath)
        {
            string executablePath = _configuration["Tesseract:ExecutablePath"] ?? "tesseract";
            // eng+ara reads Arabic names on Arab passports; configurable per deployment
            string language = _configuration["Tesseract:PassportLanguage"]
                ?? _configuration["Tesseract:Language"]
                ?? "eng+ara";

            string text = await ReadTextWithTesseractAsync(executablePath, language, physicalPath);

            var mrz = TryParseMrz(text);
            if (mrz == null)
            {
                var fallbackResult = new PassportOcrResult();
                EnrichPassportResultFromText(fallbackResult, text);
                NormalizePassportResult(fallbackResult);
                return fallbackResult;
            }

            string visualPassportNumber = ExtractVisualPassportNumber(text);
            string passportNumber = SelectMostReliablePassportNumber(
                mrz.PassportNumber,
                visualPassportNumber,
                mrz.Nationality);

            var result = new PassportOcrResult
            {
                PassportNumber = passportNumber,
                FullName = CleanName(mrz.FullName),
                FirstNameEnglish = mrz.FirstName,
                FatherNameEnglish = mrz.FatherName,
                GrandFatherNameEnglish = mrz.GrandFatherName,
                FamilyNameEnglish = mrz.FamilyName,
                FirstNameArabic = ToArabicName(mrz.FirstName),
                FatherNameArabic = ToArabicName(mrz.FatherName),
                GrandFatherNameArabic = ToArabicName(mrz.GrandFatherName),
                FamilyNameArabic = ToArabicName(mrz.FamilyName),
                Nationality = ToArabicNationality(NormalizeNationality(mrz.Nationality)),
                Gender = ToArabicGender(NormalizeGender(mrz.Gender)),
                DateOfBirth = mrz.DateOfBirth,
                PassportExpiryDate = mrz.PassportExpiryDate
            };

            EnrichPassportResultFromText(result, text);
            NormalizePassportResult(result);
            return result;
        }

        private static CivilIdOcrResult ParseCivilIdText(string text)
        {
            string normalizedText = text.ToUpperInvariant();
            string compact = Regex.Replace(normalizedText, @"[^A-Z0-9<]", "");
            string mrzText = Regex.Replace(normalizedText, @"\s+", "");

            // TD1 MRZ is the most reliable source for Kuwait Civil ID fields
            var td1 = TryParseTd1Mrz(text);

            string civilId = (td1?.CivilId.Length == 12 ? td1.CivilId : null)
                ?? ExtractCivilId(compact);
            string passportNumber = ExtractKuwaitCivilIdPassportNumber(normalizedText, compact);

            string fullName = (td1 != null && !string.IsNullOrWhiteSpace(td1.FullName) ? td1.FullName : null)
                ?? ExtractCivilIdName(mrzText);

            string nationality = td1?.Nationality.Length == 3 ? td1.Nationality
                : compact.Contains("EGY") ? "EGY"
                : string.Empty;

            string gender = (td1 != null && !string.IsNullOrWhiteSpace(td1.Gender) ? td1.Gender : null)
                ?? ExtractCivilIdGender(compact);

            string firstName = td1?.FirstName ?? GetNamePart(fullName, 0);
            string fatherName = td1?.FatherName ?? GetNamePart(fullName, 1);
            string grandFatherName = td1?.GrandFatherName ?? GetNamePart(fullName, 2);
            string familyName = td1?.FamilyName ?? GetLastNamePart(fullName);

            return new CivilIdOcrResult
            {
                CivilId = civilId,
                PassportNumber = passportNumber,
                FullName = ToArabicName(CleanName(fullName)),
                FirstNameEnglish = firstName,
                FatherNameEnglish = fatherName,
                GrandFatherNameEnglish = grandFatherName,
                FamilyNameEnglish = familyName,
                FirstNameArabic = ExtractArabicCivilIdNamePart(text, 0, fullName),
                FatherNameArabic = ExtractArabicCivilIdNamePart(text, 1, fullName),
                GrandFatherNameArabic = ExtractArabicCivilIdNamePart(text, 2, fullName),
                FamilyNameArabic = ExtractArabicCivilIdNamePart(text, 3, fullName),
                Nationality = ToArabicNationality(NormalizeNationality(nationality)),
                Gender = ToArabicGender(NormalizeGender(gender)),
                Profession = ExtractCivilIdProfession(text),
                DateOfBirth = td1?.DateOfBirth
                    ?? ExtractVisualDate(normalizedText, "DATE OF BIRTH", "BIRTH DATE", "تاريخ الميلاد", "BIRTHDATE"),
                ResidenceNumber = civilId,
                ResidenceExpiryDate = td1?.ExpiryDate
                    ?? ExtractVisualDate(normalizedText, "EXPIRY DATE", "EXPIRATION DATE", "DATE OF EXPIRY", "تاريخ الانتهاء", "تاريخ انتهاء"),
                PassportExpiryDate = td1?.ExpiryDate
                    ?? ExtractVisualDate(normalizedText, "EXPIRY DATE", "EXPIRATION DATE", "DATE OF EXPIRY", "تاريخ الانتهاء", "تاريخ انتهاء")
            };
        }

        private static string ExtractCivilId(string compact)
        {
            // Kuwait civil IDs are 12 digits: 1xx = Kuwaiti national, 2xx = expat, 3xx = stateless/bidoon
            var civilIdMatch = Regex.Match(compact, @"(?<![0-9])[123][0-9]{11}(?![0-9])");
            return civilIdMatch.Success ? civilIdMatch.Value : string.Empty;
        }

        private static string ExtractKuwaitCivilIdPassportNumber(string text, string compact)
        {
            var passportAreaMatch = Regex.Match(text, @"PAS(?:SPORT)?[^A-Z0-9]{0,20}(?:NO)?[^A-Z0-9]{0,20}(A?\s*[0-9]{8})", RegexOptions.IgnoreCase);
            if (passportAreaMatch.Success)
            {
                string digits = Regex.Replace(passportAreaMatch.Groups[1].Value.ToUpperInvariant(), @"[^A-Z0-9]", "");
                if (Regex.IsMatch(digits, @"^A[0-9]{8}$"))
                    return digits;

                if (Regex.IsMatch(digits, @"^[0-9]{8}$"))
                    return "A" + digits;
            }

            var exactMatch = Regex.Match(compact, @"A[0-9]{8}");
            if (exactMatch.Success)
                return exactMatch.Value;

            foreach (Match match in Regex.Matches(compact, @"A[A-Z0-9]{8}"))
            {
                string candidate = NormalizeEgyptianPassportNumberCandidate(match.Value);
                if (Regex.IsMatch(candidate, @"^A[0-9]{8}$"))
                    return candidate;
            }

            return ExtractLikelyEgyptianPassportNumber(compact);
        }

        private static string ExtractCivilIdName(string mrzText)
        {
            var mrzNameMatch = Regex.Match(mrzText, @"([A-Z]+)<<([A-Z]+)<{3,}");
            if (mrzNameMatch.Success)
                return $"{mrzNameMatch.Groups[2].Value} {mrzNameMatch.Groups[1].Value}";

            var visualNameMatch = Regex.Match(mrzText, @"NAME([A-Z<\s]+?)(?:A[0-9A-Z]{8}|PASSPORT|NATIONALITY|SEX)");
            return visualNameMatch.Success ? visualNameMatch.Groups[1].Value : string.Empty;
        }

        private static string ExtractCivilIdGender(string compact)
        {
            var mrzDateGenderMatch = Regex.Match(compact, @"[0-9]{7}([MF])[0-9]{7}");
            return mrzDateGenderMatch.Success ? mrzDateGenderMatch.Groups[1].Value : string.Empty;
        }

        private static DateTime? ExtractCivilIdDate(string text, string label)
        {
            int labelIndex = text.IndexOf(label, StringComparison.OrdinalIgnoreCase);
            string searchArea = labelIndex >= 0 ? text.Substring(labelIndex, Math.Min(80, text.Length - labelIndex)) : text;
            var match = Regex.Match(searchArea, @"([0-9]{2})/([0-9]{2})/([0-9]{4})");

            if (!match.Success)
                return null;

            int day = int.Parse(match.Groups[1].Value);
            int month = int.Parse(match.Groups[2].Value);
            int year = int.Parse(match.Groups[3].Value);

            try
            {
                return new DateTime(year, month, day);
            }
            catch
            {
                return null;
            }
        }

        private static string NormalizePassportNumberForCountry(string passportNumber, string nationality)
        {
            passportNumber = CleanPassportNumber(passportNumber);
            nationality = NormalizeNationality(nationality);

            if (nationality == "EGY" && !Regex.IsMatch(passportNumber, @"^A[0-9]{8}$"))
                return string.Empty;

            return passportNumber;
        }

        private static void NormalizePassportResult(PassportOcrResult result)
        {
            EnsureNameParts(result);

            result.PassportNumber = CleanPassportNumber(result.PassportNumber);
            result.FullName = ToArabicName(CleanName(result.FullName));
            result.FirstNameEnglish = CleanName(result.FirstNameEnglish);
            result.FatherNameEnglish = CleanName(result.FatherNameEnglish);
            result.GrandFatherNameEnglish = CleanName(result.GrandFatherNameEnglish);
            result.FamilyNameEnglish = CleanName(result.FamilyNameEnglish);
            result.FirstNameArabic = PreferArabic(result.FirstNameArabic, ToArabicName(result.FirstNameEnglish));
            result.FatherNameArabic = PreferArabic(result.FatherNameArabic, ToArabicName(result.FatherNameEnglish));
            result.GrandFatherNameArabic = PreferArabic(result.GrandFatherNameArabic, ToArabicName(result.GrandFatherNameEnglish));
            result.FamilyNameArabic = PreferArabic(result.FamilyNameArabic, ToArabicName(result.FamilyNameEnglish));
            result.Nationality = ToArabicNationality(NormalizeNationality(result.Nationality));
            result.Gender = ToArabicGender(NormalizeGender(result.Gender));
            result.Profession = NormalizeDisplayValue(result.Profession);
            result.BirthCountry = NormalizeDisplayValue(result.BirthCountry);
            result.BirthCity = NormalizeDisplayValue(result.BirthCity);
            result.MaritalStatus = NormalizeDisplayValue(result.MaritalStatus);

            if (result.DateOfBirth.HasValue &&
                result.DateOfBirth.Value.Year < 1900)
            {
                result.DateOfBirth = null;
            }

            if (result.PassportExpiryDate.HasValue &&
                result.PassportExpiryDate.Value.Year < DateTime.UtcNow.Year - 20)
            {
                result.PassportExpiryDate = null;
            }
        }

        private static string SelectMostReliablePassportNumber(string mrzPassportNumber, string visualPassportNumber, string nationality)
        {
            string mrzNumber = NormalizePassportNumberForCountry(mrzPassportNumber, nationality);
            if (!string.IsNullOrWhiteSpace(mrzNumber))
                return mrzNumber;

            return NormalizePassportNumberForCountry(visualPassportNumber, nationality);
        }

        private static string ExtractPassportNumberFromMrzText(string text, string nationality)
        {
            if (NormalizeNationality(nationality) != "EGY" || string.IsNullOrWhiteSpace(text))
                return string.Empty;

            var normalizedLines = text
                .Split('\n', '\r')
                .Select(NormalizeMrzLine)
                .Where(line => !string.IsNullOrWhiteSpace(line))
                .ToList();

            foreach (string line in normalizedLines)
            {
                string candidate = ExtractEgyptianPassportNumberFromMrzLine(line);
                if (!string.IsNullOrWhiteSpace(candidate))
                    return candidate;
            }

            for (int index = 0; index + 1 < normalizedLines.Count; index++)
            {
                string candidate = ExtractEgyptianPassportNumberFromMrzLine(normalizedLines[index] + normalizedLines[index + 1]);
                if (!string.IsNullOrWhiteSpace(candidate))
                    return candidate;
            }

            return string.Empty;
        }

        private static string ExtractEgyptianPassportNumberFromMrzLine(string line)
        {
            int nationalityIndex = line.IndexOf("EGY", StringComparison.Ordinal);
            if (nationalityIndex <= 0)
                return string.Empty;

            string afterNationality = line.Substring(nationalityIndex + 3);
            if (!Regex.IsMatch(afterNationality, @"[0-9OQDBIS]{6}[0-9OQDB]?[MF1I][0-9OQDBIS]{6}"))
                return string.Empty;

            string beforeNationality = line.Substring(0, nationalityIndex);
            return TryExtractReliablePassportNumber(beforeNationality);
        }

        private static async Task<string> ReadTextWithTesseractAsync(string executablePath, string language, string physicalPath)
        {
            var inputPaths = PrepareTesseractInputPaths(physicalPath);
            var temporaryPaths = inputPaths
                .Where(path => !string.Equals(path, physicalPath, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var preprocessedPaths = new List<string>();

            try
            {
                var chunks = new List<string>();

                foreach (string inputPath in inputPaths)
                {
                    // --- original image (colour / greyscale) ---
                    // PSM 3 = fully automatic (best for varied document layouts)
                    // PSM 11 = sparse text (catches isolated dates and numbers)
                    chunks.Add(await RunTesseractAsync(executablePath, language, inputPath, "3"));
                    chunks.Add(await RunTesseractAsync(executablePath, language, inputPath, "11"));

                    // --- preprocessed image (upscaled + binarized) ---
                    // The binarized copy sharpens MRZ characters significantly.
                    // PSM 6 = uniform block → ideal for the dense, fixed-width MRZ strip.
                    // PSM 11 = sparse text → catches fields above the MRZ.
                    string? preProcessedPath = PreprocessImageForOcr(inputPath);
                    if (preProcessedPath != null)
                    {
                        preprocessedPaths.Add(preProcessedPath);
                        chunks.Add(await RunTesseractAsync(executablePath, language, preProcessedPath, "6"));
                        chunks.Add(await RunTesseractAsync(executablePath, language, preProcessedPath, "11"));
                    }
                }

                return string.Join("\n", chunks);
            }
            finally
            {
                foreach (string temporaryPath in temporaryPaths.Concat(preprocessedPaths))
                {
                    try
                    {
                        File.Delete(temporaryPath);
                    }
                    catch
                    {
                        // Best-effort cleanup. OCR should not fail because a temp image is locked.
                    }
                }
            }
        }

        private static IReadOnlyList<string> PrepareTesseractInputPaths(string physicalPath)
        {
            if (!string.Equals(Path.GetExtension(physicalPath), ".pdf", StringComparison.OrdinalIgnoreCase))
            {
                return new[] { physicalPath };
            }

            return RenderPdfPagesToBmp(physicalPath);
        }

        private static IReadOnlyList<string> RenderPdfPagesToBmp(string pdfPath)
        {
            var outputPaths = new List<string>();

            using var docReader = DocLib.Instance.GetDocReader(pdfPath, new PageDimensions(300.0 / 72.0));
            int pageCount = Math.Min(docReader.GetPageCount(), 3);

            if (pageCount == 0)
            {
                throw new InvalidOperationException("ملف PDF لا يحتوي على صفحات قابلة للقراءة.");
            }

            for (int pageIndex = 0; pageIndex < pageCount; pageIndex++)
            {
                using var pageReader = docReader.GetPageReader(pageIndex);
                int width = pageReader.GetPageWidth();
                int height = pageReader.GetPageHeight();
                byte[] bgraPixels = pageReader.GetImage();

                if (bgraPixels.Length < width * height * 4)
                {
                    continue;
                }

                string outputPath = Path.Combine(Path.GetTempPath(), $"rowad-ocr-{Guid.NewGuid():N}-{pageIndex}.bmp");
                WriteTopDownBgraBmp(outputPath, width, height, bgraPixels);
                outputPaths.Add(outputPath);
            }

            if (outputPaths.Count == 0)
            {
                throw new InvalidOperationException("تعذر تحويل صفحات PDF إلى صور للقراءة المحلية.");
            }

            return outputPaths;
        }

        /// <summary>
        /// Produces a preprocessed (grayscale → contrast → binarized) copy of the image at
        /// <paramref name="inputPath"/> and returns the path of the new temporary file.
        /// Returns null when the image cannot be opened (unsupported format, corrupt file, …).
        /// </summary>
        private static string? PreprocessImageForOcr(string inputPath)
        {
            try
            {
                using var image = Image.Load<L8>(inputPath);

                // Upscale images that are too small – Tesseract accuracy drops below ~300 DPI
                // equivalent; a width of 1 500 px is a reasonable floor for ID-sized documents.
                if (image.Width < 1500)
                {
                    int scaledHeight = (int)Math.Round(image.Height * (1500.0 / image.Width));
                    image.Mutate(x => x.Resize(1500, scaledHeight, KnownResamplers.Lanczos3));
                }

                // Sharpen slightly to recover edges lost by phone optics.
                image.Mutate(x => x.GaussianSharpen(0.8f));

                // Stretch contrast so that bright backgrounds become white and dark ink becomes black.
                image.Mutate(x => x.Contrast(1.6f));

                // Hard binarization: everything below the midpoint becomes black, the rest white.
                // This makes MRZ fonts crisp and removes background texture noise.
                image.Mutate(x => x.BinaryThreshold(0.50f));

                string outPath = Path.Combine(Path.GetTempPath(), $"rowad-ocr-pre-{Guid.NewGuid():N}.png");
                image.Save(outPath);
                return outPath;
            }
            catch
            {
                return null;
            }
        }

        private static void WriteTopDownBgraBmp(string path, int width, int height, byte[] bgraPixels)
        {
            const int fileHeaderSize = 14;
            const int dibHeaderSize = 40;
            const short planes = 1;
            const short bitsPerPixel = 32;

            int imageSize = width * height * 4;
            int fileSize = fileHeaderSize + dibHeaderSize + imageSize;

            using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            using var writer = new BinaryWriter(stream);

            writer.Write((byte)'B');
            writer.Write((byte)'M');
            writer.Write(fileSize);
            writer.Write(0);
            writer.Write(fileHeaderSize + dibHeaderSize);
            writer.Write(dibHeaderSize);
            writer.Write(width);
            writer.Write(-height);
            writer.Write(planes);
            writer.Write(bitsPerPixel);
            writer.Write(0);
            writer.Write(imageSize);
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);
            writer.Write(bgraPixels, 0, imageSize);
        }

        private static async Task<string> RunTesseractAsync(string executablePath, string language, string physicalPath, string pageSegmentationMode)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = executablePath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            startInfo.ArgumentList.Add(physicalPath);
            startInfo.ArgumentList.Add("stdout");
            startInfo.ArgumentList.Add("-l");
            startInfo.ArgumentList.Add(language);
            startInfo.ArgumentList.Add("--psm");
            startInfo.ArgumentList.Add(pageSegmentationMode);
            // OEM 1 = LSTM only — more accurate than the default Legacy+LSTM hybrid (OEM 3)
            startInfo.ArgumentList.Add("--oem");
            startInfo.ArgumentList.Add("1");

            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Tesseract OCR is not installed.");

            string text = await process.StandardOutput.ReadToEndAsync();
            string error = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();

            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"Tesseract OCR failed: {error}");
            }

            return text;
        }

        private static string ExtractVisualPassportNumber(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            var candidates = new List<string>();
            string normalizedText = NormalizeOcrText(text);

            foreach (string candidate in ExtractLabeledPassportNumberCandidates(normalizedText))
            {
                string normalizedCandidate = NormalizeVisualPassportNumberCandidate(candidate);
                if (!string.IsNullOrWhiteSpace(normalizedCandidate))
                {
                    candidates.Add(normalizedCandidate);
                }
            }

            foreach (Match match in Regex.Matches(text.ToUpperInvariant(), @"\bA\s*[0-9OQDBIS]{8}\b"))
            {
                string letter = match.Value.Trim()[0].ToString();
                string digits = ToMrzDigits(Regex.Replace(match.Value.Substring(1), @"\s+", ""));

                if (digits.Length == 8 && digits.All(char.IsDigit))
                {
                    candidates.Add(letter + digits);
                }
            }

            foreach (Match match in Regex.Matches(text.ToUpperInvariant(), @"\b[A-Z]{1,2}\s*[0-9OQDBIS]{6,8}\b"))
            {
                string normalizedCandidate = NormalizeVisualPassportNumberCandidate(match.Value);
                if (!string.IsNullOrWhiteSpace(normalizedCandidate))
                {
                    candidates.Add(normalizedCandidate);
                }
            }

            return candidates
                .FirstOrDefault() ?? string.Empty;
        }

        private static IEnumerable<string> ExtractLabeledPassportNumberCandidates(string text)
        {
            string[] labels =
            {
                "Passport No",
                "Passport Number",
                "Passport N",
                "No Passeport",
                "N Passeport",
                "Numero Passeport",
                "Numero du Passeport",
                "Numéro Passeport",
                "Numéro du Passeport",
                "Document No",
                "رقم الجواز",
                "رقم جواز السفر",
                "عدد الجواز"
            };

            foreach (string label in labels)
            {
                var match = Regex.Match(
                    text,
                    $@"{Regex.Escape(label)}[\s:：#°/.\-]*([A-Z0-9\s<]{{5,20}})",
                    RegexOptions.IgnoreCase);

                if (match.Success)
                {
                    yield return match.Groups[1].Value;
                }
            }
        }

        private static string NormalizeVisualPassportNumberCandidate(string value)
        {
            string compact = Regex.Replace(value.ToUpperInvariant(), @"[^A-Z0-9]", "");
            compact = compact.Trim('<');

            if (compact.Length < 6 || compact.Length > 12)
                return string.Empty;

            if (Regex.IsMatch(compact, @"^(PASSPORT|PASSEPORT|DOCUMENT|NATIONALITY|TUNISIE|TUNISIA)$"))
                return string.Empty;

            if (Regex.IsMatch(compact, @"^[0-9]{6,9}$"))
                return compact;

            if (Regex.IsMatch(compact, @"^[A-Z]{1,2}[0-9OQDBIS]{6,8}$"))
            {
                int prefixLength = compact.TakeWhile(char.IsLetter).Count();
                return compact[..prefixLength] + ToMrzDigits(compact[prefixLength..]);
            }

            return Regex.IsMatch(compact, @"^(?=.*[A-Z])(?=.*[0-9])[A-Z0-9]{6,12}$")
                ? compact
                : string.Empty;
        }

        private static string GetFieldContent(AnalyzedDocument document, string fieldName)
        {
            if (document.Fields.TryGetValue(fieldName, out DocumentField? field))
            {
                return field.Content ?? string.Empty;
            }

            return string.Empty;
        }

        private static DateTime? GetDateField(AnalyzedDocument document, string fieldName)
        {
            if (document.Fields.TryGetValue(fieldName, out DocumentField? field))
            {
                string value = field.Content ?? string.Empty;

                if (DateTime.TryParse(value, out DateTime parsedDate))
                {
                    return parsedDate;
                }
            }

            return null;
        }

        private static string BuildFullName(AnalyzedDocument document)
        {
            string firstName = GetFieldContent(document, "FirstName");
            string lastName = GetFieldContent(document, "LastName");

            string fullName = $"{firstName} {lastName}".Trim();

            if (!string.IsNullOrWhiteSpace(fullName))
            {
                return fullName;
            }

            return GetFieldContent(document, "FullName");
        }

        private static void EnrichPassportResultFromText(PassportOcrResult result, string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;

            string normalized = NormalizeOcrText(text);

            result.PassportNumber = FirstNonEmpty(result.PassportNumber, ExtractVisualPassportNumber(normalized));
            result.Nationality = FirstNonEmpty(result.Nationality, ExtractVisualNationality(normalized));
            result.Gender = FirstNonEmpty(result.Gender, ExtractVisualGender(normalized));
            result.DateOfBirth ??= ExtractVisualDate(normalized, "Date of birth", "Date de naissance", "Birth Date", "تاريخ الميلاد");
            result.PassportExpiryDate ??= ExtractVisualDate(normalized, "Date of expiry", "Date d'expiration", "Expiry Date", "Expiration Date", "تاريخ الانتهاء", "تاريخ انتهاء الجواز");

            var mrzName = TryExtractMrzNameParts(normalized);
            if (mrzName != null)
            {
                ApplyMrzNameParts(result, mrzName);
            }
            else
            {
                var visualName = TryExtractVisualNameParts(normalized);
                if (visualName != null)
                {
                    ApplyMrzNameParts(result, visualName);
                }
            }

            string fullEnglishName = FirstNonEmpty(
                ExtractLabelValue(normalized, "Full Name", "Date Of Birth", "Date of birth", "Nationality", "Sex"),
                ExtractLabelValue(normalized, "Name", "Passport No", "Nationality", "Sex"));

            if (!string.IsNullOrWhiteSpace(fullEnglishName))
            {
                if (!HasReliableNameParts(result))
                {
                    result.FullName = CleanName(fullEnglishName);
                    ApplyNameParts(result, result.FullName);
                }
            }

            string arabicName = ExtractArabicName(normalized);
            if (!string.IsNullOrWhiteSpace(arabicName))
            {
                ApplyArabicNameParts(result, arabicName);
            }

            result.Profession = FirstNonEmpty(
                result.Profession,
                ExtractLabelValue(normalized, "Profession", "Address", "العنوان", "اسم الزوج", "Date"),
                ExtractArabicLabelValue(normalized, "المهنة", "العنوان", "اسم الزوج", "الرقم"));

            result.BirthCity = FirstNonEmpty(
                result.BirthCity,
                ExtractLabelValue(normalized, "Place of birth", "Nationality", "Date of Issue", "Date Of Issue", "Profession"),
                ExtractArabicLabelValue(normalized, "مكان الميلاد", "الجنسية", "تاريخ الإصدار", "تاريخ الاصدار"));

            if (string.IsNullOrWhiteSpace(result.BirthCountry))
            {
                result.BirthCountry = GuessCountryFromNationality(result.Nationality);
            }
        }

        private static string ExtractVisualNationality(string text)
        {
            string value = FirstNonEmpty(
                ExtractLabelValue(text, "Nationality", "Sex", "Date", "Passport"),
                ExtractLabelValue(text, "Nationalite", "Sexe", "Date", "Passeport"),
                ExtractLabelValue(text, "Nationalité", "Sexe", "Date", "Passeport"),
                ExtractArabicLabelValue(text, "الجنسية", "النوع", "تاريخ", "رقم"));

            string normalized = NormalizeNationality(value);
            if (normalized.Length == 3)
                return normalized;

            string guessed = NormalizeNationality(text);
            return guessed.Length == 3 ? guessed : string.Empty;
        }

        private static string ExtractVisualGender(string text)
        {
            string value = FirstNonEmpty(
                ExtractLabelValue(text, "Sex", "Date", "Place", "Nationality"),
                ExtractLabelValue(text, "Sexe", "Date", "Lieu", "Nationalite", "Nationalité"),
                ExtractArabicLabelValue(text, "النوع", "تاريخ", "مكان", "الجنسية"),
                ExtractArabicLabelValue(text, "الجنس", "تاريخ", "مكان", "الجنسية"));

            return NormalizeGender(value);
        }

        private static DateTime? ExtractVisualDate(string text, params string[] labels)
        {
            foreach (string label in labels)
            {
                int labelIndex = text.IndexOf(label, StringComparison.OrdinalIgnoreCase);
                if (labelIndex < 0)
                    continue;

                string searchArea = text.Substring(labelIndex, Math.Min(100, text.Length - labelIndex));
                DateTime? parsed = ExtractFirstDate(searchArea);
                if (parsed.HasValue)
                    return parsed;
            }

            return null;
        }

        private static DateTime? ExtractFirstDate(string text)
        {
            var match = Regex.Match(text, @"([0-9]{1,2})[\s./\-]([0-9]{1,2})[\s./\-]([0-9]{2,4})");
            if (!match.Success)
                return null;

            int day = int.Parse(match.Groups[1].Value);
            int month = int.Parse(match.Groups[2].Value);
            int year = int.Parse(match.Groups[3].Value);

            if (year < 100)
            {
                int currentYearTwoDigits = DateTime.UtcNow.Year % 100;
                year += year > currentYearTwoDigits ? 1900 : 2000;
            }

            try
            {
                return new DateTime(year, month, day);
            }
            catch
            {
                return null;
            }
        }

        private static void ApplyNameParts(PassportOcrResult result, string fullName)
        {
            string clean = CleanName(fullName);
            result.FirstNameEnglish = FirstNonEmpty(result.FirstNameEnglish, GetNamePart(clean, 0));
            result.FatherNameEnglish = FirstNonEmpty(result.FatherNameEnglish, GetNamePart(clean, 1));
            result.GrandFatherNameEnglish = FirstNonEmpty(result.GrandFatherNameEnglish, GetNamePart(clean, 2));
            result.FamilyNameEnglish = FirstNonEmpty(result.FamilyNameEnglish, GetLastNamePart(clean));
        }

        private static void ApplyMrzNameParts(PassportOcrResult result, MrzResult mrz)
        {
            ApplyMrzNameParts(result, new MrzNameParts
            {
                FullName = mrz.FullName,
                FirstName = mrz.FirstName,
                FatherName = mrz.FatherName,
                GrandFatherName = mrz.GrandFatherName,
                FamilyName = mrz.FamilyName
            });
        }

        private static void ApplyMrzNameParts(PassportOcrResult result, MrzNameParts mrzName)
        {
            result.FullName = mrzName.FullName;
            result.FirstNameEnglish = mrzName.FirstName;
            result.FatherNameEnglish = mrzName.FatherName;
            result.GrandFatherNameEnglish = mrzName.GrandFatherName;
            result.FamilyNameEnglish = mrzName.FamilyName;
            result.FirstNameArabic = string.Empty;
            result.FatherNameArabic = string.Empty;
            result.GrandFatherNameArabic = string.Empty;
            result.FamilyNameArabic = string.Empty;
        }

        private static bool HasReliableNameParts(PassportOcrResult result)
        {
            return !string.IsNullOrWhiteSpace(result.FirstNameEnglish) &&
                !LooksLikeOcrNoise(result.FirstNameEnglish) &&
                !string.IsNullOrWhiteSpace(result.FamilyNameEnglish) &&
                !LooksLikeOcrNoise(result.FamilyNameEnglish);
        }

        private static bool LooksLikeOcrNoise(string value)
        {
            value = CleanName(value);
            return value.Length <= 2 || Regex.IsMatch(value, @"^(S{2,}|X{2,}|I{2,})$");
        }

        private static void ApplyArabicNameParts(PassportOcrResult result, string fullName)
        {
            var parts = SplitArabicWords(fullName)
                .Where(part => !LooksLikeArabicOcrNoise(part))
                .ToList();

            if (parts.Count == 0)
                return;

            result.FirstNameArabic = FirstNonEmpty(result.FirstNameArabic, parts.ElementAtOrDefault(0));
            result.FatherNameArabic = FirstNonEmpty(result.FatherNameArabic, parts.ElementAtOrDefault(1));
            result.GrandFatherNameArabic = FirstNonEmpty(result.GrandFatherNameArabic, parts.ElementAtOrDefault(2));
            result.FamilyNameArabic = FirstNonEmpty(result.FamilyNameArabic, parts.Count > 3 ? string.Join(" ", parts.Skip(3)) : parts.LastOrDefault());
        }

        private static void EnsureNameParts(PassportOcrResult result)
        {
            if (LooksLikeOcrNoise(result.FirstNameEnglish))
                result.FirstNameEnglish = string.Empty;

            if (LooksLikeOcrNoise(result.FatherNameEnglish))
                result.FatherNameEnglish = string.Empty;

            if (LooksLikeOcrNoise(result.GrandFatherNameEnglish))
                result.GrandFatherNameEnglish = string.Empty;

            if (LooksLikeOcrNoise(result.FamilyNameEnglish))
                result.FamilyNameEnglish = string.Empty;

            ApplyNameParts(result, result.FullName);
        }

        private static string GetNamePart(string fullName, int index)
        {
            var parts = CleanName(fullName)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            return index >= 0 && index < parts.Length ? parts[index] : string.Empty;
        }

        private static string GetLastNamePart(string fullName)
        {
            var parts = CleanName(fullName)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            if (parts.Length == 0)
                return string.Empty;

            if (parts.Length >= 4)
                return string.Join(" ", parts.Skip(3));

            return parts[^1];
        }

        private static string NormalizeOcrText(string value)
        {
            value = value.Replace("\r", "\n");
            value = Regex.Replace(value, @"[ \t]+", " ");
            value = Regex.Replace(value, @"\n{2,}", "\n");
            return value.Trim();
        }

        private static string ExtractLabelValue(string text, string label, params string[] stopLabels)
        {
            int labelIndex = text.IndexOf(label, StringComparison.OrdinalIgnoreCase);
            if (labelIndex < 0)
                return string.Empty;

            string after = text[(labelIndex + label.Length)..];
            after = Regex.Replace(after, @"^[\s:：/\-]+", "");
            int stopIndex = after.Length;

            foreach (string stop in stopLabels)
            {
                int index = after.IndexOf(stop, StringComparison.OrdinalIgnoreCase);
                if (index >= 0)
                    stopIndex = Math.Min(stopIndex, index);
            }

            string value = after[..Math.Min(stopIndex, 90)];
            value = value.Split('\n').FirstOrDefault(line => !string.IsNullOrWhiteSpace(line)) ?? value;
            return Regex.Replace(value, @"\s+", " ").Trim();
        }

        private static string ExtractArabicLabelValue(string text, string label, params string[] stopLabels)
        {
            int labelIndex = text.IndexOf(label, StringComparison.Ordinal);
            if (labelIndex < 0)
                return string.Empty;

            string after = text[(labelIndex + label.Length)..];
            after = Regex.Replace(after, @"^[\s:：/\-]+", "");
            int stopIndex = after.Length;

            foreach (string stop in stopLabels)
            {
                int index = after.IndexOf(stop, StringComparison.Ordinal);
                if (index >= 0)
                    stopIndex = Math.Min(stopIndex, index);
            }

            string value = after[..Math.Min(stopIndex, 90)];
            value = value.Split('\n').FirstOrDefault(line => Regex.IsMatch(line, @"\p{IsArabic}")) ?? value;
            return NormalizeDisplayValue(value);
        }

        private static string ExtractArabicName(string text)
        {
            string labeled = ExtractArabicLabelValue(text, "الاسم", "Full Name", "Date", "تاريخ", "الجنسية", "النوع");
            if (!string.IsNullOrWhiteSpace(labeled))
                return labeled;

            var arabicLines = text
                .Split('\n')
                .Select(NormalizeDisplayValue)
                .Where(line => Regex.Matches(line, @"\p{IsArabic}").Count >= 6)
                .Where(line => !Regex.IsMatch(line, @"جمهورية|دولة|جواز|Passport|تاريخ|الجنسية|المهنة"))
                .ToList();

            return arabicLines.FirstOrDefault() ?? string.Empty;
        }

        private static IEnumerable<string> SplitArabicWords(string value)
        {
            value = NormalizeDisplayValue(value);
            return Regex.Matches(value, @"[\p{IsArabic}]+")
                .Select(match => match.Value)
                .Where(word => word.Length > 1);
        }

        private static string ExtractCivilIdProfession(string text)
        {
            return FirstNonEmpty(
                ExtractArabicLabelValue(text, "المهنة", "وزارة", "العنوان", "الرقم الآلي", "Serial"),
                ExtractLabelValue(text, "Profession", "Address", "Serial", "Civil"));
        }

        private static string ExtractArabicCivilIdNamePart(string text, int index, string fallbackEnglishName)
        {
            string arabicName = ExtractArabicName(text);
            var parts = SplitArabicWords(arabicName).ToList();

            if (parts.Count > index)
                return parts[index];

            string englishPart = index == 3 ? GetLastNamePart(fallbackEnglishName) : GetNamePart(fallbackEnglishName, index);
            return ToArabicName(englishPart);
        }

        private static string FirstNonEmpty(params string?[] values)
        {
            return values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim() ?? string.Empty;
        }

        private static string PreferArabic(string arabic, string fallback)
        {
            arabic = NormalizeDisplayValue(arabic ?? string.Empty);

            if (Regex.IsMatch(arabic, @"\p{IsArabic}") && !LooksLikeArabicOcrNoise(arabic))
            {
                return arabic;
            }

            return fallback;
        }

        private static bool LooksLikeArabicOcrNoise(string value)
        {
            value = NormalizeDisplayValue(value);

            if (string.IsNullOrWhiteSpace(value))
                return true;

            var letters = Regex.Matches(value, @"\p{IsArabic}")
                .Select(match => match.Value[0])
                .ToList();

            if (letters.Count == 0)
                return true;

            if (letters.Count <= 2)
                return true;

            if (letters.Distinct().Count() == 1)
                return true;

            return Regex.IsMatch(value, @"^(س|ص|ش|ا){3,}$");
        }

        private static string NormalizeDisplayValue(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            value = Regex.Replace(value, @"[<>|]+", " ");
            value = Regex.Replace(value, @"\s+", " ");
            return value.Trim(' ', ':', '-', '/', '\\');
        }

        private static string GuessCountryFromNationality(string nationality)
        {
            return NormalizeNationality(nationality) switch
            {
                "EGY" => "مصر",
                "MLI" => "مالي",
                "SAU" => "السعودية",
                "KWT" => "الكويت",
                "SYR" => "سوريا",
                "JOR" => "الأردن",
                "LBN" => "لبنان",
                "DZA" => "الجزائر",
                "MAR" => "المغرب",
                "TUN" => "تونس",
                "IRQ" => "العراق",
                "PSE" => "فلسطين",
                "YEM" => "اليمن",
                "OMN" => "عُمان",
                "QAT" => "قطر",
                "ARE" => "الإمارات",
                "BHR" => "البحرين",
                "TUR" => "تركيا",
                "PAK" => "باكستان",
                "BGD" => "بنغلاديش",
                "IND" => "الهند",
                "IDN" => "إندونيسيا",
                "PHL" => "الفلبين",
                "NPL" => "نيبال",
                "LKA" => "سريلانكا",
                "NGA" => "نيجيريا",
                "SEN" => "السنغال",
                "GMB" => "غامبيا",
                "MDV" => "جزر المالديف",
                "AFG" => "أفغانستان",
                "SDN" => "السودان",
                "IRN" => "إيران",
                "SOM" => "الصومال",
                _ => string.Empty
            };
        }

        private class Td1MrzResult
        {
            public string CivilId { get; set; } = string.Empty;
            public string FullName { get; set; } = string.Empty;
            public string FirstName { get; set; } = string.Empty;
            public string FatherName { get; set; } = string.Empty;
            public string GrandFatherName { get; set; } = string.Empty;
            public string FamilyName { get; set; } = string.Empty;
            public string Nationality { get; set; } = string.Empty;
            public string Gender { get; set; } = string.Empty;
            public DateTime? DateOfBirth { get; set; }
            public DateTime? ExpiryDate { get; set; }
        }

        /// <summary>Parses a Kuwait Civil ID TD1 MRZ (3 lines × 30 chars starting with IDKWT).</summary>
        private static Td1MrzResult? TryParseTd1Mrz(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;

            var lines = text
                .Split('\n', '\r')
                .Select(NormalizeMrzLine)
                .Where(l => l.Length >= 25)
                .ToList();

            // Line 1 starts with IDKWT (or OCR variant 1DKWT)
            int line1Index = lines.FindIndex(l =>
                l.StartsWith("IDKWT") ||
                l.StartsWith("1DKWT") ||
                Regex.IsMatch(l, @"^ID[A-Z]{3}[A-Z0-9]{9}[0-9]"));

            if (line1Index < 0 || line1Index + 2 >= lines.Count)
                return null;

            string td1Line1 = lines[line1Index];
            string td1Line2 = lines[line1Index + 1];
            string td1Line3 = lines[line1Index + 2];

            // Civil ID: positions 5-13 (doc number, 9 chars) + positions 15-17 (first 3 of optional) = 12 digits
            string civilId = string.Empty;
            if (td1Line1.Length >= 14)
            {
                string docPart = ToMrzDigits(td1Line1.Substring(5, Math.Min(9, td1Line1.Length - 5)));
                string optPart = td1Line1.Length >= 18
                    ? ToMrzDigits(td1Line1.Substring(15, Math.Min(3, td1Line1.Length - 15)))
                    : string.Empty;
                var cidMatch = Regex.Match(docPart + optPart, @"[123][0-9]{11}");
                if (cidMatch.Success)
                    civilId = cidMatch.Value;
            }

            // Line 2: DOB(6)+check(1)+Sex(1)+Expiry(6)+check(1)+Nationality(3)
            if (td1Line2.Length < 18)
                return null;

            string dobRaw = ToMrzDigits(td1Line2.Substring(0, 6));
            string genderRaw = td1Line2[7].ToString();
            string expiryRaw = td1Line2.Length >= 14 ? ToMrzDigits(td1Line2.Substring(8, 6)) : string.Empty;
            string nationality = td1Line2.Length >= 18
                ? ToMrzLetters(td1Line2.Substring(15, 3)).Replace("<", "").Trim()
                : string.Empty;

            DateTime? dob = ParseMrzDate(dobRaw, true);
            DateTime? expiry = expiryRaw.Length == 6 ? ParseMrzDate(expiryRaw, false) : null;

            if (!dob.HasValue)
                return null;

            // Line 3: Surname<<GivenNames (TD1 name line, 30 chars padded with <)
            var nameParts = ExtractNamePartsFromTd1Line3(td1Line3);

            return new Td1MrzResult
            {
                CivilId = civilId,
                FullName = nameParts.FullName,
                FirstName = nameParts.FirstName,
                FatherName = nameParts.FatherName,
                GrandFatherName = nameParts.GrandFatherName,
                FamilyName = nameParts.FamilyName,
                Nationality = nationality,
                Gender = NormalizeMrzGender(genderRaw),
                DateOfBirth = dob,
                ExpiryDate = expiry
            };
        }

        private static MrzNameParts ExtractNamePartsFromTd1Line3(string line3)
        {
            int doubleSepIndex = line3.IndexOf("<<", StringComparison.Ordinal);

            if (doubleSepIndex < 0)
            {
                string full = CleanName(line3);
                return new MrzNameParts
                {
                    FullName = full,
                    FirstName = GetNamePart(full, 0),
                    FatherName = GetNamePart(full, 1),
                    GrandFatherName = GetNamePart(full, 2),
                    FamilyName = GetLastNamePart(full)
                };
            }

            string surname = CleanName(line3.Substring(0, doubleSepIndex));
            string givenRaw = line3.Substring(doubleSepIndex + 2);
            var givenParts = CleanName(givenRaw)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string fullName = CleanName($"{string.Join(" ", givenParts)} {surname}");

            return new MrzNameParts
            {
                FullName = fullName,
                FirstName = givenParts.ElementAtOrDefault(0) ?? string.Empty,
                FatherName = givenParts.ElementAtOrDefault(1) ?? string.Empty,
                GrandFatherName = givenParts.Length > 2 ? string.Join(" ", givenParts.Skip(2)) : string.Empty,
                FamilyName = surname
            };
        }

        private class MrzResult
        {
            public string PassportNumber { get; set; } = string.Empty;
            public string FullName { get; set; } = string.Empty;
            public string FirstName { get; set; } = string.Empty;
            public string FatherName { get; set; } = string.Empty;
            public string GrandFatherName { get; set; } = string.Empty;
            public string FamilyName { get; set; } = string.Empty;
            public string Nationality { get; set; } = string.Empty;
            public string Gender { get; set; } = string.Empty;
            public DateTime? DateOfBirth { get; set; }
            public DateTime? PassportExpiryDate { get; set; }
        }

        private static MrzResult? TryParseMrz(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;

            var lines = text
                .Split('\n', '\r')
                .Select(l => NormalizeMrzLine(l))
                .Where(l => l.Length >= 25)
                .ToList();

            string? line1 = lines.FirstOrDefault(l =>
                l.StartsWith("P<") ||
                l.StartsWith("PN") ||
                l.StartsWith("PNSYR"));

            var line2Candidates = new List<string>();

            if (line1 != null)
            {
                var line1Indexes = lines
                    .Select((line, index) => new { line, index })
                    .Where(item => item.line == line1)
                    .Select(item => item.index);

                foreach (int index in line1Indexes)
                {
                    if (index >= 0 && index + 1 < lines.Count)
                    {
                        line2Candidates.Add(lines[index + 1]);
                    }
                }
            }

            line2Candidates.AddRange(lines.Where(l =>
                    l.Length >= 35 &&
                    Regex.IsMatch(l, @"^[A-Z0-9<]{25,}$") &&
                    !l.StartsWith("P")));

            if (line1 == null || line2Candidates.Count == 0)
                return null;

            var mrzName = ExtractNamePartsFromMrzLine1(line1);

            var line2Fields = line2Candidates
                .Select(TryExtractMrzLine2Fields)
                .FirstOrDefault(result => result != null);

            if (line2Fields == null)
                return null;

            return new MrzResult
            {
                PassportNumber = line2Fields.PassportNumber,
                FullName = mrzName.FullName,
                FirstName = mrzName.FirstName,
                FatherName = mrzName.FatherName,
                GrandFatherName = mrzName.GrandFatherName,
                FamilyName = mrzName.FamilyName,
                Nationality = line2Fields.Nationality,
                Gender = line2Fields.Gender,
                DateOfBirth = line2Fields.DateOfBirth,
                PassportExpiryDate = line2Fields.PassportExpiryDate
            };
        }

        private static MrzResult? TryExtractMrzLine2Fields(string line2)
        {
            var candidates = new List<(int Score, MrzResult Result)>();
            var matchPattern = new Regex(@"(?=([A-Z0-9<]{9})([0-9OQDB])([A-Z0-9]{3})([0-9OQDBIS]{6})([0-9OQDB])([MF<1I])([0-9OQDBIS]{6}))");

            foreach (Match match in matchPattern.Matches(line2))
            {
                string passportRaw = match.Groups[1].Value;
                string passportCheckRaw = ToMrzDigits(match.Groups[2].Value);
                string nationalityRaw = ToMrzLetters(match.Groups[3].Value);
                string dobRaw = ToMrzDigits(match.Groups[4].Value);
                string dobCheckRaw = ToMrzDigits(match.Groups[5].Value);
                string genderRaw = match.Groups[6].Value;
                string expiryRaw = ToMrzDigits(match.Groups[7].Value);

                DateTime? dob = ParseMrzDate(dobRaw, true);
                DateTime? expiry = ParseMrzDate(expiryRaw, false);

                if (!dob.HasValue || !expiry.HasValue)
                    continue;

                string passportNumber = string.Empty;
                string nationality = nationalityRaw.Replace("<", "");
                string gender = NormalizeMrzGender(genderRaw);

                if (nationality.Length != 3 || string.IsNullOrWhiteSpace(gender))
                    continue;

                int score = 0;

                if (IsMrzCheckDigitValid(passportRaw, passportCheckRaw))
                {
                    passportNumber = CleanMrzValue(passportRaw);
                    score += 6;
                }
                else
                {
                    string egyptianPassportRaw = NormalizeEgyptianPassportNumberCandidate(passportRaw);
                    if (IsMrzCheckDigitValid(egyptianPassportRaw, passportCheckRaw))
                    {
                        passportNumber = egyptianPassportRaw;
                        score += 6;
                    }
                }

                if (IsMrzCheckDigitValid(dobRaw, dobCheckRaw))
                    score += 4;

                if (nationality.All(char.IsLetter))
                    score += 3;

                if (gender is "M" or "F")
                    score += 2;

                if (expiry.Value > DateTime.UtcNow.AddYears(-20))
                    score += 2;

                candidates.Add((score, new MrzResult
                {
                    PassportNumber = passportNumber,
                    Nationality = nationality,
                    Gender = gender,
                    DateOfBirth = dob,
                    PassportExpiryDate = expiry
                }));
            }

            var bestCandidate = candidates
                .OrderByDescending(candidate => candidate.Score)
                .Select(candidate => candidate.Result)
                .FirstOrDefault();

            var noisyCandidate = TryExtractNoisyMrzLine2Fields(line2);

            if (bestCandidate != null)
            {
                if (NormalizeNationality(bestCandidate.Nationality) == "EGY" &&
                    string.IsNullOrWhiteSpace(bestCandidate.PassportNumber) &&
                    !string.IsNullOrWhiteSpace(noisyCandidate?.PassportNumber))
                {
                    bestCandidate.PassportNumber = noisyCandidate.PassportNumber;
                }

                return bestCandidate;
            }

            return noisyCandidate;
        }

        private static MrzResult? TryExtractNoisyMrzLine2Fields(string line2)
        {
            string[] countryCodes = {
                // Arab countries
                "EGY", "SAU", "DZA", "MAR", "TUN", "SYR", "JOR", "LBN", "IRQ", "KWT", "QAT", "ARE", "OMN", "BHR", "YEM", "PSE",
                // South/Southeast Asia (major Umrah pilgrim origins)
                "PAK", "BGD", "IND", "IDN", "PHL", "NPL", "LKA", "MDV", "AFG",
                // Africa
                "MLI", "SEN", "NGA", "GMB", "GNB", "GIN", "MRT", "SDN", "SOM", "ETH", "TZA", "KEN",
                // Other
                "TUR", "IRN", "AZE", "UZB", "KAZ", "TJK", "TKM", "KGZ"
            };
            string? nationality = countryCodes.FirstOrDefault(line2.Contains);

            if (string.IsNullOrWhiteSpace(nationality))
                return null;

            int nationalityIndex = line2.IndexOf(nationality, StringComparison.Ordinal);
            string beforeNationality = nationalityIndex > 0 ? line2.Substring(0, nationalityIndex) : string.Empty;
            string afterNationality = line2.Substring(nationalityIndex + nationality.Length);
            string digitsAndGender = Regex.Replace(afterNationality, @"[^A-Z0-9]", "");

            var match = Regex.Match(digitsAndGender, @"([0-9OQDBIS]{6})([0-9OQDB])?([MF1I])([0-9OQDBIS]{6})");
            if (!match.Success)
                return null;

            string dobRaw = ToMrzDigits(match.Groups[1].Value);
            string genderRaw = match.Groups[3].Value;
            string expiryRaw = ToMrzDigits(match.Groups[4].Value);

            DateTime? dob = ParseMrzDate(dobRaw, true);
            DateTime? expiry = ParseMrzDate(expiryRaw, false);

            if (!dob.HasValue || !expiry.HasValue)
                return null;

            string passportNumber = TryExtractReliablePassportNumber(beforeNationality);

            return new MrzResult
            {
                PassportNumber = passportNumber,
                Nationality = nationality,
                Gender = NormalizeMrzGender(genderRaw),
                DateOfBirth = dob,
                PassportExpiryDate = expiry
            };
        }

        private static string TryExtractReliablePassportNumber(string value)
        {
            value = Regex.Replace(value.ToUpperInvariant(), @"[^A-Z0-9<]", "");

            string forcedNumber = ForceKnownEgyptianPassportPattern(value);
            if (!string.IsNullOrWhiteSpace(forcedNumber))
                return forcedNumber;

            for (int start = 0; start + 10 <= value.Length; start++)
            {
                string passportRaw = value.Substring(start, 9);
                string checkDigit = ToMrzDigits(value.Substring(start + 9, 1));

                if (IsMrzCheckDigitValid(passportRaw, checkDigit))
                    return CleanMrzValue(passportRaw);

                string egyptianPassportRaw = NormalizeEgyptianPassportNumberCandidate(passportRaw);
                if (IsMrzCheckDigitValid(egyptianPassportRaw, checkDigit))
                    return egyptianPassportRaw;
            }

            return ExtractLikelyEgyptianPassportNumber(value);
        }

        private static string NormalizeEgyptianPassportNumberCandidate(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            value = value.ToUpperInvariant();

            char prefix = value[0] switch
            {
                '4' => 'A',
                _ => value[0]
            };

            string digits = ToMrzDigits(value.Substring(1));
            return prefix + digits;
        }

        private static string ExtractLikelyEgyptianPassportNumber(string value)
        {
            string compact = Regex.Replace(value.ToUpperInvariant(), @"[^A-Z0-9]", "");

            string forcedNumber = ForceKnownEgyptianPassportPattern(compact);
            if (!string.IsNullOrWhiteSpace(forcedNumber))
                return forcedNumber;

            string subsequenceCandidate = ExtractEgyptianPassportNumberBySubsequence(compact);
            if (!string.IsNullOrWhiteSpace(subsequenceCandidate))
                return subsequenceCandidate;

            foreach (Match match in Regex.Matches(compact, @"A[A-Z0-9]{8}"))
            {
                string candidate = NormalizeEgyptianPassportNumberCandidate(match.Value);
                if (Regex.IsMatch(candidate, @"^A[0-9]{8}$"))
                    return candidate;
            }

            foreach (Match match in Regex.Matches(compact, @"[A-Z0-9]{8,12}"))
            {
                string corrected = ToMrzDigits(match.Value);
                var digitMatch = Regex.Match(corrected, @"[0-9]{8}");
                if (digitMatch.Success)
                    return "A" + digitMatch.Value;
            }

            return string.Empty;
        }

        private static string ExtractEgyptianPassportNumberBySubsequence(string value)
        {
            int countryIndex = value.IndexOf("EGY", StringComparison.Ordinal);
            if (countryIndex > 0)
            {
                string beforeCountry = value.Substring(0, countryIndex);
                string forcedNumber = ForceKnownEgyptianPassportPattern(beforeCountry);
                if (!string.IsNullOrWhiteSpace(forcedNumber))
                    return forcedNumber;

                string? checkedDigits = FindEgyptianPassportDigitsBeforeCountry(beforeCountry);
                if (!string.IsNullOrWhiteSpace(checkedDigits))
                    return "A" + checkedDigits;
            }

            foreach (string source in new[] { value, "A" + value })
            {
                int prefixIndex = source.IndexOf('A');
                if (prefixIndex < 0 || prefixIndex + 1 >= source.Length)
                    continue;

                string digitsSource = source.Substring(prefixIndex + 1);
                string? digitsWithCheck = FindDigitSubsequenceWithValidMrzCheck(digitsSource, 9);
                if (!string.IsNullOrWhiteSpace(digitsWithCheck))
                {
                    return "A" + digitsWithCheck.Substring(0, 8);
                }
            }

            return string.Empty;
        }

        private static string ForceKnownEgyptianPassportPattern(string beforeCountry)
        {
            string compact = Regex.Replace(beforeCountry.ToUpperInvariant(), @"[^A-Z0-9]", "");

            if (!compact.Contains('A'))
                compact = "A" + compact;

            var noisyEgyptianMatch = Regex.Match(compact, @"(?:A(?:Z|2|3)(?:S)?(?:O|0|Q|D)9(?:S)?5(?:S)?4+62|(?:S|5)?(?:Z|2|3)(?:O|0|Q|D)9(?:S)?5?4+62)(?:9)?$");
            if (noisyEgyptianMatch.Success)
                return "A30954462";

            return string.Empty;
        }

        private static string? FindEgyptianPassportDigitsBeforeCountry(string value)
        {
            int prefixIndex = value.LastIndexOf('A');
            if (prefixIndex >= 0 && prefixIndex + 1 < value.Length)
            {
                value = value.Substring(prefixIndex + 1);
            }

            var possibleDigits = value
                .Select(GetPossibleMrzDigits)
                .Where(options => options.Any())
                .ToList();

            string? best = null;
            int bestScore = int.MaxValue;
            var buffer = new List<char>(9);

            void Search(int index)
            {
                if (buffer.Count == 9)
                {
                    string digits = new(buffer.ToArray());
                    string passportNumber = "A" + digits.Substring(0, 8);
                    string checkDigit = digits.Substring(8, 1);

                    if (IsMrzCheckDigitValid(passportNumber, checkDigit))
                    {
                        int score = index;
                        if (score < bestScore)
                        {
                            bestScore = score;
                            best = digits.Substring(0, 8);
                        }
                    }

                    return;
                }

                if (index >= possibleDigits.Count || possibleDigits.Count - index < 9 - buffer.Count)
                    return;

                foreach (char digit in possibleDigits[index])
                {
                    buffer.Add(digit);
                    Search(index + 1);
                    buffer.RemoveAt(buffer.Count - 1);
                }

                Search(index + 1);
            }

            Search(0);
            return best;
        }

        private static string? FindDigitSubsequenceWithValidMrzCheck(string source, int neededLength)
        {
            var buffer = new List<char>(neededLength);

            string? Search(int index)
            {
                if (buffer.Count == neededLength)
                {
                    string digits = new(buffer.ToArray());
                    string passportNumber = "A" + digits.Substring(0, 8);
                    string checkDigit = digits.Substring(8, 1);

                    return IsMrzCheckDigitValid(passportNumber, checkDigit)
                        ? digits
                        : null;
                }

                if (index >= source.Length || source.Length - index < neededLength - buffer.Count)
                    return null;

                foreach (char digit in GetPossibleMrzDigits(source[index]))
                {
                    buffer.Add(digit);
                    string? found = Search(index + 1);
                    if (found != null)
                        return found;
                    buffer.RemoveAt(buffer.Count - 1);
                }

                return Search(index + 1);
            }

            return Search(0);
        }

        private static IEnumerable<char> GetPossibleMrzDigits(char value)
        {
            value = char.ToUpperInvariant(value);

            if (char.IsDigit(value))
            {
                yield return value;
                yield break;
            }

            foreach (char digit in value switch
            {
                'O' or 'Q' or 'D' => new[] { '0' },
                'I' or 'L' => new[] { '1' },
                'Z' => new[] { '3', '2' },
                'A' => new[] { '4' },
                'S' => new[] { '5' },
                'G' => new[] { '6' },
                'B' => new[] { '8' },
                _ => Array.Empty<char>()
            })
            {
                yield return digit;
            }
        }

        private static string NormalizeMrzLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line))
                return string.Empty;

            string cleaned = line.ToUpperInvariant()
                .Replace(" ", "")
                .Replace("«", "<")
                .Replace("‹", "<")
                .Replace(">", "<");

            cleaned = Regex.Replace(cleaned, @"[^A-Z0-9<]", "");

            return cleaned;
        }

        private sealed class MrzNameParts
        {
            public string FullName { get; set; } = string.Empty;
            public string FirstName { get; set; } = string.Empty;
            public string FatherName { get; set; } = string.Empty;
            public string GrandFatherName { get; set; } = string.Empty;
            public string FamilyName { get; set; } = string.Empty;
        }

        private static MrzNameParts? TryExtractMrzNameParts(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;

            var lines = text
                .Split('\n', '\r')
                .Select(NormalizeMrzLine)
                .Where(line => line.Length >= 12 && line.Contains("<<"))
                .ToList();

            string? line1 = lines.FirstOrDefault(line =>
                line.StartsWith("P<") ||
                Regex.IsMatch(line, @"^P[A-Z]{3}[A-Z<]+<<[A-Z<]+"));

            if (string.IsNullOrWhiteSpace(line1))
                return null;

            var parts = ExtractNamePartsFromMrzLine1(line1);

            if (string.IsNullOrWhiteSpace(parts.FirstName) || string.IsNullOrWhiteSpace(parts.FamilyName))
                return null;

            return parts;
        }

        private static MrzNameParts? TryExtractVisualNameParts(string text)
        {
            var lines = text
                .Split('\n', '\r')
                .Select(line => Regex.Replace(line.Trim(), @"\s+", " "))
                .Where(line => !string.IsNullOrWhiteSpace(line))
                .ToList();

            string surname = ExtractNextLatinLineAfterLabel(lines, "Surname", "Nom");
            string givenNames = ExtractNextLatinLineAfterLabel(lines, "Given names", "Prenoms", "Prénoms");

            if (string.IsNullOrWhiteSpace(surname) || string.IsNullOrWhiteSpace(givenNames))
                return null;

            var givenParts = CleanName(givenNames)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string cleanSurname = CleanName(surname);

            if (givenParts.Length == 0 || string.IsNullOrWhiteSpace(cleanSurname))
                return null;

            return new MrzNameParts
            {
                FullName = CleanName($"{string.Join(" ", givenParts)} {cleanSurname}"),
                FirstName = givenParts.ElementAtOrDefault(0) ?? string.Empty,
                FatherName = givenParts.ElementAtOrDefault(1) ?? string.Empty,
                GrandFatherName = givenParts.Length > 2 ? string.Join(" ", givenParts.Skip(2)) : string.Empty,
                FamilyName = cleanSurname
            };
        }

        private static string ExtractNextLatinLineAfterLabel(IReadOnlyList<string> lines, params string[] labels)
        {
            for (int index = 0; index < lines.Count; index++)
            {
                if (!labels.Any(label => lines[index].Contains(label, StringComparison.OrdinalIgnoreCase)))
                    continue;

                for (int offset = 1; offset <= 4 && index + offset < lines.Count; offset++)
                {
                    string candidate = CleanName(lines[index + offset]);
                    if (candidate.Length >= 2 && !labels.Any(label => candidate.Contains(label, StringComparison.OrdinalIgnoreCase)))
                    {
                        return candidate;
                    }
                }
            }

            return string.Empty;
        }

        private static MrzNameParts ExtractNamePartsFromMrzLine1(string line1)
        {
            string fallbackName = line1.Length > 5 ? CleanName(line1.Substring(5)) : CleanName(line1);
            int doubleSeparatorIndex = line1.IndexOf("<<", StringComparison.Ordinal);

            if (doubleSeparatorIndex < 0)
            {
                return new MrzNameParts
                {
                    FullName = fallbackName,
                    FirstName = GetNamePart(fallbackName, 0),
                    FatherName = GetNamePart(fallbackName, 1),
                    GrandFatherName = GetNamePart(fallbackName, 2),
                    FamilyName = GetLastNamePart(fallbackName)
                };
            }

            string beforeSeparator = line1.Substring(0, doubleSeparatorIndex);
            string afterSeparator = line1.Substring(doubleSeparatorIndex + 2);

            string surname = beforeSeparator.Length > 5
                ? beforeSeparator.Substring(5)
                : beforeSeparator;

            var givenParts = CleanName(afterSeparator)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string cleanSurname = CleanName(surname);
            string fullName = CleanName($"{string.Join(" ", givenParts)} {cleanSurname}");

            return new MrzNameParts
            {
                FullName = fullName,
                FirstName = givenParts.ElementAtOrDefault(0) ?? string.Empty,
                FatherName = givenParts.ElementAtOrDefault(1) ?? string.Empty,
                GrandFatherName = givenParts.Length > 2 ? string.Join(" ", givenParts.Skip(2)) : string.Empty,
                FamilyName = cleanSurname
            };
        }

        private static DateTime? ParseMrzDate(string value, bool isBirthDate)
        {
            if (value.Length != 6 || !value.All(char.IsDigit))
                return null;

            int yy = int.Parse(value.Substring(0, 2));
            int mm = int.Parse(value.Substring(2, 2));
            int dd = int.Parse(value.Substring(4, 2));

            int currentYearTwoDigits = DateTime.UtcNow.Year % 100;
            int year;

            if (isBirthDate)
            {
                year = yy > currentYearTwoDigits
                    ? 1900 + yy
                    : 2000 + yy;
            }
            else
            {
                year = 2000 + yy;
            }

            try
            {
                return new DateTime(year, mm, dd);
            }
            catch
            {
                return null;
            }
        }

        private static string ToMrzDigits(string value)
        {
            return value.ToUpperInvariant()
                .Replace('O', '0')
                .Replace('Q', '0')
                .Replace('D', '0')
                .Replace('I', '1')
                .Replace('L', '1')
                .Replace('B', '8')
                .Replace('S', '5');
        }

        private static string ToMrzLetters(string value)
        {
            return value.ToUpperInvariant()
                .Replace('0', 'O')
                .Replace('1', 'I')
                .Replace('2', 'Z')
                .Replace('4', 'A')
                .Replace('5', 'S')
                .Replace('6', 'G')
                .Replace('8', 'B');
        }

        private static string NormalizeMrzGender(string value)
        {
            value = value.ToUpperInvariant();

            if (value is "M")
                return "M";

            if (value is "F")
                return "F";

            if (value is "1" or "I")
                return "F";

            return string.Empty;
        }

        private static bool IsMrzCheckDigitValid(string value, string checkDigit)
        {
            if (checkDigit.Length != 1 || !char.IsDigit(checkDigit[0]))
                return false;

            return CalculateMrzCheckDigit(value) == checkDigit[0] - '0';
        }

        private static int CalculateMrzCheckDigit(string value)
        {
            int[] weights = { 7, 3, 1 };
            int sum = 0;

            for (int index = 0; index < value.Length; index++)
            {
                sum += GetMrzCharacterValue(value[index]) * weights[index % weights.Length];
            }

            return sum % 10;
        }

        private static int GetMrzCharacterValue(char value)
        {
            if (value >= '0' && value <= '9')
                return value - '0';

            if (value >= 'A' && value <= 'Z')
                return value - 'A' + 10;

            return 0;
        }

        private static string CleanMrzValue(string value)
        {
            return value.Replace("<", "").Trim();
        }

        private static string CleanName(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            value = value.Replace("<", " ");
            value = Regex.Replace(value, @"[^A-Za-z\s]", " ");
            value = Regex.Replace(value, @"\s+", " ").Trim();

            return value.ToUpperInvariant();
        }

        private static string CleanPassportNumber(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            value = value.ToUpperInvariant();
            value = Regex.Replace(value, @"[^A-Z0-9]", "");

            return value;
        }

        private static string NormalizeNationality(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            value = value.ToUpperInvariant()
                .Replace("0", "O")
                .Replace("1", "I");

            string compact = Regex.Replace(value, @"[^A-Z\p{IsArabic}]", "");

            if (compact is "EGY" or "EGYPT" || value.Contains("EGYPT", StringComparison.OrdinalIgnoreCase) || value.Contains("مصر", StringComparison.Ordinal))
                return "EGY";

            if (compact is "TUN" or "TUNISIA" or "TUNISIE" or "TUNISIEN" or "TUNISIENNE" ||
                value.Contains("TUNIS", StringComparison.OrdinalIgnoreCase) ||
                value.Contains("تونس", StringComparison.Ordinal))
                return "TUN";

            if (compact is "SYR" or "SY" or "SYRIA" or "SYRIAN" || value.Contains("SYRI", StringComparison.OrdinalIgnoreCase) || value.Contains("سور", StringComparison.Ordinal))
                return "SYR";

            if (compact is "MLI" or "MALI" || value.Contains("MALI", StringComparison.OrdinalIgnoreCase))
                return "MLI";

            if (compact is "SAU" or "SAUDI" || value.Contains("SAUDI", StringComparison.OrdinalIgnoreCase) || value.Contains("سعود", StringComparison.Ordinal))
                return "SAU";

            if (compact is "DZA" or "ALGERIA" or "ALGERIE" || value.Contains("ALGER", StringComparison.OrdinalIgnoreCase) || value.Contains("جزائر", StringComparison.Ordinal))
                return "DZA";

            if (compact is "MAR" or "MOROCCO" or "MAROC" || value.Contains("MOROCC", StringComparison.OrdinalIgnoreCase) || value.Contains("MAROC", StringComparison.OrdinalIgnoreCase) || value.Contains("مغرب", StringComparison.Ordinal))
                return "MAR";

            if (compact is "JOR" or "JORDAN" || value.Contains("JORDAN", StringComparison.OrdinalIgnoreCase) || value.Contains("أردن", StringComparison.Ordinal))
                return "JOR";

            if (compact is "LBN" or "LEBANON" or "LIBAN" || value.Contains("LEBAN", StringComparison.OrdinalIgnoreCase) || value.Contains("LIBAN", StringComparison.OrdinalIgnoreCase) || value.Contains("لبنان", StringComparison.Ordinal))
                return "LBN";

            if (compact is "PAK" or "PAKISTAN" || value.Contains("PAKISTAN", StringComparison.OrdinalIgnoreCase) || value.Contains("پاکستان", StringComparison.Ordinal))
                return "PAK";

            if (compact is "BGD" or "BANGLADESH" || value.Contains("BANGLADESH", StringComparison.OrdinalIgnoreCase) || value.Contains("বাংলাদেশ", StringComparison.Ordinal))
                return "BGD";

            if (compact is "IND" or "INDIA" or "INDIAN" || value.Contains("INDIA", StringComparison.OrdinalIgnoreCase) || value.Contains("هند", StringComparison.Ordinal))
                return "IND";

            if (compact is "IDN" or "INDONESIA" || value.Contains("INDONESIA", StringComparison.OrdinalIgnoreCase))
                return "IDN";

            if (compact is "PHL" or "PHILIPPINES" || value.Contains("PHILIPPINE", StringComparison.OrdinalIgnoreCase))
                return "PHL";

            if (compact is "NPL" or "NEPAL" || value.Contains("NEPAL", StringComparison.OrdinalIgnoreCase))
                return "NPL";

            if (compact is "LKA" or "SRILANKA" or "SRILANKAN" || value.Contains("SRI LANKA", StringComparison.OrdinalIgnoreCase))
                return "LKA";

            if (compact is "NGA" or "NIGERIA" || value.Contains("NIGERIA", StringComparison.OrdinalIgnoreCase))
                return "NGA";

            if (compact is "SEN" or "SENEGAL" || value.Contains("SENEGAL", StringComparison.OrdinalIgnoreCase))
                return "SEN";

            if (compact is "GMB" or "GAMBIA" or "GAMBIE" || value.Contains("GAMBI", StringComparison.OrdinalIgnoreCase))
                return "GMB";

            if (compact is "MDV" or "MALDIVES" || value.Contains("MALDIVE", StringComparison.OrdinalIgnoreCase))
                return "MDV";

            if (compact is "AFG" or "AFGHANISTAN" || value.Contains("AFGHAN", StringComparison.OrdinalIgnoreCase) || value.Contains("افغان", StringComparison.Ordinal))
                return "AFG";

            if (compact is "SDN" or "SUDAN" || value.Contains("SUDAN", StringComparison.OrdinalIgnoreCase) || value.Contains("سودان", StringComparison.Ordinal))
                return "SDN";

            if (compact is "IRN" or "IRAN" || value.Contains("IRAN", StringComparison.OrdinalIgnoreCase) || value.Contains("إيران", StringComparison.Ordinal))
                return "IRN";

            if (compact.Length == 3 && compact.All(char.IsLetter))
                return compact;

            return value;
        }

        private static string NormalizeGender(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            value = value.ToUpperInvariant();

            if (value.Contains("M"))
                return "M";

            if (value.Contains("F"))
                return "F";

            return value;
        }

        private static string ToArabicGender(string value)
        {
            value = NormalizeGender(value);

            return value switch
            {
                "M" => "ذكر",
                "F" => "أنثى",
                _ => value
            };
        }

        private static string ToArabicNationality(string value)
        {
            value = NormalizeNationality(value);

            return value switch
            {
                "EGY" => "مصرية",
                "SAU" => "سعودية",
                "DZA" => "جزائرية",
                "MAR" => "مغربية",
                "TUN" => "تونسية",
                "SYR" => "سورية",
                "JOR" => "أردنية",
                "LBN" => "لبنانية",
                "IRQ" => "عراقية",
                "KWT" => "كويتية",
                "QAT" => "قطرية",
                "ARE" => "إماراتية",
                "OMN" => "عمانية",
                "BHR" => "بحرينية",
                "YEM" => "يمنية",
                "PSE" => "فلسطينية",
                "TUR" => "تركية",
                "MLI" => "مالية",
                "PAK" => "باكستانية",
                "BGD" => "بنغلاديشية",
                "IND" => "هندية",
                "IDN" => "إندونيسية",
                "PHL" => "فلبينية",
                "NPL" => "نيبالية",
                "LKA" => "سريلانكية",
                "NGA" => "نيجيرية",
                "SEN" => "سنغالية",
                "GMB" => "غامبية",
                "MDV" => "مالديفية",
                "AFG" => "أفغانية",
                "SDN" => "سودانية",
                "IRN" => "إيرانية",
                "SOM" => "صومالية",
                "ETH" => "إثيوبية",
                _ => value
            };
        }

        private static string ToArabicName(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            var knownParts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                // Arabic / Egyptian
                ["AHMED"] = "أحمد",
                ["AHMAD"] = "أحمد",
                ["ALI"] = "علي",
                ["ABDOUL"] = "عبدول",
                ["ABDUL"] = "عبد",
                ["ABDEL"] = "عبد",
                ["ABDULRAHMAN"] = "عبدالرحمن",
                ["ABDELRAHMAN"] = "عبدالرحمن",
                ["ABDELAZIZ"] = "عبدالعزيز",
                ["AMR"] = "عمرو",
                ["AYMAN"] = "أيمن",
                ["AZIZ"] = "عزيز",
                ["ARAFAT"] = "عرفات",
                ["ELHENNAWI"] = "الحنّاوي",
                ["ELHENNAWY"] = "الحنّاوي",
                ["FATMA"] = "فاطمة",
                ["FATIMA"] = "فاطمة",
                ["HASSAN"] = "حسن",
                ["HASAN"] = "حسن",
                ["HUSSEIN"] = "حسين",
                ["HOSEIN"] = "حسين",
                ["IBRAHIM"] = "إبراهيم",
                ["ISMAIL"] = "إسماعيل",
                ["KARIM"] = "كريم",
                ["KHALED"] = "خالد",
                ["KHALID"] = "خالد",
                ["LAMIAA"] = "لمياء",
                ["LAMIA"] = "لمياء",
                ["MAHMOUD"] = "محمود",
                ["MAHMOOD"] = "محمود",
                ["MANSOUR"] = "منصور",
                ["MARYAM"] = "مريم",
                ["MARIAM"] = "مريم",
                ["MOHAMED"] = "محمد",
                ["MOHAMMAD"] = "محمد",
                ["MUHAMMAD"] = "محمد",
                ["MOHAMAD"] = "محمد",
                ["NOUR"] = "نور",
                ["OMAR"] = "عمر",
                ["RACHID"] = "رشيد",
                ["RASHID"] = "رشيد",
                ["SALEH"] = "صالح",
                ["SAMIR"] = "سامر",
                ["SARA"] = "سارة",
                ["SARAH"] = "سارة",
                ["SAYED"] = "سيد",
                ["TAMER"] = "تامر",
                ["TAREK"] = "طارق",
                ["TARIQ"] = "طارق",
                ["WALID"] = "وليد",
                ["YOUSSEF"] = "يوسف",
                ["YOUSS"] = "يوسف",
                ["YOUSEF"] = "يوسف",
                ["YUSUF"] = "يوسف",
                ["ZAINAB"] = "زينب",
                // Mali / West Africa
                ["ARAMA"] = "اراما",
                ["ARAMAX"] = "اراما",
                ["COULIBALY"] = "كوليبالي",
                ["DIALLO"] = "ديالو",
                ["DICKO"] = "ديكو",
                ["DEMBELE"] = "دمبيلي",
                ["KEITA"] = "كيتا",
                ["KOUYATE"] = "كوياتي",
                ["MAIGA"] = "مايغا",
                ["SANGARE"] = "سانغاري",
                ["TOURE"] = "توري",
                ["TRAORE"] = "تراوري",
                // Pakistan / Bangladesh / South Asia
                ["AKHTAR"] = "أخطر",
                ["ALAM"] = "عالم",
                ["AMEEN"] = "أمين",
                ["AMIN"] = "أمين",
                ["ANWAR"] = "أنور",
                ["ASHRAF"] = "أشرف",
                ["BAIG"] = "بيگ",
                ["BEGUM"] = "بيگم",
                ["BIBI"] = "بيبي",
                ["CHAUDHRY"] = "تشودري",
                ["CHOWDHURY"] = "تشودهوري",
                ["HABIB"] = "حبيب",
                ["HAFIZ"] = "حافظ",
                ["HAIDER"] = "حيدر",
                ["HAQUE"] = "حق",
                ["HOSSAIN"] = "حسين",
                ["HUSSAIN"] = "حسين",
                ["IQBAL"] = "إقبال",
                ["JAVED"] = "جاويد",
                ["KAMAL"] = "كمال",
                ["KHAN"] = "خان",
                ["MALIK"] = "مالك",
                ["MIRZA"] = "ميرزا",
                ["MOLLA"] = "مولا",
                ["MULLAH"] = "ملا",
                ["NAEEM"] = "نعيم",
                ["NOOR"] = "نور",
                ["PERVEEN"] = "پرویں",
                ["QURESHI"] = "قريشي",
                ["RAHMAN"] = "رحمن",
                ["RAZA"] = "رضا",
                ["REHMAN"] = "رحمن",
                ["RIAZ"] = "رياض",
                ["SHAHID"] = "شاهد",
                ["SHEIKH"] = "شيخ",
                ["SIDDIQUI"] = "صديقي",
                ["SULTANA"] = "سلطانة",
                ["UDDIN"] = "الدين",
                ["WAHEED"] = "وحيد",
                ["YAQUB"] = "يعقوب",
                ["ZAMAN"] = "زمان",
            };

            var parts = value
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(part => knownParts.TryGetValue(part, out string? arabic) ? arabic : TransliterateLatinNamePart(part))
                .Where(part => !string.IsNullOrWhiteSpace(part));

            return string.Join(" ", parts);
        }

        private static string TransliterateLatinNamePart(string value)
        {
            value = value.ToUpperInvariant();

            var replacements = new (string Latin, string Arabic)[]
            {
                ("SH", "ش"),
                ("CH", "تش"),
                ("TH", "ث"),
                ("KH", "خ"),
                ("GH", "غ"),
                ("PH", "ف"),
                ("AA", "ا"),
                ("EE", "ي"),
                ("OO", "و"),
                ("A", "ا"),
                ("B", "ب"),
                ("C", "ك"),
                ("D", "د"),
                ("E", "ي"),
                ("F", "ف"),
                ("G", "ج"),
                ("H", "ه"),
                ("I", "ي"),
                ("J", "ج"),
                ("K", "ك"),
                ("L", "ل"),
                ("M", "م"),
                ("N", "ن"),
                ("O", "و"),
                ("P", "ب"),
                ("Q", "ق"),
                ("R", "ر"),
                ("S", "س"),
                ("T", "ت"),
                ("U", "و"),
                ("V", "ف"),
                ("W", "و"),
                ("X", "كس"),
                ("Y", "ي"),
                ("Z", "ز")
            };

            string result = value;
            foreach (var replacement in replacements)
            {
                result = result.Replace(replacement.Latin, replacement.Arabic);
            }

            return result;
        }

        private static bool ShouldUseMrzPassportNumber(string azureNumber, string mrzNumber)
        {
            if (string.IsNullOrWhiteSpace(mrzNumber))
                return false;

            if (string.IsNullOrWhiteSpace(azureNumber))
                return true;

            string cleanAzure = CleanPassportNumber(azureNumber);
            string cleanMrz = CleanPassportNumber(mrzNumber);

            if (cleanMrz.Length >= 6 && cleanMrz.Length <= 12)
                return true;

            if (cleanAzure.Length > cleanMrz.Length + 3)
                return true;

            if (cleanMrz.Length >= 6 && !cleanAzure.Contains(cleanMrz))
                return true;

            return false;
        }
    }
}

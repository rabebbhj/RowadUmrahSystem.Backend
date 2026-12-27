using System.Text.RegularExpressions;

namespace RowadUmrahSystem.Web.Services.Ocr
{
    /// <summary>Dates as documents print them: 16-10-1998, 1998/10/16, ١٩٧٧/٠١/١٢, 31 DÉC /DEC 02, 07 AUG 2028.</summary>
    public static class DateText
    {
        private static readonly string[][] Months =
        {
            new[] { "JAN", "يناير", "جانفي" }, new[] { "FEB", "FEV", "فبراير", "فيفري" }, new[] { "MAR", "مارس" }, new[] { "APR", "AVR", "ابريل", "أبريل", "افريل" },
            new[] { "MAY", "MAI", "مايو", "ماي" }, new[] { "JUN", "JUIN", "يونيو", "جوان" }, new[] { "JUL", "JUIL", "يوليو", "جويلية" }, new[] { "AUG", "AOU", "أغسطس", "اغسطس", "أوت" },
            new[] { "SEP", "سبتمبر" }, new[] { "OCT", "أكتوبر", "اكتوبر" }, new[] { "NOV", "نوفمبر" }, new[] { "DEC", "ديسمبر" }
        };

        public static List<DateTime> All(string text, bool future = false)
        {
            text = ArabicNames.RemoveAccents(ArabicNames.ToLatinDigits(text)).ToUpperInvariant();
            var found = new List<(int Index, DateTime Date)>();
            // The year-first form is tried first: "2030/01/05" must not be read as 30/01/05.
            foreach (Match match in Regex.Matches(text, @"(?<!\d)(\d{4})\s?[/.\-]\s?(\d{1,2})\s?[/.\-]\s?(\d{1,2})(?!\d)")) Add(match, 1, 2, 3);
            foreach (Match match in Regex.Matches(text, @"(?<![\d/.\-])(\d{1,2})\s?[/.\-]\s?(\d{1,2})\s?[/.\-]\s?(\d{4}|\d{2})(?![\d/])")) Add(match, 3, 2, 1);
            foreach (Match match in Regex.Matches(text, @"(?<!\d)(\d{1,2})[\s\-/.]*([\p{L}]{3,})[\s\-/.]*(?:[\p{L}]{3,}[\s\-/.]*)?(\d{4}|\d{2})(?!\d)"))
            {
                int month = Array.FindIndex(Months, names => names.Any(name => match.Groups[2].Value.StartsWith(name, StringComparison.Ordinal))) + 1;
                if (month > 0) Try(match.Index, match.Groups[3].Value, month, int.Parse(match.Groups[1].Value));
            }
            return found.OrderBy(item => item.Index).Select(item => item.Date).ToList();

            void Add(Match match, int year, int month, int day) => Try(match.Index, match.Groups[year].Value, int.Parse(match.Groups[month].Value), int.Parse(match.Groups[day].Value));

            void Try(int index, string yearText, int month, int day)
            {
                int year = int.Parse(yearText);
                // Two digits: a birth date is in the past, an expiry date is after 2000.
                if (yearText.Length == 2) year += future || 2000 + year <= DateTime.UtcNow.Year ? 2000 : 1900;
                if (year is < 1900 or > 2100 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month)) return;
                found.Add((index, new DateTime(year, month, day)));
            }
        }

        public static DateTime? First(string text, bool future = false) => All(text, future) is { Count: > 0 } dates ? dates[0] : null;
    }
}

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace RowadUmrahSystem.Web.Services.Ocr
{
    /// <summary>
    /// Arabic spelling of a Latin name. The Arabic printed on the document always wins: a word of the
    /// page is used when it has the same consonants. The dictionary, then letters, are only a fallback.
    /// </summary>
    public static class ArabicNames
    {
        private static readonly Dictionary<string, string> Known = Build(
            "AHMED|AHMAD|AHAMED=أحمد;ALI|ALY=علي;ABDOUL=عبدول;ABDOULAYE=عبد الله;ABDUL|ABDEL|ABD=عبد;ABDULRAHMAN|ABDELRAHMAN|ABDURRAHMAN|ABDERRAHMANE=عبد الرحمن;" +
            "ABDELAZIZ|ABDULAZIZ=عبد العزيز;ABDALLAH|ABDULLAH|ABDELLAH=عبد الله;ABDULRAZZAQ|ABDELRAZEK|ABDERRAZAK=عبد الرزاق;ABU=أبو;ADEL|ADIL=عادل;" +
            "AMR=عمرو;AMIN|AMEEN|AMINE=أمين;AMINA=آمنة;ANWAR=أنور;ASHRAF=أشرف;AYMAN|AIMEN=أيمن;AISHA|AICHA|AYESHA=عائشة;AZIZ=عزيز;ARAFAT=عرفات;AKHTAR=أختر;ALAM=عالم;" +
            "BEN|BIN=بن;BENT|BINT=بنت;BIBI=بيبي;BEGUM=بيجم;BAIG=بيغ;CHAUDHRY|CHOWDHURY|CHAUDHARY=شودري;ELHAJ|ALHAJ=الحاج;ELHENNAWI|ELHENNAWY=الحناوي;ALRASHEEDI|ALRASHIDI=الرشيدي;" +
            "FATMA|FATIMA|FATHIMA=فاطمة;FAYROOZ|FAIROUZ=فيروز;HASSAN|HASAN=حسن;HUSSEIN|HUSSAIN|HOSSAIN|HOSEIN|HUSAIN=حسين;HABIB=حبيب;HAFIZ=حافظ;HAIDER=حيدر;HAQUE|HAQ=حق;" +
            "IBRAHIM|EBRAHIM|IBRAHIMA=إبراهيم;ISMAIL|ISMAEL|ESMAIL=إسماعيل;IQBAL=إقبال;JAVED=جاويد;KAMAL|KAMEL=كمال;KARIM|KAREEM=كريم;KHALED|KHALID=خالد;KHAN=خان;" +
            "LAMIAA|LAMIA=لمياء;MAHMOUD|MAHMOOD|MAHMUD=محمود;MALIK|MALEK=مالك;MANSOUR=منصور;MARYAM|MARIAM|MARIEM=مريم;MIRZA=ميرزا;MOLLA|MULLAH=ملا;" +
            "MOHAMED|MOHAMMAD|MUHAMMAD|MOHAMAD|MOHAMMED|MUHAMMED|MD=محمد;MUSTAFA|MOSTAFA|MOUSTAFA=مصطفى;NAEEM=نعيم;NOUR|NOOR|NUR=نور;OMAR|UMAR|OUMAR=عمر;OSMAN|OTHMAN|USMAN|OUSMANE=عثمان;" +
            "PERVEEN|PARVEEN=بروين;QURESHI=قريشي;RABEB=رباب;RACHID|RASHID|RASHEED=رشيد;RAHMAN|REHMAN=رحمن;RAZA|REDA=رضا;RIAZ|RIYAD=رياض;SAEED|SAID|SAYEED=سعيد;SALEH|SALAH=صالح;SALEM|SALIM=سالم;" +
            "SAMIR|SAMEER=سمير;SARA|SARAH=سارة;SAYED|SYED|SAYYID=سيد;SHAHID=شاهد;SHEIKH|SHAIKH=شيخ;SIDDIQUI=صديقي;SULTANA=سلطانة;TAMER=تامر;TAREK|TARIQ=طارق;UDDIN=الدين;" +
            "WAHEED|WAHID=وحيد;WALID|WALEED=وليد;YAQUB|YACOUB=يعقوب;YOUSSEF|YOUSEF|YUSUF|YOUSUF|YOUSSOUF=يوسف;ZAINAB|ZEINAB|ZAYNAB=زينب;ZAMAN=زمان;" +
            "ARAMA=أراما;COULIBALY=كوليبالي;DIABY=ديابي;DIALLO=ديالو;DIARRA=ديارا;DICKO=ديكو;DEMBELE=ديمبيلي;KEITA=كيتا;KONE=كوني;KOUYATE=كوياتي;MAIGA=مايغا;MOUSSA|MUSA=موسى;SANGARE=سانغاري;" +
            "SIDIBE=سيديبي;SISSOKO=سيسوكو;TOURE=توري;TRAORE=تراوري;LASKAR=لاسكار");

        private static readonly (string Latin, string Arabic)[] Letters =
        {
            ("SH", "ش"), ("CH", "ش"), ("TH", "ث"), ("KH", "خ"), ("GH", "غ"), ("PH", "ف"), ("DH", "ذ"), ("OU", "و"), ("OO", "و"), ("EE", "ي"), ("AA", "ا"), ("AI", "اي"),
            ("A", "ا"), ("B", "ب"), ("C", "ك"), ("D", "د"), ("E", ""), ("F", "ف"), ("G", "ج"), ("H", "ه"), ("I", "ي"), ("J", "ج"), ("K", "ك"), ("L", "ل"), ("M", "م"),
            ("N", "ن"), ("O", "و"), ("P", "ب"), ("Q", "ق"), ("R", "ر"), ("S", "س"), ("T", "ت"), ("U", "و"), ("V", "ف"), ("W", "و"), ("X", "كس"), ("Y", "ي"), ("Z", "ز")
        };

        private static Dictionary<string, string> Build(string entries)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string entry in entries.Split(';'))
            {
                var pair = entry.Split('=');
                foreach (string latin in pair[0].Split('|')) result[latin] = pair[1];
            }
            return result;
        }

        /// <summary>Arabic form without the document: dictionary, else letter by letter.</summary>
        public static string FromLatin(string? name) => string.Join(" ", (name ?? string.Empty)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(word => Known.TryGetValue(word, out string? arabic) ? arabic : Transliterate(word)));

        private static string Transliterate(string word)
        {
            word = word.ToUpperInvariant();
            if (Regex.IsMatch(word, "^(EL|AL)[B-DF-HJ-NP-TV-Z][A-Z]{2,}")) return "ال" + Transliterate(word[2..]);
            word = Regex.Replace(word, "([B-DF-HJ-NP-TV-Z])\\1", "$1");
            // An initial or final vowel is written: ESSAM عصام, KONE كوني.
            string start = word.StartsWith('E') || word.StartsWith('I') ? "إ" : word.StartsWith('O') || word.StartsWith('U') ? "أ" : string.Empty;
            if (word.EndsWith('E') && word.Length > 2) word = word[..^1] + "I";
            foreach (var (latin, arabic) in Letters) word = word.Replace(latin, arabic);
            return start.Length > 0 && word.Length > 0 && word[0] is ('ي' or 'و') ? start + word[1..] : start + word;
        }

        /// <summary>The Arabic word of the document that writes this Latin word; null when none does.</summary>
        public static int FindMatch(string latin, IReadOnlyList<string> arabicWords)
        {
            string skeleton = LatinSkeleton(latin);
            string? known = Known.TryGetValue(latin, out string? value) ? Simplify(value) : null;
            int best = -1;
            double bestScore = 0;
            for (int i = 0; i < arabicWords.Count; i++)
            {
                string word = Simplify(arabicWords[i]);
                if (word.Length < 2) continue;
                double score;
                if (known != null && word == known) score = 2;
                else
                {
                    string other = ArabicSkeleton(word);
                    int longest = Math.Max(skeleton.Length, other.Length);
                    if (skeleton.Length < 2 || other.Length < 2) continue;
                    score = 1 - (double)Distance(skeleton, other) / longest;
                    if (score < (longest <= 3 ? 1 : 0.75)) continue;
                }
                if (score > bestScore) { bestScore = score; best = i; }
            }
            return best;
        }

        /// <summary>
        /// Spelling to keep for a name found on the page: the usual one when it is known (the reader often
        /// confuses محمد and محمود), otherwise the printed one.
        /// </summary>
        public static string Spelling(string latin, string printed) => Known.TryGetValue(latin, out string? known) ? known : printed;

        public static bool IsKnown(string latin) => Known.ContainsKey(latin);

        private static string LatinSkeleton(string value)
        {
            value = Regex.Replace(value.ToUpperInvariant(), "^(EL|AL)(?=[A-Z]{3})", "L");
            value = Regex.Replace(value, "([A-Z])\\1", "$1").Replace("SH", "$").Replace("CH", "$").Replace("KH", "x").Replace("GH", "g").Replace("TH", "t").Replace("DH", "d").Replace("PH", "f");
            var result = new StringBuilder();
            foreach (char c in value)
            {
                char mapped = c switch { 'B' or 'P' => 'b', 'C' or 'K' or 'Q' => 'k', 'D' => 'd', 'F' or 'V' => 'f', 'G' or 'J' => 'j', 'H' => 'h', 'L' => 'l', 'M' => 'm', 'N' => 'n', 'R' => 'r', 'S' => 's', 'T' => 't', 'Z' => 'z', '$' or 'x' or 'g' or 't' or 'd' or 'f' => c, _ => ' ' };
                if (mapped != ' ') result.Append(mapped);
            }
            return result.ToString().TrimEnd('h');
        }

        private static string ArabicSkeleton(string value)
        {
            var result = new StringBuilder();
            foreach (char c in value)
            {
                char mapped = c switch
                {
                    'ب' => 'b', 'ت' or 'ط' or 'ث' => 't', 'ج' => 'j', 'ح' or 'ه' => 'h', 'خ' => 'x', 'د' or 'ض' or 'ذ' => 'd', 'ر' => 'r', 'ز' or 'ظ' => 'z', 'س' or 'ص' => 's',
                    'ش' => '$', 'غ' => 'g', 'ف' => 'f', 'ق' or 'ك' => 'k', 'ل' => 'l', 'م' => 'm', 'ن' => 'n', _ => ' '
                };
                if (mapped != ' ') result.Append(mapped);
            }
            return Regex.Replace(result.ToString().TrimEnd('h'), "ll$", "l");
        }

        /// <summary>Same letters whatever the spelling: hamza, ta marbuta, alif maqsura, tatweel, vowels.</summary>
        public static string Simplify(string value) => Regex.Replace(value, "[\u0640\u064B-\u065F\u0670 ]", "")
            .Replace('أ', 'ا').Replace('إ', 'ا').Replace('آ', 'ا').Replace('ى', 'ي').Replace('ی', 'ي').Replace('ک', 'ك').Replace('ة', 'ه').Replace("ؤ", "و").Replace("ئ", "ي");

        /// <summary>Arabic letters only, without tatweel ("الاســــم" is "الاسم").</summary>
        public static string Clean(string value) => Regex.Replace(Regex.Replace(value.Replace('ی', 'ي').Replace('ک', 'ك'), "[\u0640\u064B-\u065F\u0670]", ""), "[^\u0621-\u064A]", "");

        public static string ToLatinDigits(string value) => string.Concat((value ?? string.Empty).Select(c =>
            c is >= '٠' and <= '٩' ? (char)(c - '٠' + '0') : c is >= '۰' and <= '۹' ? (char)(c - '۰' + '0') : c));

        /// <summary>"PRÉNOMS" becomes "PRENOMS".</summary>
        public static string RemoveAccents(string value) => string.Concat(value.Normalize(NormalizationForm.FormD)
            .Where(c => c is >= '\u0600' and <= '\u06FF' || CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)).Normalize(NormalizationForm.FormC);

        private static int Distance(string a, string b)
        {
            var row = Enumerable.Range(0, b.Length + 1).ToArray();
            for (int i = 1; i <= a.Length; i++)
            {
                int diagonal = row[0];
                row[0] = i;
                for (int j = 1; j <= b.Length; j++)
                {
                    int above = row[j];
                    row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                    diagonal = above;
                }
            }
            return row[b.Length];
        }
    }
}

using System.Text.RegularExpressions;

namespace RowadUmrahSystem.Web.Services.Ocr
{
    /// <summary>ICAO country codes, with the Arabic country and nationality shown to the traveler.</summary>
    public static class Countries
    {
        // Code, country, nationality (feminine, agrees with «الجنسية»), words that name it on a document.
        private static readonly (string Code, string Country, string Nationality, string Words)[] Known =
        {
            ("EGY", "مصر", "مصرية", "EGYPT|EGYPTIAN|EGYPTIENNE|مصري|مصرى|مصرية"),
            ("SAU", "السعودية", "سعودية", "SAUDI|SAOUDIENNE|سعودي|سعودى|سعودية"),
            ("KWT", "الكويت", "كويتية", "KUWAITI|كويتي|كويتى|كويتية"),
            ("SYR", "سوريا", "سورية", "SYRIAN|SYRIENNE|SYRIA|سوري|سورى|سورية"),
            ("JOR", "الأردن", "أردنية", "JORDAN|JORDANIAN|أردني|اردني|أردنية|اردنية"),
            ("LBN", "لبنان", "لبنانية", "LEBANON|LEBANESE|LIBANAISE|لبناني|لبنانية"),
            ("DZA", "الجزائر", "جزائرية", "ALGERIA|ALGERIAN|ALGERIENNE|جزائري|جزائرية"),
            ("MAR", "المغرب", "مغربية", "MOROCCO|MOROCCAN|MAROCAINE|مغربي|مغربية"),
            ("TUN", "تونس", "تونسية", "TUNISIA|TUNISIAN|TUNISIENNE|تونسي|تونسية"),
            ("IRQ", "العراق", "عراقية", "IRAQ|IRAQI|عراقي|عراقية"),
            ("PSE", "فلسطين", "فلسطينية", "PALESTINE|PALESTINIAN|فلسطيني|فلسطينية"),
            ("YEM", "اليمن", "يمنية", "YEMEN|YEMENI|يمني|يمنية"),
            ("OMN", "عُمان", "عمانية", "OMAN|OMANI|عماني|عمانية"),
            ("QAT", "قطر", "قطرية", "QATAR|QATARI|قطري|قطرية"),
            ("ARE", "الإمارات", "إماراتية", "EMIRATI|UNITED ARAB EMIRATES|إماراتي|اماراتي"),
            ("BHR", "البحرين", "بحرينية", "BAHRAIN|BAHRAINI|بحريني|بحرينية"),
            ("LBY", "ليبيا", "ليبية", "LIBYA|LIBYAN|ليبي|ليبية"),
            ("MRT", "موريتانيا", "موريتانية", "MAURITANIA|MAURITANIAN|MAURITANIENNE|موريتاني|موريتانية"),
            ("SDN", "السودان", "سودانية", "SUDAN|SUDANESE|سوداني|سودانى|سودانية"),
            ("SOM", "الصومال", "صومالية", "SOMALIA|SOMALI|صومالي|صومالية"),
            ("DJI", "جيبوتي", "جيبوتية", "DJIBOUTI|DJIBOUTIENNE|جيبوتي"),
            ("COM", "جزر القمر", "قمرية", "COMOROS|COMORIENNE|قمري"),
            ("TUR", "تركيا", "تركية", "TURKEY|TURKISH|TURKIYE|تركي|تركية"),
            ("IRN", "إيران", "إيرانية", "IRAN|IRANIAN|إيراني|ايراني|ايرانية"),
            ("PAK", "باكستان", "باكستانية", "PAKISTAN|PAKISTANI|باكستاني|باكستانى"),
            ("BGD", "بنغلاديش", "بنغلاديشية", "BANGLADESH|BANGLADESHI|بنغلاديشي|بنغلادش|بنجلاديشي|بنجلاديشى"),
            ("IND", "الهند", "هندية", "INDIA|INDIAN|هندي|هندى|هندية"),
            ("IDN", "إندونيسيا", "إندونيسية", "INDONESIA|INDONESIAN|اندونيسي|إندونيسي"),
            ("PHL", "الفلبين", "فلبينية", "PHILIPPINES|FILIPINO|فلبيني|فلبينى|فلبينية"),
            ("NPL", "نيبال", "نيبالية", "NEPAL|NEPALESE|NEPALI|نيبالي|نيبالى"),
            ("LKA", "سريلانكا", "سريلانكية", "SRI LANKA|SRI LANKAN|سريلانكي|سريلانكى"),
            ("MDV", "جزر المالديف", "مالديفية", "MALDIVES|MALDIVIAN|مالديفي"),
            ("AFG", "أفغانستان", "أفغانية", "AFGHANISTAN|AFGHAN|أفغاني|افغاني|افغانى"),
            ("MYS", "ماليزيا", "ماليزية", "MALAYSIA|MALAYSIAN|ماليزي"),
            ("MLI", "مالي", "مالية", "MALI|MALIENNE|MALIEN|MALIAN|مالي|مالية"),
            ("SEN", "السنغال", "سنغالية", "SENEGAL|SENEGALAISE|SENEGALESE|سنغالي"),
            ("NGA", "نيجيريا", "نيجيرية", "NIGERIA|NIGERIAN|نيجيري"),
            ("NER", "النيجر", "نيجرية", "NIGER|NIGERIENNE"),
            ("TCD", "تشاد", "تشادية", "TCHAD|CHAD|TCHADIENNE|CHADIAN|تشادي"),
            ("BFA", "بوركينا فاسو", "بوركينية", "BURKINA FASO|BURKINABE"),
            ("CIV", "ساحل العاج", "عاجية", "COTE D'IVOIRE|IVOIRIENNE"),
            ("GMB", "غامبيا", "غامبية", "GAMBIA|GAMBIAN|غامبي"),
            ("GIN", "غينيا", "غينية", "GUINEA|GUINEENNE|غيني"),
            ("ETH", "إثيوبيا", "إثيوبية", "ETHIOPIA|ETHIOPIAN|اثيوبي|إثيوبي|اثيوبى"),
            ("ERI", "إريتريا", "إريترية", "ERITREA|ERITREAN|اريتري"),
            ("KEN", "كينيا", "كينية", "KENYA|KENYAN|كيني"),
            ("TZA", "تنزانيا", "تنزانية", "TANZANIA|TANZANIAN|تنزاني"),
            ("UZB", "أوزبكستان", "أوزبكية", "UZBEKISTAN|UZBEK"),
            ("KAZ", "كازاخستان", "كازاخية", "KAZAKHSTAN|KAZAKH"),
            ("FRA", "فرنسا", "فرنسية", "FRANCE|FRENCH|FRANCAISE|فرنسي"),
            ("GBR", "بريطانيا", "بريطانية", "BRITISH|BRITISH CITIZEN|بريطاني"),
            ("USA", "الولايات المتحدة", "أمريكية", "UNITED STATES OF AMERICA|AMERICAN|امريكي|أمريكي"),
            ("CAN", "كندا", "كندية", "CANADA|CANADIAN|CANADIENNE|كندي"),
            ("D", "ألمانيا", "ألمانية", "DEUTSCH|GERMAN|الماني|ألماني"),
        };

        private static readonly HashSet<string> Codes = new((
            "ABW AFG AGO AIA ALA ALB AND ARE ARG ARM ASM ATG AUS AUT AZE BDI BEL BEN BES BFA BGD BGR BHR BHS BIH BLR BLZ BMU BOL BRA BRB BRN BTN BWA CAF CAN CHE CHL CHN CIV CMR COD COG COK COL COM CPV CRI CUB CUW CYM CYP CZE DJI DMA DNK DOM DZA ECU EGY ERI ESH ESP EST ETH FIN FJI FRA FSM GAB GBR GEO GHA GIN GMB GNB GNQ GRC GRD GTM GUY HKG HND HRV HTI HUN IDN IND IRL IRN IRQ ISL ISR ITA JAM JOR JPN KAZ KEN KGZ KHM KIR KNA KOR KWT LAO LBN LBR LBY LCA LIE LKA LSO LTU LUX LVA MAC MAR MCO MDA MDG MDV MEX MHL MKD MLI MLT MMR MNE MNG MOZ MRT MUS MWI MYS NAM NER NGA NIC NLD NOR NPL NRU NZL OMN PAK PAN PER PHL PLW PNG POL PRK PRT PRY PSE QAT ROU RUS RWA SAU SDN SEN SGP SLB SLE SLV SMR SOM SRB SSD STP SUR SVK SVN SWE SWZ SYC SYR TCD TGO THA TJK TKM TLS TON TTO TUN TUR TUV TWN TZA UGA UKR URY USA UZB VAT VCT VEN VNM VUT WSM YEM ZAF ZMB ZWE " +
            "D RKS XXA XXB XXC XXX UNO UNA UNK GBD GBN GBO GBP GBS EUE").Split(' '));

        public static bool IsCode(string code) => Codes.Contains(code);

        public static string CountryName(string code) => Known.FirstOrDefault(item => item.Code == code).Country ?? string.Empty;

        public static string NationalityName(string code)
        {
            string? name = Known.FirstOrDefault(item => item.Code == code).Nationality;
            return name ?? code;
        }

        /// <summary>
        /// Code of a nationality printed on a document ("TUNISIAN", "مصرى", "IND"), empty when unknown.
        /// Whole words only: "MALIK" is not Mali and "SOMALIA" is not either.
        /// </summary>
        public static string CodeFrom(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            string text = " " + Regex.Replace(ArabicNames.RemoveAccents(value).ToUpperInvariant(), @"[^\p{L}']+", " ").Trim() + " ";
            foreach (var item in Known)
                if (item.Words.Split('|').Any(word => text.Contains(" " + ArabicNames.RemoveAccents(word) + " ", StringComparison.Ordinal))) return item.Code;
            string first = text.Trim().Split(' ')[0];
            return first.Length == 3 && IsCode(first) ? first : string.Empty;
        }
    }
}

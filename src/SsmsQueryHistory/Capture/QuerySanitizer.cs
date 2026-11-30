using System;
using System.Text.RegularExpressions;

namespace SsmsQueryHistory.Capture
{
    /// <summary>
    /// Úprava textu dotazu před uložením do historie:
    /// vynechání dotazů (značka --nohistory, vlastní regulární výraz) a maskování hesel / tajných hodnot.
    /// </summary>
    public static class QuerySanitizer
    {
        public const string Mask = "***";

        /// <summary>Značka v dotazu, která zabrání jeho uložení (např. <c>-- nohistory</c>).</summary>
        public const string NoHistoryMarker = "nohistory";

        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

        private static readonly Regex NoHistoryRegex = new Regex(
            @"(--|/\*)\s*nohistory\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);

        // PASSWORD = 'tajne', SECRET = N'tajne', PWD = '...'
        private static readonly Regex QuotedSecretRegex = new Regex(
            @"\b(?<key>(?:OLD_)?PASSWORD|SECRET|PWD)(?<sep>\s*=\s*)N?'(?:[^']|'')*'",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);

        // CREATE LOGIN x WITH PASSWORD = 0x0200AB... HASHED
        private static readonly Regex HexPasswordRegex = new Regex(
            @"\b(?<key>PASSWORD)(?<sep>\s*=\s*)0x[0-9A-F]+",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);

        // IDENTIFIED BY 'tajne'
        private static readonly Regex IdentifiedByRegex = new Regex(
            @"\b(?<key>IDENTIFIED\s+BY)(?<sep>\s+)N?'(?:[^']|'')*'",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);

        // Connection string uvnitř řetězce: '...;Password=tajne;...' nebo 'Pwd=tajne;Server=...'
        private static readonly Regex ConnectionStringSecretRegex = new Regex(
            @"(?<=[;'""]\s*)(?<key>Password|Pwd)(?<sep>\s*=\s*)(?!\*\*\*)[^;'""\r\n]+",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);

        /// <summary>Má se dotaz vynechat? (značka nohistory nebo shoda s vlastním výrazem)</summary>
        public static bool ShouldExclude(string query, Regex customExclude)
        {
            if (string.IsNullOrEmpty(query))
                return true;

            try
            {
                if (NoHistoryRegex.IsMatch(query))
                    return true;
                if (customExclude != null && customExclude.IsMatch(query))
                    return true;
            }
            catch (RegexMatchTimeoutException)
            {
                // Když nejde rozhodnout, raději neukládat.
                return true;
            }
            return false;
        }

        /// <summary>Nahradí hesla a tajné hodnoty za ***.</summary>
        public static string MaskSecrets(string query)
        {
            if (string.IsNullOrEmpty(query))
                return query;

            try
            {
                var result = QuotedSecretRegex.Replace(query, m => m.Groups["key"].Value + m.Groups["sep"].Value + "'" + Mask + "'");
                result = HexPasswordRegex.Replace(result, m => m.Groups["key"].Value + m.Groups["sep"].Value + Mask);
                result = IdentifiedByRegex.Replace(result, m => m.Groups["key"].Value + m.Groups["sep"].Value + "'" + Mask + "'");
                result = ConnectionStringSecretRegex.Replace(result, m => m.Groups["key"].Value + m.Groups["sep"].Value + Mask);
                return result;
            }
            catch (RegexMatchTimeoutException)
            {
                // Nepodařilo se spolehlivě zamaskovat – neuložíme nic citlivého.
                return null;
            }
        }

        /// <summary>Zkompiluje uživatelský výraz z nastavení; neplatný výraz vrátí null a chybu v <paramref name="error"/>.</summary>
        public static Regex TryCreateExcludeRegex(string pattern, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(pattern))
                return null;

            try
            {
                return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
            }
            catch (ArgumentException ex)
            {
                error = ex.Message;
                return null;
            }
        }
    }
}

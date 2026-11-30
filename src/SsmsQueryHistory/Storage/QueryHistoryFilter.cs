using System;
using System.Collections.Generic;
using System.Globalization;

namespace SsmsQueryHistory.Storage
{
    /// <summary>Výsledek hledání v historii.</summary>
    public sealed class QueryHistorySearchResult
    {
        public QueryHistorySearchResult(List<QueryHistoryEntry> entries, bool truncated, IReadOnlyList<string> problems = null)
        {
            Entries = entries;
            Truncated = truncated;
            Problems = problems ?? new string[0];
        }

        /// <summary>
        /// Problémy při čtení (soubor nešel otevřít či dočíst, poškozené řádky). Neprázdný seznam znamená,
        /// že výsledek nemusí obsahovat všechny záznamy, i když <see cref="Truncated"/> je false.
        /// </summary>
        public IReadOnlyList<string> Problems { get; }

        /// <summary>Výsledek je úplný: nic se neořezalo a všechno se podařilo přečíst.</summary>
        public bool IsComplete => !Truncated && Problems.Count == 0;

        /// <summary>Nalezené záznamy od nejnovějšího, nejvýš tolik, kolik bylo požadováno.</summary>
        public List<QueryHistoryEntry> Entries { get; }

        /// <summary>True = existují další (starší) odpovídající záznamy, které se nevešly do limitu.</summary>
        public bool Truncated { get; }
    }

    /// <summary>
    /// Fulltextový filtr: všechna slova musí být (bez ohledu na velikost písmen) v textu dotazu,
    /// serveru, databázi, loginu, souboru nebo čase spuštění. Pole se prohledávají přímo, bez skládání
    /// dalšího řetězce s kopií celého dotazu.
    /// </summary>
    public static class QueryHistoryFilter
    {
        public static string[] ParseTerms(string text)
        {
            return (text ?? string.Empty).Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        }

        public static bool Matches(QueryHistoryEntry entry, string[] terms)
        {
            if (terms == null || terms.Length == 0)
                return true;

            string executedAt = null;
            foreach (var term in terms)
            {
                if (Contains(entry.Query, term) || Contains(entry.Server, term) || Contains(entry.Database, term)
                    || Contains(entry.Login, term) || Contains(entry.Document, term))
                    continue;

                if (executedAt == null)
                    executedAt = entry.ExecutedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                if (Contains(executedAt, term))
                    continue;

                return false;
            }
            return true;
        }

        /// <summary>
        /// Rychlé předběžné vyřazení řádku JSON bez deserializace: pokud slovo, které se v JSON nezapisuje
        /// escapovaně, v řádku vůbec není, záznam nemůže odpovídat. False = určitě neodpovídá.
        /// </summary>
        internal static bool MayMatchRawLine(string jsonLine, string[] terms)
        {
            if (terms == null)
                return true;

            foreach (var term in terms)
            {
                if (NeedsEscaping(term))
                    continue; // v JSON může být zapsané jinak (\/, \", \\) – rozhodne až deserializace
                if (jsonLine.IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0)
                    return false;
            }
            return true;
        }

        private static bool NeedsEscaping(string term)
        {
            foreach (var ch in term)
            {
                if (ch == '"' || ch == '\\' || ch == '/' || ch < ' ')
                    return true;
            }
            return false;
        }

        private static bool Contains(string value, string term)
        {
            return value != null && value.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.IO;
using System.Text;
using SsmsQueryHistory.Storage;

namespace SsmsQueryHistory.UI
{
    /// <summary>Řádek v mřížce historie (read-only obal nad <see cref="QueryHistoryEntry"/>).</summary>
    public sealed class HistoryRow
    {
        private const int PreviewLength = 300;

        public HistoryRow(QueryHistoryEntry entry)
        {
            Entry = entry ?? throw new ArgumentNullException(nameof(entry));
            ExecutedAt = entry.ExecutedAt.LocalDateTime;
            ExecutedAtText = ExecutedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            DocumentName = SafeFileName(entry.Document);
            Preview = MakePreview(entry.Query);
        }

        public QueryHistoryEntry Entry { get; }

        public DateTime ExecutedAt { get; }

        public string ExecutedAtText { get; }

        public string Server => Entry.Server;

        public string Database => Entry.Database;

        public string Login => Entry.Login;

        public string DocumentName { get; }

        public string Preview { get; }

        public string Query => Entry.Query;

        internal bool Matches(string[] terms) => QueryHistoryFilter.Matches(Entry, terms);

        /// <summary>Přidá k výsledku načtení záznamy, které mezitím dorazily (bez duplicit, se stejným filtrem).</summary>
        internal static List<HistoryRow> MergeArrived(List<HistoryRow> rows, List<HistoryRow> arrived, DateTime? from, string[] terms)
        {
            if (arrived == null || arrived.Count == 0)
                return rows;

            var ids = new HashSet<string>(rows.Select(r => r.Entry.Id), StringComparer.Ordinal);
            var extra = arrived
                .Where(r => ids.Add(r.Entry.Id))
                .Where(r => !from.HasValue || r.ExecutedAt >= from.Value)
                .Where(r => QueryHistoryFilter.Matches(r.Entry, terms))
                .ToList();
            if (extra.Count == 0)
                return rows;

            return extra.Concat(rows).OrderByDescending(r => r.ExecutedAt).ToList();
        }

        private static string MakePreview(string query)
        {
            if (string.IsNullOrEmpty(query))
                return string.Empty;

            var sb = new StringBuilder(Math.Min(query.Length, PreviewLength));
            var lastWasSpace = true;
            foreach (var ch in query)
            {
                if (char.IsWhiteSpace(ch))
                {
                    if (!lastWasSpace)
                        sb.Append(' ');
                    lastWasSpace = true;
                }
                else
                {
                    sb.Append(ch);
                    lastWasSpace = false;
                }

                if (sb.Length >= PreviewLength)
                {
                    sb.Append('…');
                    break;
                }
            }
            return sb.ToString().TrimEnd();
        }

        private static string SafeFileName(string document)
        {
            if (string.IsNullOrEmpty(document))
                return string.Empty;
            try
            {
                return Path.GetFileName(document);
            }
            catch (ArgumentException)
            {
                return document;
            }
        }
    }
}

using System;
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
            SearchText = string.Join("\n", entry.Query, entry.Server, entry.Database, entry.Login, entry.Document, ExecutedAtText);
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

        internal string SearchText { get; }

        internal bool Matches(string[] terms)
        {
            foreach (var term in terms)
            {
                if (SearchText.IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0)
                    return false;
            }
            return true;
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

using System;
using System.Globalization;
using System.Runtime.Serialization;

namespace SsmsQueryHistory.Storage
{
    /// <summary>
    /// Jeden záznam historie = jedno spuštění dotazu v SSMS.
    /// Ukládá se jako jeden řádek JSON (JSON Lines).
    /// </summary>
    [DataContract]
    public sealed class QueryHistoryEntry
    {
        private const string DateFormat = "yyyy-MM-ddTHH:mm:ss.fffzzz";

        [DataMember(Name = "id", Order = 1)]
        public string Id { get; set; }

        /// <summary>Čas spuštění v ISO 8601 včetně časového posunu (lokální čas uživatele).</summary>
        [DataMember(Name = "executedAt", Order = 2)]
        public string ExecutedAtRaw { get; set; }

        [DataMember(Name = "server", Order = 3, EmitDefaultValue = false)]
        public string Server { get; set; }

        [DataMember(Name = "database", Order = 4, EmitDefaultValue = false)]
        public string Database { get; set; }

        /// <summary>Login použitý pro připojení k SQL Serveru (u Windows autentizace bývá prázdný).</summary>
        [DataMember(Name = "login", Order = 5, EmitDefaultValue = false)]
        public string Login { get; set; }

        /// <summary>Uživatel Windows, pod kterým běží SSMS (DOMÉNA\jméno).</summary>
        [DataMember(Name = "windowsUser", Order = 6, EmitDefaultValue = false)]
        public string WindowsUser { get; set; }

        /// <summary>Název okna / souboru, ze kterého byl dotaz spuštěn.</summary>
        [DataMember(Name = "document", Order = 7, EmitDefaultValue = false)]
        public string Document { get; set; }

        [DataMember(Name = "query", Order = 8)]
        public string Query { get; set; }

        /// <summary>Text byl při uložení zkrácen na nastavenou maximální délku.</summary>
        [DataMember(Name = "truncated", Order = 9, EmitDefaultValue = false)]
        public bool Truncated { get; set; }

        /// <summary>
        /// Odhad velikosti záznamu v paměti (znaky všech textových polí, nejen SQL) – pro limity paměti.
        /// </summary>
        [IgnoreDataMember]
        public long EstimatedChars =>
            (long)(Id?.Length ?? 0) + (ExecutedAtRaw?.Length ?? 0) + (Server?.Length ?? 0) + (Database?.Length ?? 0)
            + (Login?.Length ?? 0) + (WindowsUser?.Length ?? 0) + (Document?.Length ?? 0) + (Query?.Length ?? 0);

        [IgnoreDataMember]
        public DateTimeOffset ExecutedAt
        {
            get
            {
                DateTimeOffset value;
                return DateTimeOffset.TryParse(ExecutedAtRaw, CultureInfo.InvariantCulture, DateTimeStyles.None, out value)
                    ? value
                    : DateTimeOffset.MinValue;
            }
            set { ExecutedAtRaw = value.ToString(DateFormat, CultureInfo.InvariantCulture); }
        }

        public static QueryHistoryEntry Create(string query, DateTimeOffset executedAt)
        {
            return new QueryHistoryEntry
            {
                Id = Guid.NewGuid().ToString("N"),
                ExecutedAt = executedAt,
                Query = query
            };
        }
    }
}

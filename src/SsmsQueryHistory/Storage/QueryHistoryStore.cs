using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace SsmsQueryHistory.Storage
{
    /// <summary>
    /// Ukládání historie do souborů JSON Lines, jeden soubor na měsíc:
    /// <c>&lt;složka&gt;\history-YYYY-MM.jsonl</c>.
    /// Zápis je chráněný pojmenovaným mutexem, takže může současně běžet víc instancí SSMS.
    /// </summary>
    public sealed class QueryHistoryStore
    {
        private const string FilePrefix = "history-";
        private const string FileExtension = ".jsonl";
        private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(10);
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly DataContractJsonSerializer Serializer = new DataContractJsonSerializer(typeof(QueryHistoryEntry));

        private readonly string _mutexName;

        public QueryHistoryStore(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder))
                throw new ArgumentException("Složka pro historii není zadaná.", nameof(folder));

            Folder = Path.GetFullPath(folder);
            _mutexName = @"Local\SsmsQueryHistory_" + Hash(Folder.ToUpperInvariant());
        }

        public string Folder { get; }

        /// <summary>Výchozí složka: %LOCALAPPDATA%\SsmsQueryHistory (tj. per uživatel Windows).</summary>
        public static string DefaultFolder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SsmsQueryHistory");

        public void Append(QueryHistoryEntry entry)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));

            var line = Serialize(entry) + "\n";
            var path = GetFilePath(entry.ExecutedAt.LocalDateTime);

            WithLock(() =>
            {
                FolderSecurity.EnsurePrivateFolder(Folder);
                using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                {
                    var bytes = Utf8NoBom.GetBytes(line);
                    stream.Write(bytes, 0, bytes.Length);
                }
            });
        }

        /// <summary>
        /// Načte záznamy spuštěné od <paramref name="fromLocal"/> (včetně) do <paramref name="toLocal"/> (vyjma).
        /// Null znamená bez omezení. Výsledek je seřazený od nejnovějšího.
        /// </summary>
        public List<QueryHistoryEntry> Load(DateTime? fromLocal, DateTime? toLocal)
        {
            var result = new List<QueryHistoryEntry>();
            if (!Directory.Exists(Folder))
                return result;

            foreach (var file in GetFiles())
            {
                if (fromLocal.HasValue && file.Month.AddMonths(1) <= fromLocal.Value)
                    continue;
                if (toLocal.HasValue && file.Month >= toLocal.Value)
                    continue;

                foreach (var entry in ReadFile(file.Path))
                {
                    var local = entry.ExecutedAt.LocalDateTime;
                    if (fromLocal.HasValue && local < fromLocal.Value) continue;
                    if (toLocal.HasValue && local >= toLocal.Value) continue;
                    result.Add(entry);
                }
            }

            result.Sort((a, b) => b.ExecutedAt.CompareTo(a.ExecutedAt));
            return result;
        }

        /// <summary>Smaže zadané záznamy (podle Id). Vrací počet skutečně smazaných.</summary>
        public int Delete(IEnumerable<QueryHistoryEntry> entries)
        {
            var byFile = entries
                .Where(e => e != null && !string.IsNullOrEmpty(e.Id))
                .GroupBy(e => GetFilePath(e.ExecutedAt.LocalDateTime), StringComparer.OrdinalIgnoreCase)
                .ToList();

            var deleted = 0;
            WithLock(() =>
            {
                foreach (var group in byFile)
                {
                    if (!File.Exists(group.Key))
                        continue;

                    var ids = new HashSet<string>(group.Select(e => e.Id), StringComparer.Ordinal);
                    var keptLines = new List<string>();
                    foreach (var line in ReadLines(group.Key))
                    {
                        var entry = TryDeserialize(line);
                        if (entry != null && ids.Contains(entry.Id))
                        {
                            deleted++;
                            continue;
                        }
                        keptLines.Add(line);
                    }

                    RewriteFile(group.Key, keptLines);
                }
            });
            return deleted;
        }

        /// <summary>
        /// Smaže měsíční soubory, jejichž všechny záznamy jsou starší než <paramref name="days"/> dní.
        /// 0 nebo záporné číslo = nic nemazat.
        /// </summary>
        public int ApplyRetention(int days, DateTime nowLocal)
        {
            if (days <= 0 || !Directory.Exists(Folder))
                return 0;

            var limit = nowLocal.Date.AddDays(-days);
            var removed = 0;
            WithLock(() =>
            {
                foreach (var file in GetFiles())
                {
                    if (file.Month.AddMonths(1) <= limit)
                    {
                        File.Delete(file.Path);
                        removed++;
                    }
                }
            });
            return removed;
        }

        internal static string Serialize(QueryHistoryEntry entry)
        {
            using (var ms = new MemoryStream())
            {
                Serializer.WriteObject(ms, entry);
                // DataContractJsonSerializer escapuje konce řádků uvnitř řetězců, takže výsledek je vždy jednořádkový.
                return Utf8NoBom.GetString(ms.ToArray());
            }
        }

        internal static QueryHistoryEntry TryDeserialize(string line)
        {
            if (string.IsNullOrWhiteSpace(line))
                return null;
            try
            {
                using (var ms = new MemoryStream(Utf8NoBom.GetBytes(line)))
                {
                    var entry = Serializer.ReadObject(ms) as QueryHistoryEntry;
                    // Záznam bez identifikátoru, času nebo textu je neplatný (poškozený či podvržený soubor).
                    if (entry == null || string.IsNullOrEmpty(entry.Id) || entry.Query == null
                        || entry.ExecutedAt == DateTimeOffset.MinValue)
                        return null;
                    return entry;
                }
            }
            catch (Exception)
            {
                // Poškozený řádek (např. přerušený zápis) přeskočíme.
                return null;
            }
        }

        private IEnumerable<QueryHistoryEntry> ReadFile(string path)
        {
            List<string> lines;
            try
            {
                lines = ReadLines(path);
            }
            catch (IOException)
            {
                yield break;
            }

            foreach (var line in lines)
            {
                var entry = TryDeserialize(line);
                if (entry != null)
                    yield return entry;
            }
        }

        private static List<string> ReadLines(string path)
        {
            var lines = new List<string>();
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream, Utf8NoBom))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.Length > 0)
                        lines.Add(line);
                }
            }
            return lines;
        }

        private static void RewriteFile(string path, List<string> lines)
        {
            if (lines.Count == 0)
            {
                File.Delete(path);
                return;
            }

            var tmp = path + ".tmp";
            File.WriteAllText(tmp, string.Join("\n", lines) + "\n", Utf8NoBom);
            File.Copy(tmp, path, true);
            File.Delete(tmp);
        }

        private IEnumerable<(string Path, DateTime Month)> GetFiles()
        {
            foreach (var path in Directory.EnumerateFiles(Folder, FilePrefix + "*" + FileExtension))
            {
                var name = Path.GetFileNameWithoutExtension(path).Substring(FilePrefix.Length);
                DateTime month;
                if (DateTime.TryParseExact(name, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out month))
                    yield return (path, month);
            }
        }

        private string GetFilePath(DateTime local)
        {
            return Path.Combine(Folder, FilePrefix + local.ToString("yyyy-MM", CultureInfo.InvariantCulture) + FileExtension);
        }

        private void WithLock(Action action)
        {
            using (var mutex = new Mutex(false, _mutexName))
            {
                var acquired = false;
                try
                {
                    try
                    {
                        acquired = mutex.WaitOne(LockTimeout);
                    }
                    catch (AbandonedMutexException)
                    {
                        // Jiná instance spadla během zápisu; zámek teď vlastníme my.
                        acquired = true;
                    }

                    if (!acquired)
                        throw new TimeoutException("Nepodařilo se získat zámek souborů historie: " + Folder);

                    action();
                }
                finally
                {
                    if (acquired)
                        mutex.ReleaseMutex();
                }
            }
        }

        private static string Hash(string text)
        {
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
                return BitConverter.ToString(bytes, 0, 8).Replace("-", string.Empty);
            }
        }
    }
}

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
        private const string TempExtension = ".tmp";

        /// <summary>
        /// Nejdelší řádek, který se při čtení načte do paměti (znaků). Vlastní záznamy jsou kratší: dotaz má
        /// nejvýš 10 mil. znaků a JSON escapování (\n, \t, \", \\) ho nanejvýš zdvojnásobí. Delší řádek je
        /// poškozený nebo podvržený a přeskočí se (při mazání se zkopíruje beze změny).
        /// </summary>
        public const int MaxLineChars = 24000000;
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

        /// <summary>Jen pro testy: zavolá se těsně před otevřením souboru při hledání (simulace souběžných změn).</summary>
        internal Action<string> BeforeOpenFileForTests { get; set; }

        /// <summary>Výchozí složka: %LOCALAPPDATA%\SsmsQueryHistory (tj. per uživatel Windows).</summary>
        public static string DefaultFolder =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SsmsQueryHistory");

        public void Append(QueryHistoryEntry entry)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            AppendBatch(new[] { entry });
        }

        /// <summary>Zapíše dávku záznamů pod jedním získáním zámku; každý měsíční soubor se otevře jen jednou.</summary>
        /// <returns>Záznamy, které se neuložily, protože by jejich řádek přesáhl <see cref="MaxLineChars"/>
        /// (při čtení by se pak přeskočily).</returns>
        public List<QueryHistoryEntry> AppendBatch(IReadOnlyCollection<QueryHistoryEntry> entries)
        {
            if (entries == null) throw new ArgumentNullException(nameof(entries));
            var rejected = new List<QueryHistoryEntry>();
            if (entries.Count == 0)
                return rejected;

            // Serializace mimo zámek, ať ostatní instance SSMS čekají co nejkratší dobu.
            var lines = new List<KeyValuePair<string, string>>(entries.Count);
            foreach (var entry in entries)
            {
                var line = Serialize(entry);
                if (line.Length > MaxLineChars)
                    rejected.Add(entry);
                else
                    lines.Add(new KeyValuePair<string, string>(GetFilePath(entry.ExecutedAt.LocalDateTime), line));
            }

            var byFile = lines
                .GroupBy(l => l.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => new KeyValuePair<string, byte[]>(
                    g.Key,
                    Utf8NoBom.GetBytes(string.Concat(g.Select(l => l.Value + "\n")))))
                .ToList();
            if (byFile.Count == 0)
                return rejected;

            WithLock(() =>
            {
                FolderSecurity.EnsurePrivateFolder(Folder);
                foreach (var file in byFile)
                {
                    using (var stream = new FileStream(file.Key, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                    {
                        stream.Write(file.Value, 0, file.Value.Length);
                    }
                }
            });
            return rejected;
        }

        /// <summary>Výchozí strop celkové délky textu ve výsledku hledání (znaků, ~100 MB). 0 = bez limitu.</summary>
        public const long DefaultMaxResultChars = 50000000;

        /// <summary>
        /// Najde nejvýš <paramref name="maxCount"/> nejnovějších záznamů spuštěných od <paramref name="fromLocal"/>
        /// (včetně) do <paramref name="toLocal"/> (vyjma), které obsahují všechna slova z <paramref name="terms"/>.
        /// Soubory se čtou od nejnovějšího měsíce řádek po řádku a shody se průběžně ořezávají na limit
        /// (počet záznamů i celková délka textu), takže dočasná paměť nezávisí na velikosti souboru.
        /// Jakmile je limit naplněný, starší měsíce se už nečtou.
        /// </summary>
        public QueryHistorySearchResult Search(DateTime? fromLocal, DateTime? toLocal, string[] terms, int maxCount,
            CancellationToken cancellationToken = default(CancellationToken), long maxChars = DefaultMaxResultChars)
        {
            // Soubor, který mezi výpisem složky a otevřením zmizí (retence, smazání posledního záznamu, přejmenování
            // jinou instancí), znamená, že výpis už neplatí: hledání se zopakuje s novým výpisem. Když se to
            // nepodaří ani napotřetí, výsledek se označí jako neúplný.
            const int maxAttempts = 3;
            for (var attempt = 1; ; attempt++)
            {
                var vanished = new List<string>();
                var result = SearchOnce(fromLocal, toLocal, terms, maxCount, maxChars, vanished, cancellationToken);
                if (vanished.Count == 0)
                    return result;

                if (attempt >= maxAttempts)
                {
                    var problems = result.Problems.ToList();
                    problems.AddRange(vanished.Select(name => name + ": soubor zmizel během čtení, výsledek nemusí být úplný"));
                    return new QueryHistorySearchResult(result.Entries, result.Truncated, problems);
                }
            }
        }

        private QueryHistorySearchResult SearchOnce(DateTime? fromLocal, DateTime? toLocal, string[] terms, int maxCount,
            long maxChars, List<string> vanished, CancellationToken cancellationToken)
        {
            var collector = new NewestEntries(maxCount, maxChars);
            var problems = new List<string>();
            if (!Directory.Exists(Folder))
                return new QueryHistorySearchResult(collector.Complete(), false, problems);

            var files = GetFiles()
                .Where(f => !(fromLocal.HasValue && f.Month.AddMonths(1) <= fromLocal.Value))
                .Where(f => !(toLocal.HasValue && f.Month >= toLocal.Value))
                .OrderByDescending(f => f.Month)
                .ToList();

            var truncated = false;
            for (var i = 0; i < files.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                foreach (var entry in ReadFile(files[i].Path, terms, problems, vanished, cancellationToken))
                {
                    var local = entry.ExecutedAt.LocalDateTime;
                    if (fromLocal.HasValue && local < fromLocal.Value) continue;
                    if (toLocal.HasValue && local >= toLocal.Value) continue;
                    if (!QueryHistoryFilter.Matches(entry, terms)) continue;
                    collector.Add(entry);
                }

                if (vanished.Count > 0)
                    break; // výpis neplatí – Search to zkusí znovu

                collector.Trim();
                if (collector.Dropped)
                {
                    truncated = true;
                    break;
                }
                if (collector.IsFull)
                {
                    // Limit je přesně naplněný – ve starších měsících mohou být další shody.
                    truncated = i < files.Count - 1;
                    break;
                }
            }

            return new QueryHistorySearchResult(collector.Complete(), truncated, problems);
        }

        /// <summary>
        /// Průběžně drží jen nejnovější záznamy do limitu počtu a délky textu. Ořezává se, když nasbírané
        /// přesáhnou dvojnásobek limitu, takže v paměti je nanejvýš ~2× limit (+ jeden právě čtený záznam).
        /// </summary>
        private sealed class NewestEntries
        {
            private readonly int _maxCount;
            private readonly long _maxChars;
            private readonly long _trimCount;
            private readonly long _trimChars;
            private List<QueryHistoryEntry> _items = new List<QueryHistoryEntry>();
            private long _chars;

            public NewestEntries(int maxCount, long maxChars)
            {
                _maxCount = maxCount > 0 ? maxCount : int.MaxValue;
                _maxChars = maxChars > 0 ? maxChars : long.MaxValue;
                _trimCount = _maxCount == int.MaxValue ? long.MaxValue : 2L * _maxCount;
                _trimChars = _maxChars == long.MaxValue ? long.MaxValue : 2L * _maxChars;
            }

            /// <summary>Při ořezání se zahodil aspoň jeden odpovídající záznam.</summary>
            public bool Dropped { get; private set; }

            /// <summary>Limit počtu nebo délky textu je naplněný.</summary>
            public bool IsFull => _items.Count >= _maxCount || _chars >= _maxChars;

            public void Add(QueryHistoryEntry entry)
            {
                _items.Add(entry);
                _chars += Length(entry);
                if (_items.Count >= _trimCount || _chars > _trimChars)
                    Trim();
            }

            public void Trim()
            {
                _items.Sort((a, b) => b.ExecutedAt.CompareTo(a.ExecutedAt));

                var kept = new List<QueryHistoryEntry>(Math.Min(_items.Count, _maxCount == int.MaxValue ? _items.Count : _maxCount));
                long chars = 0;
                foreach (var entry in _items)
                {
                    var length = Length(entry);
                    // Vždy aspoň jeden záznam, i když je sám delší než limit znaků.
                    if (kept.Count >= _maxCount || (kept.Count > 0 && chars + length > _maxChars))
                    {
                        Dropped = true;
                        break;
                    }
                    kept.Add(entry);
                    chars += length;
                }

                _items = kept;
                _chars = chars;
            }

            public List<QueryHistoryEntry> Complete()
            {
                Trim();
                return _items;
            }

            // Započítávají se všechna pole, ne jen SQL – i obří metadata (server, dokument…) by zabrala paměť.
            private static long Length(QueryHistoryEntry entry) => entry.EstimatedChars;
        }

        /// <summary>
        /// Všechny záznamy v rozsahu, bez limitu počtu i délky textu (pro testy a export).
        /// Pozor: načte vše do paměti – pro UI používejte <see cref="Search"/> s limitem.
        /// </summary>
        public List<QueryHistoryEntry> Load(DateTime? fromLocal, DateTime? toLocal)
        {
            // maxCount = 0 a maxChars = 0 znamená "bez limitu" – nic se neořízne.
            var result = Search(fromLocal, toLocal, null, 0, CancellationToken.None, 0);
            if (result.Truncated)
                throw new InvalidOperationException("Neočekávaně oříznutý výsledek při načítání bez limitu.");
            // Nečitelný soubor nebo poškozené řádky = neúplná data; volající se to musí dozvědět.
            if (result.Problems.Count > 0)
                throw new IOException("Historii se nepodařilo načíst celou: " + string.Join(" | ", result.Problems));
            return result.Entries;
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
                    deleted += RemoveFromFile(group.Key, ids);
                }
            });
            return deleted;
        }

        /// <summary>
        /// Odstraní řádky se zadanými Id. Soubor se čte i zapisuje proudově (bez načtení do paměti) do dočasného
        /// souboru ve stejné složce a originál se nahradí atomicky (File.Replace = ReplaceFile na stejném svazku).
        /// Při jakékoliv chybě zůstane původní soubor beze změny. Volá se pod zámkem.
        /// </summary>
        private static int RemoveFromFile(string path, HashSet<string> ids)
        {
            var tmp = path + "." + Guid.NewGuid().ToString("N") + TempExtension;
            var removed = 0;
            var kept = 0;
            try
            {
                using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(input, Utf8NoBom))
                using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(output, Utf8NoBom))
                {
                    writer.NewLine = "\n";
                    var lineReader = new BoundedLineReader(reader, MaxLineChars);
                    // Příliš dlouhý (cizí) řádek se do paměti nenačte, ale beze změny se zkopíruje po kouscích.
                    Action<char[], int, int> copyThrough = (chunk, offset, count) => writer.Write(chunk, offset, count);
                    string line;
                    bool oversized;
                    while (lineReader.TryReadLine(out line, out oversized, copyThrough))
                    {
                        if (oversized)
                        {
                            writer.WriteLine();
                            kept++;
                            continue;
                        }
                        if (line.Length == 0)
                            continue;

                        // Rychlé předběžné vyřazení: řádek bez žádného z hledaných Id nemusíme deserializovat.
                        if (ContainsAnyId(line, ids))
                        {
                            var entry = TryDeserialize(line);
                            if (entry != null && ids.Contains(entry.Id))
                            {
                                removed++;
                                continue;
                            }
                        }

                        writer.WriteLine(line);
                        kept++;
                    }

                    writer.Flush();
                    output.Flush(true); // data na disku dřív, než nahradíme originál
                }

                if (removed == 0)
                    return 0;

                if (kept == 0)
                    File.Delete(path);
                else
                    File.Replace(tmp, path, null, true);

                return removed;
            }
            finally
            {
                TryDeleteFile(tmp);
            }
        }

        private static bool ContainsAnyId(string line, HashSet<string> ids)
        {
            foreach (var id in ids)
            {
                if (line.IndexOf(id, StringComparison.Ordinal) >= 0)
                    return true;
            }
            return false;
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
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

                // Pozůstatky přerušeného mazání (dočasné soubory starší než hodina).
                foreach (var tmp in Directory.EnumerateFiles(Folder, FilePrefix + "*" + FileExtension + ".*" + TempExtension))
                {
                    if (File.GetLastWriteTimeUtc(tmp) < DateTime.UtcNow.AddHours(-1))
                        TryDeleteFile(tmp);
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

        /// <summary>
        /// Čte soubor řádek po řádku (bez načtení celého souboru do paměti). Chyby otevření či čtení
        /// a poškozené řádky se nezahazují potichu, ale zapíšou do <paramref name="problems"/>.
        /// </summary>
        private IEnumerable<QueryHistoryEntry> ReadFile(string path, string[] terms, List<string> problems,
            List<string> vanished, CancellationToken cancellationToken)
        {
            var name = Path.GetFileName(path);
            BeforeOpenFileForTests?.Invoke(path);
            FileStream stream;
            try
            {
                stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            }
            catch (Exception ex) when (ex is FileNotFoundException || ex is DirectoryNotFoundException)
            {
                vanished.Add(name); // mezitím zmizel – rozhodne volající (opakování / neúplný výsledek)
                yield break;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                problems.Add(name + ": nelze otevřít – " + ex.Message);
                yield break;
            }

            var corrupt = 0;
            var oversizedLines = 0;
            using (stream)
            using (var reader = new StreamReader(stream, Utf8NoBom))
            {
                var lineReader = new BoundedLineReader(reader, MaxLineChars);
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    string line;
                    bool oversized;
                    try
                    {
                        if (!lineReader.TryReadLine(out line, out oversized))
                            break;
                    }
                    catch (IOException ex)
                    {
                        problems.Add(name + ": čtení přerušeno – " + ex.Message);
                        break;
                    }

                    if (oversized)
                    {
                        oversizedLines++; // obsah se do paměti nenačetl
                        continue;
                    }
                    if (line.Length == 0 || !QueryHistoryFilter.MayMatchRawLine(line, terms))
                        continue;

                    var entry = TryDeserialize(line);
                    if (entry == null)
                    {
                        corrupt++;
                        continue;
                    }
                    yield return entry;
                }
            }

            if (corrupt > 0)
                problems.Add(name + ": přeskočeno " + corrupt + " poškozených řádků");
            if (oversizedLines > 0)
                problems.Add(name + ": přeskočeno " + oversizedLines + " řádků delších než " + MaxLineChars + " znaků");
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

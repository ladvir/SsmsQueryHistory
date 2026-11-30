using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SsmsQueryHistory.Storage
{
    /// <summary>
    /// Jediný zapisovač historie s omezenou frontou.
    /// <list type="bullet">
    /// <item>Najednou běží nejvýš jedna úloha na pozadí, která frontu vyprazdňuje v dávkách
    /// (jedno získání zámku souborů na dávku).</item>
    /// <item>Fronta má limit počtu záznamů i celkové délky textu. Když je plná, <b>nový záznam se zahodí</b>
    /// (spuštění dotazu se nikdy nezdržuje) a zapíše se varování s počtem zahozených.</item>
    /// <item><see cref="Dispose"/> se pokusí frontu do zadaného času dopsat (ukončení SSMS).</item>
    /// </list>
    /// </summary>
    public sealed class HistoryWriter : IDisposable
    {
        public const int DefaultMaxItems = 500;
        public const long DefaultMaxChars = 20000000; // ~40 MB textu v paměti
        private const int BatchSize = 100;

        private readonly object _sync = new object();
        private readonly Queue<WorkItem> _queue = new Queue<WorkItem>();
        private readonly int _maxItems;
        private readonly long _maxChars;
        private readonly Action<QueryHistoryEntry> _onWritten;
        private readonly Action<string, Exception> _onError;
        private readonly Action<string> _onWarning;

        private long _queuedChars;
        private bool _running;
        private bool _disposed;
        private long _dropped;

        public HistoryWriter(
            Action<QueryHistoryEntry> onWritten,
            Action<string, Exception> onError,
            Action<string> onWarning,
            int maxItems = DefaultMaxItems,
            long maxChars = DefaultMaxChars)
        {
            _onWritten = onWritten;
            _onError = onError;
            _onWarning = onWarning;
            _maxItems = Math.Max(1, maxItems);
            _maxChars = Math.Max(1, maxChars);
        }

        /// <summary>Počet záznamů zahozených kvůli plné frontě od startu.</summary>
        public long DroppedCount => Interlocked.Read(ref _dropped);

        /// <summary>
        /// Zařadí záznam k zápisu. <paramref name="prepare"/> se zavolá na pozadí těsně před zápisem
        /// (maskování, vynechání); vrátí-li false, záznam se neuloží. Vrací false, pokud byl záznam zahozen.
        /// </summary>
        public bool TryEnqueue(QueryHistoryStore store, QueryHistoryEntry entry, Func<QueryHistoryEntry, bool> prepare = null)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            if (entry == null) throw new ArgumentNullException(nameof(entry));

            var chars = entry.EstimatedChars;
            bool startWorker;
            lock (_sync)
            {
                if (_disposed)
                    return false;

                if (_queue.Count >= _maxItems || _queuedChars + chars > _maxChars)
                {
                    var dropped = Interlocked.Increment(ref _dropped);
                    if (dropped == 1 || dropped % 100 == 0)
                        _onWarning?.Invoke($"Fronta zápisu historie je plná ({_queue.Count} záznamů) – dotaz se do historie neuložil. Zahozeno celkem: {dropped}.");
                    return false;
                }

                _queue.Enqueue(new WorkItem(store, entry, prepare, chars));
                _queuedChars += chars;

                startWorker = !_running;
                _running = true;
            }

            if (startWorker)
                _ = Task.Run((Action)ProcessQueue); // úloha zapisovače se sleduje přes _running a Flush()
            return true;
        }

        /// <summary>Počká, až se fronta vyprázdní (nebo vyprší čas). Vrací true, pokud je vše zapsáno.</summary>
        public bool Flush(TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            lock (_sync)
            {
                while (_running || _queue.Count > 0)
                {
                    var remaining = deadline - DateTime.UtcNow;
                    if (remaining <= TimeSpan.Zero)
                        return false;
                    Monitor.Wait(_sync, remaining);
                }
                return true;
            }
        }

        public void Dispose()
        {
            if (!Flush(TimeSpan.FromSeconds(3)))
                _onWarning?.Invoke("Při ukončení se nepodařilo dopsat všechny záznamy historie.");

            lock (_sync)
            {
                _disposed = true;
                _queue.Clear();
                _queuedChars = 0;
            }
        }

        private void ProcessQueue()
        {
            while (true)
            {
                List<WorkItem> batch;
                lock (_sync)
                {
                    if (_queue.Count == 0)
                    {
                        _running = false;
                        Monitor.PulseAll(_sync);
                        return;
                    }

                    batch = new List<WorkItem>(Math.Min(BatchSize, _queue.Count));
                    while (batch.Count < BatchSize && _queue.Count > 0)
                    {
                        var item = _queue.Dequeue();
                        _queuedChars -= item.Chars;
                        batch.Add(item);
                    }
                }

                WriteBatch(batch);
            }
        }

        private void WriteBatch(List<WorkItem> batch)
        {
            var ready = new List<WorkItem>(batch.Count);
            foreach (var item in batch)
            {
                try
                {
                    if (item.Prepare == null || item.Prepare(item.Entry))
                        ready.Add(item);
                }
                catch (Exception ex)
                {
                    _onError?.Invoke("Příprava záznamu historie selhala.", ex);
                }
            }

            foreach (var group in ready.GroupBy(i => i.Store))
            {
                var entries = group.Select(i => i.Entry).ToList();
                try
                {
                    var rejected = group.Key.AppendBatch(entries);
                    if (rejected.Count > 0)
                    {
                        _onWarning?.Invoke(rejected.Count + " záznamů je po serializaci delších než " + QueryHistoryStore.MaxLineChars + " znaků – do historie se neuložily.");
                        entries = entries.Except(rejected).ToList();
                    }
                }
                catch (Exception ex)
                {
                    _onError?.Invoke("Uložení " + entries.Count + " záznamů do historie selhalo.", ex);
                    continue;
                }

                foreach (var entry in entries)
                {
                    try
                    {
                        _onWritten?.Invoke(entry);
                    }
                    catch (Exception ex)
                    {
                        _onError?.Invoke("Zpracování nového záznamu historie selhalo.", ex);
                    }
                }
            }
        }

        private sealed class WorkItem
        {
            public WorkItem(QueryHistoryStore store, QueryHistoryEntry entry, Func<QueryHistoryEntry, bool> prepare, long chars)
            {
                Store = store;
                Entry = entry;
                Prepare = prepare;
                Chars = chars;
            }

            public QueryHistoryStore Store { get; }
            public QueryHistoryEntry Entry { get; }
            public Func<QueryHistoryEntry, bool> Prepare { get; }
            public long Chars { get; }
        }
    }
}

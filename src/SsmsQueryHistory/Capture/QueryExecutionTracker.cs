using System;
using EnvDTE;
using EnvDTE80;
using Microsoft.VisualStudio.Shell;
using SsmsQueryHistory.Options;
using SsmsQueryHistory.Storage;

namespace SsmsQueryHistory.Capture
{
    /// <summary>
    /// Poslouchá příkaz SSMS "Query.Execute" (F5, Ctrl+E, tlačítko Execute)
    /// a před jeho provedením uloží text dotazu do historie.
    /// </summary>
    internal sealed class QueryExecutionTracker : IDisposable
    {
        private const string ExecuteCommandName = "Query.Execute";

        private static readonly string WindowsUser = Environment.UserDomainName + "\\" + Environment.UserName;

        private readonly DTE2 _dte;
        private readonly SsmsQueryHistoryPackage _package;

        // Reference na CommandEvents se musí držet, jinak ji GC uklidí a události přestanou chodit.
        private CommandEvents _executeEvents;

        public QueryExecutionTracker(DTE2 dte, SsmsQueryHistoryPackage package)
        {
            _dte = dte ?? throw new ArgumentNullException(nameof(dte));
            _package = package ?? throw new ArgumentNullException(nameof(package));
        }

        public bool Start()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            Command command;
            try
            {
                command = _dte.Commands.Item(ExecuteCommandName);
            }
            catch (ArgumentException)
            {
                Log.Warning("Příkaz " + ExecuteCommandName + " nebyl nalezen – historie se nebude zaznamenávat.");
                return false;
            }

            _executeEvents = _dte.Events.get_CommandEvents(command.Guid, command.ID);
            _executeEvents.BeforeExecute += OnBeforeExecute;
            return true;
        }

        public void Dispose()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_executeEvents != null)
            {
                _executeEvents.BeforeExecute -= OnBeforeExecute;
                _executeEvents = null;
            }
        }

        private void OnBeforeExecute(string guid, int id, object customIn, object customOut, ref bool cancelDefault)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            try
            {
                var options = _package.Options;
                if (options != null && !options.Enabled)
                    return;

                // Na UI vlákně (DTE je COM svázané s UI) se dělá jen nezbytné minimum: přečíst text
                // a údaje o připojení. Vše ostatní běží na pozadí.
                // Dotaz delší než limit se NEUKLÁDÁ vůbec: zkrácený text by nešlo spolehlivě ověřit
                // (značka --nohistory nebo vylučovací výraz za limitem, heslo přeseknuté na hranici maskování).
                var maxLength = options?.MaxQueryLength ?? GeneralOptionsPage.DefaultMaxQueryLength;
                int length;
                var query = GetQueryText(maxLength, out length);
                if (query == null)
                {
                    if (length > 0)
                        Log.Warning($"Spuštěný dotaz má {length} znaků (limit {maxLength}), do historie se neuloží.");
                    return;
                }

                var connection = SsmsIntegration.TryGetActiveConnection(_dte);
                var entry = QueryHistoryEntry.Create(query, DateTimeOffset.Now);
                entry.Server = connection.Server;
                entry.Database = connection.Database;
                // Metadata jen podle nastavení (výchozí: login ano, uživatel Windows ne, dokument jen název).
                entry.Login = options == null || options.StoreLogin ? connection.Login : null;
                entry.WindowsUser = options != null && options.StoreWindowsUser ? WindowsUser : null;
                entry.Document = SafeDocumentName(options?.DocumentStorage ?? DocumentStorageMode.FileName);

                var store = _package.Store;
                if (store == null)
                    return;

                var maskSecrets = options == null || options.MaskSecrets;
                var excludeRegex = _package.ExcludeRegex;

                // Zápis přes jeden zapisovač s omezenou frontou (žádná úloha na každé F5).
                // Kontrola, vynechání a maskování proběhnou až na pozadí těsně před zápisem.
                _package.Writer?.TryEnqueue(store, entry, e =>
                {
                    if (string.IsNullOrWhiteSpace(e.Query))
                        return false;
                    if (QuerySanitizer.ShouldExclude(e.Query, excludeRegex))
                        return false;

                    if (maskSecrets)
                    {
                        e.Query = QuerySanitizer.MaskSecrets(e.Query);
                        if (e.Query == null)
                        {
                            Log.Warning("Dotaz se nepodařilo spolehlivě zamaskovat, do historie se neuloží.");
                            return false;
                        }
                    }
                    return true;
                });
            }
            catch (Exception ex)
            {
                // Nikdy nesmíme zabránit spuštění dotazu.
                Log.Error("Zpracování Query.Execute selhalo.", ex);
            }
        }

        /// <summary>
        /// Stejně jako SSMS: označený text, jinak celý dokument. Délka se zjistí z pozic (levné);
        /// je-li větší než <paramref name="maxLength"/>, text se vůbec nečte a vrátí se null
        /// (v <paramref name="length"/> zůstane zjištěná délka). Obří skript tak nezdrží spuštění.
        /// </summary>
        private string GetQueryText(int maxLength, out int length)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            length = 0;

            var document = _dte.ActiveDocument;
            var textDocument = document?.Object("TextDocument") as TextDocument;
            if (textDocument == null)
                return null;

            TextPoint start;
            TextPoint end;
            var selection = textDocument.Selection;
            if (selection != null && !selection.IsEmpty)
            {
                start = selection.TopPoint;
                end = selection.BottomPoint;
            }
            else
            {
                start = textDocument.StartPoint;
                end = textDocument.EndPoint;
            }

            length = end.AbsoluteCharOffset - start.AbsoluteCharOffset;
            if (length <= 0)
            {
                length = 0;
                return null;
            }

            if (maxLength > 0 && length > maxLength)
                return null;

            // Celý text – nikdy ne jen jeho začátek.
            return start.CreateEditPoint().GetText(end);
        }

        private string SafeDocumentName(DocumentStorageMode mode)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (mode == DocumentStorageMode.None)
                return null;

            try
            {
                var document = _dte.ActiveDocument;
                if (document == null)
                    return null;

                if (mode == DocumentStorageMode.FileName)
                    return document.Name;

                var fullName = document.FullName;
                return string.IsNullOrEmpty(fullName) ? document.Name : fullName;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}

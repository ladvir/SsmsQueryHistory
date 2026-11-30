using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using EnvDTE;
using EnvDTE80;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using SsmsQueryHistory.Capture;
using SsmsQueryHistory.Commands;
using SsmsQueryHistory.Options;
using SsmsQueryHistory.Storage;
using SsmsQueryHistory.UI;
using Task = System.Threading.Tasks.Task;

namespace SsmsQueryHistory
{
    [PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
    [InstalledProductRegistration("SSMS Query History", "Ukládá každý spuštěný dotaz a umožňuje procházet historii přímo v SSMS.", "1.0")]
    [ProvideMenuResource("Menus.ctmenu", 1)]
    [ProvideToolWindow(typeof(HistoryToolWindow),
        Style = VsDockStyle.Tabbed,
        Window = "34E76E81-EE4A-11D0-AE2E-00A0C90FFFC3", // vedle okna Output
        Orientation = ToolWindowOrientation.Bottom)]
    [ProvideOptionPage(typeof(GeneralOptionsPage), "SQL Query History", "Obecné", 0, 0, true)]
    // Balíček se musí načíst hned po startu, aby zachytil i první spuštěný dotaz.
    [ProvideAutoLoad(VSConstants.UICONTEXT.ShellInitialized_string, PackageAutoLoadFlags.BackgroundLoad)]
    [ProvideAutoLoad(VSConstants.UICONTEXT.NoSolution_string, PackageAutoLoadFlags.BackgroundLoad)]
    [Guid(PackageIds.PackageGuidString)]
    public sealed class SsmsQueryHistoryPackage : AsyncPackage
    {
        private QueryExecutionTracker _tracker;
        private volatile QueryHistoryStore _store;

        /// <summary>Instance balíčku (pro tool window obnovené při startu SSMS).</summary>
        public static SsmsQueryHistoryPackage Instance { get; private set; }

        public DTE2 Dte { get; private set; }

        public GeneralOptionsPage Options { get; private set; }

        public QueryHistoryStore Store => _store;

        /// <summary>Jediný zapisovač historie s omezenou frontou.</summary>
        public HistoryWriter Writer { get; private set; }

        /// <summary>Zkompilovaný výraz pro vynechání dotazů z nastavení (null = žádný).</summary>
        public System.Text.RegularExpressions.Regex ExcludeRegex { get; private set; }

        /// <summary>Upozornění k umístění historie (sdílená / synchronizovaná / čitelná pro ostatní), null = v pořádku.</summary>
        public string StorageWarning { get; private set; }

        /// <summary>Nový záznam byl uložen. Volá se z background vlákna.</summary>
        public event EventHandler<QueryHistoryEntry> EntryRecorded;

        /// <summary>Změnila se složka s historií (Options) – je potřeba načíst znovu.</summary>
        public event EventHandler StoreChanged;

        internal void OnEntryRecorded(QueryHistoryEntry entry)
        {
            EntryRecorded?.Invoke(this, entry);
        }

        protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
        {
            Instance = this;

            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

            Dte = await GetServiceAsync(typeof(DTE)) as DTE2;
            Options = (GeneralOptionsPage)GetDialogPage(typeof(GeneralOptionsPage));
            Options.Saved += OnOptionsSaved;
            _store = CreateStore();
            UpdateExcludeRegex();
            Writer = new HistoryWriter(
                OnEntryRecorded,
                (message, ex) => Log.Error(message, ex),
                Log.Warning);

            await ShowHistoryWindowCommand.InitializeAsync(this);

            if (Dte != null)
            {
                _tracker = new QueryExecutionTracker(Dte, this);
                _tracker.Start();
            }
            else
            {
                Log.Warning("DTE není k dispozici – dotazy se nebudou zaznamenávat.");
            }

            // Úklid starých souborů a kontrola oprávnění složky na pozadí.
            var store = _store;
            var retentionDays = Options.RetentionDays;
            _ = Task.Run(() =>
            {
                try
                {
                    store.ApplyRetention(retentionDays, DateTime.Now);
                }
                catch (Exception ex)
                {
                    Log.Error("Úklid staré historie selhal.", ex);
                }

                CheckStorageSecurity(store);
            });
        }

        public override IVsAsyncToolWindowFactory GetAsyncToolWindowFactory(Guid toolWindowType)
        {
            return toolWindowType == typeof(HistoryToolWindow).GUID ? this : null;
        }

        protected override string GetToolWindowTitle(Type toolWindowType, int id)
        {
            return toolWindowType == typeof(HistoryToolWindow) ? HistoryToolWindow.Title : base.GetToolWindowTitle(toolWindowType, id);
        }

        protected override Task<object> InitializeToolWindowAsync(Type toolWindowType, int id, CancellationToken cancellationToken)
        {
            return Task.FromResult<object>(this);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && ThreadHelper.CheckAccess())
            {
#pragma warning disable VSTHRD010 // CheckAccess() výše zaručuje UI vlákno
                _tracker?.Dispose();
#pragma warning restore VSTHRD010
                _tracker = null;
                if (Options != null)
                    Options.Saved -= OnOptionsSaved;
            }
            if (disposing)
                Writer?.Dispose(); // dopíše frontu (nejvýš 3 s)
            base.Dispose(disposing);
        }

        private void OnOptionsSaved(object sender, EventArgs e)
        {
            UpdateExcludeRegex();

            var newStore = CreateStore();
            if (!string.Equals(newStore.Folder, _store?.Folder, StringComparison.OrdinalIgnoreCase))
            {
                _store = newStore;
                _ = Task.Run(() =>
                {
                    CheckStorageSecurity(newStore);
                    StoreChanged?.Invoke(this, EventArgs.Empty);
                });
            }
        }

        private void UpdateExcludeRegex()
        {
            ExcludeRegex = Capture.QuerySanitizer.TryCreateExcludeRegex(Options.ExcludePattern, out var error);
            if (error != null)
                Log.Warning("Neplatný výraz pro vynechání dotazů v nastavení: " + error);
        }

        private void CheckStorageSecurity(QueryHistoryStore store)
        {
            try
            {
                StorageWarning = FolderSecurity.GetExposureWarning(store.Folder);
                if (StorageWarning != null)
                    Log.Warning(StorageWarning);
            }
            catch (Exception ex)
            {
                Log.Error("Kontrola oprávnění složky historie selhala.", ex);
            }
        }

        private QueryHistoryStore CreateStore()
        {
            try
            {
                return new QueryHistoryStore(Options.ResolveFolder());
            }
            catch (Exception ex)
            {
                Log.Error("Neplatná složka s historií v nastavení, použije se výchozí.", ex);
                return new QueryHistoryStore(QueryHistoryStore.DefaultFolder);
            }
        }
    }
}

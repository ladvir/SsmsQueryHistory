using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.Shell;
using SsmsQueryHistory.Storage;

namespace SsmsQueryHistory.Options
{
    /// <summary>Tools → Options → SQL Query History → Obecné.</summary>
    [ComVisible(true)]
    [Guid("5B0C3C51-2E1A-4D2B-9D0E-6F1C8B7A4E21")]
    public sealed class GeneralOptionsPage : DialogPage
    {
        private int _retentionDays = 365;

        [Category("Záznam")]
        [DisplayName("Zaznamenávat spuštěné dotazy")]
        [Description("Když je vypnuto, nové dotazy se do historie neukládají. Existující historii lze dál procházet.")]
        [DefaultValue(true)]
        public bool Enabled { get; set; } = true;

        [Category("Úložiště")]
        [DisplayName("Složka s historií")]
        [Description("Kam se ukládají soubory history-YYYY-MM.jsonl. Prázdné = %LOCALAPPDATA%\\SsmsQueryHistory. Lze použít proměnné prostředí, např. %USERPROFILE%\\OneDrive\\SsmsHistory.")]
        [DefaultValue("")]
        public string HistoryFolder { get; set; } = string.Empty;

        [Category("Úložiště")]
        [DisplayName("Uchovávat historii (dní)")]
        [Description("Starší měsíční soubory se při startu SSMS smažou. 0 = uchovávat navždy.")]
        [DefaultValue(365)]
        public int RetentionDays
        {
            get => _retentionDays;
            set => _retentionDays = Math.Max(0, value);
        }

        /// <summary>Vyvolá se po potvrzení dialogu Options tlačítkem OK.</summary>
        public event EventHandler Saved;

        public string ResolveFolder()
        {
            if (string.IsNullOrWhiteSpace(HistoryFolder))
                return QueryHistoryStore.DefaultFolder;

            return Path.GetFullPath(Environment.ExpandEnvironmentVariables(HistoryFolder.Trim()));
        }

        protected override void OnApply(PageApplyEventArgs e)
        {
            base.OnApply(e);
            if (e.ApplyBehavior == ApplyKind.Apply)
                Saved?.Invoke(this, EventArgs.Empty);
        }
    }
}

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
        public const int DefaultMaxQueryLength = 1000000;

        private int _retentionDays = 365;
        private int _maxQueryLength = DefaultMaxQueryLength;
        private int _maxResults = 5000;

        [Category("Záznam")]
        [DisplayName("Zaznamenávat spuštěné dotazy")]
        [Description("Když je vypnuto, nové dotazy se do historie neukládají. Existující historii lze dál procházet.")]
        [DefaultValue(true)]
        public bool Enabled { get; set; } = true;

        [Category("Záznam")]
        [DisplayName("Maximální délka ukládaného dotazu (znaků)")]
        [Description("Delší skripty se uloží zkrácené (označené jako zkrácené), aby čtení obřího dokumentu nezdrželo spuštění dotazu. 10000–50000000.")]
        [DefaultValue(DefaultMaxQueryLength)]
        public int MaxQueryLength
        {
            get => _maxQueryLength;
            set => _maxQueryLength = Math.Min(50000000, Math.Max(10000, value));
        }

        [Category("Citlivá data")]
        [DisplayName("Maskovat hesla a tajné hodnoty")]
        [Description("Před uložením nahradí hodnoty PASSWORD = '...', SECRET = '...', IDENTIFIED BY '...' a Password=/Pwd= v connection stringu za ***. Text v editoru se nemění.")]
        [DefaultValue(true)]
        public bool MaskSecrets { get; set; } = true;

        [Category("Citlivá data")]
        [DisplayName("Nezaznamenávat dotazy odpovídající výrazu")]
        [Description("Regulární výraz (.NET, bez rozlišení velikosti písmen). Dotaz, který mu odpovídá, se do historie neuloží. Např.: CREATE\\s+LOGIN|sp_addlinkedsrvlogin|CREDENTIAL. Dotaz s komentářem --nohistory se neukládá nikdy.")]
        [DefaultValue("")]
        public string ExcludePattern { get; set; } = string.Empty;

        [Category("Okno historie")]
        [DisplayName("Při otevření vložit hlavičku s původem")]
        [Description("Při otevření dotazu z historie se nad něj vloží komentář s časem, serverem a databází původního spuštění. Dotaz se nikdy automaticky nespouští.")]
        [DefaultValue(true)]
        public bool InsertOriginHeader { get; set; } = true;

        [Category("Okno historie")]
        [DisplayName("Maximální počet zobrazených záznamů")]
        [Description("Okno načte nejvýš tolik nejnovějších odpovídajících záznamů (100–100000). Starší najdete zpřesněním hledání nebo období.")]
        [DefaultValue(5000)]
        public int MaxResults
        {
            get => _maxResults;
            set => _maxResults = Math.Min(100000, Math.Max(100, value));
        }

        [Category("Úložiště")]
        [DisplayName("Složka s historií")]
        [Description("Kam se ukládají soubory history-YYYY-MM.jsonl. Prázdné = %LOCALAPPDATA%\\SsmsQueryHistory. Lze použít proměnné prostředí. Historie obsahuje text dotazů v čitelné podobě – nepoužívejte sdílenou ani synchronizovanou složku.")]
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

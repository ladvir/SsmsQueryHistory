using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using SsmsQueryHistory.Capture;
using SsmsQueryHistory.Storage;
using EnvironmentColors = Microsoft.VisualStudio.PlatformUI.EnvironmentColors;
using Task = System.Threading.Tasks.Task;

namespace SsmsQueryHistory.UI
{
    /// <summary>
    /// Obsah okna "Historie dotazů". Sestaveno v kódu (bez XAML), barvy se berou z aktuálního motivu SSMS.
    /// </summary>
    public sealed class HistoryToolWindowControl : UserControl
    {
        private const int DetailPreviewLength = 200000;

        private readonly SsmsQueryHistoryPackage _package;
        private readonly TextBox _searchBox;
        private readonly ComboBox _rangeCombo;
        private readonly DataGrid _grid;
        private readonly TextBox _detailBox;
        private readonly TextBlock _statusText;
        private readonly TextBlock _warningText;
        private readonly Border _warningBanner;
        private readonly DispatcherTimer _filterTimer;

        private ObservableCollection<HistoryRow> _rows = new ObservableCollection<HistoryRow>();
        private string[] _terms = new string[0];
        private DateTime? _currentFrom;
        private int _loadVersion;
        private int _maxResults = 5000;
        private long _maxChars = QueryHistoryStore.DefaultMaxResultChars;
        private long _rowChars; // součet délek SQL textu v _rows
        private bool _truncated;
        private int _problemCount;

        // Záznamy, které dorazily během běžícího načítání: výsledek načtení je mohl přečíst ještě před jejich
        // zápisem, takže se do něj při dokončení sloučí (jinak by z okna do dalšího obnovení zmizely).
        // Sběr je omezený stejným limitem počtu i délky jako mřížka.
        private PendingArrivals _arrivedDuringLoad;

        // Smazané záznamy: Id → (číslo načítání _loadVersion v okamžiku dokončení mazání, čas dokončení);
        // int.MaxValue = mazání ještě běží. Načítání, které začalo dřív, než mazání skončilo, mohlo záznam z disku
        // ještě přečíst – proto se z jeho výsledku vyřadí. Kontrolují se i opožděné události OnEntryRecorded,
        // proto se položka uklidí až po DeletedIdRetention a jen pokud ji žádné běžící načítání nepotřebuje.
        private static readonly TimeSpan DeletedIdRetention = TimeSpan.FromMinutes(15);
        private readonly Dictionary<string, (int Version, DateTime CompletedUtc)> _deletedIds =
            new Dictionary<string, (int Version, DateTime CompletedUtc)>(StringComparer.Ordinal);
        private CancellationTokenSource _searchCts;

        public HistoryToolWindowControl(SsmsQueryHistoryPackage package)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _package = package;

            SetResourceReference(BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);
            SetResourceReference(ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);

            // ---------- horní lišta ----------
            _searchBox = new TextBox { Width = 280, Margin = new Thickness(4, 0, 12, 0), VerticalContentAlignment = VerticalAlignment.Center };
            _searchBox.SetResourceReference(StyleProperty, VsResourceKeys.TextBoxStyleKey);
            _searchBox.ToolTip = "Všechna zadaná slova musí být v textu dotazu, serveru, databázi nebo názvu souboru.";
            _searchBox.TextChanged += (s, e) => { _filterTimer.Stop(); _filterTimer.Start(); };
            _searchBox.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { _searchBox.Clear(); e.Handled = true; }
                else if (e.Key == Key.Down) { FocusGrid(); e.Handled = true; }
            };

            _rangeCombo = new ComboBox { Width = 150, Margin = new Thickness(4, 0, 12, 0) };
            _rangeCombo.SetResourceReference(StyleProperty, VsResourceKeys.ComboBoxStyleKey);
            foreach (var option in RangeOption.All)
                _rangeCombo.Items.Add(option);
            _rangeCombo.SelectedIndex = 2; // posledních 30 dní
            _rangeCombo.SelectionChanged += (s, e) => Reload();

            var refreshButton = MakeButton("Obnovit", (s, e) => Reload());

            _statusText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0) };
            _statusText.SetResourceReference(TextBlock.ForegroundProperty, EnvironmentColors.SystemGrayTextBrushKey);

            var topBar = new DockPanel { Margin = new Thickness(4), LastChildFill = true };
            AddLabeled(topBar, "Hledat:", _searchBox);
            AddLabeled(topBar, "Období:", _rangeCombo);
            DockPanel.SetDock(refreshButton, Dock.Left);
            topBar.Children.Add(refreshButton);
            topBar.Children.Add(_statusText);

            // ---------- upozornění na umístění historie ----------
            _warningText = new TextBlock { TextWrapping = TextWrapping.Wrap };
            _warningText.SetResourceReference(TextBlock.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
            _warningBanner = new Border
            {
                Child = _warningText,
                Padding = new Thickness(6, 3, 6, 3),
                Margin = new Thickness(4, 0, 4, 4),
                BorderThickness = new Thickness(1),
                Visibility = Visibility.Collapsed
            };
            _warningBanner.SetResourceReference(Border.BorderBrushProperty, EnvironmentColors.ToolWindowBorderBrushKey);
            _warningBanner.SetResourceReference(Border.BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);

            var header = new StackPanel();
            header.Children.Add(topBar);
            header.Children.Add(_warningBanner);

            // ---------- mřížka ----------
            _grid = CreateGrid();
            _grid.SelectionChanged += (s, e) => UpdateDetail();
            _grid.MouseDoubleClick += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (ItemsControl.ContainerFromElement(_grid, e.OriginalSource as DependencyObject) is DataGridRow)
                    OpenSelected();
            };
            _grid.PreviewKeyDown += OnGridKeyDown;
            _grid.ContextMenu = CreateContextMenu();

            // ---------- detail ----------
            _detailBox = new TextBox
            {
                IsReadOnly = true,
                AcceptsReturn = true,
                AcceptsTab = true,
                TextWrapping = TextWrapping.NoWrap,
                FontFamily = new FontFamily("Consolas, Courier New"),
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Margin = new Thickness(4, 0, 4, 0)
            };
            _detailBox.SetResourceReference(StyleProperty, VsResourceKeys.TextBoxStyleKey);

            var splitter = new GridSplitter
            {
                Height = 5,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                ResizeDirection = GridResizeDirection.Rows,
                Background = System.Windows.Media.Brushes.Transparent
            };

            // ---------- spodní lišta ----------
            var bottomBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4) };
            bottomBar.Children.Add(MakeButton("Otevřít v novém okně", (s, e) => { ThreadHelper.ThrowIfNotOnUIThread(); OpenSelected(); }));
            bottomBar.Children.Add(MakeButton("Kopírovat", (s, e) => CopySelected()));
            bottomBar.Children.Add(MakeButton("Smazat vybrané", (s, e) => { ThreadHelper.ThrowIfNotOnUIThread(); DeleteSelected(); }));
            bottomBar.Children.Add(MakeButton("Otevřít složku", (s, e) => OpenFolder()));

            // ---------- rozvržení ----------
            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star), MinHeight = 60 });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 40 });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            AddToRow(root, header, 0);
            AddToRow(root, _grid, 1);
            AddToRow(root, splitter, 2);
            AddToRow(root, _detailBox, 3);
            AddToRow(root, bottomBar, 4);
            Content = root;

            _filterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _filterTimer.Tick += (s, e) => { _filterTimer.Stop(); Reload(); };

            if (_package != null)
            {
                _package.EntryRecorded += OnEntryRecorded;
                _package.StoreChanged += OnStoreChanged;
            }

            Loaded += (s, e) => Reload();
        }

        // =====================================================================
        // Načítání a filtrování
        // =====================================================================

        /// <summary>
        /// Hledání probíhá v úložišti (ne nad načtenými řádky): přečte se jen tolik měsíců,
        /// kolik je potřeba pro limit nejnovějších odpovídajících záznamů. Předchozí hledání se zruší.
        /// </summary>
        public void Reload()
        {
            var store = _package?.Store;
            if (store == null)
            {
                _statusText.Text = "Rozšíření ještě není inicializované.";
                return;
            }

            var range = _rangeCombo.SelectedItem as RangeOption ?? RangeOption.All[2];
            var from = range.GetFrom(DateTime.Now);
            var terms = QueryHistoryFilter.ParseTerms(_searchBox.Text);
            var maxResults = _package.Options?.MaxResults ?? 5000;
            var maxChars = QueryHistoryStore.DefaultMaxResultChars;
            var version = ++_loadVersion;
            _statusText.Text = "Hledám…";
            _arrivedDuringLoad = new PendingArrivals(from, terms, maxResults, maxChars);

            _searchCts?.Cancel();
            var cts = new CancellationTokenSource();
            _searchCts = cts;

            _ = ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                (QueryHistorySearchResult Found, List<HistoryRow> Rows) result;
                try
                {
                    // Čtení i příprava řádků (náhledy) běží na pozadí; na UI vlákně se jen vymění kolekce.
                    result = await Task.Run(() =>
                    {
                        var found = store.Search(from, null, terms, maxResults, cts.Token, maxChars);
                        return (found, found.Entries.Select(e => new HistoryRow(e)).ToList());
                    }, cts.Token);
                }
                catch (OperationCanceledException)
                {
                    return; // nahrazeno novějším hledáním
                }
                catch (Exception ex)
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    if (version == _loadVersion)
                        _arrivedDuringLoad = null; // zobrazené řádky zůstávají a nové záznamy se do nich přidávaly
                    _statusText.Text = "Chyba při načítání: " + ex.Message;
                    Log.Error("Načtení historie selhalo.", ex);
                    return;
                }

                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                if (version != _loadVersion)
                    return; // mezitím se spustilo novější načítání

                _currentFrom = from;
                _terms = terms;
                _maxResults = maxResults;
                _maxChars = maxChars;
                _truncated = result.Found.Truncated;
                _problemCount = result.Found.Problems.Count;
                foreach (var problem in result.Found.Problems)
                    Log.Warning("Čtení historie: " + problem);

                var arrived = _arrivedDuringLoad;
                _arrivedDuringLoad = null;
                if (arrived != null && arrived.Dropped)
                    _truncated = true;

                var hidden = TakeDeletedIdsFor(version);
                var merged = HistoryRow.MergeArrived(result.Rows, arrived?.ToList(), from, terms);
                if (hidden.Count > 0)
                    merged = merged.Where(r => !hidden.Contains(r.Entry.Id)).ToList();
                SetRows(merged);
                EnforceLimits();
                UpdateStatus();
                UpdateWarning();
            });
        }

        private void SetRows(List<HistoryRow> rows)
        {
            var oldView = CollectionViewSource.GetDefaultView(_rows);
            var sorts = oldView?.SortDescriptions.ToList() ?? new List<SortDescription>();

            _rows = new ObservableCollection<HistoryRow>(rows);
            _rowChars = rows.Sum(r => QueryLength(r));
            _grid.ItemsSource = _rows;

            var view = CollectionViewSource.GetDefaultView(_rows);
            foreach (var sort in sorts)
                view.SortDescriptions.Add(sort);

            UpdateStatus();
            if (_grid.Items.Count > 0 && _grid.SelectedItem == null)
                _grid.SelectedIndex = 0;
        }

        private void UpdateWarning()
        {
            var warning = _package?.StorageWarning;
            var folder = _package?.Store?.Folder;
            if (folder != null && !string.Equals(folder.TrimEnd('\\'), QueryHistoryStore.DefaultFolder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                // Do vlastní (potenciálně sdílené) složky může zapisovat i někdo jiný.
                warning = (warning == null ? string.Empty : warning + " ")
                          + "Historie se čte z vlastní složky " + folder + " – její obsah nemusí pocházet od vás, znovu otevřené dotazy před spuštěním zkontrolujte.";
            }

            _warningText.Text = warning == null
                ? string.Empty
                : "⚠ " + warning + " Historie obsahuje text dotazů v čitelné podobě (Tools → Options → SQL Query History).";
            _warningBanner.Visibility = warning == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private void UpdateStatus()
        {
            _statusText.Text = (_truncated
                    ? $"Zobrazeno nejnovějších {_rows.Count} záznamů – starší najdete zpřesněním hledání nebo období."
                    : $"{_rows.Count} záznamů")
                + (_problemCount > 0
                    ? $"  ⚠ Výsledek nemusí být úplný: {_problemCount}× problém při čtení souborů historie (podrobnosti v ActivityLogu)."
                    : string.Empty);
        }

        private void OnEntryRecorded(object sender, QueryHistoryEntry entry)
        {
            // Událost přichází z pozadí – řádek (náhled) připravíme ještě tam.
            var newRow = new HistoryRow(entry);
            _ = ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                // Opožděná událost (zpracování na UI vlákně se může zdržet) nesmí vrátit už smazaný záznam.
                if (_deletedIds.ContainsKey(entry.Id))
                    return;

                // Běží-li načítání, zapamatujeme si záznam pro sloučení s jeho výsledkem (filtr se uplatní tam).
                _arrivedDuringLoad?.Add(newRow);

                if (_currentFrom.HasValue && entry.ExecutedAt.LocalDateTime < _currentFrom.Value)
                    return;
                if (!QueryHistoryFilter.Matches(entry, _terms))
                    return;
                if (_rows.Any(r => r.Entry.Id == entry.Id))
                    return;

                _rows.Insert(0, newRow);
                _rowChars += QueryLength(newRow);
                EnforceLimits();
                UpdateStatus();
            });
        }

        /// <summary>
        /// Stejné limity jako při načtení (počet řádků i součet délek SQL textu): přebytečné nejstarší
        /// řádky se odeberou. _rows je seřazené od nejnovějšího, nejstarší je na konci; aspoň jeden zůstane.
        /// </summary>
        private void EnforceLimits()
        {
            while (_rows.Count > 1 && (_rows.Count > _maxResults || _rowChars > _maxChars))
            {
                var last = _rows[_rows.Count - 1];
                _rows.RemoveAt(_rows.Count - 1);
                _rowChars -= QueryLength(last);
                _truncated = true;
            }
        }

        // Stejně jako při načítání se počítají všechna pole záznamu, ne jen SQL text.
        private static long QueryLength(HistoryRow row) => row.Entry.EstimatedChars;

        private void OnStoreChanged(object sender, EventArgs e)
        {
            _ = ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                Reload();
            });
        }

        // =====================================================================
        // Akce
        // =====================================================================

        private List<HistoryRow> SelectedRows()
        {
            return _grid.SelectedItems.OfType<HistoryRow>().ToList();
        }

        private void UpdateDetail()
        {
            var selected = SelectedRows();
            if (selected.Count == 0)
            {
                _detailBox.Text = string.Empty;
                return;
            }

            var row = selected[0];
            var header = $"-- {row.ExecutedAtText}  |  {row.Server}  |  {row.Database}"
                         + (string.IsNullOrEmpty(row.Login) ? string.Empty : "  |  " + row.Login)
                         + (string.IsNullOrEmpty(row.Entry.Document) ? string.Empty : "  |  " + row.Entry.Document)
                         + (row.Entry.Truncated ? "  |  zkráceno při ukládání" : string.Empty);

            // Náhled obřího skriptu by zablokoval UI (layout TextBoxu) – zobrazí se jen začátek.
            var query = row.Query ?? string.Empty;
            if (query.Length > DetailPreviewLength)
                query = query.Substring(0, DetailPreviewLength)
                        + Environment.NewLine + "-- … náhled zkrácen, celý text: Otevřít v novém okně / Kopírovat";
            _detailBox.Text = header + Environment.NewLine + query;
        }

        private void OpenSelected()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var row = SelectedRows().FirstOrDefault();
            if (row == null || _package?.Dte == null)
                return;

            // Dotaz se jen vloží do editoru, nikdy se nespouští. Hlavička ukazuje původ (čas, server, databázi),
            // aby bylo vidět, odkud text pochází, než ho uživatel spustí – třeba proti jinému serveru.
            var text = _package.Options?.InsertOriginHeader != false
                ? BuildOriginHeader(row) + row.Query
                : row.Query;

            if (!SsmsIntegration.TryOpenInNewQueryWindow(_package.Dte, text))
            {
                if (TrySetClipboard(text))
                    ShowMessage("Nové okno dotazu se nepodařilo otevřít. Text dotazu je ve schránce.", OLEMSGICON.OLEMSGICON_INFO);
            }
        }

        internal static string BuildOriginHeader(HistoryRow row)
        {
            var parts = new List<string> { row.ExecutedAtText };
            if (!string.IsNullOrEmpty(row.Server)) parts.Add("server " + SingleLine(row.Server));
            if (!string.IsNullOrEmpty(row.Database)) parts.Add("databáze " + SingleLine(row.Database));
            return "-- Z historie dotazů (" + string.Join(", ", parts) + ") – před spuštěním zkontrolujte text i připojení."
                   + Environment.NewLine;
        }

        private static string SingleLine(string value)
        {
            return value.Replace("\r", " ").Replace("\n", " ");
        }

        private void CopySelected()
        {
            var selected = SelectedRows();
            if (selected.Count == 0)
                return;

            var separator = Environment.NewLine + "GO" + Environment.NewLine + Environment.NewLine;
            TrySetClipboard(string.Join(separator, selected.Select(r => r.Query)));
        }

        private void DeleteSelected()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var selected = SelectedRows();
            var store = _package?.Store;
            if (selected.Count == 0 || store == null)
                return;

            var answer = VsShellUtilities.ShowMessageBox(
                _package,
                $"Opravdu trvale smazat {selected.Count} záznam(ů) z historie?",
                HistoryToolWindow.Title,
                OLEMSGICON.OLEMSGICON_QUERY,
                OLEMSGBUTTON.OLEMSGBUTTON_YESNO,
                OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_SECOND);
            if (answer != 6) // IDYES
                return;

            var entries = selected.Select(r => r.Entry).ToList();
            var ids = new HashSet<string>(entries.Select(e => e.Id), StringComparer.Ordinal);

            // Hned: záznamy nesmí "ožít" sloučením s čekajícími záznamy ani s výsledkem souběžného načítání.
            foreach (var id in ids)
                _deletedIds[id] = (int.MaxValue, DateTime.MaxValue);
            _arrivedDuringLoad?.Remove(ids);

            _ = ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                try
                {
                    await Task.Run(() => store.Delete(entries));
                }
                catch (Exception ex)
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    foreach (var id in ids)
                        _deletedIds.Remove(id); // nesmazáno – při dalším načtení se zase zobrazí
                    Log.Error("Mazání z historie selhalo.", ex);
                    ShowMessage("Mazání selhalo: " + ex.Message, OLEMSGICON.OLEMSGICON_CRITICAL);
                    return;
                }

                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                foreach (var id in ids)
                    _deletedIds[id] = (_loadVersion, DateTime.UtcNow); // načítání s číslem <= tomuto ještě mohlo záznam přečíst

                // Podle Id, ne podle instance: mezitím mohlo doběhnout načítání a nahradit kolekci řádků.
                foreach (var row in _rows.Where(r => ids.Contains(r.Entry.Id)).ToList())
                {
                    _rows.Remove(row);
                    _rowChars -= QueryLength(row);
                }
                _arrivedDuringLoad?.Remove(ids);
                UpdateStatus();
            });
        }

        /// <summary>
        /// Vrátí Id, která se mají vyřadit z výsledku načítání číslo <paramref name="version"/> (mazání skončilo
        /// až po jeho začátku nebo ještě běží), a uklidí položky, které už načítání ovlivnit nemohou.
        /// </summary>
        private HashSet<string> TakeDeletedIdsFor(int version)
        {
            var hidden = new HashSet<string>(StringComparer.Ordinal);
            var expired = DateTime.UtcNow - DeletedIdRetention;
            foreach (var pair in _deletedIds.ToList())
            {
                if (pair.Value.Version >= version)
                    hidden.Add(pair.Key);
                else if (pair.Value.CompletedUtc < expired)
                    _deletedIds.Remove(pair.Key); // mazání dávno skončilo před začátkem načítání – disk i události jsou aktuální
            }
            return hidden;
        }

        private void OpenFolder()
        {
            var folder = _package?.Store?.Folder;
            if (string.IsNullOrEmpty(folder))
                return;

            try
            {
                Directory.CreateDirectory(folder);
                Process.Start("explorer.exe", "\"" + folder + "\"");
            }
            catch (Exception ex)
            {
                Log.Error("Nepodařilo se otevřít složku " + folder, ex);
            }
        }

        private void OnGridKeyDown(object sender, KeyEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (e.Key == Key.Enter)
            {
                OpenSelected();
                e.Handled = true;
            }
            else if (e.Key == Key.Delete)
            {
                DeleteSelected();
                e.Handled = true;
            }
            else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
            {
                CopySelected();
                e.Handled = true;
            }
        }

        private void FocusGrid()
        {
            if (_grid.Items.Count == 0)
                return;
            if (_grid.SelectedIndex < 0)
                _grid.SelectedIndex = 0;
            _grid.Focus();
        }

        private bool TrySetClipboard(string text)
        {
            try
            {
                Clipboard.SetText(text ?? string.Empty);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warning("Schránka není dostupná: " + ex.Message);
                return false;
            }
        }

        private void ShowMessage(string text, OLEMSGICON icon)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            VsShellUtilities.ShowMessageBox(_package, text, HistoryToolWindow.Title, icon,
                OLEMSGBUTTON.OLEMSGBUTTON_OK, OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
        }

        // =====================================================================
        // Pomocné UI metody
        // =====================================================================

        private DataGrid CreateGrid()
        {
            var grid = new DataGrid
            {
                AutoGenerateColumns = false,
                IsReadOnly = true,
                CanUserAddRows = false,
                CanUserDeleteRows = false,
                CanUserResizeRows = false,
                CanUserSortColumns = true,
                HeadersVisibility = DataGridHeadersVisibility.Column,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                SelectionMode = DataGridSelectionMode.Extended,
                SelectionUnit = DataGridSelectionUnit.FullRow,
                EnableRowVirtualization = true,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(4, 0, 4, 0)
            };
            VirtualizingPanel.SetIsVirtualizing(grid, true);
            VirtualizingPanel.SetVirtualizationMode(grid, VirtualizationMode.Recycling);

            grid.SetResourceReference(BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);
            grid.SetResourceReference(ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
            grid.SetResourceReference(BorderBrushProperty, EnvironmentColors.ToolWindowBorderBrushKey);
            grid.SetResourceReference(DataGrid.RowBackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);
            grid.SetResourceReference(DataGrid.HorizontalGridLinesBrushProperty, EnvironmentColors.ToolWindowBorderBrushKey);

            var headerStyle = new Style(typeof(DataGridColumnHeader));
            headerStyle.Setters.Add(new Setter(BackgroundProperty, new DynamicResourceExtension(EnvironmentColors.ToolWindowBackgroundBrushKey)));
            headerStyle.Setters.Add(new Setter(ForegroundProperty, new DynamicResourceExtension(EnvironmentColors.ToolWindowTextBrushKey)));
            headerStyle.Setters.Add(new Setter(BorderBrushProperty, new DynamicResourceExtension(EnvironmentColors.ToolWindowBorderBrushKey)));
            headerStyle.Setters.Add(new Setter(BorderThicknessProperty, new Thickness(0, 0, 1, 1)));
            headerStyle.Setters.Add(new Setter(PaddingProperty, new Thickness(6, 3, 6, 3)));
            grid.ColumnHeaderStyle = headerStyle;

            var cellStyle = new Style(typeof(DataGridCell));
            cellStyle.Setters.Add(new Setter(BorderThicknessProperty, new Thickness(0)));
            cellStyle.Setters.Add(new Setter(PaddingProperty, new Thickness(4, 1, 4, 1)));
            cellStyle.Setters.Add(new Setter(FocusVisualStyleProperty, null));
            var selectedTrigger = new Trigger { Property = DataGridCell.IsSelectedProperty, Value = true };
            selectedTrigger.Setters.Add(new Setter(BackgroundProperty, new DynamicResourceExtension(EnvironmentColors.SystemHighlightBrushKey)));
            selectedTrigger.Setters.Add(new Setter(ForegroundProperty, new DynamicResourceExtension(EnvironmentColors.SystemHighlightTextBrushKey)));
            cellStyle.Triggers.Add(selectedTrigger);
            grid.CellStyle = cellStyle;

            grid.Columns.Add(TextColumn("Spuštěno", nameof(HistoryRow.ExecutedAtText), new DataGridLength(140), nameof(HistoryRow.ExecutedAt)));
            grid.Columns.Add(TextColumn("Server", nameof(HistoryRow.Server), new DataGridLength(140)));
            grid.Columns.Add(TextColumn("Databáze", nameof(HistoryRow.Database), new DataGridLength(120)));
            grid.Columns.Add(TextColumn("Login", nameof(HistoryRow.Login), new DataGridLength(100)));
            grid.Columns.Add(TextColumn("Soubor", nameof(HistoryRow.DocumentName), new DataGridLength(130)));
            grid.Columns.Add(TextColumn("Dotaz", nameof(HistoryRow.Preview), new DataGridLength(1, DataGridLengthUnitType.Star)));

            return grid;
        }

        private ContextMenu CreateContextMenu()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var menu = new ContextMenu();
            menu.Items.Add(CreateMenuItem("Otevřít v novém okně dotazu", "Enter", (s, e) => { ThreadHelper.ThrowIfNotOnUIThread(); OpenSelected(); }));
            menu.Items.Add(CreateMenuItem("Kopírovat dotaz", "Ctrl+C", (s, e) => CopySelected()));
            menu.Items.Add(new Separator());
            menu.Items.Add(CreateMenuItem("Smazat z historie", "Del", (s, e) => { ThreadHelper.ThrowIfNotOnUIThread(); DeleteSelected(); }));
            return menu;
        }

        private static MenuItem CreateMenuItem(string header, string gesture, RoutedEventHandler onClick)
        {
            var item = new MenuItem { Header = header, InputGestureText = gesture };
            item.Click += onClick;
            return item;
        }

        private static DataGridTextColumn TextColumn(string header, string path, DataGridLength width, string sortPath = null)
        {
            return new DataGridTextColumn
            {
                Header = header,
                Binding = new Binding(path) { Mode = BindingMode.OneTime },
                Width = width,
                SortMemberPath = sortPath ?? path
            };
        }

        private static Button MakeButton(string text, RoutedEventHandler onClick)
        {
            var button = new Button { Content = text, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(10, 2, 10, 2), MinWidth = 75 };
            button.SetResourceReference(StyleProperty, VsResourceKeys.ButtonStyleKey);
            button.Click += onClick;
            return button;
        }

        private static void AddLabeled(DockPanel panel, string label, FrameworkElement control)
        {
            var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(text, Dock.Left);
            DockPanel.SetDock(control, Dock.Left);
            panel.Children.Add(text);
            panel.Children.Add(control);
        }

        private static void AddToRow(Grid grid, UIElement element, int row)
        {
            Grid.SetRow(element, row);
            grid.Children.Add(element);
        }

        private sealed class RangeOption
        {
            public static readonly RangeOption[] All =
            {
                new RangeOption("Dnes", now => now.Date),
                new RangeOption("Posledních 7 dní", now => now.Date.AddDays(-6)),
                new RangeOption("Posledních 30 dní", now => now.Date.AddDays(-29)),
                new RangeOption("Posledních 90 dní", now => now.Date.AddDays(-89)),
                new RangeOption("Poslední rok", now => now.Date.AddYears(-1)),
                new RangeOption("Vše", now => null)
            };

            private readonly Func<DateTime, DateTime?> _from;

            private RangeOption(string label, Func<DateTime, DateTime?> from)
            {
                Label = label;
                _from = from;
            }

            public string Label { get; }

            public DateTime? GetFrom(DateTime now) => _from(now);

            public override string ToString() => Label;
        }
    }
}

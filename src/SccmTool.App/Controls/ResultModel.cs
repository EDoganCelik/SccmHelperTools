using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using SccmTool.Core;

namespace SccmTool.App
{
    public sealed class ColumnDef : ObservableObject
    {
        private bool _visible = true;
        public string Key { get; private set; }
        public string Header { get; private set; }
        public double Width { get; private set; }
        public bool IsVisible { get { return _visible; } set { if (SetProperty(ref _visible, value) && Changed != null) Changed(this, EventArgs.Empty); } }
        public bool Hidden { get; set; }   // her zaman gizli (ör. SourceHost)
        public event EventHandler Changed;
        public ColumnDef(string key, string header = null, double width = 120) { Key = key; Header = header ?? key; Width = width; }
        public override string ToString() { return Header; }
    }

    /// <summary>Tek satır: kolon anahtarı -> metin (PS DataTable ile aynı kolon adları; Excel uyumu).</summary>
    public sealed class ResultRow : ObservableObject
    {
        private readonly Dictionary<string, string> _cells = new Dictionary<string, string>(StringComparer.Ordinal);
        private OpState _state;

        public string Key { get; set; }
        public OpState ActionState { get; set; }   // islem sonucunun acik durumu (script ciktisi metinden tahmin edilmez)

        public string this[string col]
        {
            get { string v; return col != null && _cells.TryGetValue(col, out v) ? v : ""; }
            set { _cells[col] = value ?? ""; OnPropertyChanged("Item[]"); }
        }

        internal void SetSilent(string col, string value) { _cells[col] = value ?? ""; }
        internal void RaiseCells() { OnPropertyChanged("Item[]"); }

        public string Hostname { get { return this["Hostname"]; } }
        public IEnumerable<KeyValuePair<string, string>> Cells { get { return _cells; } }

        public OpState State { get { return _state; } set { SetProperty(ref _state, value); } }
    }

    public sealed class MenuEntry
    {
        public string Header;
        public Action Execute;
        public List<MenuEntry> Children;
        public bool Separator;
        public bool Bold;
        public static MenuEntry Sep() { return new MenuEntry { Separator = true }; }
    }

    /// <summary>
    /// Ekran görünümü: kendi satır listesi + kolon seti, durum çipleri, filtre, sıralama, dışa aktarma, tekrar dene,
    /// otomatik yenileme. Olgular (DNS, AD, servis...) DeviceStore'a da yazılır (Cihaz Kartı).
    /// </summary>
    public sealed class ResultView : ObservableObject
    {
        public const string AllColumns = "(Tum kolonlar)";
        private readonly Dictionary<string, ResultRow> _byHost = NameMap.Create<ResultRow>();
        private readonly DispatcherTimer _dirtyTimer;
        private readonly DispatcherTimer _autoTimer;
        private bool _dirty, _filterDirty;
        private string _filterText = "";
        private string _filterColumn = AllColumns;
        private OpState? _stateFilter;
        private Func<ResultRow, bool> _extraFilter;
        private string _extraFilterText = "";
        private int _ok, _warn, _fail, _pending, _visible;
        private bool _withDetail;
        private bool _autoEnabled;
        private int _autoMinutes = 10;
        private DateTime _autoNext = DateTime.MaxValue;
        private IList<ResultRow> _selected = new List<ResultRow>();

        public string ScreenKey { get; private set; }
        public string Module { get; set; }
        public bool UniqueByHost { get; set; }
        public ObservableCollection<ResultRow> Rows { get; private set; }
        public ListCollectionView View { get; private set; }
        public List<ColumnDef> Columns { get; private set; }
        public List<string> FilterColumns { get; private set; }
        public Func<ResultRow, OpState> StateFunc { get; set; }
        public Func<List<MenuEntry>> ContextMenuBuilder { get; set; }
        public Action RetryAction { get; set; }
        public Func<bool> CanRetry { get; set; }
        public Action AutoRefreshAction { get; set; }
        public Func<bool> IsBusy { get; set; }
        public event EventHandler SelectionChanged;
        public event EventHandler Changed;

        public ICommand StateFilterCommand { get; private set; }
        public ICommand ClearFilterCommand { get; private set; }
        public ICommand ExportExcelCommand { get; private set; }
        public ICommand ExportCsvCommand { get; private set; }
        public ICommand RetryCommand { get; private set; }
        public ICommand ClearExtraFilterCommand { get; private set; }

        public string CsvFolder { get; set; }

        public ResultView(string screenKey, IEnumerable<ColumnDef> columns, bool uniqueByHost = true)
        {
            ScreenKey = screenKey;
            Module = screenKey;
            UniqueByHost = uniqueByHost;
            Rows = new ObservableCollection<ResultRow>();
            View = (ListCollectionView)CollectionViewSource.GetDefaultView(Rows);
            View.Filter = o => PassFilter((ResultRow)o);
            Columns = columns.ToList();
            FilterColumns = new List<string> { AllColumns };
            FilterColumns.AddRange(Columns.Where(c => !c.Hidden).Select(c => c.Header));
            StateFunc = RowStates.General;
            ApplyLayout();
            foreach (var c in Columns) c.Changed += (s, e) => SaveLayout();

            _dirtyTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
            _dirtyTimer.Tick += (s, e) => FlushDirty();
            _dirtyTimer.Start();
            _autoTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            _autoTimer.Tick += (s, e) => AutoTick();
            _autoTimer.Start();

            StateFilterCommand = new RelayCommand(p => SetStateFilter(p as string));
            ClearFilterCommand = new RelayCommand(() => { FilterText = ""; FilterColumn = AllColumns; SetStateFilter("all"); ClearExtraFilter(); });
            ExportExcelCommand = new RelayCommand(() => Export(true));
            ExportCsvCommand = new RelayCommand(() => Export(false));
            RetryCommand = new RelayCommand(() => { if (RetryAction != null) RetryAction(); }, () => RetryAction != null && _fail > 0 && (CanRetry == null || CanRetry()));
            ClearExtraFilterCommand = new RelayCommand(ClearExtraFilter);
        }

        // ---------- satirlar ----------

        public ResultRow Find(string host)
        {
            ResultRow r;
            return host != null && _byHost.TryGetValue(host, out r) ? r : null;
        }

        public ResultRow GetOrAdd(string host)
        {
            var r = Find(host);
            if (r != null) return r;
            r = new ResultRow { Key = host };
            r.SetSilent("Hostname", host);
            _byHost[host] = r;
            Rows.Add(r);
            MarkDirty(true);
            return r;
        }

        /// <summary>Hücreleri yazar ve satır durumunu yeniden hesaplar; olgular Cihaz Kartı'na da yansır.</summary>
        public void Set(string host, IDictionary<string, string> values, OpState? actionState = null)
        {
            var row = GetOrAdd(host);
            SetRow(row, values, actionState);
        }

        public void SetRow(ResultRow row, IDictionary<string, string> values, OpState? actionState = null)
        {
            foreach (var kv in values) row.SetSilent(kv.Key, kv.Value);
            if (actionState.HasValue) row.ActionState = actionState.Value;
            row.RaiseCells();
            row.State = StateFunc(row);
            MarkDirty(true);
            var facts = values.Where(kv => DeviceStore.FactKeys.Contains(kv.Key) && kv.Value != Texts.Pending).ToDictionary(kv => kv.Key, kv => kv.Value);
            string host = row.Hostname;
            if (facts.Count > 0 && HostName.IsValid(host)) AppHost.Current.Store.RecordFacts(host, Module, facts);
        }

        /// <summary>Set-ParserCheckValues: hostun TÜM satırlarına (Hostname veya SourceHost eşleşen) yazar.</summary>
        public void SetForHost(string host, IDictionary<string, string> values)
        {
            if (UniqueByHost) { Set(host, values); return; }
            var rows = Rows.Where(r => string.Equals(r.Hostname, host, StringComparison.OrdinalIgnoreCase) || string.Equals(r["SourceHost"], host, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var r in rows) SetRow(r, values);
        }

        public void SetPending(IEnumerable<string> hosts, IEnumerable<string> cols, bool clearNote = false, bool resetAction = false)
        {
            var colList = cols.ToList();
            foreach (var h in hosts)
            {
                var v = colList.ToDictionary(c => c, c => Texts.Pending);
                if (clearNote && HasColumn("Hata_Not")) v["Hata_Not"] = "";
                Set(h, v, resetAction ? (OpState?)OpState.None : null);
            }
        }

        /// <summary>İptal / hata: hala 'Bekleniyor..' kalan hücreleri doldurur.</summary>
        public void ResolvePending(string host, string text)
        {
            var row = Find(host);
            if (row == null) return;
            ResolvePendingRow(row, text);
        }

        public void ResolvePendingRow(ResultRow row, string text)
        {
            var v = new Dictionary<string, string>();
            foreach (var kv in row.Cells.ToList()) if (kv.Value == Texts.Pending) v[kv.Key] = text;
            SetRow(row, v);
        }

        public void AddRow(ResultRow row, int index = -1)
        {
            if (index >= 0 && index <= Rows.Count) Rows.Insert(index, row);
            else Rows.Add(row);
            row.State = StateFunc(row);
            if (UniqueByHost && !string.IsNullOrEmpty(row.Key)) _byHost[row.Key] = row;
            MarkDirty(true);
        }

        public void RemoveRow(ResultRow row)
        {
            Rows.Remove(row);
            if (UniqueByHost && row.Key != null) _byHost.Remove(row.Key);
            if (_selected.Contains(row)) SelectedRows = _selected.Where(r => !ReferenceEquals(r, row)).ToList();
            MarkDirty(true);
        }

        /// <summary>
        /// Tablo boşaltılır. Seçim de AÇIKÇA sıfırlanır: DataGrid, kaynak koleksiyon Reset olduğunda
        /// SelectedCellsChanged olayını her zaman göndermiyor; seçim eski satırlarda kalınca işlemler
        /// (seçim varsa seçililer) tabloda artık görünmeyen cihazları hedef alıyordu.
        /// </summary>
        public void Clear()
        {
            Rows.Clear();
            _byHost.Clear();
            if (_selected.Count > 0) SelectedRows = new List<ResultRow>();
            MarkDirty(true);
        }

        /// <summary>Seçimden tabloda olmayan ya da süzgeç yüzünden görünmeyen satırları çıkarır (görünmeyen satır hedef olmamalı).</summary>
        private void PruneSelection()
        {
            if (_selected.Count == 0) return;
            var live = new HashSet<ResultRow>(Rows);
            var keep = _selected.Where(r => live.Contains(r) && SafeContains(r)).ToList();
            if (keep.Count != _selected.Count) SelectedRows = keep;
        }

        private bool SafeContains(ResultRow r) { try { return View.Contains(r); } catch { return true; } }

        public bool HasColumn(string key) { return Columns.Any(c => c.Key == key); }
        /// <summary>Kolon bu ekranda var ve kullanıcı "Kolonlar" menüsünden gizlememiş.</summary>
        public bool IsColumnShown(string key) { return Columns.Any(c => c.Key == key && c.IsVisible && !c.Hidden); }

        public void Recompute(ResultRow row) { row.State = StateFunc(row); MarkDirty(true); }

        public void RecomputeAll() { foreach (var r in Rows) r.State = StateFunc(r); MarkDirty(true); }

        public void AddDetail(string host, string text)
        {
            if (HostName.IsValid(host)) AppHost.Current.Store.AddTimeline(host, Module, text);
        }

        public IEnumerable<string> Hosts()
        {
            return HostName.Distinct(Rows.Select(r => r.Hostname).Where(HostName.IsValid));
        }

        // ---------- secim ----------

        public IList<ResultRow> SelectedRows
        {
            get { return _selected; }
            set
            {
                _selected = value ?? new List<ResultRow>();
                OnPropertyChanged();
                OnPropertyChanged("SelectedCount");
                var h = SelectionChanged;
                if (h != null) h(this, EventArgs.Empty);
            }
        }

        public int SelectedCount { get { return _selected.Count; } }

        public List<string> SelectedHosts
        {
            get { return HostName.Distinct(_selected.SelectMany(r => new[] { r.Hostname, r["SourceHost"] }).Where(HostName.IsValid)); }
        }

        // ---------- filtre / sayaclar ----------

        public string FilterText { get { return _filterText; } set { if (SetProperty(ref _filterText, value ?? "")) MarkFilterDirty(); } }
        public string FilterColumn { get { return _filterColumn; } set { if (SetProperty(ref _filterColumn, value ?? AllColumns)) MarkFilterDirty(); } }
        public string StateFilterName { get { return _stateFilter.HasValue ? _stateFilter.Value.ToString() : "All"; } }
        public string ExtraFilterText { get { return _extraFilterText; } }
        public bool HasExtraFilter { get { return _extraFilter != null; } }

        public void SetStateFilter(string name)
        {
            OpState? s = null;
            switch ((name ?? "").ToLowerInvariant())
            {
                case "ok": s = OpState.Ok; break;
                case "warn": s = OpState.Warn; break;
                case "fail": s = OpState.Fail; break;
                case "pending": s = OpState.Pending; break;
            }
            if (s.HasValue && _stateFilter == s) s = null;   // ayni cipe tekrar tik -> kaldir
            _stateFilter = s;
            OnPropertyChanged("StateFilterName");
            MarkFilterDirty();
        }

        public void SetExtraFilter(string text, Func<ResultRow, bool> f)
        {
            if (_extraFilter != null && _extraFilterText == text) { ClearExtraFilter(); return; }
            _extraFilter = f; _extraFilterText = text ?? "";
            OnPropertyChanged("ExtraFilterText"); OnPropertyChanged("HasExtraFilter");
            MarkFilterDirty();
        }

        public void ClearExtraFilter()
        {
            _extraFilter = null; _extraFilterText = "";
            OnPropertyChanged("ExtraFilterText"); OnPropertyChanged("HasExtraFilter");
            MarkFilterDirty();
        }

        private bool PassFilter(ResultRow r)
        {
            if (_stateFilter.HasValue && r.State != _stateFilter.Value) return false;
            if (_extraFilter != null && !_extraFilter(r)) return false;
            if (_filterText.Length == 0) return true;
            IEnumerable<ColumnDef> cols = _filterColumn == AllColumns ? Columns.Where(c => c.IsVisible && !c.Hidden) : Columns.Where(c => c.Header == _filterColumn);
            foreach (var c in cols)
                if (r[c.Key].IndexOf(_filterText, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        public bool FilterActive { get { return _stateFilter.HasValue || _filterText.Length > 0 || _extraFilter != null; } }

        public int OkCount { get { return _ok; } }
        public int WarnCount { get { return _warn; } }
        public int FailCount { get { return _fail; } }
        public int PendingCount { get { return _pending; } }
        public int TotalCount { get { return Rows.Count; } }
        public int VisibleCount { get { return _visible; } }
        public string CountText { get { return "Satır: " + _visible + " / " + Rows.Count; } }

        private void MarkDirty(bool data) { _dirty = true; if (data && FilterActive) _filterDirty = true; }
        private void MarkFilterDirty() { _filterDirty = true; _dirty = true; }

        public void FlushNow() { FlushDirty(); }

        private void FlushDirty()
        {
            if (!_dirty) return;
            _dirty = false;
            if (_filterDirty) { _filterDirty = false; try { View.Refresh(); } catch { } }
            PruneSelection();
            int ok = 0, warn = 0, fail = 0, pend = 0;
            foreach (var r in Rows)
            {
                switch (r.State)
                {
                    case OpState.Ok: ok++; break;
                    case OpState.Warn: warn++; break;
                    case OpState.Fail: fail++; break;
                    case OpState.Pending: pend++; break;
                }
            }
            _ok = ok; _warn = warn; _fail = fail; _pending = pend; _visible = View.Count;
            foreach (var n in new[] { "OkCount", "WarnCount", "FailCount", "PendingCount", "TotalCount", "VisibleCount", "CountText", "FilterActive" }) OnPropertyChanged(n);
            var h = Changed;
            if (h != null) h(this, EventArgs.Empty);
        }

        // ---------- siralama ----------

        public void Sort(string key, ListSortDirection dir)
        {
            View.CustomSort = new RowComparer(key, dir);
        }

        private sealed class RowComparer : IComparer
        {
            private readonly string _key;
            private readonly int _sign;
            public RowComparer(string key, ListSortDirection dir) { _key = key; _sign = dir == ListSortDirection.Ascending ? 1 : -1; }
            public int Compare(object x, object y)
            {
                // Calisma suresi (33g 4s 12dk) dakikaya cevrilir; sayilar sayisal, metin dogal siralanir.
                return _sign * SmartCompare.Compare(((ResultRow)x)[_key], ((ResultRow)y)[_key]);
            }
        }

        // ---------- kolon duzeni (ekran basina kaydedilir) ----------

        private void ApplyLayout()
        {
            string hidden;
            var lay = AppHost.Current.Settings.Current.Ui.GridLayouts;
            if (lay != null && lay.TryGetValue(ScreenKey, out hidden) && hidden != null)
            {
                var set = new HashSet<string>(hidden.Split(','), StringComparer.Ordinal);
                foreach (var c in Columns) if (!c.Hidden) c.IsVisible = !set.Contains(c.Key);
            }
            foreach (var c in Columns) if (c.Hidden) c.IsVisible = false;
        }

        private void SaveLayout()
        {
            var lay = AppHost.Current.Settings.Current.Ui.GridLayouts;
            lay[ScreenKey] = string.Join(",", Columns.Where(c => !c.IsVisible && !c.Hidden).Select(c => c.Key));
            AppHost.Current.SaveSettings();
        }

        // ---------- disa aktarma (GORUNEN satirlar ve kolonlar) ----------

        public bool WithDetail { get { return _withDetail; } set { SetProperty(ref _withDetail, value); } }

        public void Export(bool excel)
        {
            FlushDirty();
            var rows = View.Cast<ResultRow>().ToList();
            if (rows.Count == 0) { Ui.Info("Aktarılacak veri yok."); return; }
            var cols = Columns.Where(c => c.IsVisible && !c.Hidden).ToList();
            var header = cols.Select(c => c.Header).ToList();
            if (_withDetail) header.Add("Detay");
            var data = rows.Select(r =>
            {
                var vals = cols.Select(c => CellSanitizer.Protect(r[c.Key])).ToList();
                if (_withDetail) vals.Add(CellSanitizer.Protect(AppHost.Current.Store.DetailText(r.Hostname, Module)));
                return vals.ToArray();
            }).ToList();
            string stamp = Ui.ExportStamp();
            try
            {
                if (excel)
                {
                    string path = Ui.SaveFile("Excel Dosyası (*.xlsx)|*.xlsx", stamp + ".xlsx", CsvFolder);
                    if (path == null) return;
                    XlsxWriter.Write(path, header, data, Module);
                    Ui.OpenLocalFile(path);
                }
                else
                {
                    string path = Ui.SaveFile("CSV Dosyası (*.csv)|*.csv", stamp + ".csv", CsvFolder);
                    if (path == null) return;
                    CsvWriter.Write(path, header, data);
                    AppHost.Current.Status("Dışa aktarıldı: " + path);
                    Ui.Info("Dışa aktarıldı: " + path);
                }
            }
            catch (Exception ex) { Ui.Error("Dışa aktarma hatası: " + ex.Message); }
        }

        // ---------- otomatik yenileme (sadece OKUMA yapan kontroller) ----------

        public bool AutoRefreshEnabled
        {
            get { return _autoEnabled; }
            set { if (SetProperty(ref _autoEnabled, value)) ResetAuto(); }
        }

        public int AutoRefreshMinutes
        {
            get { return _autoMinutes; }
            set { if (SetProperty(ref _autoMinutes, Math.Max(1, Math.Min(240, value)))) ResetAuto(); }
        }

        public bool SupportsAutoRefresh { get { return AutoRefreshAction != null; } }

        public string AutoRefreshText
        {
            get { return _autoEnabled && _autoNext != DateTime.MaxValue ? "Sonraki: " + _autoNext.ToString("HH:mm") : ""; }
        }

        private void ResetAuto()
        {
            _autoNext = _autoEnabled ? DateTime.Now.AddMinutes(_autoMinutes) : DateTime.MaxValue;
            OnPropertyChanged("AutoRefreshText");
        }

        private void AutoTick()
        {
            if (!_autoEnabled || DateTime.Now < _autoNext || AutoRefreshAction == null) return;
            if (IsBusy != null && IsBusy()) return;   // ekran mesgul: bekle
            ResetAuto();
            AutoRefreshAction();
        }
    }

    /// <summary>Satır durumu TEK yerde (Get-RowState / Get-ParserRowState).</summary>
    public static class RowStates
    {
        private static readonly Regex FailAction = new Regex("^(Hata|Yetki yok|Islem hatasi|Iptal edildi|Alinamadi|Zaman asimi)", RegexOptions.IgnoreCase);
        private static readonly Regex WarnAction = new Regex("^(Atlandi|Politika yok|SCCM kaydi yok|Direct uye degil|DRY-RUN|Uye degil)", RegexOptions.IgnoreCase);
        private static readonly Regex FailNote = new Regex("^(Islem hatasi|Iptal edildi)", RegexOptions.IgnoreCase);

        private static bool KontrolEdil(string v) { return v.StartsWith("Kontrol edil", StringComparison.OrdinalIgnoreCase) || v == Texts.Unreachable; }

        public static OpState General(ResultRow r)
        {
            if (r.ActionState == OpState.Pending) return OpState.Pending;
            bool any = false;
            foreach (var kv in r.Cells)
            {
                if (kv.Value == Texts.Pending) return OpState.Pending;
                if (kv.Key != "Hostname" && kv.Key != "SourceHost" && kv.Value.Length > 0) any = true;
            }
            string on = r["Online_mi"], dns = r["DNS_Durumu"], ts = r["TS_Durum"], res = r["Islem_Sonucu"], note = r["Hata_Not"];
            string cc = r["CcmExec_Durumu"], sk = r["SCCM_Kayit"], ad = r["AD_Durumu"], nr = r["Calismayan_Servisler"];
            if (on.StartsWith("Hayir", StringComparison.OrdinalIgnoreCase) || dns == "No such host is known" || dns == "DNS hatasi" || dns == "Islem hatasi" ||
                ts == "HATA" || r.ActionState == OpState.Fail || (r.ActionState == OpState.None && FailAction.IsMatch(res)) || FailNote.IsMatch(note))
                return OpState.Fail;
            if (r.ActionState == OpState.Warn || (r.ActionState == OpState.None && WarnAction.IsMatch(res)) || ts == "HEDEF_DEGIL" || ts == "DURUM_YOK" ||
                (cc.Length > 0 && cc != "Running" && !KontrolEdil(cc)) ||
                (sk.Length > 0 && !sk.StartsWith("Sorgulanmadi", StringComparison.OrdinalIgnoreCase) &&
                 (!sk.StartsWith(DeviceRepository.ActiveText, StringComparison.Ordinal) || sk.IndexOf(DeviceRepository.AgentOfflineText, StringComparison.Ordinal) >= 0)) ||
                (ad.Length > 0 && ad != "Enabled" && ad != "Sorgulanamadi" && ad != "Yukleniyor") ||
                (nr.Length > 0 && !KontrolEdil(nr)) ||
                note.Length > 0 || on == "Evet (dogrulanamadi)" || r["Mavi_Ekran"] == "VAR")
                return OpState.Warn;
            return any ? OpState.Ok : OpState.None;
        }

        /// <summary>Get-ParserRowState.</summary>
        public static OpState Parser(ResultRow r)
        {
            if (r["UpdateName"] == Texts.Pending) return OpState.Pending;
            foreach (var c in ParserSchema.CheckColumns) if (r[c] == Texts.Pending) return OpState.Pending;
            string on = r["Online_mi"], dns = r["DNS_Durumu"], ku = r["KolonUyumu"];
            if (on.StartsWith("Hayir", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(dns, "^(No such host|DNS hatasi|Islem hatasi|Iptal edildi)") || ku == "Cikti yok") return OpState.Fail;
            string nr = r["Calismayan_Servisler"], cc = r["CcmExec_Durumu"], ad = r["AD_Durumu"], sk = r["SCCM_Kayit"];
            if (!ku.StartsWith("OK", StringComparison.Ordinal) || (nr.Length > 0 && !nr.StartsWith("Kontrol edil", StringComparison.OrdinalIgnoreCase)) ||
                (cc.Length > 0 && cc != "Running" && !cc.StartsWith("Kontrol edilmedi", StringComparison.OrdinalIgnoreCase)) || (ad.Length > 0 && ad != "Enabled") ||
                on == "Evet (dogrulanamadi)" || sk.StartsWith("SCCM de kayitli degil", StringComparison.Ordinal) || sk.StartsWith("Kayit var", StringComparison.Ordinal))
                return OpState.Warn;
            return OpState.Ok;
        }
    }
}

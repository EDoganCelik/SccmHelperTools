using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using SccmTool.Core;

namespace SccmTool.App
{
    /// <summary>DP ekleme sekmesinde seçilebilir hedef (DP grubu ya da DP).</summary>
    public sealed class DpPickRow : ObservableObject
    {
        private bool _checked;
        public bool IsChecked { get { return _checked; } set { SetProperty(ref _checked, value); } }
        public string Id { get; set; }
        public string Name { get; set; }
        public string SiteCode { get; set; }
        public string Info { get; set; }
    }

    /// <summary>Zamanlanmış görev satırı (ayarlardaki tanım + Görev Zamanlayıcı durumu + son sonuç).</summary>
    public sealed class DpTaskRow
    {
        public DpTask Task { get; set; }
        public string Packages { get { return Task.PackagesText; } }
        public string Targets { get { return Task.TargetText; } }
        public string Schedule { get { return Task.ScheduleText; } }
        public string Next { get; set; }
        public string State { get; set; }
        public string Last { get; set; }
        public string Site { get { return Task.Server + " (" + Task.SiteCode + ")"; } }
        public string Kind { get; set; }
    }

    /// <summary>
    /// Dağıtım Noktaları:
    ///  (1) DP İzleme — paketlerin içerik dağıtım durumu (yüzde / başarılı / devam / hata), DP bazında ayrıntı (SALT OKUR);
    ///  (2) Redist — redist.exe karşılığı: belirli aralıklarla hatalı DP'leri yeniden dağıtır (bekleme / döngü ayarları hatırlanır);
    ///  (3) DP'ye ekle — SccmPackageDistributor karşılığı: paketi DP grubuna / DP'ye şimdi ya da Windows Görev Zamanlayıcı ile
    ///      belirli saatte (bir kez / her gün / N saatte bir) ekler.
    /// Tüm yazma işlemleri: onay + DRY-RUN + işlem kaydı + Masaüstü\ServiceStatus\DP günlükleri.
    /// </summary>
    public sealed class DistPointsViewModel : ScreenViewModel
    {
        public override string Title { get { return "Dağıtım Noktaları"; } }
        public override string Glyph { get { return ""; } }

        private JobInfo _job;        // izleme / ekleme işleri
        private JobInfo _redistJob;  // uzun süren redist döngüsü (ayrı: izleme kullanılmaya devam edilebilir)
        public bool IsBusy { get { return _job != null && _job.IsRunning; } }
        public bool RedistRunning { get { return _redistJob != null && _redistJob.IsRunning; } }

        private int _tab;
        public int TabIndex { get { return _tab; } set { if (SetProperty(ref _tab, value)) OnActivated(); } }

        private DpSettings D { get { return H.S.Dp; } }

        public DistPointsViewModel()
        {
            Contents = new ObservableCollection<DpContentRow>();
            ContentsView = CollectionViewSource.GetDefaultView(Contents);
            ContentsView.Filter = o => ContentFilter(o as DpContentRow);
            Statuses = new ObservableCollection<DpStatusRow>();
            StatusesView = CollectionViewSource.GetDefaultView(Statuses);
            StatusesView.Filter = o => StatusFilterFn(o as DpStatusRow);
            StatusesView.SortDescriptions.Add(new SortDescription("State", ListSortDirection.Descending));
            RedistLog = new ObservableCollection<string>();
            AddLog = new ObservableCollection<string>();
            Picks = new ObservableCollection<DpPickRow>();
            PicksView = CollectionViewSource.GetDefaultView(Picks);
            PicksView.Filter = o => PickFilter(o as DpPickRow);
            Tasks = new ObservableCollection<DpTaskRow>();
            InitInventory();
            InitScheduler();

            Func<bool> idle = () => !IsBusy && H.Connected;
            LoadContentCommand = new RelayCommand(LoadContent, () => idle() && (_query ?? "").Trim().Length >= DpMonitorService.MinQueryLength);
            LoadStatusesCommand = new RelayCommand(() => LoadStatuses(false), () => idle() && _selContent != null);
            SetStatusFilterCommand = new RelayCommand(p => StatusGroupFilter = Convert.ToString(p, CultureInfo.InvariantCulture) ?? "");
            RedistSelectedCommand = new RelayCommand(p => RedistPicked(p), p => idle() && !RedistRunning && _selContent != null && Statuses.Count > 0);
            CopyStatusesCommand = new RelayCommand(p => CopyStatuses(p));
            ExportContentCommand = new RelayCommand(ExportContent, () => Contents.Count > 0);
            ExportStatusesCommand = new RelayCommand(ExportStatuses, () => Statuses.Count > 0);
            UseForRedistCommand = new RelayCommand(UseForRedist, () => ContentsView.Cast<object>().Any());

            StartRedistCommand = new RelayCommand(StartRedist, () => H.Connected && !RedistRunning && DpRedistService.ParsePackages(D.RedistPackages).Count > 0);
            StopRedistCommand = new RelayCommand(() => { if (_redistJob != null) _redistJob.Cancel(); }, () => RedistRunning);
            InitRedistResume();
            OpenRedistLogCommand = new RelayCommand(() => OpenLog(DpRedistService.LogArea));
            ClearRedistLogCommand = new RelayCommand(() => RedistLog.Clear());

            LoadPicksCommand = new RelayCommand(LoadPicks, idle);
            CheckVisiblePicksCommand = new RelayCommand(() => { foreach (DpPickRow r in PicksView) r.IsChecked = true; OnPropertyChanged("PickText"); });
            UncheckPicksCommand = new RelayCommand(() => { foreach (var r in Picks) r.IsChecked = false; OnPropertyChanged("PickText"); });
            PickChangedCommand = new RelayCommand(() => OnPropertyChanged("PickText"));
            AddNowCommand = new RelayCommand(() => AddOrSchedule(true), () => idle() && Picks.Any(r => r.IsChecked) && AddPackageList.Count > 0);
            ScheduleCommand = new RelayCommand(() => AddOrSchedule(false), () => idle() && Picks.Any(r => r.IsChecked) && AddPackageList.Count > 0);
            RefreshTasksCommand = new RelayCommand(RefreshTasks);
            DeleteTaskCommand = new RelayCommand(DeleteTask, () => _selTask != null);
            RunTaskNowCommand = new RelayCommand(RunTaskNow, () => !SchedRunning && _selTask != null);
            PauseTaskCommand = new RelayCommand(TogglePause, () => _selTask != null);
            OpenAddLogCommand = new RelayCommand(() => OpenLog(DpDistributorService.LogArea));

            RefreshCurrentCommand = new RelayCommand(() =>
            {
                if (_tab == 0) LoadContent();
                else if (_tab == 1) LoadInventory();
                else if (_tab == 3) RefreshTasks();
            }, () => !IsBusy && H.Connected);

            _query = D.MonitorQuery;
            _date = DateTime.Today;
            _time = "23:00";
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
            _timer.Tick += (s, e) => AutoTick();
            H.SiteChanged += (s, e) => OnSiteChanged();
        }

        public ICommand RefreshCurrentCommand { get; private set; }

        private static void Later(Action a)
        {
            System.Windows.Application.Current.Dispatcher.BeginInvoke(a, DispatcherPriority.Background);
        }

        private void Track(JobInfo j)
        {
            _job = j;
            OnPropertyChanged("IsBusy");
            CommandManager.InvalidateRequerySuggested();
            if (j != null) j.Finished += (s, e) => System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(() =>
            {
                OnPropertyChanged("IsBusy");
                CommandManager.InvalidateRequerySuggested();
            }));
        }

        private string _siteKey = "";
        private void OnSiteChanged()
        {
            var s = H.Site;
            string key = s != null ? s.ToString() : "";
            if (key == _siteKey) return;
            _siteKey = key;
            Contents.Clear();
            Statuses.Clear();
            SelectedContent = null;
            Picks.Clear();
            _picksKind = null;
            ContentInfo = "";
            StatusInfo = "";
            OnPropertyChanged("PickText");
            Dps.Clear();
            DpGroups.Clear();
            DpContent.Clear();
            _selGroup = null; OnPropertyChanged("SelectedGroup");
            _selDp = null; OnPropertyChanged("SelectedDp"); OnPropertyChanged("DpProps");
            _groupNals = null;
            InventoryInfo = "DP listesi için 'DP'leri getir' (F5).";
            DpContentInfo = "";
            OnPropertyChanged("DpListTitle");
        }

        public override void OnActivated()
        {
            if (_tab == 1 && Dps.Count == 0 && H.Connected && !IsBusy) LoadInventory();
            if (_tab == 3 && Tasks.Count == 0 && D.Tasks.Count > 0) RefreshTasks();
        }

        // =====================================================================
        //  DP İZLEME (salt okur)
        // =====================================================================

        public ObservableCollection<DpContentRow> Contents { get; private set; }
        public ICollectionView ContentsView { get; private set; }
        public ObservableCollection<DpStatusRow> Statuses { get; private set; }
        public ICollectionView StatusesView { get; private set; }

        public ICommand LoadContentCommand { get; private set; }
        public ICommand LoadStatusesCommand { get; private set; }
        public ICommand SetStatusFilterCommand { get; private set; }
        public ICommand RedistSelectedCommand { get; private set; }
        public ICommand CopyStatusesCommand { get; private set; }
        public ICommand ExportContentCommand { get; private set; }
        public ICommand ExportStatusesCommand { get; private set; }
        public ICommand UseForRedistCommand { get; private set; }

        public const string QueryHint = "Paket adının bir parçasını ya da Paket ID'yi (birden fazlası için virgülle) yazıp Enter'a basın. Tüm paketler çekilmez.";

        private string _query = "";
        public string Query { get { return _query; } set { SetProperty(ref _query, value ?? ""); } }

        private string _localFilter = "";
        public string LocalFilter { get { return _localFilter; } set { if (SetProperty(ref _localFilter, value ?? "")) ContentsView.Refresh(); } }

        private string _contentInfo = "";
        public string ContentInfo { get { return _contentInfo; } private set { SetProperty(ref _contentInfo, value); } }
        public string ContentTotals { get; private set; }

        private DpContentRow _selContent;
        public DpContentRow SelectedContent
        {
            get { return _selContent; }
            set
            {
                if (!SetProperty(ref _selContent, value)) return;
                if (value == null) { Statuses.Clear(); StatusInfo = ""; RaiseStatusCounts(); return; }
                if (!IsBusy) LoadStatuses(false);
                else StatusInfo = value.PackageId + ": 'DP durumlarını getir' ile okuyun (başka bir okuma sürüyor).";
            }
        }

        private bool _auto;
        private readonly DispatcherTimer _timer;
        /// <summary>Açıkken 60 sn'de bir paket listesi ve seçili paketin DP durumları yenilenir (yalnız bu ekran açıkken).</summary>
        public bool AutoRefresh
        {
            get { return _auto; }
            set { if (SetProperty(ref _auto, value)) { if (value) _timer.Start(); else _timer.Stop(); } }
        }

        private void AutoTick()
        {
            if (IsBusy || !H.Connected || Contents.Count == 0) return;
            if (H.Main == null || !ReferenceEquals(H.Main.CurrentScreen, this)) return;
            LoadContent(true);
        }

        private bool ContentFilter(DpContentRow r)
        {
            if (r == null) return false;
            string f = _localFilter.Trim();
            return f.Length == 0 || (r.Name ?? "").IndexOf(f, StringComparison.CurrentCultureIgnoreCase) >= 0 || (r.PackageId ?? "").IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void LoadContent() { LoadContent(false); }

        private void LoadContent(bool keepSelection)
        {
            var site = H.Site;
            string q = (_query ?? "").Trim();
            if (site == null || q.Length < DpMonitorService.MinQueryLength) { ContentInfo = QueryHint; return; }
            if (D.MonitorQuery != q) { D.MonitorQuery = q; H.SaveSettings(); }
            string keep = keepSelection && _selContent != null ? _selContent.PackageId : null;
            ContentInfo = "'" + q + "' aranıyor...";
            Track(H.Jobs.StartSingle("DP izleme: " + q, Module, ct => DpMonitorService.GetContent(site, q), (list, err, cancelled) =>
            {
                if (list == null) { ContentInfo = cancelled ? Texts.Cancelled : "Okunamadı: " + err; return; }
                Contents.Clear();
                foreach (var r in list.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)) Contents.Add(r);
                int t = list.Sum(r => r.Targeted), ok = list.Sum(r => r.Installed), ip = list.Sum(r => r.InProgress), f = list.Sum(r => r.Failed), u = list.Sum(r => r.Unknown);
                ContentTotals = list.Count + " paket · hedef " + N(t) + " DP · başarılı " + N(ok) + " · devam " + N(ip) + " · hata " + N(f) + " · bilinmiyor " + N(u) +
                                (t > 0 ? " · tamamlanma " + (100.0 * ok / t).ToString("0.0", CultureInfo.CurrentCulture) + " %" : "");
                OnPropertyChanged("ContentTotals");
                ContentInfo = list.Count == 0 ? "'" + q + "' için paket bulunamadı." : "Son okuma " + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + (_auto ? " · otomatik yenileme açık (60 sn)" : "");
                if (keep != null)
                {
                    var again = Contents.FirstOrDefault(c => string.Equals(c.PackageId, keep, StringComparison.OrdinalIgnoreCase));
                    _selContent = again;
                    OnPropertyChanged("SelectedContent");
                    if (again != null) Later(() => LoadStatuses(true));
                }
                else if (Contents.Count == 1) Later(() => SelectedContent = Contents[0]);
            }));
        }

        // ---------- DP bazında durum ----------

        private string _statusInfo = "";
        public string StatusInfo { get { return _statusInfo; } private set { SetProperty(ref _statusInfo, value); } }

        private string _statusGroup = "";
        public string StatusGroupFilter { get { return _statusGroup; } set { if (SetProperty(ref _statusGroup, value ?? "")) StatusesView.Refresh(); } }

        private string _statusText = "";
        public string StatusTextFilter { get { return _statusText; } set { if (SetProperty(ref _statusText, value ?? "")) StatusesView.Refresh(); } }

        private bool StatusFilterFn(DpStatusRow r)
        {
            if (r == null) return false;
            if (_statusGroup.Length > 0 && r.Group != _statusGroup) return false;
            string f = _statusText.Trim();
            return f.Length == 0 || (r.Server ?? "").IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0 || (r.SiteCode ?? "").IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public string CountAll { get { return "Tümü: " + Statuses.Count; } }
        public string CountOk { get { return "Başarılı: " + Statuses.Count(s => s.Group == DpState.Success); } }
        public string CountProgress { get { return "Devam: " + Statuses.Count(s => s.Group == DpState.InProgress); } }
        public string CountFail { get { return "Hata: " + Statuses.Count(s => s.Group == DpState.Failed); } }
        public string CountRemoval { get { return "Kaldırma: " + Statuses.Count(s => s.Group == DpState.Removal); } }

        /// <summary>Seçili paketin tamamlanma oranı (kaldırılanlar hariç) — ilerleme çubuğu için.</summary>
        public double StatusPercent
        {
            get
            {
                int total = Statuses.Count(s => s.Group != DpState.Removal);
                return total == 0 ? 0 : 100.0 * Statuses.Count(s => s.Group == DpState.Success) / total;
            }
        }

        public string StatusPercentText { get { return Statuses.Count == 0 ? "" : StatusPercent.ToString("0.0", CultureInfo.CurrentCulture) + " % tamamlandı"; } }

        private void RaiseStatusCounts()
        {
            foreach (var n in new[] { "CountAll", "CountOk", "CountProgress", "CountFail", "CountRemoval", "StatusPercent", "StatusPercentText" }) OnPropertyChanged(n);
            CommandManager.InvalidateRequerySuggested();
        }

        private void LoadStatuses(bool quiet)
        {
            var site = H.Site;
            var c = _selContent;
            if (site == null || c == null) return;
            if (!quiet) StatusInfo = c.PackageId + " · DP durumları okunuyor...";
            Track(H.Jobs.StartSingle("DP durumları: " + c.PackageId, Module, ct => DpMonitorService.GetStatuses(site, c.PackageId), (list, err, cancelled) =>
            {
                if (!ReferenceEquals(c, _selContent) && _selContent != null && !string.Equals(c.PackageId, _selContent.PackageId, StringComparison.OrdinalIgnoreCase)) return;
                if (list == null) { StatusInfo = cancelled ? Texts.Cancelled : "Okunamadı: " + err; return; }
                Statuses.Clear();
                foreach (var r in list) Statuses.Add(r);
                RaiseStatusCounts();
                StatusInfo = c.PackageId + " · " + c.Name + " · " + list.Count + " DP · okundu " + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            }));
        }

        private List<DpStatusRow> PickedStatuses(object p)
        {
            var sel = (p as IList ?? new ArrayList()).OfType<DpStatusRow>().ToList();
            return sel.Count > 0 ? sel : StatusesView.Cast<DpStatusRow>().ToList();
        }

        /// <summary>İzleme tablosundan: seçili (seçim yoksa görünen) satırlardaki HATALI DP'leri yeniden dağıt.</summary>
        private void RedistPicked(object p)
        {
            var site = H.Site;
            var c = _selContent;
            if (site == null || c == null) return;
            var rows = PickedStatuses(p);
            var failed = rows.Where(r => r.State == 3).ToList();
            if (failed.Count == 0)
            {
                Ui.Info("Seçilen satırlarda 'Yükleme başarısız' durumunda DP yok. Yeniden dağıtım yalnız hatalı DP'lere uygulanır.");
                return;
            }
            var c2 = ConfirmDialog.Show("DP yeniden dağıt (redist)", c.PackageId + " · " + c.Name, failed.Select(f => f.Server).ToList(), "DP",
                "Hatalı DP sayısı: " + failed.Count + (rows.Count > failed.Count ? " (seçimdeki " + (rows.Count - failed.Count) + " hatasız DP atlandı)" : ""),
                "Paket içeriği bu DP'lere yeniden gönderilecek (ağ trafiği oluşur).");
            if (c2 == null) return;
            bool dry = c2.DryRun;
            string label = string.IsNullOrEmpty(c.Name) ? c.PackageId : c.Name + " (" + c.PackageId + ")";
            StatusInfo = label + " · " + failed.Count + " DP yeniden dağıtılıyor" + (dry ? " [DRY-RUN]" : "") + "...";
            Track(H.Jobs.StartSingle("DP redist: " + label + " (" + failed.Count + ")", Module, ct =>
                DpRedistService.Redistribute(site, c.PackageId, failed, dry, (line, ok) => WriteRedistLine(line, ok, dry), ct, null, label), (res, err, cancelled) =>
            {
                if (res == null) { StatusInfo = cancelled ? Texts.Cancelled : "Redist yapılamadı: " + err; return; }
                StatusInfo = label + " · redist" + (dry ? " [DRY-RUN]" : "") + ": " + res.Redistributed + " DP" + (res.Errors > 0 ? ", " + res.Errors + " hata" : "") + " (ayrıntı: Redist sekmesi günlüğü)";
                H.Log(Module, label, "DP redist" + (dry ? " [DRY-RUN]" : ""), res.Errors > 0 ? OpState.Warn : OpState.Ok, res.Redistributed + " DP, " + res.Errors + " hata");
                if (!dry) Later(() => LoadStatuses(true));
            }));
        }

        private void UseForRedist()
        {
            var ids = ContentsView.Cast<DpContentRow>().Where(r => r.Failed > 0).Select(r => r.PackageId).ToList();
            if (ids.Count == 0) ids = ContentsView.Cast<DpContentRow>().Select(r => r.PackageId).ToList();
            RedistPackages = string.Join(",", ids);
            TabIndex = 2;
            H.Status("Redist sekmesine " + ids.Count + " paket aktarıldı" + (ids.Count > 0 ? " (hatası olanlar öncelikli)" : "") + ".");
        }

        private static string N(int v) { return v.ToString("N0", CultureInfo.CurrentCulture); }
        private static string Cell(string v) { return CellSanitizer.Protect((v ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ')); }

        private static readonly string[] StatusHeader = { "DP", "Site", "Durum", "Grup", "Son kopyalama", "Özet zamanı", "Kaynak sürüm", "Paket ID", "NAL yolu" };
        private static List<string[]> StatusCells(IEnumerable<DpStatusRow> rows)
        {
            return rows.Select(r => new[] { r.Server, r.SiteCode, r.StateText, r.Group, r.LastCopiedText, r.SummaryDateText, r.SourceVersion.ToString(CultureInfo.InvariantCulture), r.PackageId, r.NalPath }
                .Select(Cell).ToArray()).ToList();
        }

        private void CopyStatuses(object p)
        {
            var sel = PickedStatuses(p);
            var lines = new List<string> { string.Join("\t", StatusHeader) };
            lines.AddRange(StatusCells(sel).Select(r => string.Join("\t", r)));
            Ui.CopyText(string.Join("\r\n", lines));
            H.Status(sel.Count + " satır panoya kopyalandı.");
        }

        private void ExportContent()
        {
            var rows = ContentsView.Cast<DpContentRow>().ToList();
            if (rows.Count == 0) { Ui.Info("Aktarılacak satır yok."); return; }
            var header = new[] { "Paket ID", "Ad", "Tür", "Boyut (MB)", "Hedef DP", "Başarılı", "Devam", "Hata", "Bilinmiyor", "Tamamlanma %", "Son güncelleme" };
            var data = rows.Select(r => new[]
            {
                r.PackageId, r.Name, r.TypeText, r.SizeMb.ToString("0.0", CultureInfo.InvariantCulture), r.Targeted.ToString(CultureInfo.InvariantCulture),
                r.Installed.ToString(CultureInfo.InvariantCulture), r.InProgress.ToString(CultureInfo.InvariantCulture), r.Failed.ToString(CultureInfo.InvariantCulture),
                r.Unknown.ToString(CultureInfo.InvariantCulture), r.Percent.ToString("0.0", CultureInfo.InvariantCulture), r.LastUpdateText
            }.Select(Cell).ToArray()).ToList();
            ExportXlsx("DP_icerik", header, data, "İçerik durumu");
        }

        private void ExportStatuses()
        {
            var rows = StatusesView.Cast<DpStatusRow>().ToList();
            if (rows.Count == 0) { Ui.Info("Aktarılacak satır yok."); return; }
            ExportXlsx("DP_durum_" + (_selContent != null ? _selContent.PackageId : ""), StatusHeader, StatusCells(rows), "DP durumu");
        }

        private void ExportXlsx(string prefix, IList<string> header, IList<string[]> data, string sheet)
        {
            try
            {
                string path = Ui.SaveFile("Excel Dosyası (*.xlsx)|*.xlsx", prefix + "_" + Ui.ExportStamp() + ".xlsx", DataDir.Path);
                if (path == null) return;
                XlsxWriter.Write(path, header, data, sheet);
                H.Status("Dışa aktarıldı: " + path);
                Ui.OpenLocalFile(path);
            }
            catch (Exception ex) { Ui.Error("Dışa aktarma hatası: " + ex.Message); }
        }

        private static void OpenLog(string area)
        {
            string f = DpLog.FileFor(area, DateTime.Now);
            if (System.IO.File.Exists(f)) Ui.OpenLocalFile(f);
            else Ui.OpenLocalFile(DpLog.Folder);
        }

        // =====================================================================
        //  DP'LER VE GRUPLAR (salt okur; hatalı içerik için yeniden dağıtım)
        // =====================================================================

        public ObservableCollection<DpDetailRow> Dps { get; private set; }
        public ICollectionView DpsView { get; private set; }
        public ObservableCollection<DpGroupRow> DpGroups { get; private set; }
        public ObservableCollection<DpStatusRow> DpContent { get; private set; }

        public ICommand LoadInventoryCommand { get; private set; }
        public ICommand ShowGroupMembersCommand { get; private set; }
        public ICommand ClearGroupFilterCommand { get; private set; }
        public ICommand LoadDpContentCommand { get; private set; }
        public ICommand RedistOnDpCommand { get; private set; }
        public ICommand ExportDpsCommand { get; private set; }
        public ICommand ExportDpContentCommand { get; private set; }

        private void InitInventory()
        {
            Dps = new ObservableCollection<DpDetailRow>();
            DpsView = CollectionViewSource.GetDefaultView(Dps);
            DpsView.Filter = o => DpFilterFn(o as DpDetailRow);
            DpGroups = new ObservableCollection<DpGroupRow>();
            DpContent = new ObservableCollection<DpStatusRow>();
            Func<bool> idle = () => !IsBusy && H.Connected;
            LoadInventoryCommand = new RelayCommand(LoadInventory, idle);
            ShowGroupMembersCommand = new RelayCommand(p => SelectedGroup = p as DpGroupRow ?? _selGroup);
            ClearGroupFilterCommand = new RelayCommand(() => SelectedGroup = null, () => _selGroup != null);
            LoadDpContentCommand = new RelayCommand(LoadDpContent, () => idle() && _selDp != null);
            RedistOnDpCommand = new RelayCommand(p => RedistOnDp(p), p => idle() && !RedistRunning && _selDp != null && DpContent.Any(r => r.State == 3));
            ExportDpsCommand = new RelayCommand(ExportDps, () => Dps.Count > 0);
            ExportDpContentCommand = new RelayCommand(ExportDpContent, () => DpContent.Count > 0);
        }

        private string _invInfo = "DP listesi için 'DP'leri getir' (F5).";
        public string InventoryInfo { get { return _invInfo; } private set { SetProperty(ref _invInfo, value); } }

        private string _dpFilter = "";
        public string DpFilterText { get { return _dpFilter; } set { if (SetProperty(ref _dpFilter, value ?? "")) RefreshDps(); } }

        private bool _onlyFailedDps;
        public bool OnlyFailedDps { get { return _onlyFailedDps; } set { if (SetProperty(ref _onlyFailedDps, value)) RefreshDps(); } }

        private DpGroupRow _selGroup;
        /// <summary>Seçili grup: DP tablosu yalnız o grubun üyelerini gösterir (null: tüm DP'ler).</summary>
        public DpGroupRow SelectedGroup
        {
            get { return _selGroup; }
            set { if (SetProperty(ref _selGroup, value)) { RefreshDps(); CommandManager.InvalidateRequerySuggested(); } }
        }

        private HashSet<string> _groupNals;

        private bool DpFilterFn(DpDetailRow r)
        {
            if (r == null) return false;
            if (_groupNals != null && !_groupNals.Contains(r.NalPath)) return false;
            if (_onlyFailedDps && r.Failed == 0) return false;
            string f = _dpFilter.Trim();
            return f.Length == 0 || (r.Server ?? "").IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0 || (r.SiteCode ?? "").IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0
                   || r.Groups.IndexOf(f, StringComparison.CurrentCultureIgnoreCase) >= 0 || (r.Description ?? "").IndexOf(f, StringComparison.CurrentCultureIgnoreCase) >= 0;
        }

        private void RefreshDps()
        {
            _groupNals = _selGroup != null ? new HashSet<string>(_selGroup.MemberNals, StringComparer.OrdinalIgnoreCase) : null;
            DpsView.Refresh();
            OnPropertyChanged("DpListTitle");
        }

        public string DpListTitle
        {
            get
            {
                int shown = DpsView.Cast<object>().Count();
                if (_selGroup != null) return "'" + _selGroup.Name + "' grubunun üyeleri: " + _selGroup.Members + " DP" + (shown != _selGroup.Members ? " (görünen " + shown + ")" : "");
                return "Tüm DP'ler: " + Dps.Count + (shown != Dps.Count ? " (görünen " + shown + ")" : "") +
                       " · hatalı içeriği olan " + Dps.Count(d => d.Failed > 0) + " DP · toplam hatalı içerik " + N(Dps.Sum(d => d.Failed));
            }
        }

        private void LoadInventory()
        {
            var site = H.Site;
            if (site == null) return;
            string keepGroup = _selGroup != null ? _selGroup.GroupId : null;
            string keepDp = _selDp != null ? _selDp.NalPath : null;
            InventoryInfo = "DP'ler, gruplar ve durumlar okunuyor...";
            Track(H.Jobs.StartSingle("DP envanteri", Module, ct => DpInventoryService.Load(site, ct), (inv, err, cancelled) =>
            {
                if (inv == null) { InventoryInfo = cancelled ? Texts.Cancelled : "Okunamadı: " + err; return; }
                Dps.Clear();
                foreach (var d in inv.Dps) Dps.Add(d);
                DpGroups.Clear();
                foreach (var g in inv.Groups) DpGroups.Add(g);
                _selGroup = keepGroup != null ? DpGroups.FirstOrDefault(g => g.GroupId == keepGroup) : null;
                OnPropertyChanged("SelectedGroup");
                RefreshDps();
                InventoryInfo = inv.Dps.Count + " DP · " + inv.Groups.Count + " grup · okundu " + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) +
                                (inv.Notes.Count > 0 ? " · UYARI: " + string.Join(" | ", inv.Notes) : "");
                var again = keepDp != null ? Dps.FirstOrDefault(d => string.Equals(d.NalPath, keepDp, StringComparison.OrdinalIgnoreCase)) : null;
                _selDp = again;
                OnPropertyChanged("SelectedDp");
                OnPropertyChanged("DpProps");
                if (again == null) { DpContent.Clear(); DpContentInfo = ""; }
                else Later(LoadDpContent);
            }));
        }

        // ---------- seçili DP: bilgiler + içerik ----------

        private DpDetailRow _selDp;
        public DpDetailRow SelectedDp
        {
            get { return _selDp; }
            set
            {
                if (!SetProperty(ref _selDp, value)) return;
                OnPropertyChanged("DpProps");
                DpContent.Clear();
                DpContentInfo = "";
                if (value == null) return;
                if (!IsBusy) LoadDpContent();
                else DpContentInfo = "'İçeriği getir' ile okuyun (başka bir okuma sürüyor).";
            }
        }

        /// <summary>Seçili DP'nin SCCM'deki tüm alanları (SMS_DistributionPointInfo + SMS_DPStatusInfo).</summary>
        public List<KeyValuePair<string, string>> DpProps
        {
            get
            {
                var d = _selDp;
                if (d == null) return new List<KeyValuePair<string, string>>();
                var l = new List<KeyValuePair<string, string>>
                {
                    new KeyValuePair<string, string>("Sunucu", d.Server),
                    new KeyValuePair<string, string>("Site", d.SiteCode),
                    new KeyValuePair<string, string>("Tür", d.TypeText),
                    new KeyValuePair<string, string>("Durum", d.StateText),
                    new KeyValuePair<string, string>("İçerik: yüklü / devam / hata / bilinmiyor", d.Installed + " / " + d.InProgress + " / " + d.Failed + " / " + d.Unknown),
                    new KeyValuePair<string, string>("Son durum zamanı", d.LastStatusText),
                    new KeyValuePair<string, string>("DP grupları (" + d.GroupCount + ")", d.Groups),
                    new KeyValuePair<string, string>("NAL yolu", d.NalPath)
                };
                l.AddRange(d.Props.Where(kv => kv.Value.Length > 0));
                return l;
            }
        }

        private bool _dpIncludeOk;
        /// <summary>false: yalnız yüklenmemiş içerik (hata / devam / kaldırma); true: yüklü olanlar da.</summary>
        public bool DpIncludeOk { get { return _dpIncludeOk; } set { if (SetProperty(ref _dpIncludeOk, value) && _selDp != null && !IsBusy) LoadDpContent(); } }

        private string _dpContentInfo = "";
        public string DpContentInfo { get { return _dpContentInfo; } private set { SetProperty(ref _dpContentInfo, value); } }

        private void LoadDpContent()
        {
            var site = H.Site;
            var dp = _selDp;
            if (site == null || dp == null) return;
            bool all = _dpIncludeOk;
            DpContentInfo = dp.Server + " · içerik okunuyor...";
            Track(H.Jobs.StartSingle("DP içeriği: " + dp.Server, Module, ct => DpInventoryService.ContentOnDp(site, dp, all, ct), (rows, err, cancelled) =>
            {
                if (!ReferenceEquals(dp, _selDp)) return;
                if (rows == null) { DpContentInfo = cancelled ? Texts.Cancelled : "Okunamadı: " + err; return; }
                DpContent.Clear();
                foreach (var r in rows) DpContent.Add(r);
                int f = rows.Count(r => r.Group == DpState.Failed), ip = rows.Count(r => r.Group == DpState.InProgress), rm = rows.Count(r => r.Group == DpState.Removal);
                DpContentInfo = dp.Server + " · " + (all ? rows.Count + " içerik (yüklü " + rows.Count(r => r.Group == DpState.Success) + ") · " : "") +
                                "hatalı " + f + " · devam eden " + ip + " · kaldırma " + rm + (rows.Count == 0 && !all ? " — sorunlu içerik yok" : "") +
                                " · okundu " + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                CommandManager.InvalidateRequerySuggested();
            }));
        }

        /// <summary>Seçili DP'de, seçili (seçim yoksa görünen) satırlardaki HATALI içerikleri yeniden dağıt.</summary>
        private void RedistOnDp(object p)
        {
            var site = H.Site;
            var dp = _selDp;
            if (site == null || dp == null) return;
            var sel = (p as IList ?? new ArrayList()).OfType<DpStatusRow>().ToList();
            if (sel.Count == 0) sel = DpContent.ToList();
            var failed = sel.Where(r => r.State == 3).ToList();
            if (failed.Count == 0) { Ui.Info("Seçilen satırlarda 'Yükleme başarısız' içerik yok."); return; }
            Func<DpStatusRow, string> L = r => string.IsNullOrEmpty(r.PackageName) ? r.PackageId : r.PackageName + " (" + r.PackageId + ")";
            var c = ConfirmDialog.Show("DP'de yeniden dağıt (redist)", dp.Server, failed.Select(L).ToList(), "paket",
                failed.Count + " hatalı içerik bu DP'ye yeniden gönderilecek.", "Paket içerikleri bu DP'ye yeniden gönderilir (ağ trafiği oluşur).");
            if (c == null) return;
            bool dry = c.DryRun;
            DpContentInfo = dp.Server + " · " + failed.Count + " içerik yeniden dağıtılıyor" + (dry ? " [DRY-RUN]" : "") + "...";
            Track(H.Jobs.StartSingle("DP redist: " + dp.Server + " (" + failed.Count + ")", Module, ct =>
            {
                var scope = site.Scope();
                var total = new RedistResult();
                foreach (var r in failed)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var one = DpRedistService.Redistribute(site, r.PackageId, new List<DpStatusRow> { r }, dry, (line, ok) => WriteRedistLine(line, ok, dry), ct, scope, L(r));
                        total.Redistributed += one.Redistributed;
                        total.Errors += one.Errors;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { total.Errors++; WriteRedistLine(L(r) + " · " + dp.Server + ": " + ErrorText.Innermost(ex), false, dry); }
                }
                return total;
            }, (res, err, cancelled) =>
            {
                if (res == null) { DpContentInfo = cancelled ? Texts.Cancelled : "Redist yapılamadı: " + err; return; }
                DpContentInfo = dp.Server + " · redist" + (dry ? " [DRY-RUN]" : "") + ": " + res.Redistributed + " içerik" + (res.Errors > 0 ? ", " + res.Errors + " hata" : "") + " (ayrıntı: Redist sekmesi günlüğü)";
                H.Log(Module, dp.Server, "DP redist (DP bazında)" + (dry ? " [DRY-RUN]" : ""), res.Errors > 0 ? OpState.Warn : OpState.Ok, res.Redistributed + " içerik, " + res.Errors + " hata");
                if (!dry) Later(LoadDpContent);
            }));
        }

        private void ExportDps()
        {
            var rows = DpsView.Cast<DpDetailRow>().ToList();
            if (rows.Count == 0) { Ui.Info("Aktarılacak satır yok."); return; }
            var header = new[] { "DP", "Site", "Tür", "Durum", "Yüklü", "Devam", "Hata", "Bilinmiyor", "Son durum", "Grup sayısı", "DP grupları", "Açıklama", "NAL yolu" };
            var data = rows.Select(r => new[]
            {
                r.Server, r.SiteCode, r.TypeText, r.StateText, r.Installed.ToString(CultureInfo.InvariantCulture), r.InProgress.ToString(CultureInfo.InvariantCulture),
                r.Failed.ToString(CultureInfo.InvariantCulture), r.Unknown.ToString(CultureInfo.InvariantCulture), r.LastStatusText, r.GroupCount.ToString(CultureInfo.InvariantCulture),
                r.Groups, r.Description, r.NalPath
            }.Select(Cell).ToArray()).ToList();
            ExportXlsx(_selGroup != null ? "DP_grup_uyeleri" : "DP_listesi", header, data, _selGroup != null ? "Grup üyeleri" : "DP'ler");
        }

        private void ExportDpContent()
        {
            if (DpContent.Count == 0) { Ui.Info("Aktarılacak satır yok."); return; }
            var header = new[] { "Paket adı", "Paket ID", "Durum", "Son kopyalama", "Özet zamanı", "Kaynak sürüm", "DP" };
            var data = DpContent.Select(r => new[] { r.PackageName, r.PackageId, r.StateText, r.LastCopiedText, r.SummaryDateText, r.SourceVersion.ToString(CultureInfo.InvariantCulture), r.Server }
                .Select(Cell).ToArray()).ToList();
            ExportXlsx("DP_icerik_" + (_selDp != null ? _selDp.Server.Split('.')[0] : ""), header, data, "DP içeriği");
        }

        // =====================================================================
        //  REDIST DÖNGÜSÜ (redist.exe karşılığı)
        // =====================================================================

        public ObservableCollection<string> RedistLog { get; private set; }
        public ICommand StartRedistCommand { get; private set; }
        public ICommand StopRedistCommand { get; private set; }
        public ICommand OpenRedistLogCommand { get; private set; }
        public ICommand ClearRedistLogCommand { get; private set; }

        /// <summary>Paket ID'leri (virgül / boşluk / satır ile). Değerler ayarlarda saklanır.</summary>
        public string RedistPackages
        {
            get { return D.RedistPackages; }
            set
            {
                string v = string.Join(",", DpRedistService.ParsePackages(value));
                if (v == D.RedistPackages) { OnPropertyChanged("RedistPackages"); return; }
                D.RedistPackages = v;
                H.SaveSettings();
                OnPropertyChanged("RedistPackages");
                CommandManager.InvalidateRequerySuggested();
            }
        }

        public string RedistSleepMin
        {
            get { return D.RedistSleepMin.ToString(CultureInfo.InvariantCulture); }
            set
            {
                int n;
                if (int.TryParse((value ?? "").Trim(), out n) && n >= 1 && n <= 1440 && n != D.RedistSleepMin) { D.RedistSleepMin = n; H.SaveSettings(); }
                OnPropertyChanged("RedistSleepMin");
            }
        }

        public string RedistCount
        {
            get { return D.RedistCount.ToString(CultureInfo.InvariantCulture); }
            set
            {
                int n;
                if (int.TryParse((value ?? "").Trim(), out n) && n >= 1 && n <= 1000 && n != D.RedistCount) { D.RedistCount = n; H.SaveSettings(); }
                OnPropertyChanged("RedistCount");
            }
        }

        private string _redistState = "Durduruldu.";
        public string RedistState { get { return _redistState; } private set { SetProperty(ref _redistState, value); } }

        private void WriteRedistLine(string line, bool ok, bool dry)
        {
            DpLog.Write(DpRedistService.LogArea, (ok ? "" : "HATA: ") + line);
            string shown = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + (ok ? "" : "HATA: ") + line;
            H.Sink.Post(() =>
            {
                RedistLog.Insert(0, shown);
                while (RedistLog.Count > 2000) RedistLog.RemoveAt(RedistLog.Count - 1);
            });
            if (!dry && ok && line.IndexOf("yeniden dağıtıldı", StringComparison.Ordinal) >= 0)
            {
                int sep = line.IndexOf(" · ", StringComparison.Ordinal);
                H.Log(Module, sep > 0 ? line.Substring(0, sep) : "-", "DP redist", OpState.Ok, line);
            }
        }

        private void StartRedist()
        {
            var pkgs = DpRedistService.ParsePackages(D.RedistPackages);
            var bad = pkgs.Where(p => !DpMonitorService.IsPackageId(p)).ToList();
            if (bad.Count > 0) { Ui.Warn("Geçersiz Paket ID: " + string.Join(", ", bad)); return; }
            if (pkgs.Count == 0) { Ui.Info("En az bir Paket ID girin."); return; }
            RunRedist(pkgs, D.RedistSleepMin, D.RedistCount, 0, null);
        }

        // ---------- yarım kalan döngü (uygulama beklenmedik kapandıysa) ----------

        public ICommand ResumeRedistCommand { get; private set; }
        public ICommand DiscardRedistCommand { get; private set; }

        private RedistRunState _left;   // önceki çalışmadan kalan (bitmeden uygulama kapanmış) döngü
        private RedistRunState _run;    // şu an çalışan döngünün durumu (iş parçacığı günceller ve dosyaya yazar)

        /// <summary>Önceki çalışmadan kalan (bitmeden uygulama kapanmış) redist döngüsü.</summary>
        public bool HasInterruptedRedist { get { return !RedistRunning && _left != null && _left.Done < _left.Total; } }

        public string InterruptedRedistText
        {
            get
            {
                var r = _left;
                if (r == null) return "";
                string where;
                var next = r.NextRunTime;
                if (r.Cycle > 0) where = "döngü " + r.Cycle + " çalışırken kesildi (" + r.PkgDone + " paket işlenmişti; devamda kalan paketlerden sürer)";
                else if (next.HasValue) where = "sonraki döngü " + next.Value.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) +
                                                (next.Value > DateTime.Now ? " (devamda bu saat beklenir)" : " (saati geçti; devamda hemen çalışır)");
                else where = "sonraki döngü hemen çalışır";
                return "Yarım kalan redist döngüsü: " + r.Done + "/" + r.Total + " döngü tamamlanmış · " + where +
                       " · başlangıç " + r.Started + (string.IsNullOrEmpty(r.LastCycle) ? "" : ", son biten döngü " + r.LastCycle) +
                       " · paketler: " + r.Packages + ". Uygulama döngü bitmeden kapanmış.";
            }
        }

        private void InitRedistResume()
        {
            ResumeRedistCommand = new RelayCommand(() =>
            {
                var r = _left;
                if (r == null) return;
                var pkgs = DpRedistService.ParsePackages(r.Packages);
                if (pkgs.Count == 0 || pkgs.Any(x => !DpMonitorService.IsPackageId(x))) { Ui.Warn("Kayıtlı paket listesi geçersiz; döngü yeniden başlatılamaz."); return; }
                RunRedist(pkgs, r.SleepMin < 1 ? D.RedistSleepMin : r.SleepMin, r.Total, r.Done, r);
            }, () => H.Connected && HasInterruptedRedist);
            DiscardRedistCommand = new RelayCommand(() =>
            {
                DpLog.Write(DpRedistService.LogArea, "Yarım kalan döngü kullanıcı tarafından yok sayıldı: " + InterruptedRedistText);
                _left = null;
                RedistStateStore.Clear();
                RaiseRedistResume();
            }, () => HasInterruptedRedist);

            _left = RedistStateStore.Load();
            if (D.RedistRun != null)
            {
                // eski sürüm durumu ayar dosyasında tutuyordu: bir kez ayrı dosyaya taşınır
                if (_left == null) { _left = D.RedistRun; try { RedistStateStore.Save(_left); } catch { } }
                D.RedistRun = null;
                H.SaveSettings();
            }
            if (_left != null && (_left.Total < 1 || _left.Done >= _left.Total || string.IsNullOrWhiteSpace(_left.Packages))) { _left = null; RedistStateStore.Clear(); }
            if (_left != null)
            {
                // kanıt olarak günlüğe: döngü bitmeden süreç sonlanmış (çökme / dışarıdan kapatma / oturum kapanışı)
                DpLog.Write(DpRedistService.LogArea, "UYARI: önceki redist döngüsü bitmeden uygulama kapanmış (PID " + _left.Pid + ", " + _left.Done + "/" + _left.Total +
                                                     " döngü, son biten döngü " + (string.IsNullOrEmpty(_left.LastCycle) ? "-" : _left.LastCycle) +
                                                     (_left.NextRunTime.HasValue ? ", planlanan sonraki " + _left.NextRunTime.Value.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) : "") +
                                                     "). 'Kaldığı yerden devam' ile sürdürülebilir.");
                RedistState = "Yarım kalan döngü var — Redist sekmesinde 'Kaldığı yerden devam'.";
            }
        }

        private void RaiseRedistResume()
        {
            OnPropertyChanged("HasInterruptedRedist");
            OnPropertyChanged("InterruptedRedistText");
            CommandManager.InvalidateRequerySuggested();
        }

        /// <summary>
        /// Redist döngüsü. Bir döngüdeki geçici hata (SMS Provider'a o an ulaşılamaması, ağ kesintisi) döngüyü BİTİRMEZ: günlüğe yazılır,
        /// sonraki döngüde yeniden denenir.
        /// Durum (tamamlanan döngü, çalışan döngüde işlenen paket, sonraki döngünün planlanan saati) İŞ PARÇACIĞINDAN doğrudan ayrı bir dosyaya
        /// yazılır; arayüz donsa ya da uygulama çökse de kaybolmaz. "Kaldığı yerden devam" bu kayda göre sürer: bekleme sırasında kesildiyse
        /// planlanan saati bekler (saati geçtiyse hemen çalışır), döngü ortasında kesildiyse o döngüyü kalan paketlerden tamamlar.
        /// </summary>
        private void RunRedist(List<string> pkgs, int sleep, int total, int alreadyDone, RedistRunState resume)
        {
            var site = H.Site;
            if (site == null) return;
            int remaining = total - alreadyDone;
            if (remaining < 1) return;

            // kaldığı yerden: bekleme mi, yarım döngü mü?
            DateTime? waitUntil = null;
            int skipPkgs = 0;
            if (resume != null)
            {
                if (resume.Cycle == alreadyDone + 1 && resume.PkgDone > 0 && resume.PkgDone < pkgs.Count) skipPkgs = resume.PkgDone;
                else if (resume.Cycle == 0 && resume.NextRunTime.HasValue && resume.NextRunTime.Value > DateTime.Now) waitUntil = resume.NextRunTime.Value;
            }
            string resumeNote = resume == null ? "" :
                skipPkgs > 0 ? "\nDöngü " + (alreadyDone + 1) + " yarım kalmıştı: ilk " + skipPkgs + " paket atlanır, kalanlardan sürer." :
                waitUntil.HasValue ? "\nSonraki döngü kayıtlı saatte çalışır: " + waitUntil.Value.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) + "." :
                "\nSonraki döngü hemen çalışır" + (resume.NextRunTime.HasValue ? " (planlanan saat " + resume.NextRunTime.Value.ToString("dd.MM HH:mm", CultureInfo.InvariantCulture) + " geçmiş)" : "") + ".";
            double waitMin = waitUntil.HasValue ? (waitUntil.Value - DateTime.Now).TotalMinutes : 0;

            var c = ConfirmDialog.Show(resume != null ? "DP redist döngüsü (kaldığı yerden)" : "DP redist döngüsü",
                pkgs.Count + " paket · " + remaining + " döngü" + (alreadyDone > 0 ? " (" + alreadyDone + "/" + total + " tamamlanmıştı)" : "") + " · " + sleep + " dk arayla", pkgs, "paket",
                "Her döngüde bu paketlerin 'Yükleme başarısız' durumundaki DP'leri yeniden dağıtılır (RefreshNow).\nToplam süre en fazla ~" +
                FormatDuration(TimeSpan.FromMinutes(waitMin + (double)sleep * (remaining - 1))) + ". Döngü bu ekran açık kalmasa da uygulama açık olduğu sürece çalışır; 'Durdur' ile kesilir." + resumeNote,
                "Hatalı DP'lere paket içeriği yeniden gönderilir (ağ trafiği oluşur).");
            if (c == null) return;
            bool dry = c.DryRun;
            var state = new RedistRunState
            {
                Packages = string.Join(",", pkgs), Total = total, Done = alreadyDone, SleepMin = sleep, DryRun = dry,
                Started = resume != null ? resume.Started : DateTime.Now.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture),
                LastCycle = resume != null ? resume.LastCycle : "", Pid = System.Diagnostics.Process.GetCurrentProcess().Id,
                NextRun = waitUntil.HasValue ? RedistRunState.FormatTime(waitUntil.Value) : "", Cycle = 0, PkgDone = 0
            };
            _run = state;
            _left = null;
            try { RedistStateStore.Save(state); }
            catch (Exception ex) { WriteRedistLine("UYARI: redist durumu kaydedilemedi (kaldığı yerden devam çalışmayabilir): " + ErrorText.Innermost(ex), false, dry); }
            if (D.RedistRun != null) { D.RedistRun = null; H.SaveSettings(); }
            RaiseRedistResume();
            DpLog.Write(DpRedistService.LogArea, "===== Redist " + (resume != null ? "kaldığı yerden sürdü (" + alreadyDone + "/" + total + ")" : "başladı") + (dry ? " [DRY-RUN]" : "") + ": " +
                                                 state.Packages + " · " + remaining + " döngü · " + sleep + " dk · " + Environment.UserName + " =====");
            H.Log(Module, state.Packages, "DP redist döngüsü " + (resume != null ? "sürdürüldü" : "başladı") + (dry ? " [DRY-RUN]" : ""), OpState.Ok, remaining + " döngü, " + sleep + " dk");
            RedistState = "Başlıyor...";
            _redistJob = H.Jobs.StartSingle("DP redist döngüsü (" + pkgs.Count + " paket)", Module, ct =>
            {
                int sum = 0;
                // durum dosyası iş parçacığından yazılır (arayüze bağlı değil); yazılamazsa döngü sürer, günlüğe not düşülür
                bool persistWarned = false;
                Action persist = () =>
                {
                    try { RedistStateStore.Save(state); }
                    catch (Exception ex)
                    {
                        if (!persistWarned) { persistWarned = true; WriteRedistLine("UYARI: redist durumu kaydedilemedi: " + ErrorText.Innermost(ex), false, dry); }
                    }
                };
                // günlükte paket adı: "Ad (ID)"; ad okunamazsa ID (okunamaması döngüyü durdurmaz)
                var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try { names = PackageNames.Resolve(site, pkgs); } catch { }
                Func<string, string> L = id => PackageNames.Label(names, id);
                WriteRedistLine("Paketler: " + string.Join(", ", pkgs.Select(L)), true, dry);

                if (waitUntil.HasValue && waitUntil.Value > DateTime.Now)
                {
                    var wu = waitUntil.Value;
                    WriteRedistLine("Kaldığı yerden: döngü " + (alreadyDone + 1) + "/" + total + " kayıtlı saatte çalışacak: " + wu.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture), true, dry);
                    H.Sink.Post(() => RedistState = "Döngü " + alreadyDone + "/" + total + " bitmişti · sonraki (kayıtlı): " + wu.ToString("dd.MM HH:mm", CultureInfo.InvariantCulture));
                    var span = wu - DateTime.Now;
                    if (span > TimeSpan.Zero && ct.WaitHandle.WaitOne(span)) ct.ThrowIfCancellationRequested();
                }

                for (int i = alreadyDone + 1; i <= total; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    int cycle = i;
                    int skip = i == alreadyDone + 1 ? skipPkgs : 0;
                    state.Cycle = i; state.PkgDone = skip; state.NextRun = "";
                    persist();
                    H.Sink.Post(() => RedistState = "Döngü " + cycle + "/" + total + " çalışıyor...");
                    WriteRedistLine("==== Döngü " + i + "/" + total + (skip > 0 ? " (kaldığı yerden: ilk " + skip + " paket bu döngüde işlenmişti)" : "") + " ====", true, dry);
                    try
                    {
                        var scope = site.Scope();   // bağlantı hatası bu döngüyü atlatır, döngüyü bitirmez
                        for (int k = skip; k < pkgs.Count; k++)
                        {
                            ct.ThrowIfCancellationRequested();
                            var p = pkgs[k];
                            try
                            {
                                var failed = DpRedistService.FailedDps(site, p, scope);
                                if (failed.Count == 0) WriteRedistLine(L(p) + " · redist edilecek DP yok", true, dry);
                                else
                                {
                                    var r = DpRedistService.Redistribute(site, p, failed, dry, (line, ok) => WriteRedistLine(line, ok, dry), ct, scope, L(p));
                                    sum += r.Redistributed;
                                    WriteRedistLine(L(p) + " · " + r.Redistributed + " DP yeniden dağıtıldı" + (dry ? " [DRY-RUN]" : "") + (r.Errors > 0 ? ", " + r.Errors + " hata" : ""), r.Errors == 0, dry);
                                }
                            }
                            catch (OperationCanceledException) { throw; }
                            catch (Exception ex) { WriteRedistLine(L(p) + " · okunamadı: " + ErrorText.Innermost(ex), false, dry); }
                            state.PkgDone = k + 1;
                            persist();
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        WriteRedistLine("Döngü " + i + "/" + total + " yapılamadı (sonraki döngüde yeniden denenecek): " + ErrorText.Innermost(ex), false, dry);
                    }
                    state.Done = i; state.Cycle = 0; state.PkgDone = 0;
                    state.LastCycle = DateTime.Now.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
                    if (i == total) { persist(); break; }
                    var next = DateTime.Now.AddMinutes(sleep);
                    state.NextRun = RedistRunState.FormatTime(next);
                    persist();
                    H.Sink.Post(() => RedistState = "Döngü " + cycle + "/" + total + " bitti · sonraki: " + next.ToString("HH:mm", CultureInfo.InvariantCulture));
                    if (ct.WaitHandle.WaitOne(TimeSpan.FromMinutes(sleep))) ct.ThrowIfCancellationRequested();
                }
                return sum;
            }, (sum, err, cancelled) =>
            {
                string end = cancelled ? "Durduruldu (kullanıcı)." : err != null ? "Hata ile bitti: " + err : "Tamamlandı · toplam " + sum + " redist" + (dry ? " [DRY-RUN]" : "") + ".";
                RedistState = end + " " + DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture);
                DpLog.Write(DpRedistService.LogArea, "===== Redist bitti: " + end + " =====");
                H.Log(Module, state.Packages, "DP redist döngüsü bitti", err != null ? OpState.Fail : cancelled ? OpState.Warn : OpState.Ok, end);
                // normal bitiş (tamamlandı / durduruldu / hata): yarım kalan kayıt silinir
                if (ReferenceEquals(_run, state)) { _run = null; RedistStateStore.Clear(); }
                OnPropertyChanged("RedistRunning");
                RaiseRedistResume();
            });
            OnPropertyChanged("RedistRunning");
            RaiseRedistResume();
        }

        private static string FormatDuration(TimeSpan t)
        {
            return t.TotalHours >= 1 ? ((int)t.TotalHours) + " sa " + t.Minutes + " dk" : ((int)t.TotalMinutes) + " dk";
        }

        // =====================================================================
        //  DP'YE / DP GRUBUNA EKLE (şimdi ya da zamanlanmış)
        // =====================================================================

        public ObservableCollection<string> AddLog { get; private set; }
        public ObservableCollection<DpPickRow> Picks { get; private set; }
        public ICollectionView PicksView { get; private set; }
        public ObservableCollection<DpTaskRow> Tasks { get; private set; }

        public ICommand LoadPicksCommand { get; private set; }
        public ICommand CheckVisiblePicksCommand { get; private set; }
        public ICommand UncheckPicksCommand { get; private set; }
        public ICommand PickChangedCommand { get; private set; }
        public ICommand AddNowCommand { get; private set; }
        public ICommand ScheduleCommand { get; private set; }
        public ICommand RefreshTasksCommand { get; private set; }
        public ICommand DeleteTaskCommand { get; private set; }
        public ICommand RunTaskNowCommand { get; private set; }
        public ICommand PauseTaskCommand { get; private set; }
        public ICommand OpenAddLogCommand { get; private set; }

        private string _addPackages = "";
        public string AddPackages { get { return _addPackages; } set { if (SetProperty(ref _addPackages, value ?? "")) CommandManager.InvalidateRequerySuggested(); } }
        private List<string> AddPackageList { get { return DpRedistService.ParsePackages(_addPackages); } }

        private bool _kindDp;
        /// <summary>false: DP grubu, true: tek tek DP.</summary>
        public bool TargetIsDp
        {
            get { return _kindDp; }
            set { if (SetProperty(ref _kindDp, value)) { OnPropertyChanged("TargetIsGroup"); Picks.Clear(); _picksKind = null; OnPropertyChanged("PickText"); } }
        }
        public bool TargetIsGroup { get { return !_kindDp; } set { TargetIsDp = !value; } }

        private string _pickFilter = "";
        public string PickFilterText { get { return _pickFilter; } set { if (SetProperty(ref _pickFilter, value ?? "")) PicksView.Refresh(); } }
        private bool PickFilter(DpPickRow r)
        {
            if (r == null) return false;
            string f = _pickFilter.Trim();
            return f.Length == 0 || (r.Name ?? "").IndexOf(f, StringComparison.CurrentCultureIgnoreCase) >= 0 || (r.Info ?? "").IndexOf(f, StringComparison.CurrentCultureIgnoreCase) >= 0;
        }

        public string PickText
        {
            get
            {
                if (Picks.Count == 0) return _kindDp ? "DP listesi için 'Listeyi getir'." : "DP grupları için 'Listeyi getir'.";
                int n = Picks.Count(r => r.IsChecked);
                return Picks.Count + (_kindDp ? " DP" : " DP grubu") + " · " + n + " seçili";
            }
        }

        private string _picksKind;

        private void LoadPicks()
        {
            var site = H.Site;
            if (site == null) return;
            bool dp = _kindDp;
            Track(H.Jobs.StartSingle(dp ? "DP listesi" : "DP grupları", Module, ct =>
                dp ? DpDistributorService.LoadDps(site).Select(d => new DpPickRow { Id = d.NalPath, Name = d.Server, SiteCode = d.SiteCode, Info = d.SiteCode + (d.IsPullDp ? " · Pull DP" : "") }).ToList()
                   : DpDistributorService.LoadGroups(site).Select(g => new DpPickRow { Id = g.GroupId, Name = g.Name, SiteCode = "", Info = g.MemberCount + " DP" + (g.Description.Length > 0 ? " · " + g.Description : "") }).ToList(),
                (list, err, cancelled) =>
                {
                    if (list == null) { if (err != null) Ui.Error("Liste okunamadı: " + err); return; }
                    if (dp != _kindDp) return;
                    var keep = new HashSet<string>(Picks.Where(r => r.IsChecked).Select(r => r.Id), StringComparer.OrdinalIgnoreCase);
                    Picks.Clear();
                    foreach (var r in list) { r.IsChecked = keep.Contains(r.Id); Picks.Add(r); }
                    _picksKind = dp ? DpTask.KindDp : DpTask.KindGroup;
                    OnPropertyChanged("PickText");
                }));
        }

        // ---------- zamanlama ----------

        public IList<string> ModeItems { get { return new[] { "Bir kez", "Her gün", "N saatte bir" }; } }
        private int _mode;
        public int ModeIndex { get { return _mode; } set { if (SetProperty(ref _mode, value)) OnPropertyChanged("ShowHours"); } }
        public bool ShowHours { get { return _mode == 2; } }

        private DateTime? _date;
        public DateTime? StartDate { get { return _date; } set { SetProperty(ref _date, value); } }
        private string _time;
        public string StartTimeText { get { return _time; } set { SetProperty(ref _time, (value ?? "").Trim()); } }
        private string _hours = "24";
        public string IntervalHoursText { get { return _hours; } set { SetProperty(ref _hours, (value ?? "").Trim()); } }

        private DateTime? ParseStart(out string error)
        {
            error = null;
            TimeSpan ts;
            if (!_date.HasValue) { error = "Başlangıç tarihi seçin."; return null; }
            if (!TimeSpan.TryParseExact(_time ?? "", new[] { @"hh\:mm", @"h\:mm" }, CultureInfo.InvariantCulture, out ts) || ts.TotalHours >= 24)
            { error = "Saat SS:dd biçiminde olmalı (ör. 23:00)."; return null; }
            var at = _date.Value.Date + ts;
            if (_mode == 0 && at <= DateTime.Now.AddMinutes(1)) { error = "Bir kezlik görevin zamanı ileride olmalı (" + at.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) + " geçmiş)."; return null; }
            return at;
        }

        private void WriteAddLine(string line, bool ok)
        {
            DpLog.Write(DpDistributorService.LogArea, (ok ? "" : "HATA: ") + line);
            string shown = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + (ok ? "" : "HATA: ") + line;
            H.Sink.Post(() => { AddLog.Insert(0, shown); while (AddLog.Count > 1000) AddLog.RemoveAt(AddLog.Count - 1); });
        }

        private DpTask BuildTask()
        {
            var site = H.Site;
            return new DpTask
            {
                Id = Guid.NewGuid().ToString("N"),
                PackageIds = AddPackageList,
                TargetKind = _kindDp ? DpTask.KindDp : DpTask.KindGroup,
                Targets = Picks.Where(r => r.IsChecked).Select(r => new DpTarget { Id = r.Id, Name = r.Name, SiteCode = r.SiteCode }).ToList(),
                Mode = _mode == 1 ? DpTask.ModeDaily : _mode == 2 ? DpTask.ModeHours : DpTask.ModeOnce,
                Server = site.Server,
                SiteCode = site.SiteCode,
                CreatedBy = Environment.UserName,
                Created = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            };
        }

        private void AddOrSchedule(bool now)
        {
            var site = H.Site;
            if (site == null) return;
            var pkgs = AddPackageList;
            var bad = pkgs.Where(p => !DpMonitorService.IsPackageId(p)).ToList();
            if (bad.Count > 0) { Ui.Warn("Geçersiz Paket ID: " + string.Join(", ", bad)); return; }
            if (_picksKind != (_kindDp ? DpTask.KindDp : DpTask.KindGroup)) { Ui.Info("Önce hedef listesini getirip seçim yapın."); return; }
            var task = BuildTask();
            if (task.Targets.Count == 0) { Ui.Info("En az bir hedef seçin."); return; }

            string when = "Şimdi";
            if (!now)
            {
                string e;
                var at = ParseStart(out e);
                if (at == null) { Ui.Warn(e); return; }
                int hrs;
                if (_mode == 2 && (!int.TryParse(_hours, out hrs) || hrs < 1 || hrs > 168)) { Ui.Warn("Saat aralığı 1-168 olmalı."); return; }
                task.Start = at.Value.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture);
                if (_mode == 2) task.IntervalHours = int.Parse(_hours, CultureInfo.InvariantCulture);
                task.Normalize();
                when = task.ScheduleText;
            }
            task.Normalize();

            // paket adlarını oku (onay penceresi, görev listesi ve günlükte ad görünsün), sonra onaya geç
            string whenText = when;
            Track(H.Jobs.StartSingle("Paket adları", Module, ct => PackageNames.Resolve(site, task.PackageIds), (names, err, cancelled) =>
            {
                if (cancelled) return;
                if (names != null) foreach (var kv in names) task.PackageNames[kv.Key] = kv.Value;
                Later(() => ConfirmAdd(site, task, now, whenText));
            }));
        }

        private void ConfirmAdd(SmsSite site, DpTask task, bool now, string when)
        {
            var pairs = new List<string>();
            foreach (var p in task.PackageIds) foreach (var t in task.Targets) pairs.Add(PackageNames.Label(task.PackageNames, p) + " → " + t.Name);
            string kind = task.TargetKind == DpTask.KindDp ? "DP" : "DP grubu";
            string extra = "Paketler: " + task.PackagesText + "\n" + kind + ": " + string.Join(", ", task.Targets.Select(t => t.Name)) + "\nZaman: " + when +
                           (now ? "" : "\n\nGörev UYGULAMA İÇİNDE, uygulamanın çalıştığı hesapla (" + Environment.UserDomainName + "\\" + Environment.UserName + ") çalışır. " +
                                       "SccmTool o saatte açık olmalı (ekran kilitli olabilir). Uygulama kapalı ya da bilgisayar uykudaysa o çalışma kaçırılır ve sonradan yapılmaz. " +
                                       "Zaten ekli olanlar her çalışmada atlanır.");
            var c = ConfirmDialog.Show(now ? "Paketi " + kind + "'na ekle" : "Zamanlanmış DP ekleme görevi", task.PackagesText + " → " + task.TargetText, pairs, "paket → hedef", extra,
                "Paket içeriği hedef DP'lere gönderilir (ağ trafiği oluşur). Büyük paketler için mesai dışı saat önerilir.");
            if (c == null) return;

            if (now || c.DryRun)
            {
                bool dry = c.DryRun;
                if (!now) WriteAddLine("[DRY-RUN] Görev oluşturulmadı; şu an çalışsaydı yapılacaklar hesaplanıyor (" + when + ")", true);
                WriteAddLine("== " + (dry ? "[DRY-RUN] " : "") + "Ekleme başladı: " + task.PackagesText + " → " + task.TargetText + " ==", true);
                Track(H.Jobs.StartSingle("DP ekleme: " + task.PackagesText, Module, ct => DpDistributorService.Execute(site, task, dry, WriteAddLine, ct), (res, err, cancelled) =>
                {
                    string end = res != null ? res.Summary : cancelled ? Texts.Cancelled : "Hata: " + err;
                    WriteAddLine("== Bitti" + (dry ? " [DRY-RUN]" : "") + ": " + end + " ==", res != null && res.Errors == 0);
                    H.Log(Module, task.PackagesText, "DP ekleme" + (dry ? " [DRY-RUN]" : ""), res == null ? OpState.Fail : res.Errors > 0 ? OpState.Warn : OpState.Ok, task.TargetText + " · " + end);
                    H.Status("DP ekleme" + (dry ? " [DRY-RUN]" : "") + ": " + end);
                }));
                return;
            }

            D.Tasks.Add(task);
            H.SaveSettings();
            WriteAddLine("Görev oluşturuldu: " + task.PackagesText + " → " + task.TargetText + " · " + when, true);
            H.Log(Module, task.PackagesText, "DP ekleme görevi oluştur", OpState.Ok, task.TargetText + " · " + when);
            H.Status("Zamanlanmış görev oluşturuldu: " + when + " (uygulama o saatte açık olmalı)");
            RefreshTasks();
        }

        // ---------- görev listesi ----------

        private DpTaskRow _selTask;
        public DpTaskRow SelectedTask { get { return _selTask; } set { if (SetProperty(ref _selTask, value)) CommandManager.InvalidateRequerySuggested(); } }

        /// <summary>Listeyi ayarlardan yeniler; eski görevlerde eksik paket adları (aynı sitedeyse) arka planda bir kez okunur.</summary>
        private void RefreshTasks()
        {
            FillTasks();
            var site = H.Site;
            if (site == null || IsBusy) return;
            var need = D.Tasks.Where(t => !t.HasAllNames && string.Equals(site.SiteCode, t.SiteCode, StringComparison.OrdinalIgnoreCase))
                              .Select(t => new { t.Id, Ids = t.PackageIds.ToList() }).ToList();
            if (need.Count == 0) return;
            Track(H.Jobs.StartSingle("Görev paket adları", Module, ct => need.ToDictionary(n => n.Id, n => PackageNames.Resolve(site, n.Ids)), (map, err, cancelled) =>
            {
                if (map == null) return;
                foreach (var t in D.Tasks)
                {
                    Dictionary<string, string> n;
                    if (map.TryGetValue(t.Id, out n)) foreach (var kv in n) t.PackageNames[kv.Key] = kv.Value;
                }
                H.SaveSettings();
                FillTasks();
            }));
        }

        private void FillTasks()
        {
            string keep = _selTask != null ? _selTask.Task.Id : null;
            Tasks.Clear();
            foreach (var t in D.Tasks)
            {
                var next = t.NextSlot();
                bool running = _runningTaskId == t.Id;
                Tasks.Add(new DpTaskRow
                {
                    Task = t,
                    State = running ? "Çalışıyor" : t.Paused ? "Duraklatıldı" : t.Finished ? "Tamamlandı" : "Bekliyor",
                    Next = t.Paused || t.Finished ? "-" : next.HasValue ? next.Value.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) : "-",
                    Last = t.LastResult,
                    Kind = running ? "warn" : t.LastResult.Length > 0 && !t.LastOk ? "fail" : t.Paused || t.Finished ? "muted" : ""
                });
            }
            _selTask = keep != null ? Tasks.FirstOrDefault(r => r.Task.Id == keep) : null;
            OnPropertyChanged("SelectedTask");
            OnPropertyChanged("SchedulerInfo");
            CommandManager.InvalidateRequerySuggested();
        }

        private void DeleteTask()
        {
            var r = _selTask;
            if (r == null) return;
            if (_runningTaskId == r.Task.Id) { Ui.Info("Görev şu an çalışıyor; bitince silebilirsiniz."); return; }
            if (!Ui.Confirm("Zamanlanmış görev silinsin mi?\n\n" + r.Packages + " → " + r.Targets + "\n" + r.Schedule +
                            "\n\n(Daha önce eklenmiş paketler DP'lerden kaldırılmaz.)")) return;
            D.Tasks.RemoveAll(t => t.Id == r.Task.Id);
            H.SaveSettings();
            WriteAddLine("Görev silindi: " + r.Packages + " → " + r.Targets + " · " + r.Schedule, true);
            H.Log(Module, r.Packages, "DP ekleme görevi sil", OpState.Ok, r.Targets + " · " + r.Schedule);
            FillTasks();
        }

        private void TogglePause()
        {
            var r = _selTask;
            if (r == null) return;
            r.Task.Paused = !r.Task.Paused;
            H.SaveSettings();
            WriteAddLine("Görev " + (r.Task.Paused ? "duraklatıldı" : "sürdürüldü") + ": " + r.Packages + " → " + r.Targets, true);
            H.Log(Module, r.Packages, "DP ekleme görevi " + (r.Task.Paused ? "duraklat" : "sürdür"), OpState.Ok, r.Targets);
            FillTasks();
        }

        private void RunTaskNow()
        {
            var r = _selTask;
            if (r == null) return;
            if (SchedRunning) { Ui.Info("Başka bir zamanlanmış görev çalışıyor; bitince tekrar deneyin."); return; }
            if (!Ui.Confirm("Görev şimdi çalıştırılsın mı? (Zamanlamayı beklemeden; paketler hedeflere eklenir, zaten ekli olanlar atlanır.)\n\n" +
                            r.Packages + " → " + r.Targets + "\n\nSıradaki planlı çalışma değişmez.")) return;
            RunTask(r.Task, null, true);
        }

        // =====================================================================
        //  UYGULAMA İÇİ ZAMANLAYICI
        //  Uygulama "farklı kullanıcı olarak" (T1) açıldığı için Windows Görev Zamanlayıcı kullanılmaz: orada görev T1 adına
        //  kaydedilir ve T1'in etkileşimli oturumu olmadığından çalışmaz. Bu zamanlayıcı uygulama açıkken 30 sn'de bir bakar,
        //  zamanı gelen görevi uygulamanın kendi kimliğiyle (T1) çalıştırır. Uygulama kapalı / bilgisayar uykudayken geçen
        //  zamanlar "KAÇIRILDI" olarak işaretlenir ve sonradan çalıştırılmaz (gündüz ağ yükü oluşmasın).
        // =====================================================================

        private DispatcherTimer _sched;
        private JobInfo _schedJob;
        private string _runningTaskId;
        /// <summary>Planlı zamandan bu kadar sonrasına kadar hâlâ çalıştırılır (kısa uyku / yoğunluk payı); sonrası kaçırılmış sayılır.</summary>
        private static readonly TimeSpan Grace = TimeSpan.FromMinutes(10);

        private bool SchedRunning { get { return _schedJob != null && _schedJob.IsRunning; } }

        private void InitScheduler()
        {
            _sched = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            _sched.Tick += (s, e) =>
            {
                try { SchedulerTick(); }
                catch (Exception ex) { DiagLog.Write("Zamanlayıcı (DP ekleme) kontrolü", ex); }   // 30 sn'de bir: hata iletişim kutusu yağdırmasın
            };
            _sched.Start();
            Later(SchedulerTick);   // açılışta: kapalıyken geçen zamanlar işaretlensin
        }

        public string SchedulerInfo
        {
            get
            {
                var now = DateTime.Now;
                var next = D.Tasks.Where(t => !t.Paused).Select(t => t.NextSlot()).Where(x => x.HasValue).Select(x => x.Value).OrderBy(x => x).FirstOrDefault();
                return "Zamanlanmış görevler UYGULAMA İÇİNDE çalışır: SccmTool o saatte açık olmalı (ekran kilitli olabilir). " +
                       (next != default(DateTime) ? "Sıradaki: " + next.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) + ". " : "") +
                       "Bilgisayar uyku / hazırda bekletme ayarlarına dokunulmaz; uykudayken geçen zaman kaçırılmış sayılır.";
            }
        }

        private void SchedulerTick()
        {
            var now = DateTime.Now;
            bool changed = false;
            foreach (var t in D.Tasks.ToList())
            {
                if (t.Paused) continue;
                var due = t.NextSlot();
                if (!due.HasValue || due.Value > now) continue;
                if (now - due.Value > Grace)
                {
                    // kapalıyken / uykudayken geçen tüm zamanlar: sonradan çalıştırılmaz, işaretlenir
                    var first = due.Value;
                    var last = due.Value;
                    int missed = 0;
                    while (true)
                    {
                        missed++;
                        t.LastSlot = DpTask.Format(last);
                        var n = t.NextSlot();
                        if (!n.HasValue || n.Value > now || now - n.Value <= Grace) break;
                        last = n.Value;
                    }
                    string when = missed == 1 ? last.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)
                                              : missed + " çalışma (" + first.ToString("dd.MM HH:mm", CultureInfo.InvariantCulture) + " – " + last.ToString("dd.MM HH:mm", CultureInfo.InvariantCulture) + ")";
                    t.LastOk = false;
                    t.LastResult = now.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) + " · KAÇIRILDI · planlı " + when + " — uygulama kapalı ya da bilgisayar uykudaydı";
                    WriteAddLine("[Zamanlanmış] KAÇIRILDI: " + t.PackagesText + " → " + t.TargetText + " · planlı " + when + " (sonradan çalıştırılmadı)", false);
                    H.Log(Module, t.PackagesText, "DP ekleme görevi kaçırıldı", OpState.Warn, t.TargetText + " · planlı " + when);
                    changed = true;
                    due = t.NextSlot();
                    if (!due.HasValue || due.Value > now) continue;
                }
                if (SchedRunning) continue;   // aynı anda tek görev; sıradaki bir sonraki bakışta
                RunTask(t, due.Value, false);
            }
            if (changed) { H.SaveSettings(); FillTasks(); }
        }

        /// <summary>Görevi uygulamanın kimliğiyle çalıştırır. slot: planlı zaman (elle çalıştırmada null; sıradaki plan değişmez).</summary>
        private void RunTask(DpTask t, DateTime? slot, bool manual)
        {
            if (slot.HasValue) t.LastSlot = DpTask.Format(slot.Value);   // önce işaretle: tekrar başlatılmasın
            SmsSite site;
            var cur = H.Site;
            if (cur != null && string.Equals(cur.Server, t.Server, StringComparison.OrdinalIgnoreCase) && string.Equals(cur.SiteCode, t.SiteCode, StringComparison.OrdinalIgnoreCase)) site = cur;
            else if (System.Text.RegularExpressions.Regex.IsMatch(t.Server ?? "", "^[A-Za-z0-9][A-Za-z0-9._-]*$") && System.Text.RegularExpressions.Regex.IsMatch(t.SiteCode ?? "", "^[A-Za-z0-9]{3}$"))
                site = new SmsSite(t.Server, t.SiteCode);
            else
            {
                t.LastOk = false;
                t.LastResult = DateTime.Now.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) + " · HATA · görevde geçersiz SMS Provider / site";
                H.SaveSettings();
                FillTasks();
                return;
            }
            string tag = manual ? "[Elle]" : "[Zamanlanmış]";
            _runningTaskId = t.Id;
            H.SaveSettings();
            FillTasks();
            WriteAddLine("== " + tag + " başladı: " + t.PackagesText + " → " + t.TargetText + (slot.HasValue ? " · planlı " + slot.Value.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) : "") +
                         " · " + Environment.UserName + " ==", true);
            _schedJob = H.Jobs.StartSingle("Zamanlanmış DP ekleme: " + t.PackagesText, Module, ct => DpDistributorService.Execute(site, t, false, WriteAddLine, ct), (res, err, cancelled) =>
            {
                _runningTaskId = null;
                string end = res != null ? res.Summary : cancelled ? Texts.Cancelled : "Hata: " + err;
                t.LastOk = res != null && res.Errors == 0;
                t.LastResult = DateTime.Now.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) + " · " + (t.LastOk ? "OK" : "HATA") + " · " + (manual ? "elle · " : "") + end;
                WriteAddLine("== " + tag + " bitti: " + end + " ==", t.LastOk);
                H.Log(Module, t.PackagesText, "DP ekleme " + tag, res == null ? OpState.Fail : res.Errors > 0 ? OpState.Warn : OpState.Ok, t.TargetText + " · " + end);
                H.Status("Zamanlanmış DP ekleme " + (t.LastOk ? "tamamlandı" : "hatayla bitti") + ": " + end);
                H.SaveSettings();
                FillTasks();
            });
        }

        /// <summary>Kapanışta uyarı için: bekleyen zamanlanmış görevler / çalışan redist döngüsü (yoksa boş).</summary>
        public string PendingWorkText
        {
            get
            {
                var parts = new List<string>();
                int pending = D.Tasks.Count(t => !t.Paused && t.NextSlot().HasValue);
                if (pending > 0)
                {
                    var next = D.Tasks.Where(t => !t.Paused).Select(t => t.NextSlot()).Where(x => x.HasValue).Min();
                    parts.Add(pending + " zamanlanmış DP ekleme görevi bekliyor (sıradaki: " + next.Value.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture) + ")");
                }
                if (RedistRunning) parts.Add("Redist döngüsü çalışıyor");
                return string.Join("\n", parts);
            }
        }
    }
}

using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows.Data;
using System.Windows.Input;
using SccmTool.Core;

namespace SccmTool.App
{
    /// <summary>SUG Deploy sekmesindeki koleksiyon satırı.</summary>
    public sealed class DeployColRow : ObservableObject
    {
        private bool _checked;
        public DeployCollection Col { get; private set; }
        public DeployColRow(DeployCollection c) { Col = c; }
        public bool IsChecked { get { return _checked; } set { SetProperty(ref _checked, value); } }

        public string Id { get { return Col.CollectionID; } }
        public string Name { get { return Col.Name; } }
        public int Members { get { return Col.MemberCount; } }
        public string TypeText { get { return Col.TypeText; } }
        public int DepCount { get { return Col.Deps.Count; } }
        public string Cached { get { return Col.Cached; } }

        // seçili SUG'a göre (Refresh ile güncellenir)
        public string Deployed { get; private set; }
        public string DeployedDate { get; private set; }
        public string Shape { get; private set; }
        public string Last { get; private set; }
        public string Kind { get; private set; }

        public void Refresh(uint sugId)
        {
            var m = SugDeployService.ForSug(Col, sugId);
            Deployed = m != null ? "Evet" : string.IsNullOrEmpty(Col.DeploymentsRefreshed) ? "?" : "Hayır";
            DeployedDate = m != null ? m.CreatedText : "";
            Shape = m != null ? m.Shape : "";
            var d0 = Col.Deps.FirstOrDefault();
            Last = d0 != null ? d0.CreatedText + " - " + d0.SugName : "";
            Kind = m != null ? "ok" : Col.CollectionType != 2 ? "muted" : "";
            foreach (var p in new[] { "Deployed", "DeployedDate", "Shape", "Last", "Kind", "DepCount", "Name", "Members" }) OnPropertyChanged(p);
        }
    }

    /// <summary>
    /// Dağıtımlar: (1) Dağıtım İzleme — konsoldaki Monitoring > Deployments karşılığı (SALT OKUR, SMS Provider WMI);
    /// (2) SUG Deploy — DeployControl.ps1'in uygulamaya taşınmış hâli (SMS_UpdateGroupAssignment oluşturur; onay + DRY-RUN + işlem kaydı).
    /// </summary>
    public sealed class DeploymentsViewModel : ScreenViewModel
    {
        public override string Title { get { return "Dağıtımlar"; } }
        public override string Glyph { get { return ""; } }

        private JobInfo _job;
        public bool IsBusy { get { return _job != null && _job.IsRunning; } }

        private int _tab;
        public int TabIndex { get { return _tab; } set { if (SetProperty(ref _tab, value)) OnActivated(); } }

        public DeploymentsViewModel()
        {
            Summaries = new ObservableCollection<DeploymentSummaryRow>();
            SummariesView = CollectionViewSource.GetDefaultView(Summaries);
            SummariesView.Filter = SummaryFilter;
            SummariesView.SortDescriptions.Add(new SortDescription("DeploymentTime", ListSortDirection.Descending));
            Assets = new ObservableCollection<DeploymentAssetRow>();
            AssetsView = CollectionViewSource.GetDefaultView(Assets);
            AssetsView.Filter = AssetFilter;
            AssetsView.SortDescriptions.Add(new SortDescription("Status", ListSortDirection.Descending));

            Sugs = new ObservableCollection<SugInfo>();
            Cols = new ObservableCollection<DeployColRow>();
            ColsView = CollectionViewSource.GetDefaultView(Cols);
            ColsView.Filter = ColFilter;
            ColsView.SortDescriptions.Add(new SortDescription("Name", ListSortDirection.Ascending));
            History = new ObservableCollection<SugAssignment>();
            LogLines = new ObservableCollection<string>();

            Func<bool> idle = () => !IsBusy && H.Connected;
            RefreshSummariesCommand = new RelayCommand(LoadSummaries, () => idle() && (_serverQuery ?? "").Trim().Length >= DeploymentMonitorService.MinQueryLength);
            LoadAssetsCommand = new RelayCommand(LoadAssets, () => idle() && _selSummary != null && _selSummary.CanDrill);
            SummarizeCommand = new RelayCommand(Summarize, p => H.Connected && !Summarizing && Summaries.Count > 0);
            FindDeviceCommand = new RelayCommand(FindDevice, () => idle() && !string.IsNullOrWhiteSpace(_deviceQuery));
            AssetsToTargetsCommand = new RelayCommand(p => ToTargets(Picked(p)));
            AssetsToScCommand = new RelayCommand(p => { var h = Picked(p); if (h.Count > 0) H.Main.OpenSoftwareCenter(h, false); });
            CopyAssetsCommand = new RelayCommand(p => CopyRows(p));
            CopyAssetHostsCommand = new RelayCommand(p =>
            {
                var h = Picked(p);
                if (h.Count == 0) { Ui.Info("Kopyalanacak cihaz yok."); return; }
                Ui.CopyText(string.Join("\r\n", h));
                H.Status(h.Count + " cihaz adı panoya kopyalandı.");
            });
            SetAssetFilterCommand = new RelayCommand(p => AssetStatusFilter = Convert.ToString(p, CultureInfo.InvariantCulture) ?? "");

            LoadSugsCommand = new RelayCommand(() => LoadSugs(null), idle);
            AddIdsCommand = new RelayCommand(AddIds, () => idle() && !string.IsNullOrWhiteSpace(_idsText));
            AddAllCommand = new RelayCommand(AddAll, idle);
            RefreshDeploymentsCommand = new RelayCommand(() => RefreshAssignments(null), () => idle() && Cols.Count > 0);
            RemoveFromCacheCommand = new RelayCommand(RemoveChecked, () => !IsBusy && Cols.Any(c => c.IsChecked));
            CheckVisibleCommand = new RelayCommand(() => SetChecked(true));
            CheckChangedCommand = new RelayCommand(NotifyChecked);
            UncheckAllCommand = new RelayCommand(() => SetChecked(false));
            DefaultsCommand = new RelayCommand(() => ApplySettings(new SugDeploySettings()));
            DeployCommand = new RelayCommand(Deploy, () => idle() && _selSug != null && Cols.Any(c => c.IsChecked));
            DeleteDeploymentsCommand = new RelayCommand(DeleteDeployments, p => idle() && _selCol != null);
            OpenLogCommand = new RelayCommand(() => Ui.OpenLocalFile(SugDeployService.LogFile), () => System.IO.File.Exists(SugDeployService.LogFile));

            RefreshCurrentCommand = new RelayCommand(() => { if (_tab == 0) LoadSummaries(); else RefreshAssignments(null); }, idle);
            ExportSummariesCommand = new RelayCommand(ExportSummaries, () => Summaries.Count > 0);
            ExportAssetsCommand = new RelayCommand(ExportAssets, () => Assets.Count > 0);

            ApplySettings(new SugDeploySettings());

            _siteKey = SiteKey();
            H.SiteChanged += (s, e) => OnSiteChanged();
        }

        public ICommand RefreshCurrentCommand { get; private set; }
        public ICommand ExportSummariesCommand { get; private set; }
        public ICommand ExportAssetsCommand { get; private set; }

        /// <summary>
        /// İş bittikten SONRA çalıştırır. StartSingle geri çağrısı içindeyken iş hâlâ "çalışıyor" sayılır (IsBusy = true);
        /// zincirleme okumalar (ör. koleksiyon ekledikten sonra deploy bilgisini yenileme) bu yüzden sessizce atlanıyordu.
        /// </summary>
        private static void Later(Action a)
        {
            System.Windows.Application.Current.Dispatcher.BeginInvoke(a, System.Windows.Threading.DispatcherPriority.Background);
        }

        private string _siteKey;
        private static string SiteKey() { var s = AppHost.Current.Site; return s != null ? s.ToString() : ""; }

        /// <summary>Başka bir siteye bağlanılınca önceki sitenin dağıtımları / SUG'ları / koleksiyon cache'i ekranda kalmasın.</summary>
        private void OnSiteChanged()
        {
            string k = SiteKey();
            if (k == _siteKey) return;
            _siteKey = k;
            _lastQuery = "";
            _deployLoaded = false;
            SelectedSummary = null;
            Summaries.Clear();
            Assets.Clear();
            _assetsFor = "";
            SummarizeText = "";
            _assetsNoSuccess = false;
            RefreshAssetView();
            AssetInfo = "";
            MonitorInfo = QueryHint;
            SelectedCol = null;
            SelectedSug = null;
            Sugs.Clear();
            Cols.Clear();
            History.Clear();
            UpdateColInfo();
            if (H.Connected && H.Main != null && ReferenceEquals(H.Main.CurrentScreen, this)) Later(OnActivated);
        }

        public override void OnActivated()
        {
            if (!H.Connected) return;
            if (_tab == 1 && !_deployLoaded && !IsBusy) InitDeploy();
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
                // meşgulken sekme değiştirildiyse o sekmenin ilk yüklemesi şimdi yapılır (yüklemeler bir kez denenir; döngü olmaz)
                if (!IsBusy && H.Main != null && ReferenceEquals(H.Main.CurrentScreen, this)) OnActivated();
            }));
        }

        // =====================================================================
        //  DAĞITIM İZLEME (salt okur)
        // =====================================================================

        private string _search = "", _monitorInfo = QueryHint, _assetInfo = "", _deviceQuery = "", _serverQuery = "", _lastQuery = "";

        private const string QueryHint = "Tüm dağıtımlar çekilmez: yazılım / güncelleme grubu / koleksiyon adının bir parçasını ya da Koleksiyon / Deployment / Paket / Assignment ID'yi yazıp Getir'e (Enter) basın.";

        /// <summary>SMS Provider'a gönderilen arama metni (en az 2 karakter). Sonuçlar ayrıca "Sonuçlarda süz" ile yerelde süzülebilir.</summary>
        public string ServerQuery { get { return _serverQuery; } set { if (SetProperty(ref _serverQuery, value ?? "")) CommandManager.InvalidateRequerySuggested(); } }
        private int _typeFilter, _statusFilter, _intentFilter;
        private DeploymentSummaryRow _selSummary;
        private string _assetSearch = "", _assetStatus = "";
        private bool _deviceMode;

        public ObservableCollection<DeploymentSummaryRow> Summaries { get; private set; }
        public ICollectionView SummariesView { get; private set; }
        public ObservableCollection<DeploymentAssetRow> Assets { get; private set; }
        public ICollectionView AssetsView { get; private set; }

        public string[] TypeFilters { get { return new[] { "Tüm türler", "Uygulama", "Güncelleme grubu", "Paket", "Task Sequence", "Baseline", "Diğer" }; } }
        public string[] StatusFilters { get { return new[] { "Tüm durumlar", "Hatası olan", "Devam eden olan", "Bilinmeyen olan", "Tamamı başarılı" }; } }
        public string[] IntentFilters { get { return new[] { "Zorunlu + isteğe bağlı", "Yalnız zorunlu", "Yalnız isteğe bağlı" }; } }

        public string Search { get { return _search; } set { if (SetProperty(ref _search, value ?? "")) RefreshSummaryView(); } }
        public int TypeFilter { get { return _typeFilter; } set { if (SetProperty(ref _typeFilter, value)) RefreshSummaryView(); } }
        public int StatusFilter { get { return _statusFilter; } set { if (SetProperty(ref _statusFilter, value)) RefreshSummaryView(); } }
        public int IntentFilter { get { return _intentFilter; } set { if (SetProperty(ref _intentFilter, value)) RefreshSummaryView(); } }
        public string MonitorInfo { get { return _monitorInfo; } private set { SetProperty(ref _monitorInfo, value); } }

        public DeploymentSummaryRow SelectedSummary
        {
            get { return _selSummary; }
            set { if (SetProperty(ref _selSummary, value)) { OnPropertyChanged("SelectedTitle"); CommandManager.InvalidateRequerySuggested(); } }
        }
        public string SelectedTitle
        {
            get
            {
                var s = _selSummary;
                if (s == null) return "Bir dağıtım seçin (çift tıklama cihaz durumunu getirir).";
                return s.TypeText + ": " + s.Name + "  →  " + s.CollectionName + " (" + s.CollectionId + ")  ·  " + s.IntentText +
                       (s.CanDrill ? "" : "  ·  bu tür için cihaz ayrıntısı yok");
            }
        }

        public string DeviceQuery { get { return _deviceQuery; } set { if (SetProperty(ref _deviceQuery, value ?? "")) CommandManager.InvalidateRequerySuggested(); } }
        public string AssetSearch { get { return _assetSearch; } set { if (SetProperty(ref _assetSearch, value ?? "")) RefreshAssetView(); } }
        public string AssetStatusFilter { get { return _assetStatus; } set { if (SetProperty(ref _assetStatus, value ?? "")) RefreshAssetView(); } }
        public string AssetInfo { get { return _assetInfo; } private set { SetProperty(ref _assetInfo, value); } }
        /// <summary>true: cihaz araması sonucu (Dağıtım / Tür kolonları dolu).</summary>
        public bool DeviceMode { get { return _deviceMode; } private set { SetProperty(ref _deviceMode, value); } }

        public string CountOk { get { return _assetsNoSuccess ? "Başarılı: getirilmedi" : "Başarılı: " + Assets.Count(a => a.Status == 1); } }

        private bool _includeSuccess;
        private bool _assetsNoSuccess;
        /// <summary>
        /// false (varsayılan): başarılı cihazlar SMS Provider'da süzülür, yalnız hata / devam eden / bilinmeyen / gereksinim karşılanmayan gelir.
        /// Binlerce başarılı cihazı olan dağıtımlarda sorgu süresini ciddi kısaltır.
        /// </summary>
        public bool IncludeSuccess { get { return _includeSuccess; } set { SetProperty(ref _includeSuccess, value); } }
        public string CountProgress { get { return "Devam: " + Assets.Count(a => a.Status == 2); } }
        public string CountError { get { return "Hata: " + Assets.Count(a => a.Status == 5); } }
        public string CountUnknown { get { return "Bilinmiyor: " + Assets.Count(a => a.Status == 4 || a.Status == 0); } }
        public string CountReq { get { return "Gereksinim yok: " + Assets.Count(a => a.Status == 3); } }

        public ICommand RefreshSummariesCommand { get; private set; }
        public ICommand LoadAssetsCommand { get; private set; }
        public ICommand FindDeviceCommand { get; private set; }
        public ICommand SummarizeCommand { get; private set; }
        public ICommand AssetsToTargetsCommand { get; private set; }
        public ICommand AssetsToScCommand { get; private set; }
        public ICommand CopyAssetsCommand { get; private set; }
        public ICommand CopyAssetHostsCommand { get; private set; }
        public ICommand SetAssetFilterCommand { get; private set; }

        private void RefreshSummaryView()
        {
            SummariesView.Refresh();
            UpdateMonitorInfo();
        }

        private void UpdateMonitorInfo()
        {
            var v = SummariesView.Cast<DeploymentSummaryRow>().ToList();
            var last = Summaries.Where(s => s.SummarizationTime.HasValue).Select(s => s.SummarizationTime.Value).DefaultIfEmpty().Max();
            if (_lastQuery.Length == 0) { MonitorInfo = QueryHint; return; }
            MonitorInfo = "'" + _lastQuery + "': " + v.Count + " / " + Summaries.Count + " dağıtım  ·  hedef " + v.Sum(s => s.Targeted) + "  ·  başarılı " + v.Sum(s => s.Success) +
                          "  ·  devam " + v.Sum(s => s.InProgress) + "  ·  hata " + v.Sum(s => s.Error) + "  ·  bilinmiyor " + v.Sum(s => s.Unknown) +
                          (last > DateTime.MinValue ? "  ·  son özetleme " + last.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "");
        }

        private bool SummaryFilter(object o)
        {
            var s = (DeploymentSummaryRow)o;
            switch (_typeFilter)
            {
                case 1: if (s.FeatureType != 1) return false; break;
                case 2: if (s.FeatureType != 5) return false; break;
                case 3: if (s.FeatureType != 2) return false; break;
                case 4: if (s.FeatureType != 7) return false; break;
                case 5: if (s.FeatureType != 6) return false; break;
                case 6: if (new[] { 1, 2, 5, 6, 7 }.Contains(s.FeatureType)) return false; break;
            }
            switch (_statusFilter)
            {
                case 1: if (s.Error == 0) return false; break;
                case 2: if (s.InProgress == 0) return false; break;
                case 3: if (s.Unknown == 0) return false; break;
                case 4: if (s.Error + s.InProgress + s.Unknown > 0 || s.Success == 0) return false; break;
            }
            if (_intentFilter == 1 && s.Intent != 1) return false;
            if (_intentFilter == 2 && s.Intent != 2) return false;
            if (_search.Length > 0)
            {
                string q = _search;
                Func<string, bool> has = x => (x ?? "").IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0;
                if (!has(s.SoftwareName) && !has(s.ProgramName) && !has(s.CollectionName) && !has(s.CollectionId) && !has(s.DeploymentId) &&
                    !has(s.PackageId) && !has(s.AssignmentId.ToString(CultureInfo.InvariantCulture))) return false;
            }
            return true;
        }

        private void LoadSummaries()
        {
            if (!H.RequireConnection() || IsBusy) return;
            var site = H.Site;
            string q = (_serverQuery ?? "").Trim();
            if (q.Length < DeploymentMonitorService.MinQueryLength) { MonitorInfo = QueryHint; return; }
            MonitorInfo = "'" + q + "' için dağıtımlar aranıyor (SMS_DeploymentSummary)...";
            Track(H.Jobs.StartSingle("Dağıtım ara: " + q, Module, ct => DeploymentMonitorService.GetSummaries(site, q), (list, err, cancelled) =>
            {
                if (list == null) { MonitorInfo = cancelled ? Texts.Cancelled : "Okunamadı: " + err; return; }
                _lastQuery = q;
                var keep = _selSummary != null ? _selSummary.DeploymentId : null;
                Summaries.Clear();
                foreach (var s in list) Summaries.Add(s);
                SelectedSummary = keep != null ? Summaries.FirstOrDefault(s => s.DeploymentId == keep) : null;
                UpdateMonitorInfo();
            }));
        }

        // ---------- özetlemeyi çalıştır (konsoldaki "Run Summarization") ----------

        private const int MaxSummarize = 50;
        private JobInfo _sumJob;
        private string _sumText = "";
        private string _assetsFor = "";   // cihaz listesi hangi dağıtıma ait ("" = yok / cihaz araması)

        public bool Summarizing { get { return _sumJob != null && _sumJob.IsRunning; } }
        public string SummarizeText { get { return _sumText; } private set { SetProperty(ref _sumText, value); } }

        /// <summary>
        /// Seçili dağıtımların sayılarını SCCM'ye yeniden hesaplatır, bitince satırları (ve o dağıtımın cihaz listesi açıksa onu) yeniler.
        /// Dağıtımın ayarları ve istemciler değişmez. Beklerken ekran kullanılmaya devam edilebilir (ayrı iş).
        /// </summary>
        private void Summarize(object p)
        {
            if (Summarizing || !H.RequireConnection()) return;
            var sel = (p as IList ?? new ArrayList()).OfType<DeploymentSummaryRow>().ToList();
            if (sel.Count == 0 && _selSummary != null) sel.Add(_selSummary);
            if (sel.Count == 0) { Ui.Info("Özetlenecek dağıtımı listeden seçin (Ctrl / Shift ile birden fazla)."); return; }
            var rows = sel.Where(d => d.CanSummarize).GroupBy(d => d.DeploymentId, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
            if (rows.Count == 0) { Ui.Info("Seçili dağıtım türü için özetleme isteği desteklenmiyor."); return; }
            if (rows.Count > MaxSummarize) { Ui.Warn("Tek seferde en fazla " + MaxSummarize + " dağıtım özetlenir (site sunucusunu yormamak için). Seçilen: " + rows.Count + ".", "Özetleme"); return; }
            string what = rows.Count == 1 ? rows[0].Name + " → " + rows[0].CollectionName : rows.Count + " dağıtım";
            if (H.Main.DryRun)
            {
                SummarizeText = "DRY-RUN açık: özetleme isteği gönderilmedi (" + what + ").";
                H.Log(Module, "-", "Dagitim ozetleme [DRY-RUN]", OpState.Warn, what);
                return;
            }
            var site = H.Site;
            SummarizeText = "Özetleme istendi, SCCM'nin bitirmesi bekleniyor: " + what + "...";
            _sumJob = H.Jobs.StartSingle("Dağıtım özetleme: " + what, Module, ct => DeploymentMonitorService.Summarize(site, rows, TimeSpan.FromMinutes(3), ct), (res, err, cancelled) =>
            {
                if (res == null)
                {
                    SummarizeText = cancelled ? "Bekleme iptal edildi (istek SCCM'ye gönderilmiş olabilir)." : "Özetleme yapılamadı: " + err;
                    H.Log(Module, "-", "Dagitim ozetleme", cancelled ? OpState.Warn : OpState.Fail, what + " | " + SummarizeText);
                    return;
                }
                foreach (var d in rows)
                {
                    string e;
                    bool bad = res.Errors.TryGetValue(d.DeploymentId, out e);
                    bool wait = res.Waiting.Contains(d.DeploymentId);
                    H.Log(Module, "-", "Dagitim ozetleme", bad ? OpState.Fail : wait ? OpState.Warn : OpState.Ok, d.Name + " [" + d.DeploymentId + "] | " + (bad ? e : wait ? "istendi, sure icinde bitmedi" : "ozetlendi"));
                }
                Replace(res.Fresh);
                SummarizeText = "Özetleme: " + res.Fresh.Count + " dağıtım yenilendi (" + DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture) + ")" +
                                (res.Waiting.Count > 0 ? " · " + res.Waiting.Count + " dağıtım için istek gönderildi ama SCCM henüz bitirmedi, biraz sonra F5 ile yenileyin" : "") +
                                (res.Errors.Count > 0 ? " · " + res.Errors.Count + " hata: " + res.Errors.Values.First() : "");
                if (res.Errors.Count > 0) Ui.Error("Dağıtım özetleme: " + res.Errors.Values.First());
                // açık cihaz listesi de aynı özet verisinden gelir
                var s = _selSummary;
                if (s != null && _assetsFor.Length > 0 && s.DeploymentId == _assetsFor && res.Fresh.Any(f => f.DeploymentId == _assetsFor)) Later(LoadAssets);
            });
            CommandManager.InvalidateRequerySuggested();
        }

        /// <summary>Yeniden özetlenen satırları listede yerinde değiştirir (seçim ve süzgeç korunur).</summary>
        private void Replace(List<DeploymentSummaryRow> fresh)
        {
            string keep = _selSummary != null ? _selSummary.DeploymentId : null;
            foreach (var f in fresh)
                for (int i = 0; i < Summaries.Count; i++)
                    if (string.Equals(Summaries[i].DeploymentId, f.DeploymentId, StringComparison.OrdinalIgnoreCase)) { Summaries[i] = f; break; }
            if (keep != null) SelectedSummary = Summaries.FirstOrDefault(s => s.DeploymentId == keep);
            UpdateMonitorInfo();
        }

        private void LoadAssets()
        {
            var d = _selSummary;
            if (d == null || !d.CanDrill || !H.RequireConnection() || IsBusy) return;
            var site = H.Site;
            bool withOk = _includeSuccess;
            AssetInfo = d.Name + " → " + d.CollectionName + ": cihaz durumları okunuyor" + (withOk ? " (başarılılar dahil)..." : " (başarılılar hariç)...");
            Track(H.Jobs.StartSingle("Dağıtım cihaz durumu: " + d.Name, Module, ct => DeploymentMonitorService.GetAssets(site, d, withOk), (list, err, cancelled) =>
            {
                if (list == null) { AssetInfo = cancelled ? Texts.Cancelled : "Okunamadı: " + err; return; }
                DeviceMode = false;
                _assetsFor = d.DeploymentId;
                _assetsNoSuccess = !withOk;
                FillAssets(list);
                AssetInfo = d.TypeText + ": " + d.Name + " → " + d.CollectionName + "  ·  " + list.Count + " cihaz" +
                            (withOk ? "" : "  ·  başarılı " + d.Success.ToString("N0", CultureInfo.CurrentCulture) + " cihaz getirilmedi (görmek için 'Başarılıları da getir' işaretleyip yeniden getirin)");
            }));
        }

        private void FindDevice()
        {
            string dev = (_deviceQuery ?? "").Trim();
            if (dev.Length == 0 || !H.RequireConnection() || IsBusy) return;
            var site = H.Site;
            var sums = Summaries.ToList();
            AssetInfo = dev + ": tüm dağıtımlardaki durumu okunuyor...";
            Track(H.Jobs.StartSingle("Cihazın dağıtımları: " + dev, Module, ct =>
            {
                var notes = new List<string>();
                var r = DeploymentMonitorService.FindDevice(site, dev, sums, notes);
                return Tuple.Create(r, notes);
            }, (res, err, cancelled) =>
            {
                if (res == null) { AssetInfo = cancelled ? Texts.Cancelled : "Okunamadı: " + err; return; }
                DeviceMode = true;
                _assetsFor = "";
                _assetsNoSuccess = false;   // tek cihaz: tüm durumlar gelir
                FillAssets(res.Item1);
                AssetInfo = dev + ": " + res.Item1.Count + " dağıtım kaydı" + (res.Item2.Count > 0 ? "  ·  " + string.Join(" | ", res.Item2) : "") +
                            (sums.Count == 0 ? "  ·  (dağıtım adları için önce özetleri yenileyin)" : "");
            }));
        }

        private void FillAssets(List<DeploymentAssetRow> list)
        {
            Assets.Clear();
            foreach (var a in list) Assets.Add(a);
            _assetStatus = ""; OnPropertyChanged("AssetStatusFilter");
            RefreshAssetView();
        }

        private void RefreshAssetView()
        {
            AssetsView.Refresh();
            foreach (var p in new[] { "CountOk", "CountProgress", "CountError", "CountUnknown", "CountReq" }) OnPropertyChanged(p);
        }

        private bool AssetFilter(object o)
        {
            var a = (DeploymentAssetRow)o;
            switch (_assetStatus)
            {
                case "1": if (a.Status != 1) return false; break;
                case "2": if (a.Status != 2) return false; break;
                case "3": if (a.Status != 3) return false; break;
                case "4": if (a.Status != 4 && a.Status != 0) return false; break;
                case "5": if (a.Status != 5) return false; break;
            }
            if (_assetSearch.Length > 0)
            {
                string q = _assetSearch;
                Func<string, bool> has = x => (x ?? "").IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0;
                if (!has(a.Device) && !has(a.User) && !has(a.Detail) && !has(a.ErrorCode) && !has(a.DeploymentName) && !has(a.CollectionName)) return false;
            }
            return true;
        }

        /// <summary>Seçili satırlar; seçim yoksa görünen (filtrelenmiş) tüm satırlar.</summary>
        private List<string> Picked(object p)
        {
            var sel = (p as IList ?? new ArrayList()).OfType<DeploymentAssetRow>().ToList();
            if (sel.Count == 0) sel = AssetsView.Cast<DeploymentAssetRow>().ToList();
            return HostName.Distinct(sel.Select(a => a.Device).Where(HostName.IsValid)).ToList();
        }

        private void ToTargets(List<string> hosts)
        {
            if (hosts.Count == 0) { Ui.Info("Eklenecek cihaz yok."); return; }
            H.Targets.AddHosts(hosts);
        }

        private void CopyRows(object p)
        {
            var sel = (p as IList ?? new ArrayList()).OfType<DeploymentAssetRow>().ToList();
            if (sel.Count == 0) sel = AssetsView.Cast<DeploymentAssetRow>().ToList();
            var lines = new List<string> { "Cihaz\tDurum\tAyrıntı\tHata kodu\tZaman\tKullanıcı\tDağıtım\tTür\tKoleksiyon" };
            lines.AddRange(AssetCells(sel).Select(r => string.Join("\t", r)));
            Ui.CopyText(string.Join("\r\n", lines));
            H.Status(sel.Count + " satır panoya kopyalandı (Excel'e yapıştırılabilir).");
        }

        private static readonly string[] AssetHeader = { "Cihaz", "Durum", "Ayrıntı", "Hata kodu", "Zaman", "Kullanıcı", "Dağıtım", "Tür", "Koleksiyon" };

        /// <summary>Hücre metinleri: sekme / satır sonu temizlenir, formül enjeksiyonuna karşı korunur (diğer dışa aktarmalarla aynı kural).</summary>
        private static List<string[]> AssetCells(IEnumerable<DeploymentAssetRow> rows)
        {
            return rows.Select(a => new[] { a.Device, a.StatusText, a.Detail, a.ErrorCode, a.TimeText, a.User, a.DeploymentName, a.DeploymentType, a.CollectionName }
                .Select(Cell).ToArray()).ToList();
        }

        private static string Cell(string v) { return CellSanitizer.Protect((v ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ')); }

        private void ExportAssets()
        {
            var rows = AssetsView.Cast<DeploymentAssetRow>().ToList();
            if (rows.Count == 0) { Ui.Info("Aktarılacak satır yok."); return; }
            ExportXlsx("Dagitim_cihazlar", AssetHeader, AssetCells(rows), "Cihaz durumu");
        }

        private void ExportSummaries()
        {
            var rows = SummariesView.Cast<DeploymentSummaryRow>().ToList();
            if (rows.Count == 0) { Ui.Info("Aktarılacak satır yok."); return; }
            var header = new[] { "Tür", "Yazılım / grup", "Koleksiyon", "Koleksiyon ID", "Amaç", "Hedef", "Başarılı", "Devam", "Hata", "Bilinmiyor", "Diğer", "Başarı",
                                 "Dağıtım zamanı", "Deadline", "Son özetleme", "Deployment ID", "Assignment ID", "Paket ID" };
            var data = rows.Select(s => new[]
            {
                s.TypeText, s.Name, s.CollectionName, s.CollectionId, s.IntentText, N(s.Targeted), N(s.Success), N(s.InProgress), N(s.Error), N(s.Unknown), N(s.Other),
                s.SuccessPct, s.DeploymentTimeText, s.DeadlineText, s.SummarizationText, s.DeploymentId, s.AssignmentId != 0 ? N((int)s.AssignmentId) : "", s.PackageId
            }.Select(Cell).ToArray()).ToList();
            ExportXlsx("Dagitimlar", header, data, "Dağıtımlar");
        }

        private static string N(int v) { return v.ToString(CultureInfo.InvariantCulture); }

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

        // =====================================================================
        //  SUG DEPLOY (DeployControl.ps1)
        // =====================================================================

        private bool _deployLoaded;
        private SugInfo _selSug;
        private DeployColRow _selCol;
        private string _idsText = "", _colFilter = "", _stateText = "", _colInfo = "";
        private bool _onlyNew;
        private uint _stateSugId;

        public ObservableCollection<SugInfo> Sugs { get; private set; }
        public ObservableCollection<DeployColRow> Cols { get; private set; }
        public ICollectionView ColsView { get; private set; }
        public ObservableCollection<SugAssignment> History { get; private set; }
        public ObservableCollection<string> LogLines { get; private set; }

        public SugInfo SelectedSug
        {
            get { return _selSug; }
            set
            {
                if (!SetProperty(ref _selSug, value)) return;
                uint id = value != null ? value.CiId : 0;
                foreach (var c in Cols) c.Refresh(id);
                ColsView.Refresh();
                ShowHistory();
                UpdatePreview();
            }
        }
        public DeployColRow SelectedCol { get { return _selCol; } set { if (SetProperty(ref _selCol, value)) ShowHistory(); } }
        public string IdsText { get { return _idsText; } set { if (SetProperty(ref _idsText, value ?? "")) CommandManager.InvalidateRequerySuggested(); } }
        public string ColFilterText { get { return _colFilter; } set { if (SetProperty(ref _colFilter, value ?? "")) { ColsView.Refresh(); UpdateColInfo(); } } }
        public bool OnlyNotDeployed { get { return _onlyNew; } set { if (SetProperty(ref _onlyNew, value)) { ColsView.Refresh(); UpdateColInfo(); } } }
        public string StateText { get { return _stateText; } private set { SetProperty(ref _stateText, value); } }
        public string ColInfo { get { return _colInfo; } private set { SetProperty(ref _colInfo, value); } }
        public string HistoryTitle
        {
            get
            {
                var c = _selCol;
                if (c == null) return "Seçili koleksiyonun deploy geçmişi";
                return "Deploy geçmişi: " + c.Name + " (" + c.Id + ")  ·  " +
                       (string.IsNullOrEmpty(c.Col.DeploymentsRefreshed) ? "deploy bilgisi henüz yenilenmedi" : "son yenileme " + c.Col.DeploymentsRefreshed);
            }
        }
        public string LogPath { get { return SugDeployService.LogFile; } }

        public ICommand LoadSugsCommand { get; private set; }
        public ICommand AddIdsCommand { get; private set; }
        public ICommand AddAllCommand { get; private set; }
        public ICommand RefreshDeploymentsCommand { get; private set; }
        public ICommand RemoveFromCacheCommand { get; private set; }
        public ICommand CheckVisibleCommand { get; private set; }
        public ICommand CheckChangedCommand { get; private set; }
        public ICommand UncheckAllCommand { get; private set; }
        public ICommand DefaultsCommand { get; private set; }
        public ICommand DeployCommand { get; private set; }
        public ICommand OpenLogCommand { get; private set; }
        public ICommand DeleteDeploymentsCommand { get; private set; }

        /// <summary>
        /// Seçili koleksiyonun deploy geçmişinden seçilen SUG deployment'larını SCCM'den siler (SMS_UpdateGroupAssignment.Delete).
        /// Onay + zorunlu "anladım" kutusu + DRY-RUN + işlem kaydı + DeployControl günlüğü. Sonra deploy bilgisi yenilenir.
        /// </summary>
        private void DeleteDeployments(object p)
        {
            var sel = (p as IList ?? new ArrayList()).OfType<SugAssignment>().Where(d => !string.IsNullOrEmpty(d.AssignmentID)).ToList();
            if (sel.Count == 0) { Ui.Info("Silinecek deployment'ı alttaki deploy geçmişi tablosundan seçin (Ctrl / Shift ile birden fazla)."); return; }
            if (!H.RequireConnection() || IsBusy) return;
            var site = H.Site;
            var col = _selCol;
            string colText = col != null ? col.Name + " (" + col.Id + ")" : "";
            var targets = sel.Select(d => d.Name + "  [AssignmentID " + d.AssignmentID + "]").ToList();
            string extra = "Koleksiyon: " + colText + "\n\n" +
                           string.Join("\n", sel.Take(15).Select(d => "• " + d.Name + "\n    SUG: " + d.SugName + " · oluşturma " + d.CreatedText + " · " + d.Type)) +
                           (sel.Count > 15 ? "\n... ve " + (sel.Count - 15) + " deployment daha." : "");
            var c = ConfirmDialog.Show("SUG deployment sil (" + sel.Count + ")", colText, targets, "deployment", extra,
                "Seçilen deployment'lar SCCM'den KALICI olarak silinecek; istemciler bu güncellemeleri artık bu deployment üzerinden almaz. Silme geri alınamaz (gerekirse yeniden deploy edilir).",
                "Silmenin etkisini anladım");
            if (c == null) { Log("Deployment silme iptal edildi.", "WARN"); return; }
            if (c.DryRun)
            {
                foreach (var d in sel) Log("[DRY-RUN] silinecekti: '" + d.Name + "' (AssignmentID " + d.AssignmentID + ", " + colText + ")", "WARN");
                H.Log(Module, col != null ? col.Id : "-", "SUG deployment sil [DRY-RUN]", OpState.Warn, sel.Count + " deployment");
                H.Status("Deployment silme: DRY-RUN, hiçbir şey silinmedi (" + sel.Count + ").");
                return;
            }
            Log("Silme başladı: " + sel.Count + " deployment (" + colText + ")");
            Track(H.Jobs.StartSingle("SUG deployment silme (" + sel.Count + ")", Module, ct =>
            {
                var res = new List<Tuple<SugAssignment, string>>();   // hata metni; null = silindi
                foreach (var d in sel)
                {
                    if (ct.IsCancellationRequested) { res.Add(Tuple.Create(d, Texts.Cancelled)); continue; }
                    try { res.Add(Tuple.Create(d, SugDeployService.Delete(site, d.AssignmentID) ? (string)null : "SCCM'de bulunamadı (zaten silinmiş olabilir)")); }
                    catch (Exception ex) { res.Add(Tuple.Create(d, ErrorText.Innermost(ex))); }
                }
                return res;
            }, (res, err, cancelled) =>
            {
                if (res == null) { Log("Silme işi tamamlanamadı: " + (cancelled ? Texts.Cancelled : err), "ERROR"); return; }
                int ok = 0, fail = 0;
                foreach (var r in res)
                {
                    string where = r.Item1.TargetCollectionId ?? (col != null ? col.Id : "-");
                    if (r.Item2 == null)
                    {
                        ok++;
                        _assignmentNames.Remove(r.Item1.Name ?? "");
                        Log("Deployment silindi: '" + r.Item1.Name + "' (AssignmentID " + r.Item1.AssignmentID + ")", "OK");
                        H.Log(Module, string.IsNullOrEmpty(where) ? "-" : where, "SUG deployment sil", OpState.Ok, r.Item1.Name + " | AssignmentID " + r.Item1.AssignmentID);
                    }
                    else
                    {
                        fail++;
                        Log("Deployment silinemedi: '" + r.Item1.Name + "' (AssignmentID " + r.Item1.AssignmentID + "): " + r.Item2, "ERROR");
                        H.Log(Module, string.IsNullOrEmpty(where) ? "-" : where, "SUG deployment sil", OpState.Fail, r.Item1.Name + " | " + r.Item2);
                    }
                }
                string msg = "Silinen: " + ok + "  ·  silinemeyen: " + fail;
                Log(msg);
                H.Status("Deployment silme: " + msg);
                if (fail > 0) Ui.Warn(msg + "\n\nAyrıntılar günlükte.", "Deployment silme");
                Later(() => RefreshAssignments(null));
            }));
        }

        private void Log(string msg, string level = "INFO")
        {
            string lv = level == "WARN" ? "WARNING" : level;
            LogLines.Add("[" + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "] [" + lv + "] " + msg);
            while (LogLines.Count > 800) LogLines.RemoveAt(0);
            SugDeployService.FileLog(lv, msg);
        }

        private void InitDeploy()
        {
            _deployLoaded = true;
            var st = SugDeployService.ReadStateDefault();
            if (st != null) { _stateSugId = st.Item1; StateText = "state.json son kayıt: ★ " + st.Item2 + " (CI_ID " + st.Item1 + ")  ·  " + st.Item3; Log("state.json okundu: " + st.Item3 + " · varsayılan SUG CI_ID " + st.Item1); }
            else StateText = "state.json bulunamadı (Desktop\\update-state ya da %LOCALAPPDATA%\\update-state); SUG listeden seçilir.";
            string err;
            var cache = SugDeployService.LoadCache(H.Site.SiteCode, out err);
            if (err != null) Log(err, "WARN");
            Cols.Clear();
            foreach (var c in cache) Cols.Add(new DeployColRow(c));
            Log("Koleksiyon cache'i: " + cache.Count + " koleksiyon (" + SugDeployService.CachePath(H.Site.SiteCode) + ")");
            RefreshRows();
            LoadSugs(null);
        }

        private Dictionary<uint, string> SugNames() { return Sugs.GroupBy(s => s.CiId).ToDictionary(g => g.Key, g => g.First().Name); }

        private void LoadSugs(Action then)
        {
            if (!H.RequireConnection() || IsBusy) return;
            var site = H.Site;
            Log("Software Update Group'lar okunuyor (SMS_AuthorizationList)...");
            Track(H.Jobs.StartSingle("SUG listesi", Module, ct => SugDeployService.LoadSugs(site), (list, err, cancelled) =>
            {
                if (list == null) { Log("SUG listesi okunamadı: " + (cancelled ? Texts.Cancelled : err), "ERROR"); return; }
                uint keep = _selSug != null ? _selSug.CiId : _stateSugId;
                foreach (var s in list) s.Star = s.CiId == _stateSugId && _stateSugId != 0;
                Sugs.Clear();
                foreach (var s in list.OrderByDescending(x => x.Star)) Sugs.Add(s);
                Log(list.Count + " SUG okundu.");
                SelectedSug = Sugs.FirstOrDefault(s => s.CiId == keep) ?? Sugs.FirstOrDefault();
                if (then != null) then();
            }));
        }

        private void AddIds()
        {
            var sp = SugDeployService.SplitIds(_idsText);
            foreach (var b in sp.Item2) Log("Geçersiz Collection ID atlandı: '" + b + "' (8 karakter harf/rakam olmalı)", "WARN");
            if (sp.Item1.Count == 0) return;
            if (!H.RequireConnection() || IsBusy) return;
            var site = H.Site; var ids = sp.Item1;
            Track(H.Jobs.StartSingle("Koleksiyonlar (" + ids.Count + ")", Module, ct => SugDeployService.LoadCollections(site, ids), (list, err, cancelled) =>
            {
                if (list == null) { Log("Koleksiyonlar okunamadı: " + (cancelled ? Texts.Cancelled : err), "ERROR"); return; }
                foreach (var id in ids.Where(i => !list.Any(c => string.Equals(c.CollectionID, i, StringComparison.OrdinalIgnoreCase))))
                    Log("'" + id + "' ID'sine sahip koleksiyon bulunamadı.", "WARN");
                foreach (var c in list)
                {
                    if (c.CollectionType != 2) Log("Eklendi ancak CİHAZ koleksiyonu değil: " + c.CollectionID + " '" + c.Name + "' (deploy edilemez).", "WARN");
                    else Log("Koleksiyon eklendi: " + c.CollectionID + " '" + c.Name + "' (" + c.MemberCount + " üye)");
                }
                Merge(list);
                IdsText = "";
                Later(() => RefreshAssignments(null));
            }));
        }

        private void AddAll()
        {
            if (!H.RequireConnection() || IsBusy) return;
            if (!Ui.Confirm("Ortamdaki TÜM cihaz koleksiyonları okunup cache'e eklensin mi? (Yalnız okuma; çok sayıda koleksiyon olabilir.)", "Tümünü çek")) return;
            var site = H.Site;
            Track(H.Jobs.StartSingle("Tüm cihaz koleksiyonları", Module, ct => SugDeployService.LoadAllDeviceCollections(site), (list, err, cancelled) =>
            {
                if (list == null) { Log("Koleksiyonlar okunamadı: " + (cancelled ? Texts.Cancelled : err), "ERROR"); return; }
                Log(list.Count + " cihaz koleksiyonu okundu.");
                Merge(list);
                Later(() => RefreshAssignments(null));
            }));
        }

        /// <summary>Yeni koleksiyonları cache'e katar; var olanların ad / üye bilgisini günceller, deploy geçmişini korur.</summary>
        private void Merge(List<DeployCollection> list)
        {
            foreach (var c in list)
            {
                var ex = Cols.FirstOrDefault(r => string.Equals(r.Id, c.CollectionID, StringComparison.OrdinalIgnoreCase));
                if (ex != null)
                {
                    ex.Col.Name = c.Name; ex.Col.MemberCount = c.MemberCount; ex.Col.CollectionType = c.CollectionType;
                    ex.Col.LimitTo = c.LimitTo; ex.Col.Comment = c.Comment; ex.Col.Cached = c.Cached;
                }
                else Cols.Add(new DeployColRow(c));
            }
            SaveCache();
            RefreshRows();
        }

        private void RefreshAssignments(Action then)
        {
            if (!H.RequireConnection() || IsBusy) return;
            var site = H.Site;
            var names = SugNames();
            Log("Deploy bilgileri okunuyor (SMS_UpdateGroupAssignment)...");
            Track(H.Jobs.StartSingle("SUG deploy bilgileri", Module, ct => SugDeployService.LoadAssignments(site, names), (list, err, cancelled) =>
            {
                if (list == null) { Log("Deploy bilgileri okunamadı: " + (cancelled ? Texts.Cancelled : err), "ERROR"); return; }
                _assignmentNames = new HashSet<string>(list.Select(a => a.Name ?? ""), StringComparer.OrdinalIgnoreCase);
                SugDeployService.ApplyAssignments(Cols.Select(c => c.Col), list);
                SaveCache();
                RefreshRows();
                Log(list.Count + " deployment okundu; cache'deki " + Cols.Count + " koleksiyonun deploy bilgisi güncellendi.");
                var empty = list.Where(a => a.NoUpdates).ToList();
                if (empty.Count > 0)
                    Log(empty.Count + " deployment'a güncelleme bağlanmamış (AssignedCIs = SUG'ın kendisi); istemciler bunları görmez. Silip yeniden deploy edin: " +
                        string.Join("; ", empty.Take(20).Select(a => a.Name + " [" + a.AssignmentID + "]")) + (empty.Count > 20 ? " ..." : ""), "WARN");
                if (then != null) then();
            }));
        }

        private HashSet<string> _assignmentNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private void RemoveChecked()
        {
            var rm = Cols.Where(c => c.IsChecked).ToList();
            if (rm.Count == 0) return;
            if (!Ui.Confirm(rm.Count + " koleksiyon YALNIZ cache'den çıkarılsın mı? (SCCM'de hiçbir şey silinmez.)", "Cache'den çıkar")) return;
            foreach (var r in rm) Cols.Remove(r);
            SaveCache();
            Log(rm.Count + " koleksiyon cache'den çıkarıldı.");
            RefreshRows();
        }

        private void SetChecked(bool on)
        {
            if (on) foreach (var r in ColsView.Cast<DeployColRow>()) r.IsChecked = true;
            else foreach (var r in Cols) r.IsChecked = false;
            UpdateColInfo(); UpdatePreview();
            CommandManager.InvalidateRequerySuggested();
        }

        public void NotifyChecked() { UpdateColInfo(); UpdatePreview(); CommandManager.InvalidateRequerySuggested(); }

        private void SaveCache()
        {
            if (!H.Connected) return;
            string err = SugDeployService.SaveCache(H.Site.SiteCode, H.Site.Server, Cols.Select(c => c.Col));
            if (err != null) Log(err, "WARN");
        }

        private void RefreshRows()
        {
            uint id = _selSug != null ? _selSug.CiId : 0;
            foreach (var c in Cols) c.Refresh(id);
            ColsView.Refresh();
            UpdateColInfo();
            ShowHistory();
            UpdatePreview();
            CommandManager.InvalidateRequerySuggested();
        }

        private bool ColFilter(object o)
        {
            var r = (DeployColRow)o;
            if (_colFilter.Length > 0 && (r.Id ?? "").IndexOf(_colFilter, StringComparison.OrdinalIgnoreCase) < 0 &&
                (r.Name ?? "").IndexOf(_colFilter, StringComparison.CurrentCultureIgnoreCase) < 0) return false;
            if (_onlyNew && r.Deployed == "Evet") return false;
            return true;
        }

        private void UpdateColInfo()
        {
            ColInfo = "Cache: " + Cols.Count + " koleksiyon  ·  görünen: " + ColsView.Cast<object>().Count() + "  ·  işaretli (deploy): " + Cols.Count(c => c.IsChecked) +
                      "  ·  yeşil: seçili SUG zaten deploy edilmiş";
        }

        private void ShowHistory()
        {
            History.Clear();
            if (_selCol != null) foreach (var d in _selCol.Col.Deps) History.Add(d);
            OnPropertyChanged("HistoryTitle");
        }

        // ---------- ayarlar ----------

        private string _nameFormat, _description, _startText, _deadText, _preview, _summary, _dpText;
        private int _deployType, _startMode, _deadMode, _verbosity, _ux;
        private bool _useGmt, _random, _enabled, _overrideSw, _rebootOut, _supWs, _supSrv, _writeFilter, _postReboot, _soft,
                     _dpLocal, _dpRemote, _metered, _wumu, _wol, _sub, _momDis, _momFail;

        public string[] DeployTypes { get { return new[] { "Required (zorunlu)", "Available (deadline yok)" }; } }
        public string[] TimeModes { get { return new[] { "Hemen (ASAP)", "Belirli zaman" }; } }
        public string[] Verbosities { get { return new[] { "Tüm mesajlar (10)", "Yalnız başarı ve hata (5)", "Yalnız hata (1)" }; } }
        public string[] UxModes { get { return new[] { "Software Center ve bildirimler gizli", "SC'de göster, yalnız restart bildirimi", "SC'de göster, tüm bildirimler" }; } }

        public string NameFormat { get { return _nameFormat; } set { if (SetProperty(ref _nameFormat, value)) UpdatePreview(); } }
        public string Description { get { return _description; } set { SetProperty(ref _description, value); } }
        public int DeployType { get { return _deployType; } set { if (SetProperty(ref _deployType, value)) { OnPropertyChanged("IsRequired"); OnPropertyChanged("DeadCustomEnabled"); UpdatePreview(); } } }
        public bool IsRequired { get { return _deployType == 0; } }
        public int StartMode { get { return _startMode; } set { if (SetProperty(ref _startMode, value)) OnPropertyChanged("StartCustomEnabled"); } }
        public bool StartCustomEnabled { get { return _startMode == 1; } }
        public string StartText { get { return _startText; } set { SetProperty(ref _startText, value); } }
        public int DeadlineMode { get { return _deadMode; } set { if (SetProperty(ref _deadMode, value)) OnPropertyChanged("DeadCustomEnabled"); } }
        public bool DeadCustomEnabled { get { return _deployType == 0 && _deadMode == 1; } }
        public string DeadlineText { get { return _deadText; } set { SetProperty(ref _deadText, value); } }
        public bool UseGmt { get { return _useGmt; } set { SetProperty(ref _useGmt, value); } }
        public bool Randomize { get { return _random; } set { SetProperty(ref _random, value); } }
        public int Verbosity { get { return _verbosity; } set { SetProperty(ref _verbosity, value); } }
        public bool DeployEnabled { get { return _enabled; } set { SetProperty(ref _enabled, value); } }
        public int Ux { get { return _ux; } set { SetProperty(ref _ux, value); } }
        public bool OverrideSW { get { return _overrideSw; } set { SetProperty(ref _overrideSw, value); } }
        public bool RebootOutside { get { return _rebootOut; } set { SetProperty(ref _rebootOut, value); } }
        public bool SupWs { get { return _supWs; } set { SetProperty(ref _supWs, value); } }
        public bool SupSrv { get { return _supSrv; } set { SetProperty(ref _supSrv, value); } }
        public bool WriteFilter { get { return _writeFilter; } set { SetProperty(ref _writeFilter, value); } }
        public bool PostReboot { get { return _postReboot; } set { SetProperty(ref _postReboot, value); } }
        public bool SoftDeadline { get { return _soft; } set { SetProperty(ref _soft, value); } }
        public bool DpLocal { get { return _dpLocal; } set { if (SetProperty(ref _dpLocal, value)) UpdatePreview(); } }
        public bool DpRemote { get { return _dpRemote; } set { if (SetProperty(ref _dpRemote, value)) UpdatePreview(); } }
        public bool Metered { get { return _metered; } set { if (SetProperty(ref _metered, value)) UpdatePreview(); } }
        public bool Wumu { get { return _wumu; } set { if (SetProperty(ref _wumu, value)) UpdatePreview(); } }
        public bool Wol { get { return _wol; } set { SetProperty(ref _wol, value); } }
        public bool SubTargets { get { return _sub; } set { SetProperty(ref _sub, value); } }
        public bool MomDis { get { return _momDis; } set { SetProperty(ref _momDis, value); } }
        public bool MomFail { get { return _momFail; } set { SetProperty(ref _momFail, value); } }
        public string PreviewName { get { return _preview; } private set { SetProperty(ref _preview, value); } }
        public string DeploySummary { get { return _summary; } private set { SetProperty(ref _summary, value); } }
        public string DpLocalityText { get { return _dpText; } private set { SetProperty(ref _dpText, value); } }

        private const string TimeFmt = "yyyy-MM-dd HH:mm";

        private void ApplySettings(SugDeploySettings s)
        {
            NameFormat = s.NameFormat; Description = s.Description;
            DeployType = s.Required ? 0 : 1;
            StartMode = s.StartAsap ? 0 : 1; StartText = s.StartCustom.ToString(TimeFmt, CultureInfo.InvariantCulture);
            DeadlineMode = s.DeadlineAsap ? 0 : 1; DeadlineText = s.DeadlineCustom.ToString(TimeFmt, CultureInfo.InvariantCulture);
            UseGmt = s.UseGmt; Randomize = s.Random; Verbosity = s.Verbosity == 5 ? 1 : s.Verbosity == 1 ? 2 : 0;
            DeployEnabled = s.Enabled; Ux = s.Ux; OverrideSW = s.OverrideSW; RebootOutside = s.RebootOutside;
            SupWs = s.SupWs; SupSrv = s.SupSrv; WriteFilter = s.WriteFilter; PostReboot = s.PostReboot; SoftDeadline = s.SoftDeadline;
            DpLocal = s.DpLocal; DpRemote = s.DpRemote; Metered = s.Metered; Wumu = s.Wumu; Wol = s.Wol;
            SubTargets = s.SubTargets; MomDis = s.MomDis; MomFail = s.MomFail;
            UpdatePreview();
        }

        /// <summary>Arayüzden ayar nesnesi; hata metni err'e.</summary>
        private SugDeploySettings ReadSettings(out string err)
        {
            err = null;
            var s = new SugDeploySettings
            {
                NameFormat = (_nameFormat ?? "").Trim(), Description = _description ?? "", Required = _deployType == 0,
                StartAsap = _startMode == 0, DeadlineAsap = _deadMode == 0, UseGmt = _useGmt, Random = _random,
                Verbosity = _verbosity == 1 ? 5 : _verbosity == 2 ? 1 : 10, Enabled = _enabled, Ux = _ux,
                OverrideSW = _overrideSw, RebootOutside = _rebootOut, SupWs = _supWs, SupSrv = _supSrv, WriteFilter = _writeFilter,
                PostReboot = _postReboot, SoftDeadline = _soft, DpLocal = _dpLocal, DpRemote = _dpRemote, Metered = _metered, Wumu = _wumu,
                Wol = _wol, SubTargets = _sub, MomDis = _momDis, MomFail = _momFail
            };
            DateTime d;
            if (!s.StartAsap)
            {
                if (!DateTime.TryParseExact((_startText ?? "").Trim(), TimeFmt, CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) { err = "Başlangıç zamanı '" + TimeFmt + "' biçiminde olmalı."; return null; }
                s.StartCustom = d;
            }
            if (s.Required && !s.DeadlineAsap)
            {
                if (!DateTime.TryParseExact((_deadText ?? "").Trim(), TimeFmt, CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) { err = "Deadline '" + TimeFmt + "' biçiminde olmalı."; return null; }
                s.DeadlineCustom = d;
            }
            err = s.Validate();
            return err == null ? s : null;
        }

        private void UpdatePreview()
        {
            if (Cols == null) return;
            var first = Cols.FirstOrDefault(c => c.IsChecked);
            var col = first != null ? first.Col : new DeployCollection { CollectionID = "COLID001", Name = "<Koleksiyon>" };
            string fmt = string.IsNullOrWhiteSpace(_nameFormat) ? "{SUG} to {CollectionName}" : _nameFormat.Trim();
            PreviewName = SugDeployService.DeploymentName(fmt, _selSug != null ? _selSug.Name : "<SUG>", col);
            uint dp = (uint)((_dpLocal ? 16 : 0) + (_dpRemote ? 64 : 0) + (_metered ? 524288 : 0) + (_wumu ? 262144 : 0));
            DpLocalityText = "DPLocality değeri: " + dp + "   (Program.cs varsayılanı: 524368)";
            DeploySummary = "SUG: " + (_selSug != null ? _selSug.Name + " (CI_ID " + _selSug.CiId + ")" : "(seçilmedi)") +
                            "  ·  işaretli koleksiyon: " + Cols.Count(c => c.IsChecked) + "  ·  tür: " + (_deployType == 0 ? "Required" : "Available") + "  ·  DPLocality: " + dp;
        }

        // ---------- deploy ----------

        private sealed class PlanItem
        {
            public DeployCollection Col;
            public string DeployName = "";
            public bool Ok;
            public string Note = "";
            public int Linked = -1;
        }

        /// <summary>
        /// Akış (DeployControl.ps1 Invoke-Deploy): ayar doğrula → SUG'ı ve koleksiyonları canlı doğrula + güncel deploy bilgisi →
        /// plan (cihaz koleksiyonu değil / ad boş / aynı adlı deployment var = atla; bu SUG zaten deploy edilmişse uyar) →
        /// onay (DRY-RUN = betikteki "Simülasyon") → her koleksiyon için SMS_UpdateGroupAssignment oluştur → bilgiyi yenile.
        /// </summary>
        private void Deploy()
        {
            string err;
            var s = ReadSettings(out err);
            if (s == null) { Ui.Warn(err, "Deploy ayarları"); return; }
            var sug = _selSug;
            var picked = Cols.Where(c => c.IsChecked).Select(c => c.Col).ToList();
            if (sug == null || picked.Count == 0) return;
            if (!H.RequireConnection() || IsBusy) return;
            var site = H.Site;
            var names = SugNames();
            var ids = picked.Select(c => c.CollectionID).ToList();
            Log("Deploy hazırlığı: SUG CI_ID " + sug.CiId + ", " + ids.Count + " koleksiyon doğrulanıyor...");

            Track(H.Jobs.StartSingle("SUG deploy hazırlığı", Module, ct =>
            {
                var sugRow = site.Query("SELECT CI_ID, LocalizedDisplayName, NumberOfUpdates FROM SMS_AuthorizationList WHERE CI_ID = " + sug.CiId.ToString(CultureInfo.InvariantCulture)).FirstOrDefault();
                if (sugRow == null) throw new InvalidOperationException("CI_ID " + sug.CiId + " ile bir Software Update Group bulunamadı (silinmiş olabilir).");
                var live = SugDeployService.LoadCollections(site, ids);
                var asg = SugDeployService.LoadAssignments(site, names);
                var mem = SugDeployService.LoadMembers(site, sug.CiId);   // dağıtıma bağlanacak güncellemeler
                return Tuple.Create(sugRow.Str("LocalizedDisplayName"), mem, live, asg);
            }, (prep, e2, cancelled) =>
            {
                if (prep == null) { Log("Deploy hazırlığı başarısız: " + (cancelled ? Texts.Cancelled : e2), "ERROR"); Ui.Error(cancelled ? Texts.Cancelled : e2); return; }
                string sugName = prep.Item1; var members = prep.Item2;
                if (members.Ids.Count == 0)
                {
                    Log("SUG'da güncelleme yok ya da üyeleri okunamadı (CI_ID " + sug.CiId + "); dağıtım oluşturulmadı.", "ERROR");
                    Ui.Error("'" + sugName + "' içinde güncelleme bulunamadı; dağıtım oluşturulmadı.", "SUG deploy");
                    return;
                }
                Log("SUG üyeleri okundu: " + members.Ids.Count + " güncelleme" + (members.Expired > 0 ? ", " + members.Expired + " süresi dolmuş" : "") +
                    (members.NoContent.Count > 0 ? ", " + members.NoContent.Count + " içeriği indirilmemiş" : "") + (members.CheckError.Length > 0 ? " (içerik durumu okunamadı: " + members.CheckError + ")" : "") + ".",
                    members.NoContent.Count > 0 ? "WARN" : "INFO");
                if (!string.Equals(sugName, sug.Name, StringComparison.Ordinal)) Log("Listedeki SUG adı ('" + sug.Name + "') SCCM'deki addan ('" + sugName + "') farklı; SCCM'deki ad kullanılacak.", "WARN");
                _assignmentNames = new HashSet<string>(prep.Item4.Select(a => a.Name ?? ""), StringComparer.OrdinalIgnoreCase);
                SugDeployService.ApplyAssignments(Cols.Select(c => c.Col), prep.Item4);
                var liveMap = prep.Item3.ToDictionary(c => c.CollectionID, StringComparer.OrdinalIgnoreCase);

                var plan = new List<PlanItem>();
                foreach (var c in picked)
                {
                    var it = new PlanItem { Col = c };
                    DeployCollection lc;
                    if (!liveMap.TryGetValue(c.CollectionID, out lc)) { it.Note = "SCCM'de bulunamadı (silinmiş olabilir)"; plan.Add(it); continue; }
                    c.Name = lc.Name; c.MemberCount = lc.MemberCount; c.CollectionType = lc.CollectionType;
                    it.DeployName = SugDeployService.DeploymentName(s.NameFormat, sugName, c);
                    if (c.CollectionType != 2) it.Note = "cihaz koleksiyonu değil";
                    else if (it.DeployName.Length == 0) it.Note = "deployment adı boş";
                    else if (_assignmentNames.Contains(it.DeployName)) it.Note = "aynı adlı deployment zaten var";
                    else
                    {
                        it.Ok = true;
                        var prior = SugDeployService.ForSug(c, sug.CiId);
                        if (prior != null) it.Note = "DİKKAT: bu SUG bu koleksiyona zaten deploy edilmiş (" + prior.CreatedText + ", \"" + prior.Name + "\")";
                    }
                    plan.Add(it);
                }
                SaveCache();
                RefreshRows();
                foreach (var sk in plan.Where(p => !p.Ok)) Log("[" + sk.Col.CollectionID + "] atlanacak: " + sk.Note, "WARN");
                var todo = plan.Where(p => p.Ok).ToList();
                if (todo.Count == 0) { Ui.Info("Deploy edilecek koleksiyon kalmadı (hepsi atlandı). Ayrıntılar günlükte."); return; }
                ConfirmAndCreate(site, sug.CiId, sugName, members, s, todo, plan.Count - todo.Count);
            }));
        }

        private void ConfirmAndCreate(SmsSite site, uint sugId, string sugName, SugMembers members, SugDeploySettings s, List<PlanItem> todo, int skipped)
        {
            int sugTotal = members.Ids.Count;
            var lines = todo.Take(15).Select(t => "• " + t.Col.Name + " (" + t.Col.CollectionID + ") → \"" + t.DeployName + "\"" + (t.Note.Length > 0 ? "\n    " + t.Note : "")).ToList();
            if (todo.Count > 15) lines.Add("... ve " + (todo.Count - 15) + " koleksiyon daha.");
            string extra = "Tür: " + (s.Required ? "Required" : "Available (deadline yok)") + "  ·  DPLocality: " + s.DpLocality + "\n\n" + string.Join("\n", lines) +
                           (skipped > 0 ? "\n\nATLANACAK: " + skipped + " koleksiyon (ayrıntı günlükte)." : "") +
                           (members.NoContent.Count > 0 ? "\n\nUYARI: " + members.NoContent.Count + " güncellemenin içeriği hiçbir dağıtım paketine indirilmemiş; istemciler bunları indiremez: " +
                               string.Join(", ", members.NoContent.Take(10)) + (members.NoContent.Count > 10 ? " ..." : "") : "");
            string warn = s.Required ? "Seçilen koleksiyonlardaki istemcilere güncellemeler ZORUNLU olarak dağıtılacak." : null;
            var targets = todo.Select(t => t.Col.CollectionID + " " + t.Col.Name).ToList();
            var c = ConfirmDialog.Show("SUG deploy (" + todo.Count + " koleksiyon)", "SUG: " + sugName + " (CI_ID " + sugId + ", " + sugTotal + " güncelleme)",
                targets, "koleksiyon", extra, warn, warn != null ? "Zorunlu dağıtımın etkisini anladım" : null);
            if (c == null) { Log("Kullanıcı deploy işlemini iptal etti.", "WARN"); return; }

            if (c.DryRun)
            {
                foreach (var t in todo)
                {
                    Log("[DRY-RUN] [" + t.Col.CollectionID + "] '" + t.DeployName + "' oluşturulacaktı. Ayarlar:", "WARN");
                    foreach (var p in SugDeployService.BuildProps(sugId, members.Ids, t.Col.CollectionID, t.DeployName, s))
                        Log("      " + p.Name + " = " + p.ValueText + (p.Optional ? "  (isteğe bağlı)" : ""));
                }
                H.Log(Module, "-", "SUG deploy [DRY-RUN]", OpState.Warn, sugName + " -> " + todo.Count + " koleksiyon");
                H.Status("SUG deploy: DRY-RUN, hiçbir deployment oluşturulmadı (" + todo.Count + " koleksiyon). Ayrıntılar günlükte.");
                return;
            }

            Log("İşlem başladı. SUG='" + sugName + "', koleksiyon=" + todo.Count);
            H.Log(Module, "-", "SUG deploy BASLADI", OpState.Ok, sugName + " (CI_ID " + sugId + ") -> " + todo.Count + " koleksiyon");
            Track(H.Jobs.StartSingle("SUG deploy (" + todo.Count + " koleksiyon)", Module, ct =>
            {
                var res = new List<Tuple<PlanItem, string, string, List<string>>>();   // item, AssignmentID, hata, notlar
                foreach (var t in todo)
                {
                    if (ct.IsCancellationRequested) { res.Add(Tuple.Create(t, "", Texts.Cancelled, new List<string>())); continue; }
                    var notes = new List<string>();
                    try
                    {
                        int linked;
                        string id = SugDeployService.Create(site, SugDeployService.BuildProps(sugId, members.Ids, t.Col.CollectionID, t.DeployName, s), notes, out linked);
                        if (linked >= 0 && linked < members.Ids.Count) notes.Add("SCCM dağıtıma " + members.Ids.Count + " güncellemenin " + linked + " tanesini bağladı.");
                        t.Linked = linked;
                        res.Add(Tuple.Create(t, id, (string)null, notes));
                    }
                    catch (Exception ex) { res.Add(Tuple.Create(t, "", ErrorText.Innermost(ex), notes)); }
                }
                return res;
            }, (res, e3, cancelled) =>
            {
                if (res == null) { Log("Deploy işi tamamlanamadı: " + (cancelled ? Texts.Cancelled : e3), "ERROR"); return; }
                int ok = 0, fail = 0;
                foreach (var r in res)
                {
                    foreach (var n in r.Item4) Log("[" + r.Item1.Col.CollectionID + "] " + n, "WARN");
                    if (r.Item3 == null)
                    {
                        ok++; _assignmentNames.Add(r.Item1.DeployName);
                        Log("[" + r.Item1.Col.CollectionID + "] Deployment oluşturuldu. AssignmentName='" + r.Item1.DeployName + "', AssignmentID=" + r.Item2 +
                            (r.Item1.Linked >= 0 ? ", bağlı güncelleme=" + r.Item1.Linked : ""), "OK");
                        H.Log(Module, r.Item1.Col.CollectionID, "SUG deploy", OpState.Ok, r.Item1.DeployName + " | AssignmentID " + r.Item2);
                    }
                    else
                    {
                        fail++;
                        Log("[" + r.Item1.Col.CollectionID + "] Deployment oluşturulamadı: " + r.Item3, "ERROR");
                        H.Log(Module, r.Item1.Col.CollectionID, "SUG deploy", OpState.Fail, r.Item1.DeployName + " | " + r.Item3);
                    }
                }
                string msg = "Oluşturulan: " + ok + "  ·  hatalı: " + fail + "  ·  atlanan: " + skipped;
                Log(msg);
                H.Status("SUG deploy: " + msg);
                if (fail > 0) Ui.Warn(msg + "\n\nAyrıntılar günlükte.", "SUG deploy");
                if (ok > 0) Later(() => RefreshAssignments(null));
            }));
        }

        public override IEnumerable<PaletteCommand> Palette()
        {
            yield return new PaletteCommand { Text = "Dağıtım izleme: dağıtım ara", Screen = Title, Execute = () => TabIndex = 0 };
            yield return new PaletteCommand { Text = "Seçili dağıtımın özetlemesini çalıştır (Run Summarization)", Screen = Title, Execute = () => { TabIndex = 0; Summarize(null); } };
            yield return new PaletteCommand { Text = "SUG deploy (DeployControl)", Screen = Title, Execute = () => TabIndex = 1 };
        }
    }
}

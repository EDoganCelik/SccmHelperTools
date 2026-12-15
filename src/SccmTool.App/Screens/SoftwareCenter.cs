using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using SccmTool.Core;

namespace SccmTool.App
{
    /// <summary>Uzak Yazılım Merkezi satırı: BİR cihazda BİR öğe (uygulama / güncelleştirme / paket / TS / uyumluluk).</summary>
    public sealed class ScEntry : ObservableObject
    {
        private bool _checked;
        private string _lastAction = "";

        public string Host { get; set; }
        public string Category { get; set; }
        /// <summary>Gruplama anahtarı (aynı öğe tüm cihazlarda aynı anahtar): kategori + Id / UpdateID / PackageID+ProgramID / Name.</summary>
        public string GroupKey { get; set; }
        public string GroupTitle { get; set; }
        public string GroupSub { get; set; }
        public ScItem Item { get; set; }
        public string StatusText { get { return Item.StatusText; } }
        public string ErrorCode { get { return Item.ErrorCode; } }
        public string Kind { get { return Item.Kind; } }
        /// <summary>ok | warn | fail | todo (filtre + grup özeti).</summary>
        public string Bucket { get { return Item.Kind.Length > 0 ? Item.Kind : "todo"; } }
        public string Info { get; set; }
        public bool CanInstall { get; set; }
        public bool CanUninstall { get; set; }
        public bool CanRepair { get; set; }
        public bool IsChecked { get { return _checked; } set { SetProperty(ref _checked, value); } }
        public string LastAction { get { return _lastAction; } set { SetProperty(ref _lastAction, value ?? ""); } }
    }

    /// <summary>"Cihazlar" sekmesi satırı: okuma durumu ve özet.</summary>
    public sealed class ScHostRow : ObservableObject
    {
        private string _status = "", _kind = "", _user = "", _ccm = "", _summary = "", _online = "";
        public string Host { get; set; }
        public string Online { get { return _online; } set { SetProperty(ref _online, value); } }
        public string User { get { return _user; } set { SetProperty(ref _user, value); } }
        public string CcmExec { get { return _ccm; } set { SetProperty(ref _ccm, value); } }
        public string Summary { get { return _summary; } set { SetProperty(ref _summary, value); } }
        public string Status { get { return _status; } set { SetProperty(ref _status, value); } }
        public string Kind { get { return _kind; } set { SetProperty(ref _kind, value); } }
    }

    internal sealed class ScHostData
    {
        public ReachResult Reach;
        public string Error;
        public string User = "";
        public string CcmExec = "";
        public List<ScApp> Apps; public string AppsError;
        public List<ScUpdate> Updates; public string UpdatesError;
        public List<ScProgram> Programs; public string ProgramsError;
        public List<ScBaseline> Baselines; public string BaselinesError;
    }

    /// <summary>Grup başlığındaki özet: "12 cihaz · Yüklü 9 · Sürüyor 1 · Hata 2 · Bekleyen 0".</summary>
    public sealed class ScGroupSummaryConverter : IValueConverter, IMultiValueConverter
    {
        /// <summary>MultiBinding: [0] = grubun Items, diğerleri yalnız yeniden hesaplatmak için (ItemCount, Revision).</summary>
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            return Convert(values != null && values.Length > 0 ? values[0] : null, targetType, parameter, culture);
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) { throw new NotSupportedException(); }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var items = value as System.Collections.IEnumerable;
            if (items == null) return "";
            var l = items.OfType<ScEntry>().ToList();
            if (l.Count == 0) return "";
            string okWord = l[0].Category == "Uyumluluk" ? "Uyumlu" : l[0].Category == "Paket" || l[0].Category == "Task Sequence" ? "Başarılı" : "Yüklü";
            string todoWord = l[0].Category == "Uyumluluk" ? "Değerlendirilmedi" : l[0].Category == "Paket" || l[0].Category == "Task Sequence" ? "Çalışmadı" : "Yüklü değil";
            var parts = new List<string> { l.Count + " cihaz" };
            int ok = l.Count(e => e.Bucket == "ok"), warn = l.Count(e => e.Bucket == "warn"), fail = l.Count(e => e.Bucket == "fail"), todo = l.Count(e => e.Bucket == "todo");
            if (ok > 0) parts.Add(okWord + " " + ok);
            if (todo > 0) parts.Add(todoWord + " " + todo);
            if (warn > 0) parts.Add("Sürüyor/bekliyor " + warn);
            if (fail > 0) parts.Add("Hata " + fail);
            return string.Join("  ·  ", parts);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) { throw new NotSupportedException(); }
    }

    /// <summary>Grubun genel rengi: içinde hata varsa fail, sürüyorsa warn, hepsi tamamsa ok.</summary>
    public sealed class ScGroupKindConverter : IValueConverter, IMultiValueConverter
    {
        /// <summary>MultiBinding: [0] = grubun Items, diğerleri yalnız yeniden hesaplatmak için (ItemCount, Revision).</summary>
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            return Convert(values != null && values.Length > 0 ? values[0] : null, targetType, parameter, culture);
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) { throw new NotSupportedException(); }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var l = (value as System.Collections.IEnumerable ?? new object[0]).OfType<ScEntry>().ToList();
            if (l.Count == 0) return "";
            if (l.Any(e => e.Bucket == "fail")) return "fail";
            if (l.Any(e => e.Bucket == "warn")) return "warn";
            if (l.All(e => e.Bucket == "ok")) return "ok";
            return "";
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) { throw new NotSupportedException(); }
    }

    /// <summary>
    /// Uzak Yazılım Merkezi — Right Click Tools "Remote Software Center" benzeri, ÇOK CİHAZLI:
    /// Hedefler'deki cihazların Software Center içeriği (en fazla 10 cihaz aynı anda) okunur ve öğe bazında GRUPLANIR
    /// (Uygulamalar / Güncelleştirmeler / Paketler / Task Sequence'ler / Uyumluluk). Her grup açılır-kapanır; altında cihaz satırları.
    /// Satırdaki düğme o cihazda TEK işlem yapar; işaretlenen satırlara toplu işlem yapılabilir.
    /// Listeleme salt okur; her eylem onay (GERÇEK / DRY-RUN, üst sınır) ister ve işlem kaydına yazılır.
    /// Cihaz önce erişilebilirlik + kimlik kontrolünden geçer (IP başka cihazdaysa okunmaz / işlem yapılmaz).
    /// </summary>
    public sealed class SoftwareCenterViewModel : ScreenViewModel
    {
        public static readonly string[] StatusFilters = { "Tüm durumlar", "Hata", "Sürüyor / bekliyor", "Yüklü değil / çalışmadı", "Yüklü / başarılı / uyumlu" };
        private static readonly string[] Buckets = { "", "fail", "warn", "todo", "ok" };

        private readonly Dictionary<string, ScHostRow> _hostRows = NameMap.Create<ScHostRow>();
        private readonly HashSet<string> _refreshHosts = NameMap.Set();
        private string _addHost = "";
        private string _filter = "";
        private int _statusFilter;
        private int _tab;
        private bool _expanded;
        private string _header = "Hedefler'deki cihazları okumak için 'Hedeflerden oku'ya basın. Tek cihaz eklemek için yandaki kutuyu kullanın.";
        private JobInfo _job;
        private DispatcherTimer _refreshTimer;

        public override string Title { get { return "Yazılım Merkezi"; } }
        public override string Glyph { get { return ""; } }
        public override string Module { get { return "Uzak Yazilim Merkezi"; } }

        public ObservableCollection<ScHostRow> HostRows { get; private set; }
        public ObservableCollection<ScEntry> AppEntries { get; private set; }
        public ObservableCollection<ScEntry> UpdateEntries { get; private set; }
        public ObservableCollection<ScEntry> PackageEntries { get; private set; }
        public ObservableCollection<ScEntry> TsEntries { get; private set; }
        public ObservableCollection<ScEntry> BaselineEntries { get; private set; }
        public ICollectionView AppsView { get; private set; }
        public ICollectionView UpdatesList { get; private set; }
        public ICollectionView PackagesView { get; private set; }
        public ICollectionView TsView { get; private set; }
        public ICollectionView BaselinesView { get; private set; }
        public ICollectionView HostsView { get; private set; }
        public List<string> StatusFilterItems { get { return StatusFilters.ToList(); } }

        public ICommand ReadTargetsCommand { get; private set; }
        public ICommand AddHostCommand { get; private set; }
        public ICommand RereadCommand { get; private set; }
        public ICommand CancelCommand { get; private set; }
        public ICommand ClearCommand { get; private set; }
        public ICommand CheckAllCommand { get; private set; }
        public ICommand UncheckAllCommand { get; private set; }
        public ICommand ExpandAllCommand { get; private set; }
        public ICommand CollapseAllCommand { get; private set; }
        public ICommand CheckGroupCommand { get; private set; }
        // satır (tek cihaz) eylemleri — CommandParameter = ScEntry
        public ICommand RowInstallCommand { get; private set; }
        public ICommand RowUninstallCommand { get; private set; }
        public ICommand RowRepairCommand { get; private set; }
        public ICommand RowRunCommand { get; private set; }
        public ICommand RowRerunCommand { get; private set; }
        public ICommand BulkRerunPackagesCommand { get; private set; }
        public ICommand BulkRerunTsCommand { get; private set; }
        public ICommand RowEvaluateCommand { get; private set; }
        public ICommand RowCardCommand { get; private set; }
        public ICommand RowRereadCommand { get; private set; }
        // toplu (işaretliler) eylemleri
        public ICommand BulkInstallAppsCommand { get; private set; }
        public ICommand BulkUninstallAppsCommand { get; private set; }
        public ICommand BulkRepairAppsCommand { get; private set; }
        public ICommand BulkInstallUpdatesCommand { get; private set; }
        public ICommand BulkRunPackagesCommand { get; private set; }
        public ICommand BulkRunTsCommand { get; private set; }
        public ICommand BulkEvaluateCommand { get; private set; }

        public SoftwareCenterViewModel()
        {
            HostRows = new ObservableCollection<ScHostRow>();
            AppEntries = new ObservableCollection<ScEntry>();
            UpdateEntries = new ObservableCollection<ScEntry>();
            PackageEntries = new ObservableCollection<ScEntry>();
            TsEntries = new ObservableCollection<ScEntry>();
            BaselineEntries = new ObservableCollection<ScEntry>();
            AppsView = MakeView(AppEntries); UpdatesList = MakeView(UpdateEntries); PackagesView = MakeView(PackageEntries);
            TsView = MakeView(TsEntries); BaselinesView = MakeView(BaselineEntries);
            HostsView = CollectionViewSource.GetDefaultView(HostRows);
            HostsView.SortDescriptions.Add(new SortDescription("Host", ListSortDirection.Ascending));
            HostsView.Filter = o => _filter.Length == 0 || ((ScHostRow)o).Host.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0;

            Func<bool> idle = () => !IsBusy;
            Func<object, bool> rowOk = p => !IsBusy && p is ScEntry;
            ReadTargetsCommand = new RelayCommand(ReadTargets, idle);
            AddHostCommand = new RelayCommand(() => Open(new[] { _addHost }, true), idle);
            RereadCommand = new RelayCommand(() => Load(_hostRows.Keys.ToList()), () => !IsBusy && _hostRows.Count > 0);
            CancelCommand = new RelayCommand(CancelJob, () => IsBusy);
            ClearCommand = new RelayCommand(ClearAll, () => !IsBusy && _hostRows.Count > 0);
            CheckAllCommand = new RelayCommand(() => SetChecked(true), () => _hostRows.Count > 0);
            UncheckAllCommand = new RelayCommand(() => SetChecked(false), () => _hostRows.Count > 0);
            ExpandAllCommand = new RelayCommand(() => SetExpanded(true));
            CollapseAllCommand = new RelayCommand(() => SetExpanded(false));
            CheckGroupCommand = new RelayCommand(p => CheckGroup(p as string));

            RowInstallCommand = new RelayCommand(p => RowAction(p as ScEntry, "Install"), rowOk);
            RowUninstallCommand = new RelayCommand(p => RowAction(p as ScEntry, "Uninstall"), rowOk);
            RowRepairCommand = new RelayCommand(p => RowAction(p as ScEntry, "Repair"), rowOk);
            RowRunCommand = new RelayCommand(p => RowAction(p as ScEntry, "Run"), rowOk);
            RowRerunCommand = new RelayCommand(p => RowAction(p as ScEntry, "Rerun"), rowOk);
            RowEvaluateCommand = new RelayCommand(p => RowAction(p as ScEntry, "Evaluate"), rowOk);
            RowCardCommand = new RelayCommand(p => { var e = p as ScEntry; var h = e != null ? e.Host : p as string; if (!string.IsNullOrEmpty(h)) H.Main.OpenCard(h, null); });
            RowRereadCommand = new RelayCommand(p => { var h = p as string; if (!string.IsNullOrEmpty(h)) Load(new[] { h }); }, p => !IsBusy);

            BulkInstallAppsCommand = new RelayCommand(() => Bulk(AppEntries, "Install"), idle);
            BulkUninstallAppsCommand = new RelayCommand(() => Bulk(AppEntries, "Uninstall"), idle);
            BulkRepairAppsCommand = new RelayCommand(() => Bulk(AppEntries, "Repair"), idle);
            BulkInstallUpdatesCommand = new RelayCommand(() => Bulk(UpdateEntries, "Install"), idle);
            BulkRunPackagesCommand = new RelayCommand(() => Bulk(PackageEntries, "Run"), idle);
            BulkRunTsCommand = new RelayCommand(() => Bulk(TsEntries, "Run"), idle);
            BulkRerunPackagesCommand = new RelayCommand(() => Bulk(PackageEntries, "Rerun"), idle);
            BulkRerunTsCommand = new RelayCommand(() => Bulk(TsEntries, "Rerun"), idle);
            BulkEvaluateCommand = new RelayCommand(() => Bulk(BaselineEntries, "Evaluate"), idle);
        }

        private ICollectionView MakeView(ObservableCollection<ScEntry> src)
        {
            var v = (ListCollectionView)CollectionViewSource.GetDefaultView(src);
            v.SortDescriptions.Add(new SortDescription("GroupTitle", ListSortDirection.Ascending));
            v.SortDescriptions.Add(new SortDescription("GroupKey", ListSortDirection.Ascending));
            v.SortDescriptions.Add(new SortDescription("Host", ListSortDirection.Ascending));
            v.GroupDescriptions.Add(new PropertyGroupDescription("GroupKey"));
            v.Filter = o => Matches((ScEntry)o);
            return v;
        }

        private bool Matches(ScEntry e)
        {
            if (_statusFilter > 0 && e.Bucket != Buckets[_statusFilter]) return false;
            if (_filter.Length == 0) return true;
            string hay = e.GroupTitle + " " + e.GroupSub + " " + e.Host + " " + e.StatusText + " " + e.ErrorCode + " " + e.LastAction;
            return hay.IndexOf(_filter, StringComparison.CurrentCultureIgnoreCase) >= 0;
        }

        private IEnumerable<ICollectionView> EntryViews { get { return new[] { AppsView, UpdatesList, PackagesView, TsView, BaselinesView }; } }
        private IEnumerable<ObservableCollection<ScEntry>> AllEntries { get { return new[] { AppEntries, UpdateEntries, PackageEntries, TsEntries, BaselineEntries }; } }

        // ---------- bağlanabilir özellikler ----------

        public bool IsBusy { get { return _job != null && _job.IsRunning; } }
        private int _revision;
        /// <summary>Grup başlığı özetlerini yeniden hesaplatmak için (satır durumları değiştikçe artar).</summary>
        public int Revision { get { return _revision; } }
        private void Bump() { _revision++; OnPropertyChanged("Revision"); }
        public string Header { get { return _header; } private set { SetProperty(ref _header, value); } }
        public string AddHostText { get { return _addHost; } set { SetProperty(ref _addHost, (value ?? "").Trim()); } }
        public int TabIndex { get { return _tab; } set { SetProperty(ref _tab, value); } }
        /// <summary>Gruplar açık mı (Tümünü aç / kapat; görünüm yenilenince yeni gruplar bu değerle gelir).</summary>
        public bool GroupsExpanded { get { return _expanded; } }

        public string FilterText
        {
            get { return _filter; }
            set { if (SetProperty(ref _filter, (value ?? "").Trim())) RefreshViews(); }
        }

        public int StatusFilter
        {
            get { return _statusFilter; }
            set { if (SetProperty(ref _statusFilter, value)) RefreshViews(); }
        }

        public string HostsHeader { get { return "Cihazlar" + Count(HostRows.Count); } }
        public string AppsHeader { get { return "Uygulamalar" + Count(Groups(AppEntries)); } }
        public string UpdatesHeader { get { return "Güncelleştirmeler" + Count(Groups(UpdateEntries)); } }
        public string PackagesHeader { get { return "Paketler" + Count(Groups(PackageEntries)); } }
        public string TsHeader { get { return "Task Sequence'ler" + Count(Groups(TsEntries)); } }
        public string BaselinesHeader { get { return "Uyumluluk" + Count(Groups(BaselineEntries)); } }
        public string CheckedText
        {
            get
            {
                int n = AllEntries.Sum(c => c.Count(e => e.IsChecked));
                return n == 0 ? "İşaretli satır yok — satırdaki düğmeyle tek cihazda işlem yapabilir ya da satırları işaretleyip toplu işlem yapabilirsiniz." : n + " satır işaretli";
            }
        }

        private static int Groups(IEnumerable<ScEntry> c) { return c.Select(e => e.GroupKey).Distinct().Count(); }
        private static string Count(int n) { return n > 0 ? "  (" + n.ToString(CultureInfo.InvariantCulture) + ")" : ""; }

        private void RefreshViews()
        {
            foreach (var v in EntryViews) v.Refresh();
            HostsView.Refresh();
        }

        private void RaiseHeaders()
        {
            foreach (var n in new[] { "HostsHeader", "AppsHeader", "UpdatesHeader", "PackagesHeader", "TsHeader", "BaselinesHeader", "CheckedText" }) OnPropertyChanged(n);
        }

        // ---------- açma / okuma ----------

        private void ReadTargets()
        {
            var hosts = H.Targets.Valid.ToList();
            if (hosts.Count == 0) { Ui.Info("Hedefler listesi boş. Sağdaki Hedefler paneline cihaz adlarını yazın."); return; }
            Open(hosts, false);
        }

        /// <summary>Dışarıdan (Cihaz Kartı, sağ tık): cihazları ekler (append) ya da listeyi bunlarla değiştirir ve okur.</summary>
        public void Open(IList<string> hosts, bool append)
        {
            var valid = hosts.Select(h => (h ?? "").Trim()).Where(HostName.IsValid).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (valid.Count == 0) { Ui.Warn("Geçerli bir bilgisayar adı girin."); return; }
            if (IsBusy) { Ui.Info("Önceki okuma sürüyor; bitince tekrar deneyin (ya da İptal)."); return; }
            if (!append) ClearAll();
            AddHostText = "";
            Load(valid);
        }

        private void ClearAll()
        {
            foreach (var c in AllEntries) c.Clear();
            HostRows.Clear();
            _hostRows.Clear();
            RaiseHeaders();
            Header = "Liste temizlendi.";
        }

        private void Load(IList<string> hosts)
        {
            if (hosts.Count == 0 || IsBusy) return;
            foreach (var h in hosts)
            {
                ScHostRow row;
                if (!_hostRows.TryGetValue(h, out row))
                {
                    row = new ScHostRow { Host = h };
                    _hostRows[h] = row;
                    HostRows.Add(row);
                }
                row.Status = Texts.Pending; row.Kind = "";
            }
            RaiseHeaders();
            Header = hosts.Count + " cihaz okunuyor (aynı anda en fazla 10)...";
            var job = H.Jobs.Start("Yazılım Merkezi okuma (" + hosts.Count + " cihaz)", Module, hosts.ToList(), (h, ct) => ReadHost(h, ct), ApplyHost);
            TrackJob(job, () =>
            {
                int bad = HostRows.Count(r => r.Kind == "fail");
                Header = HostRows.Count + " cihaz · " + (HostRows.Count - bad) + " okundu" + (bad > 0 ? " · " + bad + " okunamadı (Cihazlar sekmesi)" : "") +
                         " · " + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                H.Log(Module, "-", "Okuma", bad > 0 ? OpState.Warn : OpState.Ok, hosts.Count + " cihaz, " + bad + " okunamadi");
            });
        }

        private static ScHostData ReadHost(string host, System.Threading.CancellationToken ct)
        {
            var s = new ScHostData { Reach = AppHost.Current.Reach.Check(host) };
            if (!s.Reach.Online || s.Reach.Identity != IdentityState.Verified)
            {
                s.Error = !s.Reach.DnsOk ? "DNS'te yok (" + s.Reach.DnsText + ")" : !s.Reach.Online ? "Cevrimdisi" :
                          s.Reach.Identity == IdentityState.Exempt ? "Sadece ping listesinde (istemciye baglanilmaz)" :
                          "Kimlik dogrulanamadi (" + s.Reach.IdentityText + ")";
                return s;
            }
            s.User = LoggedOnUserReader.Read(host);
            try { s.CcmExec = ServiceStatusReader.Check(host, new string[0], false).CcmExec; } catch (Exception ex) { s.CcmExec = "Okunamadi: " + ex.Message; }
            ct.ThrowIfCancellationRequested();
            try { s.Apps = SoftwareCenterService.ListApplications(host); } catch (Exception ex) { s.AppsError = WmiErrorClassifier.Classify(ex).Text; }
            ct.ThrowIfCancellationRequested();
            try { s.Updates = SoftwareCenterService.ListUpdates(host); } catch (Exception ex) { s.UpdatesError = WmiErrorClassifier.Classify(ex).Text; }
            ct.ThrowIfCancellationRequested();
            try { s.Programs = SoftwareCenterService.ListPrograms(host); } catch (Exception ex) { s.ProgramsError = WmiErrorClassifier.Classify(ex).Text; }
            ct.ThrowIfCancellationRequested();
            try { s.Baselines = SoftwareCenterService.ListBaselines(host); } catch (Exception ex) { s.BaselinesError = WmiErrorClassifier.Classify(ex).Text; }
            return s;
        }

        private void ApplyHost(JobOutcome<ScHostData> o)
        {
            ScHostRow row;
            if (!_hostRows.TryGetValue(o.Host, out row)) return;   // bu arada liste temizlendi
            string h = o.Host;
            if (!o.Ok || o.Result == null)
            {
                row.Status = o.ErrorText; row.Kind = "fail";
                return;
            }
            var s = o.Result;
            row.Online = s.Reach.OnlineText + (s.Reach.Ip.Length > 0 ? " · " + s.Reach.Ip : "");
            if (s.Error != null) { row.Status = s.Error; row.Kind = "fail"; RemoveHostEntries(h); RaiseHeaders(); return; }
            row.User = s.User; row.CcmExec = s.CcmExec;

            var errs = new List<string>();
            if (s.AppsError != null) errs.Add("Uygulamalar: " + s.AppsError);
            if (s.UpdatesError != null) errs.Add("Guncellestirmeler: " + s.UpdatesError);
            if (s.ProgramsError != null) errs.Add("TS/Paket: " + s.ProgramsError);
            if (s.BaselinesError != null) errs.Add("Uyumluluk: " + s.BaselinesError);

            // Yalnız başarıyla okunan kategoriler yenilenir; okunamayanın eski satırları kalır
            if (s.Apps != null) ReplaceHost(AppEntries, h, s.Apps.Select(a => new ScEntry
            {
                Host = h, Category = "Uygulama", GroupKey = "A|" + a.Id, GroupTitle = a.Name, GroupSub = Join(a.Publisher, a.Version, a.Target),
                Item = a, Info = a.Deadline.Length > 0 ? "Son tarih " + a.Deadline : "", CanInstall = a.CanInstall, CanUninstall = a.CanUninstall, CanRepair = a.CanRepair
            }));
            if (s.Updates != null) ReplaceHost(UpdateEntries, h, s.Updates.Select(u => new ScEntry
            {
                Host = h, Category = "Güncelleştirme", GroupKey = "U|" + (u.UpdateId.Length > 0 ? u.UpdateId : u.Name), GroupTitle = u.Name, GroupSub = u.Kb,
                Item = u, Info = u.Deadline.Length > 0 ? "Son tarih " + u.Deadline : "", CanInstall = !u.IsInstalled
            }));
            if (s.Programs != null)
            {
                ReplaceHost(PackageEntries, h, s.Programs.Where(p => !p.IsTaskSequence).Select(p => ProgramEntry(h, p)));
                ReplaceHost(TsEntries, h, s.Programs.Where(p => p.IsTaskSequence).Select(p => ProgramEntry(h, p)));
            }
            if (s.Baselines != null) ReplaceHost(BaselineEntries, h, s.Baselines.Select(b => new ScEntry
            {
                Host = h, Category = "Uyumluluk", GroupKey = "B|" + b.BaselineName, GroupTitle = b.Name, GroupSub = "v" + b.Version + " · " + b.Target,
                Item = b, Info = b.LastEvaluation.Length > 0 ? "Son değerlendirme " + b.LastEvaluation : ""
            }));

            int apps = s.Apps != null ? s.Apps.Count : 0, upd = s.Updates != null ? s.Updates.Count(u => !u.IsInstalled) : 0;
            int fails = (s.Apps ?? new List<ScApp>()).Count(a => a.Kind == "fail") + (s.Updates ?? new List<ScUpdate>()).Count(u => u.Kind == "fail") +
                        (s.Programs ?? new List<ScProgram>()).Count(p => p.Kind == "fail") + (s.Baselines ?? new List<ScBaseline>()).Count(b => b.Kind == "fail");
            row.Summary = apps + " uygulama · " + upd + " eksik güncelleştirme · " + (s.Programs != null ? s.Programs.Count : 0) + " TS/paket · " +
                          (s.Baselines != null ? s.Baselines.Count : 0) + " uyumluluk" + (fails > 0 ? " · " + fails + " hata" : "") +
                          (s.Programs is ScProgramList ? " · TS/paket kaynağı: " + ((ScProgramList)s.Programs).Diag : "");
            row.Status = errs.Count == 0 ? "Okundu " + DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture) : "Kısmen okundu: " + string.Join(" | ", errs);
            row.Kind = errs.Count > 0 ? "warn" : fails > 0 ? "warn" : "ok";
            H.Store.RecordFacts(h, Module, new Dictionary<string, string> { { "Oturum_Acan", s.User }, { "CcmExec_Durumu", s.CcmExec } });
            H.Store.AddTimeline(h, Module, "Yazilim Merkezi okundu: " + row.Summary);
            RaiseHeaders();
            Bump();
        }

        private static ScEntry ProgramEntry(string h, ScProgram p)
        {
            return new ScEntry
            {
                Host = h, Category = p.IsTaskSequence ? "Task Sequence" : "Paket", GroupKey = (p.IsTaskSequence ? "T|" : "P|") + p.PackageId + "|" + p.ProgramId,
                GroupTitle = p.Name, GroupSub = Join(p.PackageId, p.ProgramId, p.PackageName != p.Name ? p.PackageName : ""), Item = p,
                Info = p.PolicyOnly ? "Politika: " + p.PolicySource + (p.AdvertisementId.Length > 0 ? " · " + p.AdvertisementId : "") + " · Çalıştır denenebilir, istemci reddedebilir"
                     : p.LastRunTime.Length > 0 ? "Son çalışma " + p.LastRunTime : "", CanInstall = true
            };
        }

        private static string Join(params string[] v) { return string.Join(" · ", v.Where(x => !string.IsNullOrEmpty(x))); }

        private void ReplaceHost(ObservableCollection<ScEntry> c, string host, IEnumerable<ScEntry> items)
        {
            var keepAction = c.Where(e => string.Equals(e.Host, host, StringComparison.OrdinalIgnoreCase)).ToDictionary(e => e.GroupKey, e => e.LastAction);
            for (int i = c.Count - 1; i >= 0; i--)
                if (string.Equals(c[i].Host, host, StringComparison.OrdinalIgnoreCase)) c.RemoveAt(i);
            foreach (var e in items)
            {
                string la;
                if (keepAction.TryGetValue(e.GroupKey, out la)) e.LastAction = la;   // bu oturumdaki son işlem kaybolmasın
                e.PropertyChanged += (o, ev) => { if (ev.PropertyName == "IsChecked") OnPropertyChanged("CheckedText"); };
                c.Add(e);
            }
        }

        private void RemoveHostEntries(string host)
        {
            foreach (var c in AllEntries)
                for (int i = c.Count - 1; i >= 0; i--)
                    if (string.Equals(c[i].Host, host, StringComparison.OrdinalIgnoreCase)) c.RemoveAt(i);
        }

        // ---------- seçim / gruplar ----------

        private ICollectionView CurrentView
        {
            get { return _tab == 1 ? AppsView : _tab == 2 ? UpdatesList : _tab == 3 ? PackagesView : _tab == 4 ? TsView : _tab == 5 ? BaselinesView : null; }
        }

        private void SetChecked(bool on)
        {
            var v = CurrentView;
            if (v == null) { Ui.Info("İşaretleme için bir öğe sekmesi (Uygulamalar, Güncelleştirmeler...) açın."); return; }
            foreach (ScEntry e in v) e.IsChecked = on;   // yalnız filtreden geçen (görünen) satırlar
            OnPropertyChanged("CheckedText");
        }

        private void CheckGroup(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            var v = CurrentView;
            if (v == null) return;
            var rows = v.Cast<ScEntry>().Where(e => e.GroupKey == key).ToList();
            bool on = rows.Any(e => !e.IsChecked);
            foreach (var e in rows) e.IsChecked = on;
            OnPropertyChanged("CheckedText");
        }

        /// <summary>Tüm grupları aç / kapat: değer değişir, görünümler yeniden kurulur, yeni Expander'lar bu değerle gelir.</summary>
        private void SetExpanded(bool on)
        {
            _expanded = on;
            OnPropertyChanged("GroupsExpanded");
            foreach (var v in EntryViews) v.Refresh();
        }

        public void NotifyChecked() { OnPropertyChanged("CheckedText"); }

        // ---------- eylemler ----------

        private void RowAction(ScEntry e, string action)
        {
            if (e == null) return;
            RunEntries(new List<ScEntry> { e }, action, true);
        }

        private void Bulk(ObservableCollection<ScEntry> c, string action)
        {
            // yalnız GÖRÜNEN (süzgeçten geçen) işaretli satırlar: süzgeçle gizlenmiş işaretli satır hedef olmaz
            var view = ReferenceEquals(c, AppEntries) ? AppsView : ReferenceEquals(c, UpdateEntries) ? UpdatesList : ReferenceEquals(c, PackageEntries) ? PackagesView
                     : ReferenceEquals(c, TsEntries) ? TsView : ReferenceEquals(c, BaselineEntries) ? BaselinesView : null;
            var list = view != null ? view.Cast<ScEntry>().Where(e => e.IsChecked).ToList() : c.Where(e => e.IsChecked).ToList();
            int hidden = c.Count(e => e.IsChecked) - list.Count;
            if (list.Count == 0)
            {
                Ui.Info(hidden > 0 ? hidden + " işaretli satır süzgeç yüzünden görünmüyor; işlem yalnız görünen satırlara uygulanır. Süzgeci kaldırın ya da görünen satırları işaretleyin."
                                   : "Önce satırları işaretleyin (grup başlığındaki 'Grubu işaretle' tüm cihazları işaretler).");
                return;
            }
            if (hidden > 0) H.Status(hidden + " işaretli satır süzgeç yüzünden görünmediği için işleme alınmadı.");
            RunEntries(list, action, false);
        }

        private static string OpName(string category, string action)
        {
            if (category == "Uyumluluk") return "Uyumluluk degerlendir";
            if (category == "Paket") return action == "Rerun" ? "Paket yeniden calistir (Rerun)" : "Paket calistir";
            if (category == "Task Sequence") return action == "Rerun" ? "TS yeniden calistir (Rerun)" : "TS calistir";
            if (category == "Güncelleştirme") return "Guncellestirme yukle";
            return "Uygulama " + (action == "Install" ? "yukle" : action == "Uninstall" ? "kaldir" : "onar");
        }

        private static string OpNameTr(string category, string action)
        {
            if (category == "Uyumluluk") return "Uyumluluk değerlendir";
            if (category == "Paket") return action == "Rerun" ? "Paket yeniden çalıştır (Rerun)" : "Paket çalıştır";
            if (category == "Task Sequence") return action == "Rerun" ? "Task Sequence yeniden çalıştır (Rerun)" : "Task Sequence çalıştır";
            if (category == "Güncelleştirme") return "Güncelleştirme yükle";
            return "Uygulama " + SoftwareCenterService.ActionName(action).ToLowerInvariant();
        }

        /// <summary>Onay → DRY-RUN ya da cihaz başına iş (en fazla 10 paralel) → satırlara ve işlem kaydına yaz → etkilenen cihazları 10 sn sonra yeniden oku.</summary>
        private void RunEntries(List<ScEntry> entries, string action, bool single)
        {
            if (IsBusy) { Ui.Info("Süren bir iş var; bitince tekrar deneyin."); return; }
            string category = entries[0].Category;
            // istemcinin izin vermediği uygulama eylemleri ayıklanır
            var refused = new List<ScEntry>();
            if (category == "Uygulama")
            {
                refused = entries.Where(e => action == "Install" ? !e.CanInstall : action == "Uninstall" ? !e.CanUninstall : !e.CanRepair).ToList();
                entries = entries.Except(refused).ToList();
            }
            if (category == "Güncelleştirme")
            {
                refused = entries.Where(e => !e.CanInstall).ToList();
                entries = entries.Except(refused).ToList();
            }
            if (entries.Count == 0)
            {
                Ui.Warn("Seçilen satırlarda bu işlem yapılamaz (istemci izin vermiyor ya da zaten yüklü).");
                return;
            }
            var hosts = entries.Select(e => e.Host).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
            var items = entries.GroupBy(e => e.GroupKey).Select(g => "• " + g.First().GroupTitle + "  →  " + g.Count() + " cihaz").ToList();
            string what = string.Join("\n", items.Take(15)) + (items.Count > 15 ? "\n... (+" + (items.Count - 15) + " öğe)" : "") +
                          (refused.Count > 0 ? "\n\nAtlanacak (izin yok / zaten yüklü): " + refused.Count + " satır" : "");
            string op = OpNameTr(category, action);
            string warn = null, ack = null;
            if (category == "Task Sequence")
            {
                warn = "Task Sequence başlatılacak. İşletim sistemi dağıtımı içeren bir TS cihazı yeniden başlatıp diski biçimlendirebilir; cihazların doğru olduğundan emin olun.";
                ack = "Seçilen cihazlarda TS başlatılmasının etkisini anladım";
            }
            else if (category == "Uygulama" && action == "Uninstall") warn = "Uygulama seçilen cihazlardan KALDIRILACAK. Kullanıcılar açıksa çalışmaları etkilenebilir.";
            if ((category == "Paket" || category == "Task Sequence") && (action == "Rerun" || entries.Any(e => ((ScProgram)e.Item).PolicyOnly)))
                warn = (warn != null ? warn + "\n\n" : "") +
                       "Yeniden çalıştırma (Right Click Tools 'Rerun' yöntemi): cihazdaki dağıtım politikası 'her zaman yeniden çalıştır + zorunlu' yapılıp " +
                       "dağıtımın zamanlaması tetiklenir. Program / TS daha önce çalışmış olsa da tekrar çalışır. Politika bir sonraki makine politikası güncellemesinde sunucudaki ayarlara döner.";
            var c = ConfirmDialog.Show(op + " (" + entries.Count + " satır)", what, hosts, single ? "satırdaki tek cihaz" : "işaretli satırlar", null, warn, ack);
            if (c == null) return;
            string logOp = OpName(category, action);
            if (c.DryRun)
            {
                foreach (var e in entries) e.LastAction = Now() + " DRY-RUN: istenecekti";
                H.Log(Module, "-", logOp + " [DRY-RUN]", OpState.Warn, entries.Count + " satir, " + hosts.Count + " cihaz");
                H.Status(op + ": DRY-RUN, hiçbir şey yapılmadı (" + entries.Count + " satır)");
                return;
            }
            foreach (var e in entries) e.LastAction = Now() + " " + Texts.Pending;
            var byHost = entries.GroupBy(e => e.Host, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            H.Log(Module, "-", logOp + " BASLADI", OpState.Ok, entries.Count + " satir, " + hosts.Count + " cihaz");
            var job = H.Jobs.Start(op + " (" + hosts.Count + " cihaz)", Module, hosts, (h, ct) =>
            {
                var reach = AppHost.Current.Reach.Check(h);
                if (!reach.Online || reach.Identity != IdentityState.Verified)
                    return byHost[h].Select(e => Tuple.Create(e, new ScActionResult { Text = "Atlandi: " + (reach.Online ? "kimlik dogrulanamadi" : "cevrimdisi") })).ToList();
                return Execute(h, byHost[h], category, action, ct);
            }, o =>
            {
                if (!o.Ok || o.Result == null)
                {
                    foreach (var e in byHost[o.Host]) e.LastAction = Now() + " " + o.ErrorText;
                    H.Log(Module, o.Host, logOp, OpState.Fail, o.ErrorText);
                    return;
                }
                bool anyOk = false;
                foreach (var t in o.Result)
                {
                    t.Item1.LastAction = Now() + " " + t.Item2.Text;
                    H.Log(Module, o.Host, logOp, t.Item2.Ok ? OpState.Ok : OpState.Fail, t.Item1.GroupTitle + " | " + t.Item2.Text);
                    anyOk |= t.Item2.Ok;
                }
                H.Store.SetRaw(o.Host, "Yazilim Merkezi islemleri", string.Join("\r\n", o.Result.Select(t => t.Item2.Detail).Distinct()));
                if (anyOk) lock (_refreshHosts) _refreshHosts.Add(o.Host);
                Bump();
            });
            TrackJob(job, () => { if (_refreshHosts.Count > 0) ScheduleRefresh(); });
        }

        private static List<Tuple<ScEntry, ScActionResult>> Execute(string host, List<ScEntry> list, string category, string action, System.Threading.CancellationToken ct)
        {
            var res = new List<Tuple<ScEntry, ScActionResult>>();
            if (category == "Güncelleştirme")
            {
                // Güncelleştirmeler cihaz başına TEK çağrıda (Software Center "seçilenleri yükle" gibi)
                var r = SoftwareCenterService.InstallUpdates(host, list.Select(e => ((ScUpdate)e.Item).UpdateId).ToList());
                return list.Select(e => Tuple.Create(e, r)).ToList();
            }
            foreach (var e in list)
            {
                if (ct.IsCancellationRequested) { res.Add(Tuple.Create(e, new ScActionResult { Text = Texts.Cancelled })); continue; }
                ScActionResult r;
                if (category == "Uygulama") r = SoftwareCenterService.AppAction(host, (ScApp)e.Item, action);
                else if (category == "Uyumluluk") r = SoftwareCenterService.EvaluateBaseline(host, (ScBaseline)e.Item);
                else
                {
                    var prog = (ScProgram)e.Item;
                    // Yazılım Merkezi'nde görünmeyen dağıtım ExecuteProgram'ı reddeder: doğrudan Rerun yöntemi
                    r = action == "Rerun" || prog.PolicyOnly ? SoftwareCenterService.RerunDeployment(host, prog) : SoftwareCenterService.RunProgram(host, prog);
                }
                res.Add(Tuple.Create(e, r));
            }
            return res;
        }

        /// <summary>İstemci isteği işlerken durum değişir: 10 sn sonra etkilenen cihazlar yeniden okunur.</summary>
        private void ScheduleRefresh()
        {
            if (_refreshTimer == null)
            {
                _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
                _refreshTimer.Tick += (s, e) =>
                {
                    _refreshTimer.Stop();
                    List<string> hosts;
                    lock (_refreshHosts) { hosts = _refreshHosts.Where(h => _hostRows.ContainsKey(h)).ToList(); _refreshHosts.Clear(); }
                    if (hosts.Count > 0 && !IsBusy) Load(hosts);
                };
            }
            _refreshTimer.Stop();
            _refreshTimer.Start();
        }

        // ---------- iş takibi ----------

        private void TrackJob(JobInfo job, Action onDone)
        {
            _job = job;
            OnPropertyChanged("IsBusy");
            CommandManager.InvalidateRequerySuggested();
            if (job == null) return;
            job.Finished += (s, e) => Application.Current.Dispatcher.BeginInvoke(new Action(() =>
            {
                OnPropertyChanged("IsBusy");
                CommandManager.InvalidateRequerySuggested();
                if (onDone != null) onDone();
                RaiseHeaders();
            }));
        }

        private void CancelJob()
        {
            var j = _job;
            if (j == null || !j.IsRunning) return;
            if (!Ui.Confirm("Süren iş iptal edilsin mi?\n\nTamamlananlar korunur; istemciye gönderilmiş yükleme / TS isteği geri alınamaz.", "İptal", true)) return;
            j.Cancel();
            H.Log(Module, "-", j.Title + " - IPTAL", OpState.Warn, "");
        }

        private static string Now() { return DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture); }

        public override IEnumerable<PaletteCommand> Palette()
        {
            yield return new PaletteCommand { Text = "Yazılım Merkezi: Hedeflerden oku", Screen = Title, Execute = ReadTargets };
            yield return new PaletteCommand { Text = "Yazılım Merkezi: yeniden oku", Screen = Title, Execute = () => RereadCommand.Execute(null) };
        }
    }
    /// <summary>
    /// Uzak Yazılım Merkezi tablolarında sağ tık menüsü: cihaz adlarını panoya kopyalar (yalnız yerel pano; ağ erişimi yok).
    /// Parametre: menünün açıldığı DataGridRow (ContextMenu.PlacementTarget).
    /// </summary>
    public static class ScCopy
    {
        public static readonly ICommand Host = new RelayCommand(p => Put(new[] { HostOf(RowItem(p)) }));

        public static readonly ICommand Row = new RelayCommand(p =>
        {
            var it = RowItem(p);
            var e = it as ScEntry;
            if (e != null) { Ui.CopyText(string.Join("\t", new[] { e.Host, e.GroupTitle ?? "", e.StatusText ?? "", e.ErrorCode ?? "", e.LastAction ?? "" })); return; }
            var h = it as ScHostRow;
            if (h != null) Ui.CopyText(string.Join("\t", new[] { h.Host, h.Status ?? "", h.Summary ?? "", h.User ?? "", h.CcmExec ?? "", h.Online ?? "" }));
        });

        /// <summary>Aynı gruptaki (aynı uygulama / güncelleştirme / paket / TS / uyumluluk) görünen tüm cihazlar.</summary>
        public static readonly ICommand GroupHosts = new RelayCommand(p =>
        {
            var e = RowItem(p) as ScEntry;
            if (e == null) return;
            Put(GridItems(p).OfType<ScEntry>().Where(x => x.GroupKey == e.GroupKey).Select(x => x.Host));
        }, p => RowItem(p) is ScEntry);

        public static readonly ICommand CheckedHosts = new RelayCommand(p =>
            Put(GridItems(p).OfType<ScEntry>().Where(x => x.IsChecked).Select(x => x.Host)),
            p => GridItems(p).OfType<ScEntry>().Any(x => x.IsChecked));

        /// <summary>Bu tabloda (filtre uygulanmış hâliyle) görünen tüm cihazlar.</summary>
        public static readonly ICommand AllHosts = new RelayCommand(p => Put(GridItems(p).Select(HostOf)));

        private static object RowItem(object p)
        {
            var row = p as System.Windows.Controls.DataGridRow;
            return row != null ? row.Item : p;
        }

        private static IEnumerable<object> GridItems(object p)
        {
            var row = p as System.Windows.Controls.DataGridRow;
            var grid = row != null ? System.Windows.Controls.ItemsControl.ItemsControlFromItemContainer(row) : null;
            return grid != null ? grid.Items.Cast<object>().ToList() : new List<object>();
        }

        private static string HostOf(object it)
        {
            var e = it as ScEntry; if (e != null) return e.Host;
            var h = it as ScHostRow; if (h != null) return h.Host;
            return null;
        }

        private static void Put(IEnumerable<string> hosts)
        {
            var list = hosts.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (list.Count > 0) Ui.CopyText(string.Join("\r\n", list));
        }
    }
}

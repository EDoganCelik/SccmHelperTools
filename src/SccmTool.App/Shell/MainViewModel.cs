using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using System.Windows.Threading;
using SccmTool.Core;

namespace SccmTool.App
{
    public sealed class NavItem
    {
        public ScreenViewModel Screen { get; set; }
        public string Title { get { return Screen.Title; } }
        public string Glyph { get { return Screen.Glyph; } }
        public string Shortcut { get; set; }
    }

    public sealed class MainViewModel : ViewModelBase
    {
        private ScreenViewModel _current;
        private NavItem _selectedNav;
        private bool _dryRun;
        private bool _jobsOpen;
        private bool _cardOpen;
        private string _status = "Hazır.";
        private bool _paletteOpen;
        private string _paletteQuery = "";
        private PaletteCommand _paletteSel;
        private readonly DispatcherTimer _timer;

        public HomeViewModel Home { get; private set; }
        public DeviceCheckViewModel DeviceCheck { get; private set; }
        public ScriptsViewModel Scripts { get; private set; }
        public ParserViewModel Parser { get; private set; }
        public TaskSequenceViewModel TaskSequence { get; private set; }
        public CollectionsViewModel Collections { get; private set; }
        public ClientActionsViewModel ClientActions { get; private set; }
        public UpdatesViewModel Updates { get; private set; }
        public SoftwareUpdatesViewModel SoftwareUpdates { get; private set; }
        public SoftwareCenterViewModel SoftwareCenter { get; private set; }
        public DeploymentsViewModel Deployments { get; private set; }
        public DistPointsViewModel DistPoints { get; private set; }
        public AdDataViewModel AdData { get; private set; }
        public AuditLogViewModel AuditLog { get; private set; }
        public SettingsViewModel Settings { get; private set; }
        public List<ScreenViewModel> Screens { get; private set; }
        public ObservableCollection<NavItem> NavItems { get; private set; }
        public TargetsViewModel Targets { get; private set; }
        public DeviceCardViewModel Card { get; private set; }
        public ObservableCollection<JobInfo> Jobs { get { return H.Jobs.Jobs; } }
        public ObservableCollection<PaletteCommand> PaletteItems { get; private set; }

        public ICommand NavigateIndexCommand { get; private set; }
        public ICommand ToggleNavCommand { get; private set; }
        public ICommand ToggleTargetsCommand { get; private set; }
        public ICommand ToggleJobsCommand { get; private set; }
        public ICommand ToggleThemeCommand { get; private set; }
        public ICommand ConnectCommand { get; private set; }
        public ICommand CancelJobCommand { get; private set; }
        public ICommand ClearJobsCommand { get; private set; }
        public ICommand PaletteCommandOpen { get; private set; }
        public ICommand PaletteExecuteCommand { get; private set; }
        public ICommand EscapeCommand { get; private set; }
        public ICommand RecheckCommand { get; private set; }

        public MainViewModel()
        {
            H.Main = this;
            Targets = H.Targets;
            Home = new HomeViewModel();
            DeviceCheck = new DeviceCheckViewModel();
            Scripts = new ScriptsViewModel();
            Parser = new ParserViewModel();
            TaskSequence = new TaskSequenceViewModel();
            Collections = new CollectionsViewModel();
            ClientActions = new ClientActionsViewModel();
            Updates = new UpdatesViewModel();
            SoftwareUpdates = new SoftwareUpdatesViewModel();
            SoftwareCenter = new SoftwareCenterViewModel();
            Deployments = new DeploymentsViewModel();
            DistPoints = new DistPointsViewModel();
            AdData = new AdDataViewModel();
            AuditLog = new AuditLogViewModel();
            Settings = new SettingsViewModel();
            Screens = new List<ScreenViewModel> { Home, DeviceCheck, Scripts, Parser, TaskSequence, Collections, ClientActions, Updates, SoftwareUpdates, SoftwareCenter, Deployments, DistPoints, AdData, AuditLog, Settings };
            NavItems = new ObservableCollection<NavItem>();
            RebuildNav();
            Card = new DeviceCardViewModel();
            PaletteItems = new ObservableCollection<PaletteCommand>();

            NavigateIndexCommand = new RelayCommand(p => { int i; if (int.TryParse(Convert.ToString(p), out i) && i >= 1 && i <= NavItems.Count) Navigate(NavItems[i - 1].Screen); });
            ToggleNavCommand = new RelayCommand(() => { NavCollapsed = !NavCollapsed; });
            ToggleTargetsCommand = new RelayCommand(() => { TargetsCollapsed = !TargetsCollapsed; });
            ToggleJobsCommand = new RelayCommand(() => JobsOpen = !JobsOpen);
            ToggleThemeCommand = new RelayCommand(() =>
            {
                H.S.Ui.Theme = H.S.Ui.Theme == "Dark" ? "Light" : "Dark";
                H.SaveSettings();
                App.ApplyTheme(H.S.Ui.Theme);
            });
            ConnectCommand = new RelayCommand(() =>
            {
                if (string.IsNullOrWhiteSpace(H.S.SmsServer)) { Navigate(Settings); Ui.Info("SMS Provider adını Ayarlar > SCCM bölümüne girip 'Bağlan'a basın."); return; }
                H.Connect(H.S.SmsServer, false);
            }, () => !H.Connecting);
            CancelJobCommand = new RelayCommand(p =>
            {
                var j = p as JobInfo;
                if (j == null || !j.IsRunning) return;
                if (!Ui.Confirm("'" + j.Title + "' iptal edilsin mi?\n\nTamamlanan sonuçlar korunur. Gönderilmiş TS tetikleme / koleksiyon değişikliği / script geri alınamaz.", "İptal", true)) return;
                j.Cancel();
                H.Log(j.Module, "-", j.Title + " - IPTAL", OpState.Warn, (j.Total - j.Done) + " is iptal edildi");
            });
            ClearJobsCommand = new RelayCommand(() => { foreach (var j in Jobs.Where(x => !x.IsRunning).ToList()) Jobs.Remove(j); });
            PaletteCommandOpen = new RelayCommand(OpenPalette);
            PaletteExecuteCommand = new RelayCommand(ExecutePalette);
            EscapeCommand = new RelayCommand(() => { if (PaletteOpen) PaletteOpen = false; else if (CardOpen) CardOpen = false; });
            RecheckCommand = new RelayCommand(() =>
            {
                var hs = _current as HostScreenViewModel;
                if (hs == null) return;
                if (ReferenceEquals(hs, DeviceCheck)) DeviceCheck.Recheck();
                else if (ReferenceEquals(hs, TaskSequence)) TaskSequence.StatusCommand.Execute(null);
                else if (ReferenceEquals(hs, Parser)) Parser.ChecksCommand.Execute(null);
                else if (ReferenceEquals(hs, Updates)) Updates.RecheckCommand.Execute(null);
                else { var sel = hs.Results.SelectedHosts; if (sel.Count > 0) { Navigate(DeviceCheck); DeviceCheck.RunFor(sel); } }
            });

            _dryRun = false;
            H.SiteChanged += (s, e) => { OnPropertyChanged("SiteText"); OnPropertyChanged("SiteConnected"); CommandManager.InvalidateRequerySuggested(); };
            H.AdChanged += (s, e) => { OnPropertyChanged("AdText"); if (!H.Ad.IsLoading) RefreshAdColumns(); };
            InitErrors();
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (s, e) => { OnPropertyChanged("JobsText"); OnPropertyChanged("AdText"); };
            _timer.Start();
            Navigate(Home);
        }

        public ScreenViewModel CurrentScreen { get { return _current; } }

        /// <summary>Ana Menü ve Ayarlar her zaman görünür (gizlenenler buradan geri açılır).</summary>
        public bool CanHide(ScreenViewModel s) { return !ReferenceEquals(s, Home) && !ReferenceEquals(s, Settings); }

        public bool IsHidden(ScreenViewModel s)
        {
            return CanHide(s) && H.S.Ui.HiddenScreens != null && H.S.Ui.HiddenScreens.Any(t => string.Equals(t, s.Title, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Ayarlar'dan çağrılır: ekranı gizler / gösterir, kaydeder ve menüyü yeniden kurar.</summary>
        public void SetScreenHidden(ScreenViewModel s, bool hidden)
        {
            if (!CanHide(s)) return;
            if (H.S.Ui.HiddenScreens == null) H.S.Ui.HiddenScreens = new List<string>();
            var list = H.S.Ui.HiddenScreens;
            list.RemoveAll(t => string.Equals(t, s.Title, StringComparison.OrdinalIgnoreCase));
            if (hidden) list.Add(s.Title);
            H.SaveSettings();
            RebuildNav();
        }

        /// <summary>Sol menü: gizli olmayan ekranlar; Ctrl+1..9 görünen sıraya göre.</summary>
        private void RebuildNav()
        {
            NavItems.Clear();
            foreach (var s in Screens.Where(x => !IsHidden(x)))
                NavItems.Add(new NavItem { Screen = s, Shortcut = NavItems.Count < 9 ? "Ctrl+" + (NavItems.Count + 1) : "" });
            _selectedNav = NavItems.FirstOrDefault(n => ReferenceEquals(n.Screen, _current));
            OnPropertyChanged("SelectedNav");
        }

        /// <summary>
        /// İçerik pencereden ayrılıp geri takıldıktan sonra: pencereye (AncestorType=Window) bağlı satır şablonları (sol menü, İşler)
        /// yeniden üretilir ki daraltma durumu ve 'İptal' düğmeleri güncel kalsın.
        /// </summary>
        public void RefreshShellLists()
        {
            RebuildNav();
            System.Windows.Data.CollectionViewSource.GetDefaultView(Jobs).Refresh();
        }

        public NavItem SelectedNav
        {
            get { return _selectedNav; }
            set { if (value != null && !ReferenceEquals(value, _selectedNav)) Navigate(value.Screen); }
        }

        /// <summary>Ekranlar arası geçişte açık iş ve sonuçlar kaybolmaz (VM'ler yaşam döngüsü boyunca tutulur).</summary>
        public void Navigate(ScreenViewModel vm)
        {
            if (vm == null) return;
            _current = vm;
            _selectedNav = NavItems.FirstOrDefault(n => ReferenceEquals(n.Screen, vm));
            OnPropertyChanged("CurrentScreen");
            OnPropertyChanged("SelectedNav");
            try { vm.OnActivated(); } catch (Exception ex) { Ui.ErrorEx("Ekran açılırken hata (" + vm.Title + ")", ex); }
        }

        public bool NavCollapsed
        {
            get { return H.S.Ui.NavCollapsed; }
            set { H.S.Ui.NavCollapsed = value; H.SaveSettings(); OnPropertyChanged(); }
        }

        public bool TargetsCollapsed
        {
            get { return H.S.Ui.TargetsCollapsed; }
            set { H.S.Ui.TargetsCollapsed = value; H.SaveSettings(); OnPropertyChanged(); }
        }

        /// <summary>DRY-RUN uygulama genelinde bir anahtar; onay penceresinde varsayılan mod.</summary>
        public bool DryRun { get { return _dryRun; } set { SetProperty(ref _dryRun, value); } }

        public bool JobsOpen { get { return _jobsOpen; } set { SetProperty(ref _jobsOpen, value); } }
        public bool CardOpen { get { return _cardOpen; } set { SetProperty(ref _cardOpen, value); } }
        public string StatusText { get { return _status; } set { SetProperty(ref _status, value); } }

        // ---------- hata şeridi (iletişim kutusu yerine; ayrıntı SccmTool_Hata günlüğünde) ----------

        private string _errorText = "";
        private string _errorFull = "";
        private int _errorCount;
        public bool HasError { get { return _errorText.Length > 0; } }
        public string ErrorText { get { return _errorText; } }
        public string ErrorFull { get { return _errorFull; } }
        public string ErrorBadge { get { return _errorCount > 1 ? "⚠ " + _errorCount + " hata" : "⚠ Hata"; } }
        public ICommand OpenErrorLogCommand { get; private set; }
        public ICommand DismissErrorCommand { get; private set; }

        /// <summary>Son hatayı şeritte gösterir (önceki silinmeden sayaç artar). Arayüz iş parçacığından çağrılır.</summary>
        public void ShowError(string text)
        {
            _errorCount++;
            string stamp = DateTime.Now.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
            _errorFull = stamp + "  " + (text ?? "") + (_errorCount > 1 ? "\n\n(Bu oturumda toplam " + _errorCount + " hata · tümü: SccmTool_Hata günlüğü)" : "");
            _errorText = stamp + "  " + AppErrors.OneLine(text, 400);
            foreach (var n in new[] { "HasError", "ErrorText", "ErrorFull", "ErrorBadge" }) OnPropertyChanged(n);
        }

        private void InitErrors()
        {
            OpenErrorLogCommand = new RelayCommand(() => Ui.OpenLocalFile(DiagLog.FileFor(DateTime.Now)));
            DismissErrorCommand = new RelayCommand(() =>
            {
                _errorText = ""; _errorFull = ""; _errorCount = 0;
                foreach (var n in new[] { "HasError", "ErrorText", "ErrorFull", "ErrorBadge" }) OnPropertyChanged(n);
            });
            foreach (var t in AppErrors.TakePending()) ShowError(t);
        }

        public string SiteText { get { return H.Connected ? "Site: " + H.Site.SiteCode + " ● bağlı (" + H.Site.Server + ")" : H.SiteStatus; } }
        public bool SiteConnected { get { return H.Connected; } }
        public string AdText { get { return H.AdSummary; } }

        public string JobsText
        {
            get
            {
                var running = Jobs.Where(j => j.IsRunning).ToList();
                string t = running.Count == 0 ? "İş yok" : running.Count + " iş çalışıyor · " + string.Join(" · ", running.Take(2).Select(j => j.Title + " " + j.Done + "/" + j.Total));
                if (H.Poller.Count > 0) t += " · Script sonuç bekleyen " + H.Poller.Count;
                int busy = H.Jobs.Throttle.Busy, q = H.Jobs.Throttle.Queued;
                if (busy > 0 || q > 0) t += " · kota " + busy + "/" + H.Jobs.Throttle.MaxParallel + (q > 0 ? " (kuyruk " + q + ")" : "");
                return t;
            }
        }

        // ---------- Cihaz Karti ----------

        /// <summary>Uzak Yazılım Merkezi'ni bu cihazla açar (Cihaz Kartı, sağ tık menüleri).</summary>
        public void OpenSoftwareCenter(IList<string> hosts, bool append)
        {
            Navigate(SoftwareCenter);
            SoftwareCenter.Open(hosts, append);
        }

        public void OpenCard(string host, string tab = null)
        {
            Card.Load(host, tab);
            CardOpen = true;
        }

        // ---------- tum tablolarin sag tik ortak menusu ----------

        public List<MenuEntry> GlobalMenu(ResultView v)
        {
            var hosts = v.SelectedHosts;
            var list = new List<MenuEntry>();
            if (hosts.Count == 0) return list;
            string src = "tabloda seçili " + hosts.Count + " satır";
            list.Add(new MenuEntry
            {
                Header = "İstemci eylemi gönder ▸",
                Children = CcmActionCatalog.All.Select(a => new MenuEntry { Header = a.Name, Execute = () => HostOps.RunClientAction(a, hosts, src, v, v.Module) }).ToList()
            });
            var colls = H.S.Collections.ToList();
            list.Add(new MenuEntry { Header = "Koleksiyona ekle ▸", Children = colls.Select(c => new MenuEntry { Header = c.ToString(), Execute = () => HostOps.RunCollectionChange(true, c, hosts, src, v, v.Module) }).ToList() });
            list.Add(new MenuEntry { Header = "Koleksiyondan çıkar ▸", Children = colls.Select(c => new MenuEntry { Header = c.ToString(), Execute = () => HostOps.RunCollectionChange(false, c, hosts, src, v, v.Module) }).ToList() });
            if (!ReferenceEquals(v, DeviceCheck.Results))
                list.Add(new MenuEntry { Header = "Cihaz Kontrolü ekranında kontrol et", Execute = () => { Navigate(DeviceCheck); DeviceCheck.RunFor(hosts); } });
            return list;
        }

        /// <summary>AD yüklemesi bitince açık tüm görünümlerdeki AD kolonları yenilenir ('Yukleniyor' yazan hücreler düzelir).</summary>
        private void RefreshAdColumns()
        {
            foreach (var hs in Screens.OfType<HostScreenViewModel>())
            {
                var v = hs.Results;
                if (!v.HasColumn("AD_Durumu")) continue;
                var seen = NameMap.Set();
                foreach (var r in v.Rows.ToList())
                {
                    string h = r.Hostname;
                    if (!HostName.IsValid(h) || r["AD_Durumu"].Length == 0 || r["AD_Durumu"] == Texts.Pending) continue;
                    if (!v.UniqueByHost && !seen.Add(h)) continue;
                    var a = H.Ad.Lookup(h);
                    v.SetForHost(h, new Dictionary<string, string> { { "AD_Durumu", a.Status }, { "AD_LastLogon", a.LastLogon } });
                }
            }
        }

        // ---------- Komut paleti (Ctrl+K) ----------

        public bool PaletteOpen { get { return _paletteOpen; } set { SetProperty(ref _paletteOpen, value); } }

        public string PaletteQuery
        {
            get { return _paletteQuery; }
            set { if (SetProperty(ref _paletteQuery, value ?? "")) FillPalette(); }
        }

        public PaletteCommand SelectedPaletteItem { get { return _paletteSel; } set { SetProperty(ref _paletteSel, value); } }

        private IEnumerable<PaletteCommand> AllPalette()
        {
            foreach (var n in NavItems) { var s = n.Screen; yield return new PaletteCommand { Text = "Git: " + s.Title, Screen = n.Shortcut, Execute = () => Navigate(s) }; }
            foreach (var s in Screens.Where(x => !IsHidden(x)))
                foreach (var p in s.Palette())
                {
                    var screen = s; var cmd = p;
                    yield return new PaletteCommand { Text = cmd.Text, Screen = cmd.Screen, Execute = () => { Navigate(screen); cmd.Execute(); } };
                }
            yield return new PaletteCommand { Text = "Tema değiştir (açık / koyu)", Screen = "", Execute = () => ToggleThemeCommand.Execute(null) };
            yield return new PaletteCommand { Text = "DRY-RUN aç / kapat", Screen = "", Execute = () => DryRun = !DryRun };
            yield return new PaletteCommand { Text = "SMS Provider'a bağlan", Screen = "", Execute = () => ConnectCommand.Execute(null) };
            yield return new PaletteCommand { Text = "AD verisini yeniden yükle", Screen = "", Execute = () => H.LoadAd() };
        }

        private void FillPalette()
        {
            PaletteItems.Clear();
            var words = _paletteQuery.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var p in AllPalette())
                if (words.All(w => (p.Text + " " + p.Screen).IndexOf(w, StringComparison.CurrentCultureIgnoreCase) >= 0)) PaletteItems.Add(p);
            SelectedPaletteItem = PaletteItems.FirstOrDefault();
        }

        private void OpenPalette()
        {
            _paletteQuery = "";
            OnPropertyChanged("PaletteQuery");
            FillPalette();
            PaletteOpen = true;
        }

        private void ExecutePalette(object p)
        {
            var c = p as PaletteCommand ?? SelectedPaletteItem;
            PaletteOpen = false;
            if (c == null) return;
            try { c.Execute(); } catch (Exception ex) { Ui.ErrorEx("Beklenmeyen hata", ex); }
        }
    }

    public sealed class FactRow
    {
        public string Name { get; set; }
        public string Value { get; set; }
        public string Ago { get; set; }
    }

    public sealed class RawTab
    {
        public string Title { get; set; }
        public string Text { get; set; }
    }

    /// <summary>Cihaz Kartı (sağdan açılan panel): özet, olgular, zaman çizelgesi, TS adımları / istemci detayı, ham veri.</summary>
    public sealed class DeviceCardViewModel : ViewModelBase
    {
        private string _host = "";
        private int _tab;

        public ObservableCollection<FactRow> Facts { get; private set; }
        public ObservableCollection<TimelineEntry> Timeline { get; private set; }
        public ObservableCollection<RawTab> Raw { get; private set; }
        public ICommand CloseCommand { get; private set; }
        public ICommand CheckCommand { get; private set; }
        public ICommand StepsCommand { get; private set; }
        public ICommand ClientDetailCommand { get; private set; }
        public ICommand UpdatesCommand { get; private set; }
        public ICommand SoftwareCenterCommand { get; private set; }
        public ICommand AddTargetCommand { get; private set; }
        public ICommand CopyCommand { get; private set; }

        public DeviceCardViewModel()
        {
            Facts = new ObservableCollection<FactRow>();
            Timeline = new ObservableCollection<TimelineEntry>();
            Raw = new ObservableCollection<RawTab>();
            CloseCommand = new RelayCommand(() => H.Main.CardOpen = false);
            CheckCommand = new RelayCommand(() => { var m = H.Main; m.Navigate(m.DeviceCheck); m.DeviceCheck.RunFor(new[] { _host }); }, () => _host.Length > 0 && !H.Main.DeviceCheck.IsBusy);
            StepsCommand = new RelayCommand(() => H.Main.TaskSequence.StepsFor(_host), () => _host.Length > 0 && H.Main.TaskSequence.ActiveTs != null && H.Connected);
            ClientDetailCommand = new RelayCommand(() => H.Main.TaskSequence.ClientDetailFor(_host), () => _host.Length > 0 && H.Main.TaskSequence.ActiveTs != null);
            UpdatesCommand = new RelayCommand(() => { var m = H.Main; m.Navigate(m.Updates); m.Updates.RunFor(new[] { _host }); }, () => _host.Length > 0 && !H.Main.Updates.IsBusy);
            SoftwareCenterCommand = new RelayCommand(() => H.Main.OpenSoftwareCenter(new[] { _host }, true), () => _host.Length > 0 && !H.Main.SoftwareCenter.IsBusy);
            AddTargetCommand = new RelayCommand(() => H.Targets.AddHosts(new[] { _host }), () => _host.Length > 0);
            CopyCommand = new RelayCommand(() => Ui.CopyText(FullText()), () => _host.Length > 0);
            H.Store.Changed += (s, host) => { if (string.Equals(host, _host, StringComparison.OrdinalIgnoreCase) && H.Main != null && H.Main.CardOpen) Refresh(null); };
        }

        public string Host { get { return _host; } }
        public int TabIndex { get { return _tab; } set { SetProperty(ref _tab, value); } }

        public void Load(string host, string tab)
        {
            _host = host ?? "";
            OnPropertyChanged("Host");
            Refresh(tab);
        }

        private string F(DeviceFacts f, string k) { return f.Get(k); }

        public string OnlineLine { get; private set; }
        public string AdLine { get; private set; }
        public string SccmLine { get; private set; }
        public string OsLine { get; private set; }
        public string CollLine { get; private set; }
        public string TsLine { get; private set; }
        public string UpdLine { get; private set; }
        public bool IsOnline { get; private set; }

        private void Refresh(string tab)
        {
            var f = H.Store.Get(_host);
            var on = f.GetFact("Online_mi");
            IsOnline = on != null && on.Value.StartsWith("Evet", StringComparison.Ordinal);
            OnlineLine = on == null ? "Online: bilinmiyor (henüz kontrol edilmedi)"
                : "Online: " + on.Value + (F(f, "IP").Length > 0 ? " · " + F(f, "IP") : "") + " · DNS " + F(f, "DNS_Durumu") + "   (" + DeviceStore.Ago(on.At) + ")";
            AdLine = "AD: " + Or(F(f, "AD_Durumu")) + " · LastLogon " + Or(F(f, "AD_LastLogon")) + "  (Last Logon ~14 gün gecikmeli olabilir)";
            SccmLine = "SCCM: " + Or(F(f, "SCCM_Kayit")) + (F(f, "ResourceId").Length > 0 ? " · RID " + F(f, "ResourceId") : "") + " · BG: " + Or(F(f, "Boundary_Groups")) + " · CcmExec: " + Or(F(f, "CcmExec_Durumu"));
            OsLine = "OS: " + Or(F(f, "OS_Build")) + " (SCCM) / " + Or(F(f, "OS_Build_Anlik")) + " (anlık)" +
                     "\nSon açılış: " + Or(F(f, "Son_Acilis")) + (F(f, "Calisma_Suresi").Length > 0 ? " (" + F(f, "Calisma_Suresi") + ")" : "") + " · Son kapanma: " + Or(F(f, "Son_Kapanma")) +
                     "\nMavi ekran: " + Or(F(f, "Mavi_Ekran")) + (F(f, "Minidump_Sayisi").Length > 0 ? " (" + F(f, "Minidump_Sayisi") + " minidump" + (F(f, "Son_Mavi_Ekran").Length > 0 ? ", en yeni " + F(f, "Son_Mavi_Ekran") : "") + ")" : "");
            CollLine = "Koleksiyonlar: " + Or(F(f, "Uye_Koleksiyonlar")) + " · Servis: çalışmayan " + Or(F(f, "Calismayan_Servisler"));
            TsLine = "TS: " + Or(F(f, "TS_Durum")) + (F(f, "TS_Adim").Length > 0 ? " · Adım: " + F(f, "TS_Adim") : "") + (F(f, "TS_HataKodu").Length > 0 ? " · " + F(f, "TS_HataKodu") : "");
            UpdLine = "Güncelleme: " + Or(F(f, "Guncelleme_Ozeti")) + " · Yeniden başlatma: " + Or(F(f, "Yeniden_Baslatma")) + " · Oturum: " + Or(F(f, "Oturum_Acan"));
            foreach (var n in new[] { "OnlineLine", "AdLine", "SccmLine", "OsLine", "CollLine", "TsLine", "UpdLine", "IsOnline" }) OnPropertyChanged(n);

            Facts.Clear();
            foreach (var x in f.Facts.Values.OrderBy(x => x.Key, StringComparer.Ordinal))
                Facts.Add(new FactRow { Name = x.Key, Value = x.Value, Ago = DeviceStore.Ago(x.At) + " · " + x.Module });
            Timeline.Clear();
            foreach (var t in f.Timeline.AsEnumerable().Reverse()) Timeline.Add(t);
            Raw.Clear();
            foreach (var kv in f.Raw) Raw.Add(new RawTab { Title = kv.Key, Text = kv.Value });
            if (tab != null)
            {
                int i = Raw.Select((r, k) => new { r, k }).Where(x => x.r.Title == tab).Select(x => x.k).DefaultIfEmpty(-1).First();
                TabIndex = i >= 0 ? 2 : 0;
                SelectedRaw = i >= 0 ? Raw[i] : null;
            }
            CommandManager.InvalidateRequerySuggested();
        }

        private RawTab _selRaw;
        public RawTab SelectedRaw { get { return _selRaw ?? Raw.FirstOrDefault(); } set { SetProperty(ref _selRaw, value); } }

        private static string Or(string v) { return string.IsNullOrEmpty(v) ? "-" : v; }

        private string FullText()
        {
            var f = H.Store.Get(_host);
            var lines = new List<string> { _host, OnlineLine, AdLine, SccmLine, OsLine, CollLine, TsLine, UpdLine, "", "Zaman çizelgesi:" };
            lines.AddRange(f.Timeline.Select(t => t.TimeText + "  [" + t.Module + "]  " + t.Text));
            return string.Join(Environment.NewLine, lines);
        }
    }
}

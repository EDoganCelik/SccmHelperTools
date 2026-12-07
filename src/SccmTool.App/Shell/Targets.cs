using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using System.Windows.Threading;
using SccmTool.Core;

namespace SccmTool.App
{
    /// <summary>
    /// Hedefler paneli: yapıştırılan metin [\r\n,;\s]+ ile ayrılır; geçersiz adlar kırmızı listelenir (mesaj kutusu yerine).
    /// Adlandırılmış listeler kaydedilebilir.
    /// </summary>
    public sealed class TargetsViewModel : ViewModelBase
    {
        private string _text = "";
        private List<string> _valid = new List<string>();
        private List<string> _invalid = new List<string>();
        private string _selectedList;
        private readonly DispatcherTimer _debounce;

        public event EventHandler Changed;
        public ObservableCollection<string> SavedLists { get; private set; }
        public ICommand SaveListCommand { get; private set; }
        public ICommand LoadListCommand { get; private set; }
        public ICommand DeleteListCommand { get; private set; }
        public ICommand ClearCommand { get; private set; }
        public ICommand DedupeCommand { get; private set; }

        public TargetsViewModel()
        {
            SavedLists = new ObservableCollection<string>(H.S.SavedTargetLists.Keys.OrderBy(k => k, StringComparer.CurrentCultureIgnoreCase));
            _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _debounce.Tick += (s, e) => { _debounce.Stop(); Parse(); };
            SaveListCommand = new RelayCommand(SaveList, () => _valid.Count > 0);
            LoadListCommand = new RelayCommand(() => LoadList(false), () => !string.IsNullOrEmpty(_selectedList));
            DeleteListCommand = new RelayCommand(DeleteList, () => !string.IsNullOrEmpty(_selectedList));
            ClearCommand = new RelayCommand(() => Text = "");
            DedupeCommand = new RelayCommand(() => Text = string.Join(Environment.NewLine, _valid), () => _valid.Count > 0);
        }

        public string Text
        {
            get { return _text; }
            set { if (SetProperty(ref _text, value ?? "")) { _debounce.Stop(); _debounce.Start(); } }
        }

        public IList<string> Valid { get { return _valid; } }
        public int ValidCount { get { return _valid.Count; } }
        public int InvalidCount { get { return _invalid.Count; } }
        public string InvalidText { get { return _invalid.Count == 0 ? "" : "Geçersiz (yok sayılır): " + string.Join(", ", _invalid.Take(30)) + (_invalid.Count > 30 ? " ..." : ""); } }
        public string CountText { get { return _valid.Count + " cihaz" + (_invalid.Count > 0 ? " · " + _invalid.Count + " geçersiz" : ""); } }

        public string SelectedList
        {
            get { return _selectedList; }
            set { SetProperty(ref _selectedList, value); }
        }

        public void Parse()
        {
            List<string> bad;
            _valid = HostName.ParseList(_text, out bad);
            _invalid = bad;
            OnPropertyChanged("ValidCount"); OnPropertyChanged("InvalidCount"); OnPropertyChanged("InvalidText"); OnPropertyChanged("CountText"); OnPropertyChanged("Valid");
            var h = Changed;
            if (h != null) h(this, EventArgs.Empty);
        }

        public void AddHosts(IEnumerable<string> hosts)
        {
            var add = hosts.Where(HostName.IsValid).ToList();
            if (add.Count == 0) return;
            var merged = HostName.Distinct(_valid.Concat(add));
            Text = string.Join(Environment.NewLine, merged);
            Parse();
            H.Status(add.Count + " cihaz Hedeflere eklendi.");
        }

        public void ReplaceHosts(IEnumerable<string> hosts)
        {
            var list = HostName.Distinct(hosts.Where(HostName.IsValid));
            if (list.Count == 0) return;
            Text = string.Join(Environment.NewLine, list);
            Parse();
            H.Status("Hedefler " + list.Count + " cihazla değiştirildi.");
        }

        private void SaveList()
        {
            string name = Ui.Prompt("Hedef listesini kaydet", "Liste adı (ör. Şube-İzmir, Pilot-TS-Grubu):", _selectedList ?? "");
            if (string.IsNullOrWhiteSpace(name)) return;
            name = name.Trim();
            if (H.S.SavedTargetLists.ContainsKey(name) && !Ui.Confirm("'" + name + "' listesi zaten var. Üzerine yazılsın mı?")) return;
            H.S.SavedTargetLists[name] = _valid.ToList();
            H.SaveSettings();
            if (!SavedLists.Contains(name)) SavedLists.Add(name);
            SelectedList = name;
            H.Status("Hedef listesi kaydedildi: " + name + " (" + _valid.Count + " cihaz)");
        }

        public void LoadList(bool append)
        {
            List<string> l;
            if (_selectedList == null || !H.S.SavedTargetLists.TryGetValue(_selectedList, out l)) return;
            if (append) AddHosts(l); else ReplaceHosts(l);
        }

        private void DeleteList()
        {
            if (_selectedList == null || !Ui.Confirm("'" + _selectedList + "' listesi silinsin mi?")) return;
            H.S.SavedTargetLists.Remove(_selectedList);
            H.SaveSettings();
            SavedLists.Remove(_selectedList);
            SelectedList = null;
        }
    }
}

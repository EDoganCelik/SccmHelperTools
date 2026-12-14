using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Threading;
using SccmTool.Core;

namespace SccmTool.App
{
    public abstract class ObservableObject : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected void OnPropertyChanged([CallerMemberName] string name = null)
        {
            var h = PropertyChanged;
            if (h != null) h(this, new PropertyChangedEventArgs(name));
        }

        protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            OnPropertyChanged(name);
            return true;
        }
    }

    public sealed class RelayCommand : ICommand
    {
        private readonly Action<object> _exec;
        private readonly Func<object, bool> _can;

        public RelayCommand(Action<object> exec, Func<object, bool> can = null) { _exec = exec; _can = can; }
        public RelayCommand(Action exec, Func<bool> can = null)
        {
            _exec = _ => exec();
            if (can != null) _can = _ => can();
        }

        public event EventHandler CanExecuteChanged
        {
            add { CommandManager.RequerySuggested += value; }
            remove { CommandManager.RequerySuggested -= value; }
        }

        public bool CanExecute(object parameter) { return _can == null || _can(parameter); }

        public void Execute(object parameter)
        {
            try { _exec(parameter); }
            catch (Exception ex) { Ui.Error("Beklenmeyen hata: " + ex.Message); }
        }
    }

    /// <summary>Çalışırken CanExecute=false, hataları yakalar.</summary>
    public sealed class AsyncRelayCommand : ICommand
    {
        private readonly Func<Task> _exec;
        private readonly Func<bool> _can;
        private bool _running;

        public AsyncRelayCommand(Func<Task> exec, Func<bool> can = null) { _exec = exec; _can = can; }

        public event EventHandler CanExecuteChanged
        {
            add { CommandManager.RequerySuggested += value; }
            remove { CommandManager.RequerySuggested -= value; }
        }

        public bool CanExecute(object parameter) { return !_running && (_can == null || _can()); }

        public async void Execute(object parameter)
        {
            _running = true;
            CommandManager.InvalidateRequerySuggested();
            try { await _exec(); }
            catch (Exception ex) { Ui.Error("Beklenmeyen hata: " + ex.Message); }
            finally { _running = false; CommandManager.InvalidateRequerySuggested(); }
        }
    }

    public abstract class ViewModelBase : ObservableObject
    {
        protected static AppHost H { get { return AppHost.Current; } }
    }

    /// <summary>Arka plan sonuçları kuyruğa yazılır; arayüz 200 ms'de bir toplu uygular (binlerce satırda akıcılık).</summary>
    public sealed class DispatcherSink : IUiSink
    {
        private readonly ConcurrentQueue<Action> _queue = new ConcurrentQueue<Action>();
        private readonly DispatcherTimer _timer;

        public event EventHandler Flushed;

        public DispatcherSink()
        {
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
            _timer.Tick += (s, e) => Flush();
            _timer.Start();
        }

        public void Post(Action action) { _queue.Enqueue(action); }

        private void Flush()
        {
            if (_queue.IsEmpty) return;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Action a;
            while (sw.ElapsedMilliseconds < 150 && _queue.TryDequeue(out a))
            {
                try { a(); }
                catch (Exception ex)
                {
                    // Önceden yalnız Debug çıktısına gidiyordu (kullanıcı hiçbir şey görmüyordu)
                    DiagLog.Write("Arayüz güncellemesi sırasında hata", ex);
                    var host = AppHost.Current;
                    if (host != null) host.Status("Beklenmeyen hata (ayrıntı: SccmTool_Hata günlüğü): " + ex.Message);
                }
            }
            var h = Flushed;
            if (h != null) h(this, EventArgs.Empty);
            CommandManager.InvalidateRequerySuggested();
        }
    }
}

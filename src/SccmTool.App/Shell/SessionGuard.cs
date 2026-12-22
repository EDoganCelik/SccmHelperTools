using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using SccmTool.Core;

namespace SccmTool.App
{
    /// <summary>
    /// Windows'un aynı pencereye İÇ İÇE gönderdiği mesajları sayar. Ekran değişiminde (oturum açma, RDP, monitör uyanması) bir mesaj
    /// işlenirken aynı pencereye yenisi gönderilebilir; zincir kendini beslerse yığın tükenir ve süreç yakalanamadan kapanır (0xC00000FD).
    /// Olağan derinlik 10'un altındadır. WarnDepth'te zincir günlüğe yazılır; BreakDepth'te yeni mesaj işlenmeden döndürülür ve zincir kopar.
    /// comctl32 alt sınıflama: WPF'in pencere işlevinden ÖNCE çalışır ve çıkışı da görür (HwndSource.AddHook yalnız girişi görür).
    /// </summary>
    internal static class WindowGuard
    {
        private const int WarnDepth = 15;
        private const int BreakDepth = 40;

        private delegate IntPtr SubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data);

        [DllImport("comctl32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id, UIntPtr data);

        [DllImport("comctl32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id);

        [DllImport("comctl32.dll", ExactSpelling = true)]
        private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private static readonly SubclassProc Proc = WndProc;   // yerel kod tutar: çöp toplayıcı almasın
        private static readonly uint[] Chain = new uint[BreakDepth + 1];
        private static int _depth;
        private static DateTime _lastReport = DateTime.MinValue;

        /// <summary>Ekran düzeni / tema / ölçek / sistem ayarı değişti (arayüz iş parçacığında).</summary>
        public static event Action EnvironmentChanged;

        public static void Attach(Window w)
        {
            try
            {
                var h = new WindowInteropHelper(w).Handle;
                if (h == IntPtr.Zero || !SetWindowSubclass(h, Proc, new UIntPtr(1), UIntPtr.Zero)) AppLife.Write("Pencere mesajı koruması kurulamadı.");
            }
            catch (Exception ex) { DiagLog.Write("Pencere mesajı koruması kurulamadı", ex); }   // koruma olmadan da çalışır
        }

        private static IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data)
        {
            if (msg == 0x0082)   // WM_NCDESTROY: pencere yok oluyor
            {
                RemoveWindowSubclass(hWnd, Proc, id);
                return DefSubclassProc(hWnd, msg, wParam, lParam);
            }
            if (_depth < Chain.Length) Chain[_depth] = msg;
            _depth++;
            try
            {
                if (_depth == WarnDepth) Report(false);
                else if (_depth > BreakDepth) { Report(true); return IntPtr.Zero; }
                switch (msg)
                {
                    case 0x0015:   // WM_SYSCOLORCHANGE
                    case 0x001A:   // WM_SETTINGCHANGE
                    case 0x007E:   // WM_DISPLAYCHANGE
                    case 0x02E0:   // WM_DPICHANGED
                    case 0x031A:   // WM_THEMECHANGED
                    case 0x031E:   // WM_DWMCOMPOSITIONCHANGED
                        var h = EnvironmentChanged;
                        if (h != null) { try { h(); } catch { } }
                        break;
                }
                return DefSubclassProc(hWnd, msg, wParam, lParam);
            }
            finally { _depth--; }
        }

        private static void Report(bool broken)
        {
            if ((DateTime.Now - _lastReport).TotalSeconds < (broken ? 5 : 60)) return;
            _lastReport = DateTime.Now;
            string chain = string.Join(" > ", Chain.Take(Math.Min(_depth, Chain.Length)).Select(Name));
            string text = (broken ? "İÇ İÇE PENCERE MESAJI ZİNCİRİ KESİLDİ (yığın taşması önlendi)" : "İç içe pencere mesajı derinliği " + _depth) + ": " + chain;
            AppLife.Write(text);
            DiagLog.Write(text, Environment.StackTrace);
        }

        private static string Name(uint m)
        {
            switch (m)
            {
                case 0x0003: return "MOVE";
                case 0x0005: return "SIZE";
                case 0x0006: return "ACTIVATE";
                case 0x0007: return "SETFOCUS";
                case 0x0008: return "KILLFOCUS";
                case 0x000F: return "PAINT";
                case 0x0015: return "SYSCOLORCHANGE";
                case 0x001A: return "SETTINGCHANGE";
                case 0x001C: return "ACTIVATEAPP";
                case 0x0024: return "GETMINMAXINFO";
                case 0x003D: return "GETOBJECT";
                case 0x0046: return "WINDOWPOSCHANGING";
                case 0x0047: return "WINDOWPOSCHANGED";
                case 0x007C: return "STYLECHANGING";
                case 0x007D: return "STYLECHANGED";
                case 0x007E: return "DISPLAYCHANGE";
                case 0x0083: return "NCCALCSIZE";
                case 0x0085: return "NCPAINT";
                case 0x0086: return "NCACTIVATE";
                case 0x0112: return "SYSCOMMAND";
                case 0x0113: return "TIMER";
                case 0x02E0: return "DPICHANGED";
                case 0x031A: return "THEMECHANGED";
                case 0x031E: return "DWMCOMPOSITIONCHANGED";
                default: return "0x" + m.ToString("X4", CultureInfo.InvariantCulture);
            }
        }
    }

    /// <summary>
    /// Arayüz uykusu. Ekran kilitlenince, uzak masaüstü bağlantısı kopunca ya da bilgisayar IdleLimit kadar kullanılmayınca (ekran
    /// koruyucu / monitör kapanması öncesi) pencere simge durumuna alınır ve içeriği (tablolar, sekmeler) ayrılır: oturum açılırken
    /// Windows'un gönderdiği ekran / tema / ölçek mesajları çizilmeyen, boş bir pencereye gider. Dönüş iki adımdır ve her adım ekran
    /// düzeninin durulmasını bekler (son değişiklikten 2 sn sonra, en geç 20 sn): önce boş pencere açılır, sonra aynı içerik geri takılır;
    /// açık ekran, seçimler ve tablolar korunur. İşler, redist döngüsü ve zamanlanmış görevler görünümden bağımsızdır, duraklamaz.
    /// </summary>
    internal sealed class SessionGuard
    {
        private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(20);
        /// <summary>Oturumda bu süre boyunca hiç fare / klavye kullanılmazsa arayüz uykuya alınır.</summary>
        private static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(8);
        private static readonly TimeSpan BackLimit = TimeSpan.FromSeconds(10);

        private readonly Window _w;
        private readonly Action _restored;
        private readonly DispatcherTimer _timer;
        private readonly DispatcherTimer _idleTimer;
        private readonly bool _canProbe;  // girdi masaüstünün adı okunabiliyor mu
        private FrameworkElement _live;   // ayrılmış içerik; null = arayüz etkin
        private bool _locked, _away, _idle;
        private bool _minimized;          // pencereyi biz simge durumuna aldık
        private bool _changing;           // pencere durumunu şu an biz değiştiriyoruz
        private WindowState _state;       // uykudan önceki pencere durumu
        private bool _wasFront;           // uykuya alınırken öndeki pencere bizdik
        private DateTime _deactivatedAt = DateTime.MinValue;
        private DateTime _awakeSince = DateTime.Now;
        private int _present;
        private DateTime _suspendedAt, _lastChange;
        private DateTime? _wanted;

        public SessionGuard(Window w, Action restored)
        {
            _w = w;
            _restored = restored;
            _timer = new DispatcherTimer(DispatcherPriority.Normal, w.Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (s, e) => Tick();
            _canProbe = InputDesktop() == "Default";
            _idleTimer = new DispatcherTimer(DispatcherPriority.Normal, w.Dispatcher) { Interval = TimeSpan.FromSeconds(15) };
            _idleTimer.Tick += (s, e) =>
            {
                // uzak oturumda bağlanınca son kullanım zamanı eski kalabilir: uyanışın hemen ardından yeniden uyutulmaz
                if (_live != null || IdleTime() < IdleLimit || DateTime.Now - _awakeSince < IdleLimit) return;
                _idle = true;
                Suspend("bilgisayar " + (int)IdleLimit.TotalMinutes + " dk'dır kullanılmıyor");
            };
            _idleTimer.Start();
            w.Deactivated += (s, e) => _deactivatedAt = DateTime.Now;
            w.StateChanged += (s, e) =>
            {
                // uykudayken görev çubuğundan açıldıysa kullanıcı buradadır
                if (_changing || _live == null || !_minimized || w.WindowState == WindowState.Minimized) return;
                _minimized = false;
                _locked = _away = _idle = false;
                Want();
            };
            AppLife.SessionChanged += OnSession;
            WindowGuard.EnvironmentChanged += OnEnvironment;
            w.Closed += (s, e) =>
            {
                _timer.Stop();
                _idleTimer.Stop();
                AppLife.SessionChanged -= OnSession;
                WindowGuard.EnvironmentChanged -= OnEnvironment;
            };
        }

        /// <summary>Uykudayken simge durumu geçicidir: kapanışta kullanıcının bıraktığı durum kaydedilir.</summary>
        public WindowState EffectiveState { get { return _minimized ? _state : _w.WindowState; } }

        private void OnEnvironment() { _lastChange = DateTime.Now; }

        private void OnSession(SessionSwitchReason r)
        {
            // oturum olayı bir pencere mesajının içinde gelir; içerik değişimi mesaj bittikten sonra yapılır
            _w.Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() =>
            {
                switch (r)
                {
                    case SessionSwitchReason.SessionLock: _locked = true; Suspend("ekran kilitlendi"); break;
                    case SessionSwitchReason.RemoteDisconnect:
                    case SessionSwitchReason.ConsoleDisconnect: _away = true; Suspend("oturum bağlantısı kesildi"); break;
                    case SessionSwitchReason.SessionUnlock: _locked = _away = _idle = false; Want(); break;
                    case SessionSwitchReason.RemoteConnect:
                    case SessionSwitchReason.ConsoleConnect: _away = _idle = false; Want(); break;
                }
            }));
        }

        private void Want()
        {
            if (_live == null || _locked || _away || _idle) return;
            _lastChange = DateTime.Now;
            if (_wanted == null) _wanted = DateTime.Now;
        }

        private void Suspend(string reason)
        {
            _wanted = null;
            _present = 0;
            if (_live != null) return;
            var c = _w.Content as FrameworkElement;
            if (c == null) return;
            try
            {
                // DataContext pencereden kalıtımla geliyor: ayrılınca boşalıp bağlamaların seçimleri silmemesi için içerikte sabitlenir
                c.DataContext = _w.DataContext;
                _w.Content = Cover();
                _live = c;
                _suspendedAt = DateTime.Now;
                _timer.Start();
                Minimize();
                AppLife.Write("Arayüz uykuya alındı (" + reason + "); işler arka planda sürüyor.");
            }
            catch (Exception ex)
            {
                DiagLog.Write("Arayüz uykuya alınamadı", ex);
                _live = null;
                _idle = false;
                try { if (!ReferenceEquals(_w.Content, c)) _w.Content = c; } catch { }
            }
        }

        /// <summary>Simge durumundaki pencere ekran değişiminde boyutlanmaz ve çizilmez. Açık onay penceresi varsa dokunulmaz.</summary>
        private void Minimize()
        {
            if (_w.WindowState == WindowState.Minimized || Ui.ModalOpen) return;
            _state = _w.WindowState;
            _wasFront = _w.IsActive || DateTime.Now - _deactivatedAt < TimeSpan.FromSeconds(3);   // kilitlenince pencere önce odağı kaybeder
            _changing = true;
            try { _w.WindowState = WindowState.Minimized; _minimized = true; }
            finally { _changing = false; }
        }

        /// <summary>Boş pencereyi önceki durumuna getirir; uykudan önce önde değildiyse kullanıcının o an çalıştığı pencere önde kalır.</summary>
        private void ShowAgain()
        {
            var me = new WindowInteropHelper(_w).Handle;
            var front = GetForegroundWindow();
            _changing = true;
            try { _w.WindowState = _state; }
            finally { _changing = false; _minimized = false; }
            if (MonitorFromWindow(me, 0) == IntPtr.Zero)   // bulunduğu monitör artık yok
            {
                _w.Left = SystemParameters.WorkArea.Left + 8;
                _w.Top = SystemParameters.WorkArea.Top + 8;
            }
            if (!_wasFront && front != IntPtr.Zero && front != me) SetForegroundWindow(front);
            AppLife.Write("Pencere geri açıldı · " + AppLife.ScreenText());
        }

        private void Tick()
        {
            if (_live == null) { _timer.Stop(); return; }
            if (_locked || _away)
            {
                // kilit açılma bildirimi kaçtıysa: oturum etkin ve kullanıcının masaüstü görünürse 5 sn sonra geri dön
                _present = SessionActive() && InputDesktop() == "Default" ? _present + 1 : 0;
                if (_present < 5) return;
                AppLife.Write("Oturum açılma bildirimi gelmedi; masaüstü etkin olduğu için arayüz geri yüklenecek.");
                _locked = _away = _idle = false;
                Want();
            }
            else if (_idle)
            {
                if (IdleTime() > BackLimit || (_canProbe && InputDesktop() != "Default")) return;   // henüz kimse dönmedi
                _idle = false;
                Want();
            }
            if (_wanted == null) _wanted = DateTime.Now;
            var now = DateTime.Now;
            if (now - _lastChange < Quiet && now - _wanted.Value < MaxWait) return;
            if (_minimized)
            {
                ShowAgain();
                _lastChange = DateTime.Now;   // içerik, pencere yerleştikten sonra (sonraki turda) takılır
                _wanted = DateTime.Now;
                return;
            }
            Restore();
        }

        private void Restore()
        {
            var c = _live;
            if (c == null) return;
            var paused = DateTime.Now - _suspendedAt;
            AppLife.Write("Arayüz geri yükleniyor · " + AppLife.ScreenText());
            _w.Content = c;   // hata olursa _live dolu kalır: sonraki turda yeniden denenir, içerik kaybolmaz
            _timer.Stop();
            _live = null;
            _wanted = null;
            _awakeSince = DateTime.Now;
            _restored();
            // yerleşim ve çizim bittikten sonra yazılır: bu satır yoksa sorun içeriğin geri yüklenmesindedir
            _w.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                AppLife.Write("Arayüz geri yüklendi (uyku " + (int)paused.TotalHours + " sa " + paused.Minutes + " dk).")));
        }

        /// <summary>Uykudayken pencerede duran sade içerik.</summary>
        private UIElement Cover()
        {
            var p = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            p.Children.Add(new TextBlock { Text = "Arayüz uykudaydı, geri yükleniyor.", FontSize = 16, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
            p.Children.Add(new TextBlock
            {
                Text = "İşler, redist döngüsü ve zamanlanmış görevler çalışmaya devam ediyor. Ekran birkaç saniye içinde geri yüklenir.",
                Margin = new Thickness(0, 8, 0, 12), HorizontalAlignment = HorizontalAlignment.Center
            });
            var b = new Button { Content = "Şimdi göster", HorizontalAlignment = HorizontalAlignment.Center };
            b.Click += (s, e) => { _locked = _away = _idle = false; Restore(); };
            p.Children.Add(b);
            return p;
        }

        // ---------- pencere / kullanım süresi ----------

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetForegroundWindow(IntPtr h);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);

        [StructLayout(LayoutKind.Sequential)]
        private struct LastInput { public uint Size; public uint Tick; }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetLastInputInfo(ref LastInput info);

        /// <summary>Oturumda (tüm uygulamalar) son fare / klavye kullanımından beri geçen süre.</summary>
        private static TimeSpan IdleTime()
        {
            var i = new LastInput { Size = 8 };
            if (!GetLastInputInfo(ref i)) return TimeSpan.Zero;
            return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - i.Tick));
        }

        // ---------- oturum durumu ----------

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr OpenInputDesktop(uint flags, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint access);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseDesktop(IntPtr h);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetUserObjectInformationW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetUserObjectInformation(IntPtr h, int index, StringBuilder info, int bytes, out int needed);

        [DllImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool WTSQuerySessionInformation(IntPtr server, int session, int infoClass, out IntPtr buffer, out int bytes);

        [DllImport("wtsapi32.dll")]
        private static extern void WTSFreeMemory(IntPtr p);

        /// <summary>Girdi alan masaüstünün adı: "Default" = kullanıcının masaüstü; kilitliyken "Winlogon" (erişilemez, "").</summary>
        private static string InputDesktop()
        {
            IntPtr h = IntPtr.Zero;
            try
            {
                h = OpenInputDesktop(0, false, 0x0001);   // DESKTOP_READOBJECTS
                if (h == IntPtr.Zero) return "";
                var sb = new StringBuilder(64);
                int need;
                return GetUserObjectInformation(h, 2, sb, sb.Capacity * 2, out need) ? sb.ToString() : "";   // UOI_NAME
            }
            catch { return ""; }
            finally { if (h != IntPtr.Zero) CloseDesktop(h); }
        }

        private static bool SessionActive()
        {
            IntPtr p = IntPtr.Zero;
            try
            {
                int n;
                return WTSQuerySessionInformation(IntPtr.Zero, -1, 8, out p, out n) && n >= 4 && Marshal.ReadInt32(p) == 0;   // WTSConnectState = WTSActive
            }
            catch { return false; }
            finally { if (p != IntPtr.Zero) WTSFreeMemory(p); }
        }
    }
}

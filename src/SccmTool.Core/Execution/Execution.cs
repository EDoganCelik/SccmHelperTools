using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;

namespace SccmTool.Core
{
    /// <summary>Sonuçların arayüz iş parçacığına aktarılması (App tarafı 200 ms'de bir toplu uygular).</summary>
    public interface IUiSink
    {
        void Post(Action action);
    }

    /// <summary>
    /// Uygulama genelinde TEK kota: 10 adanmış iş parçacığı (WMI/DCOM çağrıları bloklayıcı; ThreadPool aç kalmasın).
    /// Takılı kalan bir çağrı bitene kadar slot meşgul sayılır; gerçekte 10'dan fazla bağlantı açılmaz.
    /// </summary>
    public sealed class HostThrottle : IDisposable
    {
        private readonly BlockingCollection<Action> _queue = new BlockingCollection<Action>();
        private readonly List<Thread> _threads = new List<Thread>();
        private int _busy;

        public int MaxParallel { get; private set; }
        public int Busy { get { return Volatile.Read(ref _busy); } }
        public int Queued { get { return _queue.Count; } }

        public HostThrottle(int threads)
        {
            MaxParallel = threads;
            for (int i = 0; i < threads; i++)
            {
                var t = new Thread(Loop) { IsBackground = true, Name = "Host-" + (i + 1) };
                t.SetApartmentState(ApartmentState.MTA);
                t.Start();
                _threads.Add(t);
            }
        }

        public void Enqueue(Action work) { _queue.Add(work); }

        private void Loop()
        {
            foreach (var a in _queue.GetConsumingEnumerable())
            {
                Interlocked.Increment(ref _busy);
                try { a(); }
                catch (Exception ex) { DiagLog.Write("HostThrottle: iş parçacığında yakalanmamış hata", ex); }
                finally { Interlocked.Decrement(ref _busy); }
            }
        }

        public void Dispose() { try { _queue.CompleteAdding(); } catch { } }
    }

    public enum JobStatus { Running, Completed, Cancelled }

    public enum OutcomeKind { Completed, Failed, Cancelled, TimedOut }

    public sealed class JobOutcome<T>
    {
        public string Host;
        public T Result;
        public OutcomeKind Kind;
        public string Error = "";
        public bool Ok { get { return Kind == OutcomeKind.Completed; } }

        /// <summary>Format-JobError karşılığı: "Iptal edildi" | "Zaman asimi..." | "Islem hatasi: ..."</summary>
        public string ErrorText
        {
            get
            {
                if (Kind == OutcomeKind.Cancelled) return Texts.Cancelled;
                if (Kind == OutcomeKind.TimedOut) return "Islem hatasi: zaman asimi (" + Error + ")";
                return "Islem hatasi: " + Error;
            }
        }

        public string PendingFill { get { return Kind == OutcomeKind.Cancelled ? Texts.Cancelled : Texts.NotReceived; } }
    }

    public sealed class JobOptions
    {
        public TimeSpan? PerHostTimeout;
        public string Unit = "makine";
        public bool IsWrite;
    }

    /// <summary>"İşler" çekmecesinde görünen iş. Sayaçlar yalnız arayüz iş parçacığında değişir.</summary>
    public sealed class JobInfo : INotifyPropertyChanged
    {
        private int _done, _failed, _waiting, _hung;
        private JobStatus _status = JobStatus.Running;
        private string _phase = "";
        internal readonly CancellationTokenSource Cts = new CancellationTokenSource();
        internal Action CancelPending;

        public event PropertyChangedEventHandler PropertyChanged;
        public event EventHandler Finished;
        public event EventHandler CancelRequested;

        public string Id { get; private set; }
        public string Title { get; private set; }
        public string Module { get; private set; }
        public int Total { get; internal set; }
        public string Unit { get; internal set; }
        public DateTime Started { get; private set; }
        public DateTime? FinishedAt { get; private set; }
        public CancellationToken Token { get { return Cts.Token; } }

        public JobInfo(string title, string module)
        {
            Id = Guid.NewGuid().ToString("N").Substring(0, 8);
            Title = title; Module = module; Started = DateTime.Now; Unit = "makine";
        }

        public int Done { get { return _done; } internal set { _done = value; Raise("Done"); Raise("Text"); Raise("Progress"); } }
        public int Failed { get { return _failed; } internal set { _failed = value; Raise("Failed"); Raise("Text"); } }
        public int Waiting { get { return _waiting; } private set { _waiting = value; Raise("Waiting"); Raise("Text"); } }
        public int Hung { get { return _hung; } internal set { _hung = value; Raise("Hung"); Raise("Text"); } }
        public JobStatus Status { get { return _status; } private set { _status = value; Raise("Status"); Raise("IsRunning"); Raise("Text"); } }
        public bool IsRunning { get { return _status == JobStatus.Running; } }
        public double Progress { get { return Total == 0 ? 0 : 100.0 * _done / Total; } }

        /// <summary>Ön aşama metni (ör. "SCCM kayıtları alınıyor").</summary>
        public string Phase { get { return _phase; } set { _phase = value ?? ""; Raise("Phase"); Raise("Text"); } }

        public string Text
        {
            get
            {
                string s = Title + ": " + _done + " / " + Total;
                if (_failed > 0) s += " · hata " + _failed;
                if (_waiting > 0) s += " · sonuç bekleyen " + _waiting;
                if (_hung > 0) s += " · askıda " + _hung;
                if (_phase.Length > 0 && IsRunning) s += " · " + _phase;
                if (_status == JobStatus.Cancelled) s += " · iptal edildi";
                else if (_status == JobStatus.Completed) s += " · tamamlandı";
                return s;
            }
        }

        public void AddWaiting() { Waiting = _waiting + 1; }

        public void ReleaseWaiting()
        {
            if (_waiting > 0) Waiting = _waiting - 1;
            CheckFinished();
        }

        public void Cancel()
        {
            if (!IsRunning) return;
            try { Cts.Cancel(); } catch { }
            var cp = CancelPending;
            if (cp != null) cp();
            var h = CancelRequested;
            if (h != null) h(this, EventArgs.Empty);
            if (_waiting > 0) Waiting = 0;
            Status = JobStatus.Cancelled;
            FinishedAt = DateTime.Now;
            var f = Finished;
            if (f != null) f(this, EventArgs.Empty);
        }

        internal void CheckFinished()
        {
            if (!IsRunning) return;
            if (_done >= Total && _waiting == 0)
            {
                Status = JobStatus.Completed;
                FinishedAt = DateTime.Now;
                var f = Finished;
                if (f != null) f(this, EventArgs.Empty);
            }
        }

        private void Raise(string name)
        {
            var h = PropertyChanged;
            if (h != null) h(this, new PropertyChangedEventArgs(name));
        }
    }

    /// <summary>
    /// TEK iş motoru (RunspacePool + Timer yoklaması yerine). Uygulama genelinde aynı anda en fazla 10 hedef.
    /// İptal: başlamamış hostlar hemen "Iptal edildi"; uçuştaki WMI çağrısı bitince sonucu YOK SAYILIR.
    /// İş başına üst sınır aşılırsa "Zaman asimi"; takılı çağrı bitene kadar slot meşgul kalır (askıda).
    /// </summary>
    public sealed class JobRunner
    {
        private readonly IUiSink _sink;
        private readonly HostThrottle _throttle;

        public ObservableCollection<JobInfo> Jobs { get; private set; }
        public TimeSpan DefaultPerHostTimeout = TimeSpan.FromSeconds(120);

        /// <summary>
        /// Arayüz geri çağrısında (sonuç işleme) beklenmeyen hata. Önceden sessizce yutuluyordu; artık tanılama günlüğüne
        /// yazılır ve uygulama durum çubuğunda gösterebilsin diye bu olay tetiklenir (arayüz iş parçacığında).
        /// </summary>
        public event Action<string, Exception> CallbackError;

        private void ReportCallbackError(string title, Exception ex)
        {
            DiagLog.Write("İş sonucu işlenirken hata: " + title, ex);
            var h = CallbackError;
            if (h != null) { try { h(title, ex); } catch { } }
        }
        public HostThrottle Throttle { get { return _throttle; } }
        public IUiSink Sink { get { return _sink; } }

        public JobRunner(IUiSink sink, int maxParallel = 10)
        {
            _sink = sink;
            _throttle = new HostThrottle(maxParallel);
            Jobs = new ObservableCollection<JobInfo>();
        }

        private sealed class Slot { public int Reported; }

        /// <summary>Arayüz iş parçacığından çağrılır.</summary>
        public JobInfo Start<T>(string title, string module, IList<string> hosts, Func<string, CancellationToken, T> work,
            Action<JobOutcome<T>> onResult, JobOptions options = null, JobInfo existing = null)
        {
            var job = existing ?? new JobInfo(title, module);
            job.Total = hosts.Count;
            job.Unit = options != null ? options.Unit : "makine";
            if (existing == null) AddJob(job);
            TimeSpan timeout = options != null && options.PerHostTimeout.HasValue ? options.PerHostTimeout.Value : DefaultPerHostTimeout;
            var slots = new List<KeyValuePair<string, Slot>>();
            foreach (var h in hosts) slots.Add(new KeyValuePair<string, Slot>(h, new Slot()));

            Action<string, Slot, OutcomeKind, T, string> report = (host, slot, kind, res, err) =>
            {
                if (Interlocked.CompareExchange(ref slot.Reported, 1, 0) != 0) return;
                _sink.Post(() =>
                {
                    job.Done = job.Done + 1;
                    if (kind != OutcomeKind.Completed) job.Failed = job.Failed + 1;
                    try { onResult(new JobOutcome<T> { Host = host, Result = res, Kind = kind, Error = err ?? "" }); }
                    catch (Exception ex) { ReportCallbackError(job.Title + " / " + host, ex); }
                    job.CheckFinished();
                });
            };

            job.CancelPending = () =>
            {
                foreach (var s in slots) report(s.Key, s.Value, OutcomeKind.Cancelled, default(T), "");
            };

            if (hosts.Count == 0) { _sink.Post(job.CheckFinished); return job; }

            foreach (var kv in slots)
            {
                string host = kv.Key;
                Slot slot = kv.Value;
                _throttle.Enqueue(() =>
                {
                    if (job.Token.IsCancellationRequested) { report(host, slot, OutcomeKind.Cancelled, default(T), ""); return; }
                    if (Volatile.Read(ref slot.Reported) != 0) return;
                    int hung = 0;
                    Timer timer = null;
                    timer = new Timer(_ =>
                    {
                        if (Volatile.Read(ref slot.Reported) == 0)
                        {
                            Interlocked.Exchange(ref hung, 1);
                            _sink.Post(() => job.Hung = job.Hung + 1);
                            report(host, slot, OutcomeKind.TimedOut, default(T), ((int)timeout.TotalSeconds) + " sn");
                        }
                    }, null, timeout, System.Threading.Timeout.InfiniteTimeSpan);
                    try
                    {
                        var res = work(host, job.Token);
                        report(host, slot, OutcomeKind.Completed, res, "");
                    }
                    catch (OperationCanceledException) { report(host, slot, OutcomeKind.Cancelled, default(T), ""); }
                    catch (Exception ex) { report(host, slot, OutcomeKind.Failed, default(T), ErrorText.Innermost(ex)); }
                    finally
                    {
                        timer.Dispose();
                        if (Interlocked.CompareExchange(ref hung, 0, 1) == 1) _sink.Post(() => { if (job.Hung > 0) job.Hung = job.Hung - 1; });
                    }
                });
            }
            return job;
        }

        /// <summary>Tek parça iş (SMS Provider toplu sorgusu, AD yükleme, bağlantı): host kotasını TÜKETMEZ.</summary>
        public JobInfo StartSingle<T>(string title, string module, Func<CancellationToken, T> work, Action<T, string, bool> onDone, JobInfo existing = null)
        {
            var job = existing ?? new JobInfo(title, module);
            if (existing == null) { job.Total = 1; AddJob(job); }
            int reported = 0;
            Action<T, string, bool> finish = (res, err, cancelled) =>
            {
                if (Interlocked.CompareExchange(ref reported, 1, 0) != 0) return;
                _sink.Post(() =>
                {
                    try { onDone(res, err, cancelled); } catch (Exception ex) { ReportCallbackError(job.Title, ex); }
                    if (existing == null)
                    {
                        job.Done = 1;
                        if (err != null || cancelled) job.Failed = 1;
                        job.CheckFinished();
                    }
                });
            };
            if (existing == null) job.CancelPending = () => finish(default(T), null, true);
            Task.Factory.StartNew(() =>
            {
                try
                {
                    var r = work(job.Token);
                    if (job.Token.IsCancellationRequested) finish(default(T), null, true);
                    else finish(r, null, false);
                }
                catch (OperationCanceledException) { finish(default(T), null, true); }
                catch (Exception ex) { finish(default(T), ErrorText.Innermost(ex), false); }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            return job;
        }

        /// <summary>Kota içinde tek iş (ör. "cevap gelmedi" analizi).</summary>
        public void EnqueueHostWork(Action work) { _throttle.Enqueue(work); }

        public JobInfo CreateJob(string title, string module, int total)
        {
            var j = new JobInfo(title, module) { Total = total };
            AddJob(j);
            return j;
        }

        private void AddJob(JobInfo job)
        {
            Jobs.Insert(0, job);
            while (Jobs.Count > 40)
            {
                JobInfo last = null;
                for (int i = Jobs.Count - 1; i >= 0; i--) if (!Jobs[i].IsRunning) { last = Jobs[i]; break; }
                if (last == null) break;
                Jobs.Remove(last);
            }
        }

        public int RunningCount
        {
            get { int n = 0; foreach (var j in Jobs) if (j.IsRunning) n++; return n; }
        }
    }
}

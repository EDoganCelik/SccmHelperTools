using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.Serialization;
using System.Threading;

namespace SccmTool.Core
{
    [DataContract]
    public sealed class AdSource
    {
        [DataMember(Order = 1)] public string Domain { get; set; }
        [DataMember(Order = 2)] public string OU { get; set; }
        /// <summary>İsteğe bağlı ADWS sunucusu (DC FQDN). Boşsa DNS SRV ile bulunur.</summary>
        [DataMember(Order = 3)] public string Server { get; set; }
        public string Key { get { return (Domain ?? "").ToLowerInvariant() + "|" + (OU ?? "").ToLowerInvariant(); } }
    }

    public sealed class AdComputer
    {
        public string Name = "";
        public bool Enabled;
        public long? LastLogonTimestamp;
        public string DistinguishedName = "";
        public string Domain = "";
    }

    public sealed class AdLookup
    {
        public string Status = "";
        public string LastLogon = "";
        public string Detail = "";
        public List<string> Domains = new List<string>();
    }

    public sealed class AdSourceStatus
    {
        public string Domain = "";
        public string OU = "";
        public bool Ok;
        public int Count;
        public int Seconds;
        public string Error = "";
        public string Text { get { return Ok ? Domain + ": " + Count.ToString("N0", CultureInfo.CurrentCulture) + " (" + Seconds + " sn)" : Domain + ": HATA"; } }
    }

    public sealed class AdLoadCompleted : EventArgs
    {
        public List<AdSourceStatus> Results = new List<AdSourceStatus>();
        public int Total;
        public int Seconds;
        public string FatalError = "";
        public bool AnyOk { get { return Results.Any(r => r.Ok); } }
        public List<string> Errors { get { return Results.Where(r => !r.Ok).Select(r => r.Domain + " [" + r.OU + "]: " + r.Error).ToList(); } }
    }

    /// <summary>
    /// AD verisi girilen domain/OU'lardan (alt OU dahil) ADWS (TCP 9389, PowerShell AD modülü ile aynı yol) ile çekilip SADECE BELLEKTE tutulur.
    /// İstemciden LDAP / LDAPS bağlantısı yapılmaz.
    /// Kontroller AD'ye değil bu veriye bakar (kısa ad, ilk eşleşen). Bir OU hata verirse ÖNCEKİ verisi korunur.
    /// Yeni yükleme bitene kadar eski anlık görüntü kullanılır (atomik değiştirme).
    /// </summary>
    public sealed class AdCacheService
    {
        private readonly object _gate = new object();
        private Dictionary<string, List<AdComputer>> _snapshot;          // kisa ad -> kayitlar (kaynak sirasinda)
        private Dictionary<string, List<AdComputer>> _bySource = new Dictionary<string, List<AdComputer>>();
        private volatile bool _loading;

        public bool IsLoading { get { return _loading; } }
        public DateTime? LoadedAt { get; private set; }
        public int Count { get; private set; }
        public bool HasData { get { return _snapshot != null; } }
        public List<AdSourceStatus> LastStatus { get; private set; }
        public string ProgressText { get; private set; }

        public event EventHandler<string> Progress;
        public event EventHandler<AdLoadCompleted> Completed;

        public AdCacheService() { LastStatus = new List<AdSourceStatus>(); ProgressText = ""; }

        // distinguishedName istenmez (kullanılmıyor). Get-ADComputer -Properties lastLogonTimestamp ile aynı alanlar.
        private static readonly string[] Attrs = { "name", "userAccountControl", "lastLogonTimestamp" };

        /// <summary>Tek domain/OU: ADWS sunucusu (girilen ya da DNS SRV'den) bulunur, bilgisayar hesapları okunur.</summary>
        public static List<AdComputer> LoadSource(AdSource src, CancellationToken ct, Action<string> progress = null)
        {
            string note;
            var candidates = AdwsLocator.Candidates(src.Domain, src.Server, out note);
            if (candidates.Count == 0) throw new AdwsException("ADWS sunucusu bulunamadı (" + src.Domain + "): " + note + ". AD Verisi ekranında 'ADWS sunucusu' kolonuna bir DC adı girebilirsiniz.");
            string baseDn = string.IsNullOrWhiteSpace(src.OU) ? AdwsClient.DomainDn(src.Domain) : src.OU.Trim();
            var tried = new List<string>();
            foreach (var dc in candidates)
            {
                ct.ThrowIfCancellationRequested();
                if (!TcpProbe.Test(dc, AdwsClient.Port, AdwsClient.ProbeTimeoutMs)) { tried.Add(dc + ": TCP 9389 kapalı / erişilemiyor"); continue; }
                try
                {
                    if (progress != null) progress(dc);
                    var objs = AdwsClient.Search(dc, baseDn, "(objectCategory=computer)", Attrs, ct, n => { if (progress != null) progress(dc + " · " + n.ToString("N0", CultureInfo.CurrentCulture)); });
                    var list = new List<AdComputer>(objs.Count);
                    foreach (var o in objs)
                    {
                        var c = new AdComputer { Domain = src.Domain, Name = o.First("name") };
                        int uac;
                        int.TryParse(o.First("userAccountControl"), NumberStyles.Integer, CultureInfo.InvariantCulture, out uac);
                        c.Enabled = (uac & 0x2) == 0;   // Get-ADComputer Enabled ile ayni anlam
                        long ll;
                        if (long.TryParse(o.First("lastLogonTimestamp"), NumberStyles.Integer, CultureInfo.InvariantCulture, out ll)) c.LastLogonTimestamp = ll;
                        if (c.Name.Length > 0) list.Add(c);
                    }
                    return list;
                }
                catch (AdwsException ex)
                {
                    if (!ex.Retryable) throw;
                    tried.Add(ex.Message);
                }
            }
            throw new AdwsException("ADWS'e hiçbir DC üzerinden ulaşılamadı (" + src.Domain + "): " + string.Join(" | ", tried));
        }

        /// <summary>Kaynakları SIRAYLA yükler (arka planda çağrılır).</summary>
        public AdLoadCompleted Reload(IList<AdSource> sources, CancellationToken ct)
        {
            var done = new AdLoadCompleted { Total = sources.Count };
            if (sources.Count == 0) return done;
            _loading = true;
            var total = System.Diagnostics.Stopwatch.StartNew();
            var newBySource = new Dictionary<string, List<AdComputer>>();
            try
            {
                for (int i = 0; i < sources.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var s = sources[i];
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    SetProgress((i + 1) + " / " + sources.Count + "  " + s.Domain, total);
                    var st = new AdSourceStatus { Domain = s.Domain, OU = s.OU };
                    try
                    {
                        int idx = i;
                        var data = LoadSource(s, ct, t => SetProgress((idx + 1) + " / " + sources.Count + "  " + s.Domain + " (ADWS: " + t + ")", total));
                        newBySource[s.Key] = data;
                        st.Ok = true; st.Count = data.Count;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        st.Error = ex.Message;
                        List<AdComputer> old;
                        lock (_gate) { if (_bySource.TryGetValue(s.Key, out old)) newBySource[s.Key] = old; }
                    }
                    st.Seconds = (int)sw.Elapsed.TotalSeconds;
                    done.Results.Add(st);
                }
                if (done.AnyOk)
                {
                    var snap = NameMap.Create<List<AdComputer>>();
                    int count = 0;
                    foreach (var s in sources)
                    {
                        List<AdComputer> l;
                        if (!newBySource.TryGetValue(s.Key, out l)) continue;
                        foreach (var c in l)
                        {
                            List<AdComputer> e;
                            if (!snap.TryGetValue(c.Name, out e)) { e = new List<AdComputer>(); snap[c.Name] = e; }
                            e.Add(c);
                            count++;
                        }
                    }
                    lock (_gate)
                    {
                        _bySource = newBySource;
                        _snapshot = snap;
                        Count = count;
                        LoadedAt = DateTime.Now;
                    }
                }
            }
            catch (OperationCanceledException) { done.FatalError = "Iptal edildi"; }
            catch (Exception ex) { done.FatalError = ex.Message; }
            finally
            {
                _loading = false;
                done.Seconds = (int)total.Elapsed.TotalSeconds;
                LastStatus = done.Results;
                ProgressText = "";
            }
            var h = Completed;
            if (h != null) h(this, done);
            return done;
        }

        private void SetProgress(string text, System.Diagnostics.Stopwatch sw)
        {
            ProgressText = text + " (" + (int)sw.Elapsed.TotalSeconds + " sn)";
            var h = Progress;
            if (h != null) h(this, ProgressText);
        }

        /// <summary>Get-AdComputerInfo: kısa ad ile, İLK eşleşen kayıt.</summary>
        public AdLookup Lookup(string host)
        {
            var res = new AdLookup();
            Dictionary<string, List<AdComputer>> snap;
            lock (_gate) snap = _snapshot;
            if (snap == null)
            {
                res.Status = _loading ? "Yukleniyor" : "Sorgulanamadi";
                res.Detail = _loading ? "AD verisi yukleniyor; bitince AD kolonlari otomatik dolar" : "AD verisi yuklenmedi (AD Verisi ekranindan yukleyin)";
                return res;
            }
            List<AdComputer> l;
            if (!snap.TryGetValue(HostName.Short(host), out l) || l.Count == 0)
            {
                res.Status = "Bulunamadi"; res.LastLogon = "N/A"; res.Detail = "AD verisinde (girilen OU'larda) yok";
                return res;
            }
            var c = l[0];
            res.Status = c.Enabled ? "Enabled" : "Disabled";
            res.LastLogon = c.LastLogonTimestamp.HasValue && c.LastLogonTimestamp.Value > 0
                ? DateTime.FromFileTime(c.LastLogonTimestamp.Value).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                : "Hic";
            res.Domains = l.Select(x => x.Domain).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return res;
        }

        public Dictionary<string, int> CountsBySource()
        {
            var d = new Dictionary<string, int>();
            lock (_gate) foreach (var kv in _bySource) d[kv.Key] = kv.Value.Count;
            return d;
        }
    }
}

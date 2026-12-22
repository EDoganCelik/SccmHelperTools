using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace SccmTool.Core
{
    public enum IdentityState { None, Verified, Mismatch, Unverified, Exempt }

    public sealed class ReachResult
    {
        public bool DnsOk;
        public string DnsText = "";
        public List<string> Ips = new List<string>();
        public string Ip = "";
        public bool Online;
        public IdentityState Identity;
        public string ActualName = "";
        public string OnlineText = "Hayir";
        public string Note = "";
        public Reason Reason;

        /// <summary>PS ile aynı metin: Dogrulandi | Uyusmuyor | Dogrulanamadi | Muaf | ''</summary>
        public string IdentityText
        {
            get
            {
                switch (Identity)
                {
                    case IdentityState.Verified: return "Dogrulandi";
                    case IdentityState.Mismatch: return "Uyusmuyor";
                    case IdentityState.Unverified: return "Dogrulanamadi";
                    case IdentityState.Exempt: return "Muaf";
                    default: return "";
                }
            }
        }

        /// <summary>
        /// "ping cihaz" komutunun göstereceği TEK adres: yanıt veren (kimliği doğrulanan) adres; yanıt yoksa DNS'in ilk adresi.
        /// DNS birden fazla adres döndürse de yalnız biri verilir.
        /// </summary>
        public string PingIp { get { return Ip.Length > 0 ? Ip : Ips.Count > 0 ? Ips[0] : ""; } }

        public bool Verified { get { return Online && Identity == IdentityState.Verified; } }
    }

    /// <summary>"Sadece ping" listesi: tam ad VEYA kısa ad joker desene uyarsa true. Ayarlardan enjekte edilir.</summary>
    public sealed class PingOnlyMatcher
    {
        private readonly List<Regex> _rx = new List<Regex>();
        public string Patterns { get; private set; }

        public PingOnlyMatcher(string patterns)
        {
            Patterns = patterns ?? "";
            foreach (var p in Regex.Split(Patterns, @"[,;\s]+"))
                if (!string.IsNullOrEmpty(p)) _rx.Add(Wildcard.ToRegex(p));
        }

        public bool IsMatch(string host)
        {
            if (_rx.Count == 0 || string.IsNullOrEmpty(host)) return false;
            string sh = host.Split('.')[0];
            foreach (var r in _rx) if (r.IsMatch(host) || r.IsMatch(sh)) return true;
            return false;
        }
    }

    public sealed class ReachOptions
    {
        public int PingCount = 2;
        public int PingTimeoutMs = 1000;
        public int TcpTimeoutMs = 1500;
        public int NetBiosTimeoutMs = 1000;
    }

    public sealed class WmiNameResult
    {
        public string Name = "";
        public WmiFailKind Kind;
        public string Text = "";
        public bool Failed;
    }

    /// <summary>Get-HostReach: DNS + ping + KİMLİK DOĞRULAMA. "Online" = ping VAR ve ad uyuşmazlığı YOK.</summary>
    public sealed class HostReachService
    {
        private volatile PingOnlyMatcher _pingOnly = new PingOnlyMatcher("");
        public ReachOptions Options = new ReachOptions();

        public PingOnlyMatcher PingOnly
        {
            get { return _pingOnly; }
            set { _pingOnly = value ?? new PingOnlyMatcher(""); }
        }

        public bool IsPingOnly(string host) { return _pingOnly.IsMatch(host); }

        public static WmiNameResult GetWmiComputerName(string target)
        {
            try
            {
                var sc = WmiConnector.Connect(target, "root\\cimv2");
                foreach (var o in WmiConnector.Query(sc, "SELECT Name FROM Win32_ComputerSystem"))
                    return new WmiNameResult { Name = o.Str("Name") };
                return new WmiNameResult { Kind = WmiFailKind.Other, Text = "Win32_ComputerSystem bos dondu", Failed = true };
            }
            catch (Exception ex)
            {
                var why = WmiErrorClassifier.Classify(ex);
                return new WmiNameResult { Kind = why.Kind, Text = why.Text, Failed = true };
            }
        }

        public ReachResult Check(string host)
        {
            string shortName = HostName.Short(host);
            string nbExp = shortName.Length > 15 ? shortName.Substring(0, 15) : shortName;
            var r = new ReachResult();

            var dns = DnsResolver.Resolve(host);
            r.DnsOk = dns.Ok;
            r.DnsText = dns.Text;
            r.Ips = dns.Ips;
            if (!dns.Ok)
            {
                r.Note = "DNS cozumlenemedi, ping/servis kontrolu yapilmadi";
                r.Reason = dns.Text.StartsWith("DNS hatasi", StringComparison.Ordinal) ? Reason.DnsError : Reason.NoSuchHost;
                return r;
            }

            var alive = dns.Ips.Where(ip => PingProbe.Test(ip, Options.PingCount, Options.PingTimeoutMs)).ToList();
            if (alive.Count == 0) { r.Note = "Makine yanit vermiyor (ping basarisiz)"; r.Reason = Reason.Offline; return r; }

            // "Sadece ping" listesindeki cihaz: ping var -> cevrimici (NetBIOS / WMI kimlik dogrulamasi YAPILMAZ)
            if (IsPingOnly(host))
            {
                r.Ip = alive[0]; r.Online = true; r.Identity = IdentityState.Exempt; r.OnlineText = "Evet (sadece ping)";
                r.Note = "Sadece ping listesinde: kimlik (NetBIOS / WMI) ve servis kontrolu yapilmadi.";
                return r;
            }

            // 1) NetBIOS: ping veren her IP icin cihazin gercek adi
            var wrong = new List<KeyValuePair<string, string>>();
            foreach (var ip in alive)
            {
                var nb = NetBiosClient.QueryName(ip, Options.NetBiosTimeoutMs);
                if (string.IsNullOrEmpty(nb)) continue;
                if (string.Equals(nb, nbExp, StringComparison.OrdinalIgnoreCase))
                {
                    r.Ip = ip; r.Online = true; r.Identity = IdentityState.Verified; r.ActualName = nb; r.OnlineText = "Evet";
                    return r;
                }
                wrong.Add(new KeyValuePair<string, string>(ip, nb));
            }
            r.Ip = alive[0];

            // 2) WMI (ad uzerinden; sonraki servis/WMI istekleri de bu adla gidecegi icin dogru soru budur)
            WmiNameResult w = null;
            if (TcpProbe.Test(alive[0], 135, Options.TcpTimeoutMs)) w = GetWmiComputerName(host);
            if (w != null && !string.IsNullOrEmpty(w.Name))
            {
                if (string.Equals(w.Name, shortName, StringComparison.OrdinalIgnoreCase) || string.Equals(w.Name, nbExp, StringComparison.OrdinalIgnoreCase))
                {
                    r.Online = true; r.Identity = IdentityState.Verified; r.ActualName = w.Name; r.OnlineText = "Evet";
                    return r;
                }
                wrong = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(alive[0], w.Name) };
            }
            else if (w != null && w.Kind == WmiFailKind.Identity && wrong.Count == 0)
            {
                string hint = "";
                try
                {
                    var hn = Dns.GetHostEntry(alive[0]).HostName ?? "";
                    hint = hn.Split('.')[0];
                }
                catch { }
                hint = (!string.IsNullOrEmpty(hint) && !string.Equals(hint, shortName, StringComparison.OrdinalIgnoreCase)) ? " (PTR: " + hint + ")" : "";
                wrong = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(alive[0], "bilinmeyen cihaz" + hint) };
            }

            if (wrong.Count > 0)
            {
                var x = wrong[0];
                r.Identity = IdentityState.Mismatch;
                r.ActualName = x.Value;
                r.Ip = x.Key;
                r.OnlineText = "Hayir (IP baska cihazda: " + x.Value + ")";
                r.Note = "Ping cevabi BASKA cihazdan geliyor: " + x.Key + " su an '" + x.Value + "' (eski DNS kaydi / VPN). Makine cevrimdisi kabul edildi.";
                r.Reason = Reason.IpOnOtherDevice;
                return r;
            }

            // Ad okunamadi: ping cevabi BU makineden mi bilinmiyor -> CEVRIMDISI kabul edilir.
            r.Online = false;
            r.Identity = IdentityState.Unverified;
            r.OnlineText = "Hayir (ping var, cihaz dogrulanamadi: " + alive[0] + ")";
            string why = w != null ? w.Text : "TCP 135 (RPC) kapali";
            r.Note = "Ping cevabi var (" + alive[0] + ") ancak cevap verenin bu makine oldugu dogrulanamadi (NetBIOS cevap yok; WMI: " + why + "). Cevrimdisi kabul edildi.";
            r.Reason = Reason.IdentityUnverified;
            return r;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceProcess;

namespace SccmTool.Core
{
    public sealed class ServiceState
    {
        public string Name;
        public string Status;
        public ServiceState() { }
        public ServiceState(string name, string status) { Name = name; Status = status; }
    }

    public sealed class ServiceCheck
    {
        public string Running = "";
        public string NotRunning = "";
        public string CcmExec = "";
        public List<ServiceState> Detail = new List<ServiceState>();
        public string Note = "";

        public static ServiceCheck NotChecked(string text)
        {
            return new ServiceCheck { Running = text, NotRunning = text, CcmExec = text };
        }
    }

    /// <summary>Get-ServiceCheck: istenen servisler + CcmExec, TEK RPC çağrısı (ServiceController.GetServices).</summary>
    public static class ServiceStatusReader
    {
        public static ServiceCheck Check(string host, IEnumerable<string> names, bool pingOnly)
        {
            var r = new ServiceCheck();
            if (pingOnly) return ServiceCheck.NotChecked("Kontrol edilmedi (sadece ping)");
            Dictionary<string, string> map = null;
            try
            {
                var all = ServiceController.GetServices(host);
                map = NameMap.Create<string>();
                foreach (var s in all)
                {
                    try
                    {
                        string st = s.Status.ToString();
                        map[s.ServiceName] = st;
                        if (!map.ContainsKey(s.DisplayName)) map[s.DisplayName] = st;
                    }
                    catch { }
                    finally { s.Dispose(); }
                }
            }
            catch (Exception ex) { r.Note = "Servis listesi alinamadi: " + ErrorText.Innermost(ex); }

            foreach (var sn in names ?? Enumerable.Empty<string>())
            {
                string n = (sn ?? "").Trim();
                if (n.Length == 0) continue;
                string st;
                if (map == null) st = "Erisilemedi";
                else if (!map.TryGetValue(n, out st)) st = "NotFound";
                r.Detail.Add(new ServiceState(n, st));
            }
            r.Running = string.Join(", ", r.Detail.Where(d => d.Status == "Running").Select(d => d.Name));
            r.NotRunning = string.Join(", ", r.Detail.Where(d => d.Status != "Running").Select(d => d.Name + "(" + d.Status + ")"));
            string cc;
            r.CcmExec = map == null ? "Erisilemedi" : (map.TryGetValue("CcmExec", out cc) ? cc : "Yok");
            return r;
        }
    }

    public sealed class FixRow
    {
        public string Hostname;
        public string ServiceName;
        public string Before;
        public string After;
        public string Note = "";
    }

    public sealed class FixOutcome
    {
        public string Running = "";
        public string NotRunning = "";
        public OpState State;
        public string Summary = "";
        public string Detail = "";
        public List<ServiceState> ServiceDetail = new List<ServiceState>();

        public string ShortResult
        {
            get
            {
                if (System.Text.RegularExpressions.Regex.IsMatch(Summary, "kaldi|bulunamadi|erisilemedi")) return "Bazi servisler baslatilamadi";
                if (Summary.StartsWith("Tum servisler", StringComparison.Ordinal)) return "Tum servisler calisiyor";
                return "Servisler baslatildi";
            }
        }
    }

    /// <summary>Start-RemoteFix: sadece önceki kontrolde durmuş olanları başlatır; 20 sn WaitForStatus.</summary>
    public static class ServiceStarter
    {
        public static bool NeedsFix(IEnumerable<ServiceState> detail)
        {
            return detail != null && detail.Any(s => s.Status != "Running" && s.Status != "NotFound" && s.Status != "Erisilemedi");
        }

        public static List<FixRow> Fix(string host, IEnumerable<ServiceState> previous)
        {
            var results = new List<FixRow>();
            foreach (var s in previous)
            {
                var o = new FixRow { Hostname = host, ServiceName = s.Name, Before = s.Status, After = s.Status };
                if (s.Status == "Running") { o.Note = "Zaten calisiyordu, islem yapilmadi."; results.Add(o); continue; }
                if (s.Status == "NotFound" || s.Status == "Erisilemedi") { o.Note = "Durum " + s.Status + ", islem yapilmadi."; results.Add(o); continue; }
                ServiceController sc = null;
                try
                {
                    sc = new ServiceController(s.Name, host);
                    if (sc.Status != ServiceControllerStatus.Running)
                    {
                        if (sc.Status != ServiceControllerStatus.StartPending) sc.Start();
                        try { sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(20)); } catch { }
                        sc.Refresh();
                    }
                    o.After = sc.Status.ToString();
                    o.Note = o.After == "Running" ? s.Status + " durumundaydi, Running yapildi." : "Baslatildi ama durum hala " + o.After + ".";
                }
                catch (Exception ex) { o.After = "Bilinmiyor"; o.Note = "Hata: " + ErrorText.Innermost(ex); }
                finally { if (sc != null) sc.Dispose(); }
                results.Add(o);
            }
            return results;
        }

        /// <summary>Get-HostSummary.</summary>
        public static string Summarize(IList<FixRow> rows)
        {
            var skip = new[] { "Running", "NotFound", "Erisilemedi" };
            var fixedL = rows.Where(r => !skip.Contains(r.Before) && r.After == "Running").Select(r => r.ServiceName).ToList();
            var still = rows.Where(r => !skip.Contains(r.Before) && r.After != "Running").Select(r => r.ServiceName).ToList();
            var nf = rows.Where(r => r.Before == "NotFound").Select(r => r.ServiceName).ToList();
            var na = rows.Where(r => r.Before == "Erisilemedi").Select(r => r.ServiceName).ToList();
            var parts = new List<string>();
            if (fixedL.Count > 0) parts.Add(string.Join(",", fixedL) + " stopped durumda running yapildi");
            if (still.Count > 0) parts.Add(string.Join(",", still) + " stopped durumda kaldi");
            if (nf.Count > 0) parts.Add(string.Join(",", nf) + " bulunamadi");
            if (na.Count > 0) parts.Add(string.Join(",", na) + " erisilemedi");
            if (parts.Count == 0) return "Tum servisler calisiyor.";
            return string.Join(", ", parts) + ".";
        }

        /// <summary>ConvertFrom-FixRows.</summary>
        public static FixOutcome ToOutcome(IList<FixRow> rows)
        {
            var o = new FixOutcome();
            o.Running = string.Join(", ", rows.Where(r => r.After == "Running").Select(r => r.ServiceName));
            o.NotRunning = string.Join(", ", rows.Where(r => r.After != "Running").Select(r => r.ServiceName + "(" + r.After + ")"));
            o.State = o.NotRunning.Length > 0 ? OpState.Warn : OpState.Ok;
            o.Summary = Summarize(rows);
            o.Detail = "Servis baslatma:\r\n" + string.Join("\r\n", rows.Select(r => "  " + r.ServiceName + ": " + r.Before + " -> " + r.After + " (" + r.Note + ")"));
            o.ServiceDetail = rows.Select(r => new ServiceState(r.ServiceName, r.After)).ToList();
            return o;
        }
    }
}

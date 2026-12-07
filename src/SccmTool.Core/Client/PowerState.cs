using System;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Management;

namespace SccmTool.Core
{
    public sealed class PowerInfo
    {
        public string LastBoot = "";
        public string LastShutdown = "";
        public string Uptime = "";
        public string ShutdownKind = "";
        public string Detail = "";
    }

    /// <summary>
    /// Son açılış / son kapanma (RemoteServiceManager ile aynı yöntem, SADECE OKUR):
    ///  - Son açılış: Win32_OperatingSystem.LastBootUpTime (WMI/DCOM)
    ///  - Son kapanma: System olay günlüğü 1074 / 6006 / 6008 — uzak olay günlüğü (RPC, EventLogSession; WinRM DEĞİL),
    ///    en yeni kayıt sunucu tarafında filtrelenip tek kayıt okunur. Kullanılamazsa yedek: WMI Win32_NTLogEvent (son 60 gün).
    /// </summary>
    public static class PowerStateReader
    {
        private const string ShutdownXPath = "*[System[(EventID=1074 or EventID=6006 or EventID=6008)]]";
        private const string Fmt = "yyyy-MM-dd HH:mm:ss";

        public static string FormatUptime(TimeSpan up)
        {
            if (up < TimeSpan.Zero) up = TimeSpan.Zero;
            return string.Format(CultureInfo.InvariantCulture, "{0}g {1}s {2}dk", (int)up.TotalDays, up.Hours, up.Minutes);
        }

        public static string KindText(int eventId)
        {
            switch (eventId)
            {
                case 1074: return "1074 (planli kapatma / yeniden baslatma)";
                case 6006: return "6006 (olay gunlugu temiz durdu)";
                case 6008: return "6008 (beklenmeyen kapanma)";
                default: return eventId > 0 ? eventId.ToString(CultureInfo.InvariantCulture) : "";
            }
        }

        public static PowerInfo Read(string host, ManagementScope cimv2 = null)
        {
            var p = new PowerInfo();
            string bootErr = "", shutErr = "", via = "";
            try
            {
                var sc = cimv2 ?? WmiConnector.Connect(host, "root\\cimv2");
                foreach (var o in WmiConnector.Query(sc, "SELECT LastBootUpTime FROM Win32_OperatingSystem"))
                {
                    var b = WmiDate.Parse(o.Prop("LastBootUpTime"));
                    if (b.HasValue)
                    {
                        p.LastBoot = b.Value.ToString(Fmt, CultureInfo.InvariantCulture);
                        p.Uptime = FormatUptime(DateTime.Now - b.Value);
                    }
                    break;
                }
                if (p.LastBoot.Length == 0) p.LastBoot = "Bulunamadi";
            }
            catch (Exception ex) { p.LastBoot = "Okunamadi"; bootErr = WmiErrorClassifier.Classify(ex).Text; }

            DateTime? t;
            int id;
            string err;
            if (TryEventLog(host, out t, out id, out err)) via = "olay gunlugu (RPC)";
            else
            {
                shutErr = err;
                if (TryWmi(host, out t, out id, out err)) via = "WMI Win32_NTLogEvent (son 60 gun)";
                else { shutErr += (shutErr.Length > 0 ? " | " : "") + err; t = null; id = -1; }
            }
            if (id == -1) p.LastShutdown = "Okunamadi";
            else if (t.HasValue) { p.LastShutdown = t.Value.ToString(Fmt, CultureInfo.InvariantCulture); p.ShutdownKind = KindText(id); }
            else p.LastShutdown = "Bulunamadi";

            p.Detail = "Son acilis: " + p.LastBoot + (p.Uptime.Length > 0 ? " (calisma suresi " + p.Uptime + ")" : "") + (bootErr.Length > 0 ? " - " + bootErr : "") +
                       "\r\nSon kapanma: " + p.LastShutdown + (p.ShutdownKind.Length > 0 ? " - olay " + p.ShutdownKind : "") +
                       (via.Length > 0 ? " [" + via + "]" : "") + (shutErr.Length > 0 ? " - " + shutErr : "");
            return p;
        }

        /// <summary>true: sorgu çalıştı (time boş olabilir = kayıt yok). false: yöntem kullanılamadı.</summary>
        private static bool TryEventLog(string host, out DateTime? time, out int id, out string error)
        {
            time = null; id = 0; error = "";
            try
            {
                using (var session = new EventLogSession(host))
                {
                    var query = new EventLogQuery("System", PathType.LogName, ShutdownXPath) { Session = session, ReverseDirection = true };
                    using (var reader = new EventLogReader(query))
                    using (var rec = reader.ReadEvent(TimeSpan.FromSeconds(20)))
                    {
                        if (rec != null && rec.TimeCreated.HasValue) { time = rec.TimeCreated.Value; id = rec.Id; }
                    }
                }
                return true;
            }
            catch (Exception ex) { error = "Olay gunlugu: " + ErrorText.Innermost(ex); return false; }
        }

        private static bool TryWmi(string host, out DateTime? time, out int id, out string error)
        {
            time = null; id = 0; error = "";
            try
            {
                string since = ManagementDateTimeConverter.ToDmtfDateTime(DateTime.Now.AddDays(-60));
                var sc = WmiConnector.Connect(host, "root\\cimv2");
                var rows = WmiConnector.Query(sc, "SELECT TimeGenerated, EventCode FROM Win32_NTLogEvent WHERE Logfile = 'System' AND " +
                    "(EventCode = 1074 OR EventCode = 6006 OR EventCode = 6008) AND TimeGenerated >= '" + since + "'", TimeSpan.FromSeconds(60));
                foreach (var o in rows)
                {
                    var tt = WmiDate.Parse(o.Prop("TimeGenerated"));
                    if (tt.HasValue && (!time.HasValue || tt.Value > time.Value)) { time = tt; id = WmiExt.ToInt(o.Prop("EventCode")); }
                }
                return true;
            }
            catch (Exception ex) { error = "WMI: " + WmiErrorClassifier.Classify(ex).Text; return false; }
        }
    }
}

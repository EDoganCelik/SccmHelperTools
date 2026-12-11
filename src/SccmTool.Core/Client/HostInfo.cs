using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;

namespace SccmTool.Core
{
    public sealed class BsodInfo
    {
        public bool Ok;
        /// <summary>VAR | YOK | Okunamadi</summary>
        public string Status = "";
        public int Count;
        public string LastDump = "";
        public string Folder = "";
        public string Detail = "";
    }

    /// <summary>
    /// Mavi ekran (BSOD) — RemoteServiceManager7 ile AYNI KURAL: Minidump klasöründeki dosya sayısı, 2'den fazlaysa "VAR".
    /// FARK: RSM klasörü \\host\C$ (SMB yönetim paylaşımı) ile okuyordu; burada SMB KULLANILMAZ, yalnız WMI:
    /// Win32_OSRecoveryConfiguration.MiniDumpDirectory (+ %SystemRoot% açılımı) ve CIM_DataFile (Drive + Path ile, salt okur).
    /// </summary>
    public static class BsodReader
    {
        /// <summary>RSM: minidump sayısı bu değerden FAZLAYSA "VAR".</summary>
        public const int Threshold = 2;

        public static BsodInfo Read(string host)
        {
            var r = new BsodInfo();
            try
            {
                var sc = WmiConnector.Connect(host, "root\\cimv2");
                string windir = "C:\\Windows", dumpDir = "%SystemRoot%\\Minidump";
                foreach (var o in WmiConnector.Query(sc, "SELECT WindowsDirectory FROM Win32_OperatingSystem"))
                {
                    var w = o.Str("WindowsDirectory");
                    if (w.Length > 0) windir = w.TrimEnd('\\');
                    break;
                }
                try
                {
                    foreach (var o in WmiConnector.Query(sc, "SELECT MiniDumpDirectory FROM Win32_OSRecoveryConfiguration"))
                    {
                        var d = o.Str("MiniDumpDirectory");
                        if (d.Length > 0) dumpDir = d;
                        break;
                    }
                }
                catch { /* varsayılan klasör */ }
                string full = ExpandSystemRoot(dumpDir, windir);
                r.Folder = full;
                string drive, path;
                if (!SplitPath(full, out drive, out path)) throw new InvalidOperationException("Minidump klasörü çözümlenemedi: " + full);

                // CIM_DataFile: Drive + Path ile tam eşleşme (alt klasör taranmaz). Kaçış: \ -> \\ , ' -> \'
                string q = "SELECT Name, LastModified FROM CIM_DataFile WHERE Drive = '" + Wql.Escape(drive) + "' AND Path = '" + Wql.Escape(path) + "'";
                var files = WmiConnector.Query(sc, q, TimeSpan.FromSeconds(60));
                r.Count = files.Count;
                var dates = files.Select(f => WmiDate.Parse(f.Prop("LastModified"))).Where(d => d.HasValue).Select(d => d.Value).ToList();
                if (dates.Count > 0) r.LastDump = dates.Max().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                r.Status = r.Count > Threshold ? "VAR" : "YOK";
                r.Ok = true;
                r.Detail = "Mavi ekran (Minidump, WMI): " + full + " -> " + r.Count + " dosya" + (r.LastDump.Length > 0 ? ", en yeni " + r.LastDump : "") +
                           " => " + r.Status + " (kural: " + Threshold + "'den fazla dosya = VAR)";
            }
            catch (Exception ex)
            {
                r.Ok = false;
                r.Status = "Okunamadi";
                r.Detail = "Mavi ekran okunamadi: " + WmiErrorClassifier.Classify(ex).Text;
            }
            return r;
        }

        public static string ExpandSystemRoot(string dir, string windir)
        {
            var s = (dir ?? "").Trim();
            foreach (var v in new[] { "%SystemRoot%", "%windir%" })
            {
                int i = s.IndexOf(v, StringComparison.OrdinalIgnoreCase);
                if (i >= 0) s = s.Substring(0, i) + windir + s.Substring(i + v.Length);
            }
            return s;
        }

        /// <summary>"C:\Windows\Minidump" -> drive "C:", path "\Windows\Minidump\" (CIM_DataFile biçimi).</summary>
        public static bool SplitPath(string full, out string drive, out string path)
        {
            drive = ""; path = "";
            var s = (full ?? "").Trim();
            if (s.Length < 3 || s[1] != ':' || s[2] != '\\') return false;
            drive = s.Substring(0, 2);
            path = s.Substring(2).TrimEnd('\\') + "\\";
            return true;
        }
    }

    /// <summary>
    /// Oturum açan kullanıcı (SALT OKUR): önce Win32_ComputerSystem.UserName (konsol oturumu — RSM ile aynı);
    /// boşsa explorer.exe süreçlerinin sahipleri (uzak masaüstü / RDP oturumları).
    /// </summary>
    public static class LoggedOnUserReader
    {
        public const string NoSession = "(oturum yok)";

        public static string Read(string host)
        {
            try
            {
                var sc = WmiConnector.Connect(host, "root\\cimv2");
                foreach (var o in WmiConnector.Query(sc, "SELECT UserName FROM Win32_ComputerSystem"))
                {
                    var u = o.Str("UserName");
                    if (u.Length > 0) return u;
                    break;
                }
                var users = new List<string>();
                foreach (ManagementObject p in WmiConnector.Query(sc, "SELECT Handle FROM Win32_Process WHERE Name = 'explorer.exe'"))
                {
                    try
                    {
                        var outp = p.InvokeMethod("GetOwner", null, null);
                        if (outp == null || WmiExt.ToUInt(outp.Prop("ReturnValue")) != 0) continue;
                        string dom = outp.Str("Domain"), usr = outp.Str("User");
                        if (usr.Length > 0) users.Add((dom.Length > 0 ? dom + "\\" : "") + usr);
                    }
                    catch { }
                }
                users = users.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                return users.Count > 0 ? string.Join(", ", users) + " (uzak oturum)" : NoSession;
            }
            catch (Exception ex)
            {
                return "Okunamadi (" + WmiErrorClassifier.Classify(ex).Text + ")";
            }
        }
    }
}

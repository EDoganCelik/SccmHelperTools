using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;
using System.Text.RegularExpressions;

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

    /// <summary>Dosya / registry kontrolü sonucu: tabloya giden kısa metin + ayrıntı.</summary>
    public sealed class ProbeResult
    {
        public string Text = "";
        public string Detail = "";
    }

    /// <summary>
    /// Uzak dosya kontrolü (SALT OKUR) — RemoteServiceManager'daki "Dosya yolu" karşılığı.
    /// RSM \\host\C$ paylaşımını kullanıyordu; burada SMB / yönetim paylaşımı KULLANILMAZ: WMI CIM_DataFile (yoksa Win32_Directory).
    /// Sonuç RSM ile aynı biçimde: dosya varsa sürüm (sürüm bilgisi yoksa "True"), yoksa "False".
    /// </summary>
    public static class RemoteFileReader
    {
        private static readonly Regex LocalPath = new Regex(@"^[A-Za-z]:\\", RegexOptions.CultureInvariant);

        /// <summary>Yalnız yerel mutlak yol (C:\...) kabul edilir; joker, kontrol karakteri, UNC reddedilir. Hata metni ya da null.</summary>
        public static string Validate(string path)
        {
            string p = (path ?? "").Trim().Replace('/', '\\');
            if (p.Length == 0) return "Dosya yolu boş";
            if (p.Any(ch => ch < ' ') || p.IndexOfAny(new[] { '*', '?', '"', '<', '>', '|' }) >= 0) return "Geçersiz karakter";
            if (!LocalPath.IsMatch(p)) return "Yalnız yerel yol (ör. C:\\Windows\\...) desteklenir";
            if (p.Contains("\\..\\") || p.EndsWith("\\..", StringComparison.Ordinal)) return "'..' içeren yol desteklenmez";
            return null;
        }

        public static ProbeResult Read(string host, string path)
        {
            var r = new ProbeResult();
            string bad = Validate(path);
            if (bad != null) { r.Text = "Hata: " + bad; r.Detail = "Dosya kontrolü: " + bad; return r; }
            string p = path.Trim().Replace('/', '\\');
            if (p.Length > 3) p = p.TrimEnd('\\');
            try
            {
                var sc = WmiConnector.Connect(host, "root\\cimv2");
                var f = WmiConnector.Query(sc, "SELECT Name, Version, FileSize, LastModified FROM CIM_DataFile WHERE Name = '" + Wql.Escape(p) + "'").FirstOrDefault();
                if (f != null)
                {
                    string ver = f.Str("Version");
                    var mod = WmiDate.Parse(f.Prop("LastModified"));
                    long size = WmiExt.ToLong(f.Prop("FileSize")) ?? 0;
                    r.Text = ver.Length > 0 ? ver : "True";
                    r.Detail = "Dosya: " + p + " · VAR" + (ver.Length > 0 ? " · sürüm " + ver : " · sürüm bilgisi yok") + " · " + size.ToString("N0", CultureInfo.InvariantCulture) + " bayt" +
                               (mod.HasValue ? " · değiştirilme " + mod.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "");
                    return r;
                }
                var d = WmiConnector.Query(sc, "SELECT Name FROM Win32_Directory WHERE Name = '" + Wql.Escape(p) + "'").FirstOrDefault();
                if (d != null) { r.Text = "True (klasör)"; r.Detail = "Dosya kontrolü: " + p + " bir KLASÖR olarak var"; return r; }
                r.Text = "False";
                r.Detail = "Dosya kontrolü: " + p + " YOK";
            }
            catch (Exception ex)
            {
                r.Text = "Hata: " + WmiErrorClassifier.Classify(ex).Text;
                r.Detail = "Dosya kontrolü (" + p + "): " + ex.Message;
            }
            return r;
        }
    }

    /// <summary>
    /// Uzak registry değeri (SALT OKUR) — RemoteServiceManager'daki "Registry yolu / Registry value" karşılığı.
    /// RSM uzak registry hizmetini (RemoteRegistry) kullanıyordu; burada WMI StdRegProv (root\default) kullanılır:
    /// ek hizmet gerekmez, yazma metodu çağrılmaz. Desteklenen kökler: HKLM, HKU (RSM ile aynı).
    /// Sonuç: değer metni; anahtar ya da değer yoksa "Bulunamadı".
    /// </summary>
    public static class RemoteRegistryReader
    {
        private const uint HKLM = 0x80000002, HKU = 0x80000003;
        private static readonly Regex Hive = new Regex(@"^(?:(?<lm>HKLM|HKEY_LOCAL_MACHINE)|(?<u>HKU|HKEY_USERS)):?(?:\\|\z)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>Hata metni ya da null.</summary>
        public static string Validate(string regPath, string valueName)
        {
            string p = (regPath ?? "").Trim();
            if (p.Length == 0) return "Registry yolu boş";
            if (p.Any(ch => ch < ' ') || (valueName ?? "").Any(ch => ch < ' ')) return "Geçersiz karakter";
            if (!Hive.IsMatch(p)) return "Yalnız HKLM\\... ya da HKU\\... desteklenir";
            return null;
        }

        public static ProbeResult Read(string host, string regPath, string valueName)
        {
            var r = new ProbeResult();
            string bad = Validate(regPath, valueName);
            if (bad != null) { r.Text = "Hata: " + bad; r.Detail = "Registry kontrolü: " + bad; return r; }
            string p = regPath.Trim();
            var m = Hive.Match(p);
            uint hive = m.Groups["lm"].Success ? HKLM : HKU;
            string sub = p.Substring(m.Length).Trim('\\');
            string name = (valueName ?? "").Trim();
            if (string.Equals(name, "(Default)", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "(Varsayılan)", StringComparison.OrdinalIgnoreCase)) name = "";
            string shown = (m.Groups["lm"].Success ? "HKLM\\" : "HKU\\") + sub + " : " + (name.Length == 0 ? "(Varsayılan)" : name);
            try
            {
                var sc = WmiConnector.Connect(host, "root\\default");
                var en = WmiConnector.InvokeClassMethod(sc, "StdRegProv", "EnumValues", new Dictionary<string, object> { { "hDefKey", hive }, { "sSubKeyName", sub } });
                long rv = en != null ? (WmiExt.ToLong(en.Prop("ReturnValue")) ?? 0) : 0;
                if (rv != 0) { r.Text = "Bulunamadı"; r.Detail = "Registry: " + shown + " · anahtar yok (ReturnValue " + rv + ")"; return r; }
                var names = en.Prop("sNames") as string[];
                var types = en.Prop("Types") as Array;
                int type = 1;   // varsayılan değer listede olmayabilir: metin olarak denenir
                bool listed = false;
                if (names != null)
                    for (int i = 0; i < names.Length; i++)
                        if (string.Equals(names[i] ?? "", name, StringComparison.OrdinalIgnoreCase))
                        {
                            listed = true;
                            name = names[i] ?? "";
                            if (types != null && i < types.Length) type = Convert.ToInt32(types.GetValue(i), CultureInfo.InvariantCulture);
                            break;
                        }
                if (!listed && name.Length > 0) { r.Text = "Bulunamadı"; r.Detail = "Registry: " + shown + " · değer yok"; return r; }

                string method, outName, typeText;
                switch (type)
                {
                    case 2: method = "GetExpandedStringValue"; outName = "sValue"; typeText = "REG_EXPAND_SZ"; break;
                    case 3: method = "GetBinaryValue"; outName = "uValue"; typeText = "REG_BINARY"; break;
                    case 4: method = "GetDWORDValue"; outName = "uValue"; typeText = "REG_DWORD"; break;
                    case 7: method = "GetMultiStringValue"; outName = "sValue"; typeText = "REG_MULTI_SZ"; break;
                    case 11: method = "GetQWORDValue"; outName = "uValue"; typeText = "REG_QWORD"; break;
                    default: method = "GetStringValue"; outName = "sValue"; typeText = "REG_SZ"; break;
                }
                var o = WmiConnector.InvokeClassMethod(sc, "StdRegProv", method, new Dictionary<string, object> { { "hDefKey", hive }, { "sSubKeyName", sub }, { "sValueName", name } });
                long rv2 = o != null ? (WmiExt.ToLong(o.Prop("ReturnValue")) ?? 0) : -1;
                object val = o != null ? o.Prop(outName) : null;
                if (rv2 != 0 || val == null) { r.Text = "Bulunamadı"; r.Detail = "Registry: " + shown + " · okunamadı (" + method + " ReturnValue " + rv2 + ")"; return r; }
                r.Text = Format(val, type);
                r.Detail = "Registry: " + shown + " = " + r.Text + " (" + typeText + ")";
            }
            catch (Exception ex)
            {
                r.Text = "Hata: " + WmiErrorClassifier.Classify(ex).Text;
                r.Detail = "Registry kontrolü (" + shown + "): " + ex.Message;
            }
            return r;
        }

        private static string Format(object val, int type)
        {
            var ss = val as string[];
            if (ss != null) return string.Join(", ", ss);
            var bytes = val as byte[];
            if (bytes != null) return BitConverter.ToString(bytes);
            if (type == 4 || type == 11)
            {
                ulong n = Convert.ToUInt64(val, CultureInfo.InvariantCulture);
                return n.ToString(CultureInfo.InvariantCulture) + " (0x" + n.ToString("X", CultureInfo.InvariantCulture) + ")";
            }
            var arr = val as Array;
            if (arr != null) return string.Join("-", arr.Cast<object>().Select(x => Convert.ToByte(x, CultureInfo.InvariantCulture).ToString("X2", CultureInfo.InvariantCulture)));
            return Convert.ToString(val, CultureInfo.InvariantCulture);
        }
    }
}

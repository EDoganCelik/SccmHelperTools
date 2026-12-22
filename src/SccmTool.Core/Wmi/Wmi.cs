using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace SccmTool.Core
{
    /// <summary>Tüm WMI/DCOM bağlantıları TEK yerden: zaman aşımı, kimlik doğrulama düzeyi, 64-bit sağlayıcı bağlamı.</summary>
    public static class WmiConnector
    {
        /// <summary>İstemci WMI bağlantı / sorgu zaman aşımı (ayarlanabilir).</summary>
        public static TimeSpan Timeout = TimeSpan.FromSeconds(15);

        /// <summary>SMS Provider sorguları (büyük toplu sorgular) için zaman aşımı.</summary>
        public static TimeSpan ProviderTimeout = TimeSpan.FromSeconds(120);

        public static ConnectionOptions CreateOptions(TimeSpan? timeout, bool force64)
        {
            var o = new ConnectionOptions
            {
                Impersonation = ImpersonationLevel.Impersonate,
                // DCOM sertlestirmesi sonrasi dusuk duzeyler reddedilebilir; PacketPrivacy her iki tarafta da guvenli.
                Authentication = AuthenticationLevel.PacketPrivacy,
                EnablePrivileges = true,
                Timeout = timeout ?? Timeout
            };
            if (force64)
            {
                o.Context.Add("__ProviderArchitecture", 64);
                o.Context.Add("__RequiredArchitecture", true);
            }
            return o;
        }

        public static string ScopePath(string host, string ns) { return "\\\\" + host + "\\" + ns; }

        public static ManagementScope Connect(string host, string ns, TimeSpan? timeout = null, bool force64 = false)
        {
            var sc = new ManagementScope(ScopePath(host, ns), CreateOptions(timeout, force64));
            sc.Connect();
            return sc;
        }

        public static List<ManagementObject> Query(ManagementScope scope, string wql, TimeSpan? timeout = null)
        {
            var eo = new EnumerationOptions { Timeout = timeout ?? Timeout, ReturnImmediately = true, Rewindable = false };
            var list = new List<ManagementObject>();
            using (var s = new ManagementObjectSearcher(scope, new ObjectQuery(wql), eo))
            using (var col = s.Get())
            {
                foreach (ManagementBaseObject o in col)
                {
                    var mo = o as ManagementObject;
                    if (mo != null) list.Add(mo);
                }
            }
            return list;
        }

        public static List<ManagementObject> Query(string host, string ns, string wql, TimeSpan? timeout = null)
        {
            return Query(Connect(host, ns, timeout), wql, timeout);
        }

        /// <summary>Statik sınıf metodu (ör. SMS_Client.TriggerSchedule).</summary>
        public static ManagementBaseObject InvokeClassMethod(ManagementScope scope, string className, string method,
            IDictionary<string, object> args, InvokeMethodOptions options = null)
        {
            using (var mc = new ManagementClass(scope, new ManagementPath(className), null))
            {
                ManagementBaseObject inp = null;
                if (args != null)
                {
                    inp = mc.GetMethodParameters(method);
                    foreach (var kv in args) inp[kv.Key] = kv.Value;
                }
                return mc.InvokeMethod(method, inp, options);
            }
        }
    }

    public static class WmiExt
    {
        /// <summary>
        /// Satırları sırayla verir ve işi biten nesneyi hemen bırakır. Sık tekrarlanan okumalarda (redist döngüsü, 60 sn'lik izleme,
        /// otomatik yenileme) WMI nesnelerinin COM kaynakları sonlandırıcıyı bekleyip birikmesin. Nesne döngü dışında SAKLANMAMALI.
        /// </summary>
        public static IEnumerable<ManagementObject> Consume(this List<ManagementObject> rows)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                var o = rows[i];
                rows[i] = null;
                try { yield return o; }
                finally { if (o != null) o.Dispose(); }
            }
        }

        /// <summary>Alan yoksa null (sürüm farklarında sorgu bozulmasın) — Get-WmiProp.</summary>
        public static object Prop(this ManagementBaseObject o, string name)
        {
            if (o == null) return null;
            try { return o[name]; }
            catch (ManagementException) { return null; }
        }

        public static bool HasProp(this ManagementBaseObject o, string name)
        {
            if (o == null) return false;
            foreach (PropertyData p in o.Properties)
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public static string Str(this ManagementBaseObject o, string name) { return ValueText(o.Prop(name), " "); }

        /// <summary>PS "[string]$x" karşılığı: dizi ise ayraçla birleştirir.</summary>
        public static string ValueText(object v, string sep)
        {
            if (v == null) return "";
            var s = v as string;
            if (s != null) return s;
            var arr = v as Array;
            if (arr != null)
            {
                var parts = new List<string>();
                foreach (var x in arr) parts.Add(Convert.ToString(x, CultureInfo.InvariantCulture));
                return string.Join(sep, parts);
            }
            return Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        public static int ToInt(object v)
        {
            if (v == null) return 0;
            try { return Convert.ToInt32(v, CultureInfo.InvariantCulture); } catch { return 0; }
        }

        public static long? ToLong(object v)
        {
            if (v == null) return null;
            try { return Convert.ToInt64(v, CultureInfo.InvariantCulture); } catch { return null; }
        }

        public static uint ToUInt(object v)
        {
            if (v == null) return 0;
            try { return Convert.ToUInt32(v, CultureInfo.InvariantCulture); }
            catch
            {
                try { return unchecked((uint)Convert.ToInt64(v, CultureInfo.InvariantCulture)); } catch { return 0; }
            }
        }

        public static bool ToBool(object v)
        {
            if (v == null) return false;
            try { return Convert.ToBoolean(v, CultureInfo.InvariantCulture); } catch { return false; }
        }

        /// <summary>Sistem dışı tüm alanlar (ad -> metin), detay dökümleri için.</summary>
        public static List<KeyValuePair<string, string>> Dump(this ManagementBaseObject o, IList<string> only = null)
        {
            var res = new List<KeyValuePair<string, string>>();
            if (o == null) return res;
            if (only != null)
            {
                foreach (var n in only) res.Add(new KeyValuePair<string, string>(n, ValueText(o.Prop(n), " | ")));
                return res;
            }
            foreach (PropertyData p in o.Properties)
            {
                if (p.Name.StartsWith("__", StringComparison.Ordinal)) continue;
                res.Add(new KeyValuePair<string, string>(p.Name, ValueText(p.Value, " | ")));
            }
            return res;
        }
    }

    public static class WmiDate
    {
        public static DateTime? Parse(object v)
        {
            var s = v as string;
            if (string.IsNullOrEmpty(s)) return null;
            try { return ManagementDateTimeConverter.ToDateTime(s); } catch { return null; }
        }
    }

    public enum WmiFailKind { Other, NoAgent, Rpc, Access, Identity }

    public sealed class WmiFailure
    {
        public WmiFailKind Kind;
        public string Text = "";
        public Reason Reason;
    }

    public static class WmiErrorClassifier
    {
        private const int RpcUnavailable = unchecked((int)0x800706BA);
        private const int RpcCallFailed = unchecked((int)0x800706BE);
        private const int EAccessDenied = unchecked((int)0x80070005);
        private const int WbemInvalidNamespace = unchecked((int)0x8004100E);
        private const int WrongPrincipal = unchecked((int)0x80090322);

        /// <summary>Get-WmiFailureReason: NoAgent / Rpc / Access / Identity / Other.</summary>
        public static WmiFailure Classify(Exception ex)
        {
            var kind = WmiFailKind.Other;
            bool wbemDenied = false;   // 0x80041003: bağlantı kuruldu, hedef bu ad alanına / işleme izin vermedi
            string first = ex == null ? "" : (ex.Message ?? "");
            for (Exception e = ex; e != null; e = e.InnerException)
            {
                var me = e as ManagementException;
                if (me != null)
                {
                    if (me.ErrorCode == ManagementStatus.InvalidNamespace) { kind = WmiFailKind.NoAgent; break; }
                    if (me.ErrorCode == ManagementStatus.AccessDenied) { kind = WmiFailKind.Access; wbemDenied = true; break; }
                }
                if (e is UnauthorizedAccessException) { kind = WmiFailKind.Access; break; }
                var ce = e as COMException;
                if (ce != null)
                {
                    int hr = ce.ErrorCode;
                    if (hr == RpcUnavailable || hr == RpcCallFailed) { kind = WmiFailKind.Rpc; break; }
                    if (hr == EAccessDenied) { kind = WmiFailKind.Access; break; }
                    if (hr == WbemInvalidNamespace) { kind = WmiFailKind.NoAgent; break; }
                    if (hr == WrongPrincipal) { kind = WmiFailKind.Identity; break; }
                }
            }
            if (kind == WmiFailKind.Other)
            {
                if (Rx(first, "Invalid namespace|0x8004100E")) kind = WmiFailKind.NoAgent;
                else if (Rx(first, "RPC server|0x800706BA|0x800706BE")) kind = WmiFailKind.Rpc;
                else if (Rx(first, "Access is denied|0x80070005")) kind = WmiFailKind.Access;
                else if (Rx(first, "Access denied|0x80041003")) { kind = WmiFailKind.Access; wbemDenied = true; }
                else if (Rx(first, "target principal name is incorrect|0x80090322")) kind = WmiFailKind.Identity;
            }
            var f = new WmiFailure { Kind = kind };
            switch (kind)
            {
                case WmiFailKind.NoAgent: f.Text = "SCCM ajani bulunmuyor (root\\ccm namespace'i yok)."; f.Reason = Reason.NoCcmAgent; break;
                case WmiFailKind.Rpc: f.Text = "RPC sunucusu kullanilamiyor (makine kapali/firewall)."; f.Reason = Reason.RpcUnavailable; break;
                case WmiFailKind.Access:
                    f.Text = wbemDenied
                        ? "Erisim engellendi (WMI 0x80041003): baglanti kuruldu ancak hedef bu ad alanina / isleme izin vermedi. Yerel admin olsaniz da bazi SCCM ad alanlari ve metotlari kisitlidir."
                        : "Erisim engellendi (0x80070005): hedef WMI/DCOM baglantisini reddetti. Hesabin hedefte yerel admin oldugunu, UAC uzak kisitlamasini ve DCOM izinlerini kontrol edin.";
                    f.Reason = Reason.AccessDenied; break;
                case WmiFailKind.Identity: f.Text = "Kerberos hedef adi uyusmuyor (IP baska cihazda olabilir)."; f.Reason = Reason.IpOnOtherDevice; break;
                default: f.Text = first; f.Reason = Reason.OperationError; break;
            }
            return f;
        }

        /// <summary>Test-AccessError: yetki hatası mı? (WMI 0x80041003, Win32 0x80070005, SMS Provider RBAC)</summary>
        public static bool IsAccessError(string text)
        {
            return Rx(text ?? "", "Access denied|Access is denied|Erisim engellendi|0x80041003|0x80070005|AccessDenied");
        }

        private static bool Rx(string s, string p) { return Regex.IsMatch(s ?? "", p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant); }
    }

    /// <summary>Değer listesi (sıra korunur, anahtar büyük/küçük harf duyarsız). Eksik değer "" döner.</summary>
    public sealed class RegValues
    {
        public readonly List<string> Names = new List<string>();
        private readonly Dictionary<string, string> _map = NameMap.Create<string>();

        public string this[string name]
        {
            get { string v; return name != null && _map.TryGetValue(name, out v) ? (v ?? "") : ""; }
            set { if (!_map.ContainsKey(name)) Names.Add(name); _map[name] = value; }
        }

        public bool Contains(string name) { return _map.ContainsKey(name); }

        public override string ToString() { return string.Join("; ", Names.Select(n => n + "=" + _map[n])); }
    }

    /// <summary>root\default:StdRegProv (Remote Registry servisi GEREKMEZ). 64-bit görünüm zorlanır.</summary>
    public sealed class StdRegistry
    {
        public const uint HKLM = 2147483650;
        private readonly ManagementClass _reg;
        private readonly InvokeMethodOptions _opt;

        public StdRegistry(string host, TimeSpan? timeout = null)
        {
            var scope = WmiConnector.Connect(host, "root\\default", timeout, true);
            _reg = new ManagementClass(scope, new ManagementPath("StdRegProv"), null);
            _opt = new InvokeMethodOptions();
            _opt.Timeout = timeout ?? WmiConnector.Timeout;
            _opt.Context.Add("__ProviderArchitecture", 64);
            _opt.Context.Add("__RequiredArchitecture", true);
        }

        private ManagementBaseObject Call(string method, string key, string valueName)
        {
            var inp = _reg.GetMethodParameters(method);
            inp["hDefKey"] = HKLM;
            inp["sSubKeyName"] = key;
            if (valueName != null) inp["sValueName"] = valueName;
            return _reg.InvokeMethod(method, inp, _opt);
        }

        private static bool Ok(ManagementBaseObject o) { return o != null && WmiExt.ToLong(o["ReturnValue"]) == 0; }

        public string GetString(string key, string name)
        {
            var o = Call("GetStringValue", key, name);
            return Ok(o) ? WmiExt.ValueText(o["sValue"], " ") : "";
        }

        public string GetExpandedString(string key, string name)
        {
            var o = Call("GetExpandedStringValue", key, name);
            return Ok(o) ? WmiExt.ValueText(o["sValue"], " ") : "";
        }

        public string GetDwordText(string key, string name)
        {
            var o = Call("GetDWORDValue", key, name);
            return Ok(o) ? WmiExt.ValueText(o["uValue"], " ") : "";
        }

        public string GetQwordText(string key, string name)
        {
            var o = Call("GetQWORDValue", key, name);
            return Ok(o) ? WmiExt.ValueText(o["uValue"], " ") : "";
        }

        public string GetMultiString(string key, string name)
        {
            var o = Call("GetMultiStringValue", key, name);
            return Ok(o) ? WmiExt.ValueText(o["sValue"], " | ") : "";
        }

        public List<string> EnumKeys(string key)
        {
            var o = Call("EnumKey", key, null);
            var res = new List<string>();
            if (!Ok(o)) return res;
            var names = o["sNames"] as string[];
            if (names != null) res.AddRange(names);
            return res;
        }

        /// <summary>Get-RegValues: tip 1/2/4/7/11, diğerleri "(binary)".</summary>
        public RegValues GetAllValues(string key)
        {
            var h = new RegValues();
            var ev = Call("EnumValues", key, null);
            if (!Ok(ev)) return h;
            var names = ev["sNames"] as string[];
            var types = ev["Types"] as Array;
            if (names == null) return h;
            for (int i = 0; i < names.Length; i++)
            {
                string n = names[i];
                int t = types != null && i < types.Length ? WmiExt.ToInt(types.GetValue(i)) : 0;
                string v;
                switch (t)
                {
                    case 1: v = GetString(key, n); break;
                    case 2: v = GetExpandedString(key, n); break;
                    case 4: v = GetDwordText(key, n); break;
                    case 11: v = GetQwordText(key, n); break;
                    case 7: v = GetMultiString(key, n); break;
                    default: v = "(binary)"; break;
                }
                h[n] = v;
            }
            return h;
        }
    }
}

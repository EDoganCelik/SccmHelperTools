using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace SccmTool.Core
{
    /// <summary>Gridde kullanılan sabit metinler (PowerShell sürümüyle birebir; Excel filtreleri uyumlu kalsın).</summary>
    public static class Texts
    {
        public const string Pending = "Bekleniyor..";
        public const string Cancelled = "Iptal edildi";
        public const string NotReceived = "Alinamadi";
        public const string Unreachable = "Ulasilamadi";
        public const string TimedOut = "Zaman asimi";
    }

    /// <summary>Satır / işlem durumu (renk, filtre, tekrar dene).</summary>
    public enum OpState { None, Pending, Ok, Warn, Fail }

    public static class OpStateText
    {
        public static string ToLegacy(OpState s)
        {
            switch (s)
            {
                case OpState.Ok: return "ok";
                case OpState.Warn: return "warn";
                case OpState.Fail: return "fail";
                case OpState.Pending: return "pending";
                default: return "";
            }
        }
    }

    /// <summary>Hata/durum nedeni: hata OLUŞTUĞU yerde sınıflandırılır.</summary>
    public enum Reason
    {
        None, NoSuchHost, DnsError, Offline, IpOnOtherDevice, IdentityUnverified, NoCcmAgent,
        CcmExecMissing, CcmExecNotRunning, RpcUnavailable, AccessDenied, Timeout, Cancelled,
        PolicyMissing, NoSccmRecord, NotDirectMember, OperationError, EmptyOutput
    }

    /// <summary>Reason -> gridde görünen kısa sabit ifade (Get-ShortReason çıktılarıyla aynı).</summary>
    public static class ReasonText
    {
        public static string For(Reason r)
        {
            switch (r)
            {
                case Reason.None: return "";
                case Reason.NoSuchHost: return "No such host is known";
                case Reason.DnsError: return "DNS hatasi";
                case Reason.Offline: return "Cevrimdisi";
                case Reason.IpOnOtherDevice: return "IP baska cihazda";
                case Reason.IdentityUnverified: return "Kimlik dogrulanamadi";
                case Reason.NoCcmAgent: return "SCCM ajani yok";
                case Reason.CcmExecMissing: return "CcmExec servisi yok";
                case Reason.CcmExecNotRunning: return "CcmExec calismiyor";
                case Reason.RpcUnavailable: return "RPC erisilemiyor";
                case Reason.AccessDenied: return "Erisim engellendi";
                case Reason.Timeout: return "Script yanit vermedi";
                case Reason.Cancelled: return "Iptal edildi";
                case Reason.PolicyMissing: return "Politika yok";
                case Reason.NoSccmRecord: return "SCCM kaydi yok";
                case Reason.NotDirectMember: return "Direct uye degil";
                case Reason.EmptyOutput: return "Cikti bos";
                default: return "Islem hatasi";
            }
        }
    }

    public static class NameMap
    {
        public static Dictionary<string, T> Create<T>() { return new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase); }
        public static HashSet<string> Set() { return new HashSet<string>(StringComparer.OrdinalIgnoreCase); }
    }

    public static class HostName
    {
        // Iki scriptte ortak kural (Turkce karakterler dahil). PS -match buyuk/kucuk harf duyarsizdir.
        private static readonly Regex ValidRx = new Regex("^[A-Za-z0-9İıŞşĞğÜüÖöÇç][A-Za-z0-9İıŞşĞğÜüÖöÇç._-]*$",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        private static readonly Regex SplitRx = new Regex(@"[\r\n,;\s]+", RegexOptions.CultureInvariant);

        public static bool IsValid(string name) { return !string.IsNullOrEmpty(name) && ValidRx.IsMatch(name); }

        /// <summary>"pc01.domain.local" -> "pc01"</summary>
        public static string Short(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            int i = name.IndexOf('.');
            return (i >= 0 ? name.Substring(0, i) : name).Trim();
        }

        public static string NetBios15(string name)
        {
            string s = Short(name);
            return s.Length > 15 ? s.Substring(0, 15) : s;
        }

        /// <summary>[\r\n,;\s]+ ile böler, geçerlileri tekilleştirir (sıra korunur).</summary>
        public static List<string> ParseList(string text, out List<string> invalid)
        {
            var valid = new List<string>();
            invalid = new List<string>();
            var seen = NameMap.Set();
            foreach (string n in SplitRx.Split(text ?? ""))
            {
                if (string.IsNullOrEmpty(n)) continue;
                if (IsValid(n)) { if (seen.Add(n)) valid.Add(n); }
                else invalid.Add(n);
            }
            return valid;
        }

        public static List<string> Distinct(IEnumerable<string> names)
        {
            var seen = NameMap.Set();
            var list = new List<string>();
            foreach (var n in names ?? Enumerable.Empty<string>())
                if (!string.IsNullOrEmpty(n) && seen.Add(n)) list.Add(n);
            return list;
        }

        public static string Preview(IList<string> hosts, int max = 12)
        {
            if (hosts == null || hosts.Count == 0) return "";
            string txt = string.Join(", ", hosts.Take(max));
            if (hosts.Count > max) txt += " ... (+" + (hosts.Count - max) + ")";
            return txt;
        }
    }

    public static class Wql
    {
        /// <summary>WQL metin kaçışı: \ -> \\ , ' -> \'</summary>
        public static string Escape(string s) { return (s ?? "").Replace("\\", "\\\\").Replace("'", "\\'"); }

        public static List<List<T>> Chunk<T>(IList<T> items, int size)
        {
            var res = new List<List<T>>();
            if (items == null) return res;
            for (int i = 0; i < items.Count; i += size)
                res.Add(items.Skip(i).Take(size).ToList());
            return res;
        }

        /// <summary>WQL'de IN yok: Name = 'a' OR Name = 'b' ...</summary>
        public static string OrClause(IEnumerable<string> values, string field)
        {
            return string.Join(" OR ", values.Select(v => field + " = '" + Escape(v) + "'"));
        }

        public static string OrClause(IEnumerable<uint> ids, string field)
        {
            return string.Join(" OR ", ids.Select(v => field + " = " + v.ToString(CultureInfo.InvariantCulture)));
        }
    }

    public static class ErrorText
    {
        /// <summary>Get-ErrText: istisna zincirindeki en iç mesaj (dıştaki ile birlikte).</summary>
        public static string Innermost(Exception ex)
        {
            if (ex == null) return "";
            Exception e = ex;
            while (e.InnerException != null) e = e.InnerException;
            if (!string.IsNullOrEmpty(e.Message) && !ReferenceEquals(e, ex)) return ex.Message + " (" + e.Message + ")";
            return ex.Message;
        }

        public static string Clean(string text)
        {
            return Regex.Replace(text ?? "", @"\s+", " ").Trim();
        }
    }

    public static class HexCode
    {
        /// <summary>Format-HexCode: ondalık / negatif / '0x..' kabul eder. 0 veya boş -> ''.</summary>
        public static string Format(object value)
        {
            string s = Convert.ToString(value, CultureInfo.InvariantCulture);
            s = (s ?? "").Trim();
            if (s.Length == 0) return "";
            long n;
            var m = Regex.Match(s, "^0x([0-9a-fA-F]{1,16})$");
            if (m.Success)
            {
                try { n = Convert.ToInt64(m.Groups[1].Value, 16); } catch { return s; }
            }
            else if (!long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) return s;
            if (n == 0) return "";
            return Always(n);
        }

        /// <summary>0x{0:X8} ile value &amp; 0xFFFFFFFF.</summary>
        public static string Always(long value)
        {
            return "0x" + (value & 0xFFFFFFFFL).ToString("X8", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Get-ShortReason / Get-ShortDns / Get-ShortOnline / Get-ShortActionResult — birebir.</summary>
    public static class ShortText
    {
        private static readonly Regex PipeSplit = new Regex(@"\s+\|\s+");
        private static readonly Regex InfoNote = new Regex("^(AD verisi|Sadece ping listesinde|Script exit code)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // SIRA ONEMLI: ilk eslesen kazanir (buyuk/kucuk harf duyarsiz).
        private static readonly string[][] Map =
        {
            new[] { "^Script calisti", "Cikti bos" },
            new[] { "No such host", "No such host is known" },
            new[] { "IP baska cihazda|baska cihazdan geliyor", "IP baska cihazda" },
            new[] { "kimlik dogrulanamadi|kimligi dogrulanamadi|cihaz dogrulanamadi|makine oldugu dogrulanamadi|Kerberos", "Kimlik dogrulanamadi" },
            new[] { "CcmExec servisi yok", "CcmExec servisi yok" },
            new[] { @"SCCM ajani bulunmuyor|root\\ccm|namespace", "SCCM ajani yok" },
            new[] { "CcmExec servisi", "CcmExec calismiyor" },
            new[] { "RPC sunucusu|RPC server", "RPC erisilemiyor" },
            new[] { "Erisim engellendi|Access is denied|Access denied", "Erisim engellendi" },
            new[] { "yanit gelmedi|zaman asimi|timed out|timeout", "Script yanit vermedi" },
            new[] { "Iptal edildi", "Iptal edildi" },
            new[] { "Cevrimdisi|ping basarisiz|DNS cozumlenemedi", "Cevrimdisi" },
        };

        private static readonly Regex[] MapRx = Map.Select(m => new Regex(m[0], RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)).ToArray();

        public static string Reason(string text, params string[] context)
        {
            var parts = PipeSplit.Split(text ?? "").Select(p => p.Trim()).Where(p => p.Length > 0 && !InfoNote.IsMatch(p)).ToList();
            if (parts.Count == 0) return "";
            var all = string.Join(" | ", parts.Concat((context ?? new string[0]).Where(c => !string.IsNullOrEmpty(c))));
            for (int i = 0; i < MapRx.Length; i++)
                if (MapRx[i].IsMatch(all)) return Map[i][1];
            return "Islem hatasi";
        }

        public static string Dns(string value)
        {
            if (string.IsNullOrEmpty(value) || value == Texts.Pending || value == Texts.Cancelled || value == Texts.NotReceived) return value ?? "";
            if (value.IndexOf("No such host", StringComparison.OrdinalIgnoreCase) >= 0) return "No such host is known";
            if (value.StartsWith("DNS hatasi", StringComparison.OrdinalIgnoreCase)) return "DNS hatasi";
            if (value.StartsWith("Islem hatasi", StringComparison.OrdinalIgnoreCase)) return "Islem hatasi";
            return "Cozumlendi";
        }

        public static string Online(string value)
        {
            value = value ?? "";
            if (value.StartsWith("Hayir (IP baska cihazda", StringComparison.OrdinalIgnoreCase)) return "Hayir (IP baska cihazda)";
            if (value.StartsWith("Hayir (ping var", StringComparison.OrdinalIgnoreCase)) return "Hayir (dogrulanamadi)";
            if (value.StartsWith("Hayir", StringComparison.OrdinalIgnoreCase)) return "Hayir";
            return value;
        }

        public static string ActionResult(string result, OpState state)
        {
            string t = ErrorText.Clean(result);
            if (state == OpState.Fail || t.StartsWith("Islem hatasi", StringComparison.OrdinalIgnoreCase) || t == Texts.Cancelled) return Reason(t);
            t = Regex.Replace(t, @"\s*\(cihaz kimligi dogrulanamadi\)", "", RegexOptions.IgnoreCase);
            int i = t.IndexOf(" - ", StringComparison.Ordinal);
            return (i >= 0 ? t.Substring(0, i) : t).Trim();
        }

        public static string JobError(string errorText, bool cancelled)
        {
            if (cancelled) return Texts.Cancelled;
            return "Islem hatasi: " + errorText;
        }
    }

    /// <summary>
    /// Tablo sıralaması için akıllı karşılaştırma:
    ///  1) Çalışma süresi ("33g 4s 12dk") toplam dakikaya çevrilip sayısal karşılaştırılır.
    ///  2) Sayı ise sayısal.
    ///  3) Aksi halde "doğal" sıralama: metin içindeki sayı grupları sayı olarak karşılaştırılır
    ///     (ör. 10.0.0.9 &lt; 10.0.0.10, PC-2 &lt; PC-10).
    /// Değeri olan hücreler, değeri olmayanlardan (boş / Ulasilamadi / Kontrol edilmedi) büyük sayılır;
    /// böylece azalan sıralamada en uzun süre en üstte, değersizler en altta olur.
    /// </summary>
    public static class SmartCompare
    {
        private static readonly Regex Duration = new Regex(@"^\s*(\d+)\s*g\s*(\d+)\s*s\s*(\d+)\s*dk\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static bool TryDurationMinutes(string s, out long minutes)
        {
            minutes = 0;
            var m = Duration.Match(s ?? "");
            if (!m.Success) return false;
            long d, h, mi;
            if (!long.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out d) ||
                !long.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out h) ||
                !long.TryParse(m.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out mi)) return false;
            minutes = d * 1440 + h * 60 + mi;
            return true;
        }

        public static int Compare(string a, string b)
        {
            a = a ?? ""; b = b ?? "";
            long ma, mb;
            bool pa = TryDurationMinutes(a, out ma), pb = TryDurationMinutes(b, out mb);
            if (pa && pb) return ma.CompareTo(mb);
            if (pa != pb) return pa ? 1 : -1;
            double da, db;
            bool na = double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out da);
            bool nb = double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out db);
            if (na && nb) return da.CompareTo(db);
            if (a.Length == 0 || b.Length == 0) return a.Length.CompareTo(b.Length);
            return Natural(a, b);
        }

        /// <summary>Doğal sıralama: rakam grupları sayısal, diğerleri büyük/küçük harf duyarsız.</summary>
        public static int Natural(string a, string b)
        {
            int i = 0, j = 0;
            while (i < a.Length && j < b.Length)
            {
                if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
                {
                    int si = i, sj = j;
                    while (i < a.Length && char.IsDigit(a[i])) i++;
                    while (j < b.Length && char.IsDigit(b[j])) j++;
                    string x = a.Substring(si, i - si).TrimStart('0'), y = b.Substring(sj, j - sj).TrimStart('0');
                    if (x.Length != y.Length) return x.Length.CompareTo(y.Length);
                    int c = string.CompareOrdinal(x, y);
                    if (c != 0) return c;
                }
                else
                {
                    int c = char.ToUpperInvariant(a[i]).CompareTo(char.ToUpperInvariant(b[j]));
                    if (c != 0) return c;
                    i++; j++;
                }
            }
            return (a.Length - i).CompareTo(b.Length - j);
        }
    }

    /// <summary>Basit joker (-like) eşleştirici: * ? [abc]. Büyük/küçük harf duyarsız.</summary>
    public static class Wildcard
    {
        public static Regex ToRegex(string pattern)
        {
            var sb = new System.Text.StringBuilder("^");
            for (int i = 0; i < pattern.Length; i++)
            {
                char c = pattern[i];
                if (c == '*') sb.Append(".*");
                else if (c == '?') sb.Append('.');
                else if (c == '[')
                {
                    int j = pattern.IndexOf(']', i + 1);
                    if (j > i + 1) { sb.Append('[').Append(pattern.Substring(i + 1, j - i - 1).Replace("\\", "\\\\")).Append(']'); i = j; }
                    else sb.Append(Regex.Escape(c.ToString()));
                }
                else sb.Append(Regex.Escape(c.ToString()));
            }
            sb.Append('$');
            return new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
    }
}

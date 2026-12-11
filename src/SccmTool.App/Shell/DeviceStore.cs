using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SccmTool.Core;

namespace SccmTool.App
{
    public sealed class FactValue
    {
        public string Key = "";
        public string Value = "";
        public DateTime At;
        public string Module = "";
    }

    public sealed class TimelineEntry
    {
        public DateTime At { get; set; }
        public string Module { get; set; }
        public string Text { get; set; }
        public string TimeText { get { return At.ToString("dd.MM HH:mm:ss", CultureInfo.InvariantCulture); } }
        public string FirstLine { get { var t = Text ?? ""; int i = t.IndexOf('\n'); return (i >= 0 ? t.Substring(0, i) : t).TrimEnd('\r'); } }
    }

    public sealed class DeviceFacts
    {
        public string Host = "";
        public readonly Dictionary<string, FactValue> Facts = NameMap.Create<FactValue>();
        public readonly List<TimelineEntry> Timeline = new List<TimelineEntry>();
        public readonly Dictionary<string, string> Raw = new Dictionary<string, string>();

        public string Get(string key) { FactValue f; return Facts.TryGetValue(key, out f) ? f.Value : ""; }
        public FactValue GetFact(string key) { FactValue f; return Facts.TryGetValue(key, out f) ? f : null; }
    }

    /// <summary>
    /// "Bilgi ortak, görünüm ayrı": hostname -> cihaz hakkında bilinen her şey (her bilgi kendi zaman damgasıyla)
    /// + tüm ekranlardaki işlemlerin zaman çizelgesi. Yalnız arayüz iş parçacığında kullanılır.
    /// </summary>
    public sealed class DeviceStore
    {
        public static readonly HashSet<string> FactKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "DNS_Durumu", "Online_mi", "AD_Durumu", "AD_LastLogon", "Calisan_Servisler", "Calismayan_Servisler", "CcmExec_Durumu",
            "SCCM_Kayit", "Boundary_Groups", "OS_Build", "OS_Build_Anlik", "Uye_Koleksiyonlar", "TS_Durum", "TS_Adim", "TS_HataKodu", "ResourceId", "IP", "Son_Acilis", "Son_Kapanma", "Calisma_Suresi",
            "Guncelleme_Ozeti", "Yeniden_Baslatma", "Oturum_Acan", "Mavi_Ekran", "Minidump_Sayisi", "Son_Mavi_Ekran"
        };

        private readonly Dictionary<string, DeviceFacts> _map = NameMap.Create<DeviceFacts>();
        public event EventHandler<string> Changed;

        public DeviceFacts Get(string host, bool create = true)
        {
            DeviceFacts f;
            if (_map.TryGetValue(host ?? "", out f)) return f;
            if (!create) return null;
            f = new DeviceFacts { Host = host };
            _map[host] = f;
            return f;
        }

        public void RecordFacts(string host, string module, IDictionary<string, string> values)
        {
            var f = Get(host);
            var now = DateTime.Now;
            foreach (var kv in values)
            {
                if (kv.Value == Texts.Pending || kv.Value == Texts.Cancelled || kv.Value == Texts.NotReceived) continue;
                f.Facts[kv.Key] = new FactValue { Key = kv.Key, Value = kv.Value ?? "", At = now, Module = module };
            }
            Raise(host);
        }

        public void AddTimeline(string host, string module, string text)
        {
            var f = Get(host);
            f.Timeline.Add(new TimelineEntry { At = DateTime.Now, Module = module, Text = text ?? "" });
            if (f.Timeline.Count > 500) f.Timeline.RemoveAt(0);
            Raise(host);
        }

        public void SetRaw(string host, string title, string text)
        {
            var f = Get(host);
            f.Raw[title] = text ?? "";
            AddTimeline(host, "Cihaz Kartı", title + " alındı");
        }

        /// <summary>Dışa aktarmadaki 'Detay' kolonu: bu ekranın satır geçmişi tek satırda.</summary>
        public string DetailText(string host, string module)
        {
            var f = Get(host, false);
            if (f == null) return "";
            var parts = f.Timeline.Where(t => module == null || t.Module == module)
                .Select(t => "[" + t.At.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "] " + t.Text);
            return System.Text.RegularExpressions.Regex.Replace(string.Join(" | ", parts), @"\s*\r?\n\s*", " | ").Trim(' ', '|');
        }

        private void Raise(string host)
        {
            var h = Changed;
            if (h != null) h(this, host);
        }

        public static string Ago(DateTime t)
        {
            var d = DateTime.Now - t;
            if (d.TotalSeconds < 60) return "az önce";
            if (d.TotalMinutes < 60) return (int)d.TotalMinutes + " dk önce";
            if (d.TotalHours < 24) return (int)d.TotalHours + " sa önce";
            return t.ToString("dd.MM HH:mm", CultureInfo.InvariantCulture);
        }
    }
}

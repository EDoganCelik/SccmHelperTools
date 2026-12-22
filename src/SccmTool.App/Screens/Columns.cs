using System.Collections.Generic;
using System.Linq;

namespace SccmTool.App
{
    /// <summary>Kolon anahtarları PS ile aynı (Excel filtreleri / eski raporlar uyumlu); başlıklar ts_tool GridCols.</summary>
    public static class Cols
    {
        private static readonly Dictionary<string, KeyValuePair<string, double>> Defs = new Dictionary<string, KeyValuePair<string, double>>
        {
            { "Hostname", P("Hostname", 140) },
            { "DNS_Durumu", P("DNS_Durumu", 130) },
            { "Online_mi", P("Online_mi", 130) },
            { "IP", P("IP Adresi", 115) },
            { "AD_Durumu", P("AD_Durumu", 90) },
            { "AD_LastLogon", P("AD_LastLogon", 120) },
            { "Calisan_Servisler", P("Calisan_Servisler", 160) },
            { "Calismayan_Servisler", P("Calismayan_Servisler", 170) },
            { "CcmExec_Durumu", P("CcmExec", 95) },
            { "SCCM_Kayit", P("SCCM_Kayit", 290) },
            { "Boundary_Groups", P("Boundary Group(s)", 170) },
            { "OS_Build", P("Operating System Build", 140) },
            { "OS_Build_Anlik", P("OS Build (anlik)", 130) },
            { "Son_Acilis", P("Son Acilis (Last Boot)", 150) },
            { "Son_Kapanma", P("Son Kapanma", 150) },
            { "Calisma_Suresi", P("Calisma Suresi", 105) },
            { "Uye_Koleksiyonlar", P("Uye_Koleksiyonlar", 150) },
            { "TS_Durum", P("TS_Durum", 105) },
            { "TS_Adim", P("TS_Adim", 170) },
            { "TS_HataKodu", P("TS_HataKodu", 100) },
            { "TS_SonGuncelleme", P("TS_SonGuncelleme", 130) },
            { "Son_Islem", P("Son Islem", 170) },
            { "Islem_Sonucu", P("Islem Sonucu", 200) },
            { "Yansima", P("Yansima", 110) },
            { "Hata_Not", P("Hata / Not", 170) },
            { "ResourceId", P("ResourceId", 90) },
            { "Guncelleme_Ozeti", P("Guncelleme Ozeti", 230) },
            { "Bekleyen_Update", P("Bekleyen", 75) },
            { "Hatali_Update", P("Hatali", 65) },
            { "Tamamlanan_Update", P("Tamamlanan", 85) },
            { "Toplam_Update", P("Toplam", 65) },
            { "Yeniden_Baslatma", P("Yeniden Baslatma", 125) },
            { "Oturum_Acan", P("Oturum Acan", 140) },
            { "Mavi_Ekran", P("Mavi Ekran", 85) },
            { "Minidump_Sayisi", P("Minidump", 80) },
            { "Son_Mavi_Ekran", P("Son Minidump", 125) },
            { "Son_Kontrol", P("Son Kontrol", 115) },
            { "Dosya_Kontrol", P("Dosya Kontrol", 150) },
            { "Registry_Degeri", P("Registry Degeri", 170) },
        };

        private static KeyValuePair<string, double> P(string h, double w) { return new KeyValuePair<string, double>(h, w); }

        public static List<ColumnDef> Make(params string[] keys)
        {
            return keys.Select(k =>
            {
                KeyValuePair<string, double> d;
                if (!Defs.TryGetValue(k, out d)) d = P(k, 130);
                return new ColumnDef(k, d.Key, d.Value);
            }).ToList();
        }

        public static readonly string[] CheckBasic = { "DNS_Durumu", "Online_mi", "IP", "AD_Durumu", "AD_LastLogon" };
        public static readonly string[] Services = { "Calisan_Servisler", "Calismayan_Servisler", "CcmExec_Durumu" };
        public static readonly string[] Sccm = { "SCCM_Kayit", "Uye_Koleksiyonlar", "Boundary_Groups", "OS_Build" };
        public static readonly string[] Ts = { "TS_Durum", "TS_Adim", "TS_HataKodu", "TS_SonGuncelleme" };
        public static readonly string[] Action = { "Son_Islem", "Islem_Sonucu" };
        public static readonly string[] Power = { "Son_Acilis", "Son_Kapanma", "Calisma_Suresi" };
        /// <summary>Oturum açan kullanıcı + mavi ekran (Standart / Tam profil).</summary>
        public static readonly string[] Probe = { "Dosya_Kontrol", "Registry_Degeri" };
        public static readonly string[] HostInfo = { "Oturum_Acan", "Mavi_Ekran", "Minidump_Sayisi", "Son_Mavi_Ekran" };
    }
}

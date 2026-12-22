using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SccmTool.Core
{
    /// <summary>Update Parser şeması (21 kolon) + eski 19 kolonluk çıktı + kontrol kolonları.</summary>
    public static class ParserSchema
    {
        public static readonly string[] DefaultColumns =
            "Hostname;UpdateName;EvalState;PercentComplete;ErrorCode;LastShutdownTime;IsBlueScreen;CBS_NTSTATUS_FROM_WIN32;CBS_STATUS_SXS_FILE_HASH_MISMATCH;UD_CERTIFICATE_ERROR_0x80010002;UD_DOWNLOAD_ERROR_0x80d02002;BuildVersion;SistemDrive_FreeGB;SistemDrive_FreePercent;Wuauserv_Durum;BITS_Durum;CryptSvc_Durum;TrustedInstaller_Durum;SoftwareDistribution_BoyutMB;DISM_CheckHealth;DTS_DP_IndirmeHatalari"
            .Split(';');

        public static readonly string[] DefaultLegacyRemoved = { "SoftwareDistribution_BoyutMB", "DTS_DP_IndirmeHatalari" };

        public static readonly string[] CheckColumns = { "DNS_Durumu", "Online_mi", "IP", "AD_Durumu", "AD_LastLogon", "Calisan_Servisler", "Calismayan_Servisler", "CcmExec_Durumu", "SCCM_Kayit" };
        public static readonly string[] SccmColumns = { "Boundary_Groups", "OS_Build" };
        public const string KolonUyumu = "KolonUyumu";
        public const string SourceHost = "SourceHost";
    }

    public sealed class ParsedLine
    {
        public string[] Values;
        public string KolonUyumu = "";
        public string Hostname { get { return Values.Length > 0 ? Values[0] : ""; } }
    }

    /// <summary>
    /// Ayrıştırma kuralları birebir: '@' ve satır sonları kayıt ayırıcı, ';' kolon ayırıcı, 'Hostname;' başlık satırı atlanır,
    /// eski 19 kolonluk çıktı KOLON ADIYLA yerleştirilir, fazla kolonlar son kolona eklenir, ';' içermeyen satır
    /// "Ayristirilamadi" olarak korunur.
    /// </summary>
    public sealed class UpdateOutputParser
    {
        private static readonly Regex LineSplit = new Regex(@"@|\r\n|\n|\r");
        private static readonly Regex HeaderRx = new Regex(@"^Hostname\s*;", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public string[] Columns { get; private set; }
        public string[] LegacyColumns { get; private set; }

        public UpdateOutputParser(IList<string> columns = null, IList<string> legacyRemoved = null)
        {
            Columns = (columns != null && columns.Count > 0 ? columns : ParserSchema.DefaultColumns).ToArray();
            var rem = legacyRemoved ?? ParserSchema.DefaultLegacyRemoved;
            LegacyColumns = Columns.Where(c => !rem.Contains(c)).ToArray();
        }

        public List<ParsedLine> Parse(string sourceHost, string text)
        {
            int expected = Columns.Length;
            int legacyN = LegacyColumns.Length;
            var res = new List<ParsedLine>();
            foreach (var raw in LineSplit.Split(text ?? ""))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (HeaderRx.IsMatch(line)) continue;   // script kendi basligini basmissa atla
                var parts = line.Split(';');
                var pl = new ParsedLine { Values = new string[expected] };
                for (int i = 0; i < expected; i++) pl.Values[i] = "";
                if (parts.Length < 2)
                {
                    pl.Values[0] = sourceHost;
                    if (expected > 1) pl.Values[1] = line;
                    pl.KolonUyumu = "Ayristirilamadi";
                }
                else if (parts.Length == legacyN && legacyN != expected)
                {
                    for (int i = 0; i < legacyN; i++)
                    {
                        int ci = Array.IndexOf(Columns, LegacyColumns[i]);
                        if (ci >= 0) pl.Values[ci] = parts[i].Trim();
                    }
                    pl.KolonUyumu = "OK (" + legacyN + " kolon)";
                }
                else
                {
                    for (int i = 0; i < expected; i++) pl.Values[i] = i < parts.Length ? parts[i].Trim() : "";
                    if (parts.Length > expected) pl.Values[expected - 1] = string.Join(";", parts.Skip(expected - 1));
                    pl.KolonUyumu = parts.Length == expected ? "OK" : "Beklenen " + expected + ", gelen " + parts.Length;
                }
                res.Add(pl);
            }
            return res;
        }
    }
}

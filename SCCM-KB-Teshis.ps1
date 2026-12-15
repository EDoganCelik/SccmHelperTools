<#
    SCCM Software Update Teşhis Scripti
    ----------------------------------------------------------------------
    Kullanım (yönetici olarak açılmış PowerShell'de):
        powershell -ExecutionPolicy Bypass -File .\SCCM-KB-Teshis.ps1 -KB 5143579

    - Sadece OKUR. Makinede hiçbir ayarı, servisi, dosyayı değiştirmez.
    - Dosya kaydetmez. Tek çıktısı 16 haneli bir sayıdır.
    - İnternete çıkmaz. Tek ağ bağlantısı F07'dedir: registry'de tanımlı
      kendi WSUS/SUP sunucunuzun portuna 3 saniyelik TCP testi.

    Çıktı: 16 haneli sayı. 1. hane = F01, 2. hane = F02 ... 16. hane = F16
        0 = OK
        1 = BILGI
        2 = UYARI
        3 = HATA
        9 = kontrol çalışmadı
#>

param(
    [string]$KB = '5143579'
)

$ErrorActionPreference = 'SilentlyContinue'   # ekrana hata basmasın, sadece sayı çıksın
$ProgressPreference    = 'SilentlyContinue'

$KB        = $KB -replace '(?i)^KB', ''      # "KB5143579" yazılsa da olur
$LogDir    = "$env:windir\CCM\Logs"
$Bayraklar = New-Object System.Collections.ArrayList


# ======================================================================
#  YARDIMCI FONKSİYONLAR
# ======================================================================

# Bir kontrol sonucunu listeye ekler
function Bayrak($No, $Durum, $Baslik, $Detay) {
    [void]$Bayraklar.Add([pscustomobject]@{
        No = $No; Durum = $Durum; Baslik = $Baslik; Detay = @($Detay)
    })
}

# CCM logunun son N satırını okur (log yoksa boş döner)
function LogOku($Ad, $Son = 3000) {
    $yol = Join-Path $LogDir $Ad
    if (Test-Path $yol) { return @(Get-Content $yol -Tail $Son -ErrorAction SilentlyContinue) }
    return @()
}

# WMI tarih formatını normal tarihe çevirir
function WmiTarih($t) {
    try { return [Management.ManagementDateTimeConverter]::ToDateTime($t) } catch { return $null }
}

# GUID'leri karşılaştırılabilir hale getirir (küçük harf, süslü parantezsiz)
function NormGuid($g) {
    return ("$g").Trim('{', '}', ' ').ToLower()
}


# ======================================================================
#  VERİ TOPLAMA (bir kere okunur, kontrollerde kullanılır)
# ======================================================================

$wuKey = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate'
$wu    = Get-ItemProperty $wuKey -ErrorAction SilentlyContinue
$au    = Get-ItemProperty "$wuKey\AU" -ErrorAction SilentlyContinue

$src = $null
try {
    $src = Get-WmiObject -Namespace root\ccm\SoftwareUpdates\WUAHandler -Class CCM_UpdateSource -ErrorAction Stop |
           Select-Object -First 1
} catch { }

$tum = @()
try {
    $tum = @(Get-WmiObject -Namespace root\ccm\SoftwareUpdates\UpdatesStore -Class CCM_UpdateStatus -ErrorAction Stop)
} catch { }

$asg = @()
try {
    $asg = @(Get-WmiObject -Namespace root\ccm\Policy\Machine\ActualConfig -Class CCM_UpdateCIAssignment -ErrorAction Stop)
} catch { }

$wua     = @(LogOku 'WUAHandler.log')
$kayit   = @($tum   | Where-Object { $_.Article -eq $KB })
$missing = @($kayit | Where-Object { $_.Status -eq 'Missing' })
$osSurum = $null
$bulunan = @()


# ======================================================================
#  KONTROLLER
# ======================================================================

# ---------- F01: Yönetici yetkisi ----------
$t = 'Yönetici yetkisi'
try {
    $kimlik = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
    if ($kimlik.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        Bayrak 'F01' 'OK' $t 'Yönetici olarak çalışıyor'
    } else {
        Bayrak 'F01' 'HATA' $t 'Yönetici olarak çalıştırın, yoksa diğer sonuçlar yanıltıcı olur'
    }
} catch { Bayrak 'F01' 'CALISMADI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


# ---------- F02: SCCM client servisi ve sürümü ----------
$t = 'SCCM client servisi'
try {
    $svc = Get-Service CcmExec -ErrorAction SilentlyContinue
    if (-not $svc) {
        Bayrak 'F02' 'HATA' $t 'CcmExec servisi yok, SCCM client kurulu değil'
    } elseif ($svc.Status -ne 'Running') {
        Bayrak 'F02' 'HATA' $t "CcmExec servisi çalışmıyor. Durum: $($svc.Status)"
    } else {
        Bayrak 'F02' 'OK' $t 'CcmExec çalışıyor'
    }
} catch { Bayrak 'F02' 'CALISMADI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


# ---------- F03: WMI ve CCM namespace'leri ----------
$t = 'WMI / CCM namespace'
try {
    $nsListe = 'root\ccm',
               'root\ccm\SoftwareUpdates\UpdatesStore',
               'root\ccm\ClientSDK',
               'root\ccm\Policy\Machine\ActualConfig',
               'root\ccm\scanagent'
    $bozuk = @()
    foreach ($ns in $nsListe) {
        try   { $null = Get-WmiObject -Namespace $ns -List -ErrorAction Stop | Select-Object -First 1 }
        catch { $bozuk += $ns }
    }
    $null   = & winmgmt /verifyrepository 2>&1
    $wmiKod = $LASTEXITCODE

    if ($bozuk.Count -gt 0) { Bayrak 'F03' 'HATA'  $t "Erişilemeyen namespace: $($bozuk -join ', ')" }
    elseif ($wmiKod -ne 0)  { Bayrak 'F03' 'UYARI' $t 'WMI deposu tutarsız görünüyor' }
    else                    { Bayrak 'F03' 'OK'    $t 'WMI sağlam' }
} catch { Bayrak 'F03' 'CALISMADI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


# ---------- F04: İşletim sistemi sürümü ----------
$t = 'İşletim sistemi'
try {
    $cv      = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    $osSurum = $cv.DisplayVersion
    Bayrak 'F04' 'BILGI' $t "$osSurum - Build $($cv.CurrentBuild).$($cv.UBR)"
} catch { Bayrak 'F04' 'CALISMADI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


# ---------- F05: Windows Update servisleri ----------
$t = 'Windows Update servisleri'
try {
    $durum = 'OK'
    foreach ($s in 'wuauserv', 'BITS', 'CryptSvc') {
        $o = Get-Service $s -ErrorAction SilentlyContinue
        if (-not $o -or $o.StartType -eq 'Disabled') { $durum = 'HATA' }
    }
    Bayrak 'F05' $durum $t 'Disabled veya eksik servis kontrolü'
} catch { Bayrak 'F05' 'CALISMADI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


# ---------- F06: WSUS ayarı (registry) ----------
$t = 'WSUS ayarı (registry)'
try {
    if (-not $wu.WUServer) {
        Bayrak 'F06' 'HATA' $t "WUServer tanımlı değil"
    } elseif ($au.UseWUServer -ne 1) {
        Bayrak 'F06' 'HATA' $t "UseWUServer 1 değil"
    } elseif ($src.ContentLocation -and ($wu.WUServer.TrimEnd('/') -ne $src.ContentLocation.TrimEnd('/'))) {
        Bayrak 'F06' 'UYARI' $t "Registry'deki WSUS ile SCCM'in SUP adresi farklı (GPO çakışması veya kısa ad / FQDN farkı)"
    } else {
        Bayrak 'F06' 'OK' $t 'WSUS ayarı doğru'
    }
} catch { Bayrak 'F06' 'CALISMADI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


# ---------- F07: WSUS sunucusuna port erişimi (sadece iç ağ) ----------
$t = 'WSUS sunucusuna erişim'
try {
    if (-not $wu.WUServer) {
        Bayrak 'F07' 'UYARI' $t 'WUServer tanımlı olmadığı için test edilemedi'
    } else {
        $u     = [uri]$wu.WUServer
        $tcp   = New-Object System.Net.Sockets.TcpClient
        $ac    = $tcp.BeginConnect($u.Host, $u.Port, $null, $null)
        $bagli = $ac.AsyncWaitHandle.WaitOne(3000) -and $tcp.Connected
        $tcp.Close()
        if ($bagli) { Bayrak 'F07' 'OK'   $t 'Porta bağlanıldı' }
        else        { Bayrak 'F07' 'HATA' $t 'Porta 3 saniyede bağlanılamadı' }
    }
} catch { Bayrak 'F07' 'CALISMADI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


# ---------- F08: Dual scan / Windows Update for Business policy'leri ----------
$t = 'Dual scan / WUfB policy'
try {
    $risk = $false
    if ($wu.DeferQualityUpdates -eq 1 -or $wu.DeferFeatureUpdates -eq 1) { $risk = $true }
    $q = $wu.SetPolicyDrivenUpdateSourceForQualityUpdates
    if ($null -ne $q -and $q -eq 0) { $risk = $true }
    if ($risk) { Bayrak 'F08' 'UYARI' $t 'Erteleme policy si veya kalite güncellemeleri Windows Update kaynaklı' }
    else       { Bayrak 'F08' 'OK'    $t 'Risk yok' }
} catch { Bayrak 'F08' 'CALISMADI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


# ---------- F09: Son başarılı scan ----------
$t = 'Son başarılı scan'
$sonBasari = -1
$sonHata   = -1
try {
    for ($i = 0; $i -lt $wua.Count; $i++) {
        if ($wua[$i] -match 'Successfully completed scan') { $sonBasari = $i }
        if ($wua[$i] -match 'type="3"')                    { $sonHata   = $i }
    }
    $scanZaman = $tum | ForEach-Object { WmiTarih $_.ScanTime } | Where-Object { $_ } |
                 Sort-Object | Select-Object -Last 1

    if ($sonBasari -lt 0) {
        Bayrak 'F09' 'UYARI' $t 'WUAHandler.log içinde başarılı scan satırı yok'
    } elseif ($scanZaman -and $scanZaman -lt (Get-Date).AddDays(-7)) {
        Bayrak 'F09' 'UYARI' $t 'Son scan 7 günden eski'
    } else {
        Bayrak 'F09' 'OK' $t 'Yakın zamanda başarılı scan var'
    }
} catch { Bayrak 'F09' 'CALISMADI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


# ---------- F10: WUAHandler.log hataları / GPO çakışması ----------
$t = 'Scan hataları / GPO çakışması'
try {
    $gpo     = $wua | Where-Object { $_ -match 'overwritten by a higher authority' } | Select-Object -Last 1
    $hatalar = @($wua | Where-Object { $_ -match 'type="3"' })

    if ($gpo)                          { Bayrak 'F10' 'HATA'  $t 'GPO çakışması' }
    elseif ($sonHata -gt $sonBasari)   { Bayrak 'F10' 'HATA'  $t 'Son scan hatayla bitmiş' }
    elseif ($hatalar.Count -gt 0)      { Bayrak 'F10' 'UYARI' $t 'Eski hatalar var' }
    else                               { Bayrak 'F10' 'OK'    $t 'Hata yok' }
} catch { Bayrak 'F10' 'CALISMADI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


# ---------- F11: KB scan sonucunda görünüyor mu (UpdatesStore) ----------
$t = "KB$KB scan sonucu (UpdatesStore)"
try {
    if ($kayit.Count -eq 0) {
        Bayrak 'F11' 'HATA' $t "UpdatesStore'da KB hiç yok"
    } elseif ($missing.Count -eq 0) {
        Bayrak 'F11' 'BILGI' $t 'Missing yok, makinede kurulu görünüyor'
    } else {
        $uyumsuz = @($missing | Where-Object { $osSurum -and $_.Title -notmatch [regex]::Escape($osSurum) })
        if ($uyumsuz.Count -gt 0) { Bayrak 'F11' 'UYARI' $t 'Missing sürüm makinenin sürümüyle uyuşmuyor' }
        else                      { Bayrak 'F11' 'OK'    $t 'Algılandı (Missing)' }
    }
} catch { Bayrak 'F11' 'CALISMADI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


# ---------- F12: Update kaynağı tutarlılığı (eski SUP kayıtları, tekrarlar) ----------
$t = 'Update kaynağı tutarlılığı'
try {
    $kaynaklar = @($tum | ForEach-Object { NormGuid $_.SourceUniqueId } | Where-Object { $_ } | Sort-Object -Unique)
    $aktif     = NormGuid $src.UniqueId
    $tekrar    = @($kayit | Group-Object UniqueId | Where-Object { $_.Count -gt 1 })

    $eskiKb = @()
    if ($aktif -and ($kaynaklar -contains $aktif)) {
        $eskiKb = @($missing | Where-Object { (NormGuid $_.SourceUniqueId) -ne $aktif })
    }

    if ($eskiKb.Count -gt 0)        { Bayrak 'F12' 'UYARI' $t 'Missing kayıt eski bir update kaynağından' }
    elseif ($kaynaklar.Count -gt 1) { Bayrak 'F12' 'UYARI' $t 'Birden fazla update kaynağı var' }
    elseif ($tekrar.Count -gt 0)    { Bayrak 'F12' 'BILGI' $t 'Aynı update birden fazla kayıtla duruyor' }
    else                            { Bayrak 'F12' 'OK'    $t 'Tutarlı' }
} catch { Bayrak 'F12' 'CALISMADI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


# ---------- F13: Deployment policy'leri client'a gelmiş mi ----------
$t = 'Deployment policy'
try {
    $cfg = Get-WmiObject -Namespace root\ccm\Policy\Machine\ActualConfig -Class CCM_SoftwareUpdatesClientConfig -ErrorAction SilentlyContinue |
           Select-Object -First 1

    if ($cfg -and -not $cfg.ComponentEnabled) { Bayrak 'F13' 'HATA' $t 'Client Settings içinde Software Updates kapalı' }
    elseif ($asg.Count -eq 0)                 { Bayrak 'F13' 'HATA' $t 'Hiç update deployment ı gelmemiş' }
    else                                      { Bayrak 'F13' 'OK'   $t 'Deployment policy var' }
} catch { Bayrak 'F13' 'CALISMADI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


# ---------- F14: Missing update bir deployment'ın içinde mi ----------
$t = "Missing KB deployment içinde mi"
try {
    foreach ($m in $missing) {
        $id = NormGuid $m.UniqueId
        if (-not $id) { continue }
        $hit = @($asg | Where-Object { (($_.AssignedCIs -join ' ').ToLower()).Contains($id) })
        if ($hit.Count -gt 0) { $bulunan += $id }
    }

    if ($missing.Count -eq 0)                    { Bayrak 'F14' 'BILGI' $t 'Missing yok, atlandı' }
    elseif ($bulunan.Count -eq 0)                { Bayrak 'F14' 'HATA'  $t 'Missing update hiçbir deployment ta yok' }
    elseif ($bulunan.Count -lt $missing.Count)   { Bayrak 'F14' 'UYARI' $t 'Bir kısmı deployment ta, bir kısmı değil' }
    else                                         { Bayrak 'F14' 'OK'    $t 'Deployment içinde' }
} catch { Bayrak 'F14' 'CALISMADI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


# ---------- F15: Software Center (ClientSDK) durumu ----------
$t = 'Software Center durumu'
try {
    $sdk = @(Get-WmiObject -Namespace root\ccm\ClientSDK -Class CCM_SoftwareUpdate -ErrorAction Stop |
             Where-Object { $_.ArticleID -eq $KB })

    if ($sdk.Count -eq 0) {
        if ($missing.Count -eq 0) { Bayrak 'F15' 'BILGI' $t 'Missing değil, Software Center da yok' }
        else                      { Bayrak 'F15' 'HATA'  $t 'Missing ama Software Center a düşmemiş' }
    } else {
        $states = @($sdk | ForEach-Object { [int]$_.EvaluationState })
        if ($states -contains 13) {
            Bayrak 'F15' 'HATA' $t 'Kurulum hata vermiş'
        } elseif ($states | Where-Object { $_ -in 14, 15, 16, 17, 18, 19, 21 }) {
            Bayrak 'F15' 'UYARI' $t 'Bekliyor (maintenance window, oturum veya tekrar deneme)'
        } else {
            Bayrak 'F15' 'OK' $t 'Software Center da görünüyor'
        }
    }
} catch { Bayrak 'F15' 'CALISMADI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


# ---------- F16: CI / deployment loglarındaki hatalar ----------
$t = 'CI / deployment logları'
try {
    $toplam   = 0
    $guidHata = $false
    $idler    = @($missing | ForEach-Object { NormGuid $_.UniqueId } | Where-Object { $_ })

    foreach ($log in 'CIDownloader.log', 'CIAgent.log', 'CIStore.log', 'UpdatesDeployment.log', 'ScanAgent.log') {
        $h = @(LogOku $log 2000 | Where-Object { $_ -match 'type="3"' })
        $toplam += $h.Count
        $metin   = ($h -join ' ').ToLower()
        foreach ($id in $idler) { if ($metin.Contains($id)) { $guidHata = $true } }
    }

    if ($guidHata)         { Bayrak 'F16' 'HATA'  $t 'KB nin GUID i hata satırında geçiyor' }
    elseif ($toplam -gt 0) { Bayrak 'F16' 'UYARI' $t 'Loglarda hata var (eski olabilir)' }
    else                   { Bayrak 'F16' 'OK'    $t 'Hata yok' }
} catch { Bayrak 'F16' 'CALISMADI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


# ======================================================================
#  ÇIKTI: tek satır, 16 haneli sayı
#  1. hane = F01 ... 16. hane = F16
#  0 = OK   1 = BILGI   2 = UYARI   3 = HATA   9 = kontrol çalışmadı
# ======================================================================

$hane = @{ OK = '0'; BILGI = '1'; UYARI = '2'; HATA = '3'; CALISMADI = '9' }
$kod  = ''
foreach ($n in 1..16) {
    $f = $Bayraklar | Where-Object { $_.No -eq ('F{0:D2}' -f $n) } | Select-Object -First 1
    if ($f) { $kod += $hane[$f.Durum] } else { $kod += '9' }
}
Write-Output $kod

<#
    SCCM Software Update Teşhis Scripti
    ----------------------------------------------------------------------
    Kullanım (yönetici olarak açılmış PowerShell'de):
        powershell -ExecutionPolicy Bypass -File .\SCCM-KB-Teshis.ps1 -KB 5143579

    - Sadece OKUR. Makinede hiçbir ayarı, servisi, dosyayı değiştirmez.
    - İnternete çıkmaz. Tek ağ bağlantısı F07'dedir: registry'de tanımlı
      kendi WSUS/SUP sunucunuzun portuna 3 saniyelik TCP testi.
    - Rapor, scriptin bulunduğu klasöre .txt olarak kaydedilir.

    Durumlar:
        OK    = sorun yok
        UYARI = bakılması iyi olur
        HATA  = sorun büyük ihtimalle burada
        BILGI = sadece bilgi
#>

param(
    [string]$KB = '5143579'
)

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

# CMTrace formatındaki satırı "tarih saat | mesaj" şekline çevirir
function LogMesaj($Satir) {
    if ($Satir -match '<!\[LOG\[(.*?)\]LOG\]!><time="([\d:]+)[^"]*" date="([\d-]+)"') {
        $m = $Matches[1]
        if ($m.Length -gt 250) { $m = $m.Substring(0, 250) + '...' }
        return "$($Matches[3]) $($Matches[2]) | $m"
    }
    return $Satir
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
} catch { Bayrak 'F01' 'UYARI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


# ---------- F02: SCCM client servisi ve sürümü ----------
$t = 'SCCM client servisi'
try {
    $svc = Get-Service CcmExec -ErrorAction SilentlyContinue
    $cli = Get-WmiObject -Namespace root\ccm -Class SMS_Client -ErrorAction SilentlyContinue
    if (-not $svc) {
        Bayrak 'F02' 'HATA' $t 'CcmExec servisi yok, SCCM client kurulu değil'
    } elseif ($svc.Status -ne 'Running') {
        Bayrak 'F02' 'HATA' $t "CcmExec servisi çalışmıyor. Durum: $($svc.Status)"
    } else {
        Bayrak 'F02' 'OK' $t "CcmExec çalışıyor. Client sürümü: $($cli.ClientVersion)"
    }
} catch { Bayrak 'F02' 'UYARI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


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
    $wmiCikti = (& winmgmt /verifyrepository 2>&1) -join ' '
    $wmiKod   = $LASTEXITCODE
    $detay    = @("winmgmt /verifyrepository: $wmiCikti (çıkış kodu: $wmiKod)")

    if ($bozuk.Count -gt 0) {
        Bayrak 'F03' 'HATA' $t (@("Erişilemeyen namespace: $($bozuk -join ', ')") + $detay)
    } elseif ($wmiKod -ne 0) {
        Bayrak 'F03' 'UYARI' $t (@('WMI deposu tutarsız görünüyor') + $detay)
    } else {
        Bayrak 'F03' 'OK' $t $detay
    }
} catch { Bayrak 'F03' 'UYARI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


# ---------- F04: İşletim sistemi sürümü ----------
$t = 'İşletim sistemi'
try {
    $os      = Get-WmiObject Win32_OperatingSystem
    $cv      = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    $osSurum = $cv.DisplayVersion
    Bayrak 'F04' 'BILGI' $t "$($os.Caption) $osSurum - Build $($cv.CurrentBuild).$($cv.UBR)"
} catch { Bayrak 'F04' 'UYARI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


# ---------- F05: Windows Update servisleri ----------
$t = 'Windows Update servisleri'
try {
    $durum = 'OK'
    $detay = @()
    foreach ($s in 'wuauserv', 'BITS', 'CryptSvc') {
        $o = Get-Service $s -ErrorAction SilentlyContinue
        if (-not $o) { $durum = 'HATA'; $detay += "$s bulunamadı"; continue }
        $detay += "$s : $($o.Status), başlangıç türü: $($o.StartType)"
        if ($o.StartType -eq 'Disabled') { $durum = 'HATA' }
    }
    if ($durum -eq 'HATA') { $detay = @('Devre dışı (Disabled) servis var, scan/kurulum çalışamaz') + $detay }
    Bayrak 'F05' $durum $t $detay
} catch { Bayrak 'F05' 'UYARI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


# ---------- F06: WSUS ayarı (registry) ----------
$t = 'WSUS ayarı (registry)'
try {
    $detay = @("WUServer        : $($wu.WUServer)",
               "WUStatusServer  : $($wu.WUStatusServer)",
               "UseWUServer     : $($au.UseWUServer)",
               "SCCM'in SUP'u   : $($src.ContentLocation)")

    if (-not $wu.WUServer) {
        Bayrak 'F06' 'HATA' $t (@("WUServer tanımlı değil, client hangi WSUS'a bakacağını bilmiyor") + $detay)
    } elseif ($au.UseWUServer -ne 1) {
        Bayrak 'F06' 'HATA' $t (@("UseWUServer 1 değil, client WSUS kullanmıyor") + $detay)
    } elseif ($src.ContentLocation -and ($wu.WUServer.TrimEnd('/') -ne $src.ContentLocation.TrimEnd('/'))) {
        Bayrak 'F06' 'UYARI' $t (@("Registry'deki WSUS ile SCCM'in SUP adresi farklı. GPO çakışması olabilir (veya sadece kısa ad / FQDN farkı)") + $detay)
    } else {
        Bayrak 'F06' 'OK' $t $detay
    }
} catch { Bayrak 'F06' 'UYARI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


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
        if ($bagli) {
            Bayrak 'F07' 'OK' $t "$($u.Host):$($u.Port) portuna bağlanıldı"
        } else {
            Bayrak 'F07' 'HATA' $t "$($u.Host):$($u.Port) portuna 3 saniyede bağlanılamadı (firewall / DNS / WSUS kapalı olabilir)"
        }
    }
} catch { Bayrak 'F07' 'UYARI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


# ---------- F08: Dual scan / Windows Update for Business policy'leri ----------
$t = 'Dual scan / WUfB policy'
try {
    $risk = @()
    foreach ($ad in 'DeferQualityUpdates', 'DeferFeatureUpdates') {
        if ($wu.$ad -eq 1) { $risk += "$ad = 1 (erteleme policy'si: client WSUS yerine Windows Update'e bakabilir)" }
    }
    $q = $wu.SetPolicyDrivenUpdateSourceForQualityUpdates
    if ($null -ne $q -and $q -eq 0) {
        $risk += "SetPolicyDrivenUpdateSourceForQualityUpdates = 0 (kalite güncellemeleri WSUS yerine Windows Update'ten aranır)"
    }
    $detay = @("SetPolicyDrivenUpdateSourceForQualityUpdates : $q",
               "UseUpdateClassPolicySource (AU)              : $($au.UseUpdateClassPolicySource)")
    if ($risk.Count -gt 0) { Bayrak 'F08' 'UYARI' $t ($risk + $detay) }
    else                   { Bayrak 'F08' 'OK'    $t $detay }
} catch { Bayrak 'F08' 'UYARI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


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

    $detay = @()
    if ($sonBasari -ge 0) { $detay += "WUAHandler.log: $(LogMesaj $wua[$sonBasari])" }
    if ($scanZaman)       { $detay += "UpdatesStore son scan zamanı: $scanZaman" }

    if ($sonBasari -lt 0) {
        Bayrak 'F09' 'UYARI' $t (@('WUAHandler.log içinde başarılı scan satırı bulunamadı (log dönmüş olabilir)') + $detay)
    } elseif ($scanZaman -and $scanZaman -lt (Get-Date).AddDays(-7)) {
        Bayrak 'F09' 'UYARI' $t (@('Son scan 7 günden eski') + $detay)
    } else {
        Bayrak 'F09' 'OK' $t $detay
    }
} catch { Bayrak 'F09' 'UYARI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


# ---------- F10: WUAHandler.log hataları / GPO çakışması ----------
$t = 'Scan hataları / GPO çakışması'
try {
    $gpo     = $wua | Where-Object { $_ -match 'overwritten by a higher authority' } | Select-Object -Last 1
    $hatalar = @($wua | Where-Object { $_ -match 'type="3"' } | Select-Object -Last 3 | ForEach-Object { LogMesaj $_ })

    if ($gpo) {
        Bayrak 'F10' 'HATA' $t (@("GPO çakışması: $(LogMesaj $gpo)") + $hatalar)
    } elseif ($sonHata -gt $sonBasari) {
        Bayrak 'F10' 'HATA' $t (@('Son scan hatayla bitmiş. Son hatalar:') + $hatalar)
    } elseif ($hatalar.Count -gt 0) {
        Bayrak 'F10' 'UYARI' $t (@('Eski hatalar var, son başarılı scan sonrası yeni hata yok:') + $hatalar)
    } else {
        Bayrak 'F10' 'OK' $t 'WUAHandler.log içinde hata yok'
    }
} catch { Bayrak 'F10' 'UYARI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


# ---------- F11: KB scan sonucunda görünüyor mu (UpdatesStore) ----------
$t = "KB$KB scan sonucu (UpdatesStore)"
try {
    $detay = @($kayit | ForEach-Object { "$($_.Status) | $($_.Title) | Rev $($_.RevisionNumber)" })

    if ($kayit.Count -eq 0) {
        Bayrak 'F11' 'HATA' $t "UpdatesStore'da KB$KB hiç yok: scan bu update'i görmüyor (SUP sync, ürün seçimi veya scan sorunu)"
    } elseif ($missing.Count -eq 0) {
        Bayrak 'F11' 'BILGI' $t (@('Missing kayıt yok, makinede kurulu görünüyor') + $detay)
    } else {
        $uyumsuz = @($missing | Where-Object { $osSurum -and $_.Title -notmatch [regex]::Escape($osSurum) })
        if ($uyumsuz.Count -gt 0) {
            Bayrak 'F11' 'UYARI' $t (@("Missing görünen sürüm makinenin sürümüyle ($osSurum) uyuşmuyor") + $detay)
        } else {
            Bayrak 'F11' 'OK' $t (@("Algılandı: $($missing.Count) adet Missing kayıt var") + $detay)
        }
    }
} catch { Bayrak 'F11' 'UYARI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


# ---------- F12: Update kaynağı tutarlılığı (eski SUP kayıtları, tekrarlar) ----------
$t = 'Update kaynağı tutarlılığı'
try {
    $kaynaklar = @($tum | ForEach-Object { NormGuid $_.SourceUniqueId } | Where-Object { $_ } | Sort-Object -Unique)
    $aktif     = NormGuid $src.UniqueId
    $tekrar    = @($kayit | Group-Object UniqueId | Where-Object { $_.Count -gt 1 })
    $detay     = @("SCCM'in aktif update kaynağı : $aktif",
                   "UpdatesStore'daki kaynaklar : $($kaynaklar -join ', ')")
    $detay    += $missing | ForEach-Object { "Missing kayıt: $(NormGuid $_.UniqueId) | Rev $($_.RevisionNumber) | Kaynak $(NormGuid $_.SourceUniqueId)" }

    # Aktif kaynak UpdatesStore'da varsa ama Missing kayıtlar başka kaynaktan geliyorsa
    $eskiKb = @()
    if ($aktif -and ($kaynaklar -contains $aktif)) {
        $eskiKb = @($missing | Where-Object { (NormGuid $_.SourceUniqueId) -ne $aktif })
    }

    if ($eskiKb.Count -gt 0) {
        Bayrak 'F12' 'UYARI' $t (@('Missing kayıtların bir kısmı aktif olmayan (eski) bir update kaynağından') + $detay)
    } elseif ($kaynaklar.Count -gt 1) {
        Bayrak 'F12' 'UYARI' $t (@("UpdatesStore'da birden fazla update kaynağı var (eski SUP/WSUS kayıtları kalmış olabilir)") + $detay)
    } elseif ($tekrar.Count -gt 0) {
        Bayrak 'F12' 'BILGI' $t (@('Aynı update birden fazla kayıtla duruyor (revizyon farkı olabilir)') + $detay)
    } else {
        Bayrak 'F12' 'OK' $t $detay
    }
} catch { Bayrak 'F12' 'UYARI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


# ---------- F13: Deployment policy'leri client'a gelmiş mi ----------
$t = 'Deployment policy'
try {
    $cfg = Get-WmiObject -Namespace root\ccm\Policy\Machine\ActualConfig -Class CCM_SoftwareUpdatesClientConfig -ErrorAction SilentlyContinue |
           Select-Object -First 1
    $detay  = @("Client Settings > Software Updates açık mı : $($cfg.ComponentEnabled)",
                "Client'a gelen update deployment sayısı    : $($asg.Count)")
    $detay += $asg | Select-Object -First 15 | ForEach-Object { "  - $($_.AssignmentName)  [$($_.AssignmentID)]" }

    if ($cfg -and -not $cfg.ComponentEnabled) {
        Bayrak 'F13' 'HATA' $t (@('Client Settings içinde Software Updates kapalı') + $detay)
    } elseif ($asg.Count -eq 0) {
        Bayrak 'F13' 'HATA' $t (@("Client'a hiç software update deployment'ı gelmemiş (collection üyeliği / policy)") + $detay)
    } else {
        Bayrak 'F13' 'OK' $t $detay
    }
} catch { Bayrak 'F13' 'UYARI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


# ---------- F14: Missing update bir deployment'ın içinde mi ----------
$t = "Missing KB deployment içinde mi"
try {
    $detay = @()
    foreach ($m in $missing) {
        $id = NormGuid $m.UniqueId
        if (-not $id) { $detay += 'UniqueId okunamadı'; continue }
        $hit = @($asg | Where-Object { (($_.AssignedCIs -join ' ').ToLower()).Contains($id) })
        if ($hit.Count -gt 0) {
            $bulunan += $id
            $detay   += "$id (Rev $($m.RevisionNumber)) -> $(($hit | ForEach-Object { $_.AssignmentName }) -join ', ')"
        } else {
            $detay   += "$id (Rev $($m.RevisionNumber)) -> HİÇBİR DEPLOYMENT'TA YOK"
        }
    }

    if ($missing.Count -eq 0) {
        Bayrak 'F14' 'BILGI' $t 'Missing kayıt yok, kontrol atlandı'
    } elseif ($bulunan.Count -eq 0) {
        Bayrak 'F14' 'HATA' $t (@("Missing update hiçbir deployment'ın içinde değil. Ya software update group'ta bu sürüm yok, ya da client eski policy'de kalmış") + $detay)
    } elseif ($bulunan.Count -lt $missing.Count) {
        Bayrak 'F14' 'UYARI' $t (@("Kayıtların bir kısmı deployment'ta, bir kısmı değil (revizyon / kaynak farkı)") + $detay)
    } else {
        Bayrak 'F14' 'OK' $t (@("Missing update deployment içinde") + $detay)
    }
} catch { Bayrak 'F14' 'UYARI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


# ---------- F15: Software Center (ClientSDK) durumu ----------
$t = 'Software Center durumu'
$durumAd = @{
    0 = 'Bekliyor'; 1 = 'Available (kullanıcı veya deadline bekliyor)'; 2 = 'Gönderildi'; 3 = 'Algılanıyor'
    4 = 'İndirme öncesi'; 5 = 'İndiriliyor'; 6 = 'Kurulum bekliyor'; 7 = 'Kuruluyor'
    8 = 'Soft reboot bekliyor'; 9 = 'Hard reboot bekliyor'; 10 = 'Reboot bekliyor'; 11 = 'Doğrulanıyor'
    12 = 'Kurulum tamamlandı'; 13 = 'HATA'; 14 = 'Maintenance window bekliyor'; 15 = 'Kullanıcı oturumu bekliyor'
    16 = 'Oturum kapatma bekliyor'; 17 = 'Kullanıcı oturumu bekliyor'; 18 = 'Kullanıcı bağlantısı bekliyor'
    19 = 'Oturum kapatma bekliyor'; 20 = 'Güncelleme bekliyor'; 21 = 'Tekrar deneme bekliyor'
    22 = 'Sunum modunun kapanması bekleniyor'; 23 = 'Orkestrasyon bekliyor'
}
try {
    $sdk = @(Get-WmiObject -Namespace root\ccm\ClientSDK -Class CCM_SoftwareUpdate -ErrorAction Stop |
             Where-Object { $_.ArticleID -eq $KB })

    if ($sdk.Count -eq 0) {
        if ($missing.Count -eq 0) {
            Bayrak 'F15' 'BILGI' $t "Software Center'da yok (update zaten Missing değil)"
        } elseif ($bulunan.Count -gt 0) {
            Bayrak 'F15' 'HATA' $t "Update deployment'ta var ama Software Center'a düşmemiş: CI değerlendirme sorunu (bkz. F16)"
        } else {
            Bayrak 'F15' 'HATA' $t "Software Center'da yok çünkü update deployment'ta değil (bkz. F14)"
        }
    } else {
        $detay  = @()
        $states = @()
        foreach ($s in $sdk) {
            $st      = [int]$s.EvaluationState
            $states += $st
            $hex     = '0x{0:X8}' -f $s.ErrorCode
            $detay  += "$($s.Name) | Durum $st = $($durumAd[$st]) | Hata $hex | %$($s.PercentComplete) | Deadline: $(WmiTarih $s.Deadline)"
        }
        if ($states -contains 13) {
            Bayrak 'F15' 'HATA' $t (@('Kurulum hata vermiş, hata koduna bakın') + $detay)
        } elseif ($states | Where-Object { $_ -in 14, 15, 16, 17, 18, 19, 21 }) {
            Bayrak 'F15' 'UYARI' $t (@('Update bir şey bekliyor (maintenance window, oturum veya tekrar deneme)') + $detay)
        } else {
            Bayrak 'F15' 'OK' $t (@("Update Software Center'da görünüyor") + $detay)
        }
    }
} catch { Bayrak 'F15' 'UYARI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


# ---------- F16: CI / deployment loglarındaki hatalar ----------
$t = 'CI / deployment logları'
try {
    $detay    = @()
    $toplam   = 0
    $guidHata = $false
    $idler    = @($missing | ForEach-Object { NormGuid $_.UniqueId } | Where-Object { $_ })

    foreach ($log in 'CIDownloader.log', 'CIAgent.log', 'CIStore.log', 'UpdatesDeployment.log', 'ScanAgent.log') {
        $h = @(LogOku $log 2000 | Where-Object { $_ -match 'type="3"' })
        if ($h.Count -gt 0) {
            $toplam += $h.Count
            $detay  += "$log : $($h.Count) hata satırı. Son hata: $(LogMesaj $h[-1])"
            $metin   = ($h -join ' ').ToLower()
            foreach ($id in $idler) {
                if ($metin.Contains($id)) {
                    $guidHata = $true
                    $detay   += "   -> $log içinde KB'nin GUID'i ($id) hata satırında geçiyor"
                }
            }
        } else {
            $detay += "$log : hata yok"
        }
    }

    if ($guidHata) {
        Bayrak 'F16' 'HATA' $t (@("KB'nin GUID'i CI / deployment loglarında hata satırında geçiyor") + $detay)
    } elseif ($toplam -gt 0) {
        Bayrak 'F16' 'UYARI' $t (@('Loglarda hata satırı var (eski olabilir)') + $detay)
    } else {
        Bayrak 'F16' 'OK' $t $detay
    }
} catch { Bayrak 'F16' 'UYARI' $t "Kontrol çalışmadı: $($_.Exception.Message)" }


# ======================================================================
#  ÇIKTI
# ======================================================================

$renk  = @{ OK = 'Green'; UYARI = 'Yellow'; HATA = 'Red'; BILGI = 'Cyan' }
$rapor = New-Object System.Collections.ArrayList

$ust = "SCCM KB$KB teşhis | $env:COMPUTERNAME | $(Get-Date -Format 'yyyy-MM-dd HH:mm')"
Write-Host ''
Write-Host $ust
Write-Host ('=' * 70)
[void]$rapor.Add($ust)
[void]$rapor.Add('=' * 70)

foreach ($b in $Bayraklar) {
    $satir = '[{0}] {1,-5} | {2}' -f $b.No, $b.Durum, $b.Baslik
    Write-Host $satir -ForegroundColor $renk[$b.Durum]
    [void]$rapor.Add($satir)
    foreach ($d in $b.Detay) {
        if ($d) {
            Write-Host "        $d"
            [void]$rapor.Add("        $d")
        }
    }
}

$hataNo  = ($Bayraklar | Where-Object { $_.Durum -eq 'HATA' }  | ForEach-Object { $_.No }) -join ', '
$uyariNo = ($Bayraklar | Where-Object { $_.Durum -eq 'UYARI' } | ForEach-Object { $_.No }) -join ', '
$kod     = ($Bayraklar | ForEach-Object { "$($_.No)=$($_.Durum)" }) -join ' '

$ozet = @('', ('=' * 70), 'ÖZET',
          "HATA  : $hataNo",
          "UYARI : $uyariNo",
          "KOD   : $kod")
foreach ($o in $ozet) { [void]$rapor.Add($o) }

Write-Host ''
Write-Host ('=' * 70)
Write-Host 'ÖZET'
Write-Host "HATA  : $hataNo"  -ForegroundColor Red
Write-Host "UYARI : $uyariNo" -ForegroundColor Yellow
Write-Host "KOD   : $kod"

if ($PSScriptRoot) { $klasor = $PSScriptRoot } else { $klasor = (Get-Location).Path }
$dosya = Join-Path $klasor ("SCCM_KB{0}_{1}_{2}.txt" -f $KB, $env:COMPUTERNAME, (Get-Date -Format 'yyyyMMdd_HHmm'))
$rapor | Out-File -FilePath $dosya -Encoding UTF8
Write-Host ''
Write-Host "Rapor kaydedildi: $dosya"

#requires -Version 7.0
# Kasus sintetis untuk pembaca CSV. Tidak perlu paket AppMus atau sesi audio aktif.
$ErrorActionPreference = 'Stop'

function Test-PlaybackLog {
    param([string]$Name, [string[]]$Rows, [string]$Expected)

    $file = New-TemporaryFile
    try {
        @('ElapsedMs,Status,HasMainWindow,PositionMs,DurationMs') + $Rows |
            Set-Content -LiteralPath $file.FullName
        $summary = & "$PSScriptRoot/../Read-AppMusPlayback.ps1" -Path $file.FullName | ConvertFrom-Json
        $actual = $summary.Updated, $summary.Late, $summary.Unclear,
                  $summary.LongGaps, $summary.LongestTraySpanMs, $summary.TrayPlaying -join '/'
        if ($actual -ne $Expected) { throw "$Name expected $Expected, got $actual" }
    }
    catch {
        if ($Expected -ne 'invalid' -or $_.Exception.Message -notmatch 'kosong|ElapsedMs|tidak valid') { throw }
    }
    finally {
        Remove-Item -LiteralPath $file.FullName
    }
}

# Kolom hasil berurutan mengikuti Updated/Late/Unclear/LongGaps/LongestTraySpanMs/TrayPlaying.
$last = '0,Playing,False,97400,100000'
$first = '5000,Playing,False,50,125000'
$next = '10000,Playing,False,5050,125000'
Test-PlaybackLog 'langsung' @($last, $first, $next) '1/0/0/0/10000/3'
Test-PlaybackLog 'terlambat setelah posisi berulang' @(
    $last, '5000,Playing,False,50,100000', '10000,Playing,False,50,100000', '15000,Playing,False,5050,125000'
) '0/1/0/0/15000/4'
Test-PlaybackLog 'durasi sama' @($last, '5000,Playing,False,50,100000', '10000,Playing,False,5050,100000') '0/0/1/0/10000/3'
Test-PlaybackLog 'akhir log' @($last, $first) '0/0/1/0/5000/2'
Test-PlaybackLog 'jeda' @($last, '2000,Paused,False,99000,100000', $first, $next) '0/0/0/0/5000/3'
Test-PlaybackLog 'jendela muncul' @($last, '2000,Playing,True,99000,100000', $first, $next) '0/0/0/0/5000/3'
Test-PlaybackLog 'sesi hilang' @($last, $first, '7000,Missing,False,,', $next) '0/0/1/0/5000/3'
Test-PlaybackLog 'jarak panjang' @($last, '17000,Playing,False,50,125000') '0/0/0/1/0/2'
Test-PlaybackLog 'seek dari tengah' @('0,Playing,False,45000,100000', $first, $next) '0/0/0/0/10000/3'
Test-PlaybackLog 'posisi kosong' @($last, '5000,Playing,False,,', $next) '0/0/0/0/10000/3'
Test-PlaybackLog 'waktu turun' @($first, $last) 'invalid'
Test-PlaybackLog 'status jendela salah' @('0,Playing,abc,45000,100000') 'invalid'
Test-PlaybackLog 'kosong' @() 'invalid'
'13 kasus log pemutaran lulus.'

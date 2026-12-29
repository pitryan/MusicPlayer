#requires -Version 7.0
# Kasus sintetis untuk pembaca CSV. Tidak perlu paket AppMus atau sesi audio aktif.
$ErrorActionPreference = 'Stop'

function Test-PlaybackLog {
    param([string]$Name, [string[]]$Rows, [string]$Expected, [string]$ExpectedTimeline)

    $file = New-TemporaryFile
    try {
        @('ElapsedMs,Status,HasMainWindow,PositionMs,DurationMs') + $Rows |
            Set-Content -LiteralPath $file.FullName
        $summary = & "$PSScriptRoot/../Read-AppMusPlayback.ps1" -Path $file.FullName | ConvertFrom-Json
        $actual = $summary.Updated, $summary.Late, $summary.Unclear,
                  $summary.LongGaps, $summary.LongestTraySpanMs, $summary.TrayPlaying -join '/'
        if ($actual -ne $Expected) { throw "$Name expected $Expected, got $actual" }
        if ($ExpectedTimeline) {
            $runs = @($summary.UnchangedTrayRuns | ForEach-Object { "$($_.StartMs)-$($_.EndMs)" }) -join ','
            $timeline = $summary.InvalidTrayTimelines, $summary.LongestUnchangedTrayMs, $runs -join '/'
            if ($timeline -ne $ExpectedTimeline) { throw "$Name expected $ExpectedTimeline, got $timeline" }
        }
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

# Pemeriksaan tambahan mengikuti InvalidTrayTimelines/LongestUnchangedTrayMs/StartMs-EndMs.
Test-PlaybackLog 'tepat batas' @(
    '0,Playing,False,100,40000', '6000,Playing,False,100,40000', '12000,Playing,False,100,40000'
) '0/0/0/0/12000/3' '0/12000/'
Test-PlaybackLog 'dua rentang termasuk akhir log' @(
    '0,Playing,False,100,40000', '5000,Playing,False,100,40000', '10000,Playing,False,100,40000',
    '15000,Playing,False,100,40000', '20000,Playing,False,100,40000', '25000,Playing,False,200,40000',
    '35000,Playing,False,200,40000', '40000,Playing,False,200,40000'
) '0/0/0/0/40000/8' '0/20000/0-20000,25000-40000'
Test-PlaybackLog 'posisi sama durasi baru' @(
    '0,Playing,False,1,40000', '8000,Playing,False,1,50000', '16000,Playing,False,1,50000'
) '0/0/0/0/16000/3' '0/8000/'
Test-PlaybackLog 'sampel terpisah' @(
    '0,Playing,False,1,40000', '6000,Playing,False,1,40000', '20000,Playing,False,1,40000',
    '25000,Paused,False,1,40000', '30000,Playing,False,1,40000', '35000,Playing,True,1,40000',
    '40000,Playing,False,1,40000', '45000,Missing,False,,', '50000,Playing,False,1,40000'
) '0/0/0/1/6000/6' '0/6000/'
Test-PlaybackLog 'timeline kosong atau durasi nol' @(
    '0,Playing,False,1,40000', '5000,Playing,False,,', '10000,Playing,False,1,40000',
    '15000,Playing,False,1,0', '20000,Playing,False,1,40000'
) '0/0/0/0/20000/5' '2/0/'
'18 kasus log pemutaran lulus.'

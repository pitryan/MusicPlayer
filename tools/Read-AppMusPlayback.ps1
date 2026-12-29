#requires -Version 7.0
# Ringkas log Watch-AppMusPlayback.ps1 tanpa membaca nama lagu atau mengendalikan pemutar.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Path
)

$ErrorActionPreference = 'Stop'
$rows = @(Import-Csv -LiteralPath $Path)
if (!$rows.Count) { throw 'Log pemutaran kosong.' }
foreach ($name in 'ElapsedMs','Status','HasMainWindow','PositionMs','DurationMs') {
    if ($name -notin $rows[0].PSObject.Properties.Name) { throw "Kolom $name tidak ada." }
}

# Jam aplikasi maju kira-kira setiap 5 detik. Beri ruang untuk satu sampel berulang.
# Jangan menghubungkan dua bagian yang terpisah oleh jeda panjang, pause atau perubahan jendela.
$limitMs = 12000
$lastTime = -1L
$maxGap = 0L
$gaps = 0
$playing = 0
$trayPlaying = 0
$trayStart = $null
$longestTray = 0L
$invalidTrayTimelines = 0
$unchangedSince = 0L
$longestUnchanged = 0L
$unchangedRuns = [System.Collections.Generic.List[object]]::new()
$previous = $null
$pending = $null
$changes = [System.Collections.Generic.List[object]]::new()

foreach ($row in $rows) {
    if ($row.ElapsedMs -notmatch '^\d+$' -or $row.HasMainWindow -notin 'True','False') {
        throw 'Waktu atau status jendela tidak valid.'
    }
    $time = [long]$row.ElapsedMs
    if ($time -le $lastTime) { throw 'ElapsedMs harus naik dalam satu rekaman.' }
    $gap = if ($lastTime -lt 0) { 0L } else { $time - $lastTime }
    $lastTime = $time
    $maxGap = [Math]::Max($maxGap, $gap)
    if ($gap -gt $limitMs) { $gaps++ }
    if ($row.Status -eq 'Playing') { $playing++ }
    $inTray = $row.Status -eq 'Playing' -and $row.HasMainWindow -eq 'False'
    if (!$inTray -or $gap -gt $limitMs) {
        $trayStart = $null
        $previous = $null
        $pending = $null
    }
    if (!$inTray) { continue }
    $trayPlaying++
    $trayStart ??= $time
    $longestTray = [Math]::Max($longestTray, ($time - $trayStart))
    if ($row.PositionMs -notmatch '^\d+$' -or $row.DurationMs -notmatch '^\d+$' -or [long]$row.DurationMs -eq 0) {
        $invalidTrayTimelines++
        $previous = $null
        $pending = $null
        continue
    }

    $position = [long]$row.PositionMs
    $duration = [long]$row.DurationMs
    # Posisi yang sama sesekali wajar. Catat satu rentang per kejadian, termasuk di akhir log.
    # Status Playing dengan timeline diam belum membuktikan suara ikut berhenti.
    if (!$previous -or $position -ne $previous.Position -or $duration -ne $previous.Duration) {
        $unchangedSince = $time
    } else {
        $span = $time - $unchangedSince
        $longestUnchanged = [Math]::Max($longestUnchanged, $span)
        if ($span -gt $limitMs) {
            if (!$unchangedRuns.Count -or $unchangedRuns[-1].StartMs -ne $unchangedSince) {
                $unchangedRuns.Add([pscustomobject]@{ StartMs = $unchangedSince; EndMs = $time })
            } else {
                $unchangedRuns[-1].EndMs = $time
            }
        }
    }

    # Jika posisi belum bergerak, tunggu sampel berikutnya seperti pada pergantian kelima 3A.
    if ($pending -and $position -ne $pending.FirstPositionMs) {
        if ($position -gt $pending.FirstPositionMs -and $time - $pending.ElapsedMs -le $limitMs) {
            $pending.NextDurationMs = $duration
            if ($duration -ne $pending.PreviousDurationMs) {
                if ($pending.FirstDurationMs -eq $duration) { $pending.Result = 'Updated' }
                elseif ($pending.FirstDurationMs -eq $pending.PreviousDurationMs) { $pending.Result = 'Late' }
            }
        }
        $pending = $null
    }

    if ($previous -and $previous.Position -gt $position -and $position -le $limitMs -and
        [Math]::Abs($previous.Duration - $previous.Position) -le $limitMs) {
        $pending = [pscustomobject]@{
            ElapsedMs = $time
            PreviousDurationMs = $previous.Duration
            FirstPositionMs = $position
            FirstDurationMs = $duration
            NextDurationMs = $null
            Result = 'Unclear'
        }
        $changes.Add($pending)
    }
    $previous = @{ Position = $position; Duration = $duration }
}

[pscustomobject]@{
    Samples = $rows.Count
    Playing = $playing
    TrayPlaying = $trayPlaying
    LastElapsedMs = $lastTime
    LongestTraySpanMs = $longestTray
    InvalidTrayTimelines = $invalidTrayTimelines
    LongestUnchangedTrayMs = $longestUnchanged
    UnchangedTrayRuns = $unchangedRuns.ToArray()
    MaxSampleGapMs = $maxGap
    LongGaps = $gaps
    Updated = @($changes | Where-Object Result -eq Updated).Count
    Late = @($changes | Where-Object Result -eq Late).Count
    Unclear = @($changes | Where-Object Result -eq Unclear).Count
    Candidates = $changes.ToArray()
} | ConvertTo-Json -Depth 3

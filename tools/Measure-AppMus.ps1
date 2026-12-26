#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][int]$ProcessId,
    [ValidateRange(5,14400)][int]$Seconds = 60,
    [ValidatePattern('^[a-zA-Z0-9_-]+$')][string]$Scenario = 'observed',
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '../MusicPlayer/obj/profiles'),
    [switch]$NoGpu
)
$ErrorActionPreference = 'Stop'
$app = Get-Process -Id $ProcessId
if ($app.ProcessName -ne 'MusicPlayer') { throw 'PID bukan MusicPlayer.' }
$build = if ($app.Path -match '[\\/](Debug|Release)[\\/]') { $Matches[1] } else { 'Unknown' }
$cores = [Environment]::ProcessorCount
$null = New-Item -Path $OutputDirectory -ItemType Directory -Force
$key = '{0:yyyyMMdd-HHmmss-fff}-{1}-{2}-{3}' -f (Get-Date),$ProcessId,$build,$Scenario
$file = Join-Path $OutputDirectory $key
$samples = [Collections.Generic.List[object]]::new()
$pending = [Collections.Generic.List[object]]::new()
$checkpoint = 60
$clock = [Diagnostics.Stopwatch]::StartNew()
$app.Refresh()
$lastCpu = $app.TotalProcessorTime.TotalSeconds
$lastTime = $clock.Elapsed.TotalSeconds
$gpuCounter = "\GPU Engine(pid_${ProcessId}_*)\Utilization Percentage"
while ($lastTime -lt $Seconds) {
    $gpu = $null
    if (!$NoGpu) {
        try {
            $values = (Get-Counter -Counter $gpuCounter -MaxSamples 1 -ErrorAction Stop).CounterSamples
            $gpu = ($values | Where-Object Status -In 0,1 | Measure-Object CookedValue -Maximum).Maximum
            # Penghitung Windows bisa memberi angka di luar rentang meski statusnya valid.
            if ($null -ne $gpu -and !($gpu -ge 0 -and $gpu -le 100)) { $gpu = $null }
        } catch {
            Write-Warning 'Penghitung GPU tidak tersedia. Kolom GPU akan kosong.'
            $NoGpu = $true
        }
    }
    $wait = ($lastTime + 1 - $clock.Elapsed.TotalSeconds) * 1000
    if ($wait -gt 0) { Start-Sleep -Milliseconds ([int]$wait) }
    $app.Refresh()
    if ($app.HasExited) { break }
    $cpu = $app.TotalProcessorTime.TotalSeconds
    $time = $clock.Elapsed.TotalSeconds
    $samples.Add([pscustomobject]@{
        ElapsedSec = [math]::Round($time,3)
        CpuPct = [math]::Round(100 * ($cpu - $lastCpu) / (($time - $lastTime) * $cores),3)
        WorkingSetMiB = [math]::Round($app.WorkingSet64 / 1MB,2)
        PrivateMiB = [math]::Round($app.PrivateMemorySize64 / 1MB,2)
        GpuBusiestEnginePct = if ($null -ne $gpu) { [math]::Round($gpu,2) }
        Threads = $app.Threads.Count
        Handles = $app.HandleCount
    })
    $lastCpu = $cpu
    $lastTime = $time
    # Simpan per menit agar sampel uji panjang tetap tersedia jika terminal terputus.
    $pending.Add($samples[-1])
    if ($time -ge $checkpoint) {
        $pending | Export-Csv -LiteralPath "$file.csv" -NoTypeInformation -Append
        $pending.Clear()
        $checkpoint = $time + 60
    }
}
if (!$samples.Count) { throw 'Aplikasi berhenti sebelum sampel pertama.' }
if ($pending.Count) {
    $pending | Export-Csv -LiteralPath "$file.csv" -NoTypeInformation -Append
}
$report = [ordered]@{
    Run = $key
    LogicalProcessors = $cores
    Seconds = $samples[-1].ElapsedSec
    Samples = $samples.Count
    Complete = $lastTime -ge $Seconds
}
foreach ($metric in 'CpuPct','WorkingSetMiB','PrivateMiB','GpuBusiestEnginePct','Threads','Handles') {
    $series = @($samples | ForEach-Object { if ($null -ne $_.$metric) { $_.$metric } })
    if (!$series.Count) { continue }
    $sorted = @($series | Sort-Object)
    $report[$metric] = [ordered]@{
        Count = $series.Count
        First = $series[0]
        Mean = [math]::Round(($series | Measure-Object -Average).Average,3)
        P95 = $sorted[[math]::Ceiling(0.95 * $series.Count) - 1]
        Peak = $sorted[-1]
        Last = $series[-1]
    }
}
$json = $report | ConvertTo-Json
$json | Set-Content -LiteralPath "$file.json" -Encoding utf8
$json

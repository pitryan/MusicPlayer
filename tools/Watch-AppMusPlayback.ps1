#requires -Version 5.1
#requires -PSEdition Desktop
# Windows PowerShell 5.1 menyediakan proyeksi WinRT untuk sesi kontrol media.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][int]$ProcessId,
    [ValidateRange(5,14400)][int]$Seconds = 60,
    [string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
if (!$OutputDirectory) { $OutputDirectory = Join-Path $PSScriptRoot '../MusicPlayer/obj/profiles' }
Add-Type -AssemblyName System.Runtime.WindowsRuntime
$package = Get-AppxPackage -Name '9a5b825c-e934-41c7-86c7-11a5fa36bfb3'
$app = Get-Process -Id $ProcessId
if (!$package -or $app.Path -ne (Join-Path $package.InstallLocation 'MusicPlayer.exe')) {
    throw 'PID tidak cocok dengan paket MusicPlayer yang terdaftar.'
}
$managerType = [Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager,Windows.Media.Control,ContentType=WindowsRuntime]
$asTask = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {
    $_.Name -eq 'AsTask' -and $_.IsGenericMethodDefinition -and
    $_.GetGenericArguments().Count -eq 1 -and $_.GetParameters().Count -eq 1 -and
    $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1'
} | Select-Object -First 1
$task = $asTask.MakeGenericMethod($managerType).Invoke($null, @($managerType::RequestAsync()))
if (!$task.Wait(5000)) { throw 'Kontrol media Windows tidak merespons.' }
$manager = $task.GetAwaiter().GetResult()
$appId = $package.PackageFamilyName + '!App'
$null = New-Item -Path $OutputDirectory -ItemType Directory -Force
$file = Join-Path $OutputDirectory ('{0:yyyyMMdd-HHmmss-fff}-{1}-media.csv' -f (Get-Date),$ProcessId)
$clock = [Diagnostics.Stopwatch]::StartNew()
do {
    $app.Refresh()
    if ($app.HasExited) { break }
    $status = 'Missing'
    $timeline = $null
    try {
        $session = $manager.GetSessions() | Where-Object { $_.SourceAppUserModelId -eq $appId } | Select-Object -First 1
        if ($session) {
            $status = $session.GetPlaybackInfo().PlaybackStatus.ToString()
            $timeline = $session.GetTimelineProperties()
        }
    } catch {
        $status = 'Unavailable'
    }
    [pscustomobject]@{
        Utc = [DateTime]::UtcNow.ToString('o')
        ElapsedMs = $clock.ElapsedMilliseconds
        Status = $status
        PositionMs = $(if ($timeline) { [long]$timeline.Position.TotalMilliseconds })
        DurationMs = $(if ($timeline) { [long]$timeline.EndTime.TotalMilliseconds })
        HasMainWindow = $app.MainWindowHandle -ne [IntPtr]::Zero
    } | Export-Csv -LiteralPath $file -Append -NoTypeInformation -Encoding UTF8
    $remaining = $Seconds * 1000 - $clock.ElapsedMilliseconds
    if ($remaining -le 0) { break }
    Start-Sleep -Milliseconds ([Math]::Min(5000L,$remaining))
} while ($true)
$file

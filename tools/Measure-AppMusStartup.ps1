#requires -Version 7.0
using namespace System.Windows.Automation
using namespace System.Diagnostics

[CmdletBinding()]
param(
    [ValidateRange(5,120)][int]$TimeoutSeconds = 30,
    [switch]$IncludeStages,
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '../MusicPlayer/obj/profiles')
)
$ErrorActionPreference = 'Stop'
$package = Get-AppxPackage -Name '9a5b825c-e934-41c7-86c7-11a5fa36bfb3'
if (!$package) { throw 'Paket MusicPlayer belum terdaftar.' }
$exe = Join-Path $package.InstallLocation 'MusicPlayer.exe'
$build = if ($exe -match '[\\/](Debug|Release)[\\/]') { $Matches[1] } else { 'Unknown' }
$appId = $package.PackageFamilyName + '!App'
$null = New-Item -Path $OutputDirectory -ItemType Directory -Force

# Aktivasi langsung mengembalikan PID. Jangan ikut mengukur peluncuran explorer.exe
# atau waktu kompilasi helper, dan jangan mencari tombol Play milik aplikasi lain.
Add-Type -AssemblyName UIAutomationClient
$condition = [PropertyCondition]::new([AutomationElement]::AutomationIdProperty, 'PlayPauseButton')
if (!('AppMus.Activation' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
namespace AppMus {
    [ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
    class ApplicationActivationManager {}

    [ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IApplicationActivationManager {
        int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appId,
            [MarshalAs(UnmanagedType.LPWStr)] string arguments, uint options);
    }

    public sealed class Activation {
        readonly IApplicationActivationManager manager =
            (IApplicationActivationManager)new ApplicationActivationManager();
        public int Launch(string appId) => manager.ActivateApplication(appId, "", 0);
    }
}
'@
}
$manager = [AppMus.Activation]::new()
if (Get-Process -Name MusicPlayer -ErrorAction SilentlyContinue) {
    throw 'MusicPlayer masih berjalan. Pilih Exit dari tray sebelum pengukuran.'
}

$started = Get-Date
$clock = [Stopwatch]::StartNew()
$appPid = $manager.Launch($appId)
$activationMs = $clock.ElapsedMilliseconds
$app = Get-Process -Id $appPid
if ($app.Path -ne $exe -or $app.StartTime -lt $started) {
    throw 'PID hasil aktivasi bukan proses baru dari paket yang dipilih.'
}
$windowMs = $null
$readyMs = $null
while ($clock.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
    $app.Refresh()
    if ($app.HasExited) { throw 'Proses keluar sebelum tombol Play/Pause siap.' }
    $hwnd = $app.MainWindowHandle
    if ($hwnd -ne [IntPtr]::Zero) {
        $windowMs ??= $clock.ElapsedMilliseconds
        try {
            $root = [AutomationElement]::FromHandle($hwnd)
            $button = if ($root) { $root.FindFirst([TreeScope]::Descendants, $condition) }
            if ($button) {
                $info = $button.Current
                if ($info.IsEnabled -and !$info.IsOffscreen -and $info.Name -in 'Play','Pause') {
                    $readyMs = $clock.ElapsedMilliseconds
                    break
                }
            }
        } catch [ElementNotAvailableException] {
            # Jendela awal bisa berganti sebelum pohon WinUI selesai dibuat.
        }
    }
    Start-Sleep -Milliseconds 50
}
if ($null -eq $readyMs -or $readyMs -gt $TimeoutSeconds * 1000) {
    throw "Play/Pause belum terdeteksi dalam $TimeoutSeconds detik (PID $appPid)."
}

$run = '{0:yyyyMMdd-HHmmss-fff}-{1}-{2}-startup' -f $started,$appPid,$build
$report = [ordered]@{
    Run = $run
    ProcessId = $appPid
    ActivationReturnedMs = $activationMs
    WindowDetectedMs = $windowMs
    PlayPauseReadyMs = $readyMs
    PollIntervalMs = 50
}
if ($IncludeStages) {
    # Profil ditulis setelah dispatcher sempat menjalankan pekerjaan berprioritas rendah.
    # Jangan pakai laporan peluncuran sebelumnya, termasuk bila Windows mendaur ulang PID.
    $path = Join-Path $env:LOCALAPPDATA "Packages\$($package.PackageFamilyName)\TempState\appmus-startup.json"
    $wait = [Stopwatch]::StartNew()
    while ($wait.Elapsed.TotalSeconds -lt 5) {
        $file = Get-Item -LiteralPath $path -ErrorAction SilentlyContinue
        if ($file -and $file.LastWriteTime -ge $started) {
            try {
                $timeline = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
                if ($timeline.ProcessId -eq $appPid -and $timeline.Steps.Count) {
                    $report.Steps = $timeline.Steps
                    break
                }
            } catch {
                # Penulisan file mungkin masih berlangsung.
            }
        }
        Start-Sleep -Milliseconds 50
    }
    if (!$report.Steps) { Write-Warning 'Profil internal tidak tersedia. Periksa build ProfileStartup.' }
}
$json = $report | ConvertTo-Json -Depth 4
$json | Set-Content -LiteralPath (Join-Path $OutputDirectory "$run.json") -Encoding utf8
$json

#Requires -Version 5.1
[CmdletBinding()]
param([ValidateSet('Status','Build','Open','EnableLink','DisableLink')][string]$Action='Status')
$ErrorActionPreference='Stop'
if ($env:OS -ne 'Windows_NT') { throw 'Nebula Meter requires Windows with .NET Framework 4.8.' }
$root=(Get-Item -LiteralPath "$PSScriptRoot\..\..\..").FullName
$version=(Get-Content -Raw -Encoding UTF8 -LiteralPath "$root\.codex-plugin\plugin.json" | ConvertFrom-Json).version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid package version.' }
# Plugin caches may be replaced on upgrade. Keep the startup target outside the cache.
$dir=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) "NebulaMeter\app\$version"
$exe=Join-Path $dir 'NebulaMeter.exe'
$shortcut=Join-Path ([Environment]::GetFolderPath('Startup')) 'Nebula Meter - Codex.lnk'
function Test-MeterMutex([string]$name) {
    $mutex=$null
    if (![Threading.Mutex]::TryOpenExisting("Local\NebulaMeter-Codex-$name",[ref]$mutex)) { return $false }
    $mutex.Dispose()
    return $true
}
function Get-MeterStatus {
    $linkStatus='Disabled'
    if (Test-Path -LiteralPath $shortcut -PathType Leaf) {
        $shell=New-Object -ComObject WScript.Shell
        $link=$shell.CreateShortcut($shortcut)
        $linkStatus=if ($link.TargetPath -eq $exe -and $link.Arguments -eq '--watch') { 'Enabled' } else { 'OtherInstallation' }
    }
    [pscustomobject]@{
        Version=$version
        PluginBuildPresent=(Test-Path -LiteralPath $exe -PathType Leaf)
        WidgetRunning=(Test-MeterMutex 'v1')
        WatcherRunning=(Test-MeterMutex 'Watch-v1')
        StartupLink=$linkStatus
    }
}
function Build-Meter {
    [void][IO.Directory]::CreateDirectory($dir)
    $temp=Join-Path $dir ('meter-'+[guid]::NewGuid()+'.exe')
    try {
        & "$root\source\build.ps1" -OutputPath $temp
        if (!(Test-Path -LiteralPath $temp)) { throw 'No build output.' }
        if (Test-Path -LiteralPath $exe) { [IO.File]::Replace($temp,$exe,[System.Management.Automation.Language.NullString]::Value) }
        else { [IO.File]::Move($temp,$exe) }
    } finally { if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp } }
}
$state=Get-MeterStatus
if ($Action -eq 'Status' -or ($Action -eq 'Open' -and $state.WidgetRunning)) { $state; return }
if ($Action -eq 'Build') { Build-Meter; Get-MeterStatus; return }
if ($state.StartupLink -eq 'OtherInstallation') {
    if ($Action -eq 'EnableLink' -and $state.WatcherRunning) { $state; return }
    throw 'Another installation owns the startup shortcut. Use its settings to manage the link, or disable the old link and exit that widget first.'
}
if ($Action -eq 'DisableLink' -and $state.StartupLink -eq 'Disabled') { $state; return }
if (!$state.PluginBuildPresent) { Build-Meter }
if ($Action -eq 'Open') {
    # The floating window is the interactive result. Do not start a second instance.
    Start-Process -FilePath $exe -WorkingDirectory $dir -WindowStyle Hidden
} else {
    $arg=if ($Action -eq 'EnableLink') { '--enable-link' } else { '--disable-link' }
    $job=Start-Process -FilePath $exe -WorkingDirectory $dir -ArgumentList $arg -WindowStyle Hidden -PassThru
    if (!$job.WaitForExit(5000) -or $job.ExitCode -ne 0) { throw 'Could not change the startup shortcut.' }
}
for ($i=0; $i -lt 25; $i++) {
    Start-Sleep -Milliseconds 200
    $state=Get-MeterStatus
    if (($Action -eq 'Open' -and $state.WidgetRunning) -or
        ($Action -eq 'EnableLink' -and $state.WatcherRunning -and $state.StartupLink -eq 'Enabled') -or
        ($Action -eq 'DisableLink' -and !$state.WatcherRunning -and $state.StartupLink -eq 'Disabled')) { $state; return }
}
throw 'Change not confirmed. Check the desktop and run Status.'

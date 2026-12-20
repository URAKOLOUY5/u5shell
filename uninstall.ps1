param(
    [switch]$KeepFiles,
    [switch]$KeepHelper,
    [string]$Dir = (Join-Path $env:LOCALAPPDATA 'Programs\u5shell')
)

$ErrorActionPreference = 'Stop'
$Dir = [IO.Path]::GetFullPath($Dir).TrimEnd('\')
if ([IO.Path]::GetFileName($Dir) -ne 'u5shell') {
    throw 'The installation directory must be named u5shell.'
}
if (Test-Path -LiteralPath $Dir) {
    $directory = Get-Item -LiteralPath $Dir -Force
    if (-not $directory.PSIsContainer -or ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'The installation directory must be a regular directory.'
    }
    if ((Get-ChildItem -LiteralPath $Dir -Force | Select-Object -First 1) -and
        -not (Test-Path -LiteralPath (Join-Path $Dir 'u5shell.exe') -PathType Leaf)) {
        throw 'The installation directory contains unrelated files.'
    }
}
$winlogon = 'HKCU:\Software\Microsoft\Windows NT\CurrentVersion\Winlogon'

$shell = (Get-ItemProperty -Path $winlogon -Name Shell -ErrorAction SilentlyContinue).Shell
if ($shell -and $shell -match 'u5shell') {
    Remove-ItemProperty -Path $winlogon -Name Shell
    Write-Host 'Shell value removed, the next logon starts explorer.'
} elseif ($shell) {
    Write-Host "Shell value is '$shell', not u5shell; left as it is."
}

Add-Type -Namespace U5 -Name Win -MemberDefinition '[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern System.IntPtr FindWindowW(string cls, string name);'

foreach ($p in Get-Process u5shell -ErrorAction SilentlyContinue) {
    & taskkill.exe /f /pid $p.Id | Out-Null
    $p.WaitForExit(5000) | Out-Null
}
# Windows often restarts Explorer when the Store host exits
$taskbar = $false
for ($i = 0; $i -lt 30 -and -not $taskbar; $i++) {
    Start-Sleep -Milliseconds 200
    $taskbar = [U5.Win]::FindWindowW('Shell_TrayWnd', $null) -ne [IntPtr]::Zero
}
if (-not $taskbar) {
    Start-Process (Join-Path $env:WINDIR 'explorer.exe')
    Write-Host 'explorer started.'
}

if ($KeepFiles) { return }

$helper = Join-Path $env:ProgramFiles 'u5shell\u5shell.Helper.exe'
if (-not $KeepHelper -and (Test-Path $helper)) {
    Write-Host 'Removing the helper (Windows asks for administrator rights)...'
    try {
        $h = Start-Process $helper -ArgumentList 'uninstall' -Verb RunAs -Wait -PassThru
        if ($h.ExitCode -ne 0) { Write-Warning "helper uninstall returned $($h.ExitCode)" }
    } catch {
        Write-Warning "helper left installed: $($_.Exception.Message)"
    }
}

if (Test-Path $Dir) {
    if ((Get-Location).Path -like "$Dir*") { Set-Location $env:USERPROFILE }
    Remove-Item -LiteralPath $Dir -Recurse -Force
    Write-Host "$Dir deleted."
}
Write-Host 'u5shell uninstalled.'

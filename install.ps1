param(
    [switch]$NoBuild,
    [switch]$NoStart,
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
$repo = $PSScriptRoot
$dist = Join-Path $repo 'dist\u5shell'
if ($Dir -eq $dist -or $Dir.StartsWith($repo + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Choose an installation directory outside the source repository.'
}
$exe = Join-Path $Dir 'Startup.exe'
$winlogon = 'HKCU:\Software\Microsoft\Windows NT\CurrentVersion\Winlogon'

# Running as admin could change the wrong account's shell and start it elevated
$me = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if ($me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this from a normal PowerShell, not as administrator. u5shell asks for its helper itself.'
}

if (-not $NoBuild) {
    Write-Host 'Publishing u5shell (Release)...'
    if (Test-Path $dist) { Remove-Item -LiteralPath $dist -Recurse -Force }
    & dotnet publish (Join-Path $repo 'app\u5shell.csproj') -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -o $dist --nologo -v minimal
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
}
if (-not (Test-Path (Join-Path $dist 'u5shell.exe'))) { throw "nothing to install in $dist" }
if (-not (Test-Path (Join-Path $dist 'Startup.exe'))) { throw "Missing Startup.exe in $dist" }
Copy-Item (Join-Path $repo 'uninstall.ps1') $dist -Force

# Use taskkill /f so Windows doesn't treat the exit as a crash
function Stop-Shell {
    foreach ($p in Get-Process u5shell -ErrorAction SilentlyContinue) {
        & taskkill.exe /f /pid $p.Id | Out-Null
        $p.WaitForExit(5000) | Out-Null
    }
}

Write-Host "Installing to $Dir..."
New-Item -ItemType Directory -Force $Dir | Out-Null
# Let Explorer take over while we copy so Windows won't restart the old build
Remove-ItemProperty -Path $winlogon -Name Shell -ErrorAction SilentlyContinue
$copied = $false
for ($i = 0; $i -lt 5 -and -not $copied; $i++) {
    Stop-Shell
    # /MIR clears old build files too. User data lives elsewhere
    & robocopy.exe $dist $Dir /MIR /XJ /R:2 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
    $copied = $LASTEXITCODE -lt 8
    if (-not $copied) { Start-Sleep -Seconds 1 }
}
if (-not $copied) { throw "could not copy to $Dir (robocopy code $LASTEXITCODE)" }

if (-not (Test-Path $winlogon)) { New-Item -Path $winlogon | Out-Null }
Set-ItemProperty -Path $winlogon -Name Shell -Value ('"' + $exe + '"') -Type String
Write-Host "Shell for $env:USERNAME set to u5shell."

if (-not $NoStart) {
    # Windows may have restarted the old build during the copy
    Stop-Shell
    # Detach the recovery launcher from this console.
    try {
        $line = '"' + $exe + '"'
        $r = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{ CommandLine = $line; CurrentDirectory = $Dir }
        if ($r.ReturnValue -ne 0) { throw "Startup.exe did not start (code $($r.ReturnValue))" }
        Write-Host "u5shell launcher started (pid $($r.ProcessId))."
    } catch {
        Set-ItemProperty -Path $winlogon -Name Shell -Value 'explorer.exe'
        Start-Process (Join-Path $env:WINDIR 'explorer.exe') -WindowStyle Hidden
        throw
    }
}

Write-Host ''
Write-Host 'Done. To go back to explorer:'
Write-Host "    powershell -ExecutionPolicy Bypass -File `"$Dir\uninstall.ps1`""

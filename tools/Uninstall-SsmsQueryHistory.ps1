<#
.SYNOPSIS
    Odebere rozšíření SSMS Query History ze všech nalezených instalací SSMS 21+.
    Uložená historie (%LOCALAPPDATA%\SsmsQueryHistory) zůstává zachovaná.
#>
[CmdletBinding()]
param(
    [string] $SsmsPath
)

$ErrorActionPreference = 'Stop'

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
if (-not (New-Object Security.Principal.WindowsPrincipal $identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"")
    if ($SsmsPath) { $arguments += @('-SsmsPath', "`"$SsmsPath`"") }
    $process = Start-Process -FilePath 'powershell.exe' -ArgumentList $arguments -Verb RunAs -Wait -PassThru
    exit $process.ExitCode
}

$roots = if ($SsmsPath) {
    @($SsmsPath)
} else {
    Get-ChildItem -Path (Join-Path $env:ProgramFiles 'Microsoft SQL Server Management Studio *\Release') -Directory -ErrorAction SilentlyContinue |
        ForEach-Object { $_.FullName }
}

foreach ($root in $roots) {
    $extensionsDir = Join-Path $root 'Common7\IDE\Extensions'
    $target = Join-Path $extensionsDir 'SsmsQueryHistory'
    if (Test-Path $target) {
        Remove-Item -Path $target -Recurse -Force
        Set-Content -Path (Join-Path $extensionsDir 'extensions.configurationchanged') -Value '' -Encoding Ascii
        Write-Host "Odebráno z: $target" -ForegroundColor Green
    }
}

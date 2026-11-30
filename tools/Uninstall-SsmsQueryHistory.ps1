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
    if (Test-Path -LiteralPath $target) {
        # Junction/symlink by Remove-Item -Recurse mohl smazat obsah jinde – takovou cestu odmítneme.
        foreach ($path in @($extensionsDir, $target)) {
            if ([IO.File]::GetAttributes($path) -band [IO.FileAttributes]::ReparsePoint) {
                throw "Cesta '$path' je reparse point (junction/symlink) – odinstalace zastavena."
            }
        }
        Remove-Item -LiteralPath $target -Recurse -Force
        Set-Content -Path (Join-Path $extensionsDir 'extensions.configurationchanged') -Value '' -Encoding Ascii
        Write-Host "Odebráno z: $target" -ForegroundColor Green
    }
}

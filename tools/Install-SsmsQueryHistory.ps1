<#
.SYNOPSIS
    Nainstaluje rozšíření SSMS Query History do SQL Server Management Studio 21 / 22.

.DESCRIPTION
    SSMS neumí instalovat .vsix přes VSIXInstaller, rozšíření se proto rozbalí přímo do
    <SSMS>\Common7\IDE\Extensions\SsmsQueryHistory. Skript si sám vyžádá administrátorská práva.

.PARAMETER VsixPath
    Cesta k .vsix. Výchozí: src\SsmsQueryHistory\bin\<Configuration>\SsmsQueryHistory.vsix

.PARAMETER Configuration
    Release (výchozí) nebo Debug – použije se, pokud není zadán VsixPath.

.PARAMETER SsmsPath
    Kořen instalace SSMS (složka obsahující Common7). Když není zadán, nainstaluje se do všech nalezených SSMS 21+.

.EXAMPLE
    .\tools\Install-SsmsQueryHistory.ps1

.EXAMPLE
    .\tools\Install-SsmsQueryHistory.ps1 -SsmsPath "C:\Program Files\Microsoft SQL Server Management Studio 21\Release"
#>
[CmdletBinding()]
param(
    [string] $VsixPath,
    [ValidateSet('Release', 'Debug')]
    [string] $Configuration = 'Release',
    [string] $SsmsPath
)

$ErrorActionPreference = 'Stop'
$ExtensionFolderName = 'SsmsQueryHistory'
$RepoRoot = Split-Path -Parent $PSScriptRoot

function Test-IsAdmin {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    (New-Object Security.Principal.WindowsPrincipal $identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Find-SsmsInstallations {
    $found = New-Object System.Collections.Generic.List[string]

    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path $vswhere) {
        foreach ($path in (& $vswhere -all -prerelease -products * -property installationPath)) {
            if ($path -and (Test-Path (Join-Path $path 'Common7\IDE\Ssms.exe'))) { $found.Add($path) }
        }
    }

    foreach ($exe in Get-ChildItem -Path (Join-Path $env:ProgramFiles 'Microsoft SQL Server Management Studio *\Release\Common7\IDE\Ssms.exe') -ErrorAction SilentlyContinue) {
        $root = $exe.Directory.Parent.Parent.FullName
        if (-not ($found | Where-Object { $_ -ieq $root })) { $found.Add($root) }
    }

    return $found
}

# --- vstupní .vsix ---------------------------------------------------------
if (-not $VsixPath) {
    $VsixPath = Join-Path $RepoRoot "src\SsmsQueryHistory\bin\$Configuration\SsmsQueryHistory.vsix"
}
$VsixPath = [IO.Path]::GetFullPath($VsixPath)
if (-not (Test-Path $VsixPath)) {
    throw "Soubor '$VsixPath' neexistuje. Nejdřív sestavte projekt (msbuild SsmsQueryHistory.sln /p:Configuration=$Configuration /restore)."
}

# --- cílové SSMS -------------------------------------------------------------
$targets = if ($SsmsPath) { @($SsmsPath) } else { @(Find-SsmsInstallations) }
if ($targets.Count -eq 0) {
    throw 'Nenašel jsem žádnou instalaci SSMS 21+. Zadejte cestu parametrem -SsmsPath.'
}

# --- elevace ---------------------------------------------------------------
if (-not (Test-IsAdmin)) {
    Write-Host 'Instalace do Program Files vyžaduje administrátorská práva – spouštím znovu jako správce…'
    $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-VsixPath', "`"$VsixPath`"")
    if ($SsmsPath) { $arguments += @('-SsmsPath', "`"$SsmsPath`"") }
    $process = Start-Process -FilePath 'powershell.exe' -ArgumentList $arguments -Verb RunAs -Wait -PassThru
    exit $process.ExitCode
}

if (Get-Process -Name 'Ssms' -ErrorAction SilentlyContinue) {
    Write-Warning 'SSMS právě běží. Rozšíření se načte až po jeho restartu.'
}

Add-Type -AssemblyName System.IO.Compression.FileSystem

foreach ($root in $targets) {
    $extensionsDir = Join-Path $root 'Common7\IDE\Extensions'
    if (-not (Test-Path $extensionsDir)) {
        Write-Warning "Přeskakuji '$root' – složka Common7\IDE\Extensions neexistuje."
        continue
    }

    $target = Join-Path $extensionsDir $ExtensionFolderName
    if (Test-Path $target) {
        Remove-Item -Path $target -Recurse -Force
    }
    New-Item -ItemType Directory -Path $target | Out-Null

    $zip = [IO.Compression.ZipFile]::OpenRead($VsixPath)
    try {
        foreach ($entry in $zip.Entries) {
            if (-not $entry.Name) { continue }                       # adresář
            if ($entry.FullName -eq '[Content_Types].xml') { continue }
            $destination = Join-Path $target ($entry.FullName -replace '/', '\')
            New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $destination, $true)
        }
    }
    finally {
        $zip.Dispose()
    }

    # Signál pro SSMS, že se má při příštím startu znovu načíst seznam rozšíření.
    $marker = Join-Path $extensionsDir 'extensions.configurationchanged'
    Set-Content -Path $marker -Value '' -Encoding Ascii

    Write-Host "Nainstalováno do: $target" -ForegroundColor Green
}

Write-Host ''
Write-Host 'Hotovo. Restartujte SSMS a otevřete Tools → Historie dotazů (Ctrl+Shift+Alt+H).'

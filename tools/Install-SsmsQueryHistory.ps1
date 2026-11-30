<#
.SYNOPSIS
    Nainstaluje rozšíření SSMS Query History do SQL Server Management Studio 21 / 22.

.DESCRIPTION
    SSMS neumí instalovat .vsix přes VSIXInstaller, rozšíření se proto rozbalí přímo do
    <SSMS>\Common7\IDE\Extensions\SsmsQueryHistory. Skript si sám vyžádá administrátorská práva.

    Bezpečnost: skript běží se zvýšenými právy, proto
      * každou položku archivu ověří (žádné absolutní cesty, '..', ':' ani cíle mimo složku rozšíření),
      * zkontroluje, že VSIX je opravdu SSMS Query History (Identity Id v manifestu),
      * volitelně ověří SHA-256 otisk (-ExpectedSha256),
      * rozbalí vše nejdřív do dočasné složky a stávající instalaci nahradí až po úspěšné validaci
        (při chybě se původní instalace vrátí zpět).
    Instalujte jen VSIX, který jste sami sestavili nebo jehož otisk znáte.

.PARAMETER VsixPath
    Cesta k .vsix. Výchozí: src\SsmsQueryHistory\bin\<Configuration>\SsmsQueryHistory.vsix

.PARAMETER Configuration
    Release (výchozí) nebo Debug – použije se, pokud není zadán VsixPath.

.PARAMETER SsmsPath
    Kořen instalace SSMS (složka obsahující Common7). Když není zadán, nainstaluje se do všech nalezených SSMS 21+.

.PARAMETER ExpectedSha256
    Očekávaný SHA-256 otisk souboru .vsix (hex). Pokud se neshoduje, instalace se zastaví.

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
    [string] $SsmsPath,
    [string] $ExpectedSha256
)

$ErrorActionPreference = 'Stop'
$ExtensionFolderName = 'SsmsQueryHistory'
$ExpectedIdentityId = 'SsmsQueryHistory.3036CA1E-F572-4635-8F66-184F99A589E9'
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

function Get-SafeEntryPath {
    <# Vrátí plnou cílovou cestu položky archivu, nebo vyhodí výjimku, pokud by mířila mimo $Root. #>
    param([string] $Root, [string] $EntryName)

    $relative = $EntryName -replace '/', '\'
    if ([string]::IsNullOrWhiteSpace($relative) -or
        $relative.StartsWith('\') -or
        $relative.Contains(':') -or
        [IO.Path]::IsPathRooted($relative) -or
        ($relative.Split('\') -contains '..')) {
        throw "VSIX obsahuje nepovolenou cestu: '$EntryName'"
    }

    $rootFull = [IO.Path]::GetFullPath($Root).TrimEnd('\') + '\'
    $full = [IO.Path]::GetFullPath((Join-Path $rootFull $relative))
    if (-not $full.StartsWith($rootFull, [StringComparison]::OrdinalIgnoreCase)) {
        throw "VSIX obsahuje cestu mimo cílovou složku: '$EntryName'"
    }
    return $full
}

function Expand-VsixSafely {
    param([string] $Vsix, [string] $Destination)

    New-Item -ItemType Directory -Path $Destination -Force | Out-Null
    $zip = [IO.Compression.ZipFile]::OpenRead($Vsix)
    try {
        foreach ($entry in $zip.Entries) {
            if ([string]::IsNullOrEmpty($entry.Name)) { continue }   # adresář
            if ($entry.FullName -eq '[Content_Types].xml') { continue }

            $target = Get-SafeEntryPath -Root $Destination -EntryName $entry.FullName
            New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
            # Bez přepisu – duplicitní položka v archivu je chyba.
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $false)
        }
    }
    finally {
        $zip.Dispose()
    }
}

function Test-ExtensionPayload {
    param([string] $Folder)

    $manifestPath = Join-Path $Folder 'extension.vsixmanifest'
    if (-not (Test-Path $manifestPath)) { throw 'VSIX neobsahuje extension.vsixmanifest.' }

    [xml] $manifest = Get-Content -Path $manifestPath -Raw
    $ns = New-Object Xml.XmlNamespaceManager $manifest.NameTable
    $ns.AddNamespace('v', 'http://schemas.microsoft.com/developer/vsx-schema/2011')
    $identity = $manifest.SelectSingleNode('/v:PackageManifest/v:Metadata/v:Identity', $ns)
    if (-not $identity -or $identity.GetAttribute('Id') -ne $ExpectedIdentityId) {
        throw "VSIX není rozšíření SSMS Query History (očekávané Identity Id '$ExpectedIdentityId')."
    }

    foreach ($required in @('SsmsQueryHistory.dll', 'SsmsQueryHistory.pkgdef')) {
        if (-not (Test-Path (Join-Path $Folder $required))) { throw "VSIX neobsahuje $required." }
    }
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
    if ($ExpectedSha256) { $arguments += @('-ExpectedSha256', $ExpectedSha256) }
    $process = Start-Process -FilePath 'powershell.exe' -ArgumentList $arguments -Verb RunAs -Wait -PassThru
    exit $process.ExitCode
}

# --- ověření balíčku (jednou, před zásahem do SSMS) ------------------------
$hash = (Get-FileHash -Path $VsixPath -Algorithm SHA256).Hash
Write-Host "VSIX: $VsixPath"
Write-Host "SHA-256: $hash"
if ($ExpectedSha256 -and ($hash -ine $ExpectedSha256.Trim())) {
    throw "SHA-256 otisk VSIX neodpovídá očekávané hodnotě $ExpectedSha256."
}

Add-Type -AssemblyName System.IO.Compression.FileSystem

$staging = Join-Path ([IO.Path]::GetTempPath()) ("SsmsQueryHistory-" + [Guid]::NewGuid().ToString('N'))
try {
    Expand-VsixSafely -Vsix $VsixPath -Destination $staging
    Test-ExtensionPayload -Folder $staging
}
catch {
    if (Test-Path $staging) { Remove-Item -Path $staging -Recurse -Force }
    throw
}

if (Get-Process -Name 'Ssms' -ErrorAction SilentlyContinue) {
    Write-Warning 'SSMS právě běží. Zavřete ho – jinak nepůjde nahradit načtenou knihovnu a rozšíření se načte až po restartu.'
}

try {
    foreach ($root in $targets) {
        $extensionsDir = Join-Path $root 'Common7\IDE\Extensions'
        if (-not (Test-Path $extensionsDir)) {
            Write-Warning "Přeskakuji '$root' – složka Common7\IDE\Extensions neexistuje."
            continue
        }

        $target = Join-Path $extensionsDir $ExtensionFolderName
        $backup = $null
        if (Test-Path $target) {
            $backup = Join-Path $extensionsDir ($ExtensionFolderName + '.backup-' + (Get-Date -Format 'yyyyMMddHHmmss'))
            Rename-Item -Path $target -NewName (Split-Path -Leaf $backup)
        }

        try {
            Copy-Item -Path $staging -Destination $target -Recurse
        }
        catch {
            if (Test-Path $target) { Remove-Item -Path $target -Recurse -Force -ErrorAction SilentlyContinue }
            if ($backup) { Rename-Item -Path $backup -NewName $ExtensionFolderName }
            throw
        }

        if ($backup) { Remove-Item -Path $backup -Recurse -Force }

        # Signál pro SSMS, že se má při příštím startu znovu načíst seznam rozšíření.
        Set-Content -Path (Join-Path $extensionsDir 'extensions.configurationchanged') -Value '' -Encoding Ascii

        Write-Host "Nainstalováno do: $target" -ForegroundColor Green
    }
}
finally {
    Remove-Item -Path $staging -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ''
Write-Host 'Hotovo. Restartujte SSMS a otevřete Tools → Historie dotazů (Ctrl+Shift+Alt+H).'

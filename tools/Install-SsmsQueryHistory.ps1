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
      * rozbalí vše nejdřív do dočasné složky v %ProgramData% s oprávněním jen pro Administrators a SYSTEM
        (ne do uživatelského %TEMP%), VSIX předem zkopíruje do této složky a otisk i rozbalení dělá z kopie,
      * na celé cestě kontroluje reparse pointy (junction, symlink) a v takovém případě instalaci zastaví,
      * stávající instalaci nahradí až po úspěšné validaci (při chybě se původní instalace vrátí zpět).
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

$AdminsSid = New-Object Security.Principal.SecurityIdentifier ([Security.Principal.WellKnownSidType]::BuiltinAdministratorsSid, $null)
$SystemSid = New-Object Security.Principal.SecurityIdentifier ([Security.Principal.WellKnownSidType]::LocalSystemSid, $null)
$TrustedInstallerSid = New-Object Security.Principal.SecurityIdentifier 'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464'

function Assert-NoReparsePoint {
    <# Vyhodí výjimku, pokud $Path nebo kterákoliv nadřazená složka (až po $StopAt včetně) je reparse point (junction, symlink, mount point). #>
    param([string] $Path, [string] $StopAt)

    $current = [IO.Path]::GetFullPath($Path)
    $stop = if ($StopAt) { [IO.Path]::GetFullPath($StopAt).TrimEnd('\') } else { $null }
    while ($current) {
        if (Test-Path -LiteralPath $current) {
            $attributes = [IO.File]::GetAttributes($current)
            if ($attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "Cesta '$current' je reparse point (junction/symlink) – instalace zastavena."
            }
        }
        if ($stop -and ($current.TrimEnd('\') -ieq $stop)) { break }
        $parent = [IO.Path]::GetDirectoryName($current)
        if (-not $parent -or $parent -eq $current) { break }
        $current = $parent
    }
}

function Assert-AdminOnlyAcl {
    <# Ověří, že do složky smí zapisovat jen Administrators, SYSTEM a TrustedInstaller a že nedědí oprávnění. #>
    param([string] $Path)

    $acl = Get-Acl -LiteralPath $Path
    if (-not $acl.AreAccessRulesProtected) { throw "Složka '$Path' dědí oprávnění – instalace zastavena." }

    $owner = $acl.GetOwner([Security.Principal.SecurityIdentifier])
    if (@($AdminsSid, $SystemSid) -notcontains $owner) { throw "Neočekávaný vlastník složky '$Path': $($acl.Owner)." }

    $writeRights = [Security.AccessControl.FileSystemRights]'WriteData, AppendData, WriteExtendedAttributes, WriteAttributes, Delete, DeleteSubdirectoriesAndFiles, ChangePermissions, TakeOwnership'
    foreach ($rule in $acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])) {
        if ($rule.AccessControlType -ne 'Allow') { continue }
        if (($rule.FileSystemRights -band $writeRights) -eq 0) { continue }
        if (@($AdminsSid, $SystemSid, $TrustedInstallerSid) -notcontains $rule.IdentityReference) {
            throw "Do složky '$Path' může zapisovat '$($rule.IdentityReference)' – instalace zastavena."
        }
    }
}

function New-ProtectedStagingFolder {
    <#
      Dočasná složka pro rozbalení: ne v uživatelském %TEMP% (kam může zapisovat neelevovaný proces),
      ale v %ProgramData% s oprávněním jen pro Administrators a SYSTEM, bez dědění. ACL se nastaví už při
      vytvoření (CreateDirectory s DirectorySecurity) a potom se ověří, stejně jako absence reparse pointů.
    #>
    $base = [Environment]::GetFolderPath([Environment+SpecialFolder]::CommonApplicationData)
    Assert-NoReparsePoint -Path $base

    $path = Join-Path $base ('SsmsQueryHistory-Install-' + [Guid]::NewGuid().ToString('N'))
    if (Test-Path -LiteralPath $path) { throw "Dočasná složka '$path' už existuje – instalace zastavena." }

    $security = New-Object Security.AccessControl.DirectorySecurity
    $security.SetAccessRuleProtection($true, $false)
    $inherit = [Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit'
    foreach ($sid in @($AdminsSid, $SystemSid)) {
        $rule = New-Object Security.AccessControl.FileSystemAccessRule($sid, [Security.AccessControl.FileSystemRights]::FullControl, $inherit, [Security.AccessControl.PropagationFlags]::None, [Security.AccessControl.AccessControlType]::Allow)
        $security.AddAccessRule($rule)
    }
    # Vlastník Administrators (elevovaný token to smí); Assert-AdminOnlyAcl níže vlastníka i tak ověří.
    $security.SetOwner($AdminsSid)

    # Složka vznikne rovnou s tímto ACL – žádné okno mezi vytvořením a nastavením oprávnění.
    if ($PSVersionTable.PSEdition -eq 'Core') {
        [IO.FileSystemAclExtensions]::Create((New-Object IO.DirectoryInfo $path), $security)
    }
    else {
        [IO.Directory]::CreateDirectory($path, $security) | Out-Null
    }
    Assert-NoReparsePoint -Path $path -StopAt $path
    Assert-AdminOnlyAcl -Path $path
    return $path
}

function Expand-VsixSafely {
    param([string] $Vsix, [string] $Destination)

    New-Item -ItemType Directory -Path $Destination | Out-Null
    Assert-NoReparsePoint -Path $Destination -StopAt $Destination

    $zip = [IO.Compression.ZipFile]::OpenRead($Vsix)
    try {
        foreach ($entry in $zip.Entries) {
            if ([string]::IsNullOrEmpty($entry.Name)) { continue }   # adresář
            if ($entry.FullName -eq '[Content_Types].xml') { continue }

            $target = Get-SafeEntryPath -Root $Destination -EntryName $entry.FullName
            $parent = Split-Path -Parent $target
            # Složky po jedné, s kontrolou reparse pointu na celé cestě od kořene stagingu.
            Assert-NoReparsePoint -Path $parent -StopAt $Destination
            if (-not (Test-Path -LiteralPath $parent)) {
                New-Item -ItemType Directory -Path $parent | Out-Null
                Assert-NoReparsePoint -Path $parent -StopAt $Destination
            }
            if (Test-Path -LiteralPath $target) { throw "VSIX obsahuje duplicitní položku '$($entry.FullName)'." }

            # Bez přepisu (CreateNew) – existující soubor ani odkaz se nepoužije.
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $false)
            Assert-NoReparsePoint -Path $target -StopAt $Destination
        }
    }
    finally {
        $zip.Dispose()
    }

    $links = Get-ChildItem -LiteralPath $Destination -Recurse -Force | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }
    if ($links) { throw "Rozbalený obsah obsahuje reparse point: $($links[0].FullName)" }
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

Add-Type -AssemblyName System.IO.Compression.FileSystem

# --- chráněný staging a ověření balíčku (před zásahem do SSMS) --------------
# VSIX se nejdřív zkopíruje do chráněné složky a otisk i rozbalení se dělají z této kopie,
# takže ho neelevovaný proces nemůže mezi kontrolou a použitím podvrhnout.
$stagingRoot = New-ProtectedStagingFolder
$staging = Join-Path $stagingRoot 'payload'
try {
    $stagedVsix = Join-Path $stagingRoot 'package.vsix'
    Copy-Item -LiteralPath $VsixPath -Destination $stagedVsix
    Assert-NoReparsePoint -Path $stagedVsix -StopAt $stagingRoot

    $hash = (Get-FileHash -LiteralPath $stagedVsix -Algorithm SHA256).Hash
    Write-Host "VSIX: $VsixPath"
    Write-Host "SHA-256: $hash"
    if ($ExpectedSha256 -and ($hash -ine $ExpectedSha256.Trim())) {
        throw "SHA-256 otisk VSIX neodpovídá očekávané hodnotě $ExpectedSha256."
    }

    Expand-VsixSafely -Vsix $stagedVsix -Destination $staging
    Test-ExtensionPayload -Folder $staging
}
catch {
    Remove-Item -LiteralPath $stagingRoot -Recurse -Force -ErrorAction SilentlyContinue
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

        Assert-NoReparsePoint -Path $extensionsDir
        $target = Join-Path $extensionsDir $ExtensionFolderName
        if (Test-Path -LiteralPath $target) { Assert-NoReparsePoint -Path $target -StopAt $target }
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
    Remove-Item -LiteralPath $stagingRoot -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ''
Write-Host 'Hotovo. Restartujte SSMS a otevřete Tools → Historie dotazů (Ctrl+Shift+Alt+H).'

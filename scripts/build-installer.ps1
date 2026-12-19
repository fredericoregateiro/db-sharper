#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Builds the branded Windows NSIS installer for DbSharper using db-sharper.parcel as the source of truth.

.DESCRIPTION
    1. Reads app metadata (name, version, company, signing config) from db-sharper/db-sharper.parcel.
    2. Publishes the app via `parcel step publish` (unless -NoBuild is specified).
    3. Generates exact install/uninstall NSIS file lists from the published output.
    4. Signs DbSharper.exe (unless -SkipSigning is specified).
    5. Compiles installer/windows/db-sharper.nsi with Parcel's bundled makensis.exe (or system NSIS).
    6. Signs the final setup executable (unless -SkipSigning is specified).

.EXAMPLE
    pwsh -File scripts/build-installer.ps1
    pwsh -File scripts/build-installer.ps1 -SkipSigning
    pwsh -File scripts/build-installer.ps1 -NoBuild -SkipSigning
#>
[CmdletBinding()]
param(
    [string]$Runtime = "win-x64",
    [string]$OutputDir = "",
    [switch]$NoBuild,
    [switch]$SkipSigning
)

$ErrorActionPreference = "Stop"

function Resolve-MsBuildProperty {
    param(
        [string]$CsprojPath,
        [string]$PropertyName,
        [string]$Fallback
    )
    if (Test-Path -LiteralPath $CsprojPath) {
        [xml]$xml = Get-Content -LiteralPath $CsprojPath -Raw
        foreach ($pg in $xml.Project.PropertyGroup) {
            $node = $pg.$PropertyName
            if ($node -and -not [string]::IsNullOrWhiteSpace("$node")) {
                return "$node".Trim()
            }
        }
    }
    return $Fallback
}

function Resolve-ParcelString {
    param(
        $Value,
        [string]$CsprojPath,
        [string]$Fallback = ""
    )
    if ($null -eq $Value) {
        return $Fallback
    }
    if ($Value -is [string]) {
        return $Value
    }
    if ($Value.PSObject.Properties["`$type"] -and $Value.'$type' -eq "msbuild" -and $Value.property) {
        return Resolve-MsBuildProperty -CsprojPath $CsprojPath -PropertyName $Value.property -Fallback $Fallback
    }
    return "$Value"
}

function ConvertTo-FourPartVersion {
    param([string]$Version)
    $clean = ($Version -split '[-+]')[0].Trim()
    $parts = @($clean -split '\.' | Where-Object { $_ -match '^\d+$' })
    while ($parts.Count -lt 4) {
        $parts += "0"
    }
    return ($parts[0..3] -join '.')
}

function Find-MakeNsis {
    $parcelToolsRoot = Join-Path $env:LOCALAPPDATA "AvaloniaUI\com.AvaloniaUI.Net.Parcel\Tools\avaloniaui.parcel.deps.nsis"
    if (Test-Path -LiteralPath $parcelToolsRoot) {
        $candidates = Get-ChildItem -LiteralPath $parcelToolsRoot -Directory |
            Sort-Object Name -Descending |
            ForEach-Object { Join-Path $_.FullName "tools\net8.0\win-x86\makensis.exe" } |
            Where-Object { Test-Path -LiteralPath $_ }
        if ($candidates) {
            return $candidates | Select-Object -First 1
        }
    }

    $cmd = Get-Command makensis -ErrorAction SilentlyContinue
    if ($cmd) {
        return $cmd.Source
    }

    $defaultPath = "C:\Program Files (x86)\NSIS\makensis.exe"
    if (Test-Path -LiteralPath $defaultPath) {
        return $defaultPath
    }

    throw "Could not find makensis.exe. Run 'parcel install-tools' or install NSIS."
}

function Find-SignTool {
    $cmd = Get-Command signtool -ErrorAction SilentlyContinue
    if ($cmd) {
        return $cmd.Source
    }

    $kitsBin = "C:\Program Files (x86)\Windows Kits\10\bin"
    if (Test-Path -LiteralPath $kitsBin) {
        $candidates = Get-ChildItem -LiteralPath $kitsBin -Filter "signtool.exe" -Recurse -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match '\\x64\\signtool\.exe$' } |
            Sort-Object FullName -Descending
        if ($candidates) {
            return $candidates[0].FullName
        }
    }

    throw "Could not find signtool.exe. Install the Windows SDK or pass -SkipSigning."
}

function Invoke-SignFile {
    param(
        [string]$SignToolPath,
        [string]$FilePath,
        [string]$CertName,
        [string]$TimestampServer,
        [bool]$UseLocalMachineStore
    )
    $signArgs = @("sign", "/fd", "SHA256", "/n", $CertName)
    if ($UseLocalMachineStore) {
        $signArgs += "/sm"
    }
    if (-not [string]::IsNullOrWhiteSpace($TimestampServer)) {
        $signArgs += @("/tr", $TimestampServer, "/td", "SHA256")
    }
    $signArgs += $FilePath

    Write-Host "Signing $FilePath ..." -ForegroundColor Cyan
    & $SignToolPath @signArgs
    if ($LASTEXITCODE -ne 0) {
        throw "signtool.exe failed with exit code $LASTEXITCODE for $FilePath"
    }
}

# ----------------------------------------------------------------------------
# Resolve Paths & Configuration
# ----------------------------------------------------------------------------
$repoRoot = Split-Path -Parent $PSScriptRoot
$appDir = Join-Path $repoRoot "db-sharper"
$parcelPath = Join-Path $appDir "db-sharper.parcel"
$csprojPath = Join-Path $appDir "db-sharper.csproj"
$nsiPath = Join-Path $repoRoot "installer\windows\db-sharper.nsi"

if (-not (Test-Path -LiteralPath $parcelPath)) {
    throw "Parcel configuration not found: $parcelPath"
}
if (-not (Test-Path -LiteralPath $nsiPath)) {
    throw "NSIS script not found: $nsiPath"
}

$parcel = Get-Content -LiteralPath $parcelPath -Raw | ConvertFrom-Json
$general = $parcel.GeneralSettings
$win32 = $parcel.Win32Settings

$appName = Resolve-ParcelString -Value $general.ApplicationName -CsprojPath $csprojPath -Fallback "DbSharper"
$appVersion = Resolve-ParcelString -Value $general.Version -CsprojPath $csprojPath -Fallback "1.0.0"
$appFileVersion = ConvertTo-FourPartVersion -Version $appVersion
$appCompany = Resolve-ParcelString -Value $general.Company -CsprojPath $csprojPath -Fallback "SolRIA Ideal Software Solutions LDA"
$assemblyName = Resolve-ParcelString -Value $general.AssemblyName -CsprojPath $csprojPath -Fallback "DbSharper"
$appExe = "$assemblyName.exe"
$appUrl = "https://github.com/fredericoregateiro/db-sharper"

$arch = switch -Regex ($Runtime) {
    "arm64$" { "arm64" }
    "x86$"   { "x86" }
    default  { "x64" }
}

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $appDir "bin\packages\Windows"
}
$OutputDir = [System.IO.Path]::GetFullPath($OutputDir)
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

$outputFile = Join-Path $OutputDir "$assemblyName.$arch.$appVersion.exe"
$publishDir = Join-Path $appDir "obj\installer-publish\$Runtime"
$workDir = Join-Path $appDir "obj\installer-work\$Runtime"
New-Item -ItemType Directory -Force -Path $workDir | Out-Null

Write-Host "=== Building $appName $appVersion ($Runtime) ===" -ForegroundColor Green
Write-Host "Company    : $appCompany"
Write-Host "PublishDir : $publishDir"
Write-Host "OutputFile : $outputFile"

# ----------------------------------------------------------------------------
# Step 1: Publish via Parcel
# ----------------------------------------------------------------------------
if (-not $NoBuild) {
    if (Test-Path -LiteralPath $publishDir) {
        Remove-Item -LiteralPath $publishDir -Recurse -Force
    }
    New-Item -ItemType Directory -Force -Path $publishDir | Out-Null

    Write-Host "`nRunning parcel step publish ..." -ForegroundColor Cyan
    & parcel step publish $publishDir -p $parcelPath -r $Runtime -w
    if ($LASTEXITCODE -ne 0) {
        throw "parcel step publish failed with exit code $LASTEXITCODE"
    }
}
elseif (-not (Test-Path -LiteralPath $publishDir)) {
    throw "-NoBuild was specified, but publish directory does not exist: $publishDir"
}

$exePath = Join-Path $publishDir $appExe
if (-not (Test-Path -LiteralPath $exePath)) {
    throw "Expected published executable not found: $exePath"
}

# ----------------------------------------------------------------------------
# Step 2: Sign application executable (before packaging)
# ----------------------------------------------------------------------------
$signingType = Resolve-ParcelString -Value $win32.SigningType -CsprojPath $csprojPath -Fallback "None"
$certName = Resolve-ParcelString -Value $win32.StoreCertificateName -CsprojPath $csprojPath -Fallback ""
$timestampServer = Resolve-ParcelString -Value $win32.SigningTimestampServer -CsprojPath $csprojPath -Fallback ""
$useLocalMachine = [string]::Equals((Resolve-ParcelString -Value $win32.UseLocalMachineCertificateStore -CsprojPath $csprojPath -Fallback "False"), "True", [StringComparison]::OrdinalIgnoreCase)

$shouldSign = (-not $SkipSigning) -and ($signingType -ne "None")
$signToolPath = $null
if ($shouldSign) {
    if ($signingType -eq "WindowsCertificateStore") {
        $signToolPath = Find-SignTool
        Invoke-SignFile -SignToolPath $signToolPath -FilePath $exePath -CertName $certName -TimestampServer $timestampServer -UseLocalMachineStore $useLocalMachine
    }
    else {
        Write-Host "`nSigning app via parcel step sign-win ..." -ForegroundColor Cyan
        & parcel step sign-win $publishDir $exePath -p $parcelPath -r $Runtime -w
        if ($LASTEXITCODE -ne 0) {
            throw "parcel step sign-win failed with exit code $LASTEXITCODE"
        }
    }
}

# ----------------------------------------------------------------------------
# Step 3: Generate exact NSIS install/uninstall file lists
# ----------------------------------------------------------------------------
$installFilesNsh = Join-Path $workDir "install-files.nsh"
$uninstallFilesNsh = Join-Path $workDir "uninstall-files.nsh"

$utf8Bom = [System.Text.UTF8Encoding]::new($true)
$allFiles = @(Get-ChildItem -LiteralPath $publishDir -File -Recurse | Sort-Object FullName)
if ($allFiles.Count -eq 0) {
    throw "No files found in publish directory: $publishDir"
}

$installLines = [System.Collections.Generic.List[string]]::new()
$installLines.Add("; Auto-generated by scripts/build-installer.ps1 — do not edit manually.")

$grouped = $allFiles | Group-Object {
    $relDir = [System.IO.Path]::GetRelativePath($publishDir, $_.DirectoryName)
    if ($relDir -eq ".") { "" } else { $relDir }
} | Sort-Object Name

foreach ($group in $grouped) {
    if ([string]::IsNullOrEmpty($group.Name)) {
        $installLines.Add('SetOutPath "$INSTDIR"')
    }
    else {
        $escapedDir = $group.Name.Replace('$', '$$')
        $installLines.Add("SetOutPath `"`$INSTDIR\$escapedDir`"")
    }
    foreach ($file in $group.Group) {
        $installLines.Add("File `"$($file.FullName)`"")
    }
}
[System.IO.File]::WriteAllLines($installFilesNsh, $installLines, $utf8Bom)

$uninstallLines = [System.Collections.Generic.List[string]]::new()
$uninstallLines.Add("; Auto-generated by scripts/build-installer.ps1 — do not edit manually.")
foreach ($file in $allFiles) {
    $relPath = [System.IO.Path]::GetRelativePath($publishDir, $file.FullName).Replace('$', '$$')
    $uninstallLines.Add("Delete `"`$INSTDIR\$relPath`"")
}
$allDirs = @(Get-ChildItem -LiteralPath $publishDir -Directory -Recurse | Sort-Object { $_.FullName.Length } -Descending)
foreach ($dir in $allDirs) {
    $relDir = [System.IO.Path]::GetRelativePath($publishDir, $dir.FullName).Replace('$', '$$')
    $uninstallLines.Add("RMDir `"`$INSTDIR\$relDir`"")
}
[System.IO.File]::WriteAllLines($uninstallFilesNsh, $uninstallLines, $utf8Bom)

# ----------------------------------------------------------------------------
# Step 4: Compile NSIS installer
# ----------------------------------------------------------------------------
$makensis = Find-MakeNsis
Write-Host "`nCompiling installer with $makensis ..." -ForegroundColor Cyan

$nsisArgs = @(
    "/V3",
    "/INPUTCHARSET", "UTF8",
    "/DAPP_NAME=$appName",
    "/DAPP_VERSION=$appVersion",
    "/DAPP_FILE_VERSION=$appFileVersion",
    "/DAPP_COMPANY=$appCompany",
    "/DAPP_EXE=$appExe",
    "/DAPP_URL=$appUrl",
    "/DPUBLISH_DIR=$publishDir",
    "/DINSTALL_FILES_NSH=$installFilesNsh",
    "/DUNINSTALL_FILES_NSH=$uninstallFilesNsh",
    "/DOUTPUT_FILE=$outputFile",
    $nsiPath
)

& $makensis @nsisArgs
if ($LASTEXITCODE -ne 0) {
    throw "makensis.exe failed with exit code $LASTEXITCODE"
}

if (-not (Test-Path -LiteralPath $outputFile)) {
    throw "Installer executable was not created: $outputFile"
}

# ----------------------------------------------------------------------------
# Step 5: Sign installer executable
# ----------------------------------------------------------------------------
if ($shouldSign) {
    if (-not $signToolPath) {
        $signToolPath = Find-SignTool
    }
    Invoke-SignFile -SignToolPath $signToolPath -FilePath $outputFile -CertName $certName -TimestampServer $timestampServer -UseLocalMachineStore $useLocalMachine
}

$sizeMb = [Math]::Round((Get-Item -LiteralPath $outputFile).Length / 1MB, 2)
$signStatus = if ($shouldSign) { "Signed ($certName)" } else { "Unsigned (-SkipSigning)" }

Write-Host "`n=== Installer Ready ===" -ForegroundColor Green
Write-Host "File    : $outputFile"
Write-Host "Files   : $($allFiles.Count) packaged file(s)"
Write-Host "Size    : $sizeMb MB"
Write-Host "Signing : $signStatus"

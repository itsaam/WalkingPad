#Requires -Version 7
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $PublishDir,
    [Parameter(Mandatory)]
    [string] $OutputDir,
    [Parameter(Mandatory)]
    [string] $ToolDir,
    [string] $AssetsDir = (Join-Path $PSScriptRoot '..\Assets')
)

$ErrorActionPreference = 'Stop'
$publishPath = (Resolve-Path -LiteralPath $PublishDir).Path
$assetsPath = (Resolve-Path -LiteralPath $AssetsDir).Path
$exePath = Join-Path $publishPath 'WalkingPad.exe'
if (-not (Test-Path -LiteralPath $exePath -PathType Leaf)) {
    throw "Le dossier de publication doit contenir WalkingPad.exe, publié en un seul fichier autonome win-x64."
}

$image = [System.Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead($exePath))
try {
    if ($image.PEHeaders.CoffHeader.Machine -ne [System.Reflection.PortableExecutable.Machine]::Amd64) {
        throw "WalkingPad.exe doit être un exécutable Windows x64."
    }
}
finally {
    $image.Dispose()
}

$fileInfo = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($exePath)
$appVersion = [version]::new($fileInfo.FileMajorPart, $fileInfo.FileMinorPart, $fileInfo.FileBuildPart)
if ($appVersion.Major -gt 255 -or $appVersion.Minor -gt 255 -or $appVersion.Build -gt 65535 -or $fileInfo.FilePrivatePart -ne 0) {
    throw "La version de WalkingPad.exe doit avoir trois champs compatibles avec Windows Installer."
}

# Keep rebuilds of the same version identifiable as the same Windows Installer product.
$versionText = $appVersion.ToString()
$identity = [Text.Encoding]::UTF8.GetBytes("WalkingPad Desktop/win-x64/$versionText")
$productCodeBytes = [Security.Cryptography.SHA256]::HashData($identity)
$productCode = [guid]::new([byte[]] $productCodeBytes[0..15])
$outputPath = (New-Item -ItemType Directory -Force -Path $OutputDir).FullName
$toolPath = (New-Item -ItemType Directory -Force -Path $ToolDir).FullName
$msiPath = Join-Path $outputPath 'WalkingPad-win-x64.msi'
$wixExe = Join-Path $toolPath 'wix.exe'
$wixVersion = '5.0.2'
$uiExtension = "WixToolset.UI.wixext/$wixVersion"

if (-not (Test-Path -LiteralPath $wixExe -PathType Leaf)) {
    dotnet tool install wix --tool-path $toolPath --version $wixVersion --allow-roll-forward
    if ($LASTEXITCODE -ne 0) { throw "L’installation de WiX a échoué ($LASTEXITCODE)." }
}

Push-Location -LiteralPath $toolPath
try {
    $extensions = & $wixExe extension list
    if ($LASTEXITCODE -ne 0) { throw "La vérification des extensions WiX a échoué ($LASTEXITCODE)." }
    if (($extensions -join "`n") -notmatch 'WixToolset\.UI\.wixext\s+5\.0\.2\b') {
        & $wixExe extension add $uiExtension
        if ($LASTEXITCODE -ne 0) { throw "L’installation de l’extension d’interface WiX a échoué ($LASTEXITCODE)." }
    }

    $buildArgs = @(
        'build', '-arch', 'x64', '-culture', 'fr-fr',
        '-ext', $uiExtension,
        '-d', "Version=$versionText",
        '-d', "ProductCode=$productCode",
        '-d', "PublishDir=$publishPath",
        '-d', "AssetsDir=$assetsPath",
        '-pdbtype', 'none',
        '-o', $msiPath,
        (Join-Path $PSScriptRoot 'WalkingPad.wxs')
    )
    & $wixExe @buildArgs
    if ($LASTEXITCODE -ne 0) { throw "La compilation du MSI a échoué ($LASTEXITCODE)." }
}
finally {
    Pop-Location
}

Get-Item -LiteralPath $msiPath

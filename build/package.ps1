# BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
<#
.SYNOPSIS
  Builds the Windows installer for BerthPaisa.

.DESCRIPTION
  1. Runs the full test suite (skip with -SkipTests).
  2. Publishes the app self-contained for the chosen runtime (Release, ReadyToRun).
  3. Packs it with Velopack (pinned in dotnet-tools.json): artifacts\releases\<PackageId>-win-Setup.exe,
     the full .nupkg (used for updates), a portable zip and the release index.
  4. With -UpdateBaseUrl and the release-signing key present, writes a signed update manifest (update.json) for the full package.

  Identity (name, package id, version, attribution) comes from Branding.props only.

.EXAMPLE
  ./build/package.ps1
  ./build/package.ps1 -Version 0.1.1 -SkipTests
  ./build/package.ps1 -UpdateBaseUrl https://updates.example.com/berthpaisa/
#>
param(
    [string]$Version,
    [string]$Runtime = "win-x64",
    [string]$OutputDir,
    [string]$UpdateBaseUrl,
    [string]$SigningKey = (Join-Path $env:USERPROFILE ".berthpaisa-release\update-signing-key.p8"),
    [string]$SigningKeyId = "bp-release-2026-1",
    [switch]$SkipTests
)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    [xml]$brand = Get-Content (Join-Path $root "Branding.props")
    $pg = $brand.Project.PropertyGroup
    if (-not $Version) { $Version = $pg.BrandVersion }
    $packId = $pg.BrandPackageId
    $title = $pg.BrandAppName
    $authors = ($pg.BrandCreatorLine -replace '^Created by ', '')
    Write-Host "Packaging $title $Version ($packId, $Runtime)"

    if (-not $SkipTests) {
        dotnet test BerthPaisa.slnx -c Release --blame-hang-timeout 10m
        if ($LASTEXITCODE -ne 0) { throw "Tests failed; not packaging." }
    }

    $publish = Join-Path $root "artifacts\publish\$Version\$Runtime"
    $releases = if ($OutputDir) { [IO.Path]::GetFullPath($OutputDir) } else { Join-Path $root "artifacts\releases" }
    if (Test-Path $publish) { Remove-Item -Recurse -Force $publish }
    New-Item -ItemType Directory -Force $releases | Out-Null

    dotnet publish src\BerthPaisa.App\BerthPaisa.App.csproj -c Release -r $Runtime --self-contained true `
        -p:BrandVersion=$Version -p:PublishReadyToRun=true -o $publish
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }
    if (-not (Test-Path (Join-Path $publish "BerthPaisa.exe"))) { throw "Published output has no BerthPaisa.exe." }

    dotnet tool restore | Out-Null
    $notes = Join-Path $root "docs\RELEASE_NOTES.md"
    $packArgs = @("vpk", "pack", "--packId", $packId, "--packVersion", $Version, "--packDir", $publish, "--mainExe", "BerthPaisa.exe",
        "--packTitle", $title, "--packAuthors", $authors, "--icon", (Join-Path $root "src\BerthPaisa.App\Assets\berthpaisa.ico"),
        "--outputDir", $releases, "--runtime", $Runtime, "--shortcuts", "Desktop,StartMenuRoot", "--skip-updates", "--yes")
    if (Test-Path $notes) { $packArgs += @("--releaseNotes", $notes) }
    & dotnet @packArgs
    if ($LASTEXITCODE -ne 0) { throw "vpk pack failed." }

    $full = Join-Path $releases "$packId-$Version-full.nupkg"
    if (-not (Test-Path $full)) { throw "Velopack did not produce $full." }

    if ($UpdateBaseUrl) {
        if (-not (Test-Path $SigningKey)) { throw "Release-signing key not found at $SigningKey; can't sign the update manifest." }
        $url = $UpdateBaseUrl.TrimEnd('/') + "/" + (Split-Path $full -Leaf)
        $envelope = dotnet run --project tools\BerthPaisa.ReleaseTool -c Release -- sign $SigningKey $SigningKeyId $full $Version $url "BerthPaisa $Version"
        if ($LASTEXITCODE -ne 0) { throw "Signing the update manifest failed." }
        Set-Content -Encoding utf8 -Path (Join-Path $releases "update.json") -Value ($envelope | Select-Object -Last 1)
        Write-Host "Signed update manifest: $(Join-Path $releases 'update.json') (package URL $url)"
    }

    Write-Host ""
    Write-Host "Artifacts in $releases"
    Get-ChildItem $releases | Where-Object { $_.Name -like "*$Version*" -or $_.Name -like "*Setup*" -or $_.Name -like "releases.*" } |
        ForEach-Object { "  {0,-50} {1,12:N0} bytes" -f $_.Name, $_.Length }
}
finally { Pop-Location }

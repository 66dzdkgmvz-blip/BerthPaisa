# BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
<#
.SYNOPSIS
  Verifies the packaged installer end to end on this machine: install, launch, encrypted data round trip across processes,
  upgrade (in-app update path and installer-over-install), and uninstall leaving user data in place.

.DESCRIPTION
  Uses only temporary data folders (BERTHPAISA_DATA_ROOT and --self-test directories under %TEMP%). Refuses to run if
  BerthPaisa is already installed or a real data folder exists, so it never touches a real installation or real records.
  Prints a PASS/FAIL table and exits 1 on any failure.

.EXAMPLE
  ./build/verify-install.ps1 -Setup artifacts\releases\BerthPaisaApp-win-Setup.exe -UpgradePackage artifacts\upgrade-test\BerthPaisaApp-0.1.1-full.nupkg -UpgradeVersion 0.1.1
#>
param(
    [Parameter(Mandatory)] [string]$Setup,
    [string]$UpgradePackage,
    [string]$UpgradeVersion,
    [string]$UpgradeSetup
)
$ErrorActionPreference = "Stop"
$results = [System.Collections.Generic.List[object]]::new()
function Check([string]$name, [bool]$ok, [string]$detail = "") { $results.Add([pscustomobject]@{ Check = $name; Result = $(if ($ok) { "PASS" } else { "FAIL" }); Detail = $detail }) }

[xml]$brand = Get-Content (Join-Path (Split-Path $PSScriptRoot -Parent) "Branding.props")
$packId = $brand.Project.PropertyGroup.BrandPackageId
$dataFolder = $brand.Project.PropertyGroup.BrandDataFolderName
$version = $brand.Project.PropertyGroup.BrandVersion
$inst = Join-Path $env:LOCALAPPDATA $packId
$realData = Join-Path $env:LOCALAPPDATA $dataFolder
if (Test-Path $inst) { throw "$packId is already installed at $inst. Uninstall it first; this script won't modify a real installation." }
if (Test-Path $realData) { throw "A data folder exists at $realData. This script won't run where real data might be." }

$work = Join-Path $env:TEMP ("bp-verify-" + [guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory -Force $work | Out-Null
$env:BERTHPAISA_DATA_ROOT = Join-Path $work "gui-data"
$exe = Join-Path $inst "current\BerthPaisa.exe"
$selftest = Join-Path $work "selftest"

function SelfTest([string]$dir, [string]$phase) {
    $p = Start-Process -FilePath $exe -ArgumentList "--self-test", $dir, $phase -PassThru -Wait
    $text = if (Test-Path "$dir\selftest-result.txt") { (Get-Content "$dir\selftest-result.txt") -join " | " } else { "no result file" }
    return @{ Ok = ($p.ExitCode -eq 0 -and $text -like "*RESULT: PASS*"); Text = $text }
}

try {
    # ---- Install ----
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $p = Start-Process -FilePath $Setup -ArgumentList "--silent", "--log", "$work\setup.log" -PassThru -Wait
    Check "Silent install" ($p.ExitCode -eq 0 -and (Test-Path $exe)) "exit $($p.ExitCode), $([math]::Round($sw.Elapsed.TotalSeconds, 1)) s"
    $vi = (Get-Item $exe).VersionInfo
    Check "Installed version and attribution" ($vi.ProductVersion -eq $version -and $vi.LegalCopyright -like "*VP 2026*") "$($vi.ProductVersion), $($vi.LegalCopyright)"
    $reg = Get-ItemProperty HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\* -ErrorAction SilentlyContinue | Where-Object { $_.InstallLocation -eq $inst }
    Check "Uninstall entry registered" ($null -ne $reg) "$($reg.DisplayName) $($reg.DisplayVersion), publisher $($reg.Publisher)"
    Check "Start menu shortcut" (Test-Path ([Environment]::GetFolderPath("Programs") + "\BerthPaisa.lnk"))

    # ---- Launch the GUI ----
    $times = foreach ($i in 1..3) {
        $sw.Restart()
        $g = Start-Process -FilePath $exe -PassThru
        while ($sw.Elapsed.TotalSeconds -lt 30) { $g.Refresh(); if ($g.MainWindowHandle -ne 0) { break }; Start-Sleep -Milliseconds 25 }
        $ms = $sw.Elapsed.TotalMilliseconds
        Start-Sleep -Milliseconds 700
        $alive = -not $g.HasExited
        $null = $g.CloseMainWindow()
        $exited = $g.WaitForExit(10000)
        if (-not $exited) { $g.Kill() }
        [pscustomobject]@{ Ms = $ms; Alive = $alive; Clean = $exited -and $g.ExitCode -eq 0 }
    }
    Check "App window opens (cold start < 2 s)" (($times | Where-Object { $_.Alive -and $_.Ms -lt 2000 }).Count -eq 3) (($times | ForEach-Object { "{0:0} ms" -f $_.Ms }) -join ", ")
    Check "App closes cleanly" (($times | Where-Object Clean).Count -eq 3)
    Check "App used the redirected data folder only" ((Test-Path "$env:BERTHPAISA_DATA_ROOT\logs") -and -not (Test-Path $realData))

    # ---- Encrypted data across processes ----
    $w = SelfTest $selftest "write"; Check "Self-test write (encrypted workspace, no plaintext on disk)" $w.Ok $w.Text
    $r = SelfTest $selftest "read"; Check "Self-test read in a new process (persistence, wrong password rejected)" $r.Ok $r.Text

    # ---- Upgrade through the update path ----
    if ($UpgradePackage) {
        $p = Start-Process -FilePath "$inst\Update.exe" -ArgumentList "apply", "--silent", "--norestart", "--package", "`"$((Resolve-Path $UpgradePackage).Path)`"" -PassThru -Wait
        $now = (Get-Item $exe).VersionInfo.ProductVersion
        Check "Update applied" ($p.ExitCode -eq 0 -and (!$UpgradeVersion -or $now -eq $UpgradeVersion)) "exit $($p.ExitCode), now $now"
        $r = SelfTest $selftest "read"; Check "Data intact after update" $r.Ok $r.Text
    }
    if ($UpgradeSetup) {
        $p = Start-Process -FilePath $UpgradeSetup -ArgumentList "--silent" -PassThru -Wait
        Check "Installer over existing install" ($p.ExitCode -eq 0) "exit $($p.ExitCode), now $((Get-Item $exe).VersionInfo.ProductVersion)"
        $r = SelfTest $selftest "read"; Check "Data intact after reinstall" $r.Ok $r.Text
    }

    # ---- Uninstall ----
    New-Item -ItemType Directory -Force (Join-Path $realData "Data") | Out-Null
    Set-Content (Join-Path $realData "Data\uninstall-sentinel.txt") "must survive uninstall"
    $p = Start-Process -FilePath "$inst\Update.exe" -ArgumentList "uninstall", "--silent" -PassThru -Wait
    Start-Sleep -Seconds 6   # Velopack removes the install folder a few seconds after exiting
    Check "Uninstall removes the app" ($p.ExitCode -eq 0 -and -not (Test-Path $exe)) "exit $($p.ExitCode); install folder present: $(Test-Path $inst)"
    Check "Uninstall removes shortcuts and registry entry" (-not (Test-Path ([Environment]::GetFolderPath("Programs") + "\BerthPaisa.lnk")) -and
        -not (Get-ItemProperty HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\* -ErrorAction SilentlyContinue | Where-Object { $_.InstallLocation -eq $inst }))
    Check "Uninstall leaves the data folder" (Test-Path (Join-Path $realData "Data\uninstall-sentinel.txt"))
    Check "Uninstall leaves workspaces" (Test-Path "$selftest\workspaces")
}
finally {
    # Remove only what this script created.
    $sentinel = Join-Path $realData "Data\uninstall-sentinel.txt"
    if ((Test-Path $sentinel) -and (Get-ChildItem $realData -Recurse -File).Count -eq 1) { Remove-Item -Recurse -Force $realData }
    Remove-Item Env:\BERTHPAISA_DATA_ROOT -ErrorAction SilentlyContinue
}

$results | Format-Table -AutoSize -Wrap
"Work folder (self-test data and logs): $work"
if ($results | Where-Object Result -eq "FAIL") { exit 1 }

<#
.SYNOPSIS
Builds the mod and packages it as dist/electrical-overhaul-automation-<version>.zip, holding one folder to extract into the
game's Mods folder. With -Publish it also creates the GitHub release for that version.

The build needs the game's assemblies in refs/, so this runs on a machine with the game installed and cannot
run on a hosted build server.
#>
param([switch]$Publish)

$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot)

function Invoke-Checked([string]$what, [scriptblock]$command) {
    & $command
    if ($LASTEXITCODE -ne 0) { throw "$what failed (exit code $LASTEXITCODE)." }
}

$toml = Get-Content mod/mod.toml -Raw
if ($toml -notmatch '(?m)^version\s*=\s*"(\d+\.\d+\.\d+)"') { throw 'mod/mod.toml has no version = "MAJOR.MINOR.PATCH" line.' }
$version = $Matches[1]
if ((Get-Content src/TorpediaElectricalOverhaul.Automation/TorpediaElectricalOverhaul.Automation.csproj -Raw) -notmatch "<Version>$([regex]::Escape($version))</Version>") {
    throw "TorpediaElectricalOverhaul.Automation.csproj does not carry version $version from mod/mod.toml."
}

# A preview is released as <version>-preview.<N>.
$preview = $toml -match '(?m)^mod_version_preview\s*=\s*(\d+)'
$release = if ($preview) { "$version-preview.$($Matches[1])" } else { $version }

if ($Publish) {
    if (git status --porcelain) { throw 'The working tree has uncommitted changes. Commit or stash them first.' }
    git fetch --quiet origin
    if ($LASTEXITCODE -ne 0) { throw 'git fetch failed.' }
    if ((git rev-parse HEAD) -ne (git rev-parse '@{upstream}')) { throw 'HEAD is not the same commit as its upstream branch. Push or pull first.' }
    $tag = git ls-remote --tags origin "refs/tags/$release"
    if ($LASTEXITCODE -ne 0) { throw 'git ls-remote failed.' }
    if ($tag -and ($tag -split '\s')[0] -ne (git rev-parse HEAD)) { throw "Tag $release on origin points at another commit." }
}

# The build copies the mod's assembly into its Code folder; start empty so nothing stale is packaged.
if (Test-Path mod/Code) { Remove-Item mod/Code -Recurse -Force }
Invoke-Checked 'Build' { dotnet build -c Release }
if (Select-String -Path mod/Code/TorpediaElectricalOverhaul.Automation.dll -Pattern 'eostate' -Quiet) { throw 'The built mod contains the in-game test commands.' }
Invoke-Checked 'Tests' { dotnet test -c Release --no-build }

if (Test-Path dist) { Remove-Item dist -Recurse -Force }
$stage = 'dist/ElectricalOverhaulAutomation'
$assets = @("dist/electrical-overhaul-automation-$release.zip")
New-Item -ItemType Directory $stage | Out-Null
Copy-Item mod/* $stage -Recurse
Copy-Item LICENSE, README.md $stage
Compress-Archive -Path $stage -DestinationPath $assets[0]
Write-Host "Packaged $($assets -join ', ')"

if ($Publish) {
    $prerelease = if ($preview) { '--prerelease' }
    Invoke-Checked 'Release' { gh release create $release $assets --title "Torpedia Electrical Overhaul - Automation $release" --generate-notes $prerelease }
}

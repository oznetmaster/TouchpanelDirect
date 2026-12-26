# Copyright (c) 2026 Neil Colvin. See LICENSE.
param(
    [Parameter(Mandatory)][string]$Destination,
    [string]$Repository=(Join-Path $PSScriptRoot '../../CrestronHomeDevTools')
)
$ErrorActionPreference='Stop'
[xml]$pins=Get-Content -LiteralPath "$PSScriptRoot/../Directory.Packages.props" -Raw
$pin=$pins.Project.ItemGroup.PackageVersion | Where-Object Include -eq 'CrestronHomeDevTools'
$version=$pins.Project.PropertyGroup.DevToolsVersion
if($pin.Version -cne '[$(DevToolsVersion)]' -or $version -notmatch '^\d+\.\d+\.\d+$'){throw 'Expected exact DevTools pin'}
$commit=$pins.Project.PropertyGroup.DevToolsReleaseCommit
if($version -notmatch '^\d+\.\d+\.\d+$' -or $commit -notmatch '^[a-f0-9]{40}$'){throw 'Invalid DevTools release pin.'}
$actual=git -C $Repository rev-list -n 1 "v$version"
if($LASTEXITCODE -or $actual -ne $commit){throw "The local DevTools tag v$version must match the NuGet release commit."}
$path=(New-Item -ItemType Directory -Path $Destination).FullName
$archive=Join-Path $path 'notices.zip'
$files='dependency_notices.py','build_help.py','package_help.py','render_help.py' | ForEach-Object { "tools/submission/$_" }
git -C $Repository archive --format=zip "--output=$archive" $commit -- LICENSE @files
if($LASTEXITCODE){throw "Unable to extract the DevTools $version notice utilities."}
Expand-Archive -LiteralPath $archive -DestinationPath $path
return (Get-Item -LiteralPath "$path/tools/submission/dependency_notices.py").FullName

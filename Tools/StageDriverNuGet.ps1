# Copyright (c) 2026 Neil Colvin. See LICENSE.
#Requires -Version 7.4
# Stage only. The release owner publishes the exact verified files separately.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Directory)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$dir = (Resolve-Path -LiteralPath $Directory).Path
$id = 'CrestronHomeDriver.NeilColvin.TouchpanelDirect'
$version = '1.1.0-rc.1'
& "$PSScriptRoot/Assert-ReleaseChangelog.ps1" -Path "$root/CHANGELOG.md" -Version $version
$repo = 'https://github.com/oznetmaster/TouchpanelDirect'
$release = "$repo/releases/download/v$version"
$commit = git -C $root rev-parse HEAD
if ($LASTEXITCODE -or $commit -cnotmatch '^[0-9a-f]{40}$') { throw 'Expected a Git checkout.' }
if (git -C $root status --porcelain) { throw 'Use a clean release checkout.' }
$pkg = 'TouchpanelDirect.pkg'
$hash = '1f4889bf7e3557b731df2f7a559b0fd330779ddf36f0777437abd5cb28781c68'
if ((Get-FileHash "$dir/$pkg").Hash -ne $hash) { throw 'Driver differs from the verified SDK 29 release.' }
$kits = [ordered]@{
    'Windows x64' = "TouchpanelDirect-$version-win-x64-unsigned.zip"
    'Mac with Apple silicon' = "TouchpanelDirect-$version-osx-arm64-adhoc.zip"
    'Mac with Intel processor' = "TouchpanelDirect-$version-osx-x64-adhoc.zip"
}
function Get-EntryDigest($zip, $name) {
    $entries = @($zip.Entries | Where-Object FullName -CEQ $name)
    if ($entries.Count -ne 1) { throw "Expected exactly one $name" }
    $stream = $entries[0].Open()
    try { return (Get-FileHash -InputStream $stream).Hash } finally { $stream.Dispose() }
}
$links = foreach ($item in $kits.GetEnumerator()) {
    $zip = [IO.Compression.ZipFile]::OpenRead((Join-Path $dir $item.Value))
    try {
        $base = 'Touchpanel Direct'
        $runtime = if ($item.Key -like 'Mac*') { 'Touchpanel Direct.app/Contents/Resources/runtime' } else { 'Installer' }
        if ((Get-EntryDigest $zip "$base/$runtime/$pkg") -ne $hash) { throw 'Different driver in kit.' }
        if ((Get-EntryDigest $zip "$base/$runtime/Setup.html") -ne (Get-FileHash "$root/Installer/Setup.html").Hash) { throw 'Different installer page in kit.' }
        foreach ($doc in 'README.md','CHANGELOG.md','docs/ReleaseNotes.md','docs/GettingStarted.md','docs/LiveGrids.md','docs/PlatformTransition.md','docs/Installer.md') {
            if ((Get-EntryDigest $zip "$base/$doc") -ne (Get-FileHash "$root/$doc").Hash) { throw "Different $doc in kit." }
        }
    } finally { $zip.Dispose() }
    "- [$($item.Key) installer ZIP]($release/$($item.Value))"
}
$out = "$dir/$id.$version.nupkg"
if (Test-Path -LiteralPath $out) { throw 'Use a fresh directory for a new package.' }
$stage = New-Item -ItemType Directory -Path "$root/artifacts/nuget-$([guid]::NewGuid().ToString('N'))"
Copy-Item -LiteralPath "$dir/$pkg","$root/LICENSE","$root/CHANGELOG.md" -Destination $stage
$driver = [IO.Compression.ZipFile]::OpenRead("$dir/$pkg")
try {
    $reader = [IO.StreamReader]::new($driver.GetEntry('TouchpanelDirect.dat').Open())
    try { $d = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
    [IO.Compression.ZipFileExtensions]::ExtractToFile($driver.GetEntry('THIRD-PARTY-NOTICES.txt'), "$stage/THIRD-PARTY-NOTICES.txt")
} finally { $driver.Dispose() }
$manifest = [ordered]@{
    standardVersion='1.0'
    packageType='CrestronHomeDriver'
    driverPlatform='Crestron Home'
    payloadType='pkg'
    payloadFile=$pkg
    containsManagedDllPayload=$false
    packageId=$id
    packageVersion=$version
    displayName='Touchpanel Direct'
    vendor=$d.manufacturer
    driverCategory=$d.deviceType
    driverId=$d.driverId
    driverModel=$d.baseModel
    driverVersion=$d.driverVersion
    sdkVersion=$d.sdkVersion
    releaseChannel='rc'
    payloadSha256=$hash
    noticesSha256=(Get-FileHash "$stage/THIRD-PARTY-NOTICES.txt").Hash.ToLowerInvariant()
}
$manifest | ConvertTo-Json | Set-Content "$stage/crestron-driver-package.json" -Encoding utf8NoBOM
@"
# Touchpanel Direct for Crestron Home

Design a new VT Pro-e interface or migrate a familiar panel from SIMPL to Home. Both can share the same room programming. Our sample systems combine an existing project with new layouts, including Crestron Go on iPad.

This release candidate supports [live Apple TV and Roku grids]($repo/blob/v$version/docs/LiveGrids.md) with matching player drivers. The package contains the TouchpanelDirect.pkg platform driver for SDK 29. Use **Include prerelease** in a compatible Driver Feed Installer to find it. Installing the driver alone does not install the commissioning application.

## Get the installer

Choose one kit. Each includes this same driver, the local browser installer, handbook and examples.

$($links -join [Environment]::NewLine)

Compare the ZIP with [SHA256SUMS.txt]($release/SHA256SUMS.txt). Extract the whole folder. Windows requires ASP.NET Core Runtime 10 x64. Start **Start Touchpanel Direct.cmd** on Windows or **Touchpanel Direct.app** on Mac. The separate .pkg is for Home.

Windows binaries are unsigned. Mac apps are ad hoc signed without Apple notarisation. Native Intel Mac use remains unverified. Home-only residential touchpanels such as TSW-1070R cannot run these projects.

[First launch]($repo/blob/v$version/docs/GettingStarted.md) · [New project]($repo/blob/v$version/docs/FirstRoom.md) · [SIMPL migration]($repo/blob/v$version/docs/SimplToHome.md) · [Release notes]($repo/releases/tag/v$version) · [Licence]($repo/blob/v$version/LICENSE)
"@ | Set-Content "$stage/README.md" -Encoding utf8NoBOM
@"
<package>
  <metadata>
    <id>$id</id>
    <version>$version</version>
    <title>Touchpanel Direct for Crestron Home</title>
    <authors>Neil Colvin</authors>
    <license type="file">LICENSE</license>
    <readme>README.md</readme>
    <projectUrl>$repo</projectUrl>
    <description>Contains the final TouchpanelDirect.pkg Crestron Home driver payload for SDK 29. Use custom VT Pro-e projects and Crestron Go with Home. See the README for separate Windows and Mac installers.</description>
    <releaseNotes>$repo/releases/tag/v$version</releaseNotes>
    <copyright>Copyright © 2026 Neil Colvin</copyright>
    <tags>crestron crestron-home driver pkg touchpanel vt-pro-e platform</tags>
    <repository type="git" url="$repo" commit="$commit" />
    <packageTypes><packageType name="CrestronHomeDriver" /></packageTypes>
  </metadata>
  <files>
    <file src="$pkg" target="$pkg" />
    <file src="crestron-driver-package.json" target="crestron-driver-package.json" />
    <file src="README.md" target="README.md" />
    <file src="CHANGELOG.md" target="CHANGELOG.md" />
    <file src="LICENSE" target="LICENSE" />
    <file src="THIRD-PARTY-NOTICES.txt" target="THIRD-PARTY-NOTICES.txt" />
  </files>
</package>
"@ | Set-Content "$stage/$id.nuspec" -Encoding utf8NoBOM
Push-Location $root
try {
    dotnet pack "$stage/$id.nuspec" --output $stage
    if ($LASTEXITCODE) { throw 'NuGet pack failed.' }
} finally { Pop-Location }
$archive = [IO.Compression.ZipFile]::OpenRead("$stage/$id.$version.nupkg")
try {
    foreach ($file in $pkg,'crestron-driver-package.json','README.md','CHANGELOG.md','LICENSE','THIRD-PARTY-NOTICES.txt') {
        if ((Get-EntryDigest $archive $file) -ne (Get-FileHash "$stage/$file").Hash) { throw "NuGet changed $file." }
    }
    if (@($archive.Entries | Where-Object FullName -match '\.pkg$|\.dll$|\.exe$|^lib/').Count -ne 1) { throw 'Unexpected runtime payloads.' }
    $reader = [IO.StreamReader]::new($archive.GetEntry("$id.nuspec").Open())
    try { [xml]$spec = $reader.ReadToEnd() } finally { $reader.Dispose() }
    $meta = $spec.package.metadata
    if ($meta.id -cne $id -or $meta.version -cne $version -or $meta.repository.commit -cne $commit -or
        $meta.packageTypes.packageType.name -cne 'CrestronHomeDriver' -or $meta.dependencies) { throw 'NuGet metadata mismatch.' }
} finally { $archive.Dispose() }
Copy-Item -LiteralPath "$stage/$id.$version.nupkg" -Destination $out
"Verified $out"

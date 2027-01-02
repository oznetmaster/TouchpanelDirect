# Building Touchpanel Direct 1.1.0-rc.1

Mac packaging uses the Xcode command line tools and /usr/bin/python3. Before signing, the script assigns each architecture a build UUID derived from the host, installer, setup page and driver. This avoids sharing the stock .NET host UUID across unrelated apps. The packaged app needs no Python installation.

For this pre-release use the unsigned Windows staging path. For each Mac input use `bash Tools/SignMac.sh --prerelease INPUT.tar.gz SHA256` on macOS. Only distribute the verified pre-release ZIPs, the original driver, release notes and the combined checksums with explicit publication approval. Reserve the production signing instructions below for a separate final release checkout.

The product consists of the SDK 29 platform and room driver plus the local browser installer. Use a clean checkout at the same commit on each machine. Keep configuration, personal projects, certificates, developer tools and hardware traces outside source control.

## NuGet driver delivery

Use a clean release checkout and PowerShell 7.4 or later with the .NET 10 SDK. Before building the public driver candidate or installer kits, finalize the exact public version heading in CHANGELOG.md, removing any unreleased or unpublished status, and run `./Tools/Assert-ReleaseChangelog.ps1 -Path CHANGELOG.md -Version 1.1.0-rc.1` with the intended public version. The Windows and Mac release staging scripts and NuGet packaging repeat this check before creating their artifacts. Assemble the three verified release ZIPs and the original TouchpanelDirect.pkg in one new directory. Run `./Tools/StageDriverNuGet.ps1 -Directory $distribution`. The script checks the driver and installer page in each kit, creates a CrestronHomeDriver package and validates its contents. It never publishes.

The ID is `CrestronHomeDriver.NeilColvin.TouchpanelDirect` and the pre-release version is `1.1.0-rc.1`. The NuGet README links to the installer assets on the matching GitHub release. The release owner must use tag `v1.1.0-rc.1`, retain all three ZIP names, and include the standalone driver and combined `SHA256SUMS.txt`. Check the public links before pushing to NuGet with the approved publishing identity. Verify the downloaded package with **Include prerelease** in Driver Feed Installer.

## Reproduce the installer with the exact driver

Use Windows x64, PowerShell 7.4 or newer, Git and the .NET 10 SDK (tested with 10.0.405). Download the matching TouchpanelDirect.pkg separately. The installer packages this exact merged image. The driver digest also covers third-party notices and its licence.

```powershell
./Tools/ImportDriver.ps1 -Package C:/Downloads/TouchpanelDirect.pkg
dotnet restore Installer/TouchpanelDirect.csproj --locked-mode
dotnet build Installer/TouchpanelDirect.csproj -c Release --no-restore
node Tests/Browser.cjs
./Tools/StageProduction.ps1
```

The browser test uses Node and Edge. Set EDGE_EXE if Edge is elsewhere. If intentionally editing installer help, use -RefreshHandbook during development and review the generated handbook. The default packaging path checks it against the source. Record the staging path printed at the end and use it below. Confirm the ZIP digest and keep unsigned builds private pending a distribution decision.

```powershell
./Tools/TestProduction.ps1 -Stage $stage
./Tools/StageMacPreview.ps1 -ProductionStage $stage
```

The second command stages both release architectures. The unsigned tar files are intermediate build inputs. Without -ProductionStage this tool makes the old internal preview layout.

## Windows signing

Use a trusted code-signing identity with an accessible key in the Windows certificate store and a current Windows SDK. For the signed path, run StageProduction.ps1 with -Thumbprint and -TimestampServer (the provider's HTTPS RFC 3161 endpoint). Add -Store LocalMachine for a machine certificate. SignTool signs the first-party executable and assembly before computing digests. Check the timestamp and publisher after extraction, run TestProduction.ps1 on that same stage and repeat on a clean computer. Never commit key material.

## Mac signing

Use Xcode command line tools on macOS. Transfer the Mac tar inputs and SHA256SUMS.txt. Run shasum -a 256 -c SHA256SUMS.txt and compare with the originating machine. Use bash Tools/SignMac.sh --test INPUT SHA256 to check an architecture locally. Local signing has no publisher identity or Team ID and cannot test hardened runtime library validation. Only the matching native architecture runs the startup probe.

With release authorisation, use bash Tools/SignMac.sh --release INPUT SHA256 CERT_HASH NOTARY_PROFILE for each input. This sends the application to Apple. CERT_HASH selects the Developer ID Application identity and NOTARY_PROFILE refers to credentials already in Keychain. The script signs the nested binaries and app under one identity, enables the hardened runtime with the JIT entitlement, verifies, notarises, staples, checks Gatekeeper and verifies the final extracted ZIP. Check the final download on a separate Mac, including first launch, Keychain access after restart, backup and restore. Verify each supported CPU on hardware before claiming native testing.

## Build the driver from source

The original Windows build uses the .NET Framework 4.7.2 reference assemblies, Python 3, PowerShell, the SDK 29.0.10 DevKit and ProgramInterface NuGet packages in the user cache, and dotnet-ilrepack 2.0.48 installed with dotnet tool install dotnet-ilrepack --version 2.0.48 --tool-path Tools/merge16. The build script fetches and verifies ManifestUtil 29.0.10. Artwork processing uses SixLabors.ImageSharp 2.1.13 and System.Text.Encoding.CodePages 5.0.0. The build uses the local package cache when available and checks any downloaded archives against their pinned hashes. Include both licence files with the dependency notices. Use sibling checkouts of CrestronHomeDevTools (tag v1.37.0), SimpleWeather (build its net472 Release target first) and BuildAutomation (PublicDriverPackaging guard). See Platform/dependency-notices.json for the exact assembly hashes. Build in a separate clean tree with ./Platform/Build.ps1.

A fresh merge can have different assembly identifiers and container timestamps. Never substitute it for the approved package. For a new release review the new binary, notices, package verification and hardware results before changing the recorded hashes and version checks.

## Test from a clean checkout with the released driver

After importing the verified package, restore the SDK reference assemblies for the offline simulators. This step avoids rebuilding the driver. Use PowerShell 7 from the repository root.

```powershell
$ErrorActionPreference = 'Stop'
$tool = 'Platform/obj/manifest-29.0.10'
$zip = "$tool.zip"
New-Item -ItemType Directory -Force Platform/obj | Out-Null
if (!(Test-Path -LiteralPath $zip)) {
    Invoke-WebRequest 'https://api.nuget.org/v3-flatcontainer/crestron.devicedrivers.manifestutil/29.0.10/crestron.devicedrivers.manifestutil.29.0.10.nupkg' -OutFile $zip
}
if ((Get-FileHash $zip).Hash -ne 'ADD49EEA1403FAA47BE2FB14B7E0E142B121EA2655B0792E72B133C571BE0195') {
    throw 'ManifestUtil package hash mismatch'
}
Expand-Archive -LiteralPath $zip -DestinationPath $tool -Force
foreach ($suite in 'Commissioning','Gateways','PanelCommissioning') {
    $project = "Tests/$suite/$suite.csproj"
    dotnet restore $project --locked-mode
    if ($LASTEXITCODE) { throw "Restore failed for $suite" }
    dotnet build $project -c Release --no-restore
    if ($LASTEXITCODE) { throw "Build failed for $suite" }
    dotnet "Tests/$suite/bin/Release/net10.0/$suite.dll"
    if ($LASTEXITCODE) { throw "Test failed for $suite" }
}
```

The gateway and panel simulators require local TCP sockets, including port 49483. Run the suites sequentially and close any competing test listeners. The packaged driver is loaded inside the simulator process. If a local connection times out, record the launcher, port and failing step before retrying. Keep security protections enabled.

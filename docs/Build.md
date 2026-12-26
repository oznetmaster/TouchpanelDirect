# Building and signing Touchpanel Direct 1.0.0

The product consists of the SDK 29 platform and room driver plus the local browser installer. Use a clean checkout at the same commit on each machine. Keep configuration, personal projects, certificates, developer tools and hardware traces outside source control.

## Reproduce the installer with the exact driver

Use Windows x64, PowerShell 7.4 or newer, Git and the .NET 10 SDK (tested with 10.0.405). Download the matching TouchpanelDirect.pkg separately. The installer packages this exact merged image. The driver digest also covers third-party notices and its licence.

```powershell
./Tools/ImportDriver.ps1 -Package C:/Downloads/TouchpanelDirect.pkg
dotnet restore Installer/TouchpanelDirect.csproj --locked-mode
dotnet build Installer/TouchpanelDirect.csproj -c Release --no-restore
node Tests/Browser.cjs
./Tools/StageProduction.ps1
```

The browser test uses Node and Edge. Set EDGE_EXE if Edge is elsewhere. If intentionally editing installer help, use -RefreshHandbook during development and review the generated handbook. The default packaging path checks it against the source. Record the staging path printed at the end and use it below. Confirm the ZIP digest and keep unsigned candidates private pending a distribution decision.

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

The original Windows build uses the .NET Framework 4.7.2 reference assemblies, Python 3, PowerShell, the SDK 29.0.10 DevKit and ProgramInterface NuGet packages in the user cache, and dotnet-ilrepack 2.0.48 installed with dotnet tool install dotnet-ilrepack --version 2.0.48 --tool-path Tools/merge16. The build script fetches and verifies ManifestUtil 29.0.10. Use sibling checkouts of CrestronHomeDevTools (tag v1.37.0), SimpleWeather (build its net472 Release target first) and BuildAutomation (PublicDriverPackaging guard). See Platform/dependency-notices.json for the exact assembly hashes. Build in a separate clean tree with ./Platform/Build.ps1. Run the tests in Tests/Commissioning, Tests/Gateways and Tests/PanelCommissioning with dotnet run -c Release --project and the corresponding project path after restoring their locked dependencies.

A fresh merge can have different assembly identifiers and container timestamps. Never substitute it for the approved package. For a new release review the new binary, notices, package verification and hardware results before changing the recorded hashes and version checks.

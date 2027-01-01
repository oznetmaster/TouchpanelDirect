# Copyright (c) 2026 Neil Colvin. See LICENSE.
param([string]$Python='python',[string]$PackageRoot="$env:USERPROFILE/.nuget/packages")
$ErrorActionPreference='Stop'
$DevToolsRepository="$PSScriptRoot/../../CrestronHomeDevTools"
$PublicGuard="$PSScriptRoot/../../BuildAutomation/PublicDriverPackaging/Assert-PublicDriverArtifacts.ps1"
$tool="$PSScriptRoot/obj/manifest-29.0.10"
$zip="$tool.zip"
$null=New-Item -Type Directory -Force "$PSScriptRoot/obj"
if(!(Test-Path -LiteralPath $zip)){
    Invoke-WebRequest 'https://api.nuget.org/v3-flatcontainer/crestron.devicedrivers.manifestutil/29.0.10/crestron.devicedrivers.manifestutil.29.0.10.nupkg' -OutFile $zip
}
if((Get-FileHash $zip).Hash -ne 'ADD49EEA1403FAA47BE2FB14B7E0E142B121EA2655B0792E72B133C571BE0195'){throw 'ManifestUtil package hash mismatch'}
Expand-Archive -LiteralPath $zip -DestinationPath $tool -Force
$dev="$PackageRoot/crestron.devicedrivers.devkit/29.0.10/lib/net47"
$api="$PackageRoot/crestron.devicedrivers.programinterface/29.0.10/lib/net47"
$out=(New-Item -Type Directory "$PSScriptRoot/bin/$([guid]::NewGuid().ToString('N'))").FullName
$raw="$out/TouchpanelDirect.dll"
$pkg="$out/TouchpanelDirect.pkg"
$refs=@("$dev/Crestron.DeviceDrivers.SDK.dll","$api/Crestron.DeviceDrivers.EntityModel.dll","$api/Crestron.DeviceDrivers.API.dll")
$compilerArgs=@('/nologo','/target:library','/deterministic','/langversion:10',"/out:$raw","/resource:$PSScriptRoot/TouchpanelDirect.json,TouchpanelDirect.json")
$compilerArgs+=@($refs|ForEach-Object {"/reference:$_"})
$compilerArgs+=@("$PSScriptRoot/Platform.cs","$PSScriptRoot/Room.cs","$PSScriptRoot/RoomMap.cs")
$shared=$PSScriptRoot
$WeatherDir="$PSScriptRoot/../../SimpleWeather/SimpleWeather/bin/Release/net472"
$MergeDir="$PSScriptRoot/../Tools/merge16"
$compilerArgs+=@("$PSScriptRoot/ControlNotices.cs","$PSScriptRoot/PanelBridge.cs","$PSScriptRoot/MediaCoordinator.cs","$PSScriptRoot/../Media36/NowPlaying.cs","/reference:$WeatherDir/SimpleWeather.dll","/reference:System.Net.Http.dll","/reference:System.Runtime.Serialization.dll")
# Support a clean build without changing the installer package graph.
function Resolve-IconPackage([string]$Id,[string]$Version,[string]$Relative,[string]$Expected) {
    $file=Join-Path $PackageRoot "$Id/$Version/$Relative"
    if (Test-Path -LiteralPath $file) { return $file }
    $name="$Id.$Version"
    $archive="$PSScriptRoot/obj/$name.zip"
    if (!(Test-Path -LiteralPath $archive)) {
        Invoke-WebRequest "https://api.nuget.org/v3-flatcontainer/$Id/$Version/$name.nupkg" -OutFile $archive
    }
    if ((Get-FileHash -LiteralPath $archive).Hash -ne $Expected) { throw "$Id package hash mismatch" }
    Expand-Archive -LiteralPath $archive -DestinationPath "$PSScriptRoot/obj/$name" -Force
    return "$PSScriptRoot/obj/$name/$Relative"
}
$iconDeps=@((Resolve-IconPackage 'sixlabors.imagesharp' '2.1.13' 'lib/net472/SixLabors.ImageSharp.dll' '329DA52B952054DF0D120F3916C846D58791CD5DBCCE73FFAA47C868F726AC42'),(Resolve-IconPackage 'system.text.encoding.codepages' '5.0.0' 'lib/net461/System.Text.Encoding.CodePages.dll' '609E6326A9153E9FBA7C4CD25CE9B0D6C352772801E51C7B4C9D13ACD4BFC2AE'))
$compilerArgs+=@("$PSScriptRoot/RokuArtwork.cs","/reference:$($iconDeps[0])","/reference:System.Numerics.dll","/reference:$WeatherDir/System.Memory.dll")
$compilerArgs += @(Get-ChildItem -LiteralPath "$PSScriptRoot/Runtime" -Filter '*.cs' -File | Sort-Object Name | Select-Object -ExpandProperty FullName)
$fx='C:/Program Files (x86)/Reference Assemblies/Microsoft/Framework/.NETFramework/v4.7.2'
$compilerArgs+=@('mscorlib','System','System.Core','System.Xml'|ForEach-Object {"/reference:$_.dll"})
& dotnet exec "$env:ProgramFiles/dotnet/sdk/$(dotnet --version)/Roslyn/bincore/csc.dll" /nostdlib "/lib:$fx" @compilerArgs
if ($LASTEXITCODE) { throw "C# compilation failed ($LASTEXITCODE)." }
# SDK desktop runs accept C# 11 compiler metadata that fails to load on the MC4-R.
if([Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($raw)).Contains('RefSafetyRulesAttribute')){
    throw 'Compiler emitted RefSafetyRulesAttribute, unsupported by the hardware runtime.'
}
$review=Join-Path $out ('review-'+[guid]::NewGuid().ToString('N'))
$null=New-Item -Type Directory $review
$NoticesTool=& "$PSScriptRoot/../Tools/Resolve-NoticeTool.ps1" -Repository $DevToolsRepository -Destination "$review/DevTools"
$merge = Join-Path $out 'merge'
$null = New-Item -Type Directory -Force $merge
$deps = @(Get-ChildItem $WeatherDir -Filter *.dll | Where-Object {$_.Name -match '^(SimpleWeather|System\.|Microsoft\.Bcl\.|Hafner\.)'} |Select-Object -ExpandProperty FullName)
$libs = @($refs | ForEach-Object {"/lib:$(Split-Path $_)"} |Sort-Object -Unique)
Copy-Item $raw "$review/TouchpanelDirect.dll"
$inputs=@("$review/TouchpanelDirect.dll")+$deps+$iconDeps
$inputs|Set-Content "$review/merge_inputs.txt" -Encoding utf8NoBOM
$common=@('--manifest',"$shared/dependency-notices.json",'--driver-assembly',$inputs[0],'--merge-inputs',"$review/merge_inputs.txt",'--receipt',"$review/receipt.json")
& $Python -B $NoticesTool stage @common --include-directory $review
if ($LASTEXITCODE) { throw "Unreviewed merge inputs or notices" }
& "$MergeDir/ilrepack.exe" /internalize /allowdup /allowduplicateresources "/out:$merge/TouchpanelDirect.dll" "/lib:$WeatherDir" "/lib:$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319" @libs @inputs
if ($LASTEXITCODE) { throw "Merge failed" }
& pwsh -NoProfile -File "$shared/PatchMergedAssembly.ps1" -AssemblyPath "$merge/TouchpanelDirect.dll" -OutputPath "$out/TouchpanelDirect.dll" -MergeDir $MergeDir
if ($LASTEXITCODE) { throw "Patch failed" }
$assets = Join-Path $out 'IncludeInPkg'
$null = New-Item -ItemType Directory -Force $assets
Copy-Item -LiteralPath "$PSScriptRoot/LICENSE" -Destination $assets
Copy-Item -LiteralPath "$review/THIRD-PARTY-NOTICES.txt" -Destination $assets -Force
& dotnet exec --roll-forward LatestMajor "$tool\tools\net8.0\any\ManifestUtil.dll" -f "$out\TouchpanelDirect.dll" -o $out
if ($LASTEXITCODE) { throw "ManifestUtil failed ($LASTEXITCODE)." }

& $Python -B $NoticesTool verify @common --package $pkg --report "$review/verified.json"
if ($LASTEXITCODE) { throw "Missing or modified driver notices" }
$guardArgs=@{Path=$pkg}
if((Get-Command $PublicGuard).Parameters.ContainsKey('DriverLicensePath')){$guardArgs.DriverLicensePath="$PSScriptRoot/LICENSE"}
& $PublicGuard @guardArgs

# Check the actual merged release image as well as the project file list.
$bytes = [IO.File]::ReadAllBytes($raw)
foreach ($decoded in @([Text.Encoding]::ASCII.GetString($bytes),[Text.Encoding]::Unicode.GetString($bytes),[Text.Encoding]::Unicode.GetString($bytes,1,$bytes.Length-1))) {
    if ($decoded -match '192\.168\.8\.[0-9]+|OfficeDirect|OfficeTsrDirect|DockTrial|iPadBench|RawCapture|BenchInput|MasterBedroom|Lounge310|Lounge752') {
        throw "Site or legacy reference in merged driver: $($Matches[0])"
    }
}
$archive=[IO.Compression.ZipFile]::OpenRead($pkg)
try {
    foreach($item in @(@('LICENSE',"$PSScriptRoot/LICENSE"),@('TouchpanelDirect.dll',$raw))){
        $stream=$archive.GetEntry($item[0]).Open()
        try{if((Get-FileHash -InputStream $stream).Hash -ne (Get-FileHash $item[1]).Hash){throw 'Package content mismatch'}}finally{$stream.Dispose()}
    }
}finally{$archive.Dispose()}
$target="$PSScriptRoot/bin/verified"
$null=New-Item -Type Directory -Force $target
Copy-Item -LiteralPath $raw,$pkg,"$review/verified.json","$review/receipt.json" -Destination $target -Force
Get-FileHash "$target/TouchpanelDirect.pkg"|Format-List

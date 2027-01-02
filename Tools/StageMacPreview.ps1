# Copyright (c) 2026 Neil Colvin. See LICENSE.
# Internal inputs only. Optional release layout for SignMac.sh.
#Requires -Version 7.4
param([string]$ProductionStage)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
Set-Location $root
$prefix='mac-preview'
if($ProductionStage){
 & "$PSScriptRoot/Assert-ReleaseChangelog.ps1" -Path CHANGELOG.md -Version '1.1.0-rc.1'
 $ProductionStage=(Resolve-Path -LiteralPath $ProductionStage).Path
 $support=Join-Path $ProductionStage 'Touchpanel Direct'
 if(!(Test-Path "$support/docs/GettingStarted.md")){throw 'Stage the Windows and common files first.'}
 foreach($line in Get-Content "$support/SHA256SUMS.txt"){
   if((Get-FileHash -LiteralPath (Join-Path $support $line.Substring(66))).Hash -ne $line.Substring(0,64)){throw 'Support file changed'}
 }
 $prefix='mac-inputs'
}
$dir=New-Item -ItemType Directory -Path ("artifacts/$prefix-"+[guid]::NewGuid().ToString('N'))
$dir.FullName
$base=(Get-Content Installer/packages.lock.json -Raw|ConvertFrom-Json -AsHashtable).dependencies.'net10.0'
$info=@"
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>CFBundleDisplayName</key><string>Touchpanel Direct Preview</string>
<key>CFBundleName</key><string>Touchpanel Direct Preview</string>
<key>CFBundleExecutable</key><string>TouchpanelDirect</string>
<key>CFBundleIdentifier</key><string>com.oznetmaster.touchpaneldirect.preview</string>
<key>CFBundlePackageType</key><string>APPL</string>
<key>CFBundleGetInfoString</key><string>Touchpanel Direct 1.1.0-rc.1</string>
<key>CFBundleShortVersionString</key><string>1.1.0</string>
<key>CFBundleVersion</key><string>1.1.0</string>
<key>LSUIElement</key><true/>
</dict></plist>
"@
$suffix="-preview"
if($ProductionStage){
 $info=$info.Replace("Touchpanel Direct Preview","Touchpanel Direct").Replace("touchpaneldirect.preview","touchpaneldirect")
 $suffix="-unsigned"
}
[IO.File]::WriteAllText("$dir/Info.plist",$info)
foreach($rid in 'osx-arm64','osx-x64'){
 $out="$dir/$rid"
 dotnet publish Installer/TouchpanelDirect.csproj -r $rid --self-contained true -c Release --artifacts-path "$dir/build-$rid" -o "$out" -p:NuGetLockFilePath="$dir/lock-$rid.json" -p:RestoreLockedMode=false -p:DebugType=None -p:DebugSymbols=false -p:IsTransformWebConfigDisabled=true --source https://api.nuget.org/v3/index.json -p:NuGetAudit=false
 if($LASTEXITCODE){throw "publish $rid"}
 $lock=(Get-Content "$dir/lock-$rid.json" -Raw|ConvertFrom-Json -AsHashtable).dependencies
 foreach($group in $lock.Values){
  foreach($k in $group.Keys){
   if(!$base.ContainsKey($k) -or $base[$k].contentHash -cne $group[$k].contentHash){throw "Unreviewed dependency $k"}
  }
 }
 if($base.Count -ne $lock.'net10.0'.Count){throw 'Missing dependencies'}
 $app='Touchpanel Direct Preview.app/Contents'
 if($ProductionStage){$app='Touchpanel Direct.app/Contents'}
 $files=@{"$app/Info.plist"="$dir/Info.plist";"$app/Resources/LICENSE"="$root/LICENSE"}
 if($ProductionStage){
  foreach($folder in 'docs','Notices'){
   foreach($doc in Get-ChildItem "$support/$folder" -Recurse -File){
    $path=[IO.Path]::GetRelativePath($support,$doc.FullName).Replace('\','/')
    $files[$path]=$doc.FullName
   }
  }
  foreach($leaf in 'README.md','CHANGELOG.md','LICENSE'){$files[$leaf]="$support/$leaf"}
  $files['TouchpanelDirect.pkg']="$ProductionStage/TouchpanelDirect.pkg"
  $versions=(Get-Content "$out/TouchpanelDirect.runtimeconfig.json" -Raw|ConvertFrom-Json).runtimeOptions.includedFrameworks
  foreach($v in $versions){
   $id=$v.name.ToLowerInvariant()+'.runtime.'+$rid
   $p=Join-Path ($env:USERPROFILE) ".nuget/packages/$id/$($v.version)"
   foreach($notice in 'LICENSE.TXT','THIRD-PARTY-NOTICES.TXT'){
    $files["Notices/$id-$notice"]=(Get-Item "$p/$notice").FullName
   }
  }
  foreach($name in 'TouchpanelDirect.pkg','Setup.html','CrestronHomeDevTools.dll'){
   if((Get-FileHash "$out/$name").Hash -ne (Get-FileHash "$support/Installer/$name").Hash){throw "Kit mismatch $name"}
  }
 }
 foreach($f in Get-ChildItem $out -Force){
  if($f.PSIsContainer -or ($f.Extension -notin '.dylib','.dll' -and $f.Name -notin 'createdump','TouchpanelDirect','TouchpanelDirect.deps.json','TouchpanelDirect.staticwebassets.endpoints.json','TouchpanelDirect.runtimeconfig.json','TouchpanelDirect.pkg','Setup.html')){throw "Unexpected payload $($f.Name)"}
  $files["$app/MacOS/$($f.Name)"]=$f.FullName
 }
 if((Get-FileHash "$out/TouchpanelDirect.pkg").Hash -ne (Get-FileHash "Platform/bin/verified/TouchpanelDirect.pkg").Hash -or (Get-FileHash "$out/Setup.html").Hash -ne (Get-FileHash "Installer/Setup.html").Hash){throw 'Payload differs'}
 $arch=if($rid -eq 'osx-arm64'){12}else{7}
 $bytes=[IO.File]::ReadAllBytes("$out/TouchpanelDirect")
 if([BitConverter]::ToUInt32($bytes,0) -ne 4277009103 -or [BitConverter]::ToUInt32($bytes,4) -ne 16777216+$arch){throw 'Wrong Mach-O architecture'}
 $runtime=(Get-Content "$out/TouchpanelDirect.runtimeconfig.json" -Raw|ConvertFrom-Json).runtimeOptions.includedFrameworks.name
 if('Microsoft.NETCore.App' -notin $runtime -or 'Microsoft.AspNetCore.App' -notin $runtime){throw 'Runtime missing'}
 $archive="$dir/TouchpanelDirect-1.1.0-$rid$suffix.tar.gz"
 $file=[IO.File]::Create($archive)
 $gzip=[IO.Compression.GZipStream]::new($file,[IO.Compression.CompressionLevel]::Fastest)
 $writer=[System.Formats.Tar.TarWriter]::new($gzip)
 try{
  foreach($name in ($files.Keys|Sort-Object)){
   $item=[System.Formats.Tar.PaxTarEntry]::new([System.Formats.Tar.TarEntryType]::RegularFile,$name)
   $item.Mode=if($name -match '/(TouchpanelDirect|createdump)$'){[IO.UnixFileMode]493}else{[IO.UnixFileMode]420}
   $data=[IO.File]::OpenRead($files[$name])
   try{$item.DataStream=$data;$writer.WriteEntry($item)}finally{$data.Dispose()}
  }
 }finally{$writer.Dispose();$gzip.Dispose();$file.Dispose()}
 $file=[IO.File]::OpenRead($archive)
 $gzip=[IO.Compression.GZipStream]::new($file,[IO.Compression.CompressionMode]::Decompress)
 $reader=[System.Formats.Tar.TarReader]::new($gzip)
 $count=$files.Count
 try{
  while($null -ne ($item=$reader.GetNextEntry())){
   if(!$files.ContainsKey($item.Name) -or (Get-FileHash -InputStream $item.DataStream).Hash -ne (Get-FileHash -LiteralPath $files[$item.Name]).Hash){throw 'Packaged file mismatch'}
   if($item.Name -match '/(TouchpanelDirect|createdump)$' -and [int]$item.Mode -ne 493){throw 'Missing execute bit'}
   $files.Remove($item.Name)
  }
 }finally{$reader.Dispose();$gzip.Dispose();$file.Dispose()}
 if($files.Count){throw 'Incomplete archive'}
 "PASS $rid Mach-O, self-contained runtimes, $count files and executable permissions"
 [IO.File]::AppendAllText("$dir/SHA256SUMS.txt", (Get-FileHash $archive).Hash+"  "+(Split-Path $archive -Leaf)+"`n", [Text.Encoding]::ASCII)
}

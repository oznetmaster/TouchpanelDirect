# Copyright (c) 2026 Neil Colvin. See LICENSE.
# No hardware operations or publication. Signing is explicit.
[CmdletBinding(DefaultParameterSetName='Candidate')]
param(
    [Parameter(Mandatory,ParameterSetName='Signed')][ValidatePattern('^[0-9A-Fa-f]{40}$')][string]$Thumbprint,
    [Parameter(Mandatory,ParameterSetName='Signed')][uri]$TimestampServer,
    [Parameter(ParameterSetName='Signed')][ValidateSet('CurrentUser','LocalMachine')][string]$Store='CurrentUser',
    [switch]$RefreshHandbook
)
$ErrorActionPreference='Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)
if(!(Test-Path Installer/Setup.html)){throw 'Wrong source directory'}
& "$PSScriptRoot/Assert-ReleaseChangelog.ps1" -Path CHANGELOG.md -Version '1.1.0-rc.1'
$hash='1F4889BF7E3557B731DF2F7A559B0FD330779DDF36F0777437ABD5CB28781C68'
$pkg='Platform/bin/verified/TouchpanelDirect.pkg'
if((Get-FileHash $pkg).Hash -ne $hash){throw 'Driver digest changed'}
$zip=[IO.Compression.ZipFile]::OpenRead((Resolve-Path $pkg))
try{
 $report=Get-Content Platform/bin/verified/verified.json -Raw|ConvertFrom-Json
 if(!$report.packagedNoticesVerified -or $report.packageSha256 -ne $hash){throw 'Package verification record mismatch'}
 $reader=[IO.StreamReader]::new($zip.GetEntry('TouchpanelDirect.dat').Open())
 try{$info=$reader.ReadToEnd()|ConvertFrom-Json}finally{$reader.Dispose()}
 if($info.sdkVersion -ne '29.0000.0000' -or $info.driverVersion -ne '1.1.000.0151' -or
    $info.driverId -ne '3378d368-ccd0-46df-b198-6b3ac9379d9a' -or $info.deviceType -ne 'Platform' -or
    $info.manufacturer -ne 'Neil Colvin'){throw 'Unexpected platform identity or SDK'}
 foreach($entry in 'TouchpanelDirect.dll','LICENSE','THIRD-PARTY-NOTICES.txt'){
   $stream=$zip.GetEntry($entry).Open()
   try{$digest=(Get-FileHash -InputStream $stream).Hash}finally{$stream.Dispose()}
   $expected=switch($entry){'LICENSE'{(Get-FileHash Platform/LICENSE).Hash} 'TouchpanelDirect.dll'{(Get-FileHash Platform/bin/verified/TouchpanelDirect.dll).Hash} default{$report.noticesSha256}}
   if($digest -ne $expected){throw "Mismatch $entry"}
 }
}finally{$zip.Dispose()}
$stage=(New-Item -ItemType Directory -Path ('artifacts/production100-'+[guid]::NewGuid().ToString('N'))).FullName
$root=(New-Item -ItemType Directory "$stage/Touchpanel Direct").FullName
$app=(New-Item -ItemType Directory "$root/Installer").FullName
$null=New-Item -ItemType Directory -Path "$root/docs/examples","$root/Notices"
# Build from canonical source without private field assemblies.
dotnet publish Installer/TouchpanelDirect.csproj -c Release -o "$stage/publish" --source "$env:USERPROFILE/.nuget/packages" -p:NuGetAudit=false -p:DebugType=None -p:DebugSymbols=false -p:IsTransformWebConfigDisabled=true
if($LASTEXITCODE){throw 'Installer publish failed'}
if([Reflection.AssemblyName]::GetAssemblyName("$stage/publish/TouchpanelDirect.dll").Version.ToString() -ne '1.1.0.0'){throw 'Unexpected installer version'}
$files='BouncyCastle.Cryptography.dll','CrestronHomeDevTools.dll','MailKit.dll','MimeKit.dll','Renci.SshNet.dll','Setup.html','System.Security.Cryptography.ProtectedData.dll','TouchpanelDirect.deps.json','TouchpanelDirect.dll','TouchpanelDirect.exe','TouchpanelDirect.pkg','TouchpanelDirect.runtimeconfig.json','TouchpanelDirect.staticwebassets.endpoints.json'
if(Compare-Object $files (Get-ChildItem "$stage/publish" -File -Recurse -Name)){throw 'Review changed runtime contents'}
if($PSCmdlet.ParameterSetName -eq 'Signed'){
  & "$PSScriptRoot/SignWindows.ps1" -Directory "$stage/publish" -Thumbprint $Thumbprint -TimestampServer $TimestampServer -Store $Store
}else{Write-Warning 'Unsigned Windows pre-release for local testing.'}
foreach($f in $files){Copy-Item -LiteralPath "$stage/publish/$f" -Destination $app}
Copy-Item -LiteralPath 'LICENSE','README.md','CHANGELOG.md' -Destination $root
Copy-Item -LiteralPath 'docs/ReleaseNotes.md','docs/Compatibility.md','docs/FirstRoom.md','docs/Installer.md','docs/PlatformTransition.md','docs/LiveGrids.md','docs/SimplToHome.md' -Destination "$root/docs"
Copy-Item -LiteralPath 'docs/examples/Entrance.json','docs/examples/SimplMapping.csv' -Destination "$root/docs/examples/"
Copy-Item Tools/StartKit.cmd "$root/Start Touchpanel Direct.cmd"
$ui=[IO.File]::ReadAllText("$app/Setup.html")
$body=[regex]::Match($ui,'(?s)<article id="chapters"[^>]*>(.*?)</article>').Groups[1].Value
$toc=[regex]::Matches($body,'<section id="(\w+)"><h2>([^<]+)</h2>')|ForEach-Object {'<li><a href="#'+$_.Groups[1].Value+'">'+$_.Groups[2].Value+'</a></li>'}
if($toc.Count -ne 15){throw 'Help topics missing'}
$guide=@"
<!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Touchpanel Direct · Installer handbook</title>
<style>body{font:17px/1.6 "Segoe UI",sans-serif;color:#173044;margin:auto;max-width:840px;padding:5vw;overflow-wrap:anywhere}a{color:#006a65}header{border-top:6px solid #006a65}h1,h2{line-height:1.2;break-after:avoid}li{margin:.5em 0}h2{margin-top:2.2em;border-top:1px solid #bfd4da;padding-top:.8em}pre{white-space:pre-wrap;background:#edf4f5;padding:1em}nav ol{columns:2}nav li{break-inside:avoid;margin:0}section{scroll-margin-top:1em}@media(max-width:620px){nav ol{columns:1}}@media print{body{font-size:11pt;padding:0}li,pre{break-inside:avoid}section{break-inside:avoid}}</style></head>
<body><header><p>NEIL COLVIN · VERSION 1.1.0-rc.1 · SDK 29 · PRE-RELEASE</p><h1>Touchpanel Direct</h1><p>Installer handbook · Windows and macOS</p></header>
<nav><ol>$($toc -join '')</ol></nav>$body</body></html>
"@
[IO.File]::WriteAllText("$root/docs/Handbook.html",$guide)
if($RefreshHandbook){[IO.File]::WriteAllText((Join-Path $PWD 'docs/Handbook.html'),$guide)}
if([IO.File]::ReadAllText((Join-Path $PWD 'docs/Handbook.html')).Replace([string][char]13,'') -cne $guide.Replace([string][char]13,'')){throw 'Source handbook differs from installer help'}
$deps=Get-Content Installer/obj/project.assets.json -Raw|ConvertFrom-Json -AsHashtable
$packages=@($deps.libraries.Values|Where-Object type -eq package|ForEach-Object path)
if($packages.Count -ne 7){throw 'Runtime dependencies changed'}
$packages|Sort-Object|Set-Content "$root/Notices/Packages.txt"
foreach($item in $packages){
 $p=$deps.packageFolders.Keys|ForEach-Object {Join-Path $_ $item}|Where-Object {Test-Path $_}|Select-Object -First 1
 if(!$p){throw "Restore $item"}
 if($item -like 'crestronhomedevtools/*'){
   Copy-Item "$p/LICENSE" "$root/Notices/DevTools-LICENSE.txt"
   Copy-Item -LiteralPath "$p/THIRD-PARTY-NOTICES.md","$p/licenses" -Destination "$root/Notices" -Recurse
   if((Get-FileHash "$p/lib/net10.0/CrestronHomeDevTools.dll").Hash -ne (Get-FileHash "$app/CrestronHomeDevTools.dll").Hash){throw 'DevTools mismatch'}
 }
 if($item -like 'system.*'){
   Copy-Item "$p/THIRD-PARTY-NOTICES.TXT" "$root/Notices/$(Split-Path $p -Leaf)-Microsoft.txt"
 }
 if($item -like 'bouncycastle.*'){Copy-Item "$p/LICENSE.md" "$root/Notices/BouncyCastle.md"}
}
if((Get-FileHash "$app/TouchpanelDirect.pkg").Hash -ne $hash){throw 'Installer package mismatch'}
Copy-Item 'docs/GettingStarted.md' "$root/docs"
$manifest=Get-ChildItem $root -File -Recurse|Sort-Object FullName|ForEach-Object {
  $relative=[IO.Path]::GetRelativePath($root,$_.FullName).Replace('\','/')
  if($relative -match '(\.sealed|\.dpapi|\.setup|\.pdb|\.vtp|\.vtz|\.private|bindings\.json)$'){throw "Private file $relative"}
  $bytes=[IO.File]::ReadAllBytes($_.FullName)
  foreach($text in @([Text.Encoding]::UTF8.GetString($bytes),[Text.Encoding]::Unicode.GetString($bytes),[Text.Encoding]::Unicode.GetString($bytes,1,$bytes.Length-1))){
   if($text -match '192\.168\.8\.\d|[CD]:[\\/]Users[\\/]njc|BEGIN (RSA |EC )?PRIVATE KEY|[\\/]Private[\\/]GoMove'){throw "Check local data in $relative"}
  }
  (Get-FileHash $_.FullName).Hash+'  '+$relative
}
$manifest|Set-Content "$root/SHA256SUMS.txt" -Encoding ascii
$kit="$stage/TouchpanelDirect-1.1.0-rc.1-win-x64-unsigned.zip"
[IO.Compression.ZipFile]::CreateFromDirectory($root,$kit,[IO.Compression.CompressionLevel]::Optimal,$true)
[IO.Compression.ZipFile]::ExtractToDirectory($kit,"$stage/extracted")
$test="$stage/extracted/Touchpanel Direct"
foreach($line in $manifest){if((Get-FileHash -LiteralPath (Join-Path $test $line.Substring(66))).Hash -ne $line.Substring(0,64)){throw 'Extraction mismatch'}}
if(@(Get-ChildItem $test -Recurse -File).Count -ne $manifest.Count+1){throw 'Unexpected contents'}
if($Thumbprint){
 & "$PSScriptRoot/SignWindows.ps1" -Directory "$test/Installer" -Thumbprint $Thumbprint -TimestampServer $TimestampServer -Store $Store -VerifyOnly
}
Copy-Item -LiteralPath $pkg -Destination $stage
Get-FileHash $kit,"$stage/TouchpanelDirect.pkg"|ForEach-Object {$_.Hash+'  '+(Split-Path $_.Path -Leaf)}|Set-Content "$stage/SHA256SUMS.txt" -Encoding ascii
Get-Content "$stage/SHA256SUMS.txt"
"Verified $($manifest.Count) files at $stage"

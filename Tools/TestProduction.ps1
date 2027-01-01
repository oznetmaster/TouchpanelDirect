# Copyright (c) 2026 Neil Colvin. See LICENSE.
# Local extraction and startup check. No saved site file, launcher or device requests.
param([Parameter(Mandatory)][string]$Stage)
$ErrorActionPreference='Stop'
Set-Location (Split-Path $PSScriptRoot -Parent)
$Stage=(Resolve-Path -LiteralPath $Stage).Path
function Test-Digests([string]$folder){
    $lines=Get-Content -LiteralPath "$folder/SHA256SUMS.txt"
    foreach($line in $lines){
        if($line -notmatch '^([0-9A-F]{64})  (.+)$'){throw 'Malformed manifest'}
        if((Get-FileHash -LiteralPath (Join-Path $folder $Matches[2])).Hash -ne $Matches[1]){throw 'Digest mismatch'}
    }
    return $lines.Count
}
if((Test-Digests $Stage) -ne 2){throw 'Missing output'}
$kit=Get-Item -LiteralPath "$Stage/TouchpanelDirect-1.1.0-rc.1-win-x64-unsigned.zip"
$work=(New-Item -ItemType Directory -Path ("artifacts/production-check-"+[guid]::NewGuid().ToString('N'))).FullName
[IO.Compression.ZipFile]::ExtractToDirectory($kit.FullName,$work)
$root=Join-Path $work 'Touchpanel Direct'
$count=Test-Digests $root
if(Test-Path "$root/Add processor.ps1"){throw "Unexpected legacy registration script"}
if(!(Select-String -SimpleMatch "sites/add" -Quiet -LiteralPath "$root/Installer/Setup.html")){throw "Missing browser registration"}
if((Get-ChildItem $root -File -Recurse).Count -ne $count+1){throw 'Unaccounted file'}
$runtime=Get-ChildItem "$Stage/publish" -File
if($runtime.Count -ne 13 -or $runtime.Name -contains 'PanelTransfer.ps1'){throw 'Unexpected publish file count'}
foreach($file in $runtime){
    if((Get-FileHash -LiteralPath "$root/Installer/$($file.Name)").Hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash){throw "Different runtime file $($file.Name)"}
}
if((Get-FileHash "$root/Installer/TouchpanelDirect.pkg").Hash -ne '1F4889BF7E3557B731DF2F7A559B0FD330779DDF36F0777437ABD5CB28781C68'){throw 'Wrong driver'}
foreach($doc in "README.md","docs/Compatibility.md","docs/FirstRoom.md","docs/Installer.md","docs/SimplToHome.md","docs/Handbook.html","Installer/Setup.html"){
    $content=Get-Content -LiteralPath "$root/$doc" -Raw
    if($content -notmatch "TSW-1070R" -or $content -match "(?i)\bbeta\b|production release|No macOS installer"){throw "Check $doc"}
}
foreach($doc in 'README.md','CHANGELOG.md','docs/ReleaseNotes.md','docs/Compatibility.md','docs/GettingStarted.md','docs/Handbook.html','Installer/Setup.html'){
    if(!(Select-String -SimpleMatch '1.1.0-rc.1' -Quiet -LiteralPath "$root/$doc")){throw "Missing pre-release version in $doc"}
}
"PASS $count digests, version 1.1.0 runtime and residential panel guidance"
$links=0
foreach($file in Get-ChildItem "$root/README.md","$root/CHANGELOG.md","$root/docs/*.md"){
    foreach($m in [regex]::Matches([IO.File]::ReadAllText($file.FullName),'\]\(([^)]+)\)')){
        $ref=$m.Groups[1].Value
        if($ref -match '^https?://'){continue}
        $target,$id=$ref.Split('#',2)
        $path=if($target){[IO.Path]::GetFullPath((Join-Path $file.DirectoryName $target))}else{$file.FullName}
        if(!$path.StartsWith("$root\") -or !(Test-Path -LiteralPath $path -PathType Leaf)){throw "Bad link $ref"}
        if($id){
            $anchors=Get-Content -LiteralPath $path|Where-Object {$_ -match '^#+ '}|ForEach-Object {
                ($_ -replace '^#+ ','').Trim().ToLowerInvariant() -replace '[^\w -]','' -replace ' ','-'
            }
            if($anchors -notcontains $id){throw "Bad anchor $ref"}
        }
        $links++
    }
}
$rows=@(Import-Csv "$root/docs/examples/SimplMapping.csv")
if($rows.Input -notcontains 'D401' -or $rows.Input -notcontains 'D402'){throw 'Missing worksheet examples'}
$null=Get-Content "$root/docs/examples/Entrance.json" -Raw | ConvertFrom-Json
$book=[IO.File]::ReadAllText("$root/docs/Handbook.html")
$topics=[regex]::Matches($book,'<li><a href="#(\w+)">')
if($topics.Count -ne 15){throw 'Missing handbook topics'}
foreach($item in $topics){
    if(!$book.Contains('<section id="'+$item.Groups[1].Value+'">')){throw 'Handbook anchor'}
}
"PASS $links local documentation links, 15 handbook topics, worksheet and sample profile"
$exe="$root/Installer/TouchpanelDirect.exe"
& $exe --verify-devtools
if($LASTEXITCODE){throw 'DevTools self-check failed'}
$p=Start-Process -FilePath $exe -WorkingDirectory $work -ArgumentList '--test' -WindowStyle Hidden -PassThru
try{
    $link="$work/local-test.url.txt"
    for($i=0;$i -lt 100 -and !(Test-Path $link) -and !$p.HasExited;$i++){Start-Sleep -Milliseconds 150}
    $url=[uri](Get-Content $link -Raw)
    if($url.Host -ne '127.0.0.1' -or $url.Scheme -ne 'http' -or $url.Fragment -notmatch '^#[A-F0-9]{64}$'){throw 'Unexpected local endpoint'}
    $base=$url.GetLeftPart('Authority')
    $req=@{NoProxy=$true;TimeoutSec=10;MaximumRedirection=0}
    $page=Invoke-WebRequest -Uri "$base/" @req
    if($page.Content -cne [IO.File]::ReadAllText("$root/Installer/Setup.html")){throw 'Unexpected page'}
    $body=[regex]::Match($page.Content,'(?s)<article id="chapters"[^>]*>(.*?)</article>').Groups[1].Value
    if(!$body -or !$book.Contains($body)){throw 'Help differs from handbook'}
    if((Invoke-WebRequest -Uri "$base/sites" -Method Post -SkipHttpErrorCheck @req).StatusCode -ne 403){throw 'Missing request validation'}
    $headers=@{Origin=$base;'X-Setup'=$url.Fragment.Substring(1)}
    $sites=Invoke-WebRequest -Uri "$base/sites" -Method Post -Headers $headers -ContentType application/json -Body '{}' @req
    if($sites.Content -ne '[]'){throw 'Expected empty site list'}
    'PASS extracted installer served the verified help, refused an uncredentialled request and opened with zero sites'
}finally{
    if(!$p.HasExited){Stop-Process -InputObject $p -Force}
    $p.Dispose()
}

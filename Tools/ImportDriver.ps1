# Copyright (c) 2026 Neil Colvin. See LICENSE.
# Import the approved driver into a new installer checkout. Never run code from the package.
param([Parameter(Mandatory)][string]$Package)
$ErrorActionPreference='Stop'
$source=(Resolve-Path -LiteralPath $Package).Path
$platform=Join-Path $PSScriptRoot '../Platform'
$record=Join-Path $platform 'ReleaseVerification.json'
$report=Get-Content $record -Raw|ConvertFrom-Json
$expected='6A44A58297C43352D93319F1DF20B7727744D50F8EE27998E637B14A7D9027B2'
if(!$report.packagedNoticesVerified -or $report.packageSha256 -ne $expected -or (Get-FileHash -LiteralPath $source).Hash -ne $expected){
    throw 'This installer requires the verified SDK 29 TouchpanelDirect.pkg from the same release.'
}
$dest=Join-Path $platform 'bin/verified'
[void][IO.Directory]::CreateDirectory($dest)
$zip=[IO.Compression.ZipFile]::OpenRead($source)
try {
    foreach($entry in 'TouchpanelDirect.dll','THIRD-PARTY-NOTICES.txt','LICENSE'){
        $stream=$zip.GetEntry($entry).Open()
        try{$hash=(Get-FileHash -InputStream $stream).Hash}finally{$stream.Dispose()}
        if($entry -eq 'LICENSE' -and $hash -ne (Get-FileHash "$platform/LICENSE").Hash){throw 'License mismatch'}
        if($entry -eq 'THIRD-PARTY-NOTICES.txt' -and $hash -ne $report.noticesSha256){throw 'Notice mismatch'}
        if($entry -eq 'TouchpanelDirect.dll'){$dllHash=$hash}
    }
    $files=@{'TouchpanelDirect.pkg'=$expected;'TouchpanelDirect.dll'=$dllHash;'verified.json'=(Get-FileHash $record).Hash}
    foreach($name in $files.Keys){
        if((Test-Path "$dest/$name") -and (Get-FileHash "$dest/$name").Hash -ne $files[$name]){
            throw "Preserving a different $name. Use a fresh checkout."
        }
    }
    if(!(Test-Path "$dest/TouchpanelDirect.dll")){
        [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('TouchpanelDirect.dll'),"$dest/TouchpanelDirect.dll")
    }
    if(!(Test-Path "$dest/TouchpanelDirect.pkg")){[IO.File]::Copy($source,"$dest/TouchpanelDirect.pkg")}
    if(!(Test-Path "$dest/verified.json")){[IO.File]::Copy($record,"$dest/verified.json")}
    foreach($name in $files.Keys){
        if((Get-FileHash "$dest/$name").Hash -ne $files[$name]){throw "Readback failed for $name"}
    }
} finally {$zip.Dispose()}
"Verified driver $expected"

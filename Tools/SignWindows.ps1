# Copyright (c) 2026 Neil Colvin. See LICENSE.
# Sign only first-party application files in a fresh publish folder.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Directory,
    [Parameter(Mandatory)][ValidatePattern('^[0-9A-Fa-f]{40}$')][string]$Thumbprint,
    [Parameter(Mandatory)][uri]$TimestampServer,
    [ValidateSet('CurrentUser','LocalMachine')][string]$Store='CurrentUser',
    [switch]$VerifyOnly
)
$ErrorActionPreference='Stop'
if(!$TimestampServer.IsAbsoluteUri -or $TimestampServer.Scheme -ne 'https' -or $TimestampServer.UserInfo){
    throw 'Provide the signing provider HTTPS RFC 3161 timestamp URL.'
}
$tool=Get-ChildItem "${env:ProgramFiles(x86)}/Windows Kits/10/bin/*/x64/signtool.exe" |
    Sort-Object { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1
if(!$tool){throw 'Windows SDK x64 SignTool is missing.'}
$toolSignature=Get-AuthenticodeSignature -LiteralPath $tool.FullName
if($toolSignature.Status -ne 'Valid' -or $toolSignature.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation,'){
    throw 'Check the Windows SDK SignTool signature.'
}
if(!$VerifyOnly){
    $cert=Get-Item "Cert:/$Store/My/$Thumbprint" -CodeSigningCert
    if(!$cert.HasPrivateKey -or $cert.NotAfter -le (Get-Date) -or $cert.NotBefore -gt (Get-Date)){
        throw 'A current code-signing certificate with an accessible signing key is required.'
    }
}
foreach($file in 'TouchpanelDirect.dll','TouchpanelDirect.exe'){
    $path=Join-Path $Directory $file
    if(!$VerifyOnly){
        $params=@('sign','/s','My','/sha1',$Thumbprint,'/fd','SHA256','/tr',$TimestampServer.AbsoluteUri,'/td','SHA256')
        if($Store -eq 'LocalMachine'){$params+='/sm'}
        & $tool.FullName @params $path
        if($LASTEXITCODE){throw "Could not sign $file"}
    }
    & $tool.FullName verify /pa /all /tw $path
    if($LASTEXITCODE){throw "Authenticode verification failed for $file"}
    $sig=Get-AuthenticodeSignature -LiteralPath $path
    if($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Thumbprint -ne $Thumbprint -or !$sig.TimeStamperCertificate){
        throw "Missing publisher trust or timestamp for $file"
    }
}

param([Parameter(Mandatory)][string[]]$Paths)
$ErrorActionPreference = "Stop"
if (!$env:FILEMIND_PFX -and !$env:FILEMIND_PFX_PASSWORD) {
    Write-Warning "Unsigned build. No signing certificate configured."
    return
}
if (!$env:FILEMIND_PFX -or !$env:FILEMIND_PFX_PASSWORD) { throw "Incomplete signing configuration" }
$cert = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new(
    [Convert]::FromBase64String($env:FILEMIND_PFX), $env:FILEMIND_PFX_PASSWORD)
try {
    foreach ($path in $Paths) {
        $sig = Set-AuthenticodeSignature -LiteralPath $path -Certificate $cert -HashAlgorithm SHA256 -TimestampServer http://timestamp.digicert.com
        if ($sig.Status -ne 'Valid' -or !$sig.TimeStamperCertificate) { throw "Signing failed for $path" }
    }
} finally { $cert.Dispose() }

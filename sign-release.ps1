#Requires -Version 7
# Signs a package: the version and the SHA-256 of the file, which is what Updater.cs checks.
param(
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$Package,
    [string]$KeyFile = "$HOME\.mypwas\signing-key.pem",
    [string]$PublicKey = (Join-Path $PSScriptRoot 'src\signing-key.pub')
)
$ErrorActionPreference = 'Stop'
$KeyFile = $PSCmdlet.GetUnresolvedProviderPathFromPSPath($KeyFile)
$Package = $PSCmdlet.GetUnresolvedProviderPathFromPSPath($Package)
$hash = (Get-FileHash $Package -Algorithm SHA256).Hash.ToLowerInvariant()
$text = [Text.Encoding]::UTF8.GetBytes("MyPWAs $Version`n$hash")
$key = [Security.Cryptography.ECDsa]::Create()
$key.ImportFromEncryptedPem([IO.File]::ReadAllText($KeyFile), (Read-Host 'Frase-passe da chave' -MaskInput))
$signature = $key.SignData($text, [Security.Cryptography.HashAlgorithmName]::SHA256)

# The key that installed copies hold must accept it, or they would refuse the update.
$check = [Security.Cryptography.ECDsa]::Create()
$check.ImportFromPem([IO.File]::ReadAllText($PublicKey))
if (-not $check.VerifyData($text, $signature, [Security.Cryptography.HashAlgorithmName]::SHA256)) { throw 'Esta chave não é a que as cópias instaladas conhecem.' }
[IO.File]::WriteAllText("$Package.sig", [Convert]::ToBase64String($signature))

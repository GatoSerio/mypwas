#Requires -Version 7
# Creates the key that signs releases. Run it once, and keep the file and its passphrase safe:
# installed copies accept only updates signed with it, and without it no update can ever be sent again.
[CmdletBinding()]
param([string]$KeyFile = "$HOME\.mypwas\signing-key.pem")
$ErrorActionPreference = 'Stop'
$KeyFile = $PSCmdlet.GetUnresolvedProviderPathFromPSPath($KeyFile)
$public = Join-Path $PSScriptRoot 'src\signing-key.pub'
if ((Test-Path $KeyFile) -or (Test-Path $public)) { throw "Já existe uma chave ($KeyFile ou $public)." }

$first = Read-Host 'Escolhe uma frase-passe (12 caracteres ou mais)' -MaskInput
if ($first.Length -lt 12) { throw 'A frase-passe é curta demais.' }
if ($first -cne (Read-Host 'Repete a frase-passe' -MaskInput)) { throw 'As frases-passe não são iguais.' }

$key = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
$lock = [Security.Cryptography.PbeParameters]::new('Aes256Cbc', 'SHA256', 600000)
$null = New-Item -ItemType Directory -Force (Split-Path $KeyFile)
[IO.File]::WriteAllText($KeyFile, $key.ExportEncryptedPkcs8PrivateKeyPem($first, $lock))
[IO.File]::WriteAllText($public, $key.ExportSubjectPublicKeyInfoPem() + "`n")
"Chave privada: $KeyFile  (faz uma cópia noutro sítio, nunca no GitHub)"
"Chave pública: $public"

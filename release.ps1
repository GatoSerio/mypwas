#Requires -Version 7
# Builds a version, signs it and publishes it as a release, where installed copies find it.
#   .\release.ps1 0.3.0 -Notes "What changed"
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [string]$Notes = "Versão $Version",
    # The GitHub account to publish with, when gh has more than one. Its name shows on the release.
    [string]$Account
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$repo = 'GatoSerio/mypwas'
Set-Location $PSScriptRoot

function Invoke-Step([scriptblock]$Step) { & $Step; if ($LASTEXITCODE) { throw "Falhou: $Step" } }

if (git status --porcelain) { throw 'Há alterações por gravar em commit.' }
if ((git branch --show-current) -ne 'main') { throw 'As versões saem do main.' }
if (git tag --list "v$Version") { throw "A versão $Version já existe." }

if (-not (git ls-files src/signing-key.pub)) { throw 'Falta a chave das versões: corre new-signing-key.ps1 e grava src/signing-key.pub em commit.' }

$project = Join-Path $PSScriptRoot 'src\MyPWAs.csproj'
$text = [IO.File]::ReadAllText($project)
[IO.File]::WriteAllText($project, ($text -replace '<Version>[^<]*</Version>', "<Version>$Version</Version>"))

$out = Join-Path $PSScriptRoot 'dist\MyPWAs'; $zip = Join-Path $PSScriptRoot 'dist\MyPWAs.zip'
if (Test-Path dist) { Remove-Item dist -Recurse -Force }
$dotnet = (Get-Command dotnet -ErrorAction Ignore)?.Source ?? "$env:ProgramFiles\dotnet\dotnet.exe"
Invoke-Step { & $dotnet publish src -c Release -p:RestoreLockedMode=true -v q --nologo -o $out }
Compress-Archive "$out\*" $zip
$setup = Join-Path $PSScriptRoot 'dist\setup'
Invoke-Step { & $dotnet build setup -c Release -p:RestoreLockedMode=true "-p:Version=$Version" "-p:Package=$zip" -v q --nologo -o $setup }
& (Join-Path $PSScriptRoot 'sign-release.ps1') $Version $zip

$before = $env:GH_TOKEN
try {
    $env:GH_TOKEN = if ($Account) { gh auth token --user $Account } else { gh auth token }
    if (-not $env:GH_TOKEN) { throw 'O gh não tem essa conta ligada.' }
    if (git status --porcelain) { Invoke-Step { git commit -aqm "Versão $Version" } }
    Invoke-Step { git tag "v$Version" }
    Invoke-Step { git -c credential.helper= -c 'credential.helper=!gh auth git-credential' push -q origin main "v$Version" }
    Invoke-Step { gh release create "v$Version" $zip "$zip.sig" (Join-Path $setup 'MyPWAs-Setup.exe') --repo $repo --title "MyPWAs $Version" --notes $Notes }
}
finally { $env:GH_TOKEN = $before }

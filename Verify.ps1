[CmdletBinding()]
param([switch]$Stress,[switch]$Large,[string[]]$RealInputs,[string]$Preview)
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
$dotnet=if(Test-Path .sdk\dotnet.exe){'.\.sdk\dotnet.exe'}else{'dotnet'}
& $dotnet build VTool.slnx -c Release
if($LASTEXITCODE){throw 'Build failed'}
$entry='Tests/bin/Release/net10.0/Tests.dll'
foreach($suite in 'base','regress','matrix','details'){
    if($suite -eq 'base'){& $dotnet $entry}else{& $dotnet $entry $suite}
    if($LASTEXITCODE){throw "$suite failed"}
}
if($Large){
    & $dotnet $entry large
    if($LASTEXITCODE){throw 'Large input test failed'}
}
if($RealInputs){
    & $dotnet $entry real @RealInputs
    if($LASTEXITCODE){throw 'Real media check failed'}
}
& ./Smoke.ps1
if($Stress){& ./Smoke.ps1 -Stress}
if($Preview){& ./Smoke.ps1 -InputPath $Preview -Preview}
Write-Output 'PASS acceptance'

param([string]$InputPath='work\验证 素材\双音轨.mkv',[switch]$Stress,[switch]$Preview)
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
$dotnet=if(Test-Path .sdk\dotnet.exe){'.\.sdk\dotnet.exe'}else{'dotnet'}
$build=if($Preview){'work\preview-test'}else{'work\smoke'}
& $dotnet build Desktop -p:Smoke=true -o $build
if($LASTEXITCODE){throw '构建失败'}
$oldState=$env:VTOOL_STATE_DIR
$previousStress=$env:VTOOL_STRESS
$previousPreview=$env:VTOOL_PREVIEW_TEST
try{
    $env:VTOOL_STATE_DIR=Join-Path $PSScriptRoot ("work\smoke-"+[guid]::NewGuid().ToString('N'))
    if($Preview){$env:VTOOL_PREVIEW_TEST='1'}
    if($Stress){$env:VTOOL_STRESS='100'}
    New-Item -ItemType Directory -Path $env:VTOOL_STATE_DIR | Out-Null
    Write-Host $env:VTOOL_STATE_DIR
    $p=Start-Process -FilePath "$build\VTool.exe" -ArgumentList ('"'+(Resolve-Path -LiteralPath $InputPath).Path+'"') -WindowStyle Hidden -PassThru -RedirectStandardError "$env:VTOOL_STATE_DIR\stderr.log"
    if(!$p.WaitForExit($(if($Stress){900000}elseif($Preview){240000}else{90000}))){$p.Kill();throw '桌面验证超时'}
    $result=Get-Content -LiteralPath (Join-Path $env:VTOOL_STATE_DIR result.txt) -Raw
    Write-Output $result
    if($result -notlike 'PASS*' -or $p.ExitCode){throw '桌面验证失败'}
}finally{$env:VTOOL_STATE_DIR=$oldState;$env:VTOOL_STRESS=$previousStress;$env:VTOOL_PREVIEW_TEST=$previousPreview}

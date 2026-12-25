param([string]$InputPath='work\验证 素材\双音轨.mkv')
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
$dotnet=if(Test-Path .sdk\dotnet.exe){'.\.sdk\dotnet.exe'}else{'dotnet'}
& $dotnet build Desktop -p:Smoke=true -o work\smoke
if($LASTEXITCODE){throw '构建失败'}
$oldState=$env:VTOOL_STATE_DIR
try{
    $env:VTOOL_STATE_DIR=Join-Path $PSScriptRoot ("work\smoke-"+[guid]::NewGuid().ToString('N'))
    $p=Start-Process -FilePath work\smoke\VTool.exe -ArgumentList ('"'+(Resolve-Path -LiteralPath $InputPath).Path+'"') -WindowStyle Hidden -PassThru -RedirectStandardError work\smoke.err
    if(!$p.WaitForExit(60000)){$p.Kill();throw '桌面验证超时'}
    $result=Get-Content -LiteralPath (Join-Path $env:VTOOL_STATE_DIR result.txt) -Raw
    Write-Output $result
    if($result -notlike 'PASS*' -or $p.ExitCode){throw '桌面验证失败'}
}finally{$env:VTOOL_STATE_DIR=$oldState}

param([string]$InputPath='work\验证 素材\双音轨.mkv',[switch]$Stress,[switch]$Preview,[switch]$Crop)
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
$dotnet=if(Test-Path .sdk\dotnet.exe){'.\.sdk\dotnet.exe'}else{'dotnet'}
$build=if($Preview){'work\preview-test'}elseif($Crop){'work\crop-test'}else{'work\smoke'}
& $dotnet build Desktop -p:Smoke=true -o $build
if($LASTEXITCODE){throw '构建失败'}
$oldState=$env:VTOOL_STATE_DIR
$previousStress=$env:VTOOL_STRESS
$previousPreview=$env:VTOOL_PREVIEW_TEST
$previousCrop=$env:VTOOL_CROP_TEST
try{
    $env:VTOOL_STATE_DIR=Join-Path $PSScriptRoot ("work\smoke-"+[guid]::NewGuid().ToString('N'))
    if($Preview){$env:VTOOL_PREVIEW_TEST='1'}
    if($Stress){$env:VTOOL_STRESS='100'}
    New-Item -ItemType Directory -Path $env:VTOOL_STATE_DIR | Out-Null
    Write-Host $env:VTOOL_STATE_DIR
    if($Crop){
        $env:VTOOL_CROP_TEST='1'
        $InputPath=Join-Path $env:VTOOL_STATE_DIR 'bars.mp4'
        ffmpeg -nostdin -v error -f lavfi -i 'testsrc2=s=640x360:r=25:d=4,pad=720:480:40:60:black' -c:v libx264 $InputPath
        if($LASTEXITCODE){throw '无法生成黑边样片'}
    }
    $queueTime=$env:VTOOL_QUEUE_TIME_TEST -eq '1'
    $runs=if($Crop -or $queueTime){2}else{1}
    for($run=1;$run -le $runs;$run++){
        $p=Start-Process -FilePath "$build\VTool.exe" -ArgumentList ('"'+(Resolve-Path -LiteralPath $InputPath).Path+'"') -WindowStyle Hidden -PassThru -RedirectStandardError "$env:VTOOL_STATE_DIR\stderr.log"
        if(!$p.WaitForExit($(if($Stress){900000}elseif($env:VTOOL_CAPTION_TEST){300000}elseif($Preview){240000}else{90000}))){$p.Kill();throw '桌面验证超时'}
        $result=Get-Content -LiteralPath (Join-Path $env:VTOOL_STATE_DIR result.txt) -Raw
        Write-Output $result
        if($result -notlike 'PASS*' -or $p.ExitCode){throw '桌面验证失败'}
        if($queueTime -and $result -ne @('PASS stop and exit','PASS queue restored')[$run-1]){throw '退出与重启验证未完成'}
    }
    if($Crop -and !(Select-String -LiteralPath "$env:VTOOL_STATE_DIR\crop-tests.txt" -SimpleMatch 'PASS restore page 3' -Quiet)){
        throw '页面设置重启验证未完成'
    }
}finally{$env:VTOOL_STATE_DIR=$oldState;$env:VTOOL_STRESS=$previousStress;$env:VTOOL_PREVIEW_TEST=$previousPreview;$env:VTOOL_CROP_TEST=$previousCrop}

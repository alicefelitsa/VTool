# Build and verify the new binaries before requesting a graceful exit.
[CmdletBinding()]
param([switch]$BuildOnly)
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
$dotnet=if(Test-Path .sdk\dotnet.exe){'.\.sdk\dotnet.exe'}else{'dotnet'}
$ffmpeg=(Get-Command ffmpeg.exe).Source
$ffprobe=(Get-Command ffprobe.exe).Source
$out=Join-Path $PSScriptRoot 'release\VTool'
$stage=Join-Path $PSScriptRoot 'work\publish'
& $dotnet publish Desktop/Desktop.csproj -c Release -r win-x64 --self-contained true -p:Smoke=false -p:DebugType=None -o $stage
if($LASTEXITCODE){throw 'Publish failed. Existing app left running.'}
foreach($name in 'VTool.exe','libvlc\win-x64\libvlc.dll','e_sqlite3.dll','coreclr.dll','PresentationFramework.dll'){
    if(!(Test-Path (Join-Path $stage $name))){throw "Missing $name"}
}
if($BuildOnly){return}
$instances=@(Get-Process -Name VTool -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($PSScriptRoot+'\',[StringComparison]::OrdinalIgnoreCase) -and !$_.Path.Contains('\work\smoke\') })
foreach($old in $instances){
    if($old.HasExited){continue}
    try{
        $signal=[Threading.EventWaitHandle]::OpenExisting('Local\VTool.Restart')
        [void]$signal.Set()
        $signal.Dispose()
    }catch{
        [void]$old.CloseMainWindow()
    }
    Write-Host "Waiting for VTool process $($old.Id) to finish active tasks and exit"
    $old.WaitForExit()
}
New-Item -ItemType Directory -Path $out -Force | Out-Null
Copy-Item -Path "$stage\*" -Destination $out -Recurse -Force
foreach($tool in $ffmpeg,$ffprobe){
    $target=Join-Path $out (Split-Path $tool -Leaf)
    if(!(Test-Path $target) -or (Get-Item $target).Length -ne (Get-Item $tool).Length -or (Get-Item $target).LastWriteTimeUtc -ne (Get-Item $tool).LastWriteTimeUtc){
        Copy-Item -LiteralPath $tool -Destination $target -Force
    }
}
$license=Join-Path (Split-Path (Split-Path $ffmpeg)) 'LICENSE'
if(Test-Path $license){Copy-Item -LiteralPath $license -Destination (Join-Path $out 'FFmpeg-LICENSE.txt') -Force}
$proc=Start-Process -FilePath (Join-Path $out VTool.exe) -WorkingDirectory $out -PassThru
if(!$proc.WaitForInputIdle(20000)){throw 'Window not ready'}
Start-Sleep -Seconds 2
$proc.Refresh()
if($proc.HasExited -or !$proc.Responding -or !$proc.MainWindowHandle){throw 'VTool startup check failed'}
Get-Process -Name VTool | Select-Object Id,Path,MainWindowTitle,Responding

# Test two separate self-contained builds, isolated from the user's settings and release folder.
param([switch]$Delta)
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
$dotnet=if(Test-Path .sdk\dotnet.exe){'.\.sdk\dotnet.exe'}else{'dotnet'}
$version=([xml](Get-Content Desktop/Desktop.csproj -Raw)).Project.PropertyGroup.Version
$folder=Join-Path $PSScriptRoot ("work\upgrade-"+[guid]::NewGuid().ToString("N"))
$target=Join-Path $folder 'installed'
$source=Join-Path $folder 'VTool'
$archive=Join-Path $folder 'package.zip'
$real=(Resolve-Path "release\VTool-$version-win-x64.zip").Path
foreach($path in $target,$source){
    $v=if($path -eq $target){'0.0.1'}else{$version}
    & $dotnet publish Desktop -r win-x64 -c Release --self-contained true -p:Smoke=true -p:DebugType=None -p:Version=$v -o $path
    if($LASTEXITCODE){throw 'Test publish failed'}
    foreach($name in 'ffmpeg.exe','ffprobe.exe'){ Copy-Item -LiteralPath (Get-Command $name).Source -Destination $path }
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($source,$archive,[IO.Compression.CompressionLevel]::Fastest,$true)
$vars=@{VTOOL_STATE_DIR=$folder;VTOOL_TEST_ARCHIVE=$archive;VTOOL_TEST_VERSION=$version;VTOOL_TEST_REAL=$real}
if($Delta){
    $baseline=Join-Path $folder 'baseline.zip'
    $patch=Join-Path $folder 'delta.zip'
    # Only a subset of previously installed files is needed to produce a test patch.
    [IO.Compression.ZipFile]::CreateFromDirectory($target,$baseline,[IO.Compression.CompressionLevel]::Fastest,$false)
    & ./New-Delta.ps1 -Previous $baseline -Current $archive -Destination $patch -FlatBaseline
    $vars.VTOOL_TEST_DELTA=$patch
}
Write-Host $folder
$p=Start-Process -FilePath "$target\VTool.exe" -WorkingDirectory $target -Environment $vars -WindowStyle Hidden -PassThru -RedirectStandardError "$folder\stderr.log"
if(!$p.WaitForExit(90000)){throw 'Old test build timed out'}
foreach($i in 1..180){
    if(Test-Path "$folder\result.txt"){break}
    Start-Sleep -Milliseconds 250
}
Get-Content "$folder\online.txt" -ErrorAction SilentlyContinue
$result=Get-Content "$folder\result.txt" -Raw
Write-Output $result
if($result -notlike 'PASS*'){throw 'Update test failed'}
if((Resolve-Path -LiteralPath $folder).Path -eq $folder -and $folder.StartsWith("$PSScriptRoot\work\upgrade-")){
    Start-Sleep -Seconds 1
    foreach($item in 'installed','VTool','real','package.zip','baseline.zip','delta.zip'){
        $path=Join-Path $folder $item
        if((Test-Path -LiteralPath $path) -and (Resolve-Path -LiteralPath $path).Path -eq $path -and $path.StartsWith($folder+'\')){
            Remove-Item -LiteralPath $path -Recurse -Force
        }
    }
}

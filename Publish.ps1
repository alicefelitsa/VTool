# Build a clean, portable release archive. Uploading is deliberately separate.
[CmdletBinding()]
param([string]$Previous)
$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
$dotnet=if(Test-Path .sdk\dotnet.exe){'.\.sdk\dotnet.exe'}else{'dotnet'}
$version=([xml](Get-Content Desktop/Desktop.csproj -Raw)).Project.PropertyGroup.Version
if($version -notmatch '^\d+\.\d+\.\d+$'){throw 'Expected a three-part version'}
if(!$Previous -and (Test-Path release)){
    $Previous=Get-ChildItem release -Filter 'VTool-*-win-x64.zip' -File |
        Where-Object { $_.Name -match '^VTool-(\d+\.\d+\.\d+)-win-x64\.zip$' -and [version]$Matches[1] -lt [version]$version } |
        Sort-Object { [version]$_.Name.Split('-')[1] } -Descending | Select-Object -First 1 -ExpandProperty FullName
}
$base=Join-Path $PSScriptRoot ("work\package-"+[guid]::NewGuid().ToString('N'))
$out=Join-Path $base VTool
New-Item -ItemType Directory -Force $out | Out-Null
New-Item -ItemType Directory -Force release | Out-Null
$zip=Join-Path $PSScriptRoot "release\VTool-$version-win-x64.zip"
& $dotnet publish Desktop/Desktop.csproj -c Release -r win-x64 --self-contained true -p:Smoke=false -p:DebugType=None -o $out
if($LASTEXITCODE){throw 'Publish failed'}
foreach($name in 'ffmpeg.exe','ffprobe.exe'){
    $tool=(Get-Command $name).Source
    Copy-Item -LiteralPath $tool -Destination $out
}
$license=Join-Path (Split-Path (Split-Path $tool)) 'LICENSE'
Copy-Item -LiteralPath $license -Destination (Join-Path $out 'FFmpeg-LICENSE.txt')
foreach($name in 'VTool.exe','VTool.dll','Engine.dll','coreclr.dll','e_sqlite3.dll','libvlc\win-x64\libvlc.dll','libvlc\win-x64\plugins\codec\libavcodec_plugin.dll'){
    if(!(Test-Path -LiteralPath (Join-Path $out $name))){throw "Missing $name"}
}
if((Get-Item "$out\VTool.exe").VersionInfo.ProductVersion.Split('+')[0] -ne $version){throw 'Version mismatch'}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$temp=Join-Path $base 'package.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($out,$temp,[IO.Compression.CompressionLevel]::Fastest,$true)
$patch=Join-Path $base 'delta.zip'
$delta=Join-Path $PSScriptRoot "release\VTool-$version-win-x64-delta.zip"
if($Previous){ & ./New-Delta.ps1 -Previous $Previous -Current $temp -Destination $patch }
Move-Item -LiteralPath $temp -Destination $zip -Force
if($Previous){
    Move-Item -LiteralPath $patch -Destination $delta -Force
    Get-FileHash -LiteralPath $delta -Algorithm SHA256 | Format-List
}
Get-FileHash -LiteralPath $zip -Algorithm SHA256 | Format-List
if((Resolve-Path -LiteralPath $out).Path -eq $out -and $base.StartsWith("$PSScriptRoot\work\package-")){
    Remove-Item -LiteralPath $out -Recurse -Force
    Remove-Item -LiteralPath $base
}

# Build a file-level update. Reuse entries contain a raw SHA-256, never source bytes.
using namespace System.IO.Compression
using namespace System.Security.Cryptography
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Previous,[Parameter(Mandatory)][string]$Current,[Parameter(Mandatory)][string]$Destination,[switch]$FlatBaseline)
$ErrorActionPreference='Stop'
$old=$new=$delta=$null
$reused=0
$changed=0
try {
    $old=[ZipFile]::OpenRead((Resolve-Path -LiteralPath $Previous).Path)
    $new=[ZipFile]::OpenRead((Resolve-Path -LiteralPath $Current).Path)
    $delta=[ZipFile]::Open($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination),[ZipArchiveMode]::Create)
    foreach($file in $new.Entries){
        if(!$file.Name){continue}
        $name=$file.FullName.Replace('\','/')
        if(!$name.StartsWith('VTool/')){throw "Unexpected entry $name"}
        $prior=if($FlatBaseline){$old.GetEntry($name.Substring(6))}else{$old.GetEntry($file.FullName)}
        if($name -ne 'VTool/VTool.exe' -and $prior -and $prior.Length -eq $file.Length){
            $s=$prior.Open()
            try{$before=[SHA256]::HashData($s)}finally{$s.Dispose()}
            $s=$file.Open()
            try{$after=[SHA256]::HashData($s)}finally{$s.Dispose()}
            if([Convert]::ToHexString($before) -eq [Convert]::ToHexString($after)){
                $out=$delta.CreateEntry('Reuse/'+$name.Substring(6),[CompressionLevel]::NoCompression).Open()
                try{$out.Write($after,0,32)}finally{$out.Dispose()}
                $reused++
                continue
            }
        }
        $out=$delta.CreateEntry($name,[CompressionLevel]::Fastest).Open()
        try{
            $s=$file.Open()
            try{$s.CopyTo($out)}finally{$s.Dispose()}
        }finally{$out.Dispose()}
        $changed++
    }
}finally{
    if($delta){$delta.Dispose()}
    if($new){$new.Dispose()}
    if($old){$old.Dispose()}
}
Write-Host "Delta: $changed payloads, $reused reused files"

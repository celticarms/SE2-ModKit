# Package a compiled SDK mod. No executables are loaded from the input directory.
param([Parameter(Mandatory)][string]$Dll,[string]$Destination='.')
$ErrorActionPreference='Stop'
$file=Get-Item -LiteralPath $Dll
if($file.Name -cnotmatch '^([A-Za-z][A-Za-z0-9_]{0,63})\.mod\.dll$'){throw 'Expected Name.mod.dll'}
$id=$Matches[1]
if($id -match '^(DevConsole|CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])$'){throw 'Reserved ID'}
$json=Get-Item -LiteralPath ([IO.Path]::ChangeExtension($file.FullName,'.json'))
$data=Get-Content -Raw -LiteralPath $json.FullName|ConvertFrom-Json -AsHashtable
if($data.id -cne $id -or $data.version -notmatch '^\d+\.\d+\.\d+$' -or $json.Length -gt 65536 -or $file.Length -gt 32MB){throw 'Check ID, version and file sizes'}
$version=[version]$data.version
$folder=[IO.Directory]::CreateDirectory($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination))
$path=Join-Path $folder.FullName "$id-$version.se2mod"
$zip=[IO.Compression.ZipFile]::Open($path,'Create')
try {
    foreach($entry in $file,$json){[void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$entry.FullName,$entry.Name)}
} finally {$zip.Dispose()}
Get-FileHash -LiteralPath $path

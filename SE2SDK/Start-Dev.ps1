# Run from the extracted SDK. Watch only a project whose build targets you trust.
param([Parameter(Mandatory)][string]$Project,[Parameter(Mandatory)][string]$GameDir,
      [switch]$Net10,[switch]$EmptyWorld,[switch]$BuildOnly)
$ErrorActionPreference='Stop'
$projectFile=Get-Item -LiteralPath $Project
$id=$projectFile.BaseName
if($projectFile.Extension -ne '.csproj' -or $id -notmatch '^[A-Za-z][A-Za-z0-9_]{0,63}$'){throw 'Select the generated C# project.'}
if(Test-Path "$PSScriptRoot/Mods/$id.disabled"){throw 'Enable this mod first in ModManager.'}
if(Test-Path "$PSScriptRoot/Session.active"){throw 'Close the active session or complete a recovery launch before watching.'}
function Build-SelectedMod {
    & dotnet build $projectFile.FullName -c Debug "-p:SE2Kit=$PSScriptRoot" --nologo
    if($LASTEXITCODE){throw 'Compilation failed. Fix the error and save again.'}
}
function Get-SourceStamp {
    (Get-ChildItem -LiteralPath $projectFile.DirectoryName -Recurse -File -Filter *.cs |
        Where-Object {$_.FullName -notmatch '[\\/](bin|obj|\.git|\.vs)[\\/]'} |
        Sort-Object FullName | ForEach-Object {"$($_.FullName) $($_.LastWriteTimeUtc.Ticks) $($_.Length)"}) -join '|'
}
$last=Get-SourceStamp
Build-SelectedMod
if($BuildOnly){return}
& "$PSScriptRoot/Start-SE2.ps1" -GameDir $GameDir -WatchMod $id -Net10:$Net10 -EmptyWorld:$EmptyWorld
Write-Host "Watching $id. Save a .cs file to reload. Ctrl+C stops the build loop."
$deadline=[datetime]::UtcNow.AddSeconds(45)
while($true){
    Start-Sleep -Milliseconds 650
    if([datetime]::UtcNow -gt $deadline -and !(Get-Process SpaceEngineers2 -ErrorAction SilentlyContinue)){break}
    $now=Get-SourceStamp
    if($now -eq $last){continue}
    Start-Sleep -Milliseconds 300
    $last=Get-SourceStamp
    try{Build-SelectedMod}catch{Write-Warning $_.Exception.Message}
}

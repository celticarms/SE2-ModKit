param([Parameter(Mandatory)][string]$GameDir)
$ErrorActionPreference='Stop'
Push-Location "$PSScriptRoot/.."
try {
    $version=([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version
    $name="SE2-Player-$version"
    $stage=New-Item -Type Directory "dist/player-$([guid]::NewGuid())"
    foreach($folder in 'Mods','ContentMods'){
        New-Item -Type Directory "$stage/$folder"|Out-Null
        $hint=if($folder -eq 'Mods'){'Place trusted .mod.dll and .mod.json pairs directly here.'}else{'Optional. Place one complete built .vrgproj folder here.'}
        Set-Content "$stage/$folder/Readme.txt" $hint
    }
    dotnet build Manager -c Release
    if($LASTEXITCODE){throw 'Manager build failed'}
    Copy-Item Manager/bin/Release/net9.0-windows/ModManager.* -Exclude *.pdb -Destination $stage
    Copy-Item LICENSE $stage
    Copy-Item Players/README.md "$stage/Readme.txt"
    foreach($project in 'Api','Loader','ScriptRuntime','Native'){
        $dll=@{Api='SE2ML';Loader='SE2ML.Loader';ScriptRuntime='SE2ML.ScriptRuntime';Native='SE2ML.Native'}[$project]
        Copy-Item "$project/bin/Release/net9.0/$dll.dll" $stage
    }
    & "$env:windir/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /target:winexe /r:System.Windows.Forms.dll "/out:$stage\Play-SE2.exe" "$PSScriptRoot\Play.cs"
    if($LASTEXITCODE){throw 'Player compilation failed'}
    Compress-Archive "$stage/*" "dist/$name.zip" -Force
    $test="$stage-test"
    Expand-Archive "dist/$name.zip" $test
    if((Get-ChildItem "$test/Mods" -Recurse -File -Exclude Readme.txt) -or
       (Get-ChildItem $test -Recurse -Filter '*AudioDesk*')){
        throw 'Player packages must ship with an empty mod list and no SDK audio demo.'
    }
    & "$test/Play-SE2.exe" --check "$GameDir/SpaceEngineers2.exe" | Out-Null
    if($LASTEXITCODE){throw 'Extracted Player check failed'}
    & "$test/ModManager.exe" --check | Out-Null
    if($LASTEXITCODE){throw 'Extracted mod manager check failed'}
    Get-FileHash "dist/$name.zip"
} finally {Pop-Location}

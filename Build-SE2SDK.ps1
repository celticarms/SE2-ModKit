param([Parameter(Mandatory)][string]$GameDir)
$ErrorActionPreference = 'Stop'
$game = (Resolve-Path -LiteralPath $GameDir).Path
if (!(Test-Path -LiteralPath "$game/SpaceEngineers2.exe")) { throw 'Specify the installed Game2 directory.' }
Push-Location $PSScriptRoot
try {
    $version = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version
    $out = New-Item -ItemType Directory -Path "dist/kit-$([guid]::NewGuid())"
    $mods = New-Item -ItemType Directory -Path "$out/Mods"
    ./Test-SE2SDK.ps1
    dotnet pack Api/SE2ML.csproj -c Release -o dist/SE2SDK
    if ($LASTEXITCODE) { throw 'API package failed' }
    dotnet build Native/SE2ML.Native.csproj -c Release "-p:GameDir=$game"
    if ($LASTEXITCODE) { throw 'Native build failed' }
    dotnet build Launcher -c Release
    if ($LASTEXITCODE) { throw 'Runtime selector build failed' }
    Copy-Item Launcher/bin/Release/net9.0-windows/SE2ML.PlayNet10.dll $out
    dotnet build DevConsole -c Release
    if ($LASTEXITCODE) { throw 'Console build failed' }
    Copy-Item -LiteralPath "dist/SE2SDK/SE2ML.SE2SDK.$version.nupkg",SE2SDK/README.md,SE2SDK/BodyAssets.ps1,SE2SDK/Layout.ps1,SE2SDK/UtilityBlock.ps1,SE2SDK/HydraulicAssets.ps1,SE2SDK/JointAssets.ps1,SE2SDK/ShaftAssets.ps1,SE2SDK/Composition.ps1,SE2SDK/Test-Machine.ps1,SE2SDK/StudioDiagnostics.cs.txt,SE2SDK/Build-Body.py,SE2SDK/Preview-Fbx.py,SE2SDK/New-SE2Content.ps1,SE2SDK/Start-SE2.ps1,SCRIPTING.md,AUDIO.md,Verify-Lift.ps1 -Destination $out
    Copy-Item -LiteralPath Api/bin/Release/net9.0/SE2ML.dll,Loader/bin/Release/net9.0/SE2ML.Loader.dll,ScriptRuntime/bin/Release/net9.0/SE2ML.ScriptRuntime.dll,Native/bin/Release/net9.0/SE2ML.Native.dll -Destination $out
    Copy-Item -LiteralPath DevConsole/bin/Release/net9.0-windows/DevConsole.dll -Destination "$mods/DevConsole.mod.dll"
    & "$out/Start-SE2.ps1" -GameDir $game -Check
    dotnet publish SE2SDK/BlockStudio -c Release --no-self-contained -o "$out/Studio"
    if($LASTEXITCODE){throw 'Studio build failed'}
    dotnet "$out/Studio/BlockStudio.dll" --check
    if($LASTEXITCODE){throw 'Studio preview check failed'}
    # Compile a generated machine companion with the same API that ships in the kit.
    $probe=New-Item -ItemType Directory -Path "dist/machine-$([guid]::NewGuid())"
    $null= & "$out/New-SE2Content.ps1" -Name KitTest -GameDir $game -Destination $probe
    $ids=Get-Content "$probe/KitTest/ContentIds.json" -Raw | ConvertFrom-Json
    $source=Get-Content "$probe/KitTest/KitTestMachine.cs" -Raw
    foreach($id in $ids.Block,$ids.Item,$ids.Recipe){
        if(!$id -or !$source.Contains($id)){throw 'Incorrect generated machine IDs'}
    }
    $null= & "$out/New-SE2Content.ps1" -Name CurveTest -GameDir $game -Destination $probe -Timeline '0,0,0.2;1,1,1;3,0,0.2' -Ingredients 'SteelPlate=2,Wire=1' -OutputCount 2
    $recipe=(Get-Content "$probe/CurveTest/Assets/Recipe.def" -Raw|ConvertFrom-Json -AsHashtable).'$Value'
    $filter=(Get-Content "$probe/CurveTest/Assets/Input.partialdef" -Raw|ConvertFrom-Json -AsHashtable).'$Value'.Manipulator.WhitelistedItems
    if($recipe.Inputs.Count -ne 2 -or $recipe.Outputs[0].Value.Amount -ne 2 -or $recipe.Inputs[1].Value.Item -ne 'e1f56096-b043-4f8e-aca0-40423c54b603' -or $recipe.Inputs[1].Value.Item -in $filter.Removed){throw 'Recipe export failed'}
    foreach($bad in 'Wire=0','Wire=1,Wire=2','Unknown=1'){
        try{& "$out/New-SE2Content.ps1" -Name InvalidRecipe -GameDir $game -Destination $probe -Ingredients $bad}
        catch{if($_.Exception.Message -like 'Use distinct component*'){continue};throw}
        throw "Accepted invalid recipe $bad"
    }
    if(!(Select-String -Quiet -Path "$probe/CurveTest/CurveTestMachine.cs" -Pattern 'new EmissiveAnimation\(Timeline,new Guid' -ErrorAction Stop)){throw 'Timeline export failed'}
    & {
        $CustomBody=$true
        $LayoutFile="$probe/input.json"
        $out=$probe
        function Save-Json($path,$data){$data|ConvertTo-Json -Depth 32|Set-Content $path}
        '{"Collider":"Compound","PortList":[]}'|Set-Content $LayoutFile
        . "$PSScriptRoot/SE2SDK/Layout.ps1"
        if($layout.Shapes.Count -ne 7 -or $layout.PortList.Count){throw 'Unexpected compound layout'}
        '{"PortList":[{"Face":"Front","U":0,"V":0,"Size":1.5},{"Face":"Front","U":0,"V":0.75,"Size":0.5}]}'|Set-Content $LayoutFile
        try{. "$PSScriptRoot/SE2SDK/Layout.ps1";throw 'Overlap accepted'}
        catch{if($_.Exception.Message -notlike 'Overlapping ports*'){throw}}
        $joint=$true;$BlockType='Piston';$assetPrefix='';$autoRange=$true;$JointPorts='Small';$ShaftWidth=0
        '{"Width":0.5,"Height":0.5,"Depth":0.5}'|Set-Content $LayoutFile
        . "$PSScriptRoot/SE2SDK/Layout.ps1"
        if($JointRange -ne 1.5 -or $layout.PortList[0].Face -ne 'Bottom' -or $ShaftWidth -gt .425){throw 'Compact joint mismatch'}
        $JointPorts='Large'
        try{. "$PSScriptRoot/SE2SDK/Layout.ps1";throw 'Oversize port accepted'}
        catch{if($_.Exception.Message -notlike 'Port outside*'){throw}}
        $JointPorts='Small';$autoRange=$false;$JointRange=3
        try{. "$PSScriptRoot/SE2SDK/Layout.ps1";throw 'Overextension accepted'}
        catch{if($_.Exception.Message -notlike 'Each of the four*'){throw}}
    }
    try {
        & "$out/New-SE2Content.ps1" -Name PartialCell -GameDir $game -Destination $probe -CustomBody -BlockType Battery -BatteryCapacity 5400000
        throw 'Fractional stock cell accepted'
    } catch { if($_.Exception.Message -notlike 'Choose 1 to 8 whole power modules*'){throw} }
    Copy-Item "$out/StudioDiagnostics.cs.txt" "$probe/StudioDiagnostics.cs"
    Copy-Item "$out/SE2ML.dll" $probe
    '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net9.0</TargetFramework><Nullable>enable</Nullable></PropertyGroup><ItemGroup><Reference Include="SE2ML" HintPath="SE2ML.dll"/></ItemGroup></Project>' | Set-Content "$probe/KitTest.csproj"
    dotnet build "$probe/KitTest.csproj" -c Release
    if($LASTEXITCODE){throw 'Generated machine companion failed to compile'}
    if([SE2ML.ScriptingApi]::Version.ToString() -ne ($version -split '-')[0]){throw 'Runtime API version mismatch'}
    $cylinder=[SE2ML.HydraulicCylinder]::new(100,40,20,300)
    $extend=$cylinder.Stroke($false)
    $retract=$cylinder.Stroke($true)
    if([Math]::Abs($extend.Item1-157079.63) -gt 1 -or [Math]::Abs($retract.Item1-131946.89) -gt 1 -or
       [Math]::Abs($extend.Item2-.63662) -gt .001 -or [Math]::Abs($retract.Item2+.75788) -gt .001){throw 'Cylinder conversion mismatch'}
    & "$PSScriptRoot/Players/Package.ps1" -GameDir $game
    Copy-Item Manager/bin/Release/net9.0-windows/ModManager.* -Exclude *.pdb -Destination $out
    Copy-Item LICENSE $out
    Copy-Item SE2SDK/Pack-SE2Mod.ps1 $out
    dotnet build HelloWorld -c Release
    if($LASTEXITCODE){throw 'Sample build failed'}
    $sample=New-Item -Type Directory "$probe/Sample"
    Copy-Item HelloWorld/bin/Release/net9.0/HelloWorld.dll "$sample/HelloWorld.mod.dll"
    $apiVersion=($version -split '-')[0]
    @{id='HelloWorld';version=$apiVersion;minApi=$apiVersion;maxApiExclusive='1.0.0';requires=@{}}|ConvertTo-Json|Set-Content "$sample/HelloWorld.mod.json"
    & "$out/Pack-SE2Mod.ps1" -Dll "$sample/HelloWorld.mod.dll" -Destination $sample
    Copy-Item "$sample/HelloWorld-$apiVersion.se2mod" dist -Force
    Copy-Item SE2SDK/Start-Dev.ps1 $out
    & "$PSScriptRoot/SE2SDK/Build-Examples.ps1" -Kit $out
    dotnet run --project SE2SDK/Reference -c Release -- $out.FullName
    if($LASTEXITCODE -or !(Test-Path "$out/API.html")){throw 'API reference generation failed'}
    $archive = Join-Path $PSScriptRoot "dist/SE2SDK-$version.zip"
    foreach($pdb in Get-ChildItem "$out/Studio" -Filter '*.pdb'){Remove-Item -LiteralPath $pdb.FullName}
    Compress-Archive -Path "$out/*" -DestinationPath $archive -Force
    Get-Item -LiteralPath $archive | Select-Object FullName,Length
}
finally { Pop-Location }

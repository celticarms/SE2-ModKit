# Run from an extracted developer kit with the stock game runtime.
param([Parameter(Mandatory)][string]$GameDir, [switch]$Check,[switch]$Net10,[ValidatePattern('^[A-Za-z][A-Za-z0-9_]{0,63}$')][string]$WatchMod,[switch]$EmptyWorld, [string]$ContentProject,[switch]$StudioWorld,[switch]$PoweredRig,[switch]$ExerciseBlock,[switch]$ConveyorTest,[switch]$BatteryLoad,[switch]$ToolTest,[switch]$TimerTest,[switch]$ModuleTest,[switch]$MachineryTest,[switch]$BuildingTest,[switch]$SignalTest,[switch]$ImpactTest,[switch]$GlowTest)
$ErrorActionPreference = 'Stop'
$game = (Resolve-Path -LiteralPath $GameDir).Path
$exe = Join-Path $game 'SpaceEngineers2.exe'
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Specify the installed Game2 directory.' }
if ($PSScriptRoot.Contains(';')) { throw 'Extract the kit to a path without semicolons.' }
foreach ($name in 'SE2ML.Native.dll','SE2ML.Loader.dll','SE2ML.ScriptRuntime.dll','SE2ML.dll') {
    if (!(Test-Path -LiteralPath (Join-Path $PSScriptRoot $name) -PathType Leaf)) { throw "Missing $name" }
}
$start = [Diagnostics.ProcessStartInfo]::new($exe)
$start.UseShellExecute = $false
$start.WorkingDirectory = $game
$null = $start.Environment.Remove('DOTNET_STARTUP_HOOKS')
$null = $start.Environment.Remove('SE2ML_REFINERY_TEST')
if($Net10){
    [void][Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot/SE2ML.PlayNet10.dll").Path)
    $runtime=[SE2ML.Hosting.Net10Runtime]::Configure($start,"$env:ProgramFiles/dotnet")
    Write-Output "Requested .NET $runtime for the game process"
}
$null=$start.Environment.Remove('SE2ML_WATCH_MOD')
if($WatchMod){
    if($WatchMod -eq 'DevConsole' -or !(Test-Path -LiteralPath "$PSScriptRoot/Mods/$WatchMod.mod.dll") -or !(Test-Path -LiteralPath "$PSScriptRoot/Mods/$WatchMod.mod.pdb")){
        throw 'Deploy a Debug build of the selected mod into this SDK before watching.'
    }
    $start.Environment['SE2ML_WATCH_MOD']=$WatchMod
}
if($EmptyWorld){
    if($ContentProject -or $StudioWorld){throw 'Use EmptyWorld without a Studio project.'}
    $start.ArgumentList.Add('-startContent:EmptyWorld')
}
$start.Environment['SteamAppId'] = '1133870'
$start.Environment['SteamGameId'] = '1133870'
$start.ArgumentList.Add('-plugins:' + (Join-Path $PSScriptRoot 'SE2ML.Native.dll'))
if ($ContentProject) {
    $project=Get-Item -LiteralPath $ContentProject
    if ($project.Extension -ne ".vrgproj" -or $project.FullName.Contains(";")) { throw "Choose one local .vrgproj file." }
    foreach ($file in "contentcache.vrb","definitionsets.vrb") {
        if (!(Get-Item -LiteralPath (Join-Path $project.DirectoryName "Content/$file")).Length) { throw "Missing content cache." }
    }
    # Native rendering indexes the dummy array with the replicated inventory slot number.
    $content="$($project.DirectoryName)/Content"
    if((Test-Path "$content/Capacity.def") -and (Test-Path "$($project.DirectoryName)/ContentIds.json")){
        function Read-BatteryAsset($name){(Get-Content -LiteralPath "$content/$name.def" -Raw|ConvertFrom-Json -AsHashtable).'$Value'}
        $keys=(Read-BatteryAsset ServerComposition).Components.Keys
        $count=$keys.Count-9
        $names=@((Read-BatteryAsset Body).Dummies.Changed.Value.Name)
        $unit=(Get-Content -LiteralPath "$game/../GameData/Vanilla/Content/Components/Complex/PowerModule/PowerModule_ResourceContainerItemDefinition.def" -Raw|ConvertFrom-Json).'$Value'.MaxStored
        if($count -lt 1 -or $count -gt 8 -or $unit*$count -ne (Read-BatteryAsset Capacity).MaxCapacity){
            throw 'Battery capacity and module count differ. Regenerate the battery with this SDK.'
        }
        foreach($i in 0..($count-1)){
            if("CellSlot $i" -notin $names -or "CellAction $i" -notin $names){throw "Missing battery anchor pair $i. Regenerate before launch."}
        }
    }
    $install=Split-Path $game
    $start.ArgumentList.Add("-startupTag:HUB")
    $start.ArgumentList.Add("-projectPaths:"+$project.FullName)
    $start.ArgumentList.Add("-globalProjectDirs:$install\GameData;$install\VRage\GameData")
}
if($MachineryTest){$BuildingTest=$true;$start.ArgumentList.Add('-se2machinery')}
if($GlowTest -and ($SignalTest -or $ImpactTest -or $BuildingTest -or $ModuleTest)){throw 'Run the glow test separately from these rigs.'}
if(([int][bool]$SignalTest+[int][bool]$ModuleTest+[int][bool]$BuildingTest+[int][bool]$ImpactTest+[int][bool]$PoweredRig+[int][bool]$ExerciseBlock+[int][bool]$ConveyorTest+[int][bool]$BatteryLoad+[int][bool]$ToolTest+[int][bool]$TimerTest) -gt 1){throw 'Choose one rig.'}
if($SignalTest){$StudioWorld=$true;$start.ArgumentList.Add('-se2signals')}
if($ImpactTest){$StudioWorld=$true;$start.ArgumentList.Add('-se2impact')}
if($GlowTest){$StudioWorld=$true;$start.ArgumentList.Add('-se2glow')}
if($ModuleTest -or $BuildingTest -or $BatteryLoad -or $ToolTest -or $TimerTest){
    $PoweredRig=$true
    if($ModuleTest){
        if(!$ContentProject -or !(Get-Content "$($project.DirectoryName)/ContentIds.json" -Raw|ConvertFrom-Json).Capacity){throw 'Choose a generated battery.'}
        $start.ArgumentList.Add('-se2modules')
    }
    if($BuildingTest){
        if(!$ContentProject -or !(Get-Content "$($project.DirectoryName)/ContentIds.json" -Raw|ConvertFrom-Json).Recipe){throw 'Choose a production block.'}
        $start.ArgumentList.Add('-se2building')
    }
    if($BatteryLoad){
        if(!$ContentProject -or !(Get-Content "$($project.DirectoryName)/ContentIds.json" -Raw|ConvertFrom-Json).Capacity){throw 'Select a generated battery.'}
        $start.ArgumentList.Add('-se2load')
    }
    if($ToolTest){$start.ArgumentList.Add('-se2tools')}
    if($TimerTest){$start.ArgumentList.Add('-se2timer')}
}
if($ConveyorTest){
    if($PoweredRig){throw 'Choose one rig.'}
    $PoweredRig=$true
    $start.ArgumentList.Add('-se2route')
}
if($ExerciseBlock){
    if($PoweredRig){throw 'The destructive exercise runs only on a standalone test block.'}
    $StudioWorld=$true
    $start.ArgumentList.Add('-se2exercise')
}
if($PoweredRig){
    if(!$ContentProject){throw 'Select a generated project for powered testing.'}
    $StudioWorld=$true
    $layout=Get-Content -LiteralPath "$($project.DirectoryName)/Layout.json" -Raw|ConvertFrom-Json
    $port=$layout.PortList|Where-Object {$_.Face -eq 'Top' -and $_.Size -eq 1.5}|Select-Object -First 1
    if(!$port -or ($layout.Mounts -ne 'All' -and ('Up' -notin ($layout.Mounts -split ', ') -or 'Down' -notin ($layout.Mounts -split ', ')))){
        throw 'Powered tests require top and bottom mounts and a large top conveyor port.'
    }
    if($ConveyorTest -and !($layout.PortList|Where-Object {$_.Face -eq 'Bottom' -and $_.Size -eq 1.5 -and $_.U -eq 0 -and $_.V -eq 0})){
        throw 'Conveyor testing needs a centered large bottom port.'
    }
    $gap=[int](2*$layout.Height+5)
    $start.ArgumentList.Add("-se2rig:$gap,$([int](4*$port.U)),$([int](4*$port.V))")
}
if($StudioWorld){
    if(!$ContentProject){throw 'StudioWorld needs a generated content project.'}
    $manifest=Get-Content -LiteralPath "$($project.DirectoryName)/ContentIds.json" -Raw|ConvertFrom-Json
    $scenario='EmptyWorld'
    if($manifest.HeadBlock){
        if($PoweredRig -or $ExerciseBlock -or $GlowTest -or $ImpactTest -or $SignalTest){throw 'Use Standalone for the joint rig.'}
        $layout=Get-Content "$($project.DirectoryName)/Layout.json" -Raw|ConvertFrom-Json
        if($layout.Mounts -ne 'All' -and 'Down' -notin ($layout.Mounts -split ', ')){throw 'Joint rig needs a bottom mount.'}
        $motionPath="$($project.DirectoryName)/Motion.json"
        $motion=if(Test-Path $motionPath){Get-Content $motionPath -Raw|ConvertFrom-Json}
        if($motion.Assembly -in 'Lift','LiftRotor'){
            if($manifest.PumpServer){
                $station=foreach($part in 'PumpServer','ReservoirServer','PipeServer','ChamberServer'){[guid]$manifest.$part}
                $start.ArgumentList.Add("-se2station:$($station -join ',')")
            }else{$start.ArgumentList.Add('-se2hydraulics')}
            if($motion.Assembly -eq 'LiftRotor'){
                $start.ArgumentList.Add('-se2turntable')
                if($motion.PSObject.Properties['ArmTest'] -and $motion.ArmTest -eq $true){
                    $start.ArgumentList.Add('-se2arm')
                    if($motion.PSObject.Properties['TransferTest'] -and $motion.TransferTest -eq $true){
                        if($layout.Height -ne 2 -or $motion.Range -lt 1.5){throw 'Transfer needs a 2 m body with at least 1.5 m of travel.'}
                        $start.ArgumentList.Add('-se2transfer')
                    }
                }
            }
            $head=Get-Content "$($project.DirectoryName)/HeadLayout.json" -Raw|ConvertFrom-Json
            if($motion.Kind -ne 'Piston' -or $motion.HeadShiftX -or $motion.HeadShiftZ -or $head.Height -ne .5 -or $head.Width -gt 2.5 -or $head.Depth -gt 2.5 -or $head.Mounts -notin 'All','Up'){
                throw 'Select a centered piston head with top mounts, 0.5 m tall and up to 2.5 m wide and deep.'
            }
            $scenario='SurvivalNOFTUE'
            $start.ArgumentList.Add("-se2lift:$([guid]$manifest.HeadServer)")
        }
        if($motion.Assembly -in 'Pair','Lift','LiftRotor'){
            $start.ArgumentList.Add('-se2pair')
        }
        $start.ArgumentList.Add("-se2joint:$([int](2*$layout.Height+5))")
    }
    $prefab=[guid]$manifest.Server
    if($prefab -eq [guid]::Empty){throw 'Missing studio prefab.'}
    $start.ArgumentList.Add("-startContent:$scenario")
    $start.ArgumentList.Add("-se2studio:$prefab")
}
if ($Check) {
    Write-Output "Launch check passed for $exe"
    return
}
if (Get-Process -Name SpaceEngineers2 -ErrorAction SilentlyContinue) { throw 'Close SE2 before launching another instance.' }
[Diagnostics.Process]::Start($start) | Select-Object Id, ProcessName

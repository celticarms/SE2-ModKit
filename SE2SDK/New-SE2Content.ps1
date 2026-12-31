#requires -Version 7
param(
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z][A-Za-z0-9_]{2,47}$')][string]$Name,
    [Parameter(Mandatory)][string]$GameDir,
    [string]$BlockName='Plate Press',[string]$ItemName='Pressed Plate',
    [ValidateRange(1,100)][int]$InputPlates=2,[string]$Ingredients,[ValidateRange(1,100)][int]$OutputCount=1,
    [ValidateRange(1,3600)][int]$Seconds=5,
    [ValidateRange(1,100000)][int]$PowerKW=800,
    [string]$Destination='.',
    [ValidateRange(0.01,10)][float]$AnimationSpeed=0.5,
    [ValidateRange(0.01,5)][float]$AnimationDistance=1.65,
    [string]$EffectWav,
    [string]$HeadLayoutFile,
    [ValidateRange(0,8)][double]$ShaftWidth=0,
    [ValidateRange(0,360)][double]$JointRange=0,
    [ValidateSet("None","Small","Large")][string]$JointPorts="None",
    [ValidateRange(-5,5)][double]$HeadShiftX=0,
    [ValidateRange(-5,5)][double]$HeadShiftZ=0,
    [ValidateRange(0,1900)][int]$LoadPlates=0,
    [ValidateRange(0.01,100000)][double]$ReservoirL=100,
    [ValidateRange(0.01,100000)][double]$PumpKW=250,
    [ValidateRange(1,20)][int]$LiftCycles=1,
    [ValidateRange(0.001,0.05)][double]$DentMetres=.04,
    [ValidateRange(0.1,100)][double]$LeakAreaMm2=10,
    [ValidateRange(0,30000)][int]$ViewMs=2500,
    [string]$RouteFile,[string]$GraphFile,
    [ValidateRange(0.01,100000)][double]$YieldMPa=250,
    [ValidateRange(0.01,100000)][double]$ReferenceMPa=80,
    [ValidateRange(1,1000000000)][double]$FatigueCycles=100000,
    [ValidateRange(0.01,1000000000)][double]$WearMetres=50000,
    [ValidateRange(-179,179)][double]$TargetDegrees=60,
    [ValidateRange(1,10000000)][double]$MaximumKg=20000,
    [ValidateSet('Off','On')][string]$FaultTest='Off',
    [ValidateSet('Single','Pair','Lift','LiftRotor')][string]$Assembly='Single',
    [ValidateRange(0,100)][double]$PressureMPa=0,
    [ValidateRange(1,1000)][double]$BoreMm=100,
    [ValidateRange(0,999)][double]$RodMm=40,
    [ValidateRange(.01,100000)][double]$FlowLpm=300,
    [switch]$FullStroke,
    [ValidateSet('Production','Cargo','Battery','Conveyor','Timer','Hinge','Rotor','Piston')][string]$BlockType='Production',
    [ValidateRange(1,2000000000)][int]$BatteryCapacity=14400000,
    [ValidateRange(1,100000000)][int]$ChargeRate=9599,
    [ValidateRange(1,100000000)][int]$DischargeRate=9600,
    [ValidateRange(1,100000000)][int]$CargoKg=67200,
    [ValidatePattern('^[0-9.,; +\-]+$')][string]$Timeline,[switch]$ModuleTest,[switch]$MachineryTest,[switch]$BuildingTest,[switch]$SignalTest,[switch]$ImpactTest,[switch]$GlowTest,[switch]$BatteryLoad,[switch]$TimerTest,[switch]$ToolTest,[switch]$ConveyorTest,[switch]$ExerciseBlock,[switch]$PoweredRig,[switch]$TestInGame,[switch]$CustomBody,[string]$LayoutFile,[string]$TrimTexture,[string]$TrimMaterial,
    [string]$BodyFolder,
    [ValidateSet('PaintedMetalYellow','GratingMetallic')][string]$Accent='PaintedMetalYellow',
    [string]$Blender='C:/Program Files/Blender Foundation/Blender 5.1/blender.exe',
    [guid]$ModelAsset,
    [string]$ModelFolder,
    [ValidatePattern('^event:/SFX/[A-Za-z0-9_ /.-]+$')][string]$UseSound,
    [ValidatePattern('^event:/SFX/[A-Za-z0-9_ /.-]+$')][string]$DestroyedSound,
    [string]$Sdk
)
$ErrorActionPreference='Stop'
$joint=$BlockType -in 'Hinge','Rotor','Piston'
$assetPrefix=''
if($joint -and !$PSBoundParameters.ContainsKey("ItemName")){$ItemName="$BlockName head"}
if(!$joint -and ($JointRange -or $ShaftWidth -or $JointPorts -ne 'None' -or $FullStroke)){throw 'Motion options require a joint.'}
if($BlockType -ne 'Piston' -and $ShaftWidth){throw 'Shaft width applies to pistons.'}
if(!$joint -and ($HeadShiftX -or $HeadShiftZ -or $LoadPlates -or $Assembly -eq 'Pair')){throw 'Select a mechanical block.'}
if($LoadPlates -and $JointPorts -eq 'None'){throw 'Payload transfers require conveyor ports.'}
if($Assembly -in 'Lift','LiftRotor' -and ($BlockType -ne 'Piston' -or !$RodMm -or !$PressureMPa -or $JointPorts -ne 'Large' -or $HeadShiftX -or $HeadShiftZ)){
    throw 'Lift needs a hydraulic piston, large ports and centered head pivots.'
}
if($PressureMPa){
    $area=[Math]::PI/4*$BoreMm*$BoreMm
    $annulus=$area-[Math]::PI/4*$RodMm*$RodMm
    if($BlockType -ne 'Piston' -or $annulus*$PressureMPa -lt 1 -or $area*$PressureMPa -gt 1e8 -or $FlowLpm*1000/60 -gt 5*$annulus){throw 'Use a piston, smaller rod, force 1 to 100 million N and stroke speeds up to 5 m/s.'}
}
if($LoadPlates -or $PressureMPa -or $Assembly -eq 'Pair'){$FullStroke=$true}
$autoRange=!$JointRange
if($joint -and !$JointRange){$JointRange=switch($BlockType){Piston {15} Hinge {180} Rotor {360}}}
if($joint -and ($JointRange -lt .1 -or ($BlockType -eq 'Hinge' -and $JointRange -gt 180) -or ($BlockType -eq 'Piston' -and $JointRange -gt 15))){throw 'Choose travel from 0.1 to 15 m, hinge up to 180 degrees or rotor up to 360 degrees.'}
if($HeadLayoutFile -and !$joint){throw 'Head layouts require a physical joint.'}
if($joint -and ($PoweredRig -or $ExerciseBlock -or $ConveyorTest -or $ToolTest -or $SignalTest -or $ImpactTest -or $GlowTest)){throw 'Select Standalone for the automatic joint test.'}
if($MachineryTest){$BuildingTest=$true}
if($GlowTest -and ($SignalTest -or $ImpactTest -or $BuildingTest -or $ModuleTest)){throw 'Run the glow test separately from these rigs.'}
if(([int][bool]$SignalTest+[int][bool]$ModuleTest+[int][bool]$BuildingTest+[int][bool]$ImpactTest+[int][bool]$PoweredRig + [int][bool]$ExerciseBlock + [int][bool]$ConveyorTest + [int][bool]$BatteryLoad + [int][bool]$TimerTest + [int][bool]$ToolTest) -gt 1){throw 'Select only one test setup.'}
if($ModuleTest -and $BlockType -ne 'Battery'){throw 'Module service needs a battery.'}
if($BuildingTest -and $BlockType -ne 'Production'){throw 'Building test needs production.'}
if($BatteryLoad -and $BlockType -ne 'Battery'){throw 'Battery load requires the Battery template.'}
if($TimerTest -and $BlockType -ne 'Timer'){throw 'Timer actions require the Timer template.'}
if(($ModuleTest -or $BuildingTest -or $PoweredRig -or $ConveyorTest -or $BatteryLoad -or $TimerTest -or $ToolTest) -and (!$CustomBody -or $BodyFolder)){throw 'Rig testing requires a generated body.'}
if($BlockType -ne 'Production' -and ($Ingredients -or $OutputCount -ne 1)){throw 'Recipes require production blocks.'}
$parts=[ordered]@{}
if(!$Ingredients){$Ingredients="SteelPlate=$InputPlates"}
foreach($pair in $Ingredients.Split(',')){
    if($pair.Trim() -cnotmatch '^(ConstructionComponent|ElectronicParts|Glass|Motor|PowerCell|SteelPlate|TurbineBlades|Wire)=([1-9][0-9]?|100)$' -or $parts.Contains($Matches[1])){
        throw "Use distinct component names and counts 1-100, e.g. SteelPlate=2,Wire=1"
    }
    $parts[$Matches[1]]=[int]$Matches[2]
}
if(!$BlockName.Trim() -or !$ItemName.Trim()){throw 'Supply both display names.'}
if($TestInGame -and (!$Sdk -or !(Test-Path "$PSScriptRoot/SE2ML.Native.dll") -or (Get-Process SpaceEngineers2 -ErrorAction SilentlyContinue))){throw "Use the extracted kit, set -Sdk and close SE2 first."}
if($BlockType -ne 'Production' -and (!$CustomBody -or $BodyFolder -or $ModelFolder -or $EffectWav -or $UseSound -or $DestroyedSound)){throw 'Utility blocks require generated bodies without production tool or sound overrides.'}
if($Timeline){
    if($BlockType -ne 'Production'){throw 'Timelines require production blocks.'}
    $apiAssembly=Join-Path $PSScriptRoot 'SE2ML.dll'
    if(!(Test-Path $apiAssembly)){$apiAssembly=Join-Path $PSScriptRoot '../Api/bin/Release/net9.0/SE2ML.dll'}
    [void][System.Reflection.Assembly]::LoadFrom((Resolve-Path $apiAssembly).Path)
    $curve=[SE2ML.AnimationTimeline]::Parse($Timeline)
    $peak=($Timeline.Split(';')|ForEach-Object {[double]($_.Split(',')[1])}|Measure-Object -Maximum -Minimum)
    $speed=2*$peak.Maximum/$curve.Duration
    if($peak.Minimum -lt 0 -or $peak.Maximum -gt 5 -or $peak.Maximum -lt .01 -or $speed -lt .01 -or $speed -gt 10){throw 'Use 0–5 m travel, peak >= 0.01 m and 0.01–10 m/s cycle speed.'}
    $AnimationDistance=$peak.Maximum
    $AnimationSpeed=$speed
}
$root=(Resolve-Path "$GameDir/../GameData/Vanilla/Content").Path
if($BlockType -eq 'Battery'){
    $unit=(Get-Content "$root/Components/Complex/PowerModule/PowerModule_ResourceContainerItemDefinition.def" -Raw|ConvertFrom-Json).'$Value'.MaxStored
    if(!$unit -or $BatteryCapacity%$unit -or $BatteryCapacity/$unit -gt 8){throw "Choose 1 to 8 whole power modules in steps of $unit kW·s."}
    $moduleCount=[int]($BatteryCapacity/$unit)
}
$out=Join-Path (Resolve-Path -LiteralPath $Destination).Path $Name
if(Test-Path -LiteralPath $out){throw "Choose a new folder. Already exists: $out"}
$folder=New-Item -ItemType Directory -Path "$out/Assets"
function New-ContentId($key){
    $bytes=[Text.Encoding]::UTF8.GetBytes("SE2SDK/$Name/$key")
    return [guid]::new([byte[]]([Security.Cryptography.SHA256]::HashData($bytes)[0..15])).ToString()
}
function Read-Base($file){Get-Content -LiteralPath "$root/$file" -Raw|ConvertFrom-Json -AsHashtable}
function Save-Json($file,$value){$value|ConvertTo-Json -Depth 64|Set-Content -LiteralPath $file -Encoding utf8NoBOM}
$project=Read-Base '../Vanilla.vrgproj'
$p=$project.'$Value'
$p.ProjectDependencies=@($p.ProjectID)
$p.ProjectID=@{Guid=New-ContentId 'project';ModId=$null;ServiceId=''}
$p.Name=$Name
$p.Type='Mod'
$p.DefinitionSetNames=@('World','Core')
foreach($key in 'ProjectDirectories','GameExecutableSearchPaths','ReferencedAssemblies','ReferencedAssembliesSearchPaths','EditorExtensionAssemblies','EditorExtensionAssembliesSearchPaths'){$p[$key]=@()}
$projectPath="$out/$Name.vrgproj"
Save-Json $projectPath $project
$ids=[ordered]@{}
function Save-Meta($path,$guid,$entries){
    Save-Json "$path.meta" ([ordered]@{'$Bundles'=$project.'$Bundles';'$Type'='VRage:Keen.VRage.ContentPipeline.Metafiles.MetaData';'$Value'=@{AssetID=$guid;InternalItems=$entries}})
}
Save-Meta $folder.FullName (New-ContentId 'assets') @([ordered]@{'$Type'='VRage:Keen.VRage.ContentPipeline.Definitions.DefinitionSetItem';DefinitionSetName='World'})
function Write-Asset($key,$base,$fields,$mode='Copy'){
    $guid=New-ContentId $key
    $ids[$key]=$guid
    if($mode -ne 'Override'){$fields.Guid=$guid}
    $ext='partialdef'
    $type='VRage:Keen.VRage.ContentPipeline.Definitions.PartialDefinitionDiff'
    $value=[ordered]@{BaseDefinition=$base.'$Value'.Guid;PartialDefinitionKind=$mode;Manipulator=$fields;DefinitionType=$base.'$Type' -replace 'ObjectBuilder$','';PriorityOverride=$false}
    if($mode -eq 'New'){$ext='def';$type=$base.'$Type';$value=$fields}
    $file="$folder/$assetPrefix$key.$ext"
    Save-Json $file ([ordered]@{'$Bundles'=$base.'$Bundles';'$Type'=$type;'$Value'=$value})
    Save-Meta $file $guid @()
}
# Load the text catalog before the World definitions are validated.
$core=New-Item -ItemType Directory -Path "$folder/Core"
Save-Meta $core.FullName (New-ContentId 'core') @([ordered]@{'$Type'='VRage:Keen.VRage.ContentPipeline.Definitions.DefinitionSetItem';DefinitionSetName='Core'})
$textId=New-ContentId 'texts'

$texts=@{"${Name}_Machine"=$BlockName;"${Name}_Product"=$ItemName;"${Name}_Description"="Makes $OutputCount x $ItemName from $Ingredients."}
if($BlockType -ne 'Production'){$texts["${Name}_Description"]="$BlockType block"}
$hydraulic=$Assembly -in 'Lift','LiftRotor'
if($hydraulic){
    foreach($part in 'Pump','Reservoir','Chamber','Pipe','Fluid'){$texts["${Name}_$part"]="Hydraulic $part"}
}
Save-Json "$core/English.loc-texts" $texts
Save-Meta "$core/English.loc-texts" $textId @()
$BlockName="${Name}_Machine"
$ItemName="${Name}_Product"
$description="${Name}_Description"
$culture=Read-Base 'MainMenuData/Texts/en-US.def'
$resources=$culture.'$Value'.Resources
$folder=$core
Write-Asset EnglishCulture $culture @{Resources=[ordered]@{
    '$DeltaEncoded'=$true
    Keys=@($resources.Key)+(New-ContentId 'resource')
    Changed=@([ordered]@{Kind='Insert';Index=$resources.Count;Value=[ordered]@{ContentId=$Name;Asset="{G}$textId"}})
    Removed=@()
}} Override
$folder=$core.Parent
$ids.Remove('EnglishCulture')
function New-SetChange($add,$remove=@()){return [ordered]@{'$DeltaEncoded'=$true;Removed=@($remove);Added=@($add)}}
$a='Blocks/Assembler/Assembler/500/Assembler500'
$menu='UI/Screens/GScreen/Production/Components'
if($BlockType -eq 'Production'){
$plate=Read-Base 'Components/Simple/SteelPlate/ItemSteelPlate.def'
$mass=0.0
$volume=0.0
$rows=@(foreach($part in $parts.Keys){
    $componentFolder=if($part -eq 'ConstructionComponent'){'ConstructionComp'}else{$part}
    $item=(Read-Base "Components/Simple/$componentFolder/Item$part.def").'$Value'
    $mass+=$item.MassPerUnit*$parts[$part]
    $volume+=$item.VolumePerUnit*$parts[$part]
    $tag=if($part -eq 'SteelPlate'){'ingredient'}else{"ingredient_$part"}
    [ordered]@{Key=New-ContentId $tag;Value=@{Item=$item.Guid;Amount=$parts[$part]}}
})
Write-Asset Item $plate @{DisplayName=$ItemName;MassPerUnit=$mass/$OutputCount;VolumePerUnit=$volume/$OutputCount}
Write-Asset Recipe (Read-Base 'Components/Simple/SteelPlate/ItemRecipeSmelterSteelPlate.def') @{
    DisplayNameOverride=$ItemName;TimeToConvert=[long]$Seconds*10000000
    Inputs=$rows
    Outputs=@([ordered]@{Key=New-ContentId 'product';Value=@{Item=$ids.Item;Amount=$OutputCount}})
} New
Write-Asset List (Read-Base 'Blocks/Assembler/Assembler/500/Assembler_ItemRecipesDefinition.def') @{
    Recipes=@([ordered]@{Key=New-ContentId 'recipe-link';Value=$ids.Recipe})
} New
}
Write-Asset Group (Read-Base "$menu/AssemblerBlockGroupDefinition.def") @{Name=$BlockName}
Write-Asset Kind (Read-Base "$menu/Assembler/AssemblerBlockKindDefinition.def") @{
    Name=$BlockName;Description=$description;OrderingPriority=0
    BlockGroups=@([ordered]@{Key=New-ContentId 'group-link';Value=$ids.Group})
} New
$map=@{}
if(($LayoutFile -or $TrimTexture -or $TrimMaterial) -and (!$CustomBody -or $BodyFolder)){throw "Layout and trim require generated geometry."}
if($joint){. "$PSScriptRoot/JointAssets.ps1"}
if($CustomBody -or $BodyFolder){. "$PSScriptRoot/BodyAssets.ps1"}
if($BlockType -eq 'Production'){
if($ModelFolder){
    $source=(Get-Item -LiteralPath $ModelFolder).FullName
    $models=@(Get-ChildItem -LiteralPath $source -File -Filter '*.model')
    if($models.Count -ne 1 -or $ModelAsset){throw 'Use one .model with its .meta and dependencies, or use -ModelAsset.'}
    $ModelAsset=(Get-Content -LiteralPath ($models[0].FullName+'.meta') -Raw|ConvertFrom-Json -AsHashtable).'$Value'.AssetID
    if($ModelAsset -eq [guid]::Empty){throw 'Missing model asset ID.'}
    foreach($entry in Get-ChildItem -LiteralPath $source -Recurse -Force){
        if($entry.Extension -eq '.def' -and (Get-Content -LiteralPath $entry.FullName -Raw|ConvertFrom-Json -AsHashtable).'$Type' -ne 'VRage:Keen.VRage.Core.Render.Materials.Templates.PBRMaterialDefinitionObjectBuilder'){
            throw 'Only PBR material definitions belong in the model folder.'
        }
        if($entry.LinkType -or (!$entry.PSIsContainer -and $entry.Extension -notin '.model','.meta','.fbx','.png','.dds','.tga','.comptex','.material','.obj','.tif','.jpg','.texture','.exr','.def')){
            throw "Unexpected model dependency: $($entry.Name)"
        }
    }
    Copy-Item -LiteralPath $source -Destination "$folder/Geometry" -Recurse
    Save-Meta "$folder/Geometry" (New-ContentId 'geometry') @()
}
# Keep the base block and its collision, damage and fracture stages. The moving tool is a separate mesh.
$subdir='Blocks/Assembler/Assembler/500/Subparts'
$tool="$subdir/Assembler500_S1SideDeviceSubpart"
$original=Read-Base "$($tool)_Composite.def"
$slots=$original.'$Value'.Components
$edits=@()
$animation=Read-Base "$($tool)_InfiniteTranslationAnimationDefinition.def"
Write-Asset Animation $animation @{Velocity=[ordered]@{X=0;Y=0;Z=$AnimationSpeed};Distance=$AnimationDistance}
$replacements=@{}
$replacements[$animation.'$Value'.Guid]=$ids.Animation
if($ModelAsset -and $ModelAsset -ne [guid]::Empty){
    $model=Read-Base "$subdir/S1_SideDevice_ModelComponentDefinition.def"
    Write-Asset Model $model @{Model="{G}$ModelAsset"}
    $replacements[$model.'$Value'.Guid]=$ids.Model
}
for($i=0;$i -lt $slots.Count;$i++){
    $oldId=$slots[$i].Value.Definition
    if($oldId -and $replacements.ContainsKey($oldId)){
        $edits+=[ordered]@{Kind='Update';Index=$i;Value=@{Definition=$replacements[$oldId]}}
    }
}
if($edits.Count -ne $replacements.Count){throw 'Unsupported animated tool composition.'}
Write-Asset ToolComposition $original @{Components=[ordered]@{'$DeltaEncoded'=$true;Keys=@($slots.Key);Changed=$edits;Removed=@()}}
$prefab=Read-Base "$tool.def"
Write-Asset Tool $prefab @{_entity=@{Definition=$ids.ToolComposition}}
$parts=Read-Base "$($a)_ConditionalSubPartsDefinition.def"
$dummy=(Read-Base "$($a)_S1DummyTypeDefinition.def").'$Value'.Guid
if($parts.'$Value'.SubParts[$dummy] -ne $prefab.'$Value'.Guid){throw 'Incompatible animated tool mount.'}
$parts.'$Value'.SubParts[$dummy]=$ids.Tool
$map[$parts.'$Value'.Guid]=New-ContentId 'Parts'
Write-Asset Parts $parts $parts.'$Value' New
if($UseSound -or $DestroyedSound){
    $effects=Read-Base "$($a)_Production_BlockEffectsComponentDefinition.def"
    $sounds=@{}
    if($UseSound){$sounds.OnUseAudio=$UseSound}
    if($DestroyedSound){$sounds.OnDestroyedAudio=$DestroyedSound}
    Write-Asset Effects $effects $sounds
    $map[$effects.'$Value'.Guid]=$ids.Effects
}
foreach($key in 'Input','Output','Block','Converter'){
    $suffix=@{Input='_Client_InventoryInDefinition';Output='_Client_InventoryOutDefinitionOut';Block='_ProductionPowerableBlockDefinition';Converter='_Client_ItemConverterDefinition'}[$key]
    $base=Read-Base "$a$suffix.def"
    $v=$base.'$Value'
    if($key -eq 'Block'){$fields=@{BlockKind=$ids.Kind;UIData=@{Name=$BlockName;Icon=$v.UIData.Icon}}}
    elseif($key -eq 'Converter'){
        $categories=$v.RecipeDefinitions
        $categories.ModifiedKeys[0].'$Value'=@($ids.List)
        $fields=@{RecipeDefinitions=$categories;ConsumedResource=$PowerKW}
    }else{
        $wanted=if($key -eq 'Input'){foreach($row in $rows){$row.Value['Item']}}else{$ids.Item}
        $old=$v.WhitelistedItems.Added
        $fields=@{WhitelistedTypes='Component';WhitelistedItems=New-SetChange @($wanted|Where-Object {$_ -notin $old}) @($old|Where-Object {$_ -notin $wanted})}
    }
    if($key -eq "Block" -and $LayoutFile){$fields.MountPointGeneratorSettings=@{Directions=$layout.Mounts}}
    Write-Asset $key $base $fields
    $map[$v.Guid]=$ids[$key]
}
}elseif($joint){Write-JointHead; . $bindJoint $false}else{. "$PSScriptRoot/UtilityBlock.ps1"}
. "$PSScriptRoot/Composition.ps1"
$unlocks=@($ids.Server)
$kinds=@($ids.Kind)
if($hydraulic){
    . "$PSScriptRoot/HydraulicAssets.ps1"
    foreach($part in 'Pump','Reservoir','Chamber','Pipe'){
        $unlocks+=$ids["${part}Server"]
        $kinds+=$ids["${part}Kind"]
    }
}
Write-Asset Unlock (Read-Base 'System/Configurations/ProgressionInitialUnlockConfiguration.def') @{
    Blocks=New-SetChange $unlocks;BlockKinds=New-SetChange $kinds
} Override
Save-Json "$out/ContentIds.json" $ids
if($RouteFile){
    $route=Get-Content -Raw -LiteralPath $RouteFile|ConvertFrom-Json -NoEnumerate
    if($route -isnot [array] -or $route.Count -lt 1 -or $route.Count -gt 16){throw 'Invalid route'}
}
if($joint){Save-Json "$out/Motion.json" @{Kind=$BlockType;Range=$JointRange;Width=$ShaftWidth;Ports=$JointPorts;Sweep=[bool]$FullStroke;LoadPlates=$LoadPlates;Assembly=$Assembly;PressureMPa=$PressureMPa;BoreMm=$BoreMm;RodMm=$RodMm;FlowLpm=$FlowLpm;ReservoirL=$ReservoirL;PumpKW=$PumpKW;LiftCycles=$LiftCycles;ServiceId=[guid]::NewGuid();DentMetres=$DentMetres;LeakAreaMm2=$LeakAreaMm2;ViewMs=$ViewMs;YieldMPa=$YieldMPa;ReferenceMPa=$ReferenceMPa;FatigueCycles=$FatigueCycles;WearMetres=$WearMetres;TargetDegrees=$TargetDegrees;MaximumKg=$MaximumKg;FaultTest=$FaultTest;HeadShiftX=$HeadShiftX;HeadShiftZ=$HeadShiftZ}}
if($joint -and $GraphFile){
    $flow=Get-Content -Raw -LiteralPath $GraphFile|ConvertFrom-Json -AsHashtable
    if($flow.Nodes.Count -lt 1 -or $flow.Nodes.Count -gt 64){throw 'Invalid graph'}
    $motion=Get-Content "$out/Motion.json" -Raw|ConvertFrom-Json -AsHashtable
    $motion.TransferTest=($flow.Nodes.Action -ccontains 'ArmTransfer')
    if($motion.TransferTest -and ($flow.Nodes.Action -ccontains 'ArmPick')){
        throw 'Choose one arm type for each test.'
    }
    $motion.ArmTest=$motion.TransferTest -or ($flow.Nodes.Action -ccontains 'ArmPick')
    $motion.ControlGraph=$flow
    Save-Json "$out/Motion.json" $motion
}
if($joint -and $RouteFile){$motion=Get-Content "$out/Motion.json" -Raw|ConvertFrom-Json -AsHashtable;$motion.Waypoints=$route;Save-Json "$out/Motion.json" $motion}
$helper=@'
using System;
using System.Linq;
using System.Threading.Tasks;
using SE2ML;

public static class PROJECTMachine
{
    public static Guid BlockId=>Definition.Block;
    public static readonly MachineDefinition Definition = new(
        new Guid("BLOCKID"), new Guid("RECIPEID"), new Guid("ITEMID"));

    public static IDisposable Install(ModContext api) =>
        api.Terminal.RegisterBlockTab(Definition.Block,"Production tools",block =>
        {
            var machine=api.GetMachineRecipes(block.Id);
            if(machine?.OutputIndex is not int output || !machine.Recipes.Contains(Definition.Recipe)) return [];
            var inventory=api.GetInventory(new(block.Id,output));
            if(inventory==null) return [];
            var amount=inventory.GetAmount(Definition.Item);
            return [
                new(new("output",$"Finished units {amount}",TerminalKind.Label)),
                new(new("ports",$"External ports {inventory.Connected.Count(k=>k.BlockId!=block.Id)}",TerminalKind.Label)),
                new(new("batch","Produce one more",TerminalKind.Button){Enabled=block.CanEditProperties},
                    edit => _ = StartBatch(api,block,amount+1))
            ];
        });

    private static async Task StartBatch(ModContext api,Block block,decimal target)
    {
        try
        {
            var result=await Definition.ProduceAsync(block,target,false,api.JobStopping);
            api.Log($"Machine #{block.Id} {result.Status}");
            api.Terminal.Refresh();
        }
        catch(OperationCanceledException) { }
        catch(Exception ex) { api.Log(ex.Message); }
    }

    public static IDisposable Effects(ModContext api,string? material=null) =>
        api.RegisterMachineEffects(Definition,material,new(50,215,190),
            new EmissiveAnimation(TimeSpan.FromSeconds(1),0.2f,1,0.2f),"event:/SFX/Block/Assembler",0.25f);
}
'@
if($BlockType -ne 'Production'){
    $helper=@'
using System;
using SE2ML;
public static class PROJECTMachine
{
    public static readonly Guid BlockId=new Guid("BLOCKID");
    public static IDisposable Install(ModContext api) =>
        api.Terminal.RegisterBlockTab(BlockId,"Diagnostics",block => [
            new(new("id",$"Block {block.Id}",TerminalKind.Label)),
            new(new("grid",$"Grid {block.Info.GridId}",TerminalKind.Label))
        ]);
    public static void Effects(ModContext api) { }
}
'@
}
if($joint){
    if($PressureMPa){
        $argsText=(@($BoreMm,$RodMm,$PressureMPa,$FlowLpm)|ForEach-Object {$_.ToString([cultureinfo]::InvariantCulture)+'f'}) -join ','
        $helper=$helper.Replace('public static IDisposable Install',"public static readonly HydraulicCylinder Cylinder=new($argsText);`n    public static IDisposable Install")
    }
    if($Assembly -in 'Lift','LiftRotor'){
        $partIds=(@('PumpBlock','ReservoirBlock','ChamberBlock','PipeBlock','Fluid')|ForEach-Object {'new Guid("'+$ids[$_]+'")'}) -join ','
        $ratings=(@($RodMm,$YieldMPa,$ReferenceMPa,$FatigueCycles,$WearMetres,$PressureMPa)|ForEach-Object {$_.ToString([cultureinfo]::InvariantCulture)+'d'}) -join ','
        $helper=$helper.Replace('public static IDisposable Install',"public static readonly HydraulicParts Parts=new($partIds);`n    public static readonly StructuralLife Rod=new(new RodRating($ratings));`n    public static IDisposable Install")
        $power=$PumpKW.ToString([cultureinfo]::InvariantCulture)
        $fill=$ReservoirL.ToString([cultureinfo]::InvariantCulture)
        $helper=$helper.Replace('public static IDisposable Install',"public static readonly HydraulicNetwork Circuit=new(new HydraulicPump(Cylinder.PressureMPa,Cylinder.FlowLpm,$power));`n    public static readonly HydraulicReservoir Tank=new($fill,$fill);`n    public static IDisposable Install")
    }
    $helper=$helper.Replace('public static IDisposable Install','public static readonly JointDefinition Joint=new(BlockId,new Guid("'+$ids.HeadBlock+'"));'+[Environment]::NewLine+'    public static IDisposable Install')
}
if($Timeline){
    $helper=$helper.Replace('public static Guid BlockId','public static readonly AnimationTimeline Timeline = AnimationTimeline.Parse("'+$Timeline+'");'+[Environment]::NewLine+'    public static Guid BlockId').Replace('new EmissiveAnimation(TimeSpan.FromSeconds(1),0.2f,1,0.2f)','new EmissiveAnimation(Timeline,new Guid("'+$ids.Animation+'"))')
    if($CustomBody -and !$BodyFolder -and $layout.PortList.Count){$helper=$helper.Replace('string? material=null','string? material="EmissiveGreen"')}
}
if($EffectWav){
    $apiAssembly=Join-Path $PSScriptRoot 'SE2ML.dll'
    if(!(Test-Path $apiAssembly)){$apiAssembly=Join-Path $PSScriptRoot '../Api/bin/Release/net9.0/SE2ML.dll'}
    [void][System.Reflection.Assembly]::LoadFrom((Resolve-Path $apiAssembly).Path)
    $wave=(Get-Item -LiteralPath $EffectWav).FullName
    $null=[SE2ML.WaveEffect]::Load($wave)
    $encoded=[Convert]::ToBase64String([IO.File]::ReadAllBytes($wave))
    $helper=$helper.Replace('api.RegisterMachineEffects(Definition,material', 'api.RegisterMachineWave(Definition,new WaveEffect(new System.IO.MemoryStream(Convert.FromBase64String("'+$encoded+'"))),material').Replace(',"event:/SFX/Block/Assembler",0.25f)',',0.25f)')
}
$helper.Replace("BLOCKID",$ids.Block).Replace("RECIPEID",[string]$ids.Recipe).Replace("ITEMID",[string]$ids.Item).Replace("PROJECT",$Name) | Set-Content -LiteralPath "$out/$($Name)Machine.cs" -Encoding utf8NoBOM
if($Sdk){
    & "$Sdk/Editor/VRage.ContentPipeline.Builder.exe" -p $projectPath --globalProjectDirs "$Sdk/GameData" --globalAssemblyDirs "$Sdk/Editor" *> "$out/build.log"
    if($LASTEXITCODE){
        # VRage can return 301 for LOD recommendations on nonstandard sizes.
        $status=$LASTEXITCODE
        $issues=@(Get-Content "$out/build.log" | Where-Object {$_ -match 'BuildingProjectComponent.*Warning:'})
        if(!$joint -or $status -ne 301 -or !$issues.Count -or
            @($issues | Where-Object {$_ -notmatch 'Warning: (LOD\d+ has too many triangles|Model does not have correct number of LODs)'}).Count -or
            (Select-String -Quiet -Path "$out/build.log" -Pattern 'fail:|error:|exception')){
            throw "Builder failed. See $out/build.log"
        }
        Write-Warning "Review LOD recommendations in $out/build.log"
    }
    if($joint){
        $top=(Get-Content "$out/Content/Drive.def" -Raw|ConvertFrom-Json -AsHashtable).'$Value'.TopPrefab
        if($top -ne $ids.HeadServer){throw 'Compiled mechanical head mismatch.'}
        if($BlockType -eq 'Piston'){
            function Read-JointContent($key){(Get-Content "$out/Content/$key.def" -Raw|ConvertFrom-Json -AsHashtable).'$Value'}
            $moving=(Read-JointContent ShaftCollider).SubParts.Changed
            $render=((Read-JointContent Client)._entity.ObjectBuilders.Changed|Where-Object Index -eq 1).Value.Children.Changed
            foreach($i in 1..4){
                $n="Shaft$i"
                $physics=Read-JointContent "$($n)Physics"
                $visible=Read-JointContent "$($n)Visual"
                if($moving[$i-1].Value.Model -ne $physics.Guid -or $render[$i-1].Value.Definition -ne $ids[$n] -or
                   !$visible.Model -or $visible.Model -ne $physics.Model -or
                   $visible.Guid -notin (Read-JointContent $n).Components.Value.Definition){
                    throw "Mismatched visual or collision binding for $n."
                }
            }
        }
        foreach($part in 'Body','HeadBody'){
            $model=(Get-Content "$out/Content/$part.def" -Raw|ConvertFrom-Json -AsHashtable).'$Value'
            if(@($model.Dummies.Changed.Value|Where-Object Name -eq Pivot).Count -ne 1){throw "Invalid $part pivot."}
        }
    }
    foreach($key in $ids.Keys){
        $compiled=Get-Content -LiteralPath "$out/Content/$key.def" -Raw
        $value=($compiled|ConvertFrom-Json -AsHashtable).'$Value'
        if($key -ne "Unlock" -and $value.Guid -ne $ids[$key]){throw "Incorrect generated ID for $key"}
        if($key -in "Input","Output","Unlock" -and $compiled.IndexOf('"Removed"') -gt $compiled.IndexOf('"Added"')){
            throw "Invalid set order in $key"
        }
        if($key -eq "Recipe"){
            if($value.Outputs[0].Value.Item -ne $ids.Item -or $value.Outputs[0].Value.Amount -ne $OutputCount -or
               $value.Inputs.Count -ne $rows.Count){throw 'Recipe inputs or output do not match the request'}
            foreach($row in $rows){
                $match=@($value.Inputs|Where-Object {$_.Value.Item -eq $row.Value.Item -and $_.Value.Amount -eq $row.Value.Amount})
                if($match.Count -ne 1){throw "Incorrect ingredient $($row.Value.Item)"}
            }
        }
    }
    & "$Sdk/Editor/VRage.ContentPipeline.Builder.exe" -p $projectPath --globalProjectDirs "$Sdk/GameData" --globalAssemblyDirs "$Sdk/Editor" --generateCaches *> "$out/cache.log"
    if($LASTEXITCODE){throw "Cache generation failed. See $out/cache.log"}
    foreach($file in "contentcache.vrb","definitionsets.vrb"){if(!(Get-Item "$out/Content/$file").Length){throw "Missing $file"}}
}
if($TestInGame){. "$PSScriptRoot/Test-Machine.ps1"}
Write-Output $projectPath

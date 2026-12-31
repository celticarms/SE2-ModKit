# Project-local definitions inherit meshes and mount points from the installed game.
function Write-HydraulicPart($part,$path,$suffix){
    $projectIds=$ids
    $display="${Name}_$part"
    $assetPrefix=$part
    $Name="$Name/$part"
    $ids=[ordered]@{}
    Write-Asset Group (Read-Base "$menu/AssemblerBlockGroupDefinition.def") @{Name=$display}
    Write-Asset Kind (Read-Base "$menu/Assembler/AssemblerBlockKindDefinition.def") @{
        Name=$display;Description=$display;OrderingPriority=0
        BlockGroups=@([ordered]@{Key=New-ContentId 'group-link';Value=$ids.Group})
    } New
    $base=Read-Base "$($path)_$suffix.def"
    $fields=@{BlockKind=$ids.Kind;UIData=@{Name=$display;Icon=$base.'$Value'.UIData.Icon}}
    $map=@{}
    if($part -eq 'Pump'){
        $fields.ConsumedResource=@{Amount=$PumpKW}
        $motor=Read-Base "$($path)_GyroscopeDefinition.def"
        Write-Asset Motor $motor @{MaxTorque=0}
        $map[$motor.'$Value'.Guid]=$ids.Motor
    }
    if($part -in 'Reservoir','Chamber'){
        $storage=Read-Base "$($path)_InventoryDefinition.def"
        Write-Asset Storage $storage @{MaxMass=[Math]::Ceiling($ReservoirL);WhitelistedItems=New-SetChange $projectIds.Fluid}
        $map[$storage.'$Value'.Guid]=$ids.Storage
    }
    Write-Asset Block $base $fields
    $map[$base.'$Value'.Guid]=$ids.Block
    foreach($side in 'Server','Client'){
        $comp=$side+'Composition'
        $composition=Read-Base "$($path)_$comp.def"
        $delta=$composition.'$Value'.Components
        $delta.Removed=@()
        $delta.Changed=@(foreach($entry in $delta.Changed){
            $ref=$entry.Value.Definition
            if($ref -and $map.ContainsKey($ref)){
                $entry.Kind='Update'
                $entry.Value.Definition=$map[$ref]
                $entry
            }
        })
        if(!$delta.Changed.Count -or ($side -eq 'Server' -and $delta.Changed.Count -ne $map.Count)){throw "Unsupported $part $side binding"}
        Write-Asset $comp $composition @{Components=$delta}
        Write-Asset $side (Read-Base "$($path)_$side.def") @{_entity=@{Definition=$ids[$comp]}}
    }
    Write-Asset Binding (Read-Base "$path.def") @{ServerComposite=$ids.ServerComposition;ClientPrefab=$ids.Client}
    foreach($entry in $ids.GetEnumerator()){$projectIds["$part$($entry.Key)"]=$entry.Value}
}
Write-Asset Fluid (Read-Base 'Items/Ores/IceOre/IceOreItem.def') @{DisplayName="${Name}_Fluid";VolumePerUnit=.001;MassPerUnit=1}
Write-HydraulicPart Pump 'Blocks/Gyroscopes/Gyroscopes/250/Gyroscope250' 'GyroscopePowerableBlockDefinition '
foreach($vessel in 'Reservoir','Chamber'){
    Write-HydraulicPart $vessel 'Blocks/CargoContainers/CargoContainers/250/CargoContainer250' 'CargoContainersFunctionalBlockDefinition'
}
Write-HydraulicPart Pipe 'Blocks/Conveyors/ConveyorStraight/250/ConveyorStraight250' 'ConveyorFunctionalBlockDefinition'

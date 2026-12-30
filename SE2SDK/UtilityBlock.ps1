# Rebind the generated body to a stock functional composition.
$cargo=$BlockType -eq 'Cargo'
$a,$type=switch($BlockType){
    Cargo {'Blocks/CargoContainers/CargoContainers/250/CargoContainer250';'CargoContainersFunctionalBlockDefinition'}
    Battery {'Blocks/Batteries/Battery/250/Battery250';'BatteriesPowerableBlockDefinition'}
    Conveyor {'Blocks/Conveyors/ConveyorJunctionNode/250/ConveyorNodeJunction250';'ConveyorFunctionalBlockDefinition'}
    Timer {'Blocks/Timer/50/Timer50';'TimerPowerableBlockDefinition'}
    default {throw "Unsupported block template"}
}
if($BlockType -eq 'Conveyor' -and $layout.PortList.Count -lt 2){throw 'A junction needs two or more ports.'}
$map=@{}
foreach($suffix in 'BlockModelDefinition','BreakableBlockDefinition'){
    $key=if($suffix -eq 'BlockModelDefinition'){'Body'}else{'Breakable'}
    $map[(Read-Base "$($a)_$suffix.def").'$Value'.Guid]=$ids[$key]
}
if($cargo){
    $storage=Read-Base "$($a)_InventoryDefinition.def"
    Write-Asset Storage $storage @{MaxMass=$CargoKg}
    $map[$storage.'$Value'.Guid]=$ids.Storage
}
if($BlockType -eq 'Battery'){
    $storage=Read-Base "$($a)_Battery_ResourceContainerInventoryDefinition.def"
    Write-Asset Capacity $storage @{MaxCapacity=$BatteryCapacity;MaxChargingRate=$ChargeRate;MaxDischargeRate=$DischargeRate}
    $map[$storage.'$Value'.Guid]=$ids.Capacity
}
$base=Read-Base "$($a)_$type.def"
$v=$base.'$Value'
Write-Asset Block $base @{BlockKind=$ids.Kind;UIData=@{Name=$BlockName;Icon=$v.UIData.Icon};MountPointGeneratorSettings=@{Directions=$layout.Mounts}}
$map[$v.Guid]=$ids.Block

# Each installed power module contributes its own storage at runtime.
function Set-BatteryModules($composition,$entity){
    $components=$composition.Components
    $objects=(Read-Base "$($a)_Server.def").'$Value'._entity.ObjectBuilders
    $slot=$objects.Changed|Where-Object Index -eq 10
    $inventory=(Read-Base "$($a)_ServerComposition.def").'$Value'.Components.Changed|Where-Object Index -eq 10
    if($objects.Keys.Count -ne 13 -or ($objects.Keys -join ',') -ne ($components.Keys -join ',') -or
       $slot.Value.Items.Count -ne 1 -or $inventory.Value.Type -notlike '*.InventoryComponent'){throw 'Unsupported battery slot layout.'}
    $objects.Changed=@()
    $objects.Removed=@()
    $tags=[ordered]@{'$DeltaEncoded'=$true;RemovedKeys=@();ModifiedKeys=@()}
    for($n=4;$n -lt $moduleCount;$n++){
        $key=New-ContentId "module-$n"
        $tags.ModifiedKeys+=[ordered]@{'$Key'="CellSlot $n";'$Value'=$key}
        foreach($list in $components,$objects){
            $value=if($list -eq $components){$inventory.Value}else{$slot.Value}
            $list.Changed+=[ordered]@{Kind='Insert';Index=$list.Keys.Count;Value=$value}
            $list.Keys+=@($key)
        }
    }
    for($n=3;$n -ge $moduleCount;$n--){
        $tags.RemovedKeys+="CellSlot $n"
        foreach($list in $components,$objects){
            $list.Removed+=$list.Keys[-1]
            $list.Keys=@($list.Keys[0..($list.Keys.Count-2)])
        }
    }
    $composition.TagSlots=$tags
    $entity.ObjectBuilders=$objects
}

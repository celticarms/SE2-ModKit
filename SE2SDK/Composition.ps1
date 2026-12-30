foreach($side in 'Server','Client'){
    $comp=$side+'Composition'
    $base=Read-Base "$($a)_$comp.def"
    $delta=$base.'$Value'.Components
    $delta.Removed=@()
    $delta.Changed=@(foreach($entry in $delta.Changed){
        $ref=$entry.Value.Definition
        if($ref -and $map.ContainsKey($ref)){
            $entry.Kind='Update'
            $entry.Value.Definition=$map[$ref]
            $entry
        }
    })
    $expected=if($side -eq 'Server'){4}else{1}
    if($side -eq 'Client'){$expected++}
    if($ids.Body){$expected++}
    if($ids.Breakable){$expected++}
    if($ids.Effects -and $side -eq 'Client'){$expected++}
    if($BlockType -ne 'Production'){$expected=3;if($side -eq 'Server' -and $BlockType -in 'Cargo','Battery'){$expected++}}
    if($joint -and !$assetPrefix){$expected=4}
    if($BlockType -eq 'Piston' -and !$assetPrefix){$expected++}
    if($delta.Changed.Count -ne $expected){throw "Unsupported $side composition. Check installed definitions."}
    $composition=@{Components=$delta}
    $entity=@{Definition=New-ContentId $comp}
    if($joint -and $LoadPlates -and $side -eq 'Server'){
        $objects=[ordered]@{'$DeltaEncoded'=$true;Keys=@($delta.Keys);Changed=@();Removed=@()}
        $key=New-ContentId 'payload'
        $storage=Read-Base 'Blocks/CargoContainers/CargoContainers/250/CargoContainer250_InventoryDefinition.def'
        $delta.Changed+=[ordered]@{Kind='Insert';Index=$delta.Keys.Count;Value=@{
            Definition=$storage.'$Value'.Guid;Type='Game2:Keen.Game2.Simulation.WorldObjects.Items.InventoryComponent'}}
        $delta.Keys+=@($key)

        $objects.Changed=@([ordered]@{Kind='Insert';Index=$objects.Keys.Count;Value=[ordered]@{
            '$Type'='Game2:Keen.Game2.Simulation.WorldObjects.Items.InventoryObjectBuilder';Items=@()}})
        $objects.Keys+=@($key)
        $perm=New-ContentId 'payload-access'
        $delta.Changed+=[ordered]@{Kind='Insert';Index=$delta.Keys.Count;Value=[ordered]@{
            Definition=$null;Type='Game2:Keen.Game2.Simulation.WorldObjects.CubeBlocks.BlockPermissionsComponent'}}
        $objects.Changed+=[ordered]@{Kind='Insert';Index=$objects.Keys.Count;Value=[ordered]@{
            '$Type'='Game2:Keen.Game2.Simulation.WorldObjects.CubeBlocks.BlockPermissionsObjectBuilder'
            AccessType=$null;AccessGroup=$null}}
        $delta.Keys+=@($perm)
        $objects.Keys+=@($perm)
        $composition.TagSlots=[ordered]@{'$DeltaEncoded'=$true;RemovedKeys=@();ModifiedKeys=@(
            [ordered]@{'$Key'='BlockPermissionsComponent';'$Value'=$perm},
            [ordered]@{'$Key'='InventoryComponent';'$Value'=$key})}
        $entity.ObjectBuilders=$objects
    }
    if($side -eq 'Server' -and $BlockType -eq 'Battery' -and $moduleCount -ne 4){Set-BatteryModules $composition $entity}
    if($BlockType -eq 'Piston' -and !$assetPrefix -and $side -eq 'Client'){$entity.ObjectBuilders=$shaftObjects}
    Write-Asset $comp $base $composition
    $prefabSource=Read-Base "$($a)_$side.def"
    if($joint -and $LoadPlates -and $side -eq 'Server'){
        $prefabSource.'$Bundles'.Game2=$base.'$Bundles'.Game2
    }
    Write-Asset $side $prefabSource @{_entity=$entity}
}
Write-Asset Binding (Read-Base "$a.def") @{ServerComposite=$ids.ServerComposition;ClientPrefab=$ids.Client}

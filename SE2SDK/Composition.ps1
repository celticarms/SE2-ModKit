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
    if($side -eq 'Server' -and $BlockType -eq 'Battery' -and $moduleCount -ne 4){Set-BatteryModules $composition $entity}
    if($BlockType -eq 'Piston' -and !$assetPrefix -and $side -eq 'Client'){$entity.ObjectBuilders=$shaftObjects}
    Write-Asset $comp $base $composition
    Write-Asset $side (Read-Base "$($a)_$side.def") @{_entity=$entity}
}
Write-Asset Binding (Read-Base "$a.def") @{ServerComposite=$ids.ServerComposition;ClientPrefab=$ids.Client}

# Bind each moving collider and the corresponding render child to the same generated model.
$shafts=Read-Base "$($shaft)_PistonBlockColliderDefinition.def"
$members=$shafts.'$Value'.SubParts
$objects=(Read-Base "$($shaft)_Client.def").'$Value'._entity.ObjectBuilders
$hierarchy=$objects.Changed|Where-Object {$_.Value.Children}
$children=$hierarchy.Value.Children
if($members.Keys.Count -ne 4 -or $children.Keys.Count -ne 4){throw 'Unexpected piston hierarchy.'}
$updates=@()
$childUpdates=@()
foreach($i in 1..4){
    $n="Shaft$i"
    $model=Get-Content "$art/Body.model" -Raw|ConvertFrom-Json -AsHashtable
    foreach($ext in 'fbx','gltf','model'){Save-Meta "$art/$n.$ext" (New-ContentId "$n.$ext") @()}
    $mv=$model.'$Value'
    $paint=if($i%2){'PaintedMetalDarker'}else{'PaintedMetalColorable'}
    $mv.MaterialAssignments=@($mv.MaterialAssignments|Where-Object MaterialName -eq $paint)
    $mv.GeometryAssets=@($mv.GeometryAssets[0])
    $mv.GeometryAssets[0].AssetReference='{G}'+(New-ContentId "$n.fbx")
    $mv.GeometryAssets[0].UsedMaterials=@($paint)
    $mv.CollisionShapesAsset.AssetReference='{G}'+(New-ContentId "$n.gltf")
    Save-Json "$art/$n.model" $model
    $modelRef='{G}'+(New-ContentId "$n.model")
    $phys=Get-Content (Get-Item "$root/$($shaft)S$($i)*ModelComponentDefinition.def").FullName -Raw|ConvertFrom-Json -AsHashtable
    $visual=Read-Base "$($shaft)_S$($i)_BlockModelComponentDefinition.def"
    $piece=Read-Base "$($shaft)_S$i.def"
    $slots=$piece.'$Value'.Components
    $slot=[array]::IndexOf($slots.Value.Definition,$visual.'$Value'.Guid)
    if($slot -lt 0 -or $members.Changed[$i-1].Value.Model -ne $phys.'$Value'.Guid -or
        $children.Changed[$i-1].Value.Definition -ne $piece.'$Value'.Guid){throw "Incompatible $n definitions."}
    Write-Asset "$($n)Physics" $phys @{Model=$modelRef}
    Write-Asset "$($n)Visual" $visual @{Model=$modelRef}
    $slots[$slot].Value.Definition=$ids["$($n)Visual"]
    Write-Asset $n $piece $piece.'$Value' New
    $child=[ordered]@{'$ObjectId'=$children.Changed[$i-1].Value.'$ObjectId'}
    $child.Definition=$ids[$n]
    $childUpdates+=[ordered]@{Kind='Update';Index=($i-1);Value=$child}
    $updates+=[ordered]@{Kind='Update';Index=($i-1);Value=@{
        Model=$ids["$($n)Physics"]
        BaseTransform=@{Transform=@{Position=[ordered]@{X=.125;Y=.125;Z=.125}}}
    }}
}
Write-Asset ShaftCollider $shafts @{SubParts=[ordered]@{'$DeltaEncoded'=$true;Keys=$members.Keys;Changed=$updates;Removed=@()}}
$map[$shafts.'$Value'.Guid]=$ids.ShaftCollider
$childDelta=[ordered]@{'$DeltaEncoded'=$true;Keys=$children.Keys;Changed=$childUpdates;Removed=@()}
$shaftObjects=[ordered]@{'$DeltaEncoded'=$true;Keys=$objects.Keys;Changed=@([ordered]@{
    Kind='Update';Index=$hierarchy.Index;Value=[ordered]@{'$Type'=$hierarchy.Value.'$Type';Children=$childDelta}
});Removed=@()}

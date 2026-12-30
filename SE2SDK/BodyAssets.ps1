# Called from New-SE2Content after the content ID helpers are available.
if(!$Sdk){throw 'Body generation needs -Sdk to resolve material and collision references.'}
$templates="$Sdk/GameData/Vanilla/Assets/Blocks/Assembler/Assembler/500/Models"
$base="$templates/Non_Fractured/Base/Assembler_Base"
$materialData=(Get-Content "$base.model" -Raw|ConvertFrom-Json -AsHashtable).'$Value'.MaterialAssignments
if(!$BodyFolder){
    $light=Read-Base 'BlockMaterials/PBRLightBulbColorIndicator.def'
    if($light.'$Type' -notlike '*PBREmissiveMaterialDefinitionObjectBuilder'){throw 'Missing indicator material.'}
    ($materialData|Where-Object MaterialName -eq 'EmissiveGreen').MaterialReference=$light.'$Value'.Guid
}
$art=New-Item -ItemType Directory "$folder/$($assetPrefix)BodyArt"
Save-Meta $art.FullName (New-ContentId 'body-art') @()
if(!$BodyFolder){. "$PSScriptRoot/Layout.ps1"}
if($TrimTexture -or $TrimMaterial){
    $materialsRoot="$Sdk/GameData/Vanilla/Assets/BlockMaterials"
    $pbr=Get-Content "$materialsRoot/PaintedMetalYellow.def" -Raw|ConvertFrom-Json -AsHashtable
    if($TrimMaterial){
        $pbr=Get-Content -LiteralPath $TrimMaterial -Raw|ConvertFrom-Json -AsHashtable
        if($pbr.'$Type' -ne 'VRage:Keen.VRage.Core.Render.Materials.Templates.PBRMaterialDefinitionObjectBuilder'){throw 'Expected a VRage PBR material.'}
    }
    if($TrimTexture){
        $png=Get-Item -LiteralPath $TrimTexture
        if($png.Extension -ne '.png' -or $png.Length -gt 32MB -or ([BitConverter]::ToString((Get-Content -LiteralPath $png.FullName -AsByteStream -TotalCount 8))) -ne '89-50-4E-47-0D-0A-1A-0A'){throw 'Expected a PNG up to 32 MB.'}
        Copy-Item -LiteralPath $png.FullName -Destination "$art/Trim.png"
        Save-Meta "$art/Trim.png" (New-ContentId 'trim-png') @()
        $cm=Get-Content "$materialsRoot/PaintedMetalYellow/PaintedMetalYellow_cm.comptex" -Raw|ConvertFrom-Json -AsHashtable
        foreach($channel in $cm.'$Value'.PresetModel.TextureSourceModels[0..2]){$channel.Texture='{G}'+(New-ContentId 'trim-png')}
        $cm.'$Value'.PresetModel.TextureSourceModels[3].Texture=$null
        Save-Json "$art/Trim_cm.comptex" $cm
        Save-Meta "$art/Trim_cm.comptex" (New-ContentId 'trim-cm') @()
        $pbr.'$Value'.ColorMetalTexture='{G}'+(New-ContentId 'trim-cm')
    }
    Write-Asset Trim $pbr $pbr.'$Value' New
    ($materialData|Where-Object MaterialName -eq $Accent).MaterialReference=$ids.Trim
}
$stages='Frame','Assembly','Body','Damaged','Fracture'
if(!$BodyFolder){
    $geometryOptions=@()
    if($joint){$geometryOptions+=@("--joint")}
    if($BlockType -eq "Piston" -and !$assetPrefix){$geometryOptions+=@("--shaft",$ShaftWidth.ToString([cultureinfo]::InvariantCulture))}
    & $Blender --background --factory-startup --python-exit-code 1 --python "$PSScriptRoot/Build-Body.py" -- $art.FullName $Accent @geometryOptions *> "$out/$($assetPrefix)geometry.log"
    if($LASTEXITCODE){throw "Geometry generation failed. See $out/$($assetPrefix)geometry.log"}
}
if(!$BodyFolder){
    foreach($shape in 'Pieces','Shell'){ Save-Meta "$art/$shape.gltf" (New-ContentId "$shape.gltf") @() }
    $break=Read-Base "$($a)_BreakableBlockDefinition.def"
    $bands=5
    if($joint -and @($layout.Width,$layout.Height,$layout.Depth).Where({$_ -lt 1}).Count){$bands=2;$layout.Critical=@(1)}
    $add=@(foreach($i in $layout.Critical|Sort-Object -Unique){if($i -ne 3){@{Id=('Fracture_{0:00}' -f [int]$i)}}})
    $remove=@(@{Id='Fracture_12'},@{Id='Fracture_13'})
    if(3 -notin $layout.Critical){$remove+=@{Id='Fracture_03'}}
    Write-Asset Breakable $break @{CriticalFractures=New-SetChange $add $remove}
    $map[$break.'$Value'.Guid]=$ids.Breakable
}
$refs=@{}
foreach($stage in $stages){
    $meshId=New-ContentId "$stage.fbx"
    $modelId=New-ContentId "$stage.model"
    if($BodyFolder){Copy-Item -LiteralPath "$BodyFolder/$stage.fbx" -Destination $art.FullName}
    if(!(Get-Item "$art/$stage.fbx").Length){throw "Empty geometry for $stage"}
    Save-Meta "$art/$stage.fbx" $meshId @()
    $stock=switch($stage){
        'Fracture' {"$templates/Fractured/Assembler_Fractured"}
        'Damaged' {"$templates/Deformed/Assembler_Deformed"}
        default {$base}
    }
    $collider=(Get-Content "$stock.model" -Raw|ConvertFrom-Json -AsHashtable).'$Value'.CollisionShapesAsset.AssetReference
    if($BodyFolder -and (Test-Path -LiteralPath "$BodyFolder/$stage.hkt")){
        $collisionId=New-ContentId "$stage.hkt"
        Copy-Item -LiteralPath "$BodyFolder/$stage.hkt" -Destination $art.FullName
        Save-Meta "$art/$stage.hkt" $collisionId @()
        $collider="{G}$collisionId"
    }
    if(!$BodyFolder){
        $shape=if($stage -in 'Damaged','Fracture'){'Pieces'}else{'Shell'}
        $collider='{G}'+(New-ContentId "$shape.gltf")
    }
    if(!$collider){throw "Missing collision reference for $stage"}
    $names=@('PaintedMetalColorable','PaintedMetalDarker',$Accent)
    if($stage -ne 'Frame'){$names+='Chrome'}
    if($stage -eq 'Body' -and ($BodyFolder -or $layout.PortList.Count -gt 0)){$names+='EmissiveGreen'}
    if($BodyFolder){$names=@(Get-Content -LiteralPath "$BodyFolder/$stage.materials.txt" |Where-Object {$_})}
    $materials=@($materialData|Where-Object {$_.MaterialName -in $names})
    if(!$names.Count -or $materials.Count -ne $names.Count){throw "Unknown or duplicate material in $stage"}
    $zero=@{X=0;Y=0;Z=0}
    $geometry=@()
    foreach($lod in 0..4){
        $file=if($lod){"${stage}_$lod.fbx"}else{"$stage.fbx"}
        $used=$names
        if($lod){
            if($BodyFolder -and (Test-Path -LiteralPath "$BodyFolder/$file")){Copy-Item -LiteralPath "$BodyFolder/$file" -Destination $art.FullName}
            if(!(Test-Path -LiteralPath "$art/$file")){break}
            $meshId=New-ContentId $file
            Save-Meta "$art/$file" $meshId @()
            $used=if($BodyFolder){Get-Content -LiteralPath "$BodyFolder/${stage}_$lod.materials.txt"}elseif($lod -eq 1){'PaintedMetalColorable','PaintedMetalDarker',$Accent}else{'PaintedMetalColorable'}
        }
        $geometry+=[ordered]@{AssetReference="{G}$meshId";UsedMaterials=@($used);Transformations=@{Translation=$zero;Rotation=$zero;Scale=1}}
    }
    Save-Json "$art/$stage.model" ([ordered]@{
        '$Bundles'=@{'System.Runtime'='1.0.0.0';VRage='4.0.0.3009'}
        '$Type'='VRage:Keen.VRage.ContentPipeline.Models.ModelAssetData'
        '$Value'=[ordered]@{
            MaterialAssignments=$materials;MaterialStateOverrides=@()
            GeometryAssets=$geometry
            SnapToGrid=$false;SuggestedModelSize=$null
            CollisionShapesAsset=[ordered]@{AssetReference=$collider;GroupsByFracture=@();GeneratePreciseCollider=$true}
        }
    })
    Save-Meta "$art/$stage.model" $modelId @()
    $refs[$stage]="{G}$modelId"
}
$bodyBase=Read-Base "$($a)_BlockModelDefinition.def"
$old=$bodyBase.'$Value'.BuildProgressModels
$changes=@(for($i=0;$i -lt $old.Count;$i++){
    $ratio=$old[$i].Value.BuildRatioLowerBound
    $threshold=if($BodyFolder){.3}else{$layout.AssemblyAt}
    $mesh=if($ratio -ge 1){$refs.Body}elseif($ratio -ge $threshold){$refs.Assembly}else{$refs.Frame}
    [ordered]@{Kind='Update';Index=$i;Value=@{Model=$mesh}}
})
function New-Replacements($target){
    [ordered]@{'$DeltaEncoded'=$true;RemovedKeys=@();ModifiedKeys=@(foreach($key in 'Frame','Assembly'){
        [ordered]@{'$Key'=$refs[$key];'$Value'=$target}
    })}
}
$bodyFields=[ordered]@{
    Model=$refs.Body;FractureModel=$refs.Fracture;DamagedModel=$refs.Damaged
    DamagedReplacementModels=New-Replacements $refs.Damaged
    FractureReplacementModels=New-Replacements $refs.Fracture
    BuildProgressModels=[ordered]@{'$DeltaEncoded'=$true;Keys=@($old.Key);Changed=$changes;Removed=@()}
}
if(!$BodyFolder){
    $dummies=$bodyBase.'$Value'.Dummies
    $links=@(foreach($entry in $dummies.Changed){
        $point=Get-LayoutPosition $entry.Value
        $row=1+[Math]::Clamp([int][Math]::Floor(($point.Y-.125)*$bands/$layout.Height+$bands/2),0,($bands-1))
        $change=@{Transform=@{Transform=@{Position=$point}}}
        if($entry.Value.SupportingFracture.Id){$change.SupportingFracture=@{Id=('Fracture_{0:00}' -f $row)}}
        [ordered]@{Kind='Update';Index=$entry.Index;Value=$change}
    })
    $bodyFields.Dummies=[ordered]@{'$DeltaEncoded'=$true;Keys=$dummies.Keys;Changed=$links;Removed=@()}
}
if(!$BodyFolder){
    # Reindex the local model changes. Preserve non-conveyor dummies.
    $removed=@();$newKeys=@();$newEntries=@()
    foreach($entry in $dummies.Changed){
        $v=$entry.Value
        $change=$links[$entry.Index].Value
        $v.Transform.Transform.Position=$change.Transform.Transform.Position
        if($change.SupportingFracture){$v.SupportingFracture=$change.SupportingFracture}
        $face=$null
        if($v.Name -match '^LargeConveyor_(\w+)_01$'){
            $face=$Matches[1]
            $ports=@($layout.PortList|Where-Object Face -eq $face)
            if(!$ports.Count){$removed+=$dummies.Keys[$entry.Index];continue}
            $serial=0
            foreach($port in $ports){
                $serial++
                $copy=$v|ConvertTo-Json -Depth 24|ConvertFrom-Json -AsHashtable
                $prefix=if($port.Size -eq .5){'Small'}else{'Large'}
                $copy.Name=('{0}Conveyor_{1}_{2:00}' -f $prefix,$face,$serial)
                $copy.HighlightSection.Id=$copy.Name
                $copy.Scale.X=$copy.Scale.Y=$port.Size
                $pos=$copy.Transform.Transform.Position
                $pos[[string]$axes[$face][0]]=.125+$port.U
                $pos[[string]$axes[$face][1]]=.125+$port.V
                $row=1+[Math]::Clamp([int][Math]::Floor(($pos.Y-.125)*$bands/$layout.Height+$bands/2),0,($bands-1))
                $copy.SupportingFracture.Id='Fracture_{0:00}' -f $row
                if($serial -eq 1){
                    $newKeys+=$dummies.Keys[$entry.Index]
                    $op='Update'
                }else{
                    $newKeys+=New-ContentId "port-$face-$serial"
                    $op='Insert'
                }
                $newEntries+=[ordered]@{Kind=$op;Index=$newEntries.Count;Value=$copy}
            }
            continue
        }
        $newKeys+=$dummies.Keys[$entry.Index]
        $newEntries+=[ordered]@{Kind='Update';Index=$newEntries.Count;Value=$change}
    }
    if($BlockType -eq 'Battery'){
        $batteryModel=(Read-Base 'Blocks/Batteries/Battery/250/Battery250_BlockModelDefinition.def').'$Value'
        $cells=@($batteryModel.Dummies.Changed.Value|Where-Object Name -Match '^Cell(Slot|Action) [0-3]$')
        if($cells.Count -ne 8){throw 'Expected four battery cell slot and action pairs.'}
        foreach($n in 0..($moduleCount-1)){
          foreach($kind in 'CellSlot','CellAction'){
            $template=$cells|Where-Object Name -eq "$kind $($n%4)"
            $cell=$template|ConvertTo-Json -Depth 32|ConvertFrom-Json -AsHashtable
            $cell.Name="$kind $n"
            $cell.Transform.Transform.Position.Y=.125+([Math]::Ceiling($moduleCount/2.0)-1)*.25-[Math]::Floor($n/2.0)*.5
            $pos=$cell.Transform.Transform.Position
            $pos.Z+=1.25-$layout.Depth/2
            $row=1+[Math]::Clamp([int][Math]::Floor(($pos.Y-.125)*$bands/$layout.Height+$bands/2),0,($bands-1))
            $cell.SupportingFracture=@{Id=('Fracture_{0:00}' -f $row)}
            $newKeys+=New-ContentId $cell.Name
            $newEntries+=[ordered]@{Kind='Insert';Index=$newEntries.Count;Value=$cell}
          }
        }
    }
    $bodyFields.Dummies=[ordered]@{'$DeltaEncoded'=$true;Keys=$newKeys;Changed=$newEntries;Removed=$removed}
}
if($joint){Set-JointPivot}
Write-Asset Body $bodyBase $bodyFields
$map[$bodyBase.'$Value'.Guid]=$ids.Body
Save-Json "$out/$($assetPrefix)BodyIds.json" $refs

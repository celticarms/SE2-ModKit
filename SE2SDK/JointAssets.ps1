# The installed prefab supplies component types and pivot orientation. Geometry is generated twice.
$shaft,$cap,$driveType=switch($BlockType){
    Hinge {'Blocks/Hinge/250/Hinge250';'Blocks/Hinge/250/HingeHead250';'HingeDefinition'}
    Rotor {'Blocks/Rotor/250/Rotor250';'Blocks/Rotor/250/RotorHead250';'Rotors_HingeDefinition'}
    Piston {'Blocks/Pistons/500/Piston500';'Blocks/Pistons/500/PistonHead250';'PistonDefinition'}
}
function Set-JointPivot {
    $template=if($assetPrefix){$cap}else{$shaft}
    $source=(Read-Base "$($template)_BlockModelDefinition.def").'$Value'
    $pivot=$source.Dummies.Changed.Value|Where-Object Name -eq Pivot
    if(!$pivot){throw "Missing pivot in $template"}
    $pivot.SupportingFracture=$null
    $pivot.HighlightSection=$null
    $p=$pivot.Transform.Transform.Position
    $p.Y=if($assetPrefix){.125-$layout.Height/2}else{.125+$layout.Height/2}
    # Keep the entire head on the opening side of the hinge axis.
    if($BlockType -eq 'Hinge'){$p.X=.125-$layout.Width/2}
    if($BlockType -eq 'Hinge' -and $assetPrefix){
        $pivot.Transform.Transform.Orientation=[ordered]@{X=0;Y=0;Z=0;W=1}
        $pivot.Transform.EulerHint=[ordered]@{X=0;Y=0;Z=0}
    }
    if($assetPrefix){
        if([Math]::Abs($HeadShiftX) -gt $layout.Width/2 -or [Math]::Abs($HeadShiftZ) -gt $layout.Depth/2 -or
           ($BlockType -eq 'Hinge' -and $HeadShiftX)){throw 'Keep pivot on the head face. Hinges support Z offset only.'}
        $p.X-=$HeadShiftX
        $p.Z-=$HeadShiftZ
    }
    $ports=@($newEntries|Where-Object {$_.Value.Name -match "Conveyor_"})
    $bodyFields.Dummies=[ordered]@{
        '$DeltaEncoded'=$true;Keys=@(New-ContentId 'pivot')
        Changed=@([ordered]@{Kind='Insert';Index=0;Value=$pivot})
        Removed=@($bodyBase.'$Value'.Dummies.Keys)
    }
    foreach($port in $ports){
        $bodyFields.Dummies.Keys+=New-ContentId 'joint-port'
        $bodyFields.Dummies.Changed+=[ordered]@{Kind='Insert';Index=1;Value=$port.Value}
    }
    if($ports.Count -ne $layout.PortList.Count){throw 'Missing joint conveyor marker.'}
}
$bindJoint={
    param($isHead)
    $a=if($isHead){$cap}else{$shaft}
    $map=@{}
    foreach($key in 'Body','Breakable'){
        $suffix=if($key -eq 'Body'){'BlockModelDefinition'}else{'BreakableBlockDefinition'}
        $map[(Read-Base "$($a)_$suffix.def").'$Value'.Guid]=$ids[$key]
    }
    $file=Get-Item "$root/$($a)_*BlockDefinition.def"|Where-Object Name -Match '(Powerable|Functional)BlockDefinition.def$'
    if(@($file).Count -ne 1){throw "Ambiguous functional block $a"}
    $original=Get-Content $file.FullName -Raw|ConvertFrom-Json -AsHashtable
    $v=$original.'$Value'
    $display=if($isHead){$ItemName}else{$BlockName}
    Write-Asset Block $original @{BlockKind=$kindId;UIData=@{Name=$display;Icon=$v.UIData.Icon};MountPointGeneratorSettings=@{Directions=$layout.Mounts}}
    $map[$v.Guid]=$ids.Block
    if(!$isHead){
        $drive=Read-Base "$($shaft)_$driveType.def"
        if($drive.'$Value'.TopPrefab -ne (Read-Base "$($cap)_Server.def").'$Value'.Guid){throw 'Unexpected native head binding.'}
        $settings=@{TopPrefab=$ids.HeadServer}
        if($BlockType -eq 'Piston'){
            $settings.DistanceMax=$JointRange
            . "$PSScriptRoot/ShaftAssets.ps1"
        }elseif($JointRange -lt 360){
            $settings.Limits=[ordered]@{X=0;Y=$JointRange}
        }
        Write-Asset Drive $drive $settings
        $map[$drive.'$Value'.Guid]=$ids.Drive
    }
}
$kindId=$ids.Kind
function Write-JointHead {
    $projectIds=$ids
    $assetPrefix='Head'
    $Name="$Name/head"
    $ids=[ordered]@{}
    $map=@{}
    $LayoutFile=$HeadLayoutFile
    if(!$LayoutFile){
        $LayoutFile="$out/DefaultHead.json"
        Save-Json $LayoutFile @{Width=3;Height=2.5;Depth=2.5;Mounts='Up'}
    }
    . "$PSScriptRoot/BodyAssets.ps1"
    . $bindJoint $true
    . "$PSScriptRoot/Composition.ps1"
    foreach($entry in $ids.GetEnumerator()){$projectIds["Head$($entry.Key)"]=$entry.Value}
}

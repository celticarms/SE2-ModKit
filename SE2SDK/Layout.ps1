# Local coordinates are metres about the centre, with the engine's half-cell bias applied on export.
$layout=[ordered]@{Width=2.5;Height=5;Depth=5;Inset=0.01;Mounts='All';Collider='Box';Shapes=@();PortList=$null;AssemblyAt=0.3;Critical=@(3);DamageTilt=4;Disabled=@();Extra=@{};Tool=$null;Ports=@{}}
if($LayoutFile){
    if(!$CustomBody -or $BodyFolder){throw 'Layout editing requires a generated body.'}
    $settings=Get-Content -LiteralPath $LayoutFile -Raw|ConvertFrom-Json -AsHashtable
    foreach($key in $settings.Keys){
        if(!$layout.Contains($key)){throw "Unknown layout property $key"}
        $layout[$key]=$settings[$key]
    }
}
$minSize=if($joint){.5}else{2.5}
if($joint){
    if($Assembly -in 'Lift','LiftRotor' -and ($layout.Width -gt 2.5 -or $layout.Depth -gt 2.5 -or ($assetPrefix -and $layout.Height -ne .5))){
        throw 'Use a lift base and head up to 2.5 m across and a 0.5 m high head.'
    }
    if($Assembly -eq 'Pair' -and ($layout.Width -gt 6 -or
       ($assetPrefix -and $BlockType -ne 'Piston' -and
        ($layout.Width+$layout.Depth+2*[Math]::Abs($HeadShiftZ)+2*[Math]::Abs($HeadShiftX)) -gt 7))){
        throw 'Reduce the width or swept head envelope for the 7.5 m pair spacing.'
    }
    $layout.PortList=@()
    $layout.Ports=@{}
    $layout.Extra=@{}
    if($JointPorts -ne 'None'){
        $face=if($assetPrefix){'Top'}else{'Bottom'}
        $layout.PortList=@(@{Face=$face;U=0;V=0;Size=if($JointPorts -eq 'Large'){1.5}else{.5}})
    }
    if($BlockType -eq 'Piston' -and !$assetPrefix){
        $limit=[Math]::Min([double]$layout.Width,[double]$layout.Depth)*.85
        if(!$ShaftWidth){$ShaftWidth=[Math]::Min(1.5,$limit*.8)}
        if($ShaftWidth -lt .1 -or $ShaftWidth -gt $limit){throw 'Shaft width must fit within 85% of the base cross section.'}
        if($autoRange){$JointRange=[Math]::Min(15.0,3.0*$layout.Height)}
        if($PressureMPa){
            $fast=$JointRange*$annulus*60/($FlowLpm*1000)
            $slow=$JointRange*$area*60/($FlowLpm*1000)
            if($Assembly -in 'Lift','LiftRotor'){
                if($fast*2 -lt 2 -or $slow*2 -gt 27){throw 'Shared pump requires 2 to 27 seconds per stroke.'}
            }elseif($fast -lt 4 -or $slow -gt 28){throw 'Adjust flow so both strokes take 4 to 28 seconds for sampling.'}
        }
        if($JointRange -gt 3.6*$layout.Height){throw 'Each of the four shaft sections needs at least 10% overlap. Shorten the stroke or increase base height.'}
    }
}
foreach($k in 'Width','Height','Depth'){
    $x=[double]$layout[$k]
    if(![double]::IsFinite($x) -or $x -lt $minSize -or $x -gt 10 -or ($x*2)%1){throw "$k must be $minSize to 10 metres in half-metre increments."}
}
if(![double]::IsFinite($layout.Inset) -or $layout.Inset -lt 0 -or $layout.Inset -gt .12){throw 'Collision inset must be between 0 and 0.12 m.'}
if($layout.Mounts -cnotmatch '^(All|(Forward|Backward|Left|Right|Up|Down)(, (Forward|Backward|Left|Right|Up|Down))*)$'){throw 'Invalid mounting faces.'}
$extent=@{X=$layout.Width;Y=$layout.Height;Z=$layout.Depth}
$axes=@{Front='XYZ';Back='XYZ';Left='ZYX';Right='ZYX';Top='XZY';Bottom='XZY'}
if($layout.Collider -cnotin 'Box','Convex','Compound'){throw 'Choose Box, Convex or Compound.'}
foreach($key in @($layout.Disabled)+@($layout.Extra.Keys)){if($key -cnotin $axes.Keys){throw "Unknown face $key"}}
foreach($face in $layout.Ports.Keys){if(!$axes.ContainsKey($face)){throw "Unknown port $face"}}
foreach($face in $axes.Keys){
    $order=$axes[$face]
    $uv=$layout.Ports[$face]
    if(!$uv){
        $uv=switch($face){
            {$_ -in 'Left','Right'} {1.25,-1.25}
            {$_ -in 'Front','Back'} {0,-1.25}
            default {0,1.25}
        }
        for($j=0;$j -lt 2;$j++){
            $limit=[Math]::Max(0.0,$extent[[string]$order[$j]]/2-.75)
            $uv[$j]=[Math]::Clamp([double]$uv[$j],-$limit,$limit)
        }
    }
    if($uv.Count -ne 2){throw "Expected two offsets for $face"}
    for($j=0;$j -lt 2;$j++){
        $v=[double]$uv[$j]
        if(![double]::IsFinite($v) -or [Math]::Abs($v) -gt [Math]::Max(0.0,$extent[[string]$order[$j]]/2-.75) -or ($v*4)%1){throw "Port $face outside face or off 25 cm grid."}
    }
    $layout.Ports[$face]=$uv
    if($layout.Extra.Contains($face)){
        $pair=$layout.Extra[$face]
        if($pair.Count -ne 2 -or $face -in $layout.Disabled){throw "Invalid second port on $face"}
        for($j=0;$j -lt 2;$j++){
            $v=[double]$pair[$j]
            if(![double]::IsFinite($v) -or [Math]::Abs($v) -gt [Math]::Max(0.0,$extent[[string]$order[$j]]/2-.75) -or ($v*4)%1){throw "Second port on $face outside bounds or off grid."}
        }
        if([Math]::Abs($pair[0]-$uv[0]) -lt 1.5 -and [Math]::Abs($pair[1]-$uv[1]) -lt 1.5){throw "Overlapping ports on $face"}
    }
}
if($null -eq $layout.PortList){
    $layout.PortList=@(foreach($face in $axes.Keys){
        if($face -in $layout.Disabled){continue}
        foreach($group in $layout.Ports,$layout.Extra){
            if($group.Contains($face)){@{Face=$face;U=$group[$face][0];V=$group[$face][1];Size=1.5}}
        }
    })
}
$accepted=@()
foreach($port in $layout.PortList){
    if($port.Face -cnotin $axes.Keys -or $port.Size -notin .5,1.5){throw 'Invalid port face or size.'}
    $order=$axes[$port.Face]
    foreach($j in 0,1){
        $coordinate=$port[@('U','V')[$j]]
        if($null -eq $coordinate -or ![double]::IsFinite($coordinate) -or ($coordinate*4)%1 -or
            [Math]::Abs([double]$coordinate) -gt ($extent[[string]$order[$j]]-$port.Size)/2){throw "Port outside $($port.Face) or off grid."}
    }
    foreach($other in $accepted){
        $spacing=($port.Size+$other.Size)/2
        if($other.Face -eq $port.Face -and [Math]::Abs($port.U-$other.U) -lt $spacing -and [Math]::Abs($port.V-$other.V) -lt $spacing){throw "Overlapping ports on $($port.Face)"}
    }
    $accepted+=$port
}
if($layout.AssemblyAt -notin 0.1,0.2,0.3,0.5333,0.7667 -or $layout.DamageTilt -lt 0 -or $layout.DamageTilt -gt 15){throw 'Invalid construction threshold or damage tilt.'}
if(!$layout.Critical.Count -or @($layout.Critical|Where-Object {$_ -notin 1..5}).Count){throw 'Choose critical bands from 1 to 5.'}
if($layout.Collider -eq 'Compound' -and !$layout.Shapes.Count){
    if($layout.Height-2*$layout.Inset -lt .7 -or $layout.Width-2*$layout.Inset -lt .64 -or $layout.Depth-2*$layout.Inset -lt .64){throw "Small compound shells require explicit boxes."}
    $x=$layout.Width/2-$layout.Inset;$y=$layout.Height/2-$layout.Inset;$z=$layout.Depth/2-$layout.Inset
    $layout.Shapes=@(foreach($sign in -1,1){
        ,@(0,($sign*($y-.16)),0,(2*$x),.32,(2*$z))
        foreach($end in -1,1){,@(($sign*($x-.16)),0,($end*($z-.16)),.32,(2*$y-.64),.32)}
    })
    $layout.Shapes+=,@(0,($layout.Height*.23),0,($layout.Width*.84),($layout.Height*.24),($layout.Depth*.8))
}
foreach($box in $layout.Shapes){
    if($box.Count -ne 6){throw 'Expected X,Y,Z,width,height,depth.'}
    foreach($j in 0..2){
        $limit=$extent[[string]'XYZ'[$j]]
        if(![double]::IsFinite($box[$j]+$box[$j+3]) -or $box[$j+3] -lt .025 -or 2*[math]::Abs([double]$box[$j])+$box[$j+3] -gt $limit+.00001){throw 'Collider outside body or too thin.'}
    }
}
Save-Json "$out/$($assetPrefix)Layout.json" $layout
function Get-LayoutPosition($dummy){
    $pos=$dummy.Transform.Transform.Position
    $p=@{}
    foreach($axis in 'X','Y','Z'){
        $scale=$extent[$axis]/$(if($axis -eq 'X'){2.5}else{5})
        $p[$axis]=.125+($pos[$axis]-.125)*$scale
    }
    if($dummy.Name -match '^LargeConveyor_(\w+)_01$'){
        $face=$Matches[1];$order=$axes[$face]
        $p[[string]$order[0]]=.125+$layout.Ports[$face][0]
        $p[[string]$order[1]]=.125+$layout.Ports[$face][1]
        $normal=[string]$order[2]
        $p[$normal]=.125+[Math]::Sign($pos[$normal]-.125)*$extent[$normal]/2
    }
    if($dummy.Name -eq 'SideDeviceSubpart' -and $null -ne $layout.Tool){
        if($layout.Tool.Count -ne 3){throw 'Tool anchor needs X, Y, Z.'}
        foreach($j in 0..2){
            $axis=[string]'XYZ'[$j];$v=[double]$layout.Tool[$j]
            if(![double]::IsFinite($v) -or [Math]::Abs($v) -gt $extent[$axis]/2){throw "Tool anchor outside $axis bounds."}
            $p[$axis]=.125+$v
        }
    }
    return $p
}

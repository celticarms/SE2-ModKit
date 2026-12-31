# Read a single completed lift run. The same Playtest folder may hold older runs.
param([Parameter(Mandatory)][string]$LogPath,[int]$GameProcessId,
      [ValidateRange(1,20)][int]$Cycles=10,[int]$Plates=300,[double]$Travel=4,[switch]$FaultTest,[switch]$Turntable,[switch]$Hydraulics,[switch]$Service,[switch]$StressTest,[switch]$RestoredDent,[switch]$MachineProgram,[switch]$RobotGraph,[switch]$ArmDemo,[switch]$Transfer)
$ErrorActionPreference='Stop'
$lines=Get-Content -LiteralPath $LogPath
if(!$GameProcessId){
    $start=$lines|Where-Object {$_ -match 'Starting SpaceEngineers2'}|Select-Object -Last 1
    if($start -notmatch 'pid=(\d+) '){throw 'No game start in log.'}
    $GameProcessId=[int]$Matches[1]
}
$lines=@($lines|Where-Object {$_.Contains(" pid=$GameProcessId ")})
if(!($lines -match 'Lift creative=False') -or !($lines -match 'Lift Survival deck .* shared True') -or
   !($lines -match "Lift PASS $Cycles cycles, .* returned $Plates plates,") -or
   @($lines -match 'Lift support Static ').Count -ne 2*$Cycles){throw 'Missing Survival, static supports or final cargo check.'}
if($FaultTest){
    foreach($check in 'overload','power loss','emergency','mechanical failure'){
        if(@($lines -match "Lift $check PASS ").Count + @($lines -match "Lift $check PASS$").Count -ne 1){throw "Failed $check check"}
    }
}
$initialDistance=0
$startRecord=@($lines -match 'Service start ')
if($startRecord.Count -eq 1 -and $startRecord[0] -match 'records (\d+) wear (\S+) travel (\S+)'){
    $initialCount=[long]$Matches[1]
    $initialWear=[double]$Matches[2]
    $initialDistance=[double]$Matches[3]
}
if($Transfer){
    foreach($check in 'grip PASS payload \d+ wrong peer refused','avoidance segments ([2-9]|[1-9]\d+) speed','tool PASS range','deposit PASS'){
        if(@($lines -match "Transfer $check").Count -ne 1){throw "Missing transfer check $check"}
    }
    foreach($stage in 'raise','carry','lower','retreat','home'){
        $reading=@($lines -match "Transfer $stage None payload ")
        if($reading.Count -ne 1 -or $reading[0] -notmatch 'payload (\S+) (\S+) (\S+) slide (\S+) samples (\d+)'){throw "Missing $stage"}
        $x=if($stage -eq 'raise'){7.5}else{6}
        $y=if($stage -eq 'raise'){0}else{3}
        $z=if($stage -in 'raise','carry'){1.5}elseif($stage -eq 'lower'){.05}else{0}
        $lift=if($stage -eq 'lower'){.05}else{1.5}
        if(!([Math]::Abs([double]$Matches[1]-$x) -lt .15 -and [Math]::Abs([double]$Matches[2]-$y) -lt .15 -and
             [Math]::Abs([double]$Matches[3]-$z) -lt .10 -and [Math]::Abs([double]$Matches[4]-$lift) -lt .025 -and
             [int]$Matches[5] -gt 1)){throw "Bad measured position at $stage"}
    }
}
if($ArmDemo){
    foreach($pattern in 'Arm linked shoulder and elbow','Arm scan PASS obstacles [1-9]\d* 3D segments ([2-9]|[1-9]\d+)$','Arm custom PASS ArmPick 6,3$'){
        if(@($lines -match $pattern).Count -ne 1){throw "Missing arm result $pattern"}
    }
    foreach($phase in 'reach','return'){
        $record=@($lines -match "Arm $phase None tip ")
        if($record.Count -ne 1 -or $record[0] -notmatch 'tip (\S+) (\S+) angles (\S+) (\S+) samples (\d+) nearby (\d+)'){throw "Missing $phase measurement"}
        $x=if($phase -eq 'reach'){6}else{7.5}
        $y=if($phase -eq 'reach'){3}else{0}
        if(!([Math]::Abs([double]$Matches[1]-$x) -lt .08 -and
             [Math]::Abs([double]$Matches[2]-$y) -lt .08 -and [int]$Matches[5] -gt 1 -and
             [int]$Matches[6] -gt 0)){throw "Unexpected $phase tool feedback"}
    }
}
if($RobotGraph){
    foreach($check in 'discovery 3 joints 4 grids','source editor','graph PASS detours 2 samples [1-9]','reach None segments [2-9]','home None segments [2-9]'){
        if(@($lines -match "Robot $check").Count -ne 1){throw "Missing robot check $check"}
    }
    $stop=@($lines -match 'Robot sweep PASS')
    if($stop.Count -ne 1 -or $stop[0] -notmatch 'stopped (\S+) m samples (\d+)' -or
        !([double]$Matches[1] -gt .05 -and [double]$Matches[1] -lt .205 -and [int]$Matches[2] -ge 3)){throw "Bad sweep stop"}
}
if($MachineProgram){
    if(@($lines -match 'Machine guards PASS preflight and timeout').Count -ne 1){throw 'Missing motion guards.'}
    foreach($label in 'Machine obstruction PASS','Machine logic PASS','Machine route PASS'){
        if(@($lines -match $label).Count -ne 1){throw "Missing $label"}
    }
    $samples=@($lines -match 'Machine index ')
    if($samples.Count -lt 1 -or $samples.Count -gt 16 -or !($lines -match "Machine route PASS $($samples.Count) waypoints")){throw 'Incomplete route.'}
    $point=0
    foreach($sample in $samples){
        if($sample -notmatch 'Machine index (\d+)/(\d+) height (\S+) left (\S+) right (\S+) angle (\S+) goal (\S+)$'){throw 'Invalid waypoint'}
        $point++
        if(!([int]$Matches[1] -eq $point -and [int]$Matches[2] -eq $samples.Count -and
             [Math]::Abs([double]$Matches[4]-[double]$Matches[3]) -le .00601 -and
             [Math]::Abs([double]$Matches[5]-[double]$Matches[3]) -le .00601 -and
             [Math]::Abs([double]$Matches[6]-[double]$Matches[7]) -le .00401)){throw "Incorrect waypoint $point"}
    }
    $park=@($lines -match 'Machine program PASS ')
    if($park.Count -ne 1 -or $park[0] -notmatch 'left (\S+) right (\S+) angle (\S+)$'){throw 'Missing home feedback.'}
    if(!([Math]::Abs([double]$Matches[1]) -le .00601 -and
         [Math]::Abs([double]$Matches[2]) -le .00601 -and
         [Math]::Abs([double]$Matches[3]) -le .00401)){throw 'Incorrect home feedback.'}
}
if($RestoredDent -and !($lines -match 'Service restored dent PASS 0\.0*[1-9]')){throw 'Missing restored shape.'}
if($StressTest){
    if(!($lines -match 'Maintenance terminal PASS .* stop/reset') -or !($lines -match 'Service spray [1-9]\d* frames')){throw 'Missing terminal or spray.'}
    $hit=@($lines -match 'Service automatic damage')
    if($hit.Count -ne 1 -or $hit[0] -notmatch 'damage (\S+) MPa (\S+) to (\S+) HP shift (\S+)'){throw 'Missing damage sample.'}
    if(!([double]$Matches[1] -ge 10 -and [double]$Matches[2] -gt [double]$Matches[3] -and [double]$Matches[4] -gt .00001)){throw 'No overload damage.'}
}
if($Service){
    if($null -eq $initialCount){throw 'Missing initial service record.'}
    $final=@($lines -match 'Service history PASS')
    if($final.Count -ne 1 -or $final[0] -notmatch 'records (\d+) wear (\S+) travel (\S+) m lost (\S+) L'){throw 'Missing history check.'}
    if([long]$Matches[1] -ne ($initialCount+2*$Cycles+6*[int][bool]$FaultTest) -or
        [double]$Matches[2] -lt $initialWear -or
        [Math]::Abs([double]$Matches[3]-$initialDistance-2*$Cycles*$Travel) -gt .05*$Cycles){throw 'Unexpected service totals.'}
    if($FaultTest){
        foreach($name in 'leak','repair','refill'){
            if(@($lines -match "Service $name PASS ").Count -ne 1){throw "Missing $name check."}
        }
        if(!($lines -match 'Service dent 0\.\d*[1-9]') -or !($lines -match 'Service repair PASS .* residual 0\.00000')){
            throw 'Missing dent or straightening result.'
        }
    }
}
if($Hydraulics){
    if(!($lines -match 'Hydraulic pump .* pipe .* fluid .*Current = ') -or
        !($lines -match 'Lift station None reservoir .* motor [1-9\d]*\.?\d+ kW True')){throw 'Missing powered station.'}
    if($FaultTest){
        foreach($check in 'Yield','Fatigue','Wear','pipe rupture'){
            if(@($lines -match "Lift $check PASS ").Count -ne 1){throw "Missing $check trip."}
        }
    }
    $balances=@($lines -match 'Lift balance ')
    $rods=@($lines -match 'Lift rod ')
    if($balances.Count -ne 2*$Cycles -or $rods.Count -ne $balances.Count){throw 'Missing life or fluid samples.'}
    $fatigue=$wear=0
}
if($Turntable){
    $angles=@($lines -match 'Lift angle target ')
    if($angles.Count -ne 2*$Cycles){throw 'Missing angle samples.'}
    foreach($sample in $angles){
        if($sample -notmatch 'target (\S+) actual (\S+) error (\S+) rad'){throw 'Invalid angle sample.'}
        $errorRad=[double]$Matches[3]
        $difference=[Math]::IEEERemainder(([double]$Matches[1]-[double]$Matches[2]),2*[Math]::PI)
        if(![double]::IsFinite($errorRad) -or ![double]::IsFinite($difference) -or
            [Math]::Abs($errorRad) -gt .001 -or [Math]::Abs($difference+$errorRad) -gt .000001){throw 'Angle outside tolerance.'}
    }
}
$rows=foreach($line in $lines){
    if($line -notmatch 'Lift (\d+)/(\d+) axis (\S+)/(\S+) rise (\S+) m peak (\S+) m gravity (\S+) mass (\S+) kg elapsed (\d+) ms pump (\S+) MPa flow (\S+) L/min tank (\S+) L'){continue}
    $fields=1..12|ForEach-Object {[double]::Parse($Matches[$_].Replace(',','.'),[cultureinfo]::InvariantCulture)}
    if($fields.Where({![double]::IsFinite($_)}).Count){throw 'Non-finite lift sample.'}
    [pscustomobject]@{
        Cycle=$fields[0];Cycles=$fields[1];LeftM=$fields[2];RightM=$fields[3];TravelM=$fields[4];PeakErrorM=$fields[5]
        GravityMS2=$fields[6];DeckKg=$fields[7];ElapsedMs=$fields[8];ModelMPa=$fields[9];ModelLpm=$fields[10];TankL=$fields[11]
    }
}
if($rows.Count -ne 2*$Cycles){throw 'Incomplete stroke history.'}
for($i=0;$i -lt $rows.Count;$i++){
    $r=$rows[$i]
    if($Hydraulics){
        if($balances[$i] -notmatch 'balance (\S+) \+ (\S+) L'){throw 'Invalid fluid sample.'}
        $fill=[double]$Matches[1]
        $chamber=[double]$Matches[2]
        if(!$i){$total=$fill+$chamber}
        if(![double]::IsFinite($fill+$chamber) -or $chamber -lt 0 -or $fill -lt 0 -or
            [Math]::Abs($total-$fill-$chamber) -gt .001 -or [Math]::Abs($fill-$r.TankL) -gt .001){throw 'Fluid mismatch.'}
        if($rods[$i] -notmatch 'rod (\S+) MPa speed (\S+) m/s fatigue (\S+) wear (\S+) travel (\S+) m'){throw 'Invalid rod sample.'}
        $stress=[double]$Matches[1]
        $speed=[double]$Matches[2]
        $damage=[double]$Matches[3]
        $loss=[double]$Matches[4]
        $distance=[double]$Matches[5]
        if(![double]::IsFinite($stress+$speed+$damage+$loss+$distance) -or $stress -le 0 -or $speed -le 0 -or
            $damage -lt $fatigue -or $loss -lt $wear -or $damage -ge 1 -or $loss -ge 1 -or
            [Math]::Abs($distance-$initialDistance-($i+1)*$Travel) -gt .05*($i+1)){throw "Unexpected rod sample at stroke $($i+1)"}
        $fatigue=$damage
        $wear=$loss
        $r|Add-Member -NotePropertyMembers @{RodMPa=$stress;SpeedMS=$speed;FatigueFraction=$damage;WearFraction=$loss;TravelTotalM=$distance;ReservoirFluidKg=$fill;ChamberFluidKg=$chamber}
    }
    $expected=if($i%2){0}else{$Travel}
    if($r.Cycle -ne [math]::Floor($i/2)+1 -or $r.Cycles -ne $Cycles -or
       $r.GravityMS2 -le .1 -or $r.PeakErrorM -gt .05 -or [Math]::Abs($r.DeckKg-$rows[0].DeckKg) -gt 1 -or
       [Math]::Abs($r.TravelM-(2*$expected-$Travel)) -gt .05 -or
       [Math]::Abs($r.LeftM-$expected) -gt .025 -or [Math]::Abs($r.RightM-$expected) -gt .025){
        throw "Unexpected lift sample at stroke $($i+1)"
    }
}
$rows

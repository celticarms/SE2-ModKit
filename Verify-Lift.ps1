# Read a single completed lift run. The same Playtest folder may hold older runs.
param([Parameter(Mandatory)][string]$LogPath,[int]$GameProcessId,
      [ValidateRange(1,20)][int]$Cycles=10,[int]$Plates=300,[double]$Travel=4)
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
    $expected=if($i%2){0}else{$Travel}
    if($r.Cycle -ne [math]::Floor($i/2)+1 -or $r.Cycles -ne $Cycles -or
       $r.GravityMS2 -le .1 -or $r.PeakErrorM -gt .05 -or [Math]::Abs($r.DeckKg-$rows[0].DeckKg) -gt 1 -or
       [Math]::Abs($r.TravelM-(2*$expected-$Travel)) -gt .05 -or
       [Math]::Abs($r.LeftM-$expected) -gt .025 -or [Math]::Abs($r.RightM-$expected) -gt .025){
        throw "Unexpected lift sample at stroke $($i+1)"
    }
}
$rows

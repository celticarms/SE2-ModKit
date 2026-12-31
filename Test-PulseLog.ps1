# Check a completed Pulse test by process ID. Read-only.
param(
    [Parameter(Mandatory)][string]$Log,
    [Parameter(Mandatory)][int]$GameProcessId,
    [ValidateRange(1,1000)][int]$MinimumReloads=10,
    [ValidateRange(1,1000)][int]$ExpectedWorlds=1,
    [switch]$RequireDebugger
)
$ErrorActionPreference='Stop'
$seen=@{}
$active=$null
$world=$null
$worldCount=0
$previousSample=$null
$reloads=0
$held=$false
$resumed=$false
$heldInstance=$null
$closed=$false
foreach($line in Get-Content -LiteralPath $Log){
    if(!$line.Contains(" pid=$GameProcessId ")){continue}
    if($line.Contains('Native plugin disposed')){$closed=$true}
    if($line.Contains('Holding Pulse build')){$held=$true;$heldInstance=$active}
    if($line -match 'Hot reload .*: Pulse reloaded\.'){$reloads++}
    if($line -notmatch '\[Pulse\] .*?\[([a-f0-9]{32})\] (.*)$'){continue}
    $id=$Matches[1]
    $message=$Matches[2]
    if($message -match '^Loaded (pulse-v\d+) '){
        if($active -or $seen.ContainsKey($id)){throw "Overlapping or duplicate activation $id"}
        $active=$id
        $seen[$id]=$Matches[1]
        $samples=0
    } elseif(!$active -or $id -ne $active){throw "Inactive callback $id"}
    elseif($message -match '^(pulse-v\d+) world=(\d+) '){
        if($Matches[1] -ne $seen[$id]){throw 'Unexpected revision'}
        if($Matches[2] -ne $world){
            if($world -and [long]$Matches[2] -le [long]$world){throw 'Stale world callback'}
            $worldCount++
            $previousSample=$null
        }
        $time=[datetimeoffset]::Parse(($line -split ' ')[0])
        if($previousSample -and ($time-$previousSample).TotalMilliseconds -lt 1000){
            throw 'Unexpected concurrent Pulse timers'
        }
        $previousSample=$time
        $world=$Matches[2]
        $samples++
        if($held -and $heldInstance -eq $id -and $message.EndsWith('attached=False')){$resumed=$true}
    } elseif($message.StartsWith('Stopped ')){
        if($samples -eq 0 -or $message -ne "Stopped $($seen[$id])"){throw "Missing sample or mismatched stop for $id"}
        $active=$null
    }
}
if($worldCount -ne $ExpectedWorlds){throw "Observed $worldCount worlds, expected $ExpectedWorlds"}
if(!$closed -or $active -or $reloads -lt $MinimumReloads -or $seen.Count -ne $reloads+1){
    throw "Incomplete run. Activations $($seen.Count), reloads $reloads, disposed $closed"
}
if($RequireDebugger -and !$resumed){throw 'Missing hold and detached sample'}
"Verified $reloads replacements, $($seen.Count) distinct activations, $worldCount world(s) and clean shutdown."

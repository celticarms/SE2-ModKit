param([Parameter(Mandatory)][string]$LogPath)
$ErrorActionPreference = 'Stop'
$added = @{}
$seen = @{}
$pairs = 0
$ready = $false
foreach ($line in Get-Content -LiteralPath $LogPath) {
    if ($line -match 'Native block read failed|Block callback failed|Configurator registration failed') { throw $line }
    if ($line -match '\[HelloWorld\] World \d+ (loaded|unloaded)') {
        $ready = $false
        $added.Clear()
    }
    if ($line -match 'Native block listeners ready') { $ready = $true }
    if ($line -notmatch '\[HelloWorld\] Block (added|removed) ') { continue }
    if (!$ready) { throw "Block change outside listener lifetime: $line" }
    if ($line -notmatch 'Block (added|removed) present=(True|False) (BlockInfo \{ Id = (\d+), GridId = (\d+), DefinitionId = ([a-f0-9-]+), .*Properties = BlockProperties \{ Name = .+, Min = GridCell .+HealthIntegrity = .+ \} \})$') {
        throw "Malformed block event: $line"
    }
    $action,$present,$record,$id = $Matches[1],$Matches[2],$Matches[3],$Matches[4]
    if ([long]$Matches[5] -le 0 -or [guid]$Matches[6] -eq [guid]::Empty) { throw $line }
    if ($present -ne ($action -eq 'added').ToString()) { throw "Lookup disagrees with event: $line" }
    $key = "$action-$id"
    if ($seen.ContainsKey($key)) { throw "Duplicate $key" }
    $seen[$key] = $true
    if ($action -eq 'added') {
        $added[$id] = $record
    } elseif ($added.ContainsKey($id)) {
        if ($record -cne $added[$id]) { throw "Removed block differs from original: $id" }
        $pairs++
        $added.Remove($id)
        "Verified added and removed ID $id"
    }
}
if (!$pairs) { throw 'No matching addition and removal in this log' }
"Verified $pairs matching pair(s)"

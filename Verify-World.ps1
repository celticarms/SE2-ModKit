param([Parameter(Mandatory)][string]$LogPath)
$ErrorActionPreference = 'Stop'
$activeId = 0
$finished = 0
$found = $false
foreach ($line in Get-Content -LiteralPath $LogPath) {
    if ($line -match 'Capture failed|Session monitor failed|World callback failed|Loader failed') { throw $line }
    if ($line -match '\[HelloWorld\] World (\d+) loaded$') {
        if ($activeId -or [int]$Matches[1] -ne ($finished+1)) { throw "Unexpected load $line" }
        $activeId = [int]$Matches[1]
        $found = $false
    }
    if ($line -match '\[HelloWorld\] Lookup (\d+): BlockInfo \{ Id = (\d+), GridId = (\d+), DefinitionId = ([a-f0-9-]+), ComponentType = (.+) \}') {
        if (!$activeId -or $Matches[1] -ne $Matches[2] -or [long]$Matches[3] -le 0 -or [guid]$Matches[4] -eq [guid]::Empty) {
            throw "Invalid lookup $line"
        }
        $found = $true
    }
    if ($line -match '\[HelloWorld\] World (\d+) unloaded with (\d+) blocks$') {
        if (!$found -or !$activeId -or $activeId -ne [int]$Matches[1] -or [int]$Matches[2] -ne 0) { throw "Invalid unload $line" }
        $finished++
        $activeId = 0
    }
}
if ($activeId -or !$finished) { throw 'Expected a complete session with at least one block lookup' }
"Verified $finished complete world session(s) with successful lookups and empty indexes on unload"

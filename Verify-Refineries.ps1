param([Parameter(Mandatory)][string]$LogPath,[string]$ExportPath)
$ErrorActionPreference = 'Stop'
$lines = Get-Content -LiteralPath $LogPath
$rows = @(foreach ($line in $lines) {
    if ($line -match '\[RefineryAB\] ([0-9.,]+)s id=(\d+) crafting=(True|False) ore=(\d+) magnets=(\d+) request=(\d+) flow=(\d+)') {
        [pscustomobject]@{seconds=$Matches[1].Replace(',','.'); block=[int]$Matches[2]; crafting=$Matches[3]; ore=[int]$Matches[4]; magnets=[int]$Matches[5]; request=[int]$Matches[6]; flow=[int]$Matches[7]}
    }
})
if (@($lines -match 'Restored settings. Results A=6 B=12').Count -ne 1) { throw 'Expected one completed run' }
foreach ($id in 4788,4787) {
    $samples = @($rows | Where-Object block -eq $id)
    $expected = if ($id -eq 4788) {6} else {12}
    $flow = if ($id -eq 4788) {3200} else {2400}
    if (!$samples.Count -or $samples[0].ore -ne 60 -or $samples[-1].ore -ne 0 -or
        $samples[-1].magnets -ne $expected -or $samples[-1].flow -ne 0 -or $samples[-1].crafting -ne 'False') { throw "Bad totals for $id" }
    if (!($samples | Where-Object { $_.flow -eq $flow -and $_.crafting -eq 'True' -and $_.magnets -gt 0 })) { throw "Missing loaded flow for $id" }
    $time = [double]($samples | Where-Object magnets -eq $expected | Select-Object -First 1).seconds
    if ($id -eq 4788) { $controlTime = $time } elseif ($time -ge $controlTime) { throw 'No speed gain' }
    "ID $id produced $expected magnets in $time seconds"
}
if ($ExportPath) { $rows | Export-Csv -LiteralPath $ExportPath }

param([Parameter(Mandatory)][string]$LogPath, [switch]$RequireTarget)
$ErrorActionPreference = 'Stop'
$log = Get-Content -LiteralPath $LogPath -Raw
$checks = @(
    'Console ready',
    'mods => DevConsole +enabled',
    'grids => Grid +1 +[\d., ]+ blocks',
    'blocks 1 refinery => 2 matches',
    'inspect 4787 => Refinery +#4787 +/ +Green Station',
    'Power +Enabled',
    'Production +Speed',
    'inventory 4787 => Refinery +slot 0',
    'Refinery +slot 1',
    'inspect => (?:No grid block in sight|[^\r\n]+ +#\d+ +/)'
)
if ($RequireTarget) { $checks += 'inspect => [^\r\n]+ +#\d+ +/' }
foreach ($check in $checks) {
    if ($log -notmatch $check) { throw "Missing console result matching $check" }
}
if ($log -match '\[DevConsole\] (?:System\.|Console failed)') { throw 'Console logged an error' }
'Verified Concordia console commands and Green Station refinery inspection'

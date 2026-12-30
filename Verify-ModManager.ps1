param([Parameter(Mandatory)][string]$LogPath)
$ErrorActionPreference = 'Stop'
$lines = Get-Content -LiteralPath $LogPath
$checks = @($lines | Where-Object { $_ -match '\[DevConsole\] Manager check ' } |
    ForEach-Object { $_ -replace '^.*Manager check ','' })
if ($checks.Count -ne 8 -or $checks[0] -notmatch '^hello => Hello from HelloWorld! Indexed blocks: [1-9]\d*$') {
    throw 'Expected one complete manager test with a populated world'
}
if ($checks[1] -ne 'mods disable HelloWorld => HelloWorld disabled.' -or
    $checks[2] -notlike 'hello => Unknown command*' -or
    $checks[3] -ne 'mods enable HelloWorld => HelloWorld enabled.' -or
    $checks[4] -ne $checks[0] -or
    $checks[5] -ne 'mods reload HelloWorld => HelloWorld reloaded.' -or
    $checks[6] -ne $checks[0] -or
    $checks[7] -notmatch '^mods list => DevConsole +enabled') { throw 'Unexpected command results' }
if (@($lines -match '\[HelloWorld\] World 1 loaded$').Count -ne 3 -or
    @($lines -match '\[HelloWorld\] World 1 unloaded with [1-9]\d* blocks$').Count -ne 2 -or
    @($lines -match '\[HelloWorld\] World 1 unloaded with 0 blocks$').Count -ne 1 -or
    !($lines -match 'Native plugin disposed') -or
    $lines -match 'callback failed|Loader failed|OnUnload failed|Dispose failed|Capture failed') {
    throw 'Expected three activations, two detachments and a clean game shutdown'
}
"Verified disable, enable and reload in one live world. $($checks[0])"

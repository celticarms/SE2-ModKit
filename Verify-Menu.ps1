param([Parameter(Mandatory)][string]$LogPath, [switch]$Net10)
$ErrorActionPreference = 'Stop'
$game = @(Get-Process SpaceEngineers2 | Where-Object MainWindowHandle -ne 0)
if ($game.Count -ne 1) { throw 'Expected one visible game process' }
$gameId = $game[0].Id
# A reusable launcher appends to the same log across sessions. Windows can reuse a PID.
$since = $game[0].StartTime.ToUniversalTime().ToString('O')
$lines = @(Get-Content -LiteralPath $LogPath | Where-Object {
    $_ -like "*pid=$gameId *" -and [string]::CompareOrdinal($_, $since) -ge 0
})
if ($Net10) {
    $clr = @($game[0].Modules | Where-Object ModuleName -eq 'coreclr.dll')
    if ($clr.Count -ne 1) { throw 'Expected exactly one CoreCLR in SE2' }
    $version = Split-Path -Leaf (Split-Path -Parent $clr[0].FileName)
    if ($version -notmatch '^10\.\d+\.\d+$' -or
        @($lines | Where-Object { $_.EndsWith("Starting SpaceEngineers2 on $version") }).Count -ne 1) {
        throw "Expected a matching .NET 10 game runtime and SE2ML startup log. Loaded $($clr[0].FileName)"
    }
    $desktop = @($game[0].Modules | Where-Object ModuleName -eq 'System.Windows.Forms.dll')
    if ($desktop.Count -ne 1 -or $desktop[0].FileName -notmatch '[\\/]Microsoft\.WindowsDesktop\.App[\\/]10\.\d+\.\d+[\\/]') {
        throw 'Expected Windows Desktop 10 in the visible game process'
    }
    "Verified .NET $version and Windows Desktop 10 in SpaceEngineers2.exe pid=$gameId from $($clr[0].FileName)"
}
$greetings = @($lines | Select-String -SimpleMatch '[HelloWorld] Hello from SE2ML!')
if ($greetings.Count -ne 1) {
    throw 'Expected exactly one greeting from the visible game process'
}
foreach ($dll in 'SE2ML.dll','SE2ML.Loader.dll','Game2.Simulation.dll') {
    if ($game[0].Modules.ModuleName -notcontains $dll) { throw "Missing $dll" }
}
if (Test-Path (Join-Path (Split-Path -Parent (Resolve-Path $LogPath).Path) 'SE2ML.Native.dll')) {
    if ($game[0].Modules.ModuleName -notcontains 'SE2ML.Native.dll') { throw 'Native adapter missing' }
    foreach ($marker in 'Native PluginHost constructed SE2ML','Native projects callback','Native engine callback') {
        if (@($lines | Select-String -SimpleMatch "pid=$gameId $marker").Count -ne 1) { throw "Expected one $marker" }
    }
}
$gameLog = Get-ChildItem "$env:APPDATA/SpaceEngineers2/Temp/Logs" -Filter "SpaceEngineers2_*_$gameId.log" |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (!$gameLog -or !(Select-String -LiteralPath $gameLog.FullName -SimpleMatch 'TransitionToMainMenu() - EndOfUiLoading' -Quiet)) {
    throw 'Main menu loading has not been confirmed'
}
"Verified one HelloWorld startup and main menu in game process $gameId"

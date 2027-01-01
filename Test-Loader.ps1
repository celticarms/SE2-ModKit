param([string]$GameDir, [switch]$Launch, [switch]$Native, [switch]$DeveloperConsole, [string[]]$ModPath = @(),
    [string]$ProbeFrameworkVersion, [string]$ProbeDotnet = 'dotnet', [switch]$Net10)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
if ($Net10 -and (!$Launch -or !$Native)) { throw 'Net10 requires -Native -Launch' }
if ($ProbeFrameworkVersion -or $PSBoundParameters.ContainsKey('ProbeDotnet')) {
    if (!$Native -or $Launch -or $ProbeFrameworkVersion -notmatch '^\d+\.\d+\.\d+$') {
        throw 'An alternate runtime requires -Native and -ProbeFrameworkVersion x.y.z without -Launch'
    }
    $ProbeDotnet = (Get-Command $ProbeDotnet -CommandType Application -ErrorAction Stop).Source
}
foreach ($project in 'Loader','HelloWorld','SmokeHost','BlockReader') {
    dotnet build $project -c Release
    if ($LASTEXITCODE) { throw "Build failed for $project" }
}
$root = Join-Path $PSScriptRoot "dist/$([guid]::NewGuid())"
New-Item -ItemType Directory "$root/Mods" -Force | Out-Null
Copy-Item BlockReader/bin/Release/net9.0 "$root/Reader" -Recurse
Copy-Item Loader/bin/Release/net9.0/SE2ML.dll,Loader/bin/Release/net9.0/SE2ML.Loader.dll,Loader/bin/Release/net9.0/SE2ML.ScriptRuntime.dll $root
if (!$Launch -or !$ModPath.Count) {
    Copy-Item HelloWorld/bin/Release/net9.0/HelloWorld.dll "$root/Mods/HelloWorld.mod.dll"
}
if ($DeveloperConsole) {
    if (!$Native -or !$Launch) { throw 'DeveloperConsole requires -Native -Launch' }
    dotnet build DevConsole -c Release
    if ($LASTEXITCODE) { throw 'Developer console build failed' }
    Copy-Item DevConsole/bin/Release/net9.0-windows/DevConsole.dll "$root/Mods/DevConsole.mod.dll"
}
$sources = @{}
foreach ($path in $ModPath) {
    $item = Get-Item -LiteralPath $path
    if ($item.PSIsContainer -or $item.Name -cnotlike '*.mod.dll') { throw 'Expected a *.mod.dll file' }
    $target = Join-Path "$root/Mods" $item.Name
    if ((Test-Path -LiteralPath $target) -or $item.Name -eq 'Broken.mod.dll') { throw 'Duplicate or reserved mod name' }
    Copy-Item -LiteralPath $item.FullName -Destination $target
    $metadata = [IO.Path]::ChangeExtension($item.FullName, ".json")
    if (Test-Path -LiteralPath $metadata -PathType Leaf) {
        Copy-Item -LiteralPath $metadata -Destination ([IO.Path]::ChangeExtension($target, ".json"))
    }
    $sources[$item.Name] = $item.FullName
}
if ($sources.Count) { $sources | ConvertTo-Json | Set-Content "$root/Mods/sources.json" -Encoding utf8NoBOM }
$exe = (Resolve-Path SmokeHost/bin/Release/net9.0/SmokeHost.exe).Path
$expected = @('Skipped Broken.mod.dll','Hello from SE2ML!', "Loaded $(1 + $ModPath.Count) mod(s)", 'Assembly available: SmokeHost')
if ($GameDir) {
    $GameDir = (Resolve-Path $GameDir).Path
    if (!(Test-Path "$GameDir/SpaceEngineers2.exe")) { throw 'Specify the Game2 directory' }
}
if ($Native) {
    if (!$GameDir) { throw 'Native mode requires -GameDir' }
    if ($root.Contains(';')) { throw 'Plugin paths cannot contain semicolons' }
    dotnet build Native/SE2ML.Native.csproj -c Release "-p:GameDir=$GameDir"
    if ($LASTEXITCODE) { throw 'Native adapter build failed' }
    $plugin = Join-Path $root 'SE2ML.Native.dll'
    Copy-Item Native/bin/Release/net9.0/SE2ML.Native.dll $plugin
    if (!$Launch) {
        dotnet build Native/Probe -c Release
        if ($LASTEXITCODE) { throw 'Native probe build failed' }
        $probe = (Resolve-Path Native/Probe/bin/Release/net9.0/Probe.dll).Path
        foreach ($route in 'dev','argument') {
            if ($ProbeFrameworkVersion) {
                & $ProbeDotnet exec --fx-version $ProbeFrameworkVersion $probe $GameDir $plugin $route $ProbeFrameworkVersion
            } else {
                dotnet $probe $GameDir $plugin $route
            }
            if ($LASTEXITCODE) { throw "Native plugin test failed for $route" }
            $lines = Get-Content "$root/SE2ML.log"
            $count = if ($route -eq 'dev') { 1 } else { 2 }
            foreach ($marker in 'Native PluginHost constructed SE2ML','[HelloWorld] Hello from SE2ML!',
                'Native projects callback','Native engine callback','Native plugin disposed') {
                if (@($lines | Select-String -SimpleMatch $marker).Count -ne $count) { throw "Unexpected count for $marker" }
            }
            Write-Host "Verified $route route with HelloWorld"
        }
        Write-Host "Native probe log: $root/SE2ML.log"
        return
    }
}
$info = [Diagnostics.ProcessStartInfo]::new()
$info.UseShellExecute = $false
if ($Native) {
    $null = $info.Environment.Remove('DOTNET_STARTUP_HOOKS')
    $info.ArgumentList.Add("-plugins:$plugin")
} else {
    $info.Environment['DOTNET_STARTUP_HOOKS'] = "$root/SE2ML.Loader.dll"
}
if ($Launch) {
    if (!$GameDir) { throw 'Launch requires -GameDir' }
    $info.FileName = "$GameDir/SpaceEngineers2.exe"
    if (Get-Process SpaceEngineers2 -ErrorAction Ignore) { throw 'Close SE2 before launching' }
    if ($Net10) {
        dotnet publish Launcher/SE2ML.PlayNet10.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -o $root
        if ($LASTEXITCODE) { throw 'Failed to publish the .NET 10 launcher' }
        Set-Content -LiteralPath "$root/Game2.txt" -Value $GameDir -Encoding utf8NoBOM
        $launcher = Join-Path $root 'SE2ML.PlayNet10.exe'
        Write-Host "Reusable launcher: $launcher"
        Write-Host "Loader log: $root/SE2ML.log"
        $run = [Diagnostics.ProcessStartInfo]::new($launcher)
        $run.UseShellExecute = $false
        $run.ArgumentList.Add('--script')
        $child = [Diagnostics.Process]::Start($run)
        $child.WaitForExit()
        if (Test-Path -LiteralPath "$root/SE2ML.Play.log") { Get-Content -LiteralPath "$root/SE2ML.Play.log" }
        if ($child.ExitCode) { throw "SE2ML launcher exited with $($child.ExitCode)" }
        return
    }
    $info.Environment['SteamAppId'] = '1133870'
    $info.Environment['SteamGameId'] = '1133870'
    $info.WorkingDirectory = $GameDir
    Write-Host "Loader log: $root/SE2ML.log"
    [Diagnostics.Process]::Start($info) | Out-Null
    return
}
Set-Content "$root/Mods/Broken.mod.dll" 'Invalid assembly for fault handling test'
$info.FileName = $exe
if ($GameDir) {
    foreach ($name in 'Game2.Game','Game2.Simulation','Game2.Client') {
        $info.ArgumentList.Add("$GameDir/$name.dll")
        $expected += "Assembly available: $name"
    }
}
$p = [Diagnostics.Process]::Start($info)
$p.WaitForExit()
if ($p.ExitCode) { throw "Host exited with $($p.ExitCode)" }
$log = Get-Content "$root/SE2ML.log" -Raw
foreach ($message in $expected) {
    if (!$log.Contains($message)) { throw "Missing $message in $root/SE2ML.log" }
}
Write-Host "Smoke test passed. Log: $root/SE2ML.log"

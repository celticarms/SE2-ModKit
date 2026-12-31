# Exercise the packaged first-party template outside this repository, with no global template changes.
$ErrorActionPreference = 'Stop'
function Invoke-SdkTestDotnet {
    & dotnet @args
    if ($LASTEXITCODE) { throw "dotnet failed with exit code $LASTEXITCODE ($args)" }
}
$probe = [IO.Directory]::CreateTempSubdirectory('se2ml sdk ').FullName
$hive = Join-Path $probe 'hive'
$kit = Join-Path $PSScriptRoot 'dist/SE2SDK'
Push-Location $probe
try {
    Invoke-SdkTestDotnet pack "$PSScriptRoot/SE2SDK/SE2SDK.csproj" -c Release -o "$probe/package"
    $packages = @(Get-ChildItem -LiteralPath "$probe/package" -Filter 'SE2ML.SE2SDK.*.nupkg')
    if ($packages.Count -ne 1) { throw 'Expected one template package' }
    Invoke-SdkTestDotnet new install $packages[0].FullName --debug:custom-hive $hive
    Invoke-SdkTestDotnet new se2mod -n SdkProbe --debug:custom-hive $hive --no-update-check
    $target = Join-Path $probe 'Mock Kit'
    New-Item -ItemType Directory -Path "$target/Mods" | Out-Null
    Copy-Item "$PSScriptRoot/SE2SDK/Start-SE2.ps1" $target
    Copy-Item SdkProbe/lib/SE2ML.dll $target
    Invoke-SdkTestDotnet build SdkProbe -c Release "-p:SE2Kit=$target"
    Push-Location SdkProbe
    try {
        $tasks = (Get-Content .vscode/tasks.json -Raw | ConvertFrom-Json).tasks
        $attach = (Get-Content .vscode/launch.json -Raw | ConvertFrom-Json).configurations[0]
        if ($attach.request -ne 'attach' -or $attach.type -ne 'coreclr' -or $attach.processId -ne '${command:pickProcess}') { throw 'Invalid attach profile' }
        foreach ($label in 'SE2: Build','SE2: Package') {
            $task = $tasks | Where-Object label -eq $label
            if ($task.command -ne 'dotnet' -or $task.type -ne 'process') { throw "Invalid task $label" }
            $arguments = $task.args
            Invoke-SdkTestDotnet @arguments
        }
        if (!(Test-Path bin/Debug/net9.0/SdkProbe.mod.pdb)) { throw 'Missing debug symbols' }
    } finally { Pop-Location }
    if (!(Test-Path 'SdkProbe/Packages/SdkProbe-1.0.0.se2mod')) { throw 'Missing starter package' }
    $deployed = @(Get-ChildItem "$target/Mods" -File | Sort-Object Name)
    if (($deployed.Name -join ',') -ne 'SdkProbe.mod.dll,SdkProbe.mod.json') { throw 'Unexpected deployment files' }
    foreach ($item in $deployed) {
        if ((Get-FileHash $item.FullName).Hash -ne (Get-FileHash "SdkProbe/bin/Release/net9.0/Mods/$($item.Name)").Hash) {
            throw 'Deployed file mismatch'
        }
    }
    $output = Join-Path $probe 'SdkProbe/bin/Release/net9.0'
    if ((Test-Path "$output/SE2ML.dll") -or !(Test-Path 'SdkProbe/lib/SE2ML.xml')) {
        throw 'Check the API reference and IntelliSense documentation'
    }
    Invoke-SdkTestDotnet run --project "$PSScriptRoot/ConsoleTests" -c Release -- --sdk-probe "$output/Mods"
    New-Item -ItemType Directory -Force -Path $kit | Out-Null
    Copy-Item -LiteralPath $packages[0].FullName -Destination $kit -Force
    Write-Output "Verified SDK available in $kit"
}
finally {
    Pop-Location
    $temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar)
    if ((Split-Path -Parent $probe) -eq $temp -and (Split-Path -Leaf $probe) -like 'se2ml sdk *') {
        Remove-Item -LiteralPath $probe -Recurse -Force
    }
}

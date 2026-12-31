# Run under Windows PowerShell 5.1 with Visual Studio 2022 and the .NET desktop workload.
param([Parameter(Mandatory)][string]$Kit)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zips=@(Get-ChildItem -LiteralPath "$Kit/VisualStudio" -Filter 'SE2-*.zip')
if (!$zips.Count) { throw 'Missing Visual Studio starters' }
$root=New-Item -ItemType Directory -Path "$PSScriptRoot/dist/VS-$([guid]::NewGuid())"
$ide=[Runtime.InteropServices.Marshal]::GetActiveObject('VisualStudio.DTE.17.0')
if ($ide.Solution.IsOpen -or $ide.Documents.Count -or $ide.Debugger.CurrentMode -ne 1) {
    throw 'Use an empty Visual Studio 2022 window with no documents or debugger.'
}
try {
    # Only modify a new disposable solution.
    $ide.Solution.Create($root.FullName,'StarterTests')
    $ide.Solution.SaveAs("$root\StarterTests.sln")
    Start-Sleep -Seconds 1
    foreach($zip in $zips){
        $name=$zip.BaseName.Substring(4)
        $src="$root/source-$name"
        $dst="$root\Test$name"
        [IO.Compression.ZipFile]::ExtractToDirectory($zip.FullName,$src)
        $solution=$ide.Solution
        if(!$solution){throw "Visual Studio is busy before $name"}
        $null=$solution.AddFromTemplate("$src/$name.vstemplate",$dst,"Test$name",$false)
        Start-Sleep -Milliseconds 1250
        foreach($item in 'Mod.cs',"Test$name.csproj","Test$name.mod.json",'Package.cmd','.vscode/tasks.json',
            'lib/SE2ML.dll','lib/SE2ML.xml','lib/SE2Pack.dll','lib/SE2Pack.runtimeconfig.json'){
            if(!(Test-Path -LiteralPath "$dst/$item")){throw "Missing $item in $name"}
        }
        if((Get-Content "$dst/Test$name.mod.json" -Raw|ConvertFrom-Json).id -cne "Test$name"){throw "Wrong ID in $name"}
        Write-Output "Created $name with Visual Studio"
    }
    $ide.Solution.SaveAs("$root\StarterTests.sln")
} finally {
    if($ide.Solution.FullName -eq "$root\StarterTests.sln"){$ide.Solution.Close($false)}
}
# Keep restore and the synchronous build out of the editor automation thread.
$vs=Join-Path (Split-Path $ide.FullName) 'devenv.com'
dotnet restore "$root\StarterTests.sln"
if($LASTEXITCODE){throw 'Restore failed'}
& $vs "$root\StarterTests.sln" /Build Debug
if($LASTEXITCODE){throw 'Visual Studio solution build failed'}
foreach($zip in $zips){
    $id='Test'+$zip.BaseName.Substring(4)
    if(!(Test-Path "$root/$id/bin/Debug/net9.0/$id.mod.dll")){throw "Missing output for $id"}
}
Write-Output "Visual Studio built $($zips.Count) projects"
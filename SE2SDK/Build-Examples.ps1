param([Parameter(Mandatory)][string]$Kit)
$ErrorActionPreference='Stop'
$root=(Resolve-Path $Kit).Path
$templates=New-Item -ItemType Directory -Force -Path "$root/VisualStudio"
$examples=New-Item -ItemType Directory -Force -Path "$root/Examples"
$stage=[IO.Directory]::CreateTempSubdirectory("se2-starters-").FullName
foreach($name in 'Pulse','GridEvents','StockReport','PowerWatch','Shuttle','SpatialWatch','GroupReport','GridLogistics','StockPlanner','FleetManager','ProductionDesk','SupplyDesk','UpgradeBench','RequestDesk','ScriptDesk','FleetOps','FreightOps','RoutePilot','StationMonitor'){
    $src=if($name -eq 'StationMonitor'){"$PSScriptRoot/Template/Mod.cs"}else{"$PSScriptRoot/Examples/$name.cs"}
    $folder=New-Item -ItemType Directory "$stage/$name"
    $null=New-Item -ItemType Directory "$folder/lib"
    Copy-Item "$PSScriptRoot/PackTool/bin/Release/net9.0/SE2Pack.dll","$PSScriptRoot/PackTool/bin/Release/net9.0/SE2Pack.runtimeconfig.json" "$folder/lib"
    Copy-Item "$root/SE2ML.dll","$PSScriptRoot/../Api/bin/Release/net9.0/SE2ML.xml" "$folder/lib"
    Copy-Item "$PSScriptRoot/Template/.vscode" $folder -Recurse -Force
    [IO.File]::WriteAllText("$folder/Mod.cs",[IO.File]::ReadAllText($src).ReplaceLineEndings("`r`n"))
    Copy-Item "$PSScriptRoot/Template/Package.cmd","$PSScriptRoot/Pack-SE2Mod.ps1" $folder
    $project=Get-Content "$PSScriptRoot/Template/StationMonitor.csproj" -Raw
    $manifest=Get-Content "$PSScriptRoot/Template/StationMonitor.mod.json" -Raw
    $project.Replace('StationMonitor',$name)|Set-Content "$folder/$name.csproj"
    $exampleManifest=$manifest.Replace('StationMonitor',$name)
    if($name -eq 'ScriptDesk'){$exampleManifest=$exampleManifest.Replace('"version": "1.0.0"','"version": "2.0.0"')}
    $extraItems=''
    if($name -in 'FleetOps','FreightOps','RoutePilot'){
        $exampleManifest=$exampleManifest.Replace('"requires": {}','"requires": {"ScriptDesk":"2.0.0"}')
        foreach($part in (Get-ChildItem "$PSScriptRoot/Examples/$name" -Filter '*.cs')){
            Copy-Item -LiteralPath $part.FullName -Destination $folder.FullName
            $extraItems+="<ProjectItem>$($part.Name)</ProjectItem>"
        }
    }
    $exampleManifest|Set-Content "$folder/$name.mod.json"
    Copy-Item $folder.FullName $examples -Recurse
    $project.Replace('StationMonitor','$safeprojectname$')|Set-Content "$folder/$name.csproj"
    $manifest.Replace('StationMonitor','$safeprojectname$')|Set-Content "$folder/$name.mod.json"
    $version=([xml](Get-Content "$PSScriptRoot/../Directory.Build.props" -Raw)).Project.PropertyGroup.Version
    (Get-Content "$PSScriptRoot/Starter.vstemplate" -Raw).Replace('STARTER',$name).Replace('KITVERSION',$version).Replace('<ProjectItem>Package.cmd</ProjectItem>',($extraItems+'<ProjectItem>Package.cmd</ProjectItem>'))|Set-Content "$folder/$name.vstemplate"
    [IO.Compression.ZipFile]::CreateFromDirectory($folder.FullName,"$templates/SE2-$name.zip")
    $check="$stage/check-$name"
    [IO.Compression.ZipFile]::ExtractToDirectory("$templates/SE2-$name.zip",$check)
    $xml=[xml](Get-Content "$check/$name.vstemplate" -Raw)
    if($xml.VSTemplate.TemplateData.CreateInPlace -ne 'true'){throw "Visual Studio will omit project items for $name"}
    $schema=Get-Item "${env:ProgramFiles(x86)}/Microsoft Visual Studio/*/*/Xml/Schemas/1033/vstemplate.xsd" -ErrorAction SilentlyContinue|Select-Object -First 1
    if($schema){
        $null=$xml.Schemas.Add($xml.DocumentElement.NamespaceURI,$schema.FullName)
        $xml.Validate($null)
    }
    $definition=$xml.VSTemplate.TemplateContent.Project
    foreach($item in @($definition)+@($definition.ProjectItem)){
        if($item.ReplaceParameters -ne 'true'){continue}
        $file=if($item.File){$item.File}else{$item.InnerText}
        $output=$item.TargetFileName.Replace('$safeprojectname$',"Demo$name")
        (Get-Content -LiteralPath "$check/$file" -Raw).Replace('$safeprojectname$',"Demo$name")|Set-Content "$check/$output"
    }
    if($name -eq 'Pulse'){& dotnet pack "$check/Demo$name.csproj" -c Release --nologo}
    else{& dotnet build "$check/Demo$name.csproj" -c Release -p:SE2Package=true --nologo}
    if($LASTEXITCODE -or !(Test-Path "$check/Packages/Demo$name-1.0.0.se2mod")){throw "Template packaging failed for $name"}
    Write-Output "Validated Visual Studio starter $name"
}

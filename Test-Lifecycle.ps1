$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
dotnet publish BlockReader -c Release -o LifecycleTests/bin/Release/net9.0/Reader
if ($LASTEXITCODE) { throw 'Reader build failed' }
dotnet run --project LifecycleTests -c Release
if ($LASTEXITCODE) { throw 'Lifecycle or snapshot test failed' }
./Verify-World.ps1 -LogPath LifecycleTests/bin/Release/net9.0/fixture.log
./Verify-Blocks.ps1 -LogPath LifecycleTests/bin/Release/net9.0/events.log

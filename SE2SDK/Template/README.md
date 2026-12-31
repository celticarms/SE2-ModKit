# StationMonitor

Open StationMonitor.csproj with a .NET 9 SDK. From an extracted 0.31 development kit, run Start-Dev.ps1 with -Project pointing to this project and -GameDir pointing to your installed Game2 folder. Save C# changes to rebuild and reload. Attach your managed debugger to the process ID reported in SE2ML.log.

Use F8 and enter StationMonitor to see cargo and working refineries. Choose a unique ID. Keep the manifest and mod DLL names aligned. Increment the manifest version for updates. Double-click Package.cmd to compile and create the distributable in Packages. The SDK reference in lib stays local.

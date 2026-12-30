# Playing with SE2 mods

[Download the Player ZIP for 0.29.0-alpha](https://github.com/celticarms/SE2-ModKit/releases/download/v0.29.0-alpha/SE2-Player-0.29.0-alpha.zip) · [All versions](https://github.com/celticarms/SE2-ModKit/releases)

For Windows and the Steam edition of Space Engineers 2. The Player uses the game's runtime and Windows .NET Framework. No SDK, Blender, PowerShell or compiler needed. This unofficial alpha targets single-player. The launcher is unsigned. Verify the download against the release checksum.

1. Close SE2, start Steam, and extract the whole ZIP to a writable folder outside the game. Keep each version in its own folder.
2. Get a compiled SE2 ModKit mod compatible with your Player version from an author you trust. Copy **Example.mod.dll** and **Example.mod.json** directly into **Mods** along with any required companion mods. Keep the names intact. Leave the three SE2ML libraries in the root untouched.
3. If the author supplies built block content, put the whole project folder containing its .vrgproj and Content caches inside **ContentMods**. This launcher accepts one content project at a time.
4. Double-click **Play-SE2.exe**, choose Game2/SpaceEngineers2.exe if asked, and review the listed files. Mods run with your Windows account's permissions. Back up saves and try a new world first.
5. Check **SE2ML.log** next to the launcher for loaded or skipped mods. A mod may need a newer API or a dependency. Share only relevant log lines after removing personal paths.

Launch normally from Steam to play without this loader. Move a mod and its manifest outside Mods with SE2 closed to disable it. Delete GamePath.txt to choose the game again. Keep old folders and saves when upgrading. Avoid opening a save with required content removed.

This package contains the loader only. It does not convert SE1 mods or automatically download Workshop dependencies.

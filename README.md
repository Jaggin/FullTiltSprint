# Full Tilt Sprint

Controller auto sprint for **Phantom Blade Zero** (Steam version, Windows).
While the left stick is pushed all the way, it holds **Left Shift** (the game's keyboard sprint key) for you; ease off the stick and it lets go.

It is a small standalone program, not a file mod. It does not modify any game files, does not run inside the game, and makes no network connections.

Mod page and download: Nexus Mods (Phantom Blade Zero → Full Tilt Sprint).

## What the program does

- Reads the left stick of an XInput controller (`xinput1_4.dll`, `XInputGetState`).
- When the stick stays pushed all the way for a short moment, it sends Left Shift down with `SendInput`; when the stick is eased off, it sends Left Shift up.
- It only presses the key while the foreground window belongs to the game process (`PBZ.exe`), and releases it as soon as you switch away, the controller disconnects, or the program exits.
- When used as a Steam launch option (`"<path>\FullTiltSprint.exe" %command%`), it starts the game command line Steam passes to it, then exits on its own after the game has exited.
- It writes one log file, `FullTiltSprint.log`, next to the exe (overwritten every session). Nothing else is written, and the registry is not touched.

All of this is in a single source file, [`FullTiltSprint.cs`](FullTiltSprint.cs).

## Build

Requirements: Windows 10 or 11. The C# compiler that ships with Windows (.NET Framework 4.8) is enough; nothing else needs to be installed.

1. Put `FullTiltSprint.cs` and `build.bat` in the same folder.
2. Double-click `build.bat`. It creates `FullTiltSprint.exe` in that folder.

`build.bat` runs this command:

```
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /optimize+ /platform:x64 /target:winexe /out:FullTiltSprint.exe FullTiltSprint.cs
```

The released `FullTiltSprint.exe` is a .NET assembly, so it can also be decompiled (for example with ILSpy) and compared with this source.

Code comments are in Chinese.

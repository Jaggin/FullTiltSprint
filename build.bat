@echo off
rem Build FullTiltSprint.exe from FullTiltSprint.cs with the C# compiler that ships with Windows (.NET Framework 4.8).
rem 用 Windows 自带的 C# 编译器（.NET Framework 4.8）把 FullTiltSprint.cs 编译成 FullTiltSprint.exe。
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /optimize+ /platform:x64 /target:winexe /out:"%~dp0FullTiltSprint.exe" "%~dp0FullTiltSprint.cs"
pause

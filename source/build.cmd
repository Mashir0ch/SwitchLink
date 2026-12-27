@echo off
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /target:winexe /out:..\Settings.exe /r:System.Security.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll Main.cs Discovery.cs Pair.cs Stream.cs View.cs
if errorlevel 1 exit /b 1
copy /y ..\Settings.exe ..\PC.exe
copy /y ..\Settings.exe ..\Laptop.exe

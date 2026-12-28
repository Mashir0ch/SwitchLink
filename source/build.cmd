@echo off
setlocal
cd /d "%~dp0"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
set "ARGS=/nologo /codepage:65001 /r:System.Security.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll Main.cs Discovery.cs Pair.cs Stream.cs View.cs Window.cs Update.cs Sharing.cs Video.cs Input.cs Hardware.cs Jpeg.cs Status.cs /resource:native\SwitchJpeg.dll,SwitchJpeg.dll /resource:..\NOTICE.txt,NOTICE.txt /resource:native\SwitchVideo.dll,SwitchVideo.dll"
"%CSC%" %ARGS% /target:winexe /out:..\SwitchLink.exe
if errorlevel 1 exit /b 1
if /I not "%1"=="test" exit /b 0
"%CSC%" %ARGS% /target:exe /main:Run /out:..\Tests.exe Test.cs
if errorlevel 1 exit /b 1
..\Tests.exe ..\dist

@echo off
setlocal
set "compiler=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
set "builder=%~dp0Builder-%RANDOM%-%RANDOM%.exe"
"%compiler%" /nologo /target:exe /platform:x64 /codepage:65001 /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /out:"%builder%" "%~dp0Build.cs"
if errorlevel 1 exit /b 1
"%builder%" "%~f1" "%~f2" "%compiler%"
set "result=%ERRORLEVEL%"
del "%builder%"
exit /b %result%

@echo off
rem Compila "Chat 7.exe" con el compilador de .NET Framework que ya trae Windows
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
"%CSC%" /nologo /target:winexe /optimize+ /platform:anycpu /out:"Chat 7.exe" ^
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
  src\*.cs ..\src\Theme.cs ..\src\Controls.cs
if errorlevel 1 (echo. & echo ERROR al compilar & exit /b 1)
echo Listo: "Chat 7.exe"

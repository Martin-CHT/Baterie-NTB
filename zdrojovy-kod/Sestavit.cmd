@echo off
setlocal
pushd "%~dp0" || exit /b 1
set "COMPILER=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%COMPILER%" set "COMPILER=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
"%COMPILER%" /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 /warnaserror+ /out:TokBaterie.exe /win32manifest:TokBaterie.manifest /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Management.dll /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll TokBaterie.*.cs
set "RESULT=%ERRORLEVEL%"
popd
exit /b %RESULT%

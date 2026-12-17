@echo off
setlocal
pushd "%~dp0" || exit /b 1
if not exist "checks\bin\" mkdir "checks\bin"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /platform:x64 /define:TEST /out:checks\bin\LabelTests.exe /main:DshLabels.LabelTests /r:System.Runtime.Serialization.dll /r:System.Security.dll src\LabelStore.cs src\LocalPaths.cs src\Backup.cs src\Scanner.cs tests\LabelTests.cs
if errorlevel 1 exit /b 1
checks\bin\LabelTests.exe
set "rc=%errorlevel%"
popd
exit /b %rc%

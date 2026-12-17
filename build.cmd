@echo off
setlocal
pushd "%~dp0" || exit /b 1
set "FX=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
if not exist "output\" mkdir "output"
"%FX%\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /warn:4 /out:output\DshLabelCare.exe /win32manifest:src\app.manifest /win32icon:src\app.ico /resource:src\Main.xaml,Main.xaml /r:System.Security.dll /r:System.Runtime.Serialization.dll /r:System.Xaml.dll /r:System.Windows.Forms.dll "/r:%FX%\WPF\WindowsBase.dll" "/r:%FX%\WPF\PresentationCore.dll" "/r:%FX%\WPF\PresentationFramework.dll" src\*.cs
set "rc=%errorlevel%"
if "%rc%"=="0" echo Built output\DshLabelCare.exe
popd
exit /b %rc%

$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    $fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    $compiler = Join-Path $fx 'csc.exe'
    $out = Join-Path $PSScriptRoot 'output'
    [void][System.IO.Directory]::CreateDirectory($out)
    $refs = @('/r:System.Security.dll','/r:System.Runtime.Serialization.dll','/r:System.Xaml.dll','/r:System.Windows.Forms.dll')
    foreach($name in 'WindowsBase','PresentationCore','PresentationFramework'){
        $refs += "/r:$fx\WPF\$name.dll"
    }
    & $compiler /nologo /target:winexe /platform:x64 /optimize+ /warn:4 /out:output\DshLabelCare.exe /win32manifest:src\app.manifest /win32icon:src\app.ico /resource:src\Main.xaml,Main.xaml @refs src\*.cs
    if($LASTEXITCODE -ne 0){ throw '编译失败。' }
    Get-Item -LiteralPath (Join-Path $out 'DshLabelCare.exe') | Select-Object FullName,Length,LastWriteTime
} finally {
    Pop-Location
}

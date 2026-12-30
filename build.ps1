[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    $net="$env:windir\Microsoft.NET\Framework64\v4.0.30319"
    $wm="$env:windir\System32\WinMetadata"
    $refs=@("/r:$wm\Windows.ApplicationModel.winmd","/r:$wm\Windows.System.winmd","/r:$wm\Windows.Media.winmd","/r:$wm\Windows.Foundation.winmd","/r:$wm\Windows.Storage.winmd",
        "/r:$net\WPF\UIAutomationClient.dll","/r:$net\WPF\UIAutomationTypes.dll","/r:$net\WPF\WindowsBase.dll","/r:System.Management.dll",
        "/r:$net\System.Runtime.dll","/r:$net\System.Runtime.InteropServices.WindowsRuntime.dll","/r:$net\System.Runtime.WindowsRuntime.dll")
    if(!(Test-Path -LiteralPath out)){New-Item -ItemType Directory -Path out | Out-Null}
    if((Get-Item -LiteralPath out -Force).LinkType){throw 'No output links allowed'}
    $files=@(Get-ChildItem -LiteralPath out -Force)
    if(@($files|Where-Object {$_.PSIsContainer -or $_.LinkType -or $_.Name -cnotin @('DeckControl.exe','DeckControl.exe.config','example.json')}).Count){throw 'Unexpected file in out'}
    $demo=Get-Content -Raw -LiteralPath example.json | ConvertFrom-Json
    if($demo.WeatherEnabled -or $demo.Codex -or $null -ne $demo.Display -or $null -ne $demo.Latitude -or $null -ne $demo.Longitude -or $demo.CameraApp -or $demo.Website -or $demo.Pictures -or $demo.PresentMon){throw 'Only distribute a blank example'}
    & "$net\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /warn:4 /codepage:65001 /win32manifest:app.manifest /debug- /out:out\DeckControl.exe $refs /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Security.dll /r:System.Core.dll src\*.cs
    if($LASTEXITCODE -ne 0){throw "Compiler exit $LASTEXITCODE"}
    Copy-Item -LiteralPath 'DeckControl.exe.config','example.json' -Destination out
} finally {
    Pop-Location
}

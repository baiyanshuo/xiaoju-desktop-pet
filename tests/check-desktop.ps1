$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$d = Join-Path ([IO.Path]::GetTempPath()) ('MikanTest-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $d | Out-Null
$cs=Join-Path $PSScriptRoot 'NativeTest.cs'
Push-Location $root
try {
$wpf='C:/Windows/Microsoft.NET/Framework64/v4.0.30319/WPF'
$voices = @(Get-ChildItem -LiteralPath (Join-Path $root "native/voice") -Filter "*.wav" -ErrorAction SilentlyContinue | ForEach-Object { "/resource:$($_.FullName),BugPet.voice.$($_.Name)" })
$exe=Join-Path $d 'NativeTest.exe'
$src=(Get-ChildItem -LiteralPath native -Filter '*.cs' | Where-Object {$_.Name -ne 'Launch.cs'}).FullName
& 'C:/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe' /nologo /target:exe /main:BugPet.NativeTest /codepage:65001 /win32manifest:native\BugPet.manifest "/out:$exe" /reference:System.Windows.Forms.dll,System.Drawing.dll,System.Web.Extensions.dll "/lib:$wpf" /reference:System.Speech.dll,WindowsBase.dll,PresentationFramework.dll,PresentationCore.dll,System.Xaml.dll,WindowsFormsIntegration.dll,UIAutomationClient.dll,UIAutomationTypes.dll,System.Net.Http.dll,System.Security.dll '/resource:native\Panels.xaml,BugPet.Panels.xaml' '/resource:native\mikan-anime.png,BugPet.mikan.png' '/resource:native\mikan-idle.png,BugPet.idle.png' '/resource:languages.json,BugPet.languages.json' @voices $src $cs
if ($LASTEXITCODE -ne 0) {exit $LASTEXITCODE}
& $exe
if ($LASTEXITCODE -ne 0) {throw "Desktop tests failed"}
} finally { Pop-Location }

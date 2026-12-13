param([ValidateSet('BugPet.exe','BugPet-Keil.exe')][string]$OutputName = 'BugPet.exe')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$compiler = Join-Path ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) 'csc.exe'
if (!(Test-Path -LiteralPath $compiler)) {
    throw 'The Windows .NET Framework C# compiler was not found. Build with Windows PowerShell 5.1.'
}
$dist = Join-Path $root 'dist'
New-Item -Path $dist -ItemType Directory -Force | Out-Null
$binary = Join-Path $dist $OutputName
$source = Join-Path $root 'native/BugPet.cs'
$sprite = Join-Path $root 'native/CatSprite.cs'
$animation = Join-Path $root 'native/MikanAnimation.cs'
$panels = Join-Path $root 'native/Panels.cs'
$view = Join-Path $root 'native/Panels.xaml'
$manifest = Join-Path $root 'native/BugPet.manifest'
$wpf = Join-Path (Split-Path -Parent $compiler) 'WPF'
$artwork = Join-Path $root 'native/mikan-anime.png'
$idle = Join-Path $root 'native/mikan-idle.png'
$languages = Join-Path $root 'languages.json'
$voices = @(Get-ChildItem -LiteralPath (Join-Path $root "native/voice") -Filter "*.wav" -ErrorAction SilentlyContinue | ForEach-Object { "/resource:$($_.FullName),BugPet.voice.$($_.Name)" })
& $compiler /nologo /target:winexe /platform:anycpu /codepage:65001 /optimize+ "/out:$binary" `
    /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll `
    "/win32manifest:$manifest" "/lib:$wpf" /reference:System.Speech.dll,WindowsBase.dll,PresentationFramework.dll,PresentationCore.dll,System.Xaml.dll,WindowsFormsIntegration.dll `
    /reference:UIAutomationClient.dll,UIAutomationTypes.dll,System.Security.dll,System.Net.Http.dll `
    @voices "/resource:$languages,BugPet.languages.json" (Join-Path $root "native/LanguageChecks.cs") "/resource:$view,BugPet.Panels.xaml" "/resource:$artwork,BugPet.mikan.png" "/resource:$idle,BugPet.idle.png" $source $sprite $animation $panels `
    (Join-Path $root "native/SourceCheck.cs") (Join-Path $root "native/EditorSource.cs") (Join-Path $root "native/KeilEdit.cs") `
    (Join-Path $root "native/Nudge.cs") (Join-Path $root "native/StandalonePet.cs") (Join-Path $root "native/DesktopModel.cs") (Join-Path $root "native/ModelPatch.cs")
if ($LASTEXITCODE -ne 0) { throw "Desktop companion build failed with exit code $LASTEXITCODE." }

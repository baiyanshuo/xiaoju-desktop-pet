$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$target = Join-Path $env:LOCALAPPDATA 'Programs\Xiaoju'
New-Item -ItemType Directory -Path $target -Force | Out-Null
$exe = Join-Path $target 'Xiaoju.exe'
$icon = Join-Path $target 'XiaojuAnime.ico'
# The icon embeds the same transparent artwork at several Windows shell sizes.
Add-Type -AssemblyName System.Drawing
$art = [Drawing.Image]::FromFile((Join-Path $root 'native\mikan-anime.png'))
$bytes = [IO.MemoryStream]::new()
$writer = [IO.BinaryWriter]::new($bytes)
$sizes = @(16,32,48,64,128,256)
$images = @()
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    $offset = 6 + $sizes.Count * 16
    foreach ($size in $sizes) {
        $bitmap = [Drawing.Bitmap]::new($size,$size)
        $g = [Drawing.Graphics]::FromImage($bitmap)
        $stream = [IO.MemoryStream]::new()
        try {
            $g.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $g.DrawImage($art,[Drawing.Rectangle]::new(0,0,$size,$size),[Drawing.Rectangle]::new(90,0,540,540),[Drawing.GraphicsUnit]::Pixel)
            $bitmap.Save($stream,[Drawing.Imaging.ImageFormat]::Png)
            $images += ,$stream.ToArray()
            $writer.Write([byte]($size % 256))
            $writer.Write([byte]($size % 256))
            $writer.Write([uint16]0)
            $writer.Write([uint16]1)
            $writer.Write([uint16]32)
            $writer.Write([uint32]$stream.Length)
            $writer.Write([uint32]$offset)
            $offset += $stream.Length
        } finally {
            $stream.Dispose()
            $g.Dispose()
            $bitmap.Dispose()
        }
    }
    foreach ($data in $images) { $writer.Write([byte[]]$data) }
    [IO.File]::WriteAllBytes($icon, $bytes.ToArray())
} finally {
    $writer.Dispose()
    $bytes.Dispose()
    $art.Dispose()
}
$binary = Join-Path $root 'dist\BugPet.exe'
if (!(Test-Path -LiteralPath $binary)) { throw 'Run npm run build first.' }
Copy-Item -LiteralPath $binary -Destination $exe -Force
$desktop = [Environment]::GetFolderPath('DesktopDirectory')
$name = [string]::Concat([char]0x5C0F,[char]0x6A58,[char]0x8BCA,[char]0x65AD,[char]0x5BA4)
$link = Join-Path $desktop ($name + '.lnk')
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($link)
$old = Join-Path $env:LOCALAPPDATA 'Programs\BugPet-VSCode\Mikan\Xiaoju.exe'
if ((Test-Path -LiteralPath $link) -and $shortcut.TargetPath -notin @($old,$exe)) { throw 'A different shortcut already uses this name.' }
$shortcut.TargetPath = $exe
$shortcut.Arguments = '--standalone'
$shortcut.WorkingDirectory = $target
$shortcut.IconLocation = "$icon,0"
$shortcut.Description = "$name - Keil / C / C++"
$shortcut.Save()
$shell.CreateShortcut($link) | Select-Object FullName,TargetPath,IconLocation

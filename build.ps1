$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$src  = Join-Path $root 'src'
$obj  = Join-Path $root 'build'
$outExe = Join-Path $root 'MuseDashASIO.exe'

$fwDir = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$csc   = Join-Path $fwDir 'csc.exe'
$ilasm = Join-Path $fwDir 'ilasm.exe'

if (-not (Test-Path $csc))   { throw "csc.exe not found at $csc" }
if (-not (Test-Path $ilasm)) { throw "ilasm.exe not found at $ilasm" }

New-Item -ItemType Directory -Force -Path $obj | Out-Null

# 1. Generate clean app icon (PNG-compressed 64x64 ICO supported natively by Windows Vista/10/11)
Write-Host "[1/4] Generating application icon..."
Add-Type -AssemblyName System.Drawing
$bmp = New-Object System.Drawing.Bitmap(64, 64)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$g.Clear([System.Drawing.Color]::Transparent)

# Rounded dark background
$path = New-Object System.Drawing.Drawing2D.GraphicsPath
$r = 14
$path.AddArc(2, 2, $r*2, $r*2, 180, 90)
$path.AddArc(62-$r*2, 2, $r*2, $r*2, 270, 90)
$path.AddArc(62-$r*2, 62-$r*2, $r*2, $r*2, 0, 90)
$path.AddArc(2, 62-$r*2, $r*2, $r*2, 90, 90)
$path.CloseFigure()
$bgBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
    (New-Object System.Drawing.Point(0,0)),
    (New-Object System.Drawing.Point(64,64)),
    [System.Drawing.Color]::FromArgb(255, 24, 28, 44),
    [System.Drawing.Color]::FromArgb(255, 16, 18, 28))
$g.FillPath($bgBrush, $path)
$borderPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 255, 61, 129), 2.5)
$g.DrawPath($borderPen, $path)

# Cyan/Pink EQ bars
$barColors = @(
    [System.Drawing.Color]::FromArgb(255, 38, 208, 206),
    [System.Drawing.Color]::FromArgb(255, 88, 224, 175),
    [System.Drawing.Color]::FromArgb(255, 255, 61, 129),
    [System.Drawing.Color]::FromArgb(255, 255, 110, 160),
    [System.Drawing.Color]::FromArgb(255, 38, 208, 206)
)
$barHeights = @(18, 32, 42, 28, 20)
for ($i = 0; $i -lt 5; $i++) {
    $bx = 12 + $i * 9
    $bh = $barHeights[$i]
    $by = [int]((64 - $bh) / 2)
    $b = New-Object System.Drawing.SolidBrush($barColors[$i])
    $g.FillRectangle($b, $bx, $by, 6, $bh)
    $b.Dispose()
}
$g.Dispose()

$pngMs = New-Object System.IO.MemoryStream
$bmp.Save($pngMs, [System.Drawing.Imaging.ImageFormat]::Png)
$pngBytes = $pngMs.ToArray()
$pngMs.Dispose()
$bmp.Dispose()

$icoPath = Join-Path $obj 'app.ico'
$icoMs = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter($icoMs)
$bw.Write([uint16]0) # reserved
$bw.Write([uint16]1) # icon type
$bw.Write([uint16]1) # image count
$bw.Write([byte]64)  # width
$bw.Write([byte]64)  # height
$bw.Write([byte]0)   # color count
$bw.Write([byte]0)   # reserved
$bw.Write([uint16]1) # planes
$bw.Write([uint16]32)# bit count
$bw.Write([uint32]$pngBytes.Length)
$bw.Write([uint32]22)# data offset
$bw.Write($pngBytes)
$bw.Flush()
[System.IO.File]::WriteAllBytes($icoPath, $icoMs.ToArray())
$bw.Close()

# 2. Build MuseDashAsioHookCore.dll
Write-Host "[2/4] Compiling MuseDashAsioHookCore.dll (x64)..."
$coreDll = Join-Path $obj 'MuseDashAsioHookCore.dll'
& $csc /nologo /target:library /platform:x64 /unsafe /optimize+ /warn:4 `
    "/out:$coreDll" `
    (Join-Path $src 'SharedAudioRing.cs') `
    (Join-Path $src 'HookCore.cs')
if ($LASTEXITCODE -ne 0) { throw "Failed to compile MuseDashAsioHookCore.dll" }

# 3. Assemble MuseDashAsioHook.dll (x64 unmanaged export shim)
Write-Host "[3/4] Assembling MuseDashAsioHook.dll (x64 unmanaged export)..."
$hookDll = Join-Path $obj 'MuseDashAsioHook.dll'
& $ilasm /nologo /dll /pe64 /x64 /quiet "/output:$hookDll" (Join-Path $src 'HookExport.il')
if ($LASTEXITCODE -ne 0) { throw "Failed to assemble MuseDashAsioHook.dll" }

# 4. Compile standalone single-file MuseDashASIO.exe embedding both hook DLLs
Write-Host "[4/4] Building standalone single-file MuseDashASIO.exe..."
& $csc /nologo /target:winexe /platform:x64 /unsafe /optimize+ /warn:4 `
    "/win32icon:$icoPath" `
    "/resource:$hookDll,MuseDashAsioHook.dll" `
    "/resource:$coreDll,MuseDashAsioHookCore.dll" `
    "/r:System.Windows.Forms.dll" `
    "/r:System.Drawing.dll" `
    "/out:$outExe" `
    (Join-Path $src 'SharedAudioRing.cs') `
    (Join-Path $src 'AsioEngine.cs') `
    (Join-Path $src 'ProcessInjector.cs') `
    (Join-Path $src 'AppConfig.cs') `
    (Join-Path $src 'MainForm.cs') `
    (Join-Path $src 'Program.cs')
if ($LASTEXITCODE -ne 0) { throw "Failed to compile MuseDashASIO.exe" }

$fi = Get-Item $outExe
Write-Host ""
Write-Host "BUILD SUCCEEDED!" -ForegroundColor Green
Write-Host "Standalone App : $($fi.FullName) ($([Math]::Round($fi.Length / 1024.0, 1)) KB)"

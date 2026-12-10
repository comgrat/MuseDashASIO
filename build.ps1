$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$src  = Join-Path $root 'src'
$assets = Join-Path $root 'assets'
$obj  = Join-Path $root 'build'
$outExe = Join-Path $root 'MuseDashASIO.exe'

$fwDir = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$csc   = Join-Path $fwDir 'csc.exe'
$ilasm = Join-Path $fwDir 'ilasm.exe'

if (-not (Test-Path $csc))   { throw "csc.exe not found at $csc" }
if (-not (Test-Path $ilasm)) { throw "ilasm.exe not found at $ilasm" }

New-Item -ItemType Directory -Force -Path $obj | Out-Null

# 1. Generate crisp multi-resolution app icon (16/32/48/64/128/256 PNG-compressed ICO)
Write-Host "[1/4] Generating multi-resolution application icon..."
Add-Type -AssemblyName System.Drawing

$iconPng = Join-Path $assets 'app_icon.png'
$bannerJpg = Join-Path $assets 'banner_hero.jpg'
$vinylPng = Join-Path $assets 'vinyl_disc.png'

$icoPath = Join-Path $obj 'app.ico'
$icoSizes = @(16, 32, 48, 64, 128, 256)
$pngBlobs = @()

if (Test-Path $iconPng) {
    $srcIcon = New-Object System.Drawing.Bitmap($iconPng)
    try {
        foreach ($sz in $icoSizes) {
            $bmp = New-Object System.Drawing.Bitmap($sz, $sz, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
            $g = [System.Drawing.Graphics]::FromImage($bmp)
            $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
            $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
            $g.Clear([System.Drawing.Color]::Transparent)
            $g.DrawImage($srcIcon, 0, 0, $sz, $sz)
            $g.Dispose()

            $ms = New-Object System.IO.MemoryStream
            $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
            $pngBlobs += ,($ms.ToArray())
            $ms.Dispose()
            $bmp.Dispose()
        }
    } finally {
        $srcIcon.Dispose()
    }
} else {
    $bmp = New-Object System.Drawing.Bitmap(64, 64)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::FromArgb(255, 24, 28, 44))
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $icoSizes = @(64)
    $pngBlobs = @(,($ms.ToArray()))
    $ms.Dispose()
    $bmp.Dispose()
}

$icoMs = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter($icoMs)
$bw.Write([uint16]0)                    # reserved
$bw.Write([uint16]1)                    # icon type
$bw.Write([uint16]$icoSizes.Count)      # image count
$offset = 6 + 16 * $icoSizes.Count
for ($i = 0; $i -lt $icoSizes.Count; $i++) {
    $sz = $icoSizes[$i]
    $dimByte = if ($sz -ge 256) { [byte]0 } else { [byte]$sz }
    $blob = $pngBlobs[$i]
    $bw.Write($dimByte)                 # width
    $bw.Write($dimByte)                 # height
    $bw.Write([byte]0)                  # color count
    $bw.Write([byte]0)                  # reserved
    $bw.Write([uint16]1)                # planes
    $bw.Write([uint16]32)               # bit count
    $bw.Write([uint32]$blob.Length)     # bytes in res
    $bw.Write([uint32]$offset)          # image offset
    $offset += $blob.Length
}
foreach ($blob in $pngBlobs) {
    $bw.Write($blob)
}
$bw.Flush()
[System.IO.File]::WriteAllBytes($icoPath, $icoMs.ToArray())
$bw.Close()

# 2. Build MuseDashAsioHookCore.dll
Write-Host "[2/4] Compiling MuseDashAsioHookCore.dll (x64)..."
$coreDll = Join-Path $obj 'MuseDashAsioHookCore.dll'
& $csc /nologo /codepage:65001 /target:library /platform:x64 /unsafe /optimize+ /warn:4 `
    "/out:$coreDll" `
    (Join-Path $src 'SharedAudioRing.cs') `
    (Join-Path $src 'AudioTimerResolution.cs') `
    (Join-Path $src 'HookCore.cs')
if ($LASTEXITCODE -ne 0) { throw "Failed to compile MuseDashAsioHookCore.dll" }

# 3. Assemble MuseDashAsioHook.dll (x64 unmanaged export shim)
Write-Host "[3/4] Assembling MuseDashAsioHook.dll (x64 unmanaged export)..."
$hookDll = Join-Path $obj 'MuseDashAsioHook.dll'
& $ilasm /nologo /dll /pe64 /x64 /quiet "/output:$hookDll" (Join-Path $src 'HookExport.il')
if ($LASTEXITCODE -ne 0) { throw "Failed to assemble MuseDashAsioHook.dll" }

# 4. Compile standalone single-file MuseDashASIO.exe embedding hook DLLs & UI assets
Write-Host "[4/4] Building standalone single-file MuseDashASIO.exe..."
$cscArgs = @(
    '/nologo',
    '/codepage:65001',
    '/target:winexe',
    '/platform:x64',
    '/unsafe',
    '/optimize+',
    '/warn:4',
    "/win32icon:$icoPath",
    "/resource:$(Join-Path $root 'LICENSE'),MuseDashASIO.LICENSE",
    "/resource:$hookDll,MuseDashAsioHook.dll",
    "/resource:$coreDll,MuseDashAsioHookCore.dll"
)
if (Test-Path $bannerJpg) { $cscArgs += "/resource:$bannerJpg,MuseDashASIO.Assets.banner_hero.jpg" }
if (Test-Path $vinylPng)  { $cscArgs += "/resource:$vinylPng,MuseDashASIO.Assets.vinyl_disc.png" }
if (Test-Path $iconPng)   { $cscArgs += "/resource:$iconPng,MuseDashASIO.Assets.app_icon.png" }
$cscArgs += @(
    '/r:System.Windows.Forms.dll',
    '/r:System.Drawing.dll',
    "/out:$outExe",
    (Join-Path $src 'SharedAudioRing.cs'),
    (Join-Path $src 'AudioTimerResolution.cs'),
    (Join-Path $src 'SteamLocator.cs'),
    (Join-Path $src 'AsioEngine.cs'),
    (Join-Path $src 'ProcessInjector.cs'),
    (Join-Path $src 'AppConfig.cs'),
    (Join-Path $src 'UiControls.cs'),
    (Join-Path $src 'MainForm.cs'),
    (Join-Path $src 'Program.cs')
)
& $csc @cscArgs
if ($LASTEXITCODE -ne 0) { throw "Failed to compile MuseDashASIO.exe" }

$fi = Get-Item $outExe
Write-Host ""
Write-Host "BUILD SUCCEEDED!" -ForegroundColor Green
Write-Host "Standalone App : $($fi.FullName) ($([Math]::Round($fi.Length / 1024.0, 1)) KB)"

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
Set-Location $root

if (-not (Test-Path "$root\app.ico")) {
    Add-Type -AssemblyName System.Drawing
    $bmp = New-Object System.Drawing.Bitmap(64, 64)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)
    $bg = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(0, 120, 212))
    $g.FillEllipse($bg, 3, 3, 58, 58)
    $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::White, 5)
    $g.DrawEllipse($pen, 15, 15, 34, 34)
    $dot = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)
    $g.FillEllipse($dot, 26, 26, 12, 12)
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $png = $ms.ToArray()
    $ms.Dispose(); $dot.Dispose(); $pen.Dispose(); $bg.Dispose(); $g.Dispose(); $bmp.Dispose()

    $fs = [System.IO.File]::Create("$root\app.ico")
    $bw = New-Object System.IO.BinaryWriter($fs)
    $bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]1)
    $bw.Write([byte]64); $bw.Write([byte]64); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$png.Length); $bw.Write([uint32]22)
    $bw.Write($png)
    $bw.Dispose(); $fs.Dispose()
}

$savedCfg = $null
if (Test-Path ".\publish\config.json") { $savedCfg = Get-Content ".\publish\config.json" -Raw }

dotnet clean -c Release
dotnet build -c Release
if ($LASTEXITCODE -ne 0) { throw "Build failed!" }

Remove-Item -Recurse -Force .\publish, .\publish-net -ErrorAction SilentlyContinue
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o .\publish
if ($LASTEXITCODE -ne 0) { throw "Publish failed!" }

dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o .\publish-net
if ($LASTEXITCODE -ne 0) { throw "Publish failed!" }

$version = "0.1"
New-Item -ItemType Directory -Force .\release | Out-Null
Copy-Item .\publish\LogiGroupPTZ.exe ".\release\LogiGroupPTZ-v$version-win-x64-standalone.exe" -Force
Copy-Item .\publish-net\LogiGroupPTZ.exe ".\release\LogiGroupPTZ-v$version-win-x64-net10.exe" -Force

if ($savedCfg -ne $null) { Set-Content -Path ".\publish\config.json" -Value $savedCfg -Encoding UTF8 }
Get-ChildItem .\release\LogiGroupPTZ-v$version-win-x64-*.exe | Select-Object Name, @{N='SizeMB';E={[math]::Round($_.Length/1MB,2)}}
Write-Host "Done! Standalone build needs no .NET install; the net10 build requires the .NET 10 Desktop Runtime." -ForegroundColor Green

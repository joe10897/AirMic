$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$srcDir = Join-Path $repoRoot 'src'
$distDir = Join-Path $repoRoot 'dist'
$outExe = Join-Path $distDir 'AirMic.exe'
$cscPath = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'

if (-not (Test-Path $cscPath)) {
    Write-Error "C# 編譯器不存在：$cscPath"
    exit 1
}

if (-not (Test-Path $srcDir)) {
    Write-Error "找不到原始碼目錄：$srcDir"
    exit 1
}

if (-not (Test-Path $distDir)) {
    New-Item -ItemType Directory -Path $distDir -Force | Out-Null
}

function New-AirMicIco {
    param(
        [Parameter(Mandatory = $true)]
        [string]$OutputPath,
        [string]$SourcePngPath = ''
    )

    Add-Type -AssemblyName System.Drawing

    $sizes = @(16, 32, 48, 256)
    $pngList = New-Object System.Collections.Generic.List[byte[]]

    $srcImg = $null
    if (-not [string]::IsNullOrWhiteSpace($SourcePngPath) -and (Test-Path $SourcePngPath)) {
        $srcImg = [System.Drawing.Image]::FromFile($SourcePngPath)
    }

    try {
        foreach ($sz in $sizes) {
            $bmp = New-Object System.Drawing.Bitmap($sz, $sz, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
            try {
                $g = [System.Drawing.Graphics]::FromImage($bmp)
                try {
                    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
                    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
                    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
                    $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
                    $g.Clear([System.Drawing.Color]::Transparent)

                    if ($null -ne $srcImg) {
                        $g.DrawImage($srcImg, 0, 0, $sz, $sz)
                    } else {
                        $pad = [float]($sz * 0.04)
                        $rect = New-Object System.Drawing.RectangleF($pad, $pad, [float]($sz - $pad * 2.0), [float]($sz - $pad * 2.0))
                        $radius = [float]($sz * 0.24)
                        $d = [float]($radius * 2.0)

                        $bgPath = New-Object System.Drawing.Drawing2D.GraphicsPath
                        $bgPath.AddArc($rect.X, $rect.Y, $d, $d, 180, 90)
                        $bgPath.AddArc($rect.Right - $d, $rect.Y, $d, $d, 270, 90)
                        $bgPath.AddArc($rect.Right - $d, $rect.Bottom - $d, $d, $d, 0, 90)
                        $bgPath.AddArc($rect.X, $rect.Bottom - $d, $d, $d, 90, 90)
                        $bgPath.CloseFigure()

                        $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
                            $rect,
                            [System.Drawing.Color]::FromArgb(29, 78, 216),
                            [System.Drawing.Color]::FromArgb(6, 182, 212),
                            [System.Drawing.Drawing2D.LinearGradientMode]::ForwardDiagonal)
                        try {
                            $g.FillPath($grad, $bgPath)
                        } finally {
                            $grad.Dispose()
                            $bgPath.Dispose()
                        }

                        $cx = [float]($sz * 0.5)
                        $capW = [float]($sz * 0.24)
                        $capH = [float]($sz * 0.36)
                        $capX = [float]($cx - $capW * 0.5)
                        $capY = [float]($sz * 0.19)
                        $capD = $capW

                        $capPath = New-Object System.Drawing.Drawing2D.GraphicsPath
                        $capPath.AddArc($capX, $capY, $capD, $capD, 180, 180)
                        $capPath.AddArc($capX, $capY + $capH - $capD, $capD, $capD, 0, 180)
                        $capPath.CloseFigure()

                        $whiteBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)
                        try {
                            $g.FillPath($whiteBrush, $capPath)
                        } finally {
                            $whiteBrush.Dispose()
                            $capPath.Dispose()
                        }

                        $arcW = [float]($sz * 0.44)
                        $arcH = [float]($sz * 0.35)
                        $arcX = [float]($cx - $arcW * 0.5)
                        $arcY = [float]($sz * 0.30)
                        $stroke = [float][Math]::Max(1.5, $sz * 0.072)

                        $micPen = New-Object System.Drawing.Pen([System.Drawing.Color]::White, $stroke)
                        $micPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
                        $micPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
                        try {
                            $g.DrawArc($micPen, $arcX, $arcY, $arcW, $arcH, 8, 164)
                            $stemTop = [float]($arcY + $arcH)
                            $stemBottom = [float]($sz * 0.80)
                            $g.DrawLine($micPen, $cx, $stemTop, $cx, $stemBottom)
                            $g.DrawLine($micPen, [float]($cx - $sz * 0.15), $stemBottom, [float]($cx + $sz * 0.15), $stemBottom)
                        } finally {
                            $micPen.Dispose()
                        }
                    }
                } finally {
                    $g.Dispose()
                }

                $ms = New-Object System.IO.MemoryStream
                try {
                    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
                    $pngList.Add($ms.ToArray())
                } finally {
                    $ms.Dispose()
                }
            } finally {
                $bmp.Dispose()
            }
        }
    } finally {
        if ($null -ne $srcImg) {
            $srcImg.Dispose()
        }
    }

    # Assemble multi-resolution ICO binary (PNG-in-ICO entries)
    $fs = [System.IO.File]::Create($OutputPath)
    $bw = New-Object System.IO.BinaryWriter($fs)
    try {
        $bw.Write([UInt16]0)                  # Reserved
        $bw.Write([UInt16]1)                  # Type = ICO
        $bw.Write([UInt16]$sizes.Count)       # Image count

        $offset = 6 + (16 * $sizes.Count)
        for ($i = 0; $i -lt $sizes.Count; $i++) {
            $dim = $sizes[$i]
            $bDim = if ($dim -ge 256) { [byte]0 } else { [byte]$dim }
            $bytes = $pngList[$i]

            $bw.Write($bDim)                  # Width
            $bw.Write($bDim)                  # Height
            $bw.Write([byte]0)                # ColorCount
            $bw.Write([byte]0)                # Reserved
            $bw.Write([UInt16]1)              # Planes
            $bw.Write([UInt16]32)             # BitCount
            $bw.Write([UInt32]$bytes.Length)  # BytesInRes
            $bw.Write([UInt32]$offset)        # ImageOffset

            $offset += $bytes.Length
        }

        for ($i = 0; $i -lt $pngList.Count; $i++) {
            $bw.Write($pngList[$i])
        }
    } finally {
        $bw.Dispose()
        $fs.Dispose()
    }
}

$csFiles = Get-ChildItem -Path $srcDir -Filter '*.cs' -Recurse | Sort-Object FullName | ForEach-Object { $_.FullName }
if (-not $csFiles -or $csFiles.Count -eq 0) {
    Write-Error "在 $srcDir 中找不到任何 .cs 檔案。"
    exit 1
}

# 停止執行中的 AirMic.exe（以及更名前舊版遺留執行檔）避免輸出檔鎖定
$legacyExe = Join-Path $distDir 'PortableMic.exe'
$targetPaths = @(
    [System.IO.Path]::GetFullPath($outExe),
    [System.IO.Path]::GetFullPath($legacyExe)
)
$runningTargets = Get-Process -Name 'AirMic','PortableMic' -ErrorAction SilentlyContinue | Where-Object {
    try {
        if (-not $_.Path) { return $false }
        $procPath = [System.IO.Path]::GetFullPath($_.Path)
        foreach ($tp in $targetPaths) {
            if ($procPath -ieq $tp) { return $true }
        }
        return $false
    } catch { $false }
}
if ($runningTargets) {
    Write-Host "偵測到執行中的 AirMic 舊實例，正在停止以便寫入新版執行檔..."
    foreach ($proc in $runningTargets) {
        try {
            Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
        } catch {}
    }
    Start-Sleep -Milliseconds 400
}

# 清理更名前舊版遺留檔案（避免混淆）
if (Test-Path $legacyExe) {
    Remove-Item -Path $legacyExe -Force -ErrorAction SilentlyContinue
}
$legacyCertPattern = Join-Path $distDir 'certs\portable-mic.pfx*'
Get-Item -Path $legacyCertPattern -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue

$sourceIconPng = Join-Path $repoRoot 'mobile-web\icons\icon-512.png'
$tempIco = Join-Path $env:TEMP ('AirMic-app-' + [Guid]::NewGuid().ToString('N') + '.ico')
try {
    New-AirMicIco -OutputPath $tempIco -SourcePngPath $sourceIconPng
    Write-Host "已產生統一正式 Windows 圖示（16/32/48/256px），正在編譯 AirMic.exe（共 $($csFiles.Count) 個 C# 檔案）..."

    $cscArgs = @(
        '/nologo',
        '/target:winexe',
        '/optimize+',
        '/warn:4',
        '/utf8output',
        "/win32icon:$tempIco",
        "/out:$outExe",
        '/reference:System.dll',
        '/reference:System.Core.dll',
        '/reference:System.Drawing.dll',
        '/reference:System.Windows.Forms.dll',
        '/reference:System.Web.Extensions.dll'
    ) + $csFiles

    & $cscPath @cscArgs
    $compileExit = $LASTEXITCODE

    if ($compileExit -ne 0) {
        Write-Error "編譯失敗，csc.exe 結束代碼：$compileExit"
        exit $compileExit
    }
} finally {
    if (Test-Path $tempIco) {
        Remove-Item -Path $tempIco -Force -ErrorAction SilentlyContinue
    }
}

# Recursively copy mobile-web (including icons/, manifest.json, sw.js) cleanly to dist\mobile-web
$mobileWebSrc = Join-Path $repoRoot 'mobile-web'
$mobileWebDst = Join-Path $distDir 'mobile-web'
if (Test-Path $mobileWebSrc) {
    if (Test-Path $mobileWebDst) {
        Remove-Item -Path $mobileWebDst -Recurse -Force
    }
    Copy-Item -Path $mobileWebSrc -Destination $mobileWebDst -Recurse -Force
    Write-Host "已遞迴複製 mobile-web 資源（含 icons/、manifest.json、sw.js）至 $mobileWebDst"
} else {
    Write-Warning "尚未找到 mobile-web 目錄：$mobileWebSrc"
}

# Copy generate-cert.ps1 to dist\scripts
$certScriptSrc = Join-Path $repoRoot 'scripts\generate-cert.ps1'
$distScriptsDir = Join-Path $distDir 'scripts'
if (Test-Path $certScriptSrc) {
    if (-not (Test-Path $distScriptsDir)) {
        New-Item -ItemType Directory -Path $distScriptsDir -Force | Out-Null
    }
    Copy-Item -Path $certScriptSrc -Destination (Join-Path $distScriptsDir 'generate-cert.ps1') -Force
    Write-Host "已複製憑證產生腳本至 $distScriptsDir"
} else {
    Write-Warning "尚未找到憑證腳本：$certScriptSrc"
}

$exeInfo = Get-Item $outExe
Write-Host ("建置完成：{0} ({1:N1} KB)" -f $exeInfo.FullName, ($exeInfo.Length / 1024.0))
exit 0

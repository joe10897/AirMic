$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$srcDir = Join-Path $repoRoot 'src'
$testCs = Join-Path $PSScriptRoot 'RunTests.cs'
$tempOutDir = Join-Path $env:TEMP ("portable-mic-tests-" + [Guid]::NewGuid().ToString('N'))
$testExe = Join-Path $tempOutDir 'RunTests.exe'
$cscPath = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'

if (-not (Test-Path $cscPath)) {
    Write-Error "找不到 C# 編譯器：$cscPath"
    exit 1
}

if (-not (Test-Path $testCs)) {
    Write-Error "找不到測試原始碼：$testCs"
    exit 1
}

New-Item -ItemType Directory -Path $tempOutDir -Force | Out-Null

try {
    $srcFiles = Get-ChildItem -Path $srcDir -Filter '*.cs' -Recurse | Sort-Object FullName | ForEach-Object { $_.FullName }
    $allFiles = @($srcFiles) + @($testCs)

    Write-Host "正在編譯自動化測試程式（共 $($allFiles.Count) 個 C# 檔案）..."

    $cscArgs = @(
        '/nologo',
        '/target:exe',
        '/main:PortableMic.Tests.RunTests',
        '/utf8output',
        "/out:$testExe",
        '/reference:System.dll',
        '/reference:System.Core.dll',
        '/reference:System.Drawing.dll',
        '/reference:System.Windows.Forms.dll',
        '/reference:System.Web.Extensions.dll'
    ) + $allFiles

    & $cscPath @cscArgs
    $compileExit = $LASTEXITCODE
    if ($compileExit -ne 0) {
        Write-Error "測試編譯失敗，csc.exe 結束代碼：$compileExit"
        exit $compileExit
    }

    Write-Host "編譯成功，開始執行測試..."
    Push-Location $repoRoot
    try {
        & $testExe
        $testExit = $LASTEXITCODE
    }
    finally {
        Pop-Location
    }

    exit $testExit
}
finally {
    if (Test-Path $tempOutDir) {
        Remove-Item -Path $tempOutDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

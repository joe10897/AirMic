param(
    [Parameter(Mandatory = $false)]
    [string]$PfxPath = "cert.pfx",

    [Parameter(Mandatory = $false)]
    [string]$LanIp = "127.0.0.1",

    [Parameter(Mandatory = $false)]
    [string]$Password = "portable-mic"
)

$ErrorActionPreference = "Stop"

# 確保目標目錄存在
$fullPfxPath = [System.IO.Path]::GetFullPath($PfxPath)
$pfxDir = [System.IO.Path]::GetDirectoryName($fullPfxPath)
if (-not [string]::IsNullOrEmpty($pfxDir) -and -not (Test-Path -LiteralPath $pfxDir)) {
    New-Item -ItemType Directory -Path $pfxDir -Force | Out-Null
}

# 清理 IP 字串
$cleanIp = if ([string]::IsNullOrWhiteSpace($LanIp)) { "127.0.0.1" } else { $LanIp.Trim() }

function New-CertWithPowerShell {
    param(
        [string]$OutPfx,
        [string]$Ip,
        [string]$PwdText
    )

    if (-not (Get-Command New-SelfSignedCertificate -ErrorAction SilentlyContinue)) {
        throw "New-SelfSignedCertificate 無法使用"
    }

    $sanParts = New-Object System.Collections.Generic.List[string]
    $sanParts.Add("IPAddress=$Ip")
    if ($Ip -ne "127.0.0.1") {
        $sanParts.Add("IPAddress=127.0.0.1")
    }
    $sanParts.Add("DNS=localhost")
    $sanExt = "2.5.29.17={text}" + ($sanParts -join "&")

    $cert = $null
    try {
        $cert = New-SelfSignedCertificate `
            -Subject "CN=PortableMic ($Ip)" `
            -CertStoreLocation "Cert:\CurrentUser\My" `
            -KeyAlgorithm RSA `
            -KeyLength 2048 `
            -HashAlgorithm SHA256 `
            -KeyExportPolicy Exportable `
            -NotBefore (Get-Date).AddDays(-1) `
            -NotAfter (Get-Date).AddYears(3) `
            -FriendlyName "PortableMic Local HTTPS" `
            -TextExtension @($sanExt)

        $securePwd = ConvertTo-SecureString -String $PwdText -Force -AsPlainText
        Export-PfxCertificate -Cert $cert -FilePath $OutPfx -Password $securePwd -Force | Out-Null
    }
    finally {
        # 清理 CurrentUser\My 暫存憑證，避免殘留於使用者憑證存放區
        if ($null -ne $cert -and -not [string]::IsNullOrEmpty($cert.Thumbprint)) {
            $storePath = "Cert:\CurrentUser\My\$($cert.Thumbprint)"
            if (Test-Path -LiteralPath $storePath) {
                Remove-Item -LiteralPath $storePath -Force -ErrorAction SilentlyContinue
            }
        }
    }
}

function New-CertWithOpenSsl {
    param(
        [string]$OutPfx,
        [string]$Ip,
        [string]$PwdText
    )

    $opensslCandidates = @(
        "D:\Anaconda3\Library\bin\openssl.exe",
        "openssl.exe"
    )

    $opensslExe = $null
    foreach ($cand in $opensslCandidates) {
        if ($cand -eq "openssl.exe") {
            $cmd = Get-Command openssl.exe -ErrorAction SilentlyContinue
            if ($null -ne $cmd) {
                $opensslExe = $cmd.Source
                break
            }
        }
        elseif (Test-Path -LiteralPath $cand) {
            $opensslExe = $cand
            break
        }
    }

    if ([string]::IsNullOrEmpty($opensslExe)) {
        throw "找不到 OpenSSL 執行檔，無法產生自簽憑證。"
    }

    $tempDir = Join-Path ([System.IO.Path]::GetTempPath()) ("portable-mic-cert-" + [Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Path $tempDir -Force | Out-Null

    try {
        $cnfPath = Join-Path $tempDir "openssl.cnf"
        $keyPath = Join-Path $tempDir "server.key"
        $crtPath = Join-Path $tempDir "server.crt"

        $altNames = New-Object System.Collections.Generic.List[string]
        $altNames.Add("DNS.1 = localhost")
        $altNames.Add("IP.1 = $Ip")
        if ($Ip -ne "127.0.0.1") {
            $altNames.Add("IP.2 = 127.0.0.1")
        }

        $cnfLines = @(
            "[req]",
            "default_bits = 2048",
            "prompt = no",
            "default_md = sha256",
            "distinguished_name = dn",
            "x509_extensions = v3_ext",
            "",
            "[dn]",
            "CN = PortableMic",
            "",
            "[v3_ext]",
            "basicConstraints = CA:FALSE",
            "keyUsage = digitalSignature, keyEncipherment",
            "extendedKeyUsage = serverAuth",
            "subjectAltName = @alt_names",
            "",
            "[alt_names]"
        ) + $altNames

        [System.IO.File]::WriteAllLines($cnfPath, $cnfLines, (New-Object System.Text.UTF8Encoding($false)))

        $prevPref = $ErrorActionPreference
        $ErrorActionPreference = "Continue"
        try {
            & $opensslExe req -x509 -nodes -days 1095 -newkey rsa:2048 -keyout $keyPath -out $crtPath -config $cnfPath 2>&1 | Out-Null
            $reqExit = $LASTEXITCODE
            if ($reqExit -ne 0 -or -not (Test-Path -LiteralPath $crtPath)) {
                throw "OpenSSL req 產生憑證失敗 (exit=$reqExit)"
            }

            # 使用相容 .NET Framework 4.x CryptoAPI 的 PKCS#12 加密參數
            & $opensslExe pkcs12 -export -out $OutPfx -inkey $keyPath -in $crtPath -passout "pass:$PwdText" -certpbe PBE-SHA1-3DES -keypbe PBE-SHA1-3DES -macalg sha1 2>&1 | Out-Null
            if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $OutPfx)) {
                & $opensslExe pkcs12 -export -out $OutPfx -inkey $keyPath -in $crtPath -passout "pass:$PwdText" 2>&1 | Out-Null
                if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $OutPfx)) {
                    throw "OpenSSL pkcs12 匯出 PFX 失敗 (exit=$LASTEXITCODE)"
                }
            }
        }
        finally {
            $ErrorActionPreference = $prevPref
        }
    }
    finally {
        if (Test-Path -LiteralPath $tempDir) {
            Remove-Item -LiteralPath $tempDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

$psError = $null
try {
    New-CertWithPowerShell -OutPfx $fullPfxPath -Ip $cleanIp -PwdText $Password
}
catch {
    $psError = $_.Exception.Message
    New-CertWithOpenSsl -OutPfx $fullPfxPath -Ip $cleanIp -PwdText $Password
}

if (-not (Test-Path -LiteralPath $fullPfxPath)) {
    throw "憑證檔案未成功產生：$fullPfxPath (PS錯誤: $psError)"
}

# 寫入對應 IP 標記檔，供快取檢查使用
$metaPath = $fullPfxPath + ".ip"
[System.IO.File]::WriteAllText($metaPath, $cleanIp, (New-Object System.Text.UTF8Encoding($false)))

Write-Output "OK:$fullPfxPath"

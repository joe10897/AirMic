using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace PortableMic
{
    public static class CertHelper
    {
        public const string DefaultCertPassword = "portable-mic";

        private static readonly string[] VirtualAdapterKeywords = new string[]
        {
            "vethernet",
            "wsl",
            "hyper-v",
            "virtual",
            "vmware",
            "virtualbox",
            "vbox",
            "docker",
            "tailscale",
            "zerotier",
            "hamachi",
            "radmin",
            "wireguard",
            "openvpn",
            "tap-",
            "wintun",
            "vpn",
            "npcap",
            "bluetooth",
            "teredo",
            "isatap",
            "pseudo",
            "loopback",
            "host-only"
        };

        /// <summary>
        /// 取得本機最適合手機連線的區域網路 IPv4 位址，優先實體 Wi-Fi / 乙太網路並略過 WSL、Hyper-V 等虛擬介面卡。
        /// </summary>
        public static string GetPrimaryLanIp()
        {
            string routedIp = GetDefaultRoutedIpv4();
            string bestIp = null;
            int bestScore = int.MinValue;

            NetworkInterface[] interfaces;
            try
            {
                interfaces = NetworkInterface.GetAllNetworkInterfaces();
            }
            catch
            {
                return string.IsNullOrEmpty(routedIp) ? "127.0.0.1" : routedIp;
            }

            for (int i = 0; i < interfaces.Length; i++)
            {
                NetworkInterface nic = interfaces[i];
                if (nic == null)
                {
                    continue;
                }

                if (nic.OperationalStatus != OperationalStatus.Up)
                {
                    continue;
                }

                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                IPInterfaceProperties ipProps;
                try
                {
                    ipProps = nic.GetIPProperties();
                }
                catch
                {
                    continue;
                }

                if (ipProps == null)
                {
                    continue;
                }

                bool hasIpv4Gateway = false;
                GatewayIPAddressInformationCollection gateways = ipProps.GatewayAddresses;
                if (gateways != null)
                {
                    for (int g = 0; g < gateways.Count; g++)
                    {
                        GatewayIPAddressInformation gw = gateways[g];
                        if (gw != null && gw.Address != null &&
                            gw.Address.AddressFamily == AddressFamily.InterNetwork &&
                            !IPAddress.Any.Equals(gw.Address))
                        {
                            hasIpv4Gateway = true;
                            break;
                        }
                    }
                }

                bool isVirtual = IsVirtualInterface(nic.Name, nic.Description);

                UnicastIPAddressInformationCollection unicasts = ipProps.UnicastAddresses;
                if (unicasts == null)
                {
                    continue;
                }

                for (int u = 0; u < unicasts.Count; u++)
                {
                    UnicastIPAddressInformation ua = unicasts[u];
                    if (ua == null || ua.Address == null)
                    {
                        continue;
                    }

                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork)
                    {
                        continue;
                    }

                    byte[] bytes = ua.Address.GetAddressBytes();
                    if (bytes == null || bytes.Length != 4)
                    {
                        continue;
                    }

                    // 排除 Loopback (127.x.x.x) 與 Link-local APIPA (169.254.x.x)
                    if (bytes[0] == 127 || (bytes[0] == 169 && bytes[1] == 254))
                    {
                        continue;
                    }

                    string ipStr = ua.Address.ToString();
                    int score = 0;

                    if (isVirtual)
                    {
                        score -= 120;
                    }

                    if (hasIpv4Gateway)
                    {
                        score += 50;
                    }

                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
                    {
                        score += 25;
                    }
                    else if (nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet ||
                             nic.NetworkInterfaceType == NetworkInterfaceType.GigabitEthernet ||
                             nic.NetworkInterfaceType == NetworkInterfaceType.FastEthernetT)
                    {
                        score += 22;
                    }

                    // 偏好標準私有區網 IPv4 網段
                    if (bytes[0] == 192 && bytes[1] == 168)
                    {
                        score += 18;
                    }
                    else if (bytes[0] == 10)
                    {
                        score += 14;
                    }
                    else if (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
                    {
                        score += 12;
                    }

                    if (!isVirtual && !string.IsNullOrEmpty(routedIp) &&
                        string.Equals(ipStr, routedIp, StringComparison.Ordinal))
                    {
                        score += 35;
                    }

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestIp = ipStr;
                    }
                }
            }

            if (!string.IsNullOrEmpty(bestIp))
            {
                return bestIp;
            }

            if (!string.IsNullOrEmpty(routedIp))
            {
                return routedIp;
            }

            return "127.0.0.1";
        }

        /// <summary>
        /// 確保本機自簽 HTTPS 憑證存在且包含目前的區域網路 IP；若已存在且有效則直接重複使用。
        /// </summary>
        public static X509Certificate2 EnsureSelfSignedCert(string pfxPath, string lanIp)
        {
            string targetIp = string.IsNullOrWhiteSpace(lanIp) ? GetPrimaryLanIp() : lanIp.Trim();
            string resolvedPfxPath = ResolvePfxPath(pfxPath);

            X509Certificate2 existing = TryLoadValidCachedCert(resolvedPfxPath, targetIp);
            if (existing != null)
            {
                return existing;
            }

            string dir = Path.GetDirectoryName(resolvedPfxPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string lastError = null;

            // 1. 優先執行 scripts\generate-cert.ps1
            string scriptPath = FindGenerateCertScript();
            if (!string.IsNullOrEmpty(scriptPath))
            {
                string output;
                string err;
                string args = string.Format(
                    "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{0}\" -PfxPath \"{1}\" -LanIp \"{2}\" -Password \"{3}\"",
                    scriptPath,
                    resolvedPfxPath,
                    targetIp,
                    DefaultCertPassword);

                if (RunProcess("powershell.exe", args, 30000, out output, out err))
                {
                    X509Certificate2 loaded = TryLoadCert(resolvedPfxPath);
                    if (loaded != null)
                    {
                        WriteIpMarker(resolvedPfxPath, targetIp);
                        return loaded;
                    }
                }
                else
                {
                    lastError = string.IsNullOrEmpty(err) ? output : err;
                }
            }

            // 2. 備援：直接以 PowerShell 內嵌命令建立 CurrentUser 自簽憑證（不需系統管理員權限）
            string psErr;
            if (GenerateCertViaInlinePowerShell(resolvedPfxPath, targetIp, out psErr))
            {
                X509Certificate2 loaded = TryLoadCert(resolvedPfxPath);
                if (loaded != null)
                {
                    WriteIpMarker(resolvedPfxPath, targetIp);
                    return loaded;
                }
            }
            else if (!string.IsNullOrEmpty(psErr))
            {
                lastError = psErr;
            }

            // 3. 最終備援：使用 OpenSSL
            string openSslErr;
            if (GenerateCertViaOpenSsl(resolvedPfxPath, targetIp, out openSslErr))
            {
                X509Certificate2 loaded = TryLoadCert(resolvedPfxPath);
                if (loaded != null)
                {
                    WriteIpMarker(resolvedPfxPath, targetIp);
                    return loaded;
                }
            }
            else if (!string.IsNullOrEmpty(openSslErr))
            {
                lastError = openSslErr;
            }

            throw new InvalidOperationException(
                string.Format("無法建立本機 HTTPS 自簽憑證（IP：{0}）。詳細錯誤：{1}",
                    targetIp,
                    string.IsNullOrEmpty(lastError) ? "未知錯誤" : lastError));
        }

        private static string ResolvePfxPath(string pfxPath)
        {
            if (string.IsNullOrWhiteSpace(pfxPath))
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                return Path.Combine(baseDir, "portable-mic.pfx");
            }
            return Path.GetFullPath(pfxPath);
        }

        private static X509Certificate2 TryLoadValidCachedCert(string pfxPath, string expectedIp)
        {
            if (!File.Exists(pfxPath))
            {
                return null;
            }

            X509Certificate2 cert = TryLoadCert(pfxPath);
            if (cert == null)
            {
                return null;
            }

            try
            {
                DateTime now = DateTime.Now;
                if (!cert.HasPrivateKey || cert.NotAfter <= now.AddDays(7) || cert.NotBefore > now.AddMinutes(5))
                {
                    cert.Dispose();
                    return null;
                }

                // 檢查 IP 是否相符（比對標記檔與 SAN 延伸欄位）
                bool ipMatches = false;
                string markerPath = pfxPath + ".ip";
                if (File.Exists(markerPath))
                {
                    string recordedIp = File.ReadAllText(markerPath, Encoding.UTF8).Trim();
                    if (string.Equals(recordedIp, expectedIp, StringComparison.Ordinal))
                    {
                        ipMatches = true;
                    }
                }

                if (!ipMatches && CertificateContainsSanIp(cert, expectedIp))
                {
                    ipMatches = true;
                }

                if (!ipMatches)
                {
                    cert.Dispose();
                    return null;
                }

                return cert;
            }
            catch
            {
                cert.Dispose();
                return null;
            }
        }

        private static bool CertificateContainsSanIp(X509Certificate2 cert, string expectedIp)
        {
            if (cert == null || string.IsNullOrEmpty(expectedIp))
            {
                return false;
            }

            for (int i = 0; i < cert.Extensions.Count; i++)
            {
                X509Extension ext = cert.Extensions[i];
                if (ext != null && ext.Oid != null && ext.Oid.Value == "2.5.29.17")
                {
                    AsnEncodedData asn = new AsnEncodedData(ext.Oid, ext.RawData);
                    string formatted = asn.Format(true);
                    if (!string.IsNullOrEmpty(formatted) &&
                        formatted.IndexOf(expectedIp, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return true;
                    }
                }
            }

            return cert.Subject != null &&
                   cert.Subject.IndexOf(expectedIp, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static X509Certificate2 TryLoadCert(string pfxPath)
        {
            if (!File.Exists(pfxPath))
            {
                return null;
            }

            try
            {
                X509Certificate2 cert = new X509Certificate2(
                    pfxPath,
                    DefaultCertPassword,
                    X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet);

                if (cert.HasPrivateKey)
                {
                    return cert;
                }

                cert.Dispose();
                return null;
            }
            catch
            {
                return null;
            }
        }

        private static void WriteIpMarker(string pfxPath, string ip)
        {
            try
            {
                File.WriteAllText(pfxPath + ".ip", ip, new UTF8Encoding(false));
            }
            catch
            {
                // 標記檔寫入失敗不影響憑證運作
            }
        }

        private static string FindGenerateCertScript()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string currentDir = Environment.CurrentDirectory;

            string[] candidates = new string[]
            {
                Path.Combine(baseDir, "scripts", "generate-cert.ps1"),
                Path.Combine(baseDir, "generate-cert.ps1"),
                Path.Combine(currentDir, "scripts", "generate-cert.ps1"),
                Path.Combine(baseDir, "..", "scripts", "generate-cert.ps1")
            };

            for (int i = 0; i < candidates.Length; i++)
            {
                try
                {
                    string full = Path.GetFullPath(candidates[i]);
                    if (File.Exists(full))
                    {
                        return full;
                    }
                }
                catch
                {
                }
            }

            return null;
        }

        private static bool GenerateCertViaInlinePowerShell(string pfxPath, string lanIp, out string error)
        {
            string escapedPfx = pfxPath.Replace("'", "''");
            string escapedIp = lanIp.Replace("'", "''");
            string escapedPwd = DefaultCertPassword.Replace("'", "''");

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("$ErrorActionPreference = 'Stop'");
            sb.AppendLine(string.Format("$ip = '{0}'", escapedIp));
            sb.AppendLine(string.Format("$outPfx = '{0}'", escapedPfx));
            sb.AppendLine(string.Format("$pwd = '{0}'", escapedPwd));
            sb.AppendLine("$san = '2.5.29.17={text}IPAddress=' + $ip + '&DNS=localhost'");
            sb.AppendLine("if ($ip -ne '127.0.0.1') { $san = '2.5.29.17={text}IPAddress=' + $ip + '&IPAddress=127.0.0.1&DNS=localhost' }");
            sb.AppendLine("$c = $null");
            sb.AppendLine("try {");
            sb.AppendLine("  $c = New-SelfSignedCertificate -Subject ('CN=PortableMic (' + $ip + ')') -CertStoreLocation 'Cert:\\CurrentUser\\My' -KeyAlgorithm RSA -KeyLength 2048 -HashAlgorithm SHA256 -KeyExportPolicy Exportable -NotBefore (Get-Date).AddDays(-1) -NotAfter (Get-Date).AddYears(3) -FriendlyName 'PortableMic Local HTTPS' -TextExtension @($san)");
            sb.AppendLine("  $sp = ConvertTo-SecureString -String $pwd -Force -AsPlainText");
            sb.AppendLine("  Export-PfxCertificate -Cert $c -FilePath $outPfx -Password $sp -Force | Out-Null");
            sb.AppendLine("} finally {");
            sb.AppendLine("  if ($c -ne $null -and $c.Thumbprint) { Remove-Item ('Cert:\\CurrentUser\\My\\' + $c.Thumbprint) -Force -ErrorAction SilentlyContinue }");
            sb.AppendLine("}");

            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(sb.ToString()));
            string output;
            string err;
            bool ok = RunProcess(
                "powershell.exe",
                "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded,
                30000,
                out output,
                out err);

            error = string.IsNullOrEmpty(err) ? output : err;
            return ok && File.Exists(pfxPath);
        }

        private static bool GenerateCertViaOpenSsl(string pfxPath, string lanIp, out string error)
        {
            error = null;
            string opensslPath = @"D:\Anaconda3\Library\bin\openssl.exe";
            if (!File.Exists(opensslPath))
            {
                opensslPath = "openssl.exe";
            }

            string tempDir = Path.Combine(Path.GetTempPath(), "portable-mic-cert-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            try
            {
                string cnfPath = Path.Combine(tempDir, "openssl.cnf");
                string keyPath = Path.Combine(tempDir, "server.key");
                string crtPath = Path.Combine(tempDir, "server.crt");

                StringBuilder cnf = new StringBuilder();
                cnf.AppendLine("[req]");
                cnf.AppendLine("default_bits = 2048");
                cnf.AppendLine("prompt = no");
                cnf.AppendLine("default_md = sha256");
                cnf.AppendLine("distinguished_name = dn");
                cnf.AppendLine("x509_extensions = v3_ext");
                cnf.AppendLine("[dn]");
                cnf.AppendLine("CN = PortableMic");
                cnf.AppendLine("[v3_ext]");
                cnf.AppendLine("basicConstraints = CA:FALSE");
                cnf.AppendLine("keyUsage = digitalSignature, keyEncipherment");
                cnf.AppendLine("extendedKeyUsage = serverAuth");
                cnf.AppendLine("subjectAltName = @alt_names");
                cnf.AppendLine("[alt_names]");
                cnf.AppendLine("DNS.1 = localhost");
                cnf.AppendLine("IP.1 = " + lanIp);
                if (!string.Equals(lanIp, "127.0.0.1", StringComparison.Ordinal))
                {
                    cnf.AppendLine("IP.2 = 127.0.0.1");
                }

                File.WriteAllText(cnfPath, cnf.ToString(), new UTF8Encoding(false));

                string stdout;
                string stderr;
                string reqArgs = string.Format(
                    "req -x509 -nodes -days 1095 -newkey rsa:2048 -keyout \"{0}\" -out \"{1}\" -config \"{2}\"",
                    keyPath, crtPath, cnfPath);

                if (!RunProcess(opensslPath, reqArgs, 30000, out stdout, out stderr))
                {
                    error = string.IsNullOrEmpty(stderr) ? stdout : stderr;
                    return false;
                }

                string pkcsArgs = string.Format(
                    "pkcs12 -export -out \"{0}\" -inkey \"{1}\" -in \"{2}\" -passout pass:{3} -certpbe PBE-SHA1-3DES -keypbe PBE-SHA1-3DES -macalg sha1",
                    pfxPath, keyPath, crtPath, DefaultCertPassword);

                if (!RunProcess(opensslPath, pkcsArgs, 30000, out stdout, out stderr))
                {
                    string fallbackArgs = string.Format(
                        "pkcs12 -export -out \"{0}\" -inkey \"{1}\" -in \"{2}\" -passout pass:{3}",
                        pfxPath, keyPath, crtPath, DefaultCertPassword);
                    if (!RunProcess(opensslPath, fallbackArgs, 30000, out stdout, out stderr))
                    {
                        error = string.IsNullOrEmpty(stderr) ? stdout : stderr;
                        return false;
                    }
                }

                return File.Exists(pfxPath);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempDir))
                    {
                        Directory.Delete(tempDir, true);
                    }
                }
                catch
                {
                }
            }
        }

        private static bool RunProcess(string fileName, string arguments, int timeoutMs, out string stdout, out string stderr)
        {
            stdout = string.Empty;
            stderr = string.Empty;

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = fileName;
                psi.Arguments = arguments;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;

                using (Process proc = new Process())
                {
                    proc.StartInfo = psi;
                    proc.Start();
                    stdout = proc.StandardOutput.ReadToEnd();
                    stderr = proc.StandardError.ReadToEnd();

                    if (!proc.WaitForExit(timeoutMs))
                    {
                        try { proc.Kill(); } catch { }
                        stderr = "程序執行逾時。";
                        return false;
                    }

                    return proc.ExitCode == 0;
                }
            }
            catch (Exception ex)
            {
                stderr = ex.Message;
                return false;
            }
        }

        private static bool IsVirtualInterface(string name, string description)
        {
            string combined = ((name ?? string.Empty) + " " + (description ?? string.Empty)).ToLowerInvariant();
            for (int i = 0; i < VirtualAdapterKeywords.Length; i++)
            {
                if (combined.IndexOf(VirtualAdapterKeywords[i], StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static string GetDefaultRoutedIpv4()
        {
            try
            {
                using (Socket socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    socket.Connect("8.8.8.8", 65530);
                    IPEndPoint endPoint = socket.LocalEndPoint as IPEndPoint;
                    if (endPoint != null && endPoint.Address != null)
                    {
                        return endPoint.Address.ToString();
                    }
                }
            }
            catch
            {
            }
            return null;
        }
    }
}

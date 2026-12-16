using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace PortableMic
{
    /// <summary>
    /// 使用 TcpListener + SslStream 實作的本地 HTTPS 靜態檔案與 RFC 6455 WebSocket 伺服器（不需系統管理員權限）。
    /// </summary>
    public class MicHttpsServer : IMicServer
    {
        private const string WebSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
        private const int MaxHttpHeaderBytes = 32768;
        private const int MaxWebSocketPayloadBytes = 4 * 1024 * 1024;

        private readonly object _stateLock = new object();
        private TcpListener _listener;
        private Thread _acceptThread;
        private X509Certificate2 _certificate;
        private WebSocketSession _activeSession;

        private volatile bool _isRunning;
        private bool _disposed;
        private string _serverUrl = string.Empty;
        private string _localIp = "127.0.0.1";
        private int _port;
        private string _webRootFullPath = string.Empty;

        private bool _lastServerMuted;
        private string _lastTargetDevice = string.Empty;
        private bool _remotePttActive;
        private string _remotePttReason = string.Empty;

        public string ServerUrl
        {
            get { return _serverUrl; }
        }

        public string LocalIp
        {
            get { return _localIp; }
        }

        public int Port
        {
            get { return _port; }
        }

        public bool IsRunning
        {
            get { return _isRunning; }
        }

        public event Action<byte[], int, int> PcmFrameReceived;
        public event Action<ClientStatusInfo> ClientStatusChanged;
        public event Action<string> LogMessage;

        public MicHttpsServer()
        {
        }

        public void Start(int port, string webRootPath, string certPath)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException("MicHttpsServer");
            }

            Stop();

            int basePort = (port > 0 && port <= 65530) ? port : 8443;
            string resolvedWebRoot = ResolveWebRoot(webRootPath);
            string localIp = CertHelper.GetPrimaryLanIp();

            RaiseLog(string.Format("正在準備本機 HTTPS 憑證（IP：{0}）...", localIp));
            X509Certificate2 cert = CertHelper.EnsureSelfSignedCert(certPath, localIp);

            TcpListener boundListener = null;
            int boundPort = basePort;
            Exception lastBindError = null;

            for (int offset = 0; offset <= 5; offset++)
            {
                int candidatePort = basePort + offset;
                if (candidatePort > 65535)
                {
                    break;
                }

                TcpListener candidate = null;
                try
                {
                    candidate = new TcpListener(IPAddress.Any, candidatePort);
                    candidate.Start();
                    boundListener = candidate;
                    boundPort = candidatePort;
                    break;
                }
                catch (Exception ex)
                {
                    lastBindError = ex;
                    if (candidate != null)
                    {
                        try { candidate.Stop(); } catch { }
                    }
                }
            }

            if (boundListener == null)
            {
                cert.Dispose();
                throw new InvalidOperationException(
                    string.Format("無法監聽連接埠 {0}～{1}：{2}",
                        basePort,
                        basePort + 5,
                        lastBindError != null ? lastBindError.Message : "連接埠已被佔用"));
            }

            lock (_stateLock)
            {
                _certificate = cert;
                _listener = boundListener;
                _webRootFullPath = resolvedWebRoot;
                _localIp = localIp;
                _port = boundPort;
                _serverUrl = string.Format("https://{0}:{1}", _localIp, _port);
                _isRunning = true;

                _acceptThread = new Thread(AcceptLoop);
                _acceptThread.IsBackground = true;
                _acceptThread.Name = "MicHttpsServer-Accept";
                _acceptThread.Start();
            }

            RaiseLog(string.Format("HTTPS / WebSocket 伺服器已啟動：{0}", _serverUrl));
        }

        public void Stop()
        {
            TcpListener listenerToStop;
            WebSocketSession sessionToClose;
            X509Certificate2 certToDispose;
            Thread acceptThreadToJoin;
            bool hadActiveSession = false;

            lock (_stateLock)
            {
                _isRunning = false;
                _remotePttActive = false;
                _remotePttReason = string.Empty;
                listenerToStop = _listener;
                _listener = null;

                sessionToClose = _activeSession;
                _activeSession = null;
                hadActiveSession = (sessionToClose != null);

                certToDispose = _certificate;
                _certificate = null;

                acceptThreadToJoin = _acceptThread;
                _acceptThread = null;
            }

            if (listenerToStop != null)
            {
                try { listenerToStop.Stop(); } catch { }
            }

            if (sessionToClose != null)
            {
                sessionToClose.CloseQuietly();
            }

            if (acceptThreadToJoin != null && acceptThreadToJoin != Thread.CurrentThread)
            {
                try { acceptThreadToJoin.Join(1000); } catch { }
            }

            if (certToDispose != null)
            {
                try { certToDispose.Dispose(); } catch { }
            }

            if (hadActiveSession)
            {
                RaiseClientStatus(new ClientStatusInfo());
            }
        }

        public void SendStatus(bool muted, string targetDevice)
        {
            WebSocketSession session;
            lock (_stateLock)
            {
                _lastServerMuted = muted;
                _lastTargetDevice = targetDevice ?? string.Empty;
                session = _activeSession;
            }

            if (session != null)
            {
                string json = BuildStatusJson(muted, targetDevice ?? string.Empty);
                session.TrySendText(json);
            }
        }

        public void SendRemotePtt(bool active, string reason)
        {
            string safeReason = reason ?? string.Empty;
            WebSocketSession session;
            ClientStatusInfo statusSnapshot = null;

            lock (_stateLock)
            {
                _remotePttActive = active;
                _remotePttReason = safeReason;
                session = _activeSession;
                if (session != null)
                {
                    session.RemotePttActive = active;
                    statusSnapshot = session.CreateSnapshot(true);
                }
            }

            if (session != null)
            {
                string json = BuildRemotePttJson(active, safeReason);
                session.TrySendText(json);
            }

            if (statusSnapshot != null)
            {
                RaiseClientStatus(statusSnapshot);
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            Stop();
        }

        private void AcceptLoop()
        {
            while (_isRunning)
            {
                TcpListener listener = _listener;
                if (listener == null)
                {
                    break;
                }

                TcpClient client = null;
                try
                {
                    client = listener.AcceptTcpClient();
                }
                catch (SocketException)
                {
                    if (!_isRunning)
                    {
                        break;
                    }
                    continue;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (_isRunning)
                    {
                        RaiseLog("接收連線時發生錯誤：" + ex.Message);
                    }
                    continue;
                }

                if (client != null)
                {
                    if (!_isRunning)
                    {
                        try { client.Close(); } catch { }
                        break;
                    }

                    ThreadPool.QueueUserWorkItem(HandleClientWorkItem, client);
                }
            }
        }

        private void HandleClientWorkItem(object state)
        {
            TcpClient tcpClient = state as TcpClient;
            if (tcpClient == null)
            {
                return;
            }

            bool handedOffToWebSocket = false;
            SslStream sslStream = null;

            try
            {
                tcpClient.NoDelay = true;
                tcpClient.ReceiveTimeout = 15000;
                tcpClient.SendTimeout = 15000;

                X509Certificate2 cert = _certificate;
                if (cert == null || !_isRunning)
                {
                    return;
                }

                sslStream = new SslStream(tcpClient.GetStream(), false);
                sslStream.ReadTimeout = 15000;
                sslStream.WriteTimeout = 15000;

                // 同時相容現代 Android Chrome (TLS 1.2) 與 .NET Framework 4.x 測試用戶端
                SslProtocols protocols = SslProtocols.Tls12 | SslProtocols.Tls11 | SslProtocols.Tls;
                sslStream.AuthenticateAsServer(cert, false, protocols, false);

                HttpRequestInfo req = ReadHttpRequest(sslStream);
                if (req == null)
                {
                    return;
                }

                string upgradeHeader = null;
                string wsKey = null;
                bool isWsUpgrade =
                    string.Equals(req.Path, "/ws", StringComparison.OrdinalIgnoreCase) &&
                    req.Headers.TryGetValue("upgrade", out upgradeHeader) &&
                    upgradeHeader.IndexOf("websocket", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    req.Headers.TryGetValue("sec-websocket-key", out wsKey) &&
                    !string.IsNullOrWhiteSpace(wsKey);

                if (isWsUpgrade)
                {
                    handedOffToWebSocket = true;
                    HandleWebSocketConnection(tcpClient, sslStream, wsKey.Trim());
                    return;
                }

                HandleStaticHttpRequest(sslStream, req);
            }
            catch (IOException)
            {
                // 瀏覽器於自簽憑證確認前中斷 TLS 握手屬正常現象
            }
            catch (AuthenticationException)
            {
                // 自簽憑證首次警告階段瀏覽器會主動關閉 TLS 連線
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception ex)
            {
                if (_isRunning)
                {
                    RaiseLog("處理連線錯誤：" + ex.Message);
                }
            }
            finally
            {
                if (!handedOffToWebSocket)
                {
                    if (sslStream != null)
                    {
                        try { sslStream.Dispose(); } catch { }
                    }
                    try { tcpClient.Close(); } catch { }
                }
            }
        }

        private HttpRequestInfo ReadHttpRequest(Stream stream)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                byte[] buf = new byte[1];
                int state = 0;

                while (ms.Length < MaxHttpHeaderBytes)
                {
                    int read = stream.Read(buf, 0, 1);
                    if (read <= 0)
                    {
                        return null;
                    }

                    byte b = buf[0];
                    ms.WriteByte(b);

                    if (state == 0 && b == '\r') state = 1;
                    else if (state == 1 && b == '\n') state = 2;
                    else if (state == 2 && b == '\r') state = 3;
                    else if (state == 3 && b == '\n') break;
                    else state = (b == '\r') ? 1 : 0;
                }

                string headerText = Encoding.ASCII.GetString(ms.ToArray());
                string[] lines = headerText.Split(new string[] { "\r\n" }, StringSplitOptions.None);
                if (lines.Length == 0 || string.IsNullOrWhiteSpace(lines[0]))
                {
                    return null;
                }

                string[] parts = lines[0].Split(' ');
                if (parts.Length < 2)
                {
                    return null;
                }

                HttpRequestInfo req = new HttpRequestInfo();
                req.Method = parts[0].Trim().ToUpperInvariant();

                string rawTarget = parts[1].Trim();
                int qIndex = rawTarget.IndexOf('?');
                string pathOnly = (qIndex >= 0) ? rawTarget.Substring(0, qIndex) : rawTarget;
                req.Path = Uri.UnescapeDataString(pathOnly);

                for (int i = 1; i < lines.Length; i++)
                {
                    string line = lines[i];
                    if (string.IsNullOrEmpty(line))
                    {
                        break;
                    }

                    int colon = line.IndexOf(':');
                    if (colon <= 0)
                    {
                        continue;
                    }

                    string name = line.Substring(0, colon).Trim().ToLowerInvariant();
                    string value = line.Substring(colon + 1).Trim();
                    req.Headers[name] = value;
                }

                return req;
            }
        }

        private void HandleStaticHttpRequest(Stream stream, HttpRequestInfo req)
        {
            if (req.Method != "GET" && req.Method != "HEAD")
            {
                WriteHttpResponse(stream, 405, "Method Not Allowed", "text/plain; charset=utf-8",
                    Encoding.UTF8.GetBytes("不支援的 HTTP 請求方法。"), false);
                return;
            }

            if (string.Equals(req.Path, "/health", StringComparison.OrdinalIgnoreCase))
            {
                byte[] healthBody = Encoding.UTF8.GetBytes("{\"status\":\"ok\"}");
                WriteHttpResponse(stream, 200, "OK", "application/json; charset=utf-8", healthBody, req.Method == "HEAD");
                return;
            }

            string relPath = req.Path;
            if (string.IsNullOrEmpty(relPath) || relPath == "/")
            {
                relPath = "/index.html";
            }

            if (relPath.IndexOf("..", StringComparison.Ordinal) >= 0 ||
                relPath.IndexOf('\\') >= 0 ||
                relPath.IndexOf('\0') >= 0 ||
                relPath.IndexOf(':') >= 0)
            {
                WriteHttpResponse(stream, 403, "Forbidden", "text/plain; charset=utf-8",
                    Encoding.UTF8.GetBytes("禁止存取的路徑。"), req.Method == "HEAD");
                return;
            }

            string sanitized = relPath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
            if (string.IsNullOrEmpty(sanitized) || Path.IsPathRooted(sanitized))
            {
                WriteHttpResponse(stream, 403, "Forbidden", "text/plain; charset=utf-8",
                    Encoding.UTF8.GetBytes("禁止存取的路徑。"), req.Method == "HEAD");
                return;
            }

            string root = _webRootFullPath;
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            {
                WriteHttpResponse(stream, 404, "Not Found", "text/plain; charset=utf-8",
                    Encoding.UTF8.GetBytes("找不到行動端網頁目錄（mobile-web）。"), req.Method == "HEAD");
                return;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(Path.Combine(root, sanitized));
            }
            catch
            {
                WriteHttpResponse(stream, 403, "Forbidden", "text/plain; charset=utf-8",
                    Encoding.UTF8.GetBytes("禁止存取的路徑。"), req.Method == "HEAD");
                return;
            }

            string normalizedRoot = root.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                ? root
                : root + Path.DirectorySeparatorChar;

            if (!fullPath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
            {
                WriteHttpResponse(stream, 403, "Forbidden", "text/plain; charset=utf-8",
                    Encoding.UTF8.GetBytes("禁止存取的路徑。"), req.Method == "HEAD");
                return;
            }

            if (!File.Exists(fullPath))
            {
                WriteHttpResponse(stream, 404, "Not Found", "text/plain; charset=utf-8",
                    Encoding.UTF8.GetBytes("找不到指定的檔案。"), req.Method == "HEAD");
                return;
            }

            byte[] content = File.ReadAllBytes(fullPath);
            string mimeType = GetMimeTypeForPath(fullPath);
            WriteHttpResponse(stream, 200, "OK", mimeType, content, req.Method == "HEAD");
        }

        private static void WriteHttpResponse(Stream stream, int statusCode, string reasonPhrase, string contentType, byte[] body, bool headOnly)
        {
            byte[] safeBody = body ?? new byte[0];
            StringBuilder sb = new StringBuilder();
            sb.AppendFormat("HTTP/1.1 {0} {1}\r\n", statusCode, reasonPhrase);
            sb.AppendFormat("Content-Type: {0}\r\n", contentType);
            sb.AppendFormat("Content-Length: {0}\r\n", safeBody.Length);
            sb.Append("Cache-Control: no-cache, no-store, must-revalidate\r\n");
            sb.Append("Pragma: no-cache\r\n");
            sb.Append("Connection: close\r\n");
            sb.Append("\r\n");

            byte[] headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
            stream.Write(headerBytes, 0, headerBytes.Length);
            if (!headOnly && safeBody.Length > 0)
            {
                stream.Write(safeBody, 0, safeBody.Length);
            }
            stream.Flush();
        }

        private void HandleWebSocketConnection(TcpClient tcpClient, SslStream sslStream, string wsKey)
        {
            string clientIp = "未知";
            try
            {
                IPEndPoint remote = tcpClient.Client.RemoteEndPoint as IPEndPoint;
                if (remote != null && remote.Address != null)
                {
                    clientIp = remote.Address.ToString();
                }
            }
            catch
            {
            }

            // RFC 6455 Handshake
            string acceptKey = ComputeWebSocketAccept(wsKey);
            string handshake =
                "HTTP/1.1 101 Switching Protocols\r\n" +
                "Upgrade: websocket\r\n" +
                "Connection: Upgrade\r\n" +
                "Sec-WebSocket-Accept: " + acceptKey + "\r\n\r\n";

            byte[] handshakeBytes = Encoding.ASCII.GetBytes(handshake);
            sslStream.Write(handshakeBytes, 0, handshakeBytes.Length);
            sslStream.Flush();

            tcpClient.ReceiveTimeout = 0;
            sslStream.ReadTimeout = Timeout.Infinite;
            sslStream.WriteTimeout = 10000;

            WebSocketSession session = new WebSocketSession(tcpClient, sslStream, clientIp);
            WebSocketSession previousSession;
            bool serverMutedSnapshot;
            string targetDeviceSnapshot;
            bool remotePttSnapshot;

            lock (_stateLock)
            {
                if (!_isRunning)
                {
                    session.CloseQuietly();
                    return;
                }

                previousSession = _activeSession;
                _activeSession = session;
                serverMutedSnapshot = _lastServerMuted;
                targetDeviceSnapshot = _lastTargetDevice;
                remotePttSnapshot = _remotePttActive;
                session.RemotePttActive = remotePttSnapshot;
            }

            if (previousSession != null)
            {
                RaiseLog("偵測到新手機連線，正在替換舊的連線工作階段。");
                previousSession.CloseQuietly();
            }

            RaiseLog(string.Format("手機已連線（{0}）", clientIp));
            RaiseClientStatus(session.CreateSnapshot(true));

            // 同步目前電腦端靜音與目標裝置狀態給剛連上的手機
            session.TrySendText(BuildStatusJson(serverMutedSnapshot, targetDeviceSnapshot));

            try
            {
                ReadWebSocketFramesLoop(session);
            }
            catch (IOException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception ex)
            {
                if (_isRunning && !session.IsClosed)
                {
                    RaiseLog("WebSocket 串流中斷：" + ex.Message);
                }
            }
            finally
            {
                session.CloseQuietly();

                bool shouldNotifyDisconnect = false;
                lock (_stateLock)
                {
                    if (_activeSession == session)
                    {
                        _activeSession = null;
                        shouldNotifyDisconnect = true;
                    }
                }

                if (shouldNotifyDisconnect)
                {
                    RaiseLog(string.Format("手機已斷線（{0}）", clientIp));
                    RaiseClientStatus(new ClientStatusInfo());
                }
            }
        }

        private void ReadWebSocketFramesLoop(WebSocketSession session)
        {
            Stream stream = session.Stream;
            byte[] header2 = new byte[2];
            byte[] extLenBuf = new byte[8];
            byte[] maskKey = new byte[4];

            MemoryStream fragmentBuffer = null;
            int fragmentOpcode = 0;

            try
            {
                while (_isRunning && !session.IsClosed)
                {
                    if (!ReadExact(stream, header2, 0, 2))
                    {
                        break;
                    }

                    bool fin = (header2[0] & 0x80) != 0;
                    int opcode = header2[0] & 0x0F;
                    bool masked = (header2[1] & 0x80) != 0;
                    long payloadLen = header2[1] & 0x7F;

                    if (payloadLen == 126)
                    {
                        if (!ReadExact(stream, extLenBuf, 0, 2))
                        {
                            break;
                        }
                        payloadLen = ((int)extLenBuf[0] << 8) | extLenBuf[1];
                    }
                    else if (payloadLen == 127)
                    {
                        if (!ReadExact(stream, extLenBuf, 0, 8))
                        {
                            break;
                        }
                        ulong len64 = 0;
                        for (int i = 0; i < 8; i++)
                        {
                            len64 = (len64 << 8) | extLenBuf[i];
                        }
                        if (len64 > (ulong)MaxWebSocketPayloadBytes)
                        {
                            session.TrySendClose(1009);
                            break;
                        }
                        payloadLen = (long)len64;
                    }

                    if (payloadLen < 0 || payloadLen > MaxWebSocketPayloadBytes)
                    {
                        session.TrySendClose(1009);
                        break;
                    }

                    if (masked)
                    {
                        if (!ReadExact(stream, maskKey, 0, 4))
                        {
                            break;
                        }
                    }

                    byte[] payload = new byte[(int)payloadLen];
                    if (payloadLen > 0)
                    {
                        if (!ReadExact(stream, payload, 0, (int)payloadLen))
                        {
                            break;
                        }

                        if (masked)
                        {
                            for (int i = 0; i < payload.Length; i++)
                            {
                                payload[i] = (byte)(payload[i] ^ maskKey[i & 3]);
                            }
                        }
                    }

                    // 控制訊框（RFC 6455 允許穿插於分段訊框中間）
                    if (opcode == 0x8)
                    {
                        session.TrySendClose(1000);
                        break;
                    }
                    else if (opcode == 0x9)
                    {
                        session.TrySendFrame(0xA, payload);
                        continue;
                    }
                    else if (opcode == 0xA)
                    {
                        continue;
                    }

                    // 資料訊框：0x1 文字、0x2 二進位、0x0 接續分段
                    if (opcode == 0x1 || opcode == 0x2)
                    {
                        if (fin && fragmentBuffer == null)
                        {
                            DispatchWebSocketMessage(session, opcode, payload);
                        }
                        else
                        {
                            if (fragmentBuffer != null)
                            {
                                fragmentBuffer.Dispose();
                            }
                            fragmentBuffer = new MemoryStream();
                            fragmentOpcode = opcode;
                            if (payload.Length > 0)
                            {
                                fragmentBuffer.Write(payload, 0, payload.Length);
                            }

                            if (fin)
                            {
                                byte[] fullData = fragmentBuffer.ToArray();
                                fragmentBuffer.Dispose();
                                fragmentBuffer = null;
                                DispatchWebSocketMessage(session, fragmentOpcode, fullData);
                            }
                        }
                    }
                    else if (opcode == 0x0)
                    {
                        if (fragmentBuffer == null)
                        {
                            continue;
                        }

                        if (fragmentBuffer.Length + payload.Length > MaxWebSocketPayloadBytes)
                        {
                            session.TrySendClose(1009);
                            break;
                        }

                        if (payload.Length > 0)
                        {
                            fragmentBuffer.Write(payload, 0, payload.Length);
                        }

                        if (fin)
                        {
                            byte[] fullData = fragmentBuffer.ToArray();
                            fragmentBuffer.Dispose();
                            fragmentBuffer = null;
                            DispatchWebSocketMessage(session, fragmentOpcode, fullData);
                        }
                    }
                }
            }
            finally
            {
                if (fragmentBuffer != null)
                {
                    fragmentBuffer.Dispose();
                }
            }
        }

        private void DispatchWebSocketMessage(WebSocketSession session, int opcode, byte[] payload)
        {
            if (opcode == 0x2)
            {
                if (payload != null && payload.Length > 0)
                {
                    Action<byte[], int, int> handler = PcmFrameReceived;
                    if (handler != null)
                    {
                        handler(payload, 0, payload.Length);
                    }
                }
                return;
            }

            if (opcode == 0x1)
            {
                string text = Encoding.UTF8.GetString(payload ?? new byte[0]);
                HandleClientJsonMessage(session, text);
            }
        }

        private void HandleClientJsonMessage(WebSocketSession session, string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return;
            }

            string msgType = ExtractJsonString(json, "type");
            if (string.IsNullOrEmpty(msgType))
            {
                return;
            }

            if (string.Equals(msgType, "ping", StringComparison.OrdinalIgnoreCase))
            {
                string rawTs = ExtractJsonRawScalar(json, "ts");
                if (string.IsNullOrEmpty(rawTs))
                {
                    rawTs = "0";
                }
                string pongJson = string.Format("{{\"type\":\"pong\",\"ts\":{0}}}", rawTs);
                session.TrySendText(pongJson);

                int rttVal;
                if (TryExtractJsonInt(json, "rtt", out rttVal) || TryExtractJsonInt(json, "latencyMs", out rttVal))
                {
                    if (rttVal >= 0 && rttVal != session.LatencyMs)
                    {
                        session.LatencyMs = rttVal;
                        RaiseClientStatus(session.CreateSnapshot(true));
                    }
                }
                return;
            }

            if (string.Equals(msgType, "hello", StringComparison.OrdinalIgnoreCase))
            {
                string device = ExtractJsonString(json, "device");
                if (string.IsNullOrEmpty(device))
                {
                    device = ExtractJsonString(json, "deviceName");
                }
                if (string.IsNullOrEmpty(device))
                {
                    device = ExtractJsonString(json, "name");
                }

                if (!string.IsNullOrEmpty(device))
                {
                    session.DeviceName = device;
                }

                bool muted;
                if (TryExtractJsonBool(json, "muted", out muted))
                {
                    session.ClientMuted = muted;
                }

                bool armed;
                if (TryExtractJsonBool(json, "armed", out armed))
                {
                    session.ClientArmed = armed;
                }

                bool remoteActive;
                string remoteReason;
                lock (_stateLock)
                {
                    remoteActive = _remotePttActive;
                    remoteReason = _remotePttReason;
                    session.RemotePttActive = remoteActive;
                }

                RaiseLog(string.Format("已辨識手機裝置：{0}", string.IsNullOrEmpty(session.DeviceName) ? "Android 裝置" : session.DeviceName));
                RaiseClientStatus(session.CreateSnapshot(true));

                // 若電腦端目前正在遠端聯動收音，於重連完成 hello 後立即補發狀態，避免斷線重連漏接訊號
                if (remoteActive)
                {
                    session.TrySendText(BuildRemotePttJson(true, remoteReason));
                }
                return;
            }

            if (string.Equals(msgType, "armed", StringComparison.OrdinalIgnoreCase))
            {
                bool armed;
                if (TryExtractJsonBool(json, "armed", out armed))
                {
                    session.ClientArmed = armed;
                    RaiseClientStatus(session.CreateSnapshot(true));
                }
                return;
            }

            if (string.Equals(msgType, "mute", StringComparison.OrdinalIgnoreCase))
            {
                bool muted;
                if (TryExtractJsonBool(json, "muted", out muted))
                {
                    session.ClientMuted = muted;
                    RaiseClientStatus(session.CreateSnapshot(true));
                }
                return;
            }

            if (string.Equals(msgType, "latency", StringComparison.OrdinalIgnoreCase))
            {
                int latency;
                if (TryExtractJsonInt(json, "ms", out latency) ||
                    TryExtractJsonInt(json, "rtt", out latency) ||
                    TryExtractJsonInt(json, "latencyMs", out latency))
                {
                    if (latency >= 0)
                    {
                        session.LatencyMs = latency;
                        RaiseClientStatus(session.CreateSnapshot(true));
                    }
                }
            }
        }

        private void RaiseClientStatus(ClientStatusInfo status)
        {
            Action<ClientStatusInfo> handler = ClientStatusChanged;
            if (handler != null)
            {
                try
                {
                    handler(status);
                }
                catch
                {
                }
            }
        }

        private void RaiseLog(string message)
        {
            Action<string> handler = LogMessage;
            if (handler != null)
            {
                try
                {
                    handler(message);
                }
                catch
                {
                }
            }
        }

        private static bool ReadExact(Stream stream, byte[] buffer, int offset, int count)
        {
            int totalRead = 0;
            while (totalRead < count)
            {
                int n = stream.Read(buffer, offset + totalRead, count - totalRead);
                if (n <= 0)
                {
                    return false;
                }
                totalRead += n;
            }
            return true;
        }

        private static string ComputeWebSocketAccept(string secWebSocketKey)
        {
            byte[] combined = Encoding.ASCII.GetBytes(secWebSocketKey + WebSocketGuid);
            using (SHA1 sha1 = SHA1.Create())
            {
                byte[] hash = sha1.ComputeHash(combined);
                return Convert.ToBase64String(hash);
            }
        }

        private static string ResolveWebRoot(string webRootPath)
        {
            if (!string.IsNullOrWhiteSpace(webRootPath))
            {
                return Path.GetFullPath(webRootPath);
            }

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string candidate1 = Path.Combine(baseDir, "mobile-web");
            if (Directory.Exists(candidate1))
            {
                return Path.GetFullPath(candidate1);
            }

            string candidate2 = Path.Combine(Environment.CurrentDirectory, "mobile-web");
            if (Directory.Exists(candidate2))
            {
                return Path.GetFullPath(candidate2);
            }

            return Path.GetFullPath(candidate1);
        }

        private static string GetMimeTypeForPath(string fullPath)
        {
            string fileName = Path.GetFileName(fullPath) ?? string.Empty;
            if (string.Equals(fileName, "manifest.json", StringComparison.OrdinalIgnoreCase))
            {
                return "application/manifest+json; charset=utf-8";
            }

            string ext = (Path.GetExtension(fullPath) ?? string.Empty).ToLowerInvariant();
            switch (ext)
            {
                case ".html":
                case ".htm":
                    return "text/html; charset=utf-8";
                case ".css":
                    return "text/css; charset=utf-8";
                case ".js":
                case ".mjs":
                    return "application/javascript; charset=utf-8";
                case ".webmanifest":
                    return "application/manifest+json; charset=utf-8";
                case ".json":
                    return "application/json; charset=utf-8";
                case ".svg":
                    return "image/svg+xml";
                case ".png":
                    return "image/png";
                case ".ico":
                    return "image/x-icon";
                case ".webp":
                    return "image/webp";
                default:
                    return "application/octet-stream";
            }
        }

        private static string BuildStatusJson(bool muted, string targetDevice)
        {
            return string.Format(
                "{{\"type\":\"status\",\"muted\":{0},\"targetDevice\":\"{1}\"}}",
                muted ? "true" : "false",
                EscapeJsonString(targetDevice));
        }

        private static string BuildRemotePttJson(bool active, string reason)
        {
            return string.Format(
                "{{\"type\":\"remote_ptt\",\"active\":{0},\"reason\":\"{1}\"}}",
                active ? "true" : "false",
                EscapeJsonString(reason));
        }

        private static string EscapeJsonString(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            StringBuilder sb = new StringBuilder(value.Length + 8);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                        {
                            sb.AppendFormat("\\u{0:x4}", (int)c);
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            return sb.ToString();
        }

        private static string ExtractJsonString(string json, string key)
        {
            string pattern = "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"";
            Match m = Regex.Match(json, pattern, RegexOptions.CultureInvariant);
            if (!m.Success)
            {
                return null;
            }
            return UnescapeJsonString(m.Groups[1].Value);
        }

        private static string ExtractJsonRawScalar(string json, string key)
        {
            string pattern = "\"" + Regex.Escape(key) + "\"\\s*:\\s*(\"(?:\\\\.|[^\"\\\\])*\"|-?\\d+(?:\\.\\d+)?(?:[eE][+-]?\\d+)?|true|false|null)";
            Match m = Regex.Match(json, pattern, RegexOptions.CultureInvariant);
            if (!m.Success)
            {
                return null;
            }
            return m.Groups[1].Value;
        }

        private static bool TryExtractJsonBool(string json, string key, out bool value)
        {
            value = false;
            string pattern = "\"" + Regex.Escape(key) + "\"\\s*:\\s*(true|false)";
            Match m = Regex.Match(json, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!m.Success)
            {
                return false;
            }
            value = string.Equals(m.Groups[1].Value, "true", StringComparison.OrdinalIgnoreCase);
            return true;
        }

        private static bool TryExtractJsonInt(string json, string key, out int value)
        {
            value = 0;
            string pattern = "\"" + Regex.Escape(key) + "\"\\s*:\\s*(-?\\d+)(?:\\.\\d+)?";
            Match m = Regex.Match(json, pattern, RegexOptions.CultureInvariant);
            if (!m.Success)
            {
                return false;
            }
            return int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        private static string UnescapeJsonString(string input)
        {
            if (string.IsNullOrEmpty(input) || input.IndexOf('\\') < 0)
            {
                return input;
            }

            StringBuilder sb = new StringBuilder(input.Length);
            for (int i = 0; i < input.Length; i++)
            {
                char c = input[i];
                if (c == '\\' && i + 1 < input.Length)
                {
                    char next = input[++i];
                    switch (next)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (i + 4 < input.Length)
                            {
                                string hex = input.Substring(i + 1, 4);
                                int code;
                                if (int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                                {
                                    sb.Append((char)code);
                                    i += 4;
                                }
                            }
                            break;
                        default:
                            sb.Append(next);
                            break;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        private sealed class HttpRequestInfo
        {
            public string Method;
            public string Path;
            public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        private sealed class WebSocketSession
        {
            private readonly TcpClient _tcpClient;
            private readonly Stream _stream;
            private readonly object _writeLock = new object();
            private volatile bool _closed;

            public string ClientIp { get; private set; }
            public string DeviceName { get; set; }
            public int LatencyMs { get; set; }
            public bool ClientMuted { get; set; }
            public bool ClientArmed { get; set; }
            public bool RemotePttActive { get; set; }

            public Stream Stream
            {
                get { return _stream; }
            }

            public bool IsClosed
            {
                get { return _closed; }
            }

            public WebSocketSession(TcpClient tcpClient, Stream stream, string clientIp)
            {
                _tcpClient = tcpClient;
                _stream = stream;
                ClientIp = clientIp ?? string.Empty;
                DeviceName = "Android 裝置";
                LatencyMs = 0;
                ClientMuted = false;
                ClientArmed = false;
                RemotePttActive = false;
            }

            public ClientStatusInfo CreateSnapshot(bool connected)
            {
                ClientStatusInfo info = new ClientStatusInfo();
                info.IsConnected = connected;
                info.ClientIp = ClientIp;
                info.DeviceName = DeviceName ?? string.Empty;
                info.LatencyMs = LatencyMs;
                info.ClientMuted = ClientMuted;
                info.ClientArmed = ClientArmed;
                info.RemotePttActive = RemotePttActive;
                return info;
            }

            public bool TrySendText(string text)
            {
                byte[] payload = Encoding.UTF8.GetBytes(text ?? string.Empty);
                return TrySendFrame(0x1, payload);
            }

            public bool TrySendClose(ushort statusCode)
            {
                byte[] payload = new byte[2];
                payload[0] = (byte)((statusCode >> 8) & 0xFF);
                payload[1] = (byte)(statusCode & 0xFF);
                return TrySendFrame(0x8, payload);
            }

            public bool TrySendFrame(byte opcode, byte[] payload)
            {
                if (_closed)
                {
                    return false;
                }

                byte[] data = payload ?? new byte[0];
                int len = data.Length;

                int headerLen;
                if (len < 126)
                {
                    headerLen = 2;
                }
                else if (len <= 65535)
                {
                    headerLen = 4;
                }
                else
                {
                    headerLen = 10;
                }

                byte[] frame = new byte[headerLen + len];
                frame[0] = (byte)(0x80 | (opcode & 0x0F));

                if (len < 126)
                {
                    frame[1] = (byte)len;
                }
                else if (len <= 65535)
                {
                    frame[1] = 126;
                    frame[2] = (byte)((len >> 8) & 0xFF);
                    frame[3] = (byte)(len & 0xFF);
                }
                else
                {
                    frame[1] = 127;
                    ulong ulen = (ulong)len;
                    for (int i = 0; i < 8; i++)
                    {
                        frame[2 + i] = (byte)((ulen >> (56 - i * 8)) & 0xFF);
                    }
                }

                if (len > 0)
                {
                    Buffer.BlockCopy(data, 0, frame, headerLen, len);
                }

                lock (_writeLock)
                {
                    if (_closed)
                    {
                        return false;
                    }

                    try
                    {
                        _stream.Write(frame, 0, frame.Length);
                        _stream.Flush();
                        return true;
                    }
                    catch
                    {
                        return false;
                    }
                }
            }

            public void CloseQuietly()
            {
                if (_closed)
                {
                    return;
                }
                _closed = true;

                try { _stream.Dispose(); } catch { }
                try { _tcpClient.Close(); } catch { }
            }
        }
    }
}

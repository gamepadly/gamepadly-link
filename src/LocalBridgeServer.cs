using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace GamepadlyLink
{
    internal delegate OriginConsentDecision OriginConsentPromptDelegate(
        string normalizedOrigin,
        OriginClass kind,
        Func<bool> isClientDisconnected
    );

    internal sealed class LocalBridgeServer : IDisposable
    {
        private const string WS_GUID = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
        private const int MAX_CONCURRENT_CLIENTS = 16;
        private const int MAX_WS_PAYLOAD_BYTES = 1024 * 1024; // 1 MB safety cap (512-frame batch is 8 KB)

        private readonly int _port;
        private readonly SecurityPolicy _security;
        private readonly Func<bool> _syncSystemVolumeGetter;
        private readonly OriginConsentPromptDelegate _onRequestOriginConsent;
        private readonly Action _onAuthorizationStateChanged;
        private TcpListener _listener;
        private volatile bool _running;
        private int _activeClients;
        private readonly object _streamLock = new object();
        private ActiveWasapiStream _activeStream;
        private string _activeStreamOrigin;
        private TcpClient _activeStreamClient;

        public LocalBridgeServer(
            int port,
            Func<bool> syncSystemVolumeGetter = null,
            IEnumerable<string> initialRememberedOrigins = null,
            Action<List<string>> onRememberedOriginsChanged = null,
            OriginConsentPromptDelegate onRequestOriginConsent = null,
            Action onAuthorizationStateChanged = null)
        {
            _port = port;
            _syncSystemVolumeGetter = syncSystemVolumeGetter;
            _onRequestOriginConsent = onRequestOriginConsent;
            _onAuthorizationStateChanged = onAuthorizationStateChanged;
            _security = new SecurityPolicy(
                port,
                initialRememberedOrigins,
                onRememberedOriginsChanged,
                DisconnectOriginStreams
            );
        }

        private bool IsSyncSystemVolumeEnabled()
        {
            return _syncSystemVolumeGetter == null || _syncSystemVolumeGetter();
        }

        public bool HasActiveStream
        {
            get
            {
                lock (_streamLock) { return _activeStream != null; }
            }
        }

        public string ActiveStreamOrigin
        {
            get
            {
                lock (_streamLock) { return _activeStreamOrigin ?? ""; }
            }
        }

        public List<AuthorizedOriginEntry> GetAuthorizedThirdPartyOrigins()
        {
            return _security.GetAuthorizedThirdPartyOrigins();
        }

        public int GetAuthorizedThirdPartyCount()
        {
            return _security.GetAuthorizedThirdPartyCount();
        }

        public bool RevokeOrigin(string normalizedOrigin)
        {
            bool changed = _security.RevokeOrigin(normalizedOrigin);
            if (changed && _onAuthorizationStateChanged != null)
            {
                try { _onAuthorizationStateChanged(); } catch { }
            }
            return changed;
        }

        public int RevokeAllThirdPartyOrigins()
        {
            int count = _security.RevokeAllThirdPartyOrigins();
            if (count > 0 && _onAuthorizationStateChanged != null)
            {
                try { _onAuthorizationStateChanged(); } catch { }
            }
            return count;
        }

        private void DisconnectOriginStreams(string revokedOrigin)
        {
            ActiveWasapiStream toDispose = null;
            TcpClient clientToClose = null;
            lock (_streamLock)
            {
                if (_activeStream != null &&
                    string.Equals(_activeStreamOrigin, revokedOrigin, StringComparison.Ordinal))
                {
                    toDispose = _activeStream;
                    clientToClose = _activeStreamClient;
                    _activeStream = null;
                    _activeStreamOrigin = null;
                    _activeStreamClient = null;
                }
            }
            if (toDispose != null)
            {
                try { toDispose.Dispose(); } catch { }
            }
            if (clientToClose != null)
            {
                try { clientToClose.Close(); } catch { }
            }
        }

        public void Start()
        {
            _running = true;
            _listener = new TcpListener(IPAddress.Loopback, _port);
            _listener.Start();

            var acceptThread = new Thread(() =>
            {
                while (_running)
                {
                    try
                    {
                        TcpClient client = _listener.AcceptTcpClient();
                        if (Interlocked.Increment(ref _activeClients) > MAX_CONCURRENT_CLIENTS)
                        {
                            Interlocked.Decrement(ref _activeClients);
                            try { client.Close(); } catch { }
                            continue;
                        }
                        client.NoDelay = true;
                        ThreadPool.QueueUserWorkItem(_ => HandleClient(client));
                    }
                    catch
                    {
                        if (!_running) break;
                    }
                }
            });
            acceptThread.IsBackground = true;
            acceptThread.Start();
        }

        private static bool IsClientDisconnected(TcpClient client)
        {
            try
            {
                if (client == null || client.Client == null || !client.Connected) return true;
                return client.Client.Poll(0, SelectMode.SelectRead) && client.Client.Available == 0;
            }
            catch
            {
                return true;
            }
        }

        private static string BuildCorsHeaders(string allowedOrigin)
        {
            if (string.IsNullOrEmpty(allowedOrigin)) return "Vary: Origin\r\n";
            return
                "Access-Control-Allow-Origin: " + allowedOrigin + "\r\n" +
                "Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n" +
                "Access-Control-Allow-Headers: Content-Type, X-Gamepadly-Client, X-Gamepadly-Token\r\n" +
                "Access-Control-Allow-Private-Network: true\r\n" +
                "Vary: Origin\r\n";
        }

        private static void WriteHttp(NetworkStream ns, string status, string contentType, string body, string allowedOrigin)
        {
            byte[] bodyBytes = Encoding.UTF8.GetBytes(body ?? "");
            string headers =
                "HTTP/1.1 " + status + "\r\n" +
                BuildCorsHeaders(allowedOrigin) +
                "Content-Type: " + contentType + "\r\n" +
                "Content-Length: " + bodyBytes.Length + "\r\n" +
                "Cache-Control: no-store\r\n" +
                "X-Content-Type-Options: nosniff\r\n" +
                "Connection: close\r\n\r\n";
            byte[] hBytes = Encoding.ASCII.GetBytes(headers);
            ns.Write(hBytes, 0, hBytes.Length);
            if (bodyBytes.Length > 0) ns.Write(bodyBytes, 0, bodyBytes.Length);
            ns.Flush();
        }

        private static byte[] EncodeWsFrame(byte opcode, byte[] payload)
        {
            int len = payload.Length;
            byte[] header;
            if (len < 126)
            {
                header = new byte[] { (byte)(0x80 | opcode), (byte)len };
            }
            else if (len < 65536)
            {
                header = new byte[] { (byte)(0x80 | opcode), 126, (byte)((len >> 8) & 0xff), (byte)(len & 0xff) };
            }
            else
            {
                header = new byte[10];
                header[0] = (byte)(0x80 | opcode);
                header[1] = 127;
                long l = len;
                for (int i = 0; i < 8; i++) header[9 - i] = (byte)((l >> (i * 8)) & 0xff);
            }
            byte[] frame = new byte[header.Length + len];
            Buffer.BlockCopy(header, 0, frame, 0, header.Length);
            Buffer.BlockCopy(payload, 0, frame, header.Length, len);
            return frame;
        }

        private static bool ReadExact(Stream s, byte[] buf, int offset, int count)
        {
            int got = 0;
            while (got < count)
            {
                int n = s.Read(buf, offset + got, count - got);
                if (n <= 0) return false;
                got += n;
            }
            return true;
        }

        private static Dictionary<string, string> ParseQuery(string query)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(query)) return dict;
            foreach (string part in query.Split('&'))
            {
                if (string.IsNullOrEmpty(part)) continue;
                int eq = part.IndexOf('=');
                if (eq > 0)
                {
                    string k = Uri.UnescapeDataString(part.Substring(0, eq));
                    string v = Uri.UnescapeDataString(part.Substring(eq + 1));
                    dict[k] = v;
                }
            }
            return dict;
        }

        private void HandleClient(TcpClient client)
        {
            try
            {
                using (client)
                using (NetworkStream ns = client.GetStream())
                {
                    ns.ReadTimeout = 5000;
                    ns.WriteTimeout = 5000;

                    var headerBuf = new MemoryStream();
                    byte[] one = new byte[1];
                    int state = 0;
                    while (headerBuf.Length < 16384)
                    {
                        int n = ns.Read(one, 0, 1);
                        if (n <= 0) return;
                        headerBuf.WriteByte(one[0]);
                        byte b = one[0];
                        if ((state == 0 && b == 13) || (state == 1 && b == 10) || (state == 2 && b == 13) || (state == 3 && b == 10))
                            state++;
                        else
                            state = (b == 13) ? 1 : 0;
                        if (state == 4) break;
                    }
                    if (state != 4)
                    {
                        WriteHttp(ns, "431 Request Header Fields Too Large", "application/json", "{\"ok\":false,\"code\":\"header_too_large\",\"error\":\"Header too large\"}", "");
                        return;
                    }

                    string headerText = Encoding.ASCII.GetString(headerBuf.ToArray());
                    string[] lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
                    if (lines.Length == 0) return;

                    string[] reqParts = lines[0].Split(' ');
                    if (reqParts.Length < 2) return;
                    string method = reqParts[0].ToUpperInvariant();
                    string rawPath = reqParts[1];

                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 1; i < lines.Length; i++)
                    {
                        int colon = lines[i].IndexOf(':');
                        if (colon > 0)
                            headers[lines[i].Substring(0, colon).Trim()] = lines[i].Substring(colon + 1).Trim();
                    }

                    // 1. Strict Host header validation (blocks DNS rebinding)
                    string host = headers.ContainsKey("Host") ? headers["Host"] : "";
                    if (!_security.IsHostAllowed(host))
                    {
                        WriteHttp(ns, "403 Forbidden", "application/json", "{\"ok\":false,\"code\":\"host_not_allowed\",\"error\":\"Host not allowed\"}", "");
                        return;
                    }

                    // 2. Strict non-empty Origin validation (blocks null-origin, non-loopback plain HTTP, and malformed origins)
                    string rawOrigin = headers.ContainsKey("Origin") ? headers["Origin"] : "";
                    string normalizedOrigin;
                    OriginClass originClass;
                    if (!_security.TryNormalizeOrigin(rawOrigin, out normalizedOrigin, out originClass))
                    {
                        WriteHttp(ns, "403 Forbidden", "application/json", "{\"ok\":false,\"code\":\"origin_not_allowed\",\"error\":\"Origin not allowed\"}", "");
                        return;
                    }
                    string corsOrigin = rawOrigin.Trim();

                    // 3. CORS / Chrome LNA preflight
                    if (method == "OPTIONS")
                    {
                        WriteHttp(ns, "204 No Content", "text/plain", "", corsOrigin);
                        return;
                    }

                    string pathOnly = rawPath;
                    string query = "";
                    int qIdx = rawPath.IndexOf('?');
                    if (qIdx >= 0)
                    {
                        pathOnly = rawPath.Substring(0, qIdx);
                        query = rawPath.Substring(qIdx + 1);
                    }

                    OriginGrantKind grant = _security.GetOriginGrant(normalizedOrigin, originClass);

                    // 4. WebSocket Upgrade for /ws/haptics (requires authorized Origin + Origin-bound session token)
                    if (pathOnly == "/ws/haptics" && headers.ContainsKey("Sec-WebSocket-Key"))
                    {
                        if (grant == OriginGrantKind.None)
                        {
                            WriteHttp(ns, "403 Forbidden", "application/json", "{\"ok\":false,\"code\":\"origin_not_allowed\",\"error\":\"Origin is not authorized.\"}", corsOrigin);
                            return;
                        }
                        var qp = ParseQuery(query);
                        string token = qp.ContainsKey("token") ? qp["token"] : "";
                        if (!_security.ValidateSessionToken(token, normalizedOrigin, originClass))
                        {
                            WriteHttp(ns, "401 Unauthorized", "application/json", "{\"ok\":false,\"code\":\"invalid_token\",\"error\":\"Valid session token required\"}", corsOrigin);
                            return;
                        }
                        string device = qp.ContainsKey("device") ? qp["device"] : "";
                        HandleWebSocket(client, ns, headers["Sec-WebSocket-Key"], device, normalizedOrigin);
                        return;
                    }

                    // 5. Minimal health endpoint (exposes only version/protocol metadata before Origin authorization)
                    if (pathOnly == "/api/health" && method == "GET")
                    {
                        string body;
                        if (grant != OriginGrantKind.None)
                        {
                            body =
                                "{\"ok\":true,\"version\":\"" + SecurityPolicy.AppVersion +
                                "\",\"protocolVersion\":" + SecurityPolicy.ProtocolVersion +
                                ",\"platform\":\"win32\",\"name\":\"Gamepadly Link\",\"originAuthorized\":true,\"syncSystemVolume\":" +
                                (IsSyncSystemVolumeEnabled() ? "true" : "false") + "}";
                        }
                        else
                        {
                            body =
                                "{\"ok\":true,\"version\":\"" + SecurityPolicy.AppVersion +
                                "\",\"protocolVersion\":" + SecurityPolicy.ProtocolVersion +
                                ",\"platform\":\"win32\",\"name\":\"Gamepadly Link\",\"originAuthorized\":false}";
                        }
                        WriteHttp(ns, "200 OK", "application/json; charset=utf-8", body, corsOrigin);
                        return;
                    }

                    // 6. Session acquisition & v1.1 tray consent handshake
                    if (pathOnly == "/api/session" && method == "POST")
                    {
                        string clientHdr = headers.ContainsKey("X-Gamepadly-Client") ? headers["X-Gamepadly-Client"].Trim().ToLowerInvariant() : "";
                        if (clientHdr != "web")
                        {
                            WriteHttp(ns, "403 Forbidden", "application/json", "{\"ok\":false,\"code\":\"missing_client_header\",\"error\":\"Missing client header\"}", corsOrigin);
                            return;
                        }

                        if (grant == OriginGrantKind.None)
                        {
                            int retryAfter;
                            if (_security.IsOriginInCooldown(normalizedOrigin, out retryAfter))
                            {
                                WriteHttp(
                                    ns,
                                    "403 Forbidden",
                                    "application/json; charset=utf-8",
                                    "{\"ok\":false,\"code\":\"user_denied\",\"error\":\"Access was recently denied for this origin.\",\"retryAfterSec\":" + retryAfter + "}",
                                    corsOrigin
                                );
                                return;
                            }

                            if (_onRequestOriginConsent == null)
                            {
                                WriteHttp(
                                    ns,
                                    "403 Forbidden",
                                    "application/json; charset=utf-8",
                                    "{\"ok\":false,\"code\":\"origin_not_allowed\",\"error\":\"Origin authorization requires the interactive tray UI.\"}",
                                    corsOrigin
                                );
                                return;
                            }

                            if (!_security.TryBeginConsentPrompt(normalizedOrigin))
                            {
                                WriteHttp(
                                    ns,
                                    "409 Conflict",
                                    "application/json; charset=utf-8",
                                    "{\"ok\":false,\"code\":\"consent_busy\",\"error\":\"Another site authorization prompt is currently open.\"}",
                                    corsOrigin
                                );
                                return;
                            }

                            OriginConsentDecision decision = OriginConsentDecision.TimedOutOrDismissed;
                            try
                            {
                                decision = _onRequestOriginConsent(normalizedOrigin, originClass, () => IsClientDisconnected(client));
                            }
                            finally
                            {
                                _security.EndConsentPrompt(normalizedOrigin);
                            }

                            if (decision == OriginConsentDecision.ClientDisconnected)
                            {
                                return;
                            }

                            int cooldownSec;
                            grant = _security.RecordConsentDecision(normalizedOrigin, decision, out cooldownSec);

                            if (grant == OriginGrantKind.None)
                            {
                                string errCode = (decision == OriginConsentDecision.Denied) ? "user_denied" : "consent_timeout";
                                string errMsg = (decision == OriginConsentDecision.Denied)
                                    ? "User denied access for this origin."
                                    : "Origin authorization prompt timed out or was dismissed.";
                                WriteHttp(
                                    ns,
                                    "403 Forbidden",
                                    "application/json; charset=utf-8",
                                    "{\"ok\":false,\"code\":\"" + errCode + "\",\"error\":\"" + errMsg + "\",\"retryAfterSec\":" + cooldownSec + "}",
                                    corsOrigin
                                );
                                return;
                            }

                            if (_onAuthorizationStateChanged != null)
                            {
                                try { _onAuthorizationStateChanged(); } catch { }
                            }
                        }

                        string token = _security.IssueSessionToken(normalizedOrigin);
                        string grantLabel = (grant == OriginGrantKind.Official)
                            ? "official"
                            : (grant == OriginGrantKind.Remembered ? "remembered" : "once");

                        WriteHttp(
                            ns,
                            "200 OK",
                            "application/json; charset=utf-8",
                            "{\"ok\":true,\"token\":\"" + token + "\",\"protocolVersion\":" + SecurityPolicy.ProtocolVersion + ",\"version\":\"" + SecurityPolicy.AppVersion + "\",\"grant\":\"" + grantLabel + "\"}",
                            corsOrigin
                        );
                        return;
                    }

                    // 7. Device enumeration (minimal exposure: blocked until Origin is authorized)
                    if (pathOnly == "/api/devices" && method == "GET")
                    {
                        if (grant == OriginGrantKind.None)
                        {
                            WriteHttp(
                                ns,
                                "403 Forbidden",
                                "application/json; charset=utf-8",
                                "{\"ok\":false,\"code\":\"origin_not_allowed\",\"error\":\"Origin is not authorized. Request a session first.\"}",
                                corsOrigin
                            );
                            return;
                        }

                        // If caller sends X-Gamepadly-Token (protocol/v1.1 clients), enforce Origin-bound validation
                        if (headers.ContainsKey("X-Gamepadly-Token"))
                        {
                            string token = headers["X-Gamepadly-Token"];
                            if (!_security.ValidateSessionToken(token, normalizedOrigin, originClass))
                            {
                                WriteHttp(ns, "401 Unauthorized", "application/json", "{\"ok\":false,\"code\":\"invalid_token\",\"error\":\"Valid session token required\"}", corsOrigin);
                                return;
                            }
                        }

                        var devs = WasapiHelper.EnumerateDevices();
                        WriteHttp(ns, "200 OK", "application/json; charset=utf-8", WasapiHelper.EndpointsToJson(devs), corsOrigin);
                        return;
                    }

                    // 8. Windows Sound Panel launch (restricted strictly to official origins + valid token + rate limit)
                    if (pathOnly == "/api/open-sound-panel" && method == "POST")
                    {
                        if (originClass != OriginClass.Official)
                        {
                            WriteHttp(
                                ns,
                                "403 Forbidden",
                                "application/json; charset=utf-8",
                                "{\"ok\":false,\"code\":\"origin_not_allowed\",\"error\":\"Opening Windows Sound Panel is restricted to official origins.\"}",
                                corsOrigin
                            );
                            return;
                        }
                        string token = headers.ContainsKey("X-Gamepadly-Token") ? headers["X-Gamepadly-Token"] : "";
                        if (!_security.ValidateSessionToken(token, normalizedOrigin, originClass))
                        {
                            WriteHttp(ns, "401 Unauthorized", "application/json", "{\"ok\":false,\"code\":\"invalid_token\",\"error\":\"Valid session token required\"}", corsOrigin);
                            return;
                        }
                        if (!_security.TryAcquireSoundPanelRateLimit())
                        {
                            WriteHttp(ns, "429 Too Many Requests", "application/json", "{\"ok\":false,\"code\":\"rate_limited\",\"error\":\"Please wait a few seconds before opening again\"}", corsOrigin);
                            return;
                        }
                        try { Process.Start("control.exe", "mmsys.cpl,,0"); } catch { }
                        WriteHttp(ns, "200 OK", "application/json", "{\"ok\":true}", corsOrigin);
                        return;
                    }

                    WriteHttp(ns, "404 Not Found", "application/json", "{\"ok\":false,\"code\":\"not_found\",\"error\":\"Not Found\"}", corsOrigin);
                }
            }
            catch
            {
                // Ignore client disconnects and timeouts
            }
            finally
            {
                Interlocked.Decrement(ref _activeClients);
            }
        }

        private void HandleWebSocket(TcpClient client, NetworkStream ns, string wsKey, string requestedDevice, string normalizedOrigin)
        {
            // Keep long-lived audio stream open while AudioWorklet stays silent between haptics
            ns.ReadTimeout = Timeout.Infinite;
            ns.WriteTimeout = 5000;

            string accept;
            using (var sha = SHA1.Create())
            {
                byte[] sha1 = sha.ComputeHash(Encoding.ASCII.GetBytes(wsKey + WS_GUID));
                accept = Convert.ToBase64String(sha1);
            }

            string resp =
                "HTTP/1.1 101 Switching Protocols\r\n" +
                "Upgrade: websocket\r\n" +
                "Connection: Upgrade\r\n" +
                "Sec-WebSocket-Accept: " + accept + "\r\n\r\n";
            byte[] respBytes = Encoding.ASCII.GetBytes(resp);
            ns.Write(respBytes, 0, respBytes.Length);
            ns.Flush();

            ActiveWasapiStream localStream = null;
            try
            {
                var target = WasapiHelper.SelectEndpoint(requestedDevice);
                if (target == null)
                {
                    byte[] err = EncodeWsFrame(0x01, Encoding.UTF8.GetBytes("{\"type\":\"error\",\"code\":\"dualsense_audio_not_found\",\"message\":\"DualSense USB audio endpoint not found.\"}"));
                    ns.Write(err, 0, err.Length);
                    return;
                }

                ActiveWasapiStream previousStream = null;
                TcpClient previousClient = null;
                lock (_streamLock)
                {
                    previousStream = _activeStream;
                    previousClient = _activeStreamClient;
                    localStream = new ActiveWasapiStream(target, _syncSystemVolumeGetter);
                    _activeStream = localStream;
                    _activeStreamOrigin = normalizedOrigin;
                    _activeStreamClient = client;
                }
                if (previousStream != null) { try { previousStream.Dispose(); } catch { } }
                if (previousClient != null && previousClient != client) { try { previousClient.Close(); } catch { } }

                string readyJson = string.Format(
                    "{{\"type\":\"ready\",\"id\":\"{0}\",\"name\":\"{1}\",\"channels\":{2},\"sampleRate\":{3},\"bufferFrames\":{4},\"eventDriven\":{5},\"syncSystemVolume\":{6}}}",
                    JsonUtil.Escape(target.Id),
                    JsonUtil.Escape(target.Name),
                    localStream.Channels,
                    localStream.SampleRate,
                    localStream.BufferFrames,
                    localStream.EventDriven ? "true" : "false",
                    localStream.SyncSystemVolumeEnabled ? "true" : "false"
                );
                byte[] readyFrame = EncodeWsFrame(0x01, Encoding.UTF8.GetBytes(readyJson));
                ns.Write(readyFrame, 0, readyFrame.Length);
                ns.Flush();

                byte[] hdr = new byte[2];
                byte[] extLen = new byte[8];
                byte[] maskKey = new byte[4];

                while (_running)
                {
                    if (!ReadExact(ns, hdr, 0, 2)) break;
                    byte opcode = (byte)(hdr[0] & 0x0f);
                    bool masked = (hdr[1] & 0x80) != 0;
                    long payloadLen = hdr[1] & 0x7f;

                    if (payloadLen == 126)
                    {
                        if (!ReadExact(ns, extLen, 0, 2)) break;
                        payloadLen = (extLen[0] << 8) | extLen[1];
                    }
                    else if (payloadLen == 127)
                    {
                        if (!ReadExact(ns, extLen, 0, 8)) break;
                        payloadLen = 0;
                        for (int i = 0; i < 8; i++) payloadLen = (payloadLen << 8) | extLen[i];
                    }

                    if (payloadLen < 0 || payloadLen > MAX_WS_PAYLOAD_BYTES) break;
                    if (masked && !ReadExact(ns, maskKey, 0, 4)) break;

                    byte[] payload = new byte[payloadLen];
                    if (payloadLen > 0 && !ReadExact(ns, payload, 0, (int)payloadLen)) break;

                    if (masked)
                    {
                        for (int i = 0; i < payload.Length; i++) payload[i] ^= maskKey[i & 3];
                    }

                    if (opcode == 0x02) // Binary 4ch Float32 PCM
                    {
                        localStream.PushInterleavedBytes(payload, 0, payload.Length);
                    }
                    else if (opcode == 0x09) // Ping -> Pong
                    {
                        byte[] pong = EncodeWsFrame(0x0a, payload);
                        ns.Write(pong, 0, pong.Length);
                    }
                    else if (opcode == 0x08) // Close
                    {
                        byte[] closeF = EncodeWsFrame(0x08, new byte[0]);
                        try { ns.Write(closeF, 0, closeF.Length); } catch { }
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                try
                {
                    byte[] err = EncodeWsFrame(0x01, Encoding.UTF8.GetBytes("{\"type\":\"error\",\"message\":\"" + JsonUtil.Escape(ex.Message) + "\"}"));
                    ns.Write(err, 0, err.Length);
                }
                catch { }
            }
            finally
            {
                lock (_streamLock)
                {
                    if (_activeStream == localStream && localStream != null)
                    {
                        _activeStream.Dispose();
                        _activeStream = null;
                        _activeStreamOrigin = null;
                        _activeStreamClient = null;
                    }
                }
            }
        }

        public void Dispose()
        {
            _running = false;
            try { if (_listener != null) _listener.Stop(); } catch { }
            ActiveWasapiStream toDispose = null;
            TcpClient clientToClose = null;
            lock (_streamLock)
            {
                toDispose = _activeStream;
                clientToClose = _activeStreamClient;
                _activeStream = null;
                _activeStreamOrigin = null;
                _activeStreamClient = null;
            }
            if (toDispose != null) { try { toDispose.Dispose(); } catch { } }
            if (clientToClose != null) { try { clientToClose.Close(); } catch { } }
        }
    }
}

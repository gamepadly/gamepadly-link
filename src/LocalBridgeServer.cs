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
    internal sealed class LocalBridgeServer : IDisposable
    {
        private const string WS_GUID = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
        private const int MAX_CONCURRENT_CLIENTS = 16;
        private const int MAX_WS_PAYLOAD_BYTES = 1024 * 1024; // 1 MB safety cap (512-frame batch is 8 KB)

        private readonly int _port;
        private readonly SecurityPolicy _security;
        private readonly Func<bool> _syncSystemVolumeGetter;
        private TcpListener _listener;
        private volatile bool _running;
        private int _activeClients;
        private readonly object _streamLock = new object();
        private ActiveWasapiStream _activeStream;

        public LocalBridgeServer(int port, Func<bool> syncSystemVolumeGetter = null)
        {
            _port = port;
            _security = new SecurityPolicy(port);
            _syncSystemVolumeGetter = syncSystemVolumeGetter;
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
                        WriteHttp(ns, "431 Request Header Fields Too Large", "application/json", "{\"error\":\"Header too large\"}", "");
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
                        WriteHttp(ns, "403 Forbidden", "application/json", "{\"error\":\"Host not allowed\"}", "");
                        return;
                    }

                    // 2. Strict non-empty Origin whitelist (blocks unauthorized sites & empty-origin probes)
                    string origin = headers.ContainsKey("Origin") ? headers["Origin"] : "";
                    if (!_security.IsOriginAllowed(origin))
                    {
                        WriteHttp(ns, "403 Forbidden", "application/json", "{\"error\":\"Origin not allowed\"}", "");
                        return;
                    }

                    // 3. CORS / Chrome LNA preflight
                    if (method == "OPTIONS")
                    {
                        WriteHttp(ns, "204 No Content", "text/plain", "", origin);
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

                    // 4. WebSocket Upgrade for /ws/haptics (requires valid session token)
                    if (pathOnly == "/ws/haptics" && headers.ContainsKey("Sec-WebSocket-Key"))
                    {
                        var qp = ParseQuery(query);
                        string token = qp.ContainsKey("token") ? qp["token"] : "";
                        if (!_security.ValidateSessionToken(token))
                        {
                            WriteHttp(ns, "401 Unauthorized", "application/json", "{\"error\":\"Valid session token required\"}", origin);
                            return;
                        }
                        string device = qp.ContainsKey("device") ? qp["device"] : "";
                        HandleWebSocket(ns, headers["Sec-WebSocket-Key"], device);
                        return;
                    }

                    if (pathOnly == "/api/health" && method == "GET")
                    {
                        WriteHttp(
                            ns,
                            "200 OK",
                            "application/json; charset=utf-8",
                            "{\"ok\":true,\"version\":\"" + SecurityPolicy.AppVersion + "\",\"protocolVersion\":" + SecurityPolicy.ProtocolVersion + ",\"platform\":\"win32\",\"name\":\"Gamepadly Link\",\"syncSystemVolume\":" + (IsSyncSystemVolumeEnabled() ? "true" : "false") + "}",
                            origin
                        );
                        return;
                    }

                    if (pathOnly == "/api/session" && method == "POST")
                    {
                        string clientHdr = headers.ContainsKey("X-Gamepadly-Client") ? headers["X-Gamepadly-Client"].Trim().ToLowerInvariant() : "";
                        if (clientHdr != "web")
                        {
                            WriteHttp(ns, "403 Forbidden", "application/json", "{\"error\":\"Missing client header\"}", origin);
                            return;
                        }
                        string token = _security.IssueSessionToken();
                        WriteHttp(
                            ns,
                            "200 OK",
                            "application/json; charset=utf-8",
                            "{\"ok\":true,\"token\":\"" + token + "\",\"protocolVersion\":" + SecurityPolicy.ProtocolVersion + ",\"version\":\"" + SecurityPolicy.AppVersion + "\"}",
                            origin
                        );
                        return;
                    }

                    if (pathOnly == "/api/devices" && method == "GET")
                    {
                        var devs = WasapiHelper.EnumerateDevices();
                        WriteHttp(ns, "200 OK", "application/json; charset=utf-8", WasapiHelper.EndpointsToJson(devs), origin);
                        return;
                    }

                    if (pathOnly == "/api/open-sound-panel" && method == "POST")
                    {
                        string token = headers.ContainsKey("X-Gamepadly-Token") ? headers["X-Gamepadly-Token"] : "";
                        if (!_security.ValidateSessionToken(token))
                        {
                            WriteHttp(ns, "401 Unauthorized", "application/json", "{\"error\":\"Valid session token required\"}", origin);
                            return;
                        }
                        if (!_security.TryAcquireSoundPanelRateLimit())
                        {
                            WriteHttp(ns, "429 Too Many Requests", "application/json", "{\"error\":\"Please wait a few seconds before opening again\"}", origin);
                            return;
                        }
                        try { Process.Start("control.exe", "mmsys.cpl,,0"); } catch { }
                        WriteHttp(ns, "200 OK", "application/json", "{\"ok\":true}", origin);
                        return;
                    }

                    WriteHttp(ns, "404 Not Found", "application/json", "{\"error\":\"Not Found\"}", origin);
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

        private void HandleWebSocket(NetworkStream ns, string wsKey, string requestedDevice)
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
                    byte[] err = EncodeWsFrame(0x01, Encoding.UTF8.GetBytes("{\"type\":\"error\",\"message\":\"DualSense USB audio endpoint not found.\"}"));
                    ns.Write(err, 0, err.Length);
                    return;
                }

                lock (_streamLock)
                {
                    if (_activeStream != null) { _activeStream.Dispose(); _activeStream = null; }
                    localStream = new ActiveWasapiStream(target, _syncSystemVolumeGetter);
                    _activeStream = localStream;
                }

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
                    }
                }
            }
        }

        public void Dispose()
        {
            _running = false;
            try { if (_listener != null) _listener.Stop(); } catch { }
            lock (_streamLock)
            {
                if (_activeStream != null) { _activeStream.Dispose(); _activeStream = null; }
            }
        }
    }
}

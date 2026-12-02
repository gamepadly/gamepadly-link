using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace GamepadlyLink
{
    internal static class JsonUtil
    {
        public static string Escape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length + 8);
            foreach (char ch in s)
            {
                if (ch == '\\') sb.Append("\\\\");
                else if (ch == '"') sb.Append("\\\"");
                else if (ch == '\n') sb.Append("\\n");
                else if (ch == '\r') sb.Append("\\r");
                else if (ch == '\t') sb.Append("\\t");
                else if (ch < 0x20) sb.AppendFormat("\\u{0:x4}", (int)ch);
                else sb.Append(ch);
            }
            return sb.ToString();
        }
    }

    /// <summary>
    /// Enforces strict loopback Host validation, build-time separated non-empty Origin whitelist,
    /// short-lived cryptographic session tokens, and sound-panel launch rate limiting.
    /// </summary>
    internal sealed class SecurityPolicy
    {
        public const string ProtocolVersion = "1";
        public const string AppVersion = "0.3.2";

        private readonly int _port;
        private readonly object _tokenLock = new object();
        private readonly Dictionary<string, DateTime> _tokens = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private DateTime _lastSoundPanelLaunchUtc = DateTime.MinValue;
        private readonly object _rateLock = new object();

        public SecurityPolicy(int port)
        {
            _port = port;
        }

        public bool IsHostAllowed(string hostHeader)
        {
            if (string.IsNullOrWhiteSpace(hostHeader)) return false;
            string h = hostHeader.Trim().ToLowerInvariant();
            string expectedIp = "127.0.0.1:" + _port;
            string expectedLocal = "localhost:" + _port;
            return h == expectedIp || h == expectedLocal;
        }

        public bool IsOriginAllowed(string originHeader)
        {
            // Strictly reject missing/empty Origin (blocks null-origin sandboxes & non-browser CSRF)
            if (string.IsNullOrWhiteSpace(originHeader)) return false;

            string o = originHeader.Trim().ToLowerInvariant();
            if (o == "https://gamepadly.com" || o == "https://www.gamepadly.com")
            {
                return true;
            }

#if DEV_ORIGINS
            if (o == "http://127.0.0.1:5173" || o == "http://localhost:5173" ||
                o == "http://127.0.0.1:4173" || o == "http://localhost:4173")
            {
                return true;
            }
#endif
            return false;
        }

        public string IssueSessionToken()
        {
            byte[] raw = new byte[24];
            using (var rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(raw);
            }

            var sb = new StringBuilder(raw.Length * 2);
            for (int i = 0; i < raw.Length; i++) sb.Append(raw[i].ToString("x2"));
            string token = sb.ToString();
            DateTime expires = DateTime.UtcNow.AddMinutes(30);

            lock (_tokenLock)
            {
                PruneExpiredLocked();
                // Cap active sessions to prevent memory abuse
                if (_tokens.Count >= 16)
                {
                    string oldestKey = null;
                    DateTime oldestExp = DateTime.MaxValue;
                    foreach (var kv in _tokens)
                    {
                        if (kv.Value < oldestExp)
                        {
                            oldestExp = kv.Value;
                            oldestKey = kv.Key;
                        }
                    }
                    if (oldestKey != null) _tokens.Remove(oldestKey);
                }
                _tokens[token] = expires;
            }

            return token;
        }

        public bool ValidateSessionToken(string candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate)) return false;
            string trimmed = candidate.Trim();

            lock (_tokenLock)
            {
                PruneExpiredLocked();
                foreach (var kv in _tokens)
                {
                    if (FixedTimeEquals(kv.Key, trimmed))
                    {
                        // Refresh sliding TTL while actively used
                        _tokens[kv.Key] = DateTime.UtcNow.AddMinutes(30);
                        return true;
                    }
                }
            }
            return false;
        }

        public bool TryAcquireSoundPanelRateLimit()
        {
            lock (_rateLock)
            {
                DateTime now = DateTime.UtcNow;
                if ((now - _lastSoundPanelLaunchUtc).TotalSeconds < 3.0)
                {
                    return false;
                }
                _lastSoundPanelLaunchUtc = now;
                return true;
            }
        }

        private void PruneExpiredLocked()
        {
            DateTime now = DateTime.UtcNow;
            List<string> expired = null;
            foreach (var kv in _tokens)
            {
                if (kv.Value <= now)
                {
                    if (expired == null) expired = new List<string>();
                    expired.Add(kv.Key);
                }
            }
            if (expired != null)
            {
                for (int i = 0; i < expired.Count; i++) _tokens.Remove(expired[i]);
            }
        }

        private static bool FixedTimeEquals(string a, string b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }
    }
}

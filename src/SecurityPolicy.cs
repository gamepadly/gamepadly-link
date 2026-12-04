using System;
using System.Collections.Generic;
using System.Net;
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

    internal enum OriginClass
    {
        Invalid = 0,
        Official = 1,
        ThirdPartyHttps = 2,
        LocalLoopback = 3
    }

    internal enum OriginGrantKind
    {
        None = 0,
        Official = 1,
        Once = 2,
        Remembered = 3
    }

    internal enum OriginConsentDecision
    {
        Denied = 0,
        AllowOnce = 1,
        AllowRemember = 2,
        TimedOutOrDismissed = 3,
        ClientDisconnected = 4
    }

    internal sealed class AuthorizedOriginEntry
    {
        public string Origin;
        public bool IsRemembered;
        public bool IsLocalDev;
    }

    /// <summary>
    /// Enforces strict loopback Host validation, normalized Origin classification,
    /// protocol/v1.1 third-party Origin authorization with cooldown &amp; revocation,
    /// Origin-bound cryptographic session tokens, and sound-panel launch rate limiting.
    /// </summary>
    internal sealed class SecurityPolicy
    {
        public const string ProtocolVersion = "1.1";
        public const string AppVersion = "0.4.0";

        public const int MaxOriginLength = 256;
        public const int MaxRememberedOrigins = 64;
        public const int DenyCooldownSeconds = 60;
        public const int DismissCooldownSeconds = 20;
        public const int RevokeCooldownSeconds = 30;

        private sealed class SessionTokenRecord
        {
            public string Origin;
            public DateTime ExpiresUtc;
        }

        private readonly int _port;
        private readonly object _stateLock = new object();
        private readonly Dictionary<string, SessionTokenRecord> _tokens = new Dictionary<string, SessionTokenRecord>(StringComparer.Ordinal);
        private readonly List<string> _rememberedOrigins = new List<string>();
        private readonly HashSet<string> _rememberedSet = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _sessionAllowedOrigins = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, DateTime> _deniedCooldownUntilUtc = new Dictionary<string, DateTime>(StringComparer.Ordinal);

        private DateTime _lastSoundPanelLaunchUtc = DateTime.MinValue;
        private readonly object _rateLock = new object();

        private readonly object _consentGateLock = new object();
        private string _activeConsentOrigin;

        private readonly Action<List<string>> _onRememberedOriginsChanged;
        private readonly Action<string> _onOriginRevoked;

        public SecurityPolicy(
            int port,
            IEnumerable<string> initialRememberedOrigins = null,
            Action<List<string>> onRememberedOriginsChanged = null,
            Action<string> onOriginRevoked = null)
        {
            _port = port;
            _onRememberedOriginsChanged = onRememberedOriginsChanged;
            _onOriginRevoked = onOriginRevoked;

            if (initialRememberedOrigins != null)
            {
                foreach (string raw in initialRememberedOrigins)
                {
                    string normalized;
                    OriginClass kind;
                    if (TryNormalizeOrigin(raw, _port, out normalized, out kind) &&
                        (kind == OriginClass.ThirdPartyHttps || kind == OriginClass.LocalLoopback))
                    {
                        if (_rememberedOrigins.Count < MaxRememberedOrigins && _rememberedSet.Add(normalized))
                        {
                            _rememberedOrigins.Add(normalized);
                        }
                    }
                }
            }
        }

        public bool IsHostAllowed(string hostHeader)
        {
            if (string.IsNullOrWhiteSpace(hostHeader)) return false;
            string h = hostHeader.Trim().ToLowerInvariant();
            string expectedIp = "127.0.0.1:" + _port;
            string expectedLocal = "localhost:" + _port;
            return h == expectedIp || h == expectedLocal;
        }

        public bool TryNormalizeOrigin(string originHeader, out string normalized, out OriginClass kind)
        {
            return TryNormalizeOrigin(originHeader, _port, out normalized, out kind);
        }

        /// <summary>
        /// Strictly validates and normalizes an RFC 6454 browser Origin header.
        /// Accepts official Gamepadly origins, HTTPS third-party origins, and loopback HTTP dev origins.
        /// Rejects empty/null origins, non-loopback plain HTTP, paths/queries/userinfo, and non-ASCII/control chars.
        /// </summary>
        public static bool TryNormalizeOrigin(string originHeader, int bridgePort, out string normalized, out OriginClass kind)
        {
            normalized = "";
            kind = OriginClass.Invalid;

            if (string.IsNullOrWhiteSpace(originHeader)) return false;
            string trimmed = originHeader.Trim();
            if (trimmed.Length == 0 || trimmed.Length > MaxOriginLength) return false;
            if (trimmed.Equals("null", StringComparison.OrdinalIgnoreCase)) return false;

            for (int i = 0; i < trimmed.Length; i++)
            {
                char ch = trimmed[i];
                if (ch <= 0x20 || ch >= 0x7f) return false;
            }

            int schemeSep = trimmed.IndexOf("://", StringComparison.Ordinal);
            if (schemeSep <= 0) return false;

            // Origin must contain strictly scheme://host[:port] with no path, query, fragment, userinfo, or backslash
            for (int i = schemeSep + 3; i < trimmed.Length; i++)
            {
                char ch = trimmed[i];
                if (ch == '/' || ch == '?' || ch == '#' || ch == '@' || ch == '\\')
                {
                    return false;
                }
            }

            Uri uri;
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out uri)) return false;
            if (!string.IsNullOrEmpty(uri.UserInfo)) return false;
            if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment)) return false;
            if (uri.Port < 1 || uri.Port > 65535) return false;

            string scheme = uri.Scheme.ToLowerInvariant();
            if (scheme != "https" && scheme != "http") return false;

            string canonicalHost;
            if (uri.HostNameType == UriHostNameType.IPv6)
            {
                IPAddress ipv6;
                if (!IPAddress.TryParse(uri.DnsSafeHost, out ipv6)) return false;
                if (IPAddress.IsLoopback(ipv6))
                {
                    canonicalHost = "[::1]";
                }
                else
                {
                    canonicalHost = "[" + ipv6.ToString().ToLowerInvariant() + "]";
                }
            }
            else if (uri.HostNameType == UriHostNameType.IPv4)
            {
                IPAddress ipv4;
                if (!IPAddress.TryParse(uri.DnsSafeHost, out ipv4)) return false;
                canonicalHost = ipv4.ToString();
            }
            else if (uri.HostNameType == UriHostNameType.Dns)
            {
                if (string.IsNullOrEmpty(uri.Host)) return false;
                canonicalHost = uri.Host.ToLowerInvariant();
                if (canonicalHost.StartsWith(".") || canonicalHost.EndsWith(".") || canonicalHost.IndexOf("..", StringComparison.Ordinal) >= 0)
                {
                    return false;
                }
            }
            else
            {
                return false;
            }

            if (scheme == "http")
            {
                bool isLoopback = canonicalHost == "localhost" || canonicalHost == "127.0.0.1" || canonicalHost == "[::1]";
                if (!isLoopback) return false;
                if (uri.Port == bridgePort) return false;
            }

            string canonical = scheme + "://" + canonicalHost + (uri.IsDefaultPort ? "" : (":" + uri.Port));

            if (canonical == "https://gamepadly.com" || canonical == "https://www.gamepadly.com")
            {
                normalized = canonical;
                kind = OriginClass.Official;
                return true;
            }

#if DEV_ORIGINS
            if (canonical == "http://127.0.0.1:5173" || canonical == "http://localhost:5173" ||
                canonical == "http://127.0.0.1:4173" || canonical == "http://localhost:4173")
            {
                normalized = canonical;
                kind = OriginClass.Official;
                return true;
            }
#endif

            normalized = canonical;
            kind = (scheme == "https") ? OriginClass.ThirdPartyHttps : OriginClass.LocalLoopback;
            return true;
        }

        /// <summary>
        /// Returns true if the origin is already authorized (Official, Remembered, or Session-allowed).
        /// </summary>
        public bool IsOriginAllowed(string originHeader)
        {
            string normalized;
            OriginClass kind;
            if (!TryNormalizeOrigin(originHeader, out normalized, out kind)) return false;
            return GetOriginGrant(normalized, kind) != OriginGrantKind.None;
        }

        public OriginGrantKind GetOriginGrant(string normalizedOrigin, OriginClass kind)
        {
            if (kind == OriginClass.Invalid || string.IsNullOrEmpty(normalizedOrigin)) return OriginGrantKind.None;
            if (kind == OriginClass.Official) return OriginGrantKind.Official;

            lock (_stateLock)
            {
                if (_rememberedSet.Contains(normalizedOrigin)) return OriginGrantKind.Remembered;
                if (_sessionAllowedOrigins.Contains(normalizedOrigin)) return OriginGrantKind.Once;
                return OriginGrantKind.None;
            }
        }

        public bool IsOriginInCooldown(string normalizedOrigin, out int retryAfterSeconds)
        {
            retryAfterSeconds = 0;
            if (string.IsNullOrEmpty(normalizedOrigin)) return false;

            lock (_stateLock)
            {
                DateTime untilUtc;
                if (_deniedCooldownUntilUtc.TryGetValue(normalizedOrigin, out untilUtc))
                {
                    double remaining = (untilUtc - DateTime.UtcNow).TotalSeconds;
                    if (remaining > 0.0)
                    {
                        retryAfterSeconds = (int)Math.Ceiling(remaining);
                        return true;
                    }
                    _deniedCooldownUntilUtc.Remove(normalizedOrigin);
                }
                return false;
            }
        }

        public bool TryBeginConsentPrompt(string normalizedOrigin)
        {
            lock (_consentGateLock)
            {
                if (!string.IsNullOrEmpty(_activeConsentOrigin))
                {
                    return false;
                }
                _activeConsentOrigin = normalizedOrigin;
                return true;
            }
        }

        public void EndConsentPrompt(string normalizedOrigin)
        {
            lock (_consentGateLock)
            {
                if (string.Equals(_activeConsentOrigin, normalizedOrigin, StringComparison.Ordinal))
                {
                    _activeConsentOrigin = null;
                }
            }
        }

        public OriginGrantKind RecordConsentDecision(string normalizedOrigin, OriginConsentDecision decision, out int cooldownSeconds)
        {
            cooldownSeconds = 0;
            List<string> rememberedSnapshot = null;

            lock (_stateLock)
            {
                if (decision == OriginConsentDecision.AllowRemember)
                {
                    _deniedCooldownUntilUtc.Remove(normalizedOrigin);
                    _sessionAllowedOrigins.Remove(normalizedOrigin);
                    if (_rememberedSet.Add(normalizedOrigin))
                    {
                        if (_rememberedOrigins.Count >= MaxRememberedOrigins)
                        {
                            string oldest = _rememberedOrigins[0];
                            _rememberedOrigins.RemoveAt(0);
                            _rememberedSet.Remove(oldest);
                        }
                        _rememberedOrigins.Add(normalizedOrigin);
                    }
                    rememberedSnapshot = new List<string>(_rememberedOrigins);
                }
                else if (decision == OriginConsentDecision.AllowOnce)
                {
                    _deniedCooldownUntilUtc.Remove(normalizedOrigin);
                    _sessionAllowedOrigins.Add(normalizedOrigin);
                }
                else if (decision == OriginConsentDecision.Denied)
                {
                    cooldownSeconds = DenyCooldownSeconds;
                    _deniedCooldownUntilUtc[normalizedOrigin] = DateTime.UtcNow.AddSeconds(DenyCooldownSeconds);
                }
                else if (decision == OriginConsentDecision.TimedOutOrDismissed)
                {
                    cooldownSeconds = DismissCooldownSeconds;
                    _deniedCooldownUntilUtc[normalizedOrigin] = DateTime.UtcNow.AddSeconds(DismissCooldownSeconds);
                }
            }

            if (rememberedSnapshot != null && _onRememberedOriginsChanged != null)
            {
                try { _onRememberedOriginsChanged(rememberedSnapshot); } catch { }
            }

            if (decision == OriginConsentDecision.AllowRemember) return OriginGrantKind.Remembered;
            if (decision == OriginConsentDecision.AllowOnce) return OriginGrantKind.Once;
            return OriginGrantKind.None;
        }

        public List<AuthorizedOriginEntry> GetAuthorizedThirdPartyOrigins()
        {
            var result = new List<AuthorizedOriginEntry>();
            lock (_stateLock)
            {
                for (int i = 0; i < _rememberedOrigins.Count; i++)
                {
                    string origin = _rememberedOrigins[i];
                    result.Add(new AuthorizedOriginEntry
                    {
                        Origin = origin,
                        IsRemembered = true,
                        IsLocalDev = origin.StartsWith("http://", StringComparison.Ordinal)
                    });
                }

                var sessionList = new List<string>(_sessionAllowedOrigins);
                sessionList.Sort(StringComparer.Ordinal);
                for (int i = 0; i < sessionList.Count; i++)
                {
                    string origin = sessionList[i];
                    if (!_rememberedSet.Contains(origin))
                    {
                        result.Add(new AuthorizedOriginEntry
                        {
                            Origin = origin,
                            IsRemembered = false,
                            IsLocalDev = origin.StartsWith("http://", StringComparison.Ordinal)
                        });
                    }
                }
            }
            return result;
        }

        public int GetAuthorizedThirdPartyCount()
        {
            lock (_stateLock)
            {
                int count = _rememberedOrigins.Count;
                foreach (string s in _sessionAllowedOrigins)
                {
                    if (!_rememberedSet.Contains(s)) count++;
                }
                return count;
            }
        }

        public bool RevokeOrigin(string normalizedOrigin)
        {
            if (string.IsNullOrEmpty(normalizedOrigin)) return false;

            bool removedRemembered = false;
            bool removedSession = false;
            List<string> rememberedSnapshot = null;

            lock (_stateLock)
            {
                if (_rememberedSet.Remove(normalizedOrigin))
                {
                    _rememberedOrigins.Remove(normalizedOrigin);
                    removedRemembered = true;
                    rememberedSnapshot = new List<string>(_rememberedOrigins);
                }
                removedSession = _sessionAllowedOrigins.Remove(normalizedOrigin);

                RemoveTokensForOriginLocked(normalizedOrigin);

                if (removedRemembered || removedSession)
                {
                    // Brief cooldown prevents an active tab's auto-reconnect loop from re-triggering consent immediately
                    _deniedCooldownUntilUtc[normalizedOrigin] = DateTime.UtcNow.AddSeconds(RevokeCooldownSeconds);
                }
            }

            if (rememberedSnapshot != null && _onRememberedOriginsChanged != null)
            {
                try { _onRememberedOriginsChanged(rememberedSnapshot); } catch { }
            }

            if (removedRemembered || removedSession)
            {
                if (_onOriginRevoked != null)
                {
                    try { _onOriginRevoked(normalizedOrigin); } catch { }
                }
                return true;
            }

            return false;
        }

        public int RevokeAllThirdPartyOrigins()
        {
            var revoked = new List<string>();
            List<string> rememberedSnapshot = null;

            lock (_stateLock)
            {
                for (int i = 0; i < _rememberedOrigins.Count; i++)
                {
                    revoked.Add(_rememberedOrigins[i]);
                }
                foreach (string s in _sessionAllowedOrigins)
                {
                    if (!_rememberedSet.Contains(s))
                    {
                        revoked.Add(s);
                    }
                }

                if (_rememberedOrigins.Count > 0)
                {
                    _rememberedOrigins.Clear();
                    _rememberedSet.Clear();
                    rememberedSnapshot = new List<string>();
                }
                _sessionAllowedOrigins.Clear();

                for (int i = 0; i < revoked.Count; i++)
                {
                    RemoveTokensForOriginLocked(revoked[i]);
                    _deniedCooldownUntilUtc[revoked[i]] = DateTime.UtcNow.AddSeconds(RevokeCooldownSeconds);
                }
            }

            if (rememberedSnapshot != null && _onRememberedOriginsChanged != null)
            {
                try { _onRememberedOriginsChanged(rememberedSnapshot); } catch { }
            }

            if (_onOriginRevoked != null)
            {
                for (int i = 0; i < revoked.Count; i++)
                {
                    try { _onOriginRevoked(revoked[i]); } catch { }
                }
            }

            return revoked.Count;
        }

        public string IssueSessionToken(string normalizedOrigin)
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

            lock (_stateLock)
            {
                PruneExpiredLocked();
                // Cap active sessions to prevent memory abuse
                if (_tokens.Count >= 16)
                {
                    string oldestKey = null;
                    DateTime oldestExp = DateTime.MaxValue;
                    foreach (var kv in _tokens)
                    {
                        if (kv.Value.ExpiresUtc < oldestExp)
                        {
                            oldestExp = kv.Value.ExpiresUtc;
                            oldestKey = kv.Key;
                        }
                    }
                    if (oldestKey != null) _tokens.Remove(oldestKey);
                }
                _tokens[token] = new SessionTokenRecord
                {
                    Origin = normalizedOrigin ?? "",
                    ExpiresUtc = expires
                };
            }

            return token;
        }

        public bool ValidateSessionToken(string candidate, string normalizedOrigin, OriginClass kind)
        {
            if (string.IsNullOrWhiteSpace(candidate) || string.IsNullOrEmpty(normalizedOrigin)) return false;
            if (GetOriginGrant(normalizedOrigin, kind) == OriginGrantKind.None) return false;

            string trimmed = candidate.Trim();

            lock (_stateLock)
            {
                PruneExpiredLocked();
                foreach (var kv in _tokens)
                {
                    if (FixedTimeEquals(kv.Key, trimmed))
                    {
                        if (!string.Equals(kv.Value.Origin, normalizedOrigin, StringComparison.Ordinal))
                        {
                            return false;
                        }
                        // Refresh sliding TTL while actively used
                        kv.Value.ExpiresUtc = DateTime.UtcNow.AddMinutes(30);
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

        private void RemoveTokensForOriginLocked(string normalizedOrigin)
        {
            List<string> toRemove = null;
            foreach (var kv in _tokens)
            {
                if (string.Equals(kv.Value.Origin, normalizedOrigin, StringComparison.Ordinal))
                {
                    if (toRemove == null) toRemove = new List<string>();
                    toRemove.Add(kv.Key);
                }
            }
            if (toRemove != null)
            {
                for (int i = 0; i < toRemove.Count; i++) _tokens.Remove(toRemove[i]);
            }
        }

        private void PruneExpiredLocked()
        {
            DateTime now = DateTime.UtcNow;
            List<string> expired = null;
            foreach (var kv in _tokens)
            {
                if (kv.Value.ExpiresUtc <= now)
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

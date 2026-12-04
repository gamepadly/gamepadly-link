# Security Policy

## Architecture & Threat Model

Gamepadly Link runs a local HTTP/WebSocket bridge strictly on `127.0.0.1:5178` to forward 4-channel IEEE Float PCM audio from authorized web origins to the user's local DualSense USB WASAPI endpoint.

Mandatory security controls enforced in `src/SecurityPolicy.cs`, `src/LocalBridgeServer.cs`, and `src/OriginConsentDialog.cs`:

1. **Loopback-Only Socket**: Binds exclusively to `IPAddress.Loopback` (`127.0.0.1`), never `0.0.0.0`.
2. **DNS Rebinding Defense**: Rejects any request whose `Host` header is not exactly `127.0.0.1:5178` or `localhost:5178` (`403 Forbidden`, no CORS headers).
3. **Strict Origin Normalization & Tray Consent (`protocol/v1.1`)**:
   - Rejects missing/empty `Origin`, `Origin: null`, non-loopback plain `http://`, non-web schemes (`file://`, `chrome-extension://`), non-ASCII/control characters, paths, queries, fragments, userinfo, or oversized headers (> 256 bytes) with `403 Forbidden` and **no CORS headers** — never triggering any UI.
   - Never emits `Access-Control-Allow-Origin: *`.
   - Production builds auto-trust official origins (`https://gamepadly.com` and `https://www.gamepadly.com`).
   - Third-party `https://` origins and local loopback development origins (`http://localhost[:port]`, `http://127.0.0.1[:port]`, `http://[::1][:port]`, excluding port `5178`) must be explicitly approved by the user in a native tray confirmation dialog (**Allow Once** / **Always Allow** / **Deny**).
4. **Anti-Spoofing, Anti-Clickjacking & Anti-Spam Consent Controls**:
   - Displays the complete normalized `Origin` verbatim in monospace with multi-line wrapping and zero truncation so long subdomains cannot obscure the real host/TLD.
   - Enforces a global single-prompt lock (`409 consent_busy` on concurrent requests), disables `Enter`/`Space` confirmation keys, and enforces a 350 ms input arming delay on Allow buttons to mitigate focus/keypress hijacking.
   - Enforces per-Origin cooldowns after Deny (60 s), dismiss/timeout (20 s), or Revoke (30 s) so a page cannot repeatedly spam prompts or re-trigger prompts via WebSocket auto-reconnect.
   - Auto-closes stale dialogs after 45 s or immediately when the requesting TCP client disconnects.
5. **Minimal Exposure & Origin-Bound Session Tokens**:
   - Before an Origin is authorized, `GET /api/health` exposes only basic service/version/protocol metadata — never WASAPI device lists or user preferences. `GET /api/devices` and `/ws/haptics` return `403 origin_not_allowed` until authorized.
   - `POST /api/session` requires custom header `X-Gamepadly-Client: web` (forcing a CORS preflight) and issues a cryptographically random 192-bit session token bound strictly to the requesting `Origin` (constant-time verified, 30-minute sliding TTL, capped at 16 concurrent tokens).
   - Revoking an Origin in the tray (**Authorized Sites → Revoke**) immediately removes the persisted/session grant, invalidates all tokens bound to that Origin, and terminates any active WASAPI stream belonging to that Origin.
   - `POST /api/open-sound-panel` (`control.exe mmsys.cpl,,0`) is restricted strictly to official origins, requires a valid Origin-bound token, and enforces a 3-second cooldown.
6. **Resource Bounds & Hardware Protection**:
   - Capped at 16 concurrent TCP clients, 5-second HTTP header read / response write timeouts, 16 KB HTTP header limit, 1 MB WebSocket frame limit, and 64 persisted third-party origins.
   - All PCM samples pass through `SafeClamp` (`NaN`/`Inf` → `0`, amplitude clamped to `[-0.95, +0.95]`) and a 70 ms backlog cap.
7. **Verified In-Place Self-Update**:
   - The only outbound network requests Gamepadly Link ever makes are optional GitHub Release update checks (`https://github.com/gamepadly/gamepadly-link/releases/latest` with fallback to `https://api.github.com/repos/gamepadly/gamepadly-link/releases/latest`), which can be disabled from the control panel (**Auto-check Updates**).
   - Automatic update installation requires explicit user confirmation and enforces TLS 1.2+, a strict HTTPS host allowlist (`github.com` and `*.githubusercontent.com`) validated on every redirect hop (max 5 redirects, 10 MB binary cap), PE header check, and mandatory constant-time **SHA-256 verification** against the release's `SHA256SUMS.txt` before performing an atomic in-place file swap.
   - No telemetry, crash reporting, or third-party analytics endpoints exist.
8. **Restricted Custom URI Protocol (`gamepadly-link://`)**:
   - Production installs register a user-scope handler under `HKCU\Software\Classes\gamepadly-link` (requiring zero elevated privileges) pointing to the canonical `%LocalAppData%\Gamepadly\Link\GamepadlyLink.exe`.
   - `--uri` strictly allowlists parameterless actions (`gamepadly-link://start`, `gamepadly-link://launch`, `gamepadly-link://open`) and rejects query strings, fragments, or unknown paths; no URI content is ever passed to shell APIs, file paths, or network calls.
   - Launching via `gamepadly-link://start` starts the loopback bridge silently in the tray while keeping all `Host`, `Origin`, consent, and session-token protections fully enforced.

## Threat Boundaries & Distribution Trust

- **What Link protects against**: Remote websites silently probing local audio hardware, cross-site WebSocket hijacking (CSWSH), DNS rebinding, unconsented third-party audio/haptics access, consent-prompt spamming, and man-in-the-middle update tampering.
- **Out of scope**: Malicious native processes already executing locally under the same Windows user account (which can forge arbitrary HTTP headers or access WASAPI directly).
- **Binary distribution & SmartScreen**: Prebuilt GitHub Release binaries are currently unsigned (so Windows SmartScreen may display an "Unknown publisher" warning on first run). Every release includes `SHA256SUMS.txt`, and anyone can inspect the entire C# source (~165 KB compiled, zero third-party dependencies) and build locally from source with Windows' built-in `.NET Framework 4.x` compiler via `.\build.ps1`.

## Reporting a Vulnerability

Please report security issues privately via GitHub Security Advisories on `gamepadly/gamepadly-link` or email `security@gamepadly.com`. Do not open public issues with exploit details.

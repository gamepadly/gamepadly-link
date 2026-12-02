# Security Policy

## Architecture & Threat Model

Gamepadly Link runs a local HTTP/WebSocket bridge strictly on `127.0.0.1:5178` to forward 4-channel IEEE Float PCM audio from `https://gamepadly.com` to the user's local DualSense USB WASAPI endpoint.

Mandatory security controls enforced in `src/SecurityPolicy.cs` and `src/LocalBridgeServer.cs`:

1. **Loopback-Only Socket**: Binds exclusively to `IPAddress.Loopback` (`127.0.0.1`), never `0.0.0.0`.
2. **DNS Rebinding Defense**: Rejects any request whose `Host` header is not exactly `127.0.0.1:5178` or `localhost:5178`.
3. **Strict Non-Empty Origin Whitelist**: Rejects requests with missing/empty `Origin` or non-whitelisted origins (`403 Forbidden`), and never emits `Access-Control-Allow-Origin: *`. Production builds strictly allow `https://gamepadly.com` and `https://www.gamepadly.com`; localhost dev origins require an explicit `-Dev` compile flag (`DEV_ORIGINS`).
4. **Session Token & Preflight Gating**: Sensitive endpoints (`/ws/haptics` and `POST /api/open-sound-panel`) require a cryptographically random 192-bit session token obtained via `POST /api/session` with custom header `X-Gamepadly-Client: web` (forcing a CORS preflight).
5. **Resource Bounds & Rate Limiting**: Capped at 16 concurrent connections, 5-second HTTP read/write timeouts, 16 KB HTTP header limit, 1 MB WebSocket frame limit, and 3-second cooldown on `POST /api/open-sound-panel`.
6. **Hardware Protection**: All PCM samples pass through `SafeClamp` (`NaN`/`Inf` → `0`, amplitude clamped to `[-0.95, +0.95]`) and a 70 ms backlog cap.
7. **Verified In-Place Self-Update**:
   - The only outbound network requests Gamepadly Link ever makes are optional GitHub Release update checks (`https://github.com/gamepadly/gamepadly-link/releases/latest` with fallback to `https://api.github.com/repos/gamepadly/gamepadly-link/releases/latest`), which can be disabled from the control panel (**Auto-check Updates**).
   - Automatic update installation requires explicit user confirmation and enforces TLS 1.2+, a strict HTTPS host allowlist (`github.com` and `*.githubusercontent.com`) validated on every redirect hop (max 5 redirects, 10 MB binary cap), PE header check, and mandatory constant-time **SHA-256 verification** against the release's `SHA256SUMS.txt` before performing an atomic in-place file swap.
   - No telemetry, crash reporting, or third-party analytics endpoints exist.
8. **Restricted Custom URI Protocol (`gamepadly-link://`)**:
   - Production installs register a user-scope handler under `HKCU\Software\Classes\gamepadly-link` (requiring zero elevated privileges) pointing to the canonical `%LocalAppData%\Gamepadly\Link\GamepadlyLink.exe`.
   - `--uri` strictly allowlists parameterless actions (`gamepadly-link://start`, `gamepadly-link://launch`, `gamepadly-link://open`) and rejects query strings, fragments, or unknown paths; no URI content is ever passed to shell APIs, file paths, or network calls.
   - Launching via `gamepadly-link://start` starts the loopback bridge silently in the tray while keeping all `Host`, non-empty `Origin`, and cryptographic session-token protections fully enforced.

## Reporting a Vulnerability

Please report security issues privately via GitHub Security Advisories on `gamepadly/gamepadly-link` or email `security@gamepadly.com`. Do not open public issues with exploit details.

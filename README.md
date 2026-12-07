# Gamepadly Link

Open-source, lightweight Windows system-tray companion for **[Gamepadly](https://gamepadly.com)** and **[`@gamepadly/sdk`](https://github.com/gamepadly/gamepadly-sdk)** that unlocks discrete **4-channel 48 kHz IEEE Float WASAPI audio haptics** (DualSense left/right voice coils + built-in controller speaker) without kernel drivers or runtime installers.

> **Do I need Gamepadly Link?**
> No for standard testing! Buttons, raw 0% deadzone stick drift, 360° circularity, PS5 Adaptive Triggers, Xbox Impulse Triggers, and Switch Pro HD Rumble all work directly in Chrome/Edge with **zero downloads**. Install Gamepadly Link only if you want low-latency USB **4-channel DualSense voice-coil haptics + built-in speaker audio** on Windows.

## Key Properties

- **Pure User-Mode WASAPI**: Zero kernel drivers, zero anti-cheat conflict, zero third-party GPL dependencies (MIT licensed).
- **Event-Driven Low-Latency Renderer**: Uses `AUDCLNT_STREAMFLAGS_EVENTCALLBACK` with a 70 ms backlog cap and hard `[-0.95, +0.95]` amplitude clamping to protect DualSense voice coils.
- **System-Volume Synced Controller Speaker**: Automatically mirrors your Windows default playback device's master volume and mute state onto DualSense speaker channels (`Ch0`/`Ch1`) with smooth zipper-free ramping while keeping left/right voice-coil haptics (`Ch2`/`Ch3`) at 100% strength (toggleable from the tray popover; skipped automatically if DualSense is already the Windows default device).
- **Zero-Dependency Native UI (`< 1 MB`)**: Compiles directly against the Windows-native .NET Framework 4.x (`~165 KB`, zero external UI libraries or runtime bundles) with a custom DPI-aware GDI+ floating tray control panel for live DualSense 4-channel status, authorized site management, language switching, and updates.
- **Third-Party & Local Dev Site Authorization (`protocol/v1.1`)**: External `https://` web apps using `@gamepadly/sdk/link` — as well as local development servers on `http://localhost:*` / `http://127.0.0.1:*` — trigger a native tray confirmation dialog (**Allow Once** / **Always Allow** / **Deny**). Authorized sites can be inspected and revoked anytime from **Authorized Sites** in the tray popover (revoking immediately invalidates tokens and stops active audio streams).
- **Single Tray Identity, Web Deep-Link & In-Place Updates**: Production GUI launches automatically standardize into `%LocalAppData%\Gamepadly\Link\GamepadlyLink.exe` (with a Start Menu shortcut, user-scope `gamepadly-link://` URI protocol handler for one-click web wake-up, and Win32 product metadata) so Windows 11 taskbar tray settings keep a single persistent **Gamepadly Link** entry across versions. Includes optional automatic update checks (on launch and every 12 hours, with a one-time native Windows notification per release), manual **Check Updates**, and SHA-256 verified in-place self-update from GitHub Releases (pass `--portable` to skip relocating).
- **Instant Bilingual Switcher**: Switch between **Follow System (Auto)**, **简体中文**, and **English** directly from the control panel without restarting (persisted to `%LocalAppData%\Gamepadly\Link\settings.ini`).
- **Hardened Loopback Security**:
  - Binds strictly to `127.0.0.1:5178`.
  - Enforces strict `Host` validation (`127.0.0.1:5178` / `localhost:5178`) against DNS rebinding.
  - Rejects empty, `null`, malformed, or non-loopback plain `http://` `Origin` headers (`403 Forbidden`, no CORS).
  - Exposes zero device lists prior to Origin authorization, requires Origin-bound 192-bit session tokens from `POST /api/session`, and restricts `POST /api/open-sound-panel` to official origins.

## Quick Setup (Windows 10 / 11)

1. Connect your **PS5 DualSense / DualSense Edge** over **USB-C**.
2. Keep your PC speakers/headphones as the Windows **Default Device**, then open Windows Sound Control Panel (`mmsys.cpl`) → select `Speakers (DualSense Wireless Controller)` → **Configure** → **Quadraphonic (4-channel)** → check **Full-range speakers**.
3. Run `GamepadlyLink.exe` from the [Latest Release](https://github.com/gamepadly/gamepadly-link/releases/latest) (or verify its checksum / build from source below).
4. Visit [gamepadly.com/ps5-controller-tester](https://gamepadly.com/ps5-controller-tester) or any third-party `@gamepadly/sdk/link` app and click **Connect Gamepadly Link**.

## Verify Checksum & Build From Source

Every GitHub Release ships with `SHA256SUMS.txt`. To verify a downloaded binary in PowerShell:

```powershell
(Get-FileHash -Algorithm SHA256 .\GamepadlyLink.exe).Hash.ToLowerInvariant()
```

Prebuilt releases are currently unsigned, so Windows SmartScreen may show an "Unknown publisher" prompt on first launch. You can also compile directly from source with **no external SDK or NuGet installs** using Windows 10/11's built-in `.NET Framework 4.x` C# compiler:

```powershell
# Production build (auto-trusts gamepadly.com; third-party HTTPS & local dev prompt in tray)
pwsh -NoProfile -ExecutionPolicy Bypass -File .\build.ps1

# Local development build (auto-trusts localhost:5173 / 127.0.0.1:5173 / 4173 without prompting)
pwsh -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Dev
```

## Protocol & Security

- Current protocol specification: [`protocol/v1.1.md`](./protocol/v1.1.md) (previous version: [`protocol/v1.md`](./protocol/v1.md))
- Security model & reporting: [`SECURITY.md`](./SECURITY.md)
- License: [`MIT`](./LICENSE)

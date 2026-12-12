<p align="center">
  <a href="https://gamepadly.com/link">
    <picture>
      <source media="(prefers-color-scheme: dark)" srcset="https://gamepadly.com/brand/gamepadly-link-lockup-dark.svg" />
      <source media="(prefers-color-scheme: light)" srcset="https://gamepadly.com/brand/gamepadly-link-lockup-light.svg" />
      <img src="https://gamepadly.com/brand/gamepadly-link-lockup-light.svg" alt="Gamepadly / Link" height="44" />
    </picture>
  </a>
</p>

<p align="center">
  <strong>Lightweight (<code>&lt; 200 KB</code>) Windows tray companion for DualSense 4-channel web haptics &amp; speaker audio.</strong><br />
  Pure user-mode WASAPI — zero kernel drivers, zero runtime installers.
</p>

<p align="center">
  <a href="https://github.com/gamepadly/gamepadly-link/releases/latest"><img src="https://img.shields.io/github/v/release/gamepadly/gamepadly-link?display_name=tag&style=flat&color=007AFF" alt="Latest Release" /></a>
  <a href="#quick-setup"><img src="https://img.shields.io/badge/Windows-10%20%2F%2011-1C1C1E?style=flat" alt="Windows 10 / 11" /></a>
  <a href="./LICENSE"><img src="https://img.shields.io/badge/license-MIT-34C759?style=flat" alt="License: MIT" /></a>
</p>

<p align="center">
  <a href="https://github.com/gamepadly/gamepadly-link/releases/latest"><strong>Download Latest</strong></a> ·
  <a href="https://gamepadly.com/link">Overview</a> ·
  <a href="./protocol/v1.1.md">Protocol v1.1</a> ·
  <a href="./SECURITY.md">Security</a>
</p>

> **Do I need Gamepadly Link?**  
> **No for standard testing.** Stick drift, 360° circularity, PS5 Adaptive Triggers, Xbox Impulse Triggers, and Switch Pro HD Rumble all work directly in Chrome/Edge with zero downloads. Install Link only for low-latency USB **DualSense 4-channel voice-coil haptics + built-in speaker audio** on Windows.

<p align="center">
  <img src="https://gamepadly.com/images/gamepadly-link-ui-en.webp" alt="Gamepadly Link tray panel showing DualSense Active 4ch 48 kHz status and settings" width="320" />
</p>

## Quick Setup

1. Connect your **PS5 DualSense / DualSense Edge** over **USB-C**.
2. Keep your PC speakers/headphones as the Windows default device, then open **Sound Control Panel** (`mmsys.cpl`) → select `Speakers (DualSense Wireless Controller)` → **Configure** → **Quadraphonic (4-channel)** → check **Full-range speakers**.
3. Run `GamepadlyLink.exe` from the **[Latest Release](https://github.com/gamepadly/gamepadly-link/releases/latest)**.
4. Open **[gamepadly.com/ps5-controller-tester](https://gamepadly.com/ps5-controller-tester)** (or any [`@gamepadly/sdk/link`](https://gamepadly.com/sdk/guides/link) app) and click **Connect Gamepadly Link**.

## Highlights

- **Pure user-mode WASAPI (`< 200 KB`)** — Compiles against built-in Windows .NET Framework 4.x; zero kernel drivers, zero anti-cheat conflicts, zero external runtimes.
- **Low-latency & coil-safe** — Event-driven 48 kHz IEEE Float playback with a 70 ms backlog cap and `[-0.95, +0.95]` hard amplitude clamping.
- **System-synced speaker volume** — Mirrors Windows master volume and mute to DualSense speaker channels (`Ch0`/`Ch1`) while keeping voice-coil haptics (`Ch2`/`Ch3`) at 100%.
- **Per-site tray consent (`protocol/v1.1`)** — Third-party `https://` apps and local dev servers require explicit tray approval (**Allow Once** / **Always Allow** / **Deny**) and can be revoked anytime.
- **Loopback-only & verifiable** — Strictly `127.0.0.1:5178`, strict `Host`/`Origin` validation, 192-bit Origin-bound session tokens, zero telemetry, and SHA-256 verified in-place updates (pass `--portable` to run without relocating).

## Verify & Build from Source

Prebuilt binaries are currently unsigned (Windows SmartScreen may prompt on first run). Every release includes `SHA256SUMS.txt`:

```powershell
(Get-FileHash -Algorithm SHA256 .\GamepadlyLink.exe).Hash.ToLowerInvariant()
```

Or compile directly on Windows 10/11 with **no external SDK or NuGet installs**:

```powershell
# Production build (auto-trusts gamepadly.com; prompts in tray for third-party & local dev origins)
pwsh -NoProfile -ExecutionPolicy Bypass -File .\build.ps1

# Local dev build (auto-trusts localhost:5173 / 127.0.0.1:5173 / 4173)
pwsh -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Dev
```

---

**Docs & Ecosystem**: [Protocol v1.1](./protocol/v1.1.md) ([v1](./protocol/v1.md)) · [Security Model](./SECURITY.md) · [`@gamepadly/sdk/link` Guide](https://gamepadly.com/sdk/guides/link) · [Gamepadly Desktop](https://github.com/gamepadly/gamepadly-desktop) · Licensed under [MIT](./LICENSE)

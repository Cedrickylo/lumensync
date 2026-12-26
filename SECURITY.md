# Security Policy

## Supported Versions

Security updates are provided for the latest release on the `main` branch:

| Version | Supported |
| :--- | :---: |
| `1.0.x` | Yes |
| `< 1.0.0` | No |

---

## Security & Privacy Model

LumenSync is designed around a **local-first, least-privilege** security model:

- **Per-User Execution (Zero UAC):** Both the application (`asInvoker` in `app.manifest`) and the Inno Setup installer (`PrivilegesRequired=lowest`) run under standard user privileges with no kernel drivers or Windows services.
- **No Cloud / No Telemetry:** Screen capture frames (DXGI/GDI), audio samples (WASAPI), palettes, scenes, and schedules never leave your PC.
- **Privacy-Scrubbed Diagnostics:** Exporting diagnostics from **About → Export Diagnostics** strips personal or sensitive host details before writing a local JSON file.
- **Strictly Opt-In Local Integrations:** Optional integrations such as the Counter-Strike 2 Game State Integration (`OptInIntegrationsHost`) remain disabled with zero open sockets or listening threads unless explicitly enabled by the user. When enabled, the listener binds exclusively to `127.0.0.1` and uses a locally generated authentication token.
- **External Lux File Guardrails:** `external-lux.json` reads are strictly bounded (`<= 1 KiB`) and expire stale readings (`> 30s`).

---

## Reporting a Vulnerability

If you discover a security vulnerability in LumenSync (for example, an issue in local HTTP listener handling, JSON/config parsing, installer behavior, or HID/BLE input parsing), **please do not disclose it in a public GitHub issue**.

Instead, please report it privately:

1. Use **GitHub Security Advisories** (**Security → Advisories → Report a vulnerability**) on this repository if enabled, **or**
2. Contact the maintainer directly with:
   - A clear description of the vulnerability and its potential impact.
   - Steps to reproduce or a minimal proof of concept.
   - The LumenSync version, Windows build, and relevant log snippets (never include private tokens or unrelated personal data).

### What to Expect
- **Acknowledgment:** Within 72 hours of your report.
- **Assessment & Fix:** We will investigate, validate the impact, and work on a fix as quickly as possible.
- **Coordinated Disclosure:** Once a patch is released, we will publish a summary in [CHANGELOG.md](CHANGELOG.md) and credit reporters who wish to be acknowledged.

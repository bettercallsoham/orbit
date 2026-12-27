# Security Policy

## Supported Versions

Security fixes are applied to the latest release line on `main`:

| Version | Supported |
| --- | --- |
| 1.2.x | Yes |
| < 1.2.0 | No |

## Reporting a Vulnerability

Please **do not** report security vulnerabilities through public GitHub issues or pull requests.

Instead, open a private report using [GitHub Security Advisories](https://github.com/bettercallsoham/orbit/security/advisories/new).

Please include as much of the following as you can:

- A clear description of the vulnerability and its potential impact
- Affected Orbit version and distribution channel (GitHub installer, Microsoft Store, or built from source)
- Steps to reproduce or a minimal proof of concept
- Any suggested fix or mitigation (optional)

We will acknowledge reports as soon as possible and work with you on a fix and coordinated disclosure.

## Scope Notes

Orbit is a local-first Windows desktop utility. Areas of particular security interest include:

- **Wheel templates and plugins** (archive extraction, path sandboxing, and loading plugin `.dll` assemblies)
- **Headless browser rendering** (preventing remote network requests and local file leaks during HTML, SVG, or Markdown conversion)
- **External tool invocation** (argument handling and FFmpeg/7-Zip/WinRAR/Office/LibreOffice/Guetzli integration)
- **Archive extraction and writing** (path traversal / zip-slip, temp file handling, and encryption options)
- **Update and announcement checks** (URL validation, size limits, and integrity checks)
- **Safe output handling and JPEG GPS removal** (avoiding silent overwrite, partial publishes, or misleading metadata removal)

Note that Orbit's headless browser isolation cannot guarantee how separate third-party tools (such as Microsoft Office, LibreOffice, or FFmpeg) process external references inside untrusted documents or media files.

## Out of Scope

- Windows SmartScreen or Microsoft Defender warnings caused solely by the GitHub installer not yet being code-signed.
- Issues in third-party external programs not bundled with Orbit (report those upstream, though feel free to report how Orbit invokes them).

# Contributing to Orbit

Thanks for helping make Orbit better! Whether you're fixing a bug, improving documentation, tightening accessibility, or adding a new file workflow, contributions are welcome.

By contributing to Orbit, you agree that your contributions will be licensed under the [GNU General Public License v3.0](LICENSE).

## Ways to Contribute

- **Report bugs** using the [Bug Report template](.github/ISSUE_TEMPLATE/bug_report.yml).
- **Suggest features or improvements** using the [Feature Request template](.github/ISSUE_TEMPLATE/feature_request.yml).
- **Improve documentation** (setup guides, troubleshooting, and missing docs listed in our issues).
- **Fix issues and add tests** — look for issues labeled `good first issue` or `help wanted`.
- **Test desktop integrations** such as Explorer drag-and-drop, keyboard navigation, high-DPI displays, and assistive technologies.

For security vulnerabilities, **do not** open a public issue. See [SECURITY.md](SECURITY.md).

## Before You Start

Please read our [Code of Conduct](CODE_OF_CONDUCT.md). For larger changes or new dependencies, open an issue first so we can align on scope, licensing, and distribution impact.

### Project Guidelines

- **Keep it local-first and private.** Orbit has no analytics or telemetry, never silently installs external tools, and does not send file contents, paths, or settings over the network.
- **Mind licenses.** Orbit is GPLv3. Check dependency licenses before proposing new NuGet packages. In particular, **do not upgrade `PDFsharp` beyond `6.2.4`** — it is intentionally pinned to the last MIT-licensed release (`6.5.0+` is AGPL-3.0 and requires a license key).
- **Respect distribution channels.** GitHub builds include Velopack; Microsoft Store builds define `ORBIT_STORE` and exclude Velopack. Keep changes compatible with both when touching startup, updates, packaging, or Windows integration.
- **Keep root notices intact.** `LICENSE`, `COPYRIGHT`, `THIRD-PARTY-NOTICES.txt`, and `resources/Fonts/OFL.txt` are embedded into builds and verified by the `release` self-test.

## Development Setup

### Prerequisites

- Windows 10 (version 1809+ for direct builds; 2004 / build 19041+ for Store MSIX) or Windows 11
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- Optional external tools (only needed for workflows/tests that use them):
  - **FFmpeg** (video, audio, GIF, WebP, AVIF, JPEG XL, frame export)
  - **Microsoft Edge** or another Chromium browser (HTML, SVG, Markdown rendering)
  - **Microsoft Office** or **LibreOffice** (some office-document conversions)
  - **7-Zip**, **WinRAR**, or **Guetzli** (optional archive and JPEG tools)

### Clone, Build, and Run

In PowerShell from the repository root:

```powershell
git clone https://github.com/bettercallsoham/orbit.git
cd orbit
dotnet restore .\Orbit.csproj
dotnet build .\Orbit.csproj --no-restore
dotnet run --project .\Orbit.csproj
```

`Orbit.csproj` stays at the repository root so `dotnet build` works without extra arguments. The `samples/` directory builds separately as an example plugin/template project.

### Project Layout

| Path | Responsibility |
| --- | --- |
| `src/Application/` | Startup, main window, system tray/UI, and CLI entry (`CommandLine.cs`) |
| `src/Views/` | Radial overlay, dialogs, and notification windows |
| `src/Controls/` | Reusable WPF drawing and input controls |
| `src/Wheel/` | Radial rendering API and built-in renderers |
| `src/Models/` | Settings, jobs, templates, and action data |
| `src/Services/` | Conversion engines, file operations, dependencies, persistence, and Windows integration |
| `resources/` | Logo, icon, click sound, Anton font, and shared WPF styles |
| `tests/` | Built-in verification suites invoked via `Orbit.dll --test` |
| `samples/` | Standalone wheel plugin and template examples |
| `installer/` | GitHub (Velopack / Inno Setup) and Microsoft Store (MSIX) packaging scripts |
| `docs/` | Architecture and feature guides |

See [docs/STRUCTURE.md](docs/STRUCTURE.md) and [docs/PRODUCTIVITY.md](docs/PRODUCTIVITY.md) for more detail.

## Running Verification Tests

Orbit ships built-in verification checks inside the application binary. After building:

```powershell
# Fast checks that do not require optional external tools
dotnet .\bin\Debug\net10.0-windows10.0.19041.0\Orbit.dll --test foundation,notifications,release,templates
```

Other targeted sections can be passed as a comma-separated list (some require optional tools like FFmpeg, Edge, Office/LibreOffice, or 7-Zip):

- `foundation`, `notifications`, `release`, `templates`
- `batch`, `productivity`, `preview`, `markdown`, `privacy`
- `everyday`, `archive`, `compression`, `edit`, `dragdrop`, `protection`, `pdfword`

```powershell
# Full verification suite (requires optional external tools)
dotnet .\bin\Debug\net10.0-windows10.0.19041.0\Orbit.dll --test
```

If you touch `ORBIT_STORE`-gated code or packaging, also verify the Store build configuration:

```powershell
dotnet build .\Orbit.csproj -p:DistributionChannel=Store
```

## Making Changes and Submitting a Pull Request

1. Fork the repository and create a branch from `main` (for example, `fix/template-remove-prefix` or `docs/add-workflows-guide`).
2. Keep changes focused and minimal — avoid unrelated formatting or refactors in the same PR.
3. Follow existing C# / WPF conventions:
   - Nullable reference types are enabled (`<Nullable>enable</Nullable>`).
   - Keep `dotnet build` warning-free (0 warnings, 0 errors).
   - Prefer explicit error handling over empty `catch { }` blocks when adding new code.
   - Do not modify `settings.json` handling in a way that breaks older settings files or silently drops user data.
4. Run the relevant `--test` sections and verify your change manually in the app if it affects UI or Windows shell behavior.
5. Open a Pull Request against `main` using the [PR template](.github/PULL_REQUEST_TEMPLATE.md). Clearly describe what changed, why, and how you tested it.

### Commit Style

Short, imperative, conventional-style summaries match the repository history:

- `fix: handle cross-volume template import`
- `feat: expose global hook startup failure in Settings`
- `docs: add plugin and template guide`
- `test: cover UTF-16 HTML measurement`

## Getting Help

If you're stuck setting up Orbit or aren't sure how a change fits in, open an issue with your question and relevant context (Windows version, .NET SDK version, and what you've tried).

# Orbit 
**Make every move count.** Orbit is a native Windows file utility that puts conversions, tools, and file actions in a contextual radial wheel. Choose a file in Orbit or drag one in File Explorer, then pick an action without navigating through separate apps.

Download the latest [Orbit-Setup.exe](https://github.com/bettercallsoham/orbit/releases/latest) :)

> **Note about Windows Security:** When downloading the GitHub installer, Windows SmartScreen or Microsoft Defender may display a warning because the installer is not yet widely recognized or digitally signed. This does not automatically mean the file is malicious. Always download Orbit from the official [GitHub Releases](https://github.com/bettercallsoham/orbit/releases/latest) page. If Windows flags the installer, click "More Info" > "Run Anyway".
## Watch Orbit

<video src="https://raw.githubusercontent.com/bettercallsoham/orbit/main/resources/Audio/orbit-promo.mp4" controls preload="metadata" poster="screenshots/orbit-promo-poster.jpg" width="800"></video>

[Open the promo video](resources/Audio/orbit-promo.mp4) if the player is unavailable.

## See Orbit

| Convert an image | Crop with a live preview |
| --- | --- |
| ![Orbit's Convert wheel with JPG selected for a PNG](screenshots/microsoft-store/upload/01-convert.png) | ![Orbit's image crop preview and aspect ratio controls](screenshots/microsoft-store/upload/02-crop-image.png) |
| Batch results | PDF tools |
| ![Four PNG images successfully converted to JPG](screenshots/microsoft-store/upload/03-batch-results.png) | ![Orbit's PDF Tools wheel with Merge PDFs selected](screenshots/microsoft-store/upload/04-pdf-tools.png) |
| Merge PDFs | File actions |
| ![Orbit's PDF merge dialog with four files](screenshots/microsoft-store/upload/05-merge-pdfs.png) | ![Orbit's Actions wheel with Copy Path selected](screenshots/microsoft-store/upload/06-copy-path.png) |
| Home | Appearance |
| ![Orbit Home with a file loaded into the wheel](screenshots/microsoft-store/upload/07-home.png) | ![Orbit Settings showing its three themes](screenshots/microsoft-store/upload/08-appearance.png) |

## Features

- Convert supported images, media, documents, and archives.
- Use focused tools for PDFs, images, media, compression, and file protection.
- Open the Convert, Tools, or Actions wheel while dragging a file in Explorer. The default keys are Shift, Control, and Alt; change them in Settings.
- Navigate the wheel with arrow keys, confirm with Enter, or cancel with Esc.
- See recent activity, progress, results, and actionable errors on Home.
- Configure output location, wheel behavior, sound, notifications, accessibility, and optional engines.
- Save named presets, automate batches through CLI/JSON manifests, inspect file properties with optional local previews, remove supported JPEG GPS metadata, and export bounded video frame sequences. See [productivity workflows](docs/PRODUCTIVITY.md).

Drop or select multiple files to process them as a batch. The wheel offers operations common to the selection; folders are not expanded for conversions. The batch window shows an outcome for each input, overall progress, cancellation, retry for failed inputs, and output locations. Archive packs the selected items together; Merge PDFs lets you review their order before combining them. Available actions depend on the selected formats and installed tools.

Image tools include pixel or percentage resizing with aspect-ratio control. PDF image export supports page ranges and 36–600 DPI; pages render on white. PDF-to-PPTX creates picture slides using installed PowerPoint, rather than editable text. Animated GIF edits require FFmpeg to preserve frames. Existing single-file and batch CLI commands remain supported.

## Requirements

- Windows 10 version 1809 or newer.
- The release executable bundles the .NET 10 runtime; users do not need to install .NET. Building from source requires the .NET 10 SDK.
- Optional: FFmpeg for many video, audio, GIF, WebP, AVIF, and JPEG XL operations; Microsoft Edge or another supported Chromium browser for HTML, SVG, and Markdown rendering; Microsoft Office or LibreOffice for some office-document operations. Some archive and image tools use 7-Zip, WinRAR, or Guetzli.

Missing optional tools affect only the actions that need them. Orbit reports the dependency in the relevant workflow. External tools are not silently installed.

## How to Download

Open the [latest Orbit release](https://github.com/bettercallsoham/orbit/releases/latest) and download **Orbit-Setup.exe** for Windows x64. It installs per user without administrator privileges and includes the .NET runtime. Orbit starts in the tray at sign-in by default; change this under Settings > System or Windows startup settings.

## Build and run

From this directory in PowerShell:

```powershell
dotnet restore .\Orbit.csproj
dotnet build .\Orbit.csproj --no-restore
dotnet run --project .\Orbit.csproj
```

The development build creates `Orbit.exe` and companion files under `bin\Debug\net10.0-windows10.0.19041.0\`; it requires the .NET 10 Desktop Runtime and its build output must stay together. GitHub releases use Velopack packages. Existing portable and legacy installs remain usable.

## Use Orbit

1. On Home, follow the three steps to open the wheel from Explorer or your editor.
2. In Explorer, drag a file and press the configured key for Convert, Tools, or Actions to open the wheel.
3. Select an action with the pointer or arrow keys and Enter. Release the activation key or press Esc to close the floating wheel.
4. Review progress and results in Recent Activity. Adjust output and shortcut preferences in Settings.

In the Home playground, drop a selection and use **1** for Convert, **2** for Tools, or **3** for Actions. Use the arrow keys and Enter to choose. Compression options are shared per file kind; resize and PDF export choices are shared across compatible inputs. Crop, trim and password dialogs collect input separately for each file. Canceling preparation starts no conversions. Once a batch starts, closing its window cancels pending work and allows safe cleanup to finish.

Closing the main window hides Orbit in the system tray; the configured wheel shortcuts continue working. Click the tray icon or select **Open Orbit** from its menu to return. Select **Exit** from that menu to stop Orbit completely.

Installed GitHub builds check [Orbit's GitHub releases](https://github.com/bettercallsoham/orbit/releases) after launch and offer a manual check under **Settings > System**. Velopack downloads and applies updates. Microsoft Store builds use Store-managed updates.

## Privacy and network use

Orbit keeps selected files, file paths, conversion results, settings, and notification history on your computer. When **Check for announcements** is enabled under Settings > Notifications, Orbit uses a GET request to fetch the public [announcement feed](docs/notifications.md) at startup and at most once every six hours. Turn it off to stop future feed checks; existing history stays available locally. Installed GitHub builds check for updates after launch and on request, then download Velopack packages if you choose to install. Store builds use Microsoft's update service. These requests do not include file contents, filenames, paths, conversion history, or settings. There is no analytics or telemetry code.

Orbit opens a website in your default browser only when you choose a link, such as a notification action, the GitHub star link, an About link, a Google Drive shortcut, or a download page. Opening a Google Drive shortcut sends the URL or document ID stored in that shortcut to Google through your browser. Optional tool installation uses winget or downloads Guetzli when you request it. The headless browser used for HTML, Markdown, and SVG rendering is configured with an unavailable local proxy and blocked DNS resolution to prevent page-origin HTTP(S) requests. Other optional programs, including Microsoft Office, LibreOffice, and FFmpeg, process files locally, but Orbit cannot guarantee how those separate programs handle external references inside a document or media file. Opening an exported HTML file in your own browser may also load resources referenced by that file. Avoid those workflows with untrusted files when strict offline processing is required.

## Development

Run the built-in automated checks with the SDK:

```powershell
dotnet .\bin\Debug\net10.0-windows10.0.19041.0\Orbit.dll --test templates
dotnet .\bin\Debug\net10.0-windows10.0.19041.0\Orbit.dll --test archive
```

`--test` runs a broader suite and needs optional external tools. See [source layout](docs/STRUCTURE.md), [wheel plugins](docs/PLUGINS.md), and [contributing](docs/CONTRIBUTING.md).

## Release packaging

Set the release version in `Orbit.csproj`, then build the GitHub installer and update assets:

```powershell
dotnet tool install vpk --version 1.2.161 --tool-path .\artifacts\tools
powershell -ExecutionPolicy Bypass -File .\installer\build-github.ps1
```

Upload the complete contents of `artifacts\release-v<version>` through Velopack's GitHub upload command so installed copies can update. The Store build is a separate MSIX pipeline using Orbit's reserved Partner Center identity. See [distribution and update instructions](docs/DISTRIBUTION.md).

## Inspiration and Credits

Orbit takes inspiration from the thoughtful interaction design of [Tangerine](https://www.tangerineformac.com/), particularly its focus on making everyday file operations feel simple, contextual, and intuitive. Orbit is an independent project with its own implementation and design.

## Project and license

Orbit is maintained by [Soham Kulkarni](https://bettercallsoham.vercel.app/) ([GitHub](https://github.com/bettercallsoham)). The code is distributed under [GPLv3](LICENSE); copyright information is in [COPYRIGHT](COPYRIGHT). The bundled Anton font retains its [SIL Open Font License](resources/Fonts/OFL.txt).


Made with ☕ and ❤️ by Soham.

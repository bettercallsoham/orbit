# Presets, automation and file utilities

## Named presets

Drop files onto Home, then select **Presets…** beside the compact wheel. Choose an operation, enter a name, and select **Configure & save**. Select a saved name and **Run selected** to apply it to a compatible selection. Saving the same name replaces that preset; Delete removes it.

Presets support compression, resize, PDF image/picture-slide export, frame export and unencrypted archives. They reuse the same option forms and execution services as ordinary jobs. Compression presets are restricted to the corresponding compression kind. PDF presets apply to PDFs, and a single-file archive codec cannot be applied to folders or multiple inputs.

Version 1 presets store only the selected options. Passwords, protection settings, selected paths, merge lists and output directories are not saved in them. Password-protected operations cannot be saved as presets. Presets remain in local settings, with a maximum of 50 names.

## CLI automation

The existing `--convert <file> [format or tool id] [--out folder]` entry point remains supported. Omitting the operation lists the available choices. Batch mode accepts explicit inputs and/or manifests; it does not expand directories or shell wildcard patterns.

For source builds in PowerShell:

```powershell
$app = '.\bin\Release\net10.0-windows10.0.19041.0\Orbit.dll'
dotnet $app --presets
dotnet $app --convert 'C:\Photos\image.png' --preset 'Web thumbnail'
dotnet $app --batch --input 'C:\Photos\a.png' --input 'C:\Photos\b.png' --to jpg --out '.\artifacts\exports' --json
dotnet $app --batch --manifest '.\artifacts\inputs.json' --preset 'Web thumbnail' --json
```

The release executable accepts the same arguments. Automation launching a Windows GUI executable must wait for its process to exit before reading the exit code or redirected output; `dotnet <dll>` already waits in a development checkout.

A manifest is a UTF-8 JSON array of paths:

```json
["C:\\Photos\\résumé.png", "C:\\Photos\\文件.png", "relative-photo.png"]
```

Relative entries resolve against the manifest directory. Repeated paths are deduplicated while preserving their first position. Missing inputs remain in the result list. Manifests are limited to 1 MB, with at most 4,096 supplied paths per command.

`--operation <id>` selects a tool or supported file action; `--to <format>` selects a conversion. Supported batch actions include archive, duplicate, copy paths, Base64 and checksum. Clipboard actions affect the local clipboard only when explicitly selected.

Use `--preset <name>` or `--options <file>`. An options file contains only `Compression`, `Resize`, `PdfExport`, `Sequence` and/or `Archive` settings. For example:

```json
{"Resize":{"Width":800,"Height":0,"KeepAspectRatio":true}}
```

```powershell
dotnet $app --batch --manifest '.\artifacts\inputs.json' --operation tool_resize --options '.\artifacts\resize-options.json' --json
```

Options files are limited to 128 KB and reject password fields. They cannot supply source lists; use `--input`/`--manifest`. `--out` changes only the current command's destination. `--overwrite` explicitly enables file replacement; existing source protection and folder collision rules still apply. Neither flag rewrites saved preferences.

`--json` writes one versioned report to stdout with `version`, `summary` and ordered `results`. Results include state, generated paths, error/diagnostic fields and any requested inspection metadata. They exclude execution parameters. Diagnostics and large-export warnings use stderr. Already-target-format inputs count as skipped and do not cause an otherwise successful command to fail.

| Exit | Meaning |
|---|---|
| 0 | Successful work, including harmless already-target skips |
| 1 | A processing failure or unsupported input in a batch |
| 2 | Invalid arguments/options, unknown operation/preset or incompatible preset |
| 3 | Canceled, including Ctrl+C while a job is running |

## File Info and GPS removal

**Tools → File Info** opens a read-only properties window for the selection. It shows basic filesystem properties and available image, PDF or media details. For one image, **Show preview** loads a bounded first-frame thumbnail; for a PDF it shows up to 4,000 characters of first-page text. Scanned PDFs may have no text. **Hide preview** releases the displayed image. Folder inspection does not enumerate contents. The CLI can request the same data using `--operation tool_info --json`. Inspection does not automatically copy metadata to the clipboard or create reports on disk.

**Tools → Remove GPS** is available for JPEG aliases. It creates a separate copy and removes standard EXIF GPS directories and XMP fields whose names start with GPS. The compressed JPEG image scan, segment positions, orientation, camera tags and other metadata stay intact. A file with no supported GPS data is copied unchanged.

This is **not complete location anonymization**: city/address tags, proprietary maker data, image content and nonstandard location fields may remain. Unsupported extended XMP, nested thumbnail EXIF, overlapping or malformed directories are rejected without publishing a result. GPS-only removal is not offered for PNG/HEIC/RAW/TIFF. The existing broader metadata-removal tools remain separate operations.

## Video frame sequences

**Tools → Export Frames** accepts start/end seconds, fixed frame rate, frame limit and maximum edge length. PNG stores RGBA frames. EXR stores RGB 32-bit float and appears only when the installed FFmpeg encoder supports it. A higher requested rate can repeat input frames.

Defaults are 1 fps, a 300-frame limit and a 1,920-pixel longest edge. Hard limits are 0.1–60 fps, 10,000 frames, 8,192 pixels per edge and 60 million pixels per frame. A range exceeding the selected frame limit is rejected rather than silently truncated. The form shows estimated frame count and raw pixel size; large exports require acknowledgement. Reapplying a preset reevaluates the warning for the selected media. CLI warnings are printed to stderr before export.

Frames are staged in a private folder on the destination volume and published together. Cancellation/failure leaves no partial published sequence; earlier exports remain intact. Folder names are numbered on collision. Metadata media probes and frame inputs allow local FFmpeg protocols and block HTTP(S) fetching.

Example options:

```json
{"Sequence":{"StartSeconds":2,"EndSeconds":5,"FramesPerSecond":4,"MaxFrames":12,"MaxDimension":1280,"Format":"png"}}
```

```powershell
dotnet $app --convert 'C:\Videos\clip.mp4' tool_image_sequence --options '.\artifacts\frames-options.json' --json
```

## Verification and scope

`--test productivity` checks preset sanitization, GUI-service/CLI parity, Unicode manifests, exit codes, JPEG byte-order handling, GPS removal without scan changes, malformed metadata rejection, and bounded/canceled frame export. Native frame checks use the installed FFmpeg. `--snapshot-core <folder>` covers the option, preset and properties windows for visual review.

No new package dependency is required for these features. Optional QR decoding remains deferred until product demand justifies its additional dependency and distribution footprint. Manual Ctrl+C, network-share permissions, OS drag sources and assistive-technology checks remain desktop integration gates. Previously recorded Excel ODS-to-CSV and browser SVG baseline failures are not claimed as fixed here.

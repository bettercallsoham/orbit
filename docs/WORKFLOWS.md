# Batch and export workflows

## Select and process files

Drag multiple selected files from Explorer or an editor into the wheel. Shift opens Convert, Control opens Tools, and Alt opens Actions by default. The wheel shows operations common to the whole selection. To process only part of a mixed selection, select that subset first. Missing dependencies are explained in the option description and when selected.

The Home playground also accepts multiple files. Use **1**, **2**, or **3** to switch between Convert, Tools, and Actions, then arrows and Enter to choose.

The batch window preserves input order and reports succeeded, failed, skipped and canceled inputs. **Cancel batch** stops queued work and asks running work to stop safely. Closing the batch window also cancels it. Already completed outputs stay available. **Retry failed** collects fresh options for failed inputs; successful files are not processed again. **Show output** reveals the selected result, or the first generated output when no result is selected.

Jobs use the existing bounded queue and safe output publication. All parameter dialogs finish before any selected input starts processing. Each job receives its own options snapshot. A malformed file can fail independently without stopping supported files. A missing input prevents an aggregate archive or merge from starting; those operations never silently omit members.

When converting a mixed selection to one format, inputs already in that format are reported as skipped and remain unchanged. They do not hide an otherwise useful target format from the selection.

Compression choices are shared once per file kind. Resize and PDF export choices are shared across compatible inputs. Crop, trim, split and password dialogs remain specific to each file. Folders are never recursively converted. Choosing Archive for a folder explicitly includes its contents.

## Aggregate actions

- **Archive** packs the selection into one archive. Same-name items from different folders receive distinct top-level names. Multi-item selections offer container formats, not single-stream file codecs. Packing stages local copies and may need space for both the selected data and the archive. Links are not followed. Picture recompression remains available in the existing single-file/folder archive workflow.
- **Merge PDFs** opens the existing reorder/add/remove dialog. Its approved list becomes the selection used for result accounting. The output has the pages in that order.
- **Copy Path** copies all selected absolute paths, one per line.

## Resize images

Tools → Resize accepts a pixel width/height or a percentage. With aspect ratio locked, one dimension can be zero for automatic sizing; two positive dimensions define a bounding box. Unlock aspect ratio to use exact width and height. EXIF orientation is applied before dimensions are calculated. Outputs are limited to 32,768 pixels per side and 60 million pixels.

JPEG remains opaque and uses quality 95 for image edits. PNG transparency is preserved. GIF editing requires FFmpeg when the input is animated; every frame is processed. Alpha-bearing AVIF edits fall back to PNG rather than silently discarding transparency. Outputs may use canonical JPEG/TIFF extensions for aliases such as JFIF and TIF.

## Export PDF pages

Choose PNG, JPG, WebP or TIFF and select page ranges and DPI. Blank ranges mean all pages; examples include `1-3, 5` and `8-`. DPI ranges from 36 to 600, with a default of 192 for compatibility. Rendered pages have a white background and are limited to 60 million pixels per page. Outputs retain their original page numbers, and every generated path is recorded on the job.

**Picture slides** creates a PPTX with one embedded picture per selected PDF page using installed Microsoft PowerPoint. It preserves page appearance as raster images, not editable text or shapes. Mixed page shapes fit within the deck's first-page aspect ratio. PowerPoint is required only for this output; PDF image rendering continues to use Windows' built-in PDF engine.

Existing `--convert <file> <format>` behavior remains single-file and uses default export settings. Batch CLI/preset automation is not part of these GUI workflows.

## Developer entry points

| Module | Responsibility |
|---|---|
| `FileSelection` | Ordered absolute path normalization and deduplication |
| `OperationRegistry` / `CapabilityService` | Common operations, aggregate descriptors and cached prerequisite checks |
| `BatchService` | Preflight, queue submission, per-input outcomes and aggregate accounting |
| `MainWindow.Batch` / `BatchWindow` | Shared parameter collection, progress, cancellation and retry |
| `MediaEditService` | Resize dimensions, oriented transforms and animated GIF processing |
| `PdfRenderService` / `PresentationService` | Page range/DPI rendering and picture-slide preparation |

`--test batch` exercises 100-file processing, mixed inputs, cancellation, aggregate archives/merge, resize/EXIF/alpha, page export and optional GIF/PowerPoint paths. `--snapshot-core <folder>` renders the option forms and batch result window for visual review without loading user settings. Native-engine checks require access to the installed tools. Network-share permissions, OS drag source behavior, screen readers and manual interaction remain integration checks on a supported Windows desktop.

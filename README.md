<div align="center">
  <img src="assets/foldway-256.png" alt="Foldway Logo" width="120" />
  <h1>Foldway</h1>
  <p><strong>Ultra-lightweight, zero-background-RAM, 100% local Native AOT Windows file converter.</strong></p>

  <p>
    <a href="https://github.com/mr-glemsi/Foldway/releases/latest">
      <img src="https://img.shields.io/github/v/release/mr-glemsi/Foldway?style=flat-square&color=3B82F6" alt="Latest Release" />
    </a>
    <img src="https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-0078D6?style=flat-square&logo=windows" alt="Windows 10/11 x64" />
    <img src="https://img.shields.io/badge/.NET%2010-Native%20AOT-512BD4?style=flat-square&logo=dotnet" alt=".NET 10 Native AOT" />
    <a href="LICENSE">
      <img src="https://img.shields.io/github/license/mr-glemsi/Foldway?style=flat-square&color=22C55E" alt="MIT License" />
    </a>
  </p>

  <p>
    <a href="#installation">Download</a> ·
    <a href="#preview">Preview</a> ·
    <a href="#key-features">Features</a> ·
    <a href="#supported-formats--engines">Supported Formats</a> ·
    <a href="#building-from-source">Build from Source</a>
  </p>
</div>

---

## Preview

<div align="center">
  <p><strong>Main Converter Window</strong> — AMOLED dark UI with drag-and-drop queue, live per-item format/preset controls, and batch PDF tools.</p>
  <img src="assets/main-window.png" alt="Foldway Main Window" width="880" />
</div>

<br />

<div align="center">
  <p><strong>Mini Conversion Popup</strong> — Compact, IDM-style context-menu popup with 500 ms smart threshold and one-click Open Folder.</p>
  <img src="assets/mini-popup.png" alt="Foldway Mini Popup" />
</div>

---

## Key Features

- **Native AOT Speed & Zero Background RAM:** Compiled with `.NET 10` (`PublishAot=true`, zero reflection, Source-Generated `System.Text.Json`) and `Avalonia 11`. Launches instantaneously and exits cleanly when idle — no background tray daemon eating RAM.
- **Smart Windows 11 & Classic Right-Click Integration:** Powered by a thin `C++20 / Win32` `IExplorerCommand` DLL (`~188 KB`) that injects zero .NET/GC overhead into `explorer.exe`. Reads `shell-cache.json` to filter unsupported extensions automatically, detects Windows 10 vs. Windows 11 (including the Win11 classic-menu registry override) on first run, and lets you toggle Modern and Classic menus independently in Settings.
- **500 ms Smart-Threshold Mini Popup:** Right-click conversions that finish under 500 ms skip the progress bar and pop up a compact completion toast (`file.pdf → file.docx` + **Open Folder**). Longer conversions smoothly show live progress, and mixed multi-file selections open a compact format picker.
- **Dual-Lane Parallel Queue & Hardware Acceleration:** Separate GPU lane (automatic `NVENC` / `AMF` / `QSV` probing with CPU fallback) and CPU lane (`Channel<T>`), with every external CLI process isolated inside a Win32 Job Object (`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`) so canceling or closing leaves zero orphaned processes.
- **Built-In Presets & Zero-Upload Local Privacy:** Ready-to-use profiles including **Discord <10 MB MP4**, **WhatsApp Compatible MP4**, **Web Optimized WebP (80%)**, and **PDF Compress / Split / Merge**. Everything runs 100% offline on your machine.
- **Silent In-App Updater:** Checks GitHub Releases once every 24 hours only when the main window opens (never during right-click Mini Popup invocations), showing a sleek top notification bar with inline download progress and one-click installer launch.

---

## Supported Formats & Engines

Foldway supports **86 file extensions** across 8 engines — combining zero-dependency native C# pipelines, built-in Windows APIs, and isolated CLI tools:

| Engine | Availability | Input Formats | Output Formats | Notes |
| --- | --- | --- | --- | --- |
| **Native Data** | Built-in (AOT C#) | `json`, `jsonl`, `ndjson`, `yaml`, `yml`, `csv`, `tsv`, `xml`, `toml`, `ini` | `json`, `jsonl`, `yaml`, `csv`, `tsv`, `xml`, `toml`, `ini` | Zero-reflection AST; Pretty & Compact presets |
| **Native Subtitle** | Built-in (AOT C#) | `srt`, `vtt`, `ass`, `ssa` | `srt`, `vtt`, `ass` | UTF-8 / Windows-1254 ANSI auto-detect, strips ASS tags (`{\...}`) |
| **7-Zip Archive** | Bundled (`7z.exe`) | `zip`, `7z`, `rar`, `tar`, `gz`, `bz2`, `xz`, `tgz`, `tbz2`, `txz`, `iso`, `cab`, `wim` | `zip`, `7z`, `tar`, `gz`, `bz2`, `xz`, `wim` | Fast / Balanced / Ultra presets; POSIX tar unwrap |
| **PDF & Image→PDF** | Built-in + optional `qpdf` | `pdf`, `png`, `jpg`, `jpeg`, `bmp`, `webp`, `avif`, `heic`, `heif`, `gif`, `jxl`, `jp2`, `ico`, `svg`, `tiff`, `tif` | `pdf`, `png`, `jpg` | Built-in Image→PDF & `Windows.Data.Pdf` PDF→PNG/JPG (150 DPI default, multi-page `_pages/` folder); `qpdf` for merge/split/compress |
| **libvips** | On-demand (`vips.exe`) | `png`, `jpg`, `jpeg`, `webp`, `avif`, `heic`, `heif`, `gif`, `jxl`, `jp2`, `ico`, `bmp`, `svg`, `tiff`, `tif` | `png`, `jpg`, `webp`, `avif`, `gif`, `jxl`, `jp2`, `ico`, `bmp`, `tiff` | Scale (`10–400%`), quality (`1–100`), WebP 80% preset; PDF→Image fallback |
| **FFmpeg** | On-demand (`ffmpeg.exe`) | **Video:** `mp4`, `mkv`, `mov`, `webm`, `avi`, `gif`, `flv`, `wmv`, `m4v`, `ts`, `mpeg`, `mpg`, `3gp`<br>**Audio:** `mp3`, `wav`, `flac`, `aac`, `m4a`, `ogg`, `opus`, `aiff`, `wma`, `amr`, `mka` | **Video:** `mp4`, `mkv`, `mov`, `webm`, `avi`, `gif`<br>**Audio:** `mp3`, `wav`, `flac`, `aac`, `m4a`, `ogg`, `opus`, `aiff` | Auto NVENC / AMF / QSV GPU encoding; Discord <10 MB & WhatsApp presets; audio extraction |
| **MS Office / LibreOffice** | System auto-detect / custom path | `docx`, `doc`, `rtf`, `txt`, `odt`, `html`, `htm`, `pptx`, `ppt`, `odp`, `xlsx`, `xls`, `ods`, `csv`, `pdf` | `pdf`, `docx`, `rtf`, `txt`, `odt`, `pptx`, `xlsx`, `csv` | Zero-reflection COM `IDispatch` for Word/PowerPoint/Excel; isolated batch LibreOffice fallback |
| **Pandoc** | On-demand (`pandoc.exe`) | `txt`, `md`, `markdown`, `html`, `htm`, `docx`, `odt`, `rtf`, `epub`, `tex`, `latex`, `rst`, `org` | `txt`, `md`, `html`, `docx`, `odt`, `rtf`, `epub`, `tex`, `rst`, `org` | Document & e-book conversion |

---

## On-Demand Modular Engines

To keep the installer at **~13 MB**, Foldway ships only the Native AOT app, built-in C# converters, C++20 Explorer shell extension, and `7-Zip`. Heavy third-party CLI engines (`FFmpeg`, `libvips`, `Pandoc`, `qpdf`) are downloaded on demand:

1. Open the **Engines** tab (or click any missing format in the right-click menu to trigger **One-Click Download & Convert**).
2. Foldway reads [`manifests/engines.json`](manifests/engines.json), downloads the official upstream archive with live progress and cancellation, verifies its **SHA256 checksum**, and extracts it atomically into `%LOCALAPPDATA%\Foldway\engines\<engineId>\`.
3. Already have `ffmpeg.exe`, `vips.exe`, `pandoc.exe`, `qpdf.exe`, or `soffice.exe` installed? Point Foldway directly to your own binary using the per-engine custom `.exe` path selector.

---

## Installation

1. Download **`Foldway-Setup-x64.exe`** from the [Latest Release](https://github.com/mr-glemsi/Foldway/releases/latest).
2. *(Optional)* Verify the SHA256 checksum against **`Foldway-Setup-x64.exe.sha256`**:
   ```powershell
   Get-FileHash .\Foldway-Setup-x64.exe -Algorithm SHA256
   ```
3. Run the installer. It installs Foldway, bundles the Win11 Sparse Package & Classic Explorer shell extension, and performs complete context-menu cleanup on uninstall.

---

## Localization

Foldway detects your Windows UI language automatically and ships with **8 languages** stored as flat JSON key-value files in [`locales/`](locales/):

`en` (English) · `tr` (Türkçe) · `de` (Deutsch) · `es` (Español) · `fr` (Français) · `pt` (Português) · `ru` (Русский) · `zh` (中文)

To contribute a new language:
1. Copy [`locales/en.json`](locales/en.json) to `locales/<code>.json` and translate the values while keeping all `{0}`/`{1}` format placeholders intact.
2. Run `dotnet test Foldway.sln -c Release` to verify 100% key and placeholder parity via `LocalizationTests`.
3. Open a Pull Request.

---

## Building from Source

### Prerequisites
- Windows 10 or Windows 11 (`x64`)
- [.NET 10 SDK](https://dotnet.microsoft.com/) with Desktop C++ build tools (required for Native AOT)
- *(Optional, for Shell Extension DLL)* Visual Studio C++20 toolchain + CMake
- *(Optional, for Installer)* [Inno Setup 7](https://jrsoftware.org/isinfo.php) + Windows 10/11 SDK (`makeappx.exe`, `signtool.exe`)

### Build, Test & Native AOT Publish

```powershell
# Restore & build the solution
dotnet build Foldway.sln -c Release

# Run all unit and integration tests
dotnet test Foldway.sln -c Release

# Publish Native AOT single-folder win-x64 release
dotnet publish src/Foldway.App/Foldway.App.csproj -c Release -r win-x64 -o publish/win-x64
```

### Build the C++20 Explorer Shell Extension & Inno Setup Installer

```powershell
# Build Foldway.ShellExtension.dll (x64 Release)
cmake -S src/Foldway.ShellExtension -B src/Foldway.ShellExtension/build -A x64
cmake --build src/Foldway.ShellExtension/build --config Release

# Build Foldway-Setup-x64.exe + SHA256 checksum
powershell -ExecutionPolicy Bypass -File installer/build-installer.ps1 -SignSparse
```

---

## License

Foldway is open-source software licensed under the [MIT License](LICENSE). Third-party external engines (`FFmpeg`, `libvips`, `Pandoc`, `qpdf`, `7-Zip`) are invoked strictly as isolated external processes and remain subject to their respective upstream licenses.

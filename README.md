<div align="center">
  <img src="assets/foldway-256.png" alt="Foldway" width="112" />
  <h1>Foldway</h1>
  <p>Lightweight local file converter for Windows.</p>

  <p>
    <a href="https://github.com/mr-glemsi/Foldway/releases/latest">
      <img src="https://img.shields.io/github/v/release/mr-glemsi/Foldway?style=flat-square&color=3B82F6" alt="Latest Release" />
    </a>
    <img src="https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-0078D6?style=flat-square" alt="Windows 10/11 x64" />
    <img src="https://img.shields.io/badge/.NET-Native%20AOT-512BD4?style=flat-square" alt=".NET Native AOT" />
    <a href="LICENSE">
      <img src="https://img.shields.io/github/license/mr-glemsi/Foldway?style=flat-square&color=22C55E" alt="MIT License" />
    </a>
  </p>

  <p>
    <a href="#installation">Download</a> ·
    <a href="#preview">Preview</a> ·
    <a href="#features">Features</a> ·
    <a href="#supported-formats">Supported Formats</a> ·
    <a href="#building-from-source">Build from Source</a>
  </p>
</div>

---

## Preview

<div align="center">
  <img src="assets/main-window.png" alt="Foldway main window" width="860" />
  <p><sub>Main converter window</sub></p>
</div>

<br />

<div align="center">
  <img src="assets/mini-popup.png" alt="Foldway context menu popup" />
  <p><sub>Context menu conversion popup</sub></p>
</div>

---

## Features

- **Local & offline:** All conversions run directly on your machine with no uploads or accounts.
- **Native desktop build:** Built with .NET 10 Native AOT and Avalonia for fast startup and low resource usage. Closes completely when not in use.
- **Explorer right-click menu:** Supports both the modern Windows 11 menu and the classic context menu. Only appears for supported file types and adapts automatically on first launch.
- **Quick popup workflow:** Right-click conversions finish quietly for fast jobs or show a compact progress popup with an **Open Folder** shortcut. Selecting mixed file types opens a format picker.
- **Hardware-accelerated media:** Automatically detects NVIDIA NVENC, AMD AMF, and Intel QSV encoders for video conversion with CPU fallback.
- **Built-in presets:** Ready-to-use targets for Discord video size limits, WhatsApp-compatible MP4, web-optimized WebP, and PDF compression, splitting, and merging.
- **In-app updates:** Checks GitHub Releases periodically when the main window opens and downloads updates directly inside the app.

---

## Supported Formats

| Category | Engine | Input | Output |
| --- | --- | --- | --- |
| **Data** | Built-in | `json`, `jsonl`, `ndjson`, `yaml`, `yml`, `csv`, `tsv`, `xml`, `toml`, `ini` | `json`, `jsonl`, `yaml`, `csv`, `tsv`, `xml`, `toml`, `ini` |
| **Subtitles** | Built-in | `srt`, `vtt`, `ass`, `ssa` | `srt`, `vtt`, `ass` |
| **Archives** | 7-Zip | `zip`, `7z`, `rar`, `tar`, `gz`, `bz2`, `xz`, `tgz`, `tbz2`, `txz`, `iso`, `cab`, `wim` | `zip`, `7z`, `tar`, `gz`, `bz2`, `xz`, `wim` |
| **PDF** | Built-in & qpdf | `pdf`, `png`, `jpg`, `jpeg`, `bmp`, `webp`, `avif`, `heic`, `heif`, `gif`, `jxl`, `jp2`, `ico`, `svg`, `tiff`, `tif` | `pdf`, `png`, `jpg` |
| **Images** | libvips | `png`, `jpg`, `jpeg`, `webp`, `avif`, `heic`, `heif`, `gif`, `jxl`, `jp2`, `ico`, `bmp`, `svg`, `tiff`, `tif` | `png`, `jpg`, `webp`, `avif`, `gif`, `jxl`, `jp2`, `ico`, `bmp`, `tiff` |
| **Video** | FFmpeg | `mp4`, `mkv`, `mov`, `webm`, `avi`, `gif`, `flv`, `wmv`, `m4v`, `ts`, `mpeg`, `mpg`, `3gp` | `mp4`, `mkv`, `mov`, `webm`, `avi`, `gif` |
| **Audio** | FFmpeg | `mp3`, `wav`, `flac`, `aac`, `m4a`, `ogg`, `opus`, `aiff`, `wma`, `amr`, `mka` | `mp3`, `wav`, `flac`, `aac`, `m4a`, `ogg`, `opus`, `aiff` |
| **Office** | MS Office / LibreOffice | `docx`, `doc`, `rtf`, `txt`, `odt`, `html`, `htm`, `pptx`, `ppt`, `ppsx`, `pps`, `pptm`, `ppsm`, `odp`, `xlsx`, `xls`, `ods`, `csv`, `pdf` | `pdf`, `docx`, `rtf`, `txt`, `odt`, `pptx`, `ppsx`, `odp`, `xlsx`, `csv` |
| **Documents** | Pandoc | `txt`, `md`, `markdown`, `html`, `htm`, `docx`, `odt`, `rtf`, `epub`, `tex`, `latex`, `rst`, `org` | `txt`, `md`, `html`, `docx`, `odt`, `rtf`, `epub`, `tex`, `rst`, `org` |

---

## Modular Engines

Foldway keeps its installer small by downloading optional external tools (`FFmpeg`, `libvips`, `Pandoc`, `qpdf`) only when needed. Downloads are fetched from [`manifests/engines.json`](manifests/engines.json) and verified with SHA256 before extraction.

If you already have any of these tools installed, you can point Foldway to your existing executable from the **Engines** tab.

---

## Installation

1. Download **`Foldway-Setup-x64.exe`** from the [Latest Release](https://github.com/mr-glemsi/Foldway/releases/latest).
2. Run the installer on Windows 10 or Windows 11 (`x64`).

To verify the download checksum:

```powershell
Get-FileHash .\Foldway-Setup-x64.exe -Algorithm SHA256
```

---

## Localization

Foldway follows your Windows display language automatically and includes 8 languages under [`locales/`](locales/):

`en` · `tr` · `de` · `es` · `fr` · `pt` · `ru` · `zh`

To add a language, copy [`locales/en.json`](locales/en.json) to `locales/<code>.json`, translate the values while preserving placeholders like `{0}`, run `dotnet test Foldway.sln -c Release`, and open a pull request.

---

## Building from Source

Requires Windows 10/11 (`x64`), [.NET 10 SDK](https://dotnet.microsoft.com/), and Visual Studio C++ build tools.

```powershell
# Build and run tests
dotnet build Foldway.sln -c Release
dotnet test Foldway.sln -c Release

# Publish Native AOT release
dotnet publish src/Foldway.App/Foldway.App.csproj -c Release -r win-x64 -o publish/win-x64
```

To build the C++ shell extension and Inno Setup installer:

```powershell
cmake -S src/Foldway.ShellExtension -B src/Foldway.ShellExtension/build -A x64
cmake --build src/Foldway.ShellExtension/build --config Release
powershell -ExecutionPolicy Bypass -File installer/build-installer.ps1 -SignSparse
```

---

## License

MIT License. See [LICENSE](LICENSE) for details.

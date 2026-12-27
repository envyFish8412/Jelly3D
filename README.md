![Jelly3D 3D Depth Parallax Demo](docs/demo.gif)

# Jelly3D

**A native Windows desktop photo viewer that turns ordinary 2D photos into interactive 3D depth-parallax views.**

**[Try the Live Web Demo](https://jelly3d.pages.dev/)** · **[Download Windows Release](https://github.com/envyFish8412/Jelly3D/releases)**

Jelly3D estimates a depth map for each photo with a local AI model, then renders a real-time parallax effect on the GPU: as you move the mouse (or the view shifts), nearer parts of the image move differently from farther ones, giving a flat picture a sense of depth. Everything runs on your own machine. No photo is ever uploaded to a cloud service.

Built with **C# (.NET 10)**, **Avalonia UI 11**, and **SkiaSharp**.

## Features

- **Local AI depth estimation.** Runs **Depth Anything V2 Small** locally through **ONNX Runtime with DirectML**, which hardware-accelerates inference on NVIDIA, AMD, and Intel GPUs and automatically falls back to the CPU if DirectML is unavailable. Inference is 100% local.
- **Real-time GPU parallax rendering.** A custom **SkSL** shader (`SKRuntimeEffect`) performs ray-marched parallax (a 32-step ray march followed by a 6-step binary search refinement, with bilinear sampling of the final color) directly on Avalonia's Skia GPU pipeline. Per-pixel PNG transparency is preserved, so transparent areas show through.
- **Depth caching.** Computed depth maps are cached on disk (`%LOCALAPPDATA%\Jelly3D\cache`), so reopening a photo does not require running the model again.
- **Thumbnail gallery.** Browse a folder of images from a thumbnail gallery and switch between photos quickly.
- **EXIF handling.** Reads EXIF orientation so photos from cameras and phones display the right way up.
- **Customizable keyboard shortcuts.** Rebind shortcuts from the settings window.
- **Native Windows integration.** Paste images or files straight from the clipboard, drag and drop files onto the window, open images passed on the command line (for example via Explorer's *Open with*), register Jelly3D as an *Open with* option, use native Windows context menus, and reveal files in Explorer.
- **Bilingual UI.** English and Chinese interface strings.

## Architecture

The solution (`Jelly3D.slnx`) is split into four projects:

| Project | Responsibility |
| --- | --- |
| `Jelly3D.Core` | Platform-agnostic logic: app paths, depth-map processing and caching, EXIF parsing, gallery and library data, settings and shortcuts, localization, and platform service interfaces. |
| `Jelly3D.AI` | Depth estimation with ONNX Runtime + DirectML (Depth Anything V2 Small), including image preprocessing and automatic CPU fallback. |
| `Jelly3D.Platform.Windows` | Windows-specific services: WIC image decoding, clipboard access, native context menus, Recycle Bin / Explorer file operations, and *Open with* registration. |
| `Jelly3D.Desktop` | The Avalonia desktop application: main window, gallery, settings, thumbnail service, and the SkSL parallax renderer. |

```
Jelly3D/
├── Jelly3D.slnx
├── assets/
│   ├── strings.json          # UI localization (en / zh)
│   └── models/               # place depth_anything_v2_small.onnx here (not tracked by Git)
└── src/
    ├── Jelly3D.Core/
    ├── Jelly3D.AI/
    ├── Jelly3D.Platform.Windows/
    └── Jelly3D.Desktop/
```

## Getting Started

### Requirements

- Windows 10 or 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- A DirectX 12 capable GPU is recommended for DirectML acceleration (optional; the CPU fallback works without one)

### 1. Clone the repository

```bash
git clone https://github.com/envyFish8412/Jelly3D.git
cd Jelly3D
```

### 2. Model setup

The depth model is about 99 MB and is **excluded from Git** via `.gitignore` (`assets/models/*.onnx`), so it has to be added manually:

1. Download the full-precision ONNX export of Depth Anything V2 Small, for example `onnx/model.onnx` from [onnx-community/depth-anything-v2-small](https://huggingface.co/onnx-community/depth-anything-v2-small) on Hugging Face (Apache-2.0).
2. Rename it to `depth_anything_v2_small.onnx`.
3. Place it at:

```
assets/models/depth_anything_v2_small.onnx
```

The build copies the model into the output folder automatically when it exists. Without it, the app still starts but reports the model as missing and cannot compute depth.

### 3. Build and run

```bash
dotnet build
dotnet run --project src/Jelly3D.Desktop
```

To open a specific image or folder on launch:

```bash
dotnet run --project src/Jelly3D.Desktop -- "C:\path\to\photo.jpg"
```

## License

This project is licensed under the [MIT License](LICENSE).

Depth Anything V2 Small is a separate third-party model released under the Apache-2.0 license; its weights are not distributed with this repository.

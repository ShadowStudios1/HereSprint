<picture><img src="app/brand.png" alt="HereSprint icon" width="72" height="72"></picture>

# HereSprint

Run local AI on Windows. Find a model that fits your hardware, chat with it, and work on files in a project you choose.

[![Release](https://img.shields.io/github/v/release/ShadowStudios1/HereSprint)](https://github.com/ShadowStudios1/HereSprint/releases/latest)
[![Platform](https://img.shields.io/badge/Windows-x64-2376bd)](https://github.com/ShadowStudios1/HereSprint/releases/latest)
[![License](https://img.shields.io/badge/license-MIT-47a376)](LICENSE)
[![Contributions welcome](https://img.shields.io/badge/contributions-welcome-6048b3)](CONTRIBUTING.md)

[**Download HereSprint**](https://github.com/ShadowStudios1/HereSprint/releases/latest) · [User guide](docs/USER_GUIDE.md) · [Contribute](CONTRIBUTING.md)

## See it in action

Screenshots show demo data in the app.

![HereSprint chat showing a formatted local model reply and generation metrics](docs/screenshots/chat.png)

<details>
<summary>First launch and performance</summary>

![First-launch window with hardware-based recommendations](docs/screenshots/setup.png)

![Performance screen showing the active backend and engine settings](docs/screenshots/performance.png)

</details>

## What you can do

- **Find a model** with live Hugging Face search, GGUF size checks, and hardware-fit estimates before downloading.
- **Chat locally** with Markdown, copyable code, a collapsible model reasoning panel, and reply speed metrics.
- **Continue a capped reply** in the same message with checks for malformed output and interrupted tables.
- **Work on a project** with local list, read, and file editing tools. Choose read-only, review each edit, or apply edits automatically in the selected folder.
- **Personalize characters and agents** with profile pictures, a separate character chat view, and automatic character memory checkpoints.
- **Protect local profile data** with an app password and optional Windows Hello. HereSprint encrypts chats, settings, profile pictures, and logs when the app lock is enabled.
- **Tune performance** with CPU, Vulkan, or optional NVIDIA CUDA, plus Eco, Balanced, Performance, and Quality profiles.
- **Pick reasoning effort** with a slider for supported models, and receive new versions automatically with checksum-verified background downloads and a one-click installer.

## Install

Download the Windows x64 setup file from [the latest release](https://github.com/ShadowStudios1/HereSprint/releases/latest). Setup installs for the current user and adds a Start menu shortcut. The portable ZIP contains the same app. Use `--portable` to keep its data beside the executable.

The first launch checks your hardware and offers recommended engine settings. Model weights download separately. A compatible small GGUF can run on the CPU. Larger models and longer conversations depend on available memory, drivers, and the model.

The uninstaller lets you keep local data, remove it, or select individual downloaded models to delete. Imported files stay at their original paths.

## Build and contribute

HereSprint uses React and WebView2 for the interface, .NET and SQLite for the Windows host, and llama.cpp for inference.

```powershell
.\scripts\build.ps1 -Portable
```

Contributions are highly encouraged. Feature ideas, issue reports, documentation fixes, and benchmarks from different hardware are all useful. See the [contribution guide](CONTRIBUTING.md), [build instructions](docs/BUILD_GUIDE.md), and [third-party notices](docs/THIRD_PARTY.md).

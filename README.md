# HereSprint

HereSprint is a Windows desktop app for running and chatting with local language models. The setup wizard checks your PC, recommends GGUF downloads, and opens chat after the first selected model loads.

## Install

Open the Windows x64 setup executable in `release/`. Setup installs per user and creates a Start menu shortcut. Windows 11 x64 was used for verification. Windows 10 22H2 x64 is a target and has not been exercised on a separate machine. The portable ZIP contains the same app. To keep portable data next to the executable, launch it with `--portable` from a writable folder.

On first launch, choose one or more models. The starter model is useful on PCs without a dedicated graphics card. The library can also search Hugging Face or import a single-file GGUF you already have. Model weights are downloaded separately from setup.

## Source

- `app/` contains the React interface, styles, and native bridge.
- `native/` contains the Windows host, inference manager, recommendations, downloads, and SQLite storage.
- `installer/` and `scripts/` contain the reproducible distribution workflow.
- `docs/` contains the architecture, hardware findings, benchmarks, and user guidance.

Build with [scripts/build.ps1](scripts/build.ps1). Build tools and model test data are kept under ignored paths. A developer build needs .NET 10, Node 22, and the tools bundled with current Windows. End users install the packaged build.

See [build instructions](docs/BUILD_GUIDE.md), [measured performance](docs/BENCHMARK_RESULTS.md), and [release coverage](docs/TESTING.md).

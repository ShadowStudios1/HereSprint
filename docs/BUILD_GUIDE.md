# Build guide

Run this from the project root in PowerShell.

```powershell
./scripts/build.ps1 -Portable
```

Requirements are Node 22+, .NET 10 SDK, Git, and Windows `curl.exe` and `tar.exe`. The build fetches pinned llama.cpp and NSIS archives and checks their SHA-256 values. Microsoft prerequisites are verified with Authenticode. The app is published self-contained for Windows x64. Setup checks for Edge WebView2 and the VC++ runtime. Initial prerequisite installation may need internet access and Windows permission.

The build script reads `InformationalVersion` (falling back to `Version`) from `native/HereSprint.csproj`, writes artifacts into `release/v<version>/`, and updates `SHA256SUMS.txt` for the setup executable and optional portable ZIP. The archive and setup are unsigned application artifacts. Keep the installer and expected checksum together when sharing.

`-IncludeCuda` adds the upstream CUDA 12.4 executable and libraries to the setup payload. The ordinary installer is smaller and can download CUDA from Settings on a compatible NVIDIA system. Setup does not include weights.

The self-test command accepts an existing directory of the pinned test GGUF files and an absolute JSON report path.

```powershell
& ./HereSprint.exe --self-test 'C:\path\to\test-models' 'C:\path\to\test-report.json'
```

For a clean test profile, launch with `--data-dir <directory>`. Setup's internal `/S /VERIFY /D=<directory>` mode extracts the normal payload without registering shortcuts or Windows prerequisites. Use it only for an isolated packaging test on a machine with the runtime prerequisites already installed.

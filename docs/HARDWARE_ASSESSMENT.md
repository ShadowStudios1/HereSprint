# Hardware assessment

Read-only measurements of the Acer Aspire A715-76G on December 21, 2026.

| Item | Observed |
|---|---|
| Windows | Windows 11 Home Single Language x64, build 26300 |
| Processor | Intel Core i5-12450H, 8 physical cores and 12 logical processors |
| CPU target | Alder Lake hybrid. The upstream CPU bundle offers several native kernels and selects a compatible build at runtime. |
| System RAM | 16 GiB installed, 15.7 GiB visible to Windows, one DDR4-3200 module |
| GPU | NVIDIA GeForce RTX 3050 Laptop GPU, 4,096 MiB dedicated VRAM, compute capability 8.6, driver 621.01 |
| Other graphics | Intel UHD Graphics, detected as a Vulkan device using shared system memory |
| Disk | WD PC SN740 NVMe SSD, 512 GB nominal, about 253 GiB free during assessment |
| Host tooling | Node 22, .NET SDK 10.0.201, Git, Python 3.12, WebView2 Evergreen |
| Power plan | Acer OEM plan |

The discrete GPU reported approximately 3.3–3.7 GiB free across samples. System RAM available during testing was about 7–8 GiB. These are snapshots. The app refreshes memory availability before loading a model.

A 9B Q4 model on the short list occupies about 5.3 GiB on disk, before runtime allocations. It needs a CPU/GPU split on this machine. Shared graphics memory consumes the same system RAM that hosts CPU layers. HereSprint prioritizes the discrete card for larger workloads and exposes other devices in Settings.

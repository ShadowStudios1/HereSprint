# Local benchmark

Machine: i5-12450H, RTX 3050 Laptop GPU with 4 GiB VRAM, Intel UHD Graphics, 16 GiB system RAM. Upstream runtime build b13580. Timings are single-run samples, with a 1,536-token context and a 96-token output cap.

| Model | Backend | Generation | Prompt | First token |
|---|---|---:|---:|---:|
| Qwen 3.5 0.8B Q4_K_M | CPU, 6 threads | 24.1 tok/s | 208.8 tok/s | 0.21 s |
| Qwen 3.5 0.8B Q4_K_M | Vulkan, RTX 3050 | 50.6 tok/s | 13.4 tok/s | 3.22 s |

The Vulkan run had a slower first prompt and faster sustained generation. An earlier dev run measured 30.0 tok/s on CPU and 36.4 tok/s on Vulkan. The default Balanced profile prefers CPU for small models when host memory is available. The local benchmark can update the automatic choice for a model based on measured reply latency and generation speed.

## Upstream runtime check

Using the same 0.8B fixture directly with `llama-bench`, six CPU threads, a 48-token prompt, 32 generated tokens, and one repetition.

| Devices | GPU layers requested | Prompt | Generation |
|---|---:|---:|---:|
| CPU | 0 | 214.62 tok/s | 19.84 tok/s |
| CPU and RTX 3050 | 8 | 111.36 tok/s | 34.56 tok/s |
| CPU and Intel UHD | 8 | 96.75 tok/s | 25.84 tok/s |
| CPU, RTX 3050 and Intel UHD | 8 | 142.40 tok/s | 24.17 tok/s |

All four runtime checks completed. The tests used a small model, so their speeds do not predict 8B or 9B performance. The standalone measurements use a different prompt and length from the desktop check.

The 9B and CUDA package downloads stalled even after resuming and trying alternate transfers, so 9B load and CUDA execution remain unverified. No benchmark against Ollama or LM Studio has been run.

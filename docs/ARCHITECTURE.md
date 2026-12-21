# Architecture

The app is a self-contained .NET Windows Forms executable hosting a bundled React UI in Edge WebView2. This stack compiles with the available Windows SDK installation, uses the Windows web runtime, and lets the app keep inference out of the main process.

The frontend talks to the host through structured WebView2 messages. The host implements the model inventory, chat storage, downloads, first-launch assessment, inference, and benchmarks. Status and token deltas stream to the frontend. The app opens no network server of its own for the frontend.

llama.cpp runs as a child worker with one active chat slot. It starts on IPv4 loopback with a random API key and a port chosen for each launch. The child process belongs to a Windows Job Object. Closing the app releases the model and terminates its worker. Switching models unloads the old model first.

- **CPU** is bundled with the upstream dynamic CPU kernels and memory mapping.
- **Vulkan** is bundled to cover compatible Intel, AMD, and NVIDIA devices. The user can request several Vulkan devices. The layer-split backend decides placement.
- **CUDA** uses a separately downloaded pinned CUDA 12.4 package, or an optional CUDA-inclusive installer build. The current driver must expose a usable CUDA device.
- **Recovery** lowers context and batch settings, increases memory headroom, then tries CPU when a compatible graphics runtime cannot start. The host reports recovery and preserves committed conversations.
- **Context** is sized per model attempt. The app formats and tokenizes prompts in the worker and removes oldest exchanges when needed to fit the answer budget.
- **Storage** uses SQLite WAL for chats, notes, settings, jobs, and measurements. Weights remain outside SQLite and outside the setup.
- **Memory** uses SQLite FTS. General assistant notes are separate from character notes. A character can recall relevant messages from its own prior chats, with recent user messages as a fallback. Character notes and chat recall use the profile ID for isolation. Past-chat recall can be disabled per character.

[llama.cpp release](https://github.com/ggml-org/llama.cpp/releases/tag/b13580) · [Server endpoints and flags](https://github.com/ggml-org/llama.cpp/blob/b13580/tools/server/README.md) · [Layer splitting](https://github.com/ggml-org/llama.cpp/blob/master/docs/multi-gpu.md)

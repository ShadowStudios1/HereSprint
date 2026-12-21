# Verification coverage

- Confirmed the final Windows x64 setup extracts its payload in an isolated folder. Ran the application's self-test from that installed copy.
- Opened HereSprint on Windows 11 and inspected first launch, detected adapters, model recommendation, selection controls, downloads, and chat.
- Started a Qwen 3.5 0.8B download with a partial local file. The desktop app fetched the remaining bytes, verified the complete checksum, loaded the model, and switched to chat.
- Sent a real prompt from the chat composer and observed the streamed local reply.
- The self-test passed on CPU and RTX Vulkan, including SQLite reopen, text-memory lookup, and conversation branching.
- Ran the upstream runtime with partial offload to the RTX 3050, Intel UHD, and both GPUs.
- Results and gaps are documented in [BENCHMARK_RESULTS.md](BENCHMARK_RESULTS.md).

This is an unsigned build. The isolated test does not exercise machine-wide prerequisite installs, SmartScreen behavior on a fresh PC, or third-party driver compatibility.

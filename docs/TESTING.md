# Verification coverage

## 0.2 release

- Installed the Windows x64 package in an isolated folder and ran the feature checks from the installed executable.
- Queried the live Hugging Face catalog, checked twelve publisher-labeled uncensored results for the test search, and resolved 22 checksum-backed GGUF variants from the Qwen 3.5 0.8B repository.
- Verified character greetings, memory after reopening the database, isolation between two characters, prior-chat recall opt-out, and removal of deleted conversations from recall.
- Opened the live library and Characters editor in the desktop interface. The file picker reports when a repository has no verifiable single-file GGUF choices.

## Base application

- Confirmed the final Windows x64 setup extracts its payload in an isolated folder. Ran the application's self-test from that installed copy.
- Opened HereSprint on Windows 11 and inspected first launch, detected adapters, model recommendation, selection controls, downloads, and chat.
- Started a Qwen 3.5 0.8B download with a partial local file. The desktop app fetched the remaining bytes, verified the complete checksum, loaded the model, and switched to chat.
- Sent a real prompt from the chat composer and observed the streamed local reply.
- The self-test passed on CPU and RTX Vulkan, including SQLite reopen, text-memory lookup, and conversation branching.
- Ran the upstream runtime with partial offload to the RTX 3050, Intel UHD, and both GPUs.
- Results and gaps are documented in [BENCHMARK_RESULTS.md](BENCHMARK_RESULTS.md).

This is an unsigned build. The isolated test does not exercise machine-wide prerequisite installs, SmartScreen behavior on a fresh PC, or third-party driver compatibility.

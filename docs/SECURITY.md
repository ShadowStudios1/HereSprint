# Security and privacy

The application does not require an account or cloud inference. It sends a model query or download request only when the user uses discovery or installs a model. Optional CUDA setup contacts GitHub for pinned public release archives. On-device prompts and saved chat data are not sent to those sources.

Worker HTTP is IPv4 loopback only, authenticated with an ephemeral random key. The renderer has no direct network access, never receives the worker key, and loads only app-owned local assets. Navigation, permissions, external content, and arbitrary commands are blocked in the web view. Native source links open trusted provider URLs in the system browser.

Model filenames and checksums are taken from public repository metadata. Downloads are revision-pinned and verified before publishing the local model file. Import verifies the GGUF header. The application never executes repository descriptions or scripts. Model loading still depends on the safety and compatibility of the upstream native parser.

The SQLite file stores conversations, notes, metadata, and preferences unencrypted under the user's profile. It is protected by the Windows account and file permissions. Logs contain failure summaries and are available locally in Settings. Third-party prerequisites and models are distributed under their own terms.

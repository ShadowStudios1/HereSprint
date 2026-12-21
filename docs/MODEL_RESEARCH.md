# Model research and compatibility

The onboarding catalog contains pinned public GGUF files verified against their Hugging Face repository trees. The online library can search recently updated, popular, or trending GGUF repositories. It resolves revisions before download, filters out split files and multimodal projector assets, and reads sizes and LFS checksums. Users can open the source card to review terms.

| Model | Quantization | Download | Use |
|---|---|---|---|
| Qwen 3.5 0.8B | Q4_K_M | 508 MiB | Smallest tested chat option |
| Qwen 3.5 4B | Q4_K_M | 2.55 GiB | Everyday assistant if the machine has room |
| Qwen 3.5 9B | Q4_K_M | 5.29 GiB | Larger option for hybrid inference on this PC |
| Huihui Qwen 3.5 4B abliterated | Q4_K_M | 2.52 GiB | Community model, labeled uncensored based on its source |
| Gemma 4 E4B | Q4_K_M | 4.64 GiB | Alternate general model |

Q4_K_M is a practical starting point for weight quality and storage. Ratings use file size, available storage, available system memory, reported discrete GPU budget, and context headroom. They are estimates. A verified download is separate from a successful runtime load. A recent model file can still use an unsupported architecture or template. Skip gated models in the in-app downloader. Approved files can be imported through the native picker.

[Qwen release notes](https://github.com/AlibabaCloud-Official/Qwen3.6) · [Qwen 0.8B GGUF](https://huggingface.co/unsloth/Qwen3.5-0.8B-GGUF) · [Qwen 4B GGUF](https://huggingface.co/unsloth/Qwen3.5-4B-GGUF) · [Qwen 9B GGUF](https://huggingface.co/unsloth/Qwen3.5-9B-GGUF) · [Huihui GGUF](https://huggingface.co/mradermacher/Huihui-Qwen3.5-4B-abliterated-GGUF) · [Gemma GGUF](https://huggingface.co/unsloth/gemma-4-E4B-it-GGUF)

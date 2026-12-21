# User guide

## First run

1. Open HereSprint and let it check your hardware.
2. Pick the recommended model, try the smaller Fast start option, or select several.
3. Select **Install selected**. The first model to finish is checked and loaded, then chat opens. Additional downloads stay queued.
4. Use the model picker below the chat box to switch. Enter sends your message and Shift+Enter inserts a line break.

Open **Model library → Hugging Face** to see live results. Search by model name, filter to **Uncensored** or **Standard**, or paste a repository link. **Choose GGUF** shows individual quantizations, exact filenames, download sizes, and hardware-fit estimates. Select one or more files and choose **Install selected**. Uncensored labels reflect repository names and publisher tags. Downloads can pause and resume, and the app checks size and SHA-256 before putting a file into the installed inventory. After a restart, any interrupted job is paused until resumed.

## Characters

Open **Characters → New character** and enter a name and personality. An optional greeting appears at the start of each new chat. Choose **Start chat** and select any installed model. A character can bring relevant details from their previous chats into a new conversation, and you can pin details from a chat or add them through that character's **Memory** page. To use saved notes alone, edit the character and turn off recall of past chats.

Each character's notes and conversation recall are scoped to that character. The **Memory** item in the main sidebar is the general assistant's separate memory. Deleting a character removes their saved notes while keeping their old conversations.

## Performance and accessibility

Choose **Settings → Performance mode → Performance** to prioritize GPU offload. The next reply uses the updated engine settings. Performance mode uses a shorter automatic context for hybrid loads, and recovery can retry with more VRAM headroom or use CPU. Prompt-lookup acceleration is an optional experiment for a compatible discrete GPU. The speed gain depends on the model, hardware, and prompt.

Replies format Markdown as they stream. The conversation stays where you are reading unless you choose **Jump to latest**. Completed replies show measured generation speed, token count, first-text latency, total time, and backend. GPU layer counts appear when reported by the engine.

**Model library → Recommended for this PC** includes a dedicated uncensored section and checks for recently updated Hugging Face GGUF files that fit the detected memory and storage. Curated choices are still available when the live catalog is unavailable.

The default profile is Balanced. **Performance** shows detected hardware, engine details, and the last measured speed. Run **Compare backends** for a local timing using the same prompt on each detected backend. The results can inform automatic backend choice for small models in Balanced mode. Manual controls are under **Settings**. Choose a smaller model or context if the app reports limited resources.

Use Tab and Shift+Tab to move through controls. Ctrl+N opens a new chat. Light theme and a reduced-motion override are in Settings.

## Local data

Chats and saved memories are kept in `%LOCALAPPDATA%\HereSprint\Data`. Export a chat to Markdown from its toolbar or back up the database in Settings. Model weights are large separate files and are excluded from the database backup. Imported GGUF files stay in the location you chose. Removing an imported model removes its library entry only. The uninstaller leaves your data folder available for reinstall or manual backup.

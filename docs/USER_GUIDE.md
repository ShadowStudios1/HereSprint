# User guide

## First run

1. Open HereSprint and let it check your hardware.
2. Pick the recommended model, try the smaller Fast start option, or select several.
3. Select **Install selected**. The first model to finish is checked and loaded, then chat opens. Additional downloads stay queued.
4. Use the model picker below the chat box to switch. Enter sends your message and Shift+Enter inserts a line break.

Open **Model library → Hugging Face** to see live results. Search by model name or filter to **Uncensored** or **Standard**. Search results include repositories with at least one verified single-file GGUF that fits the detected memory and storage estimate. **Choose GGUF** opens the fitted variants and their exact sizes. Paste a repository link to check that repository directly. Select one or more files and choose **Install selected**. Uncensored labels reflect repository names and publisher tags. Downloads can pause and resume, and the app checks size and SHA-256 before putting a file into the installed inventory. After a restart, any interrupted job is paused until resumed.

Large model downloads can use eight concurrent HTTP ranges when supported by the provider and there is room to assemble the file. Pausing keeps the completed bytes. HereSprint checks the assembled model against the publisher's checksum before installing it. Minimizing or switching away from the app does not change the download schedule. Keep HereSprint running to continue downloading.

## Workspace Agent

Open **Agent** below **Chat**. Choose a project folder and an installed model in the composer. **Review edits** lets the model propose new or updated files. Review the contents and select **Create file** or **Apply edit** to save the change. Approval also creates any parent folders shown in the review. **Read only** allows listing and reading supported project files. Expand the activity under each message to see tool results. The reply lists the files the app saved. Use **New chat** to clear the conversation and its context.

Agent works by asking the local model for structured actions. A model with no native tool interface can still use the actions if it follows that format. Results depend on the model. Runs are limited to ten steps and local file tools.

Choose **Apply project edits automatically** to save supported file changes inside the selected folder without a prompt for each edit. The Agent chat reports saved files as they are written. Switching to another folder resets access to **Review edits**.

Completed and interrupted Agent turns appear under **Recent chats** with an **Agent** tag. Select a tagged conversation to reopen it, including its tool activity and saved-file records. Reopening a project starts in **Review edits**.

Hover over a recent conversation or tab into its row to reveal Rename and Delete. Fenced code in chat and Agent answers has syntax coloring and its own **Copy code** button.

## Characters

Open **Characters → New character** and enter a name and personality. An optional greeting appears at the start of each new chat. Choose **Start chat** and select any installed model. A character can bring relevant details from their previous chats into a new conversation, and you can pin details from a chat or add them through that character's **Memory** page. To use saved notes alone, edit the character and turn off recall of past chats.

Each character's notes and conversation recall are scoped to that character. The **Memory** item in the main sidebar is the general assistant's separate memory. Deleting a character removes their saved notes while keeping their old conversations.

With chat memory enabled, every three completed exchanges create a character-only checkpoint with conversation excerpts and details stated by the user. See those checkpoints on the character's **Memory** page. The **All**, **Chat**, **Agent**, and **Characters** filters in Recent chats let you switch views. The Characters view groups conversations by character.

Upload a profile picture or use a public HTTPS image link. Linked photos refresh when displayed. Windows encrypts the local copy for the current account so it can be shown if the original is unavailable. Open **Characters and agents** to create a custom Agent profile with its own picture and instructions.

Profile pictures support WebP, PNG, JPEG, GIF, and BMP. Characters can have optional age, gender, pronouns, background, and speaking style. **Global character rules** apply to all character chats, including existing conversations on their next reply. Recent chats has a single filter dropdown for the four views.

## App lock

Open **Settings → App lock** at the bottom of Settings. Set a password of at least ten characters and optionally enroll Windows Hello on Windows 11 if it is available. The app reopens at the unlock screen after setup. Use **Lock now** in the same settings section when you leave your PC. There is no recovery password.

Once enabled, the database, avatar files, and diagnostic logs stay encrypted on disk. Database backups use the same encryption key and need the protected key configuration in `privacy.json` if you restore them outside the original profile. Downloaded model weights, runtime packages, and files you explicitly export remain ordinary files.

## Performance and accessibility

Choose **Settings → Performance mode → Performance** to prioritize GPU offload. The next reply uses the updated engine settings. Performance mode uses a shorter automatic context for hybrid loads, and recovery can retry with more VRAM headroom or use CPU. Prompt-lookup acceleration is an optional experiment for a compatible discrete GPU. The speed gain depends on the model, hardware, and prompt.

Replies format Markdown as they stream. The conversation stays where you are reading unless you choose **Jump to latest**. Completed replies show measured generation speed, token count, first-text latency, total time, and backend. GPU layer counts appear when reported by the engine.

If the latest reply reaches the token limit, select **Continue response** to add a validated continuation to the same message. If generation stopped inside a Markdown table row, the app asks the model to replace that row before adding further rows. Some older replies that reached 512 tokens can also continue.

In **Settings**, **Conversation window** in Automatic mode adapts to detected memory and the model's supported context. Choosing a fixed window requests that exact size. **Automatic reply length** adapts the generation limit to the loaded context. A manual reply length sets an upper limit, with the prompt and history sharing the same window. Performance reports the active context and capped replies show their generation budget.

When a local model returns a reasoning trace, expand **Model thinking** above the reply to read it. Use the reasoning effort control next to the model to adjust the thinking budget. Higher effort gives compatible models more room to deliberate. The model can answer early and HereSprint still interrupts repeating reasoning. The prompt, reasoning, and answer share the available generation window.

**Model library → Recommended for this PC** includes a dedicated uncensored section and checks for recently updated Hugging Face GGUF files that fit the detected memory and storage. Curated choices are still available when the live catalog is unavailable.

The first launch offers a recommended profile based on the PC. **Performance** shows the active profile, CPU threads, batch size, and detected GPU offload. While the app is open, it refreshes available RAM, VRAM and storage and runs short CPU and memory-copy benchmarks every minute. Run **Compare backends** to time the same prompt on each detected backend. The results can inform automatic backend choice for small models in Balanced mode.

Use Tab and Shift+Tab to move through controls. Ctrl+N opens a new chat. Light theme and a reduced-motion override are in Settings.

## Local data

Chats and saved memories are kept in `%LOCALAPPDATA%\HereSprint\Data`. HereSprint checks the latest GitHub release at startup and every hour. The download icon at the top right shows update progress around it; hover it to see the last check and status, and click it to check manually. When a newer version is ready, click the icon to close the app and launch the installer. The setup file is removed after a successful installation. Export a chat to Markdown from its toolbar or back up the database in Settings. Model weights are large separate files and are excluded from the database backup. The Windows uninstaller defaults to keeping local data. You can remove chat data, caches, optional acceleration packages, or individual downloaded models. Imported GGUF files stay in the location you chose.

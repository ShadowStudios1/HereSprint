# User guide

## First run

1. Open HereSprint and let it check your hardware.
2. Pick the recommended model, try the smaller Fast start option, or select several.
3. Select **Install selected**. The first model to finish is checked and loaded, then chat opens. Additional downloads stay queued.
4. Use the model picker below the chat box to switch. Enter sends your message and Shift+Enter inserts a line break.

Open **Model library** to discover public models or import a GGUF. Downloads can pause and resume, and the app checks size and SHA-256 before putting a file into the installed inventory. After a restart, any interrupted job is paused until resumed.

## Performance and accessibility

The default profile is Balanced. **Performance** shows detected hardware, engine details, and the last measured speed. Run **Compare backends** for a local timing using the same prompt on each detected backend. The results inform automatic backend choice for that model and machine. Manual controls are under **Settings**. Unload the active model to apply engine changes. Choose a smaller model or context if the app reports limited resources.

Use Tab and Shift+Tab to move through controls. Ctrl+N opens a new chat. Light theme and a reduced-motion override are in Settings.

## Local data

Chats and saved memories are kept in `%LOCALAPPDATA%\HereSprint\Data`. Export a chat to Markdown from its toolbar or back up the database in Settings. Model weights are large separate files and are excluded from the database backup. Imported GGUF files stay in the location you chose. Removing an imported model removes its library entry only. The uninstaller leaves your data folder available for reinstall or manual backup.

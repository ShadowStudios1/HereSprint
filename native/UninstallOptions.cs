using Microsoft.Data.Sqlite;
using System.Diagnostics;

namespace HereSprint;

internal sealed class UninstallOptions : Form
{
    private readonly string _root;
    private readonly ModelFile[] _inventory;
    private readonly CheckedListBox _models = new();
    private readonly CheckBox _data = new() { Text = "Delete chats, characters, memories, and settings", AutoSize = true };
    private readonly CheckBox _cache = new() { Text = "Delete temporary downloads, logs, and interface cache", AutoSize = true };
    private readonly CheckBox _accelerators = new() { Text = "Delete downloaded acceleration packages", AutoSize = true };
    private static readonly Color Background = Color.FromArgb(17, 23, 27);
    private static readonly Color Surface = Color.FromArgb(27, 38, 43);
    private static readonly Color Mint = Color.FromArgb(169, 243, 202);

    private sealed record Choice(string Path, string Name)
    {
        public override string ToString() => Name;
    }

    public UninstallOptions(string root)
    {
        _root = root;
        _inventory = ReadInventory(root);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Text = "Uninstall HereSprint";
        ClientSize = new Size(630, 555);
        MinimumSize = new Size(570, 580);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Background;
        ForeColor = Color.WhiteSmoke;
        Font = new Font("Segoe UI", 10);
        AutoScaleMode = AutoScaleMode.Dpi;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, Padding = new Padding(24) };
        for (int index = 0; index < 7; index++)
            layout.RowStyles.Add(new RowStyle(index == 4 ? SizeType.Percent : SizeType.AutoSize, index == 4 ? 100 : 0));
        Controls.Add(layout);
        layout.Controls.Add(new Label { Text = "Uninstall HereSprint", ForeColor = Mint, AutoSize = true, Font = new Font(Font.FontFamily, 21, FontStyle.Bold) });
        layout.Controls.Add(new Label { Text = "Choose what to remove along with the application.", AutoSize = true, Margin = new Padding(3, 5, 3, 12) });
        var choices = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        choices.Controls.AddRange([_data, _cache, _accelerators]);
        layout.Controls.Add(choices);
        var header = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = new Padding(0, 12, 0, 3) };
        header.Controls.Add(new Label { Text = "Downloaded models", AutoSize = true, Margin = new Padding(3, 8, 8, 3) });
        header.Controls.Add(Button("Select all", (_, _) => SetModels(true)));
        header.Controls.Add(Button("Keep all", (_, _) => SetModels(false)));
        layout.Controls.Add(header);
        _models.Dock = DockStyle.Fill;
        _models.BackColor = Surface;
        _models.ForeColor = ForeColor;
        _models.CheckOnClick = true;
        foreach (string path in ManagedFiles(root, "*.gguf"))
        {
            var item = _inventory.FirstOrDefault(model => string.Equals(model.Path, path, StringComparison.OrdinalIgnoreCase));
            var size = new FileInfo(path).Length / (double)HardwareProbe.GiB;
            _models.Items.Add(new Choice(path, $"{item?.Name ?? Path.GetFileName(path)} ({size:N2} GB)"));
        }
        layout.Controls.Add(_models);
        layout.Controls.Add(new Label { Text = "Unselected data and models are kept. Imported files stay in their original folders.",
            AutoSize = true, MaximumSize = new Size(525, 0), Margin = new Padding(3, 10, 3, 6) });
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        var remove = Button("Uninstall", Remove, primary: true);
        var cancel = Button("Cancel", (_, _) => DialogResult = DialogResult.Cancel);
        actions.Controls.AddRange([remove, cancel]);
        CancelButton = cancel;
        layout.Controls.Add(actions);
    }

    private Button Button(string label, EventHandler click, bool primary = false)
    {
        var button = new Button { Text = label, AutoSize = true, MinimumSize = new Size(92, 32), FlatStyle = FlatStyle.Flat,
            BackColor = primary ? Mint : Surface, ForeColor = primary ? Background : ForeColor };
        button.FlatAppearance.BorderColor = Surface;
        button.Click += click;
        return button;
    }

    private void SetModels(bool selected)
    {
        for (int index = 0; index < _models.Items.Count; index++) _models.SetItemChecked(index, selected);
    }

    private void Remove(object? sender, EventArgs args)
    {
        var running = Process.GetProcessesByName("HereSprint");
        try
        {
            if (running.Any(process => process.Id != Environment.ProcessId))
            {
                MessageBox.Show(this, "Close HereSprint and any active model downloads, then try again.", Text);
                return;
            }
        }
        finally { foreach (var process in running) process.Dispose(); }
        var selected = _models.CheckedItems.Cast<Choice>().Select(choice => choice.Path).ToArray();
        if ((_data.Checked || _cache.Checked || _accelerators.Checked || selected.Length > 0) &&
            MessageBox.Show(this, "Permanently delete the selected local data and models?", Text,
                MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
        try
        {
            Clean(_root, selected, _data.Checked, _cache.Checked, _accelerators.Checked, _inventory);
            DialogResult = DialogResult.OK;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or UserError or SqliteException)
        {
            MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static bool Linked(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static bool SafeDirectory(string path)
    {
        if (!Directory.Exists(path)) return false;
        for (var info = new DirectoryInfo(path); info is not null; info = info.Parent)
            if (Linked(info.FullName)) return false;
        return true;
    }

    private static ModelFile[] ReadInventory(string root) =>
        SafeDirectory(root) && File.Exists(Path.Combine(root, "heresprint.db")) && !Linked(Path.Combine(root, "heresprint.db")) &&
        (!Directory.Exists(Path.Combine(root, "models")) || SafeDirectory(Path.Combine(root, "models")))
        ? new Storage(root).Inventory() : [];

    private static string[] ManagedFiles(string root, string pattern)
    {
        string models = Path.Combine(root, "models");
        return SafeDirectory(models) ? Directory.EnumerateFiles(models, pattern).Where(path => !Linked(path)).ToArray() : [];
    }

    internal static void Clean(string root, string[] selected, bool data, bool cache, bool accelerators, ModelFile[]? inventory = null)
    {
        if (!Directory.Exists(root)) return;
        if (!SafeDirectory(root)) throw new UserError("The HereSprint data folder is linked or unavailable.");
        if (!data && !cache && !accelerators && selected.Length == 0) return;
        inventory ??= ReadInventory(root);
        var managed = ManagedFiles(root, "*.gguf").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var remaining = inventory.Where(model => model.Path is not null && managed.Contains(model.Path)).ToArray();
        if (selected.Any(path => !managed.Contains(path))) throw new UserError("Only downloaded models in HereSprint can be removed here.");
        foreach (var path in selected) File.Delete(path);
        if (data)
        {
            RemoveTree(Path.Combine(root, "avatars"));
            SqliteConnection.ClearAllPools();
            foreach (var name in new[] { "heresprint.db-wal", "heresprint.db-shm", "heresprint.db-journal", "heresprint.db",
                "diagnostics.log", "diagnostics.log.old", "privacy.json" })
                RemoveFile(Path.Combine(root, name));
            var keep = remaining.Where(model => File.Exists(model.Path)).ToArray();
            if (keep.Length > 0)
            {
                var store = new Storage(root);
                foreach (var model in keep) store.SaveModel(model);
            }
        }
        else if (selected.Length > 0 && File.Exists(Path.Combine(root, "heresprint.db")) && !Linked(Path.Combine(root, "heresprint.db")))
        {
            var store = new Storage(root);
            foreach (var model in remaining.Where(model => !File.Exists(model.Path)))
            {
                store.ForgetModel(model.Id);
                store.ForgetJob(model.Id);
            }
        }
        if (cache)
        {
            foreach (var path in ManagedFiles(root, "*.part*")) File.Delete(path);
            RemoveFile(Path.Combine(root, "diagnostics.log"));
            RemoveTree(Path.Combine(root, "webview"));
        }
        if (accelerators) RemoveTree(Path.Combine(root, "accelerators"));
    }

    private static void RemoveFile(string path)
    {
        if (File.Exists(path) && !Linked(path)) File.Delete(path);
    }

    private static void RemoveTree(string folder)
    {
        if (!SafeDirectory(folder)) return;
        foreach (var file in Directory.EnumerateFiles(folder)) RemoveFile(file);
        foreach (var child in Directory.EnumerateDirectories(folder)) RemoveTree(child);
        if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
    }
}

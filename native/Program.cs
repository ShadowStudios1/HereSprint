namespace HereSprint;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        SQLitePCL.Batteries_V2.Init();
        if (args is ["--self-test", var models, var report])
        {
            SelfTest.RunAsync(models, report).GetAwaiter().GetResult();
            return;
        }
        if (args is ["--feature-test", var features])
        {
            FeatureTest.RunAsync(features).GetAwaiter().GetResult();
            return;
        }
        if (args is ["--workflow-test", var workflows])
        {
            WorkflowTest.RunAsync(workflows).GetAwaiter().GetResult();
            return;
        }
        if (args is ["--workflow-test", var liveWorkflows, var localModel])
        {
            WorkflowTest.RunAsync(liveWorkflows, localModel).GetAwaiter().GetResult();
            return;
        }
        ApplicationConfiguration.Initialize();
        string data = args is ["--data-dir", var location] ? Path.GetFullPath(location) :
            args is ["--portable"] ? Path.Combine(AppContext.BaseDirectory, "HereSprintData") :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HereSprint", "Data");
        bool restartLocked = false;
        try
        {
            Directory.CreateDirectory(data);
            using var instance = new FileStream(Path.Combine(data, "heresprint.instance"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
            using var privacy = new AppLock(data);
            AppLock.Current = privacy;
            if (privacy.Enabled)
            {
                using var unlock = new AppLockDialog(privacy, setup: false);
                if (unlock.ShowDialog() != DialogResult.OK) { Environment.ExitCode = 1; return; }
                privacy.EnsureProtected();
            }
            if (args is ["--uninstall-options"])
            {
                using var form = new UninstallOptions(data);
                Environment.ExitCode = form.ShowDialog() == DialogResult.OK ? 0 : 1;
                return;
            }
            using var window = new MainWindow(data);
            Application.Run(window);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (window.ReopenLocked)
            {
                privacy.EnsureProtected();
                restartLocked = true;
            }
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "HereSprint", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Environment.ExitCode = 1;
        }
        finally { AppLock.Current = null; }
        if (restartLocked)
        {
            var start = new System.Diagnostics.ProcessStartInfo(Application.ExecutablePath) { UseShellExecute = false };
            foreach (var arg in args) start.ArgumentList.Add(arg);
            System.Diagnostics.Process.Start(start)?.Dispose();
        }
    }
}

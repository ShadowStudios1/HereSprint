namespace HereSprint;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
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
        if (args is ["--uninstall-options"])
        {
            try
            {
                using var form = new UninstallOptions(Path.Combine(Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData), "HereSprint", "Data"));
                Environment.ExitCode = form.ShowDialog() == DialogResult.OK ? 0 : 1;
            }
            catch (Exception error)
            {
                MessageBox.Show(error.Message, "Uninstall HereSprint", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Environment.ExitCode = 1;
            }
            return;
        }
        var data = args is ["--data-dir", var location] ? Path.GetFullPath(location) :
            args is ["--portable"] ? Path.Combine(AppContext.BaseDirectory, "HereSprintData") : null;
        Application.Run(new MainWindow(data));
    }
}

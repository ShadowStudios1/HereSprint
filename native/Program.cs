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
        ApplicationConfiguration.Initialize();
        var data = args is ["--data-dir", var location] ? Path.GetFullPath(location) :
            args is ["--portable"] ? Path.Combine(AppContext.BaseDirectory, "HereSprintData") : null;
        Application.Run(new MainWindow(data));
    }
}

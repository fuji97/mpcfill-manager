using Microsoft.UI.Xaml;

namespace MpcOrderManager;

public partial class App : Application
{
    public static MainWindow? MainWindow { get; private set; }

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // This is an unpackaged desktop app, so file associations are registered in HKCU rather
        // than declared in an MSIX manifest. Failure to write the optional association must never
        // prevent the app itself from starting.
        try
        {
            ProjectFileAssociation.RegisterForCurrentUser(
                Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "MpcOrderManager.exe"));
        }
        catch (Exception)
        {
            // Registry access can be disabled by policy; normal in-app project opening still works.
        }

        MainWindow = new MainWindow();
        MainWindow.Activate();

        var projectPath = Environment.GetCommandLineArgs()
            .Skip(1)
            .FirstOrDefault(path => string.Equals(
                Path.GetExtension(path), ProjectFileAssociation.Extension, StringComparison.OrdinalIgnoreCase));

        if (projectPath is not null)
        {
            MainWindow.DispatcherQueue.TryEnqueue(async () =>
                await MainWindow.OpenProjectFromCommandLineAsync(projectPath));
        }
    }
}

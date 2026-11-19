using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.UI.Xaml;
using MpcOrderManager.Services;

namespace MpcOrderManager;

public partial class App : Application
{
    public static MainWindow? MainWindow { get; private set; }

    /// <summary>
    /// Last-resort safety net. UI handlers in MainWindow should still try/catch themselves
    /// (RunSafely in MainWindow.xaml.cs); this is only for what they miss. A surface from
    /// <see cref="System.Threading.Tasks.TaskScheduler.UnobservedTaskException"/> on background
    /// work, a single generic dialog on UI-thread <see cref="Application.UnhandledException"/>.
    /// </summary>
    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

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

        // The session is restored first; a command-line project is opened on top of it.
        MainWindow.DispatcherQueue.TryEnqueue(async () =>
            await MainWindow.RestoreSessionAsync(projectPath));
    }

    /// <summary>
    /// Central log point: writes the full exception to <c>%LOCALAPPDATA%/MpcOrderManager/crash.log</c>
    /// with timestamp + stack trace. Best-effort: log itself never throws.
    /// </summary>
    public static void LogException(string source, Exception ex)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MpcOrderManager");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "crash.log");
            File.AppendAllText(path,
                $"[{DateTime.UtcNow:O}] [{source}] {ex.GetType().FullName}: {ex.Message}\n{ex.StackTrace}\n\n");
        }
        catch
        {
            // Can't even log; nothing left to try.
        }
    }

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        if (e.Exception is Exception ex)
        {
            LogException("UI.UnhandledException", ex);
        }
        // Mark as handled so the process does not tear down. Per-handler try/catch
        // is the primary defense; this is the last resort.
        e.Handled = true;
    }

    private void OnAppDomainUnhandledException(object sender, System.UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            LogException("AppDomain.UnhandledException", ex);
        }
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        LogException("TaskScheduler.UnobservedTaskException", e.Exception);
        // Do not propagate; most unobserved exceptions are non-fatal post-completion failures
        // (e.g. image cache cleanup after the user closed the dialog). Set Observed so the
        // runtime does not escalate.
        e.SetObserved();
    }
}

using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using MpcOrderManager.Autofill;
using Windows.Graphics;

namespace MpcOrderManager.Views;

public sealed partial class AutofillProgressWindow : Window, IProgress<AutofillProgress>, IAutofillInteraction
{
    private readonly CancellationTokenSource _cancel = new();
    private TaskCompletionSource<bool>? _continue;
    private bool _terminal;

    public AutofillProgressWindow()
    {
        InitializeComponent();
        // The progress window has its own Cancel/Close affordance, so omit the system title bar
        // and keep the status content flush with the top of the window.
        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Collapsed;
        }

        AppWindow.Resize(new SizeInt32(720, 700));
        Closed += (_, _) =>
        {
            if (!_terminal) _cancel.Cancel();
        };
    }

    public CancellationToken CancellationToken => _cancel.Token;

    public void Report(AutofillProgress value)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            PhaseText.Text = PhaseLabel(value.Phase);
            ProjectText.Text = $"Project {value.ProjectIndex} of {value.ProjectCount}";
            DetailText.Text = value.Message;

            PreparationStateText.Text = StageLabel(value.PreparationState);
            PreparationCountText.Text = $"{value.Downloaded} / {value.DownloadTotal}";
            PreparationDetailText.Text = value.PreparationMessage;
            PreparationProgress.Maximum = Math.Max(1, value.DownloadTotal);
            PreparationProgress.Value = Math.Min(PreparationProgress.Maximum, value.Downloaded);

            var uploadCompleted = value.Uploaded + value.UploadSkipped;
            UploadStateText.Text = StageLabel(value.UploadState);
            UploadCountText.Text = $"{uploadCompleted} / {value.UploadTotal}";
            UploadDetailText.Text = value.UploadMessage;
            UploadProgress.Maximum = Math.Max(1, value.UploadTotal);
            UploadProgress.Value = Math.Min(UploadProgress.Maximum, uploadCompleted);

            if (!string.IsNullOrWhiteSpace(value.EventMessage))
            {
                LogText.Text += $"[{DateTime.Now:T}] {value.EventMessage}\r\n";
                LogText.SelectionStart = LogText.Text.Length;
            }

            if (value.Phase is AutofillPhase.Finished or AutofillPhase.Cancelled or AutofillPhase.Failed)
            {
                _terminal = true;
                ContinueButton.Visibility = Visibility.Collapsed;
                CancelButton.Content = "Close";
                CancelButton.IsEnabled = true;
                AutomationProperties.SetName(CancelButton, "Close Autofill progress");
            }
        });
    }

    public Task WaitForUserAsync(string title, string instructions, CancellationToken cancellationToken)
    {
        var source = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _continue = source;
        DispatcherQueue.TryEnqueue(() =>
        {
            PhaseText.Text = title;
            DetailText.Text = instructions;
            ContinueButton.Visibility = Visibility.Visible;
        });
        return source.Task.WaitAsync(cancellationToken);
    }

    public async Task<AutofillFailureAction> ResolveFailureAsync(string title, string message, CancellationToken cancellationToken)
    {
        await WaitForUserAsync(title, message + " Correct the browser state if needed, then select Continue to retry.", cancellationToken);
        return AutofillFailureAction.Retry;
    }

    private void OnContinue(object sender, RoutedEventArgs e)
    {
        ContinueButton.Visibility = Visibility.Collapsed;
        _continue?.TrySetResult(true);
        _continue = null;
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        if (_terminal)
        {
            Close();
            return;
        }

        _cancel.Cancel();
        CancelButton.Content = "Cancelling…";
        CancelButton.IsEnabled = false;
    }

    private static string PhaseLabel(AutofillPhase phase) => phase switch
    {
        AutofillPhase.PreparingImages => "Getting images ready",
        AutofillPhase.StartingBrowser => "Opening the printing site",
        AutofillPhase.AwaitingSignIn => "Sign in required",
        AutofillPhase.AwaitingExistingProject => "Select a project",
        AutofillPhase.DefiningProject => "Setting up the MPC project",
        AutofillPhase.UploadingFronts => "Uploading card fronts",
        AutofillPhase.UploadingBacks => "Uploading card backs",
        AutofillPhase.Reviewing => "Ready for review",
        AutofillPhase.ExportingPdf => "Exporting PDF",
        AutofillPhase.Finished => "Autofill complete",
        AutofillPhase.Cancelled => "Autofill cancelled",
        AutofillPhase.Failed => "Autofill stopped",
        _ => phase.ToString(),
    };

    private static string StageLabel(AutofillStageState state) => state switch
    {
        AutofillStageState.Pending => "Pending",
        AutofillStageState.Running => "In progress",
        AutofillStageState.Waiting => "Waiting",
        AutofillStageState.Completed => "Complete",
        AutofillStageState.Cancelled => "Cancelled",
        AutofillStageState.Failed => "Failed",
        _ => state.ToString(),
    };
}

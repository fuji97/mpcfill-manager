using Microsoft.UI.Xaml;
using MpcOrderManager.Autofill;

namespace MpcOrderManager.Views;

public sealed partial class AutofillProgressWindow : Window, IProgress<AutofillProgress>, IAutofillInteraction
{
    private readonly CancellationTokenSource _cancel = new();
    private TaskCompletionSource<bool>? _continue;

    public AutofillProgressWindow()
    {
        InitializeComponent();
        Closed += (_, _) => _cancel.Cancel();
    }

    public CancellationToken CancellationToken => _cancel.Token;

    public void Report(AutofillProgress value)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            PhaseText.Text = value.Phase.ToString();
            DetailText.Text = value.Message;
            Progress.Maximum = Math.Max(1, value.DownloadTotal + value.UploadTotal);
            Progress.Value = Math.Min(Progress.Maximum, value.Downloaded + value.Uploaded);
            LogText.Text += $"[{DateTime.Now:T}] {value.Message}\r\n";
        });
    }

    public Task WaitForUserAsync(string title, string instructions, CancellationToken cancellationToken)
    {
        var source = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _continue = source;
        DispatcherQueue.TryEnqueue(() =>
        {
            Title = title;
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
    }
    private void OnCancel(object sender, RoutedEventArgs e) => _cancel.Cancel();
}

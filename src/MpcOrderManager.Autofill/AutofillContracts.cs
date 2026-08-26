using MpcOrderManager.Models;

namespace MpcOrderManager.Autofill;

public enum AutofillBrowser { Edge, Chrome, Brave }
public enum AutofillTargetSite { MakePlayingCards, PrinterStudio, PrinterStudioUK, PrinterStudioDE, PrinterStudioES, PrinterStudioFR }
public enum AutofillFulfilment { NewProject, AppendToProject, ContinueProject }
public enum AutofillPhase { PreparingImages, StartingBrowser, AwaitingSignIn, AwaitingExistingProject, DefiningProject, UploadingFronts, UploadingBacks, Reviewing, ExportingPdf, Finished, Cancelled, Failed }
public enum AutofillFailureAction { Retry, Skip, Stop }
public enum AutofillStageState { Pending, Running, Waiting, Completed, Cancelled, Failed }

public sealed record ImagePostProcessingOptions(bool Enabled = true, int MaxDpi = 800)
{
    public void Validate()
    {
        if (MaxDpi is < 100 or > 1200) throw new ArgumentOutOfRangeException(nameof(MaxDpi), "DPI must be between 100 and 1200.");
    }
}

public sealed record PdfExportOptions(string Directory, bool SeparateFaces = false, int CardsPerFile = 60)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Directory)) throw new ArgumentException("An export directory is required.", nameof(Directory));
        if (CardsPerFile < 1) throw new ArgumentOutOfRangeException(nameof(CardsPerFile));
    }
}

public sealed record AutofillOptions(
    AutofillTargetSite TargetSite = AutofillTargetSite.MakePlayingCards,
    AutofillBrowser Browser = AutofillBrowser.Edge,
    AutofillFulfilment Fulfilment = AutofillFulfilment.NewProject,
    string? BrowserBinaryPath = null,
    string ProjectName = "MPC Order",
    int? AutoSaveThreshold = 5,
    bool PreventSleep = true,
    ImagePostProcessingOptions? ImagePostProcessing = null,
    IReadOnlyList<int>? ProjectSizes = null,
    PdfExportOptions? PdfExport = null);

public sealed record AutofillProgress(
    AutofillPhase Phase,
    int ProjectIndex,
    int ProjectCount,
    int Downloaded,
    int DownloadTotal,
    int Uploaded,
    int UploadTotal,
    int PlacedSlots,
    int PlaceTotal,
    string Message)
{
    /// <summary>The independent state of image resolution, validation, and optional resizing.</summary>
    public AutofillStageState PreparationState { get; init; }

    /// <summary>The most recent preparation-stage detail without replacing the overall status.</summary>
    public string PreparationMessage { get; init; } = "Waiting to prepare images.";

    /// <summary>The independent state of uploads to the printing-site editor.</summary>
    public AutofillStageState UploadState { get; init; }

    /// <summary>The most recent upload-stage detail without replacing the overall status.</summary>
    public string UploadMessage { get; init; } = "Waiting for the printing-site editor.";

    /// <summary>Uploads deliberately skipped after a recoverable failure.</summary>
    public int UploadSkipped { get; init; }

    /// <summary>The one new event represented by this snapshot, for diagnostic logs.</summary>
    public string EventMessage { get; init; } = Message;
}

public sealed record AutofillRunResult(bool Completed, bool Cancelled, int ProjectsCompleted, string? Error = null);

public interface IAutofillInteraction
{
    Task WaitForUserAsync(string title, string instructions, CancellationToken cancellationToken);
    Task<AutofillFailureAction> ResolveFailureAsync(string title, string message, CancellationToken cancellationToken);
}

/// <summary>Resolves a Drive-backed or local image to a readable image file for one run.</summary>
public interface IAutofillImageSource
{
    Task<string?> ResolveAsync(CardSlot? slot, MpcOrder order, string imageId, string? displayName, CancellationToken cancellationToken);
}

public interface IAutofillEngine
{
    Task<AutofillRunResult> RunAsync(MpcOrder order, AutofillOptions options,
        IAutofillImageSource imageSource, IProgress<AutofillProgress>? progress,
        IAutofillInteraction interaction, CancellationToken cancellationToken);
}

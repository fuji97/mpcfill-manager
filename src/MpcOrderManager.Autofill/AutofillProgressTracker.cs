namespace MpcOrderManager.Autofill;

/// <summary>
/// Serializes progress mutations from parallel image workers into monotonic snapshots. Preparation
/// details deliberately do not replace the browser workflow's overall phase and message.
/// </summary>
internal sealed class AutofillProgressTracker
{
    private readonly object _gate = new();
    private readonly IProgress<AutofillProgress>? _sink;
    private readonly int _projectIndex;
    private readonly int _projectCount;
    private readonly int _preparationTotal;
    private readonly int _uploadTotal;
    private readonly int _placeTotal;
    private AutofillPhase _phase = AutofillPhase.PreparingImages;
    private string _message = "Preparing images and opening the printing site…";
    private AutofillStageState _preparationState = AutofillStageState.Pending;
    private string _preparationMessage = "Waiting to prepare images.";
    private int _prepared;
    private bool _preparationFailed;
    private AutofillStageState _uploadState = AutofillStageState.Pending;
    private string _uploadMessage = "Waiting for the printing-site editor.";
    private int _uploaded;
    private int _uploadSkipped;
    private int _placed;

    public AutofillProgressTracker(IProgress<AutofillProgress>? sink, int projectIndex,
        int projectCount, int imageTotal, int placeTotal)
    {
        _sink = sink;
        _projectIndex = projectIndex;
        _projectCount = projectCount;
        _preparationTotal = imageTotal;
        _uploadTotal = imageTotal;
        _placeTotal = placeTotal;
    }

    public void StartPreparation() => Mutate("Image preparation started.", () =>
    {
        _preparationState = AutofillStageState.Running;
        _preparationMessage = $"Preparing {_preparationTotal} unique images…";
    });

    public void Preparing(string name) => Mutate($"Preparing {name}…", () =>
    {
        _preparationState = AutofillStageState.Running;
        _preparationMessage = $"Downloading and processing {name}…";
    });

    public void Prepared(string name) => Mutate($"Prepared {name}.", () =>
    {
        _prepared++;
        if (!_preparationFailed)
        {
            _preparationState = _prepared == _preparationTotal
                ? AutofillStageState.Completed
                : AutofillStageState.Running;
            _preparationMessage = _prepared == _preparationTotal
                ? "All images are ready."
                : $"Prepared {name}.";
        }
    });

    public void PreparationFailed(string name, string error) => Mutate($"Could not prepare {name}: {error}", () =>
    {
        _preparationFailed = true;
        _preparationState = AutofillStageState.Failed;
        _preparationMessage = $"Could not prepare {name}.";
    });

    public void PreparationCancelled() => Mutate("Image preparation cancelled.", () =>
    {
        if (_preparationState is not (AutofillStageState.Completed or AutofillStageState.Failed))
        {
            _preparationState = AutofillStageState.Cancelled;
            _preparationMessage = "Image preparation cancelled.";
        }
    });

    public void Overall(AutofillPhase phase, string message) => Mutate(message, () =>
    {
        _phase = phase;
        _message = message;
    });

    public void StartUpload(AutofillPhase phase, string message) => Mutate(message, () =>
    {
        _phase = phase;
        _message = message;
        _uploadState = AutofillStageState.Running;
        _uploadMessage = message;
    });

    public void WaitingToUpload(string name) => Mutate($"Waiting for {name} to be ready for upload.", () =>
    {
        _uploadState = AutofillStageState.Waiting;
        _uploadMessage = $"Waiting for {name} to finish processing…";
    });

    public void Uploading(string name) => Mutate($"Uploading {name}…", () =>
    {
        _uploadState = AutofillStageState.Running;
        _uploadMessage = $"Uploading {name}…";
        _message = $"Uploading {name} to MPC…";
    });

    public void Uploaded(string name, int placedSlots) => Mutate($"Uploaded and placed {name}.", () =>
    {
        _uploaded++;
        _placed += placedSlots;
        CompleteUploadIfFinished();
        _uploadMessage = _uploadState == AutofillStageState.Completed
            ? "All images were uploaded."
            : $"Uploaded {name}.";
    });

    public void UploadSkipped(string name) => Mutate($"Skipped {name} after an upload failure.", () =>
    {
        _uploadSkipped++;
        CompleteUploadIfFinished();
        _uploadMessage = $"Skipped {name}.";
    });

    public void UploadFailed(string name, string error) => Mutate($"Could not upload {name}: {error}", () =>
    {
        _uploadState = AutofillStageState.Failed;
        _uploadMessage = $"Could not upload {name}.";
    });

    public void Terminal(AutofillPhase phase, string message) => Mutate(message, () =>
    {
        _phase = phase;
        _message = message;
        if (phase == AutofillPhase.Cancelled)
        {
            if (_preparationState != AutofillStageState.Completed)
                _preparationState = AutofillStageState.Cancelled;
            if (_uploadState != AutofillStageState.Completed)
                _uploadState = AutofillStageState.Cancelled;
        }
        else if (phase == AutofillPhase.Failed && _uploadState != AutofillStageState.Completed)
        {
            _uploadState = AutofillStageState.Failed;
        }
    });

    private void CompleteUploadIfFinished()
    {
        _uploadState = _uploaded + _uploadSkipped == _uploadTotal
            ? AutofillStageState.Completed
            : AutofillStageState.Running;
    }

    private void Mutate(string eventMessage, Action mutation)
    {
        lock (_gate)
        {
            mutation();
            _sink?.Report(new AutofillProgress(
                _phase,
                _projectIndex,
                _projectCount,
                _prepared,
                _preparationTotal,
                _uploaded,
                _uploadTotal,
                _placed,
                _placeTotal,
                _message)
            {
                PreparationState = _preparationState,
                PreparationMessage = _preparationMessage,
                UploadState = _uploadState,
                UploadMessage = _uploadMessage,
                UploadSkipped = _uploadSkipped,
                EventMessage = eventMessage,
            });
        }
    }
}

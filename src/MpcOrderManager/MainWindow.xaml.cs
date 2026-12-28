using System.Text.Json;
using MpcOrderManager.Printing;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using MpcOrderManager.Models;
using MpcOrderManager.Services;
using MpcOrderManager.Autofill;
using MpcOrderManager.ViewModels;
using MpcOrderManager.Views;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.Core;

namespace MpcOrderManager;

public sealed partial class MainWindow : Window
{
    private string? _projectFilePath;

    private readonly SessionStore _sessionStore = new();
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _sessionWriteTimer;

    // Set once this instance owns the session and has restored it: an earlier autosave would
    // overwrite or delete it, and an instance that does not own it never writes it.
    private bool _sessionRestored;

    /// <summary>The last card explicitly clicked (not ctrl/shift), anchoring a shift-click range.</summary>
    private CardSlotViewModel? _selectionAnchor;

    // One card dialog at a time: a tap on a selected card and the double-tap that follows it
    // would otherwise both try to open a ContentDialog.
    private bool _isShowingCardDialog;

    private ScrollViewer? _groupScrollViewer;

    public MainWindow()
    {
        InitializeComponent();
        ViewModel = new MainViewModel(DispatcherQueue);
        // Warm the remote filter catalogues while the user is working on the main window. The
        // dialogs reuse MpcFillApiClient's cache (and any request already in flight), so their
        // tag/source controls can populate immediately instead of beginning network work on open.
        _ = ViewModel.PreloadFilterCatalogAsync();

        _sessionWriteTimer = DispatcherQueue.CreateTimer();
        _sessionWriteTimer.Interval = TimeSpan.FromSeconds(2);
        _sessionWriteTimer.IsRepeating = false;
        _sessionWriteTimer.Tick += (_, _) => WriteSessionInBackground();
        // Debounced: each change restarts the 2 s wait.
        ViewModel.ProjectChanged += (_, _) => { _sessionWriteTimer.Stop(); _sessionWriteTimer.Start(); };
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.IsDirty)) UpdateProjectNameText();
        };
        Closed += (_, _) =>
        {
            _sessionWriteTimer.Stop();
            try
            {
                QueueSessionWrite().GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                App.LogException("Session save on close", ex);
            }

            _sessionStore.Dispose();
            ViewModel.Dispose();
        };
        Title = "MPC Order Manager";
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        ConfigureTitleBar();
        CardSizeSlider.Value = ViewModel.CardLayout.SizeStep;
        ViewModel.CardLayout.PropertyChanged += (_, _) => QueueStickyGroupHeaderUpdate();
        ViewModel.GroupedCards.CollectionChanged += (_, _) => WatchGroupsForStickyHeader();
        ViewModel.ImportStarted += (_, group) => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => GroupList.ScrollIntoView(group));
        WatchGroupsForStickyHeader();
        FillRecentProjectsMenu();
    }

    private readonly HashSet<CardGroupViewModel> _stickyWatchedGroups = [];

    /// <summary>Keeps the sticky header in step with group expansion and card count changes, not only scrolling.</summary>
    private void WatchGroupsForStickyHeader()
    {
        foreach (var group in _stickyWatchedGroups.Except(ViewModel.GroupedCards).ToList())
        {
            group.PropertyChanged -= OnStickyGroupChanged;
            _stickyWatchedGroups.Remove(group);
        }

        foreach (var group in ViewModel.GroupedCards.Where(_stickyWatchedGroups.Add))
        {
            group.PropertyChanged += OnStickyGroupChanged;
        }

        QueueStickyGroupHeaderUpdate();
    }

    private void OnStickyGroupChanged(object? sender, EventArgs e) => QueueStickyGroupHeaderUpdate();

    private bool _stickyUpdateQueued;

    // Low priority so containers have been laid out before their positions are read; coalesced so a burst of changes costs one update.
    private void QueueStickyGroupHeaderUpdate()
    {
        if (_stickyUpdateQueued) return;
        _stickyUpdateQueued = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _stickyUpdateQueued = false;
            UpdateStickyGroupHeader();
        });
    }

    public MainViewModel ViewModel { get; }

    /// <summary>
    /// Restores the last session, then opens a project passed by Windows' file association.
    /// </summary>
    internal async Task RestoreSessionAsync(string? commandLineProjectPath)
    {
        // Another running instance owns the session; this one neither restores nor autosaves it.
        if (_sessionStore.TryAcquireOwnership())
        {
            try
            {
                var session = await ViewModel.RestoreSessionAsync(_sessionStore, ex => App.LogException("Session restore", ex));
                if (session is not null)
                {
                    SetProjectFilePath(session.ProjectPath);
                }
            }
            catch (Exception ex)
            {
                App.LogException("Session restore", ex);
            }
            finally
            {
                _sessionRestored = true;
            }
        }

        if (commandLineProjectPath is not null)
        {
            await OpenProjectFromCommandLineAsync(commandLineProjectPath);
        }
    }

    /// <summary>Loads a project passed to the executable by Windows' file association.</summary>
    private async Task OpenProjectFromCommandLineAsync(string path)
    {
        // Reopening the session's own project keeps the session, even if the file on disk changed.
        if (_projectFilePath is not null
            && string.Equals(Path.GetFullPath(_projectFilePath), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (ViewModel.IsDirty && !await ConfirmReplaceProjectAsync())
        {
            return;
        }

        await LoadProjectFileAsync(path);
    }

    private void SetProjectFilePath(string? path)
    {
        _projectFilePath = path;
        UpdateProjectNameText();
        // Save/Open/New change the path or clear the dirty flag; persist that right away.
        WriteSessionInBackground();
    }

    private void UpdateProjectNameText() =>
        ProjectNameText.Text = (_projectFilePath is null ? "Untitled" : Path.GetFileName(_projectFilePath))
            + (ViewModel.IsDirty ? " •" : string.Empty);

    /// <summary>
    /// Writes the working set to the session store, or deletes the session when there is nothing
    /// to restore. Does nothing until this instance owns the session and has restored it.
    /// </summary>
    private Task QueueSessionWrite()
    {
        if (!_sessionRestored)
        {
            return Task.CompletedTask;
        }

        return ViewModel.IsEmpty && _projectFilePath is null
            ? _sessionStore.ClearAsync()
            : _sessionStore.SaveAsync(ViewModel.BuildProject(), _projectFilePath, ViewModel.IsDirty);
    }

    private async void WriteSessionInBackground()
    {
        try
        {
            await QueueSessionWrite();
        }
        catch (Exception ex)
        {
            App.LogException("Session autosave", ex);
        }
    }

    private nint Hwnd => WinRT.Interop.WindowNative.GetWindowHandle(this);

    private void ConfigureTitleBar()
    {
        if (!AppWindowTitleBar.IsCustomizationSupported())
        {
            return;
        }

        ExtendsContentIntoTitleBar = true;
        // Registering the whole row lets every unclaimed part of the command area drag the
        // window. WinUI keeps interactive child controls, such as AppBarButtons, clickable.
        SetTitleBar(TopBar);

        var titleBar = AppWindow.TitleBar;
        titleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        titleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        AppWindow.Changed += (_, _) =>
            DispatcherQueue.TryEnqueue(UpdateTitleBarMetrics);
        // XamlRoot (and its scale) only exists once the content is loaded.
        RootGrid.Loaded += (_, _) =>
        {
            UpdateTitleBarMetrics();
            Content.XamlRoot.Changed += (_, _) => UpdateTitleBarMetrics();
        };
    }

    private void UpdateTitleBarMetrics()
    {
        if (Content.XamlRoot is not { } root)
        {
            return;
        }

        // AppWindow.TitleBar reports physical pixels; XAML layout is in DIPs.
        var scale = root.RasterizationScale;
        CaptionButtonSpacer.Width = AppWindow.TitleBar.RightInset / scale;
        TopBar.MinHeight = Math.Max(48, AppWindow.TitleBar.Height / scale);
    }

    private static bool IsKeyDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private bool IsEditableTextControlFocused()
    {
        for (var focused = FocusManager.GetFocusedElement(Content.XamlRoot) as DependencyObject;
             focused is not null;
             focused = VisualTreeHelper.GetParent(focused))
        {
            if (focused is TextBox or AutoSuggestBox or PasswordBox or RichEditBox)
            {
                return true;
            }
        }

        return false;
    }

    private bool CanRunEditShortcut() => ViewModel.CanEdit && !IsEditableTextControlFocused();

    // A text box keeps its own Ctrl+Z; an open dialog must not have the project change underneath it.
    private bool CanRunHistoryShortcut() =>
        CanRunEditShortcut() && !VisualTreeHelper.GetOpenPopupsForXamlRoot(Content.XamlRoot).Any(p => p.Child is ContentDialog);

    private void OnUndoKeyboardAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!CanRunHistoryShortcut()) return;
        args.Handled = true;
        ViewModel.Undo();
    }

    private void OnRedoKeyboardAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!CanRunHistoryShortcut()) return;
        args.Handled = true;
        ViewModel.Redo();
    }

    private void OnUndo(object sender, RoutedEventArgs e) => ViewModel.Undo();

    private void OnRedo(object sender, RoutedEventArgs e) => ViewModel.Redo();

    private async void OnNewProjectKeyboardAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!CanRunEditShortcut()) return;
        args.Handled = true;
        await NewProjectAsync();
    }

    private async void OnOpenProjectKeyboardAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!CanRunEditShortcut()) return;
        args.Handled = true;
        await OpenProjectAsync();
    }

    private async void OnSaveProjectKeyboardAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (IsEditableTextControlFocused() || !ViewModel.CanSaveProject) return;
        args.Handled = true;
        await SaveProjectFromCommandAsync();
    }

    private async void OnSaveProjectAsKeyboardAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (IsEditableTextControlFocused() || !ViewModel.CanSaveProject) return;
        args.Handled = true;
        await SaveProjectAsAsync();
    }

    private async void OnOpenFilesKeyboardAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!CanRunEditShortcut()) return;
        args.Handled = true;
        await OpenFilesAsync();
    }

    private async void OnBatchImportKeyboardAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!CanRunEditShortcut()) return;
        args.Handled = true;
        await BatchImportAsync();
    }

    private async void OnCreateGroupKeyboardAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!CanRunEditShortcut()) return;
        args.Handled = true;
        await CreateGroupAsync();
    }

    private void OnQuickSearchKeyboardAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        QuickSearchBox.Focus(FocusState.Programmatic);
        args.Handled = true;
    }

    private void OnRemoveSelectedKeyboardAcceleratorInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (!CanRunEditShortcut()) return;
        args.Handled = true;
        RemoveSelectedCards();
    }

    private void ClearSelection()
    {
        foreach (var card in ViewModel.Cards)
        {
            card.IsSelected = false;
        }
    }

    private async void OnOpenFilters(object sender, RoutedEventArgs e)
    {
        var dialog = new SearchFiltersDialog(ViewModel) { XamlRoot = Content.XamlRoot };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            ViewModel.ApplyGlobalFilters(dialog.Editor.BuildFilters());
        }
    }

    private async void OnProjectSettings(object sender, RoutedEventArgs e)
    {
        var dialog = new ProjectSettingsDialog(ViewModel) { XamlRoot = Content.XamlRoot };
        await dialog.ShowAsync();
    }

    private void OnToggleInvalidCards(object sender, RoutedEventArgs e) =>
        ViewModel.ShowOnlyInvalidCards = !ViewModel.ShowOnlyInvalidCards;

    private async void OnOpenFiles(object sender, RoutedEventArgs e) => await OpenFilesAsync();

    private async Task OpenFilesAsync()
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add(".xml");

        // Required in WinUI 3 desktop: pickers are COM objects that need an owner window.
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);

        var files = await picker.PickMultipleFilesAsync();
        if (files is null || files.Count == 0)
        {
            return;
        }

        await ViewModel.LoadFilesAsync(files.Select(f => f.Path).ToList());
    }

    private const string DroppedCardsGroup = "Dropped cards";
    private const string GroupDragPrefix = "MpcOrderManagerGroup:";

    /// <summary>
    /// Accepts the drag only when it carries a .mpcproj project, at least one .xml file, or a supported card/deck/Drive link
    /// (added to <see cref="DroppedCardsGroup"/>), so dropping anything else shows the "no" cursor.
    /// </summary>
    private async void OnDragOver(object sender, DragEventArgs e)
    {
        // Inspecting the items is async, so the deferral keeps the event alive until we answer.
        var deferral = e.GetDeferral();
        try
        {
            if (e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                var files = (await e.DataView.GetStorageItemsAsync()).OfType<StorageFile>().ToList();
                var hasProject = files.Any(IsProject);
                var hasXml = files.Any(IsXml);

                e.AcceptedOperation = hasProject || hasXml ? DataPackageOperation.Copy : DataPackageOperation.None;
                if (hasProject || hasXml)
                {
                    e.DragUIOverride.Caption = hasProject ? "Open project" : "Load order XML";
                    e.DragUIOverride.IsGlyphVisible = true;
                    DropOverlayText.Text = hasProject ? "Drop a .mpcproj file to open it" : "Drop order XML files to load them";
                    DropOverlay.Visibility = Visibility.Visible;
                }
            }
            else if ((await GetDroppedLinksAsync(e.DataView)).Any(LinkImporter.IsSupported))
            {
                e.AcceptedOperation = DataPackageOperation.Copy;
                e.DragUIOverride.Caption = "Add cards";
                e.DragUIOverride.IsGlyphVisible = true;
                DropOverlayText.Text = $"Drop card links to add them to \"{DroppedCardsGroup}\"";
                DropOverlay.Visibility = Visibility.Visible;
            }
            else
            {
                e.AcceptedOperation = DataPackageOperation.None;
            }
        }
        catch (Exception)
        {
            // A drag source that fails to hand over its items is not something to report.
            e.AcceptedOperation = DataPackageOperation.None;
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void OnDragLeave(object sender, DragEventArgs e) => DropOverlay.Visibility = Visibility.Collapsed;

    private async void OnDrop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;

        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            var linkDeferral = e.GetDeferral();
            List<string> links;
            try
            {
                links = (await GetDroppedLinksAsync(e.DataView)).Where(LinkImporter.IsSupported).ToList();
            }
            catch (Exception ex)
            {
                await ShowMessageAsync("Could not read the dropped links", ex.Message);
                return;
            }
            finally
            {
                linkDeferral.Complete();
            }

            if (links.Count > 0)
            {
                await AddDroppedLinksAsync(links, DroppedCardsGroup);
            }

            return;
        }

        if (ViewModel.IsBusy)
        {
            ViewModel.Status = "Wait for the current operation to finish before dropping files.";
            return;
        }

        var deferral = e.GetDeferral();
        string? projectPath;
        List<string> paths;
        try
        {
            var files = (await e.DataView.GetStorageItemsAsync()).OfType<StorageFile>().ToList();
            projectPath = files.FirstOrDefault(IsProject)?.Path;
            paths = files.Where(IsXml).Select(f => f.Path).ToList();
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Could not read the dropped files", ex.Message);
            return;
        }
        finally
        {
            deferral.Complete();
        }

        if (projectPath is not null)
        {
            // A project replaces the working set, so it wins over any XML files dropped with it.
            if (ViewModel.HasCards && !await ConfirmReplaceProjectAsync()) return;
            await LoadProjectFileAsync(projectPath);
            return;
        }

        if (paths.Count == 0)
        {
            ViewModel.Status = "Only .xml order files or a .mpcproj project can be dropped.";
            return;
        }

        // Each dropped file becomes one group; the user names it (default: the file name).
        var groupNames = new Dictionary<string, string>();
        var accepted = new List<string>();
        foreach (var path in paths)
        {
            var name = await PromptGroupNameAsync(Path.GetFileNameWithoutExtension(path));
            if (name is null) continue;
            accepted.Add(path);
            groupNames[path] = name;
        }

        await ViewModel.LoadFilesAsync(accepted, groupNames);
    }

    /// <summary>Asks for a group name; null when cancelled, the default when left blank.</summary>
    private async Task<string?> PromptGroupNameAsync(string defaultName)
    {
        var nameBox = new TextBox { PlaceholderText = "Group name", Text = defaultName };
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = $"Load \"{defaultName}\" as a group",
            Content = nameBox,
            PrimaryButtonText = "Load",
            CloseButtonText = "Skip",
            DefaultButton = ContentDialogButton.Primary,
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        var name = nameBox.Text.Trim();
        return name.Length == 0 ? defaultName : name;
    }

    private static bool IsXml(StorageFile file) =>
        string.Equals(file.FileType, ".xml", StringComparison.OrdinalIgnoreCase);

    private static bool IsProject(StorageFile file) =>
        string.Equals(file.FileType, ".mpcproj", StringComparison.OrdinalIgnoreCase);

    private async void OnExport(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.HasCards)
        {
            return;
        }

        if (!await ConfirmOversizeExportAsync()) return;

        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = "merged-order",
        };
        picker.FileTypeChoices.Add("MPC Autofill order", [".xml"]);

        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);

        var file = await picker.PickSaveFileAsync();
        if (file is null)
        {
            return;
        }

        try
        {
            ViewModel.ExportTo(file.Path);
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Export failed", ex.Message);
        }
    }

    private async void OnAutofill(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.HasCards || ViewModel.IsBusy) return;
        var order = ViewModel.BuildCurrentOrder();
        var setupDialog = new AutofillSetupDialog(order) { XamlRoot = Content.XamlRoot };
        if (await setupDialog.ShowAsync() != ContentDialogResult.Primary || setupDialog.Options is not { } options)
        {
            return;
        }

        var progressWindow = new AutofillProgressWindow();
        progressWindow.Activate();
        ViewModel.IsBusy = true;
        try
        {
            var engine = new AutofillEngine();
            var source = new CachedAutofillImageSource(ViewModel.ImageCache);
            var result = await Task.Run(() => engine.RunAsync(order, options, source, progressWindow,
                progressWindow, progressWindow.CancellationToken));
            ViewModel.Status = result.Completed ? "Autofill finished at the browser review page." : result.Error ?? "Autofill cancelled.";
        }
        finally
        {
            ViewModel.IsBusy = false;
        }
    }

    /// <summary>
    /// Exports order.xml together with a populated cards/ folder, so the result can be handed
    /// straight to the mpc-autofill desktop tool with no downloading step.
    /// </summary>
    private async void OnExportPackage(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.HasCards)
        {
            return;
        }

        if (!await ConfirmOversizeExportAsync()) return;

        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add("*");

        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);

        var folder = await picker.PickSingleFolderAsync();
        if (folder is null)
        {
            return;
        }

        try
        {
            var result = await ViewModel.ExportPackageAsync(folder.Path);

            var message =
                $"Wrote {OrderPackageExporter.OrderFileName} and {result.CustomImages} custom "
                + $"image(s) to:\n{result.Directory}\n\n"
                + "Run the mpc-autofill desktop tool from this folder — it will download the "
                + "remaining Drive-backed images itself and pick up the custom ones without "
                + "re-downloading them.";

            if (result.HasFailures)
            {
                message += $"\n\n{result.FailedImages} custom image(s) could not be copied "
                           + "(the file has likely moved or been deleted since it was chosen).";
            }

            await ShowMessageAsync("Package exported", message);
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Export failed", ex.Message);
        }
    }

    /// <summary>Creates a normal or Silhouette-compatible PDF from the current order.</summary>
    private async void OnExportPdf(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.HasCards || ViewModel.IsBusy)
        {
            return;
        }

        var order = ViewModel.BuildCurrentOrder();
        var source = new CachedAutofillImageSource(ViewModel.ImageCache);
        var dialog = new ExportPdfDialog(order, source, Hwnd) { XamlRoot = Content.XamlRoot };
        var choice = await dialog.ShowAsync();
        if (choice != ContentDialogResult.Primary)
        {
            return;
        }
        var options = dialog.Options;
        var selectedPages = dialog.SelectedPages;
        if (dialog.IsPrintSelected)
        {
            await PrintPdfAsync(order, source, options, selectedPages, dialog.PrinterName!, dialog.PrintTicket!);
            return;
        }

        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = options.TestSheet ? "silhouette-cut-test" : options.Type == PdfExportType.Silhouette ? "silhouette-cards" : "cards",
        };
        picker.FileTypeChoices.Add("PDF document", [".pdf"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);

        var file = await picker.PickSaveFileAsync();
        if (file is null)
        {
            return;
        }

        ViewModel.IsBusy = true;
        try
        {
            var exporter = new PdfExporter();
            var progress = new Progress<SilhouettePdfProgress>(p =>
                ViewModel.Status = $"Preparing print images… {p.CompletedImages}/{p.TotalImages} — {p.CurrentImage}");
            var result = await exporter.ExportAsync(
                order,
                file.Path,
                options,
                source,
                progress,
                pageNumbers: selectedPages);

            var typeLabel = options.Type == PdfExportType.Silhouette ? "Silhouette" : "normal";
            ViewModel.Status = $"Exported {result.Sheets} {typeLabel} PDF sheet(s) to {Path.GetFileName(result.Path)}.";
            var duplexInstructions = selectedPages.Count != PdfPageSelection.GetPages(order.Quantity, options).Count
                ? "Print at actual size (100%). This PDF contains only the selected pages."
                : options.Backs switch
            {
                PdfBackPlacement.Alternated => options.BackLayout == PdfBackLayout.Linear
                    ? "Print at actual size (100%). Backs are not mirrored for duplex: each back is in the same position as its front."
                    : "Print at actual size (100%) with duplex long-edge binding.",
                PdfBackPlacement.AtEnd => "Print at actual size (100%). Back pages follow all front pages; print fronts, reload the stack, then print the backs.",
                _ => "Print at actual size (100%).",
            };
            var templateInstructions = result.CuttingTemplate is null
                ? string.Empty
                : $"\n\nCutting template: {result.CuttingTemplate}\n"
                  + "The matching template is available from the Silhouette Card Maker project's cutting_templates folder.";
            await ShowMessageAsync(
                "PDF exported",
                $"Created {result.Pages} page(s) for {result.Sheets} sheet(s).\n\n"
                + duplexInstructions
                + templateInstructions);
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("PDF export failed", ex.Message);
        }
        finally
        {
            ViewModel.IsBusy = false;
        }
    }

    /// <summary>Exports the PDF to a temp folder and prints it through the driver settings chosen in the dialog.</summary>
    private async Task PrintPdfAsync(MpcOrder order, CachedAutofillImageSource source, PrintPdfOptions options,
        IReadOnlySet<int> selectedPages, string printer, string ticket)
    {
        ViewModel.IsBusy = true;
        try
        {
            using var temp = new ScopedTempDirectory("pdf-print-source");
            var pdf = Path.Combine(temp.Path, "cards.pdf");
            var exportProgress = new Progress<SilhouettePdfProgress>(p =>
                ViewModel.Status = $"Preparing print images… {p.CompletedImages}/{p.TotalImages} — {p.CurrentImage}");
            var pages = PdfPageSelection.GetPages(order.Quantity, options);
            if (options.Backs == PdfBackPlacement.Alternated &&
                PdfPageSelection.MissingDuplexPages(pages, selectedPages).Count != 0)
                throw new InvalidOperationException("Automatic two-sided printing requires both pages of each selected sheet.");
            var result = await new PdfExporter().ExportAsync(order, pdf, options, source, exportProgress, pageNumbers: selectedPages);

            var layout = PdfExporter.GetLayout(options);
            var (devMode, driverReverses) = await Task.Run(() =>
            {
                var caps = PrintTicketXml.ParseCapabilities(PrinterDriver.GetCapabilities(printer, ticket));
                var forced = PrintTicketXml.ForcedSelections(
                    options.PaperSize == SilhouettePaperSize.Letter, layout.PageWidthMm > layout.PageHeightMm, caps);
                var validated = PrinterDriver.MergeAndValidate(printer, ticket, PrintTicketXml.BuildDelta(forced));
                var selections = PrintTicketXml.ReadSelections(validated);
                if (options.Backs == PdfBackPlacement.Alternated &&
                    (!selections.TryGetValue(PrintTicketXml.Duplex, out var duplex) || duplex != PrintTicketXml.TwoSidedLongEdge))
                    throw new InvalidOperationException("The driver turned off two-sided printing for these paper settings. No pages were sent.");

                var reverseOrder = PrintTicketXml.ReversePageOrderFeature(caps);
                bool? reversed = reverseOrder is not null && selections.TryGetValue(reverseOrder.Name, out var selectedOrder)
                    ? selectedOrder == reverseOrder.Options[1].Name
                    : null;
                return (PrinterDriver.ToDevMode(printer, validated), reversed);
            });

            var progress = new Progress<string>(s => ViewModel.Status = s);
            var jobName = options.TestSheet ? "Silhouette cut test" : options.Type == PdfExportType.Silhouette ? "Silhouette cards" : "Cards";
            var printedPages = result.Pages;
            if (options.Backs == PdfBackPlacement.AtEnd)
            {
                var frontSheets = pages.Where(page => !page.IsBack && selectedPages.Contains(page.Number))
                    .Select(page => page.Sheet).ToHashSet();
                var backSheets = pages.Where(page => page.IsBack && selectedPages.Contains(page.Number))
                    .Select(page => page.Sheet).ToArray();
                var frontCount = frontSheets.Count;
                if (frontCount > 0)
                    await PdfPrinting.PrintAsync(pdf, printer, devMode, 0, frontCount, jobName + " (fronts)", progress);
                if (backSheets.Length > 0)
                {
                    if (await ConfirmRefeedAsync(printer, frontSheets, backSheets, driverReverses))
                        await PdfPrinting.PrintAsync(pdf, printer, devMode, frontCount, backSheets.Length, jobName + " (backs)", progress);
                    else
                        printedPages = frontCount;
                }
            }
            else
            {
                await PdfPrinting.PrintAsync(pdf, printer, devMode, 0, result.Pages, jobName, progress);
            }

            ViewModel.Status = $"Sent {printedPages} page(s) to {printer}.";
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Printing failed", ex.Message);
        }
        finally
        {
            ViewModel.IsBusy = false;
        }
    }

    private async Task<bool> ConfirmRefeedAsync(string printer, IReadOnlySet<int> frontSheets,
        int[] backSheets, bool? driverReverses)
    {
        var order = driverReverses == true ? backSheets.Reverse() : backSheets;
        var orderText = driverReverses is null && backSheets.Length > 1
            ? $"Driver order is unknown. Use {string.Join(", ", backSheets)} if it prints in document order, "
              + $"or {string.Join(", ", backSheets.Reverse())} if it reverses."
            : $"Sheet feed order (first to last): {string.Join(", ", order)}.";
        var earlier = backSheets.Where(sheet => !frontSheets.Contains(sheet)).Order().ToArray();
        var text = (frontSheets.Count > 0
                ? $"Wait for the {frontSheets.Count} front sheet(s) sent to {printer} to finish.\n\n"
                : "No fronts were sent in this job.\n\n")
            + orderText + "\n"
            + (earlier.Length == 0 ? "" : $"Supply these previously printed sheets: {string.Join(", ", earlier)}.\n")
            + "\nLoad only the listed sheets. Use printed-side up in a cassette, blank-side up in the rear feed, "
            + "and feed the edge that came out first before the opposite edge. If you haven’t checked this printer and paper combination, "
            + "cancel and select a single back page to test first.";
        var prompt = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "Re-feed the sheets",
            Content = new ScrollViewer
            {
                MaxHeight = 340,
                Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
            },
            PrimaryButtonText = "Print backs",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        return await prompt.ShowAsync() == ContentDialogResult.Primary;
    }

    /// <summary>Uses the same explicit oversize acknowledgement for MPC project exports.</summary>
    private async Task<bool> ConfirmOversizeExportAsync()
    {
        if (!ViewModel.IsOversize)
        {
            return true;
        }

        var warning = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "Order is too large for one MPC project",
            Content = ViewModel.OversizeMessage + "\n\nExport anyway?",
            PrimaryButtonText = "Export anyway",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };

        return await warning.ShowAsync() == ContentDialogResult.Primary;
    }

    private async void OnSaveProject(object sender, RoutedEventArgs e) => await SaveProjectFromCommandAsync();

    private async Task SaveProjectFromCommandAsync()
    {
        if (!ViewModel.HasCards)
        {
            return;
        }

        if (_projectFilePath is not null)
        {
            await SaveProjectAsync(_projectFilePath);
            return;
        }

        await SaveProjectAsAsync();
    }

    private async void OnSaveProjectAs(object sender, RoutedEventArgs e) => await SaveProjectAsAsync();

    private async Task SaveProjectAsAsync()
    {
        if (!ViewModel.HasCards)
        {
            return;
        }

        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
            SuggestedFileName = "project",
        };
        picker.FileTypeChoices.Add("MPC Order Manager project", [".mpcproj"]);

        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);

        var file = await picker.PickSaveFileAsync();
        if (file is null)
        {
            return;
        }

        await SaveProjectAsync(file.Path);
    }

    private async Task SaveProjectAsync(string path)
    {
        try
        {
            await ViewModel.SaveProjectAsync(path);
            SetProjectFilePath(path);
            RememberRecentProject(path);
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Save project failed", ex.Message);
        }
    }

    /// <summary>
    /// Opens a .mpcproj project, replacing the current working set entirely (unlike Open XML,
    /// which merges into what's already loaded).
    /// </summary>
    private async void OnOpenProject(object sender, RoutedEventArgs e) => await OpenProjectAsync();

    private async Task OpenProjectAsync()
    {
        if (ViewModel.HasCards && !await ConfirmReplaceProjectAsync())
        {
            return;
        }

        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add(".mpcproj");

        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);

        var file = await picker.PickSingleFileAsync();
        if (file is null)
        {
            return;
        }

        await LoadProjectFileAsync(file.Path);
    }

    private async Task LoadProjectFileAsync(string path)
    {
        try
        {
            await ViewModel.LoadProjectAsync(path);
            SetProjectFilePath(path);
            RememberRecentProject(path);
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Open project failed", ex.Message);
        }
    }

    private void RememberRecentProject(string path)
    {
        ViewModel.AddRecentProject(path);
        FillRecentProjectsMenu();
    }

    private void FillRecentProjectsMenu()
    {
        OpenRecentItem.Items.Clear();
        if (ViewModel.RecentProjects.Count == 0)
        {
            OpenRecentItem.Items.Add(new MenuFlyoutItem { Text = "No recent projects", IsEnabled = false });
            return;
        }

        foreach (var path in ViewModel.RecentProjects)
        {
            var item = new MenuFlyoutItem { Text = Path.GetFileName(path), Tag = path };
            ToolTipService.SetToolTip(item, path);
            item.Click += OnOpenRecentProject;
            OpenRecentItem.Items.Add(item);
        }
    }

    private async void OnOpenRecentProject(object sender, RoutedEventArgs e)
    {
        var path = (string)((MenuFlyoutItem)sender).Tag;
        if (!File.Exists(path))
        {
            ViewModel.RemoveRecentProject(path);
            FillRecentProjectsMenu();
            await ShowMessageAsync("Open project failed", $"{path} no longer exists. It has been removed from recent projects.");
            return;
        }

        if (ViewModel.HasCards && !await ConfirmReplaceProjectAsync()) return;
        await LoadProjectFileAsync(path);
    }

    private async Task<bool> ConfirmReplaceProjectAsync()
    {
        var confirm = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "Open project?",
            // A dirty restored session can hold only empty groups, so there may be no cards to count.
            Content = ViewModel.HasCards
                ? $"This replaces the {ViewModel.Quantity} cards currently loaded with the contents of the project."
                : "This replaces the current project and its unsaved changes with the contents of the project.",
            PrimaryButtonText = "Open",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };

        return await confirm.ShowAsync() == ContentDialogResult.Primary;
    }

    private async void OnCreateGroup(object sender, RoutedEventArgs e) => await CreateGroupAsync();

    /// <summary>Prompts for a name and creates the group; returns its name, or null when cancelled or invalid.</summary>
    private async Task<string?> CreateGroupAsync()
    {
        var nameBox = new TextBox { PlaceholderText = "Group name" };
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "New group",
            Content = nameBox,
            PrimaryButtonText = "Create",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return null;
        }

        if (!ViewModel.CreateGroup(nameBox.Text))
        {
            ViewModel.Status = "Enter a group name that isn't already in use.";
            return null;
        }

        return nameBox.Text.Trim();
    }

    private async void OnBatchImport(object sender, RoutedEventArgs e) => await BatchImportAsync();

    private async Task BatchImportAsync()
    {
        var dialog = new BatchImportDialog(ViewModel, Hwnd) { XamlRoot = Content.XamlRoot };
        var result = await dialog.ShowAsync();

        if (result != ContentDialogResult.Primary || dialog.ResolvedSlots.Count == 0)
        {
            return;
        }

        await WithLoadingOverlayAsync(() =>
        {
            ViewModel.ImportBatch(dialog.GroupName, dialog.ResolvedSlots);
            return Task.CompletedTask;
        });
    }

    private static CardGroupViewModel? GroupFor(object sender) =>
        (sender as FrameworkElement)?.DataContext as CardGroupViewModel;

    private void OnAddCardToGroupTapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;
        if (GroupFor(sender) is { } group)
        {
            _ = AddNewCardAsync(slot => ViewModel.AddCardToGroup(group.SourceFile, slot));
        }
    }

    /// <summary>Where "Use Scryfall image" keeps downloaded fronts, one PNG per printing id.</summary>
    private static readonly string ScryfallImageDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MpcOrderManager", "scryfall");

    private void OnAddFromScryfallTapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;
        if (GroupFor(sender) is { } group)
        {
            _ = AddFromScryfallAsync(group.SourceFile);
        }
    }

    /// <summary>
    /// Picks a Scryfall printing, then adds a card bound to it at the end of the group: with MPC art
    /// found through ImageSearchDialog, or with Scryfall's own image and no placeholder (ADR 0002).
    /// </summary>
    private async Task AddFromScryfallAsync(string group)
    {
        var picker = new ScryfallPickerDialog(ViewModel, ScryfallPickerMode.Add) { XamlRoot = Content.XamlRoot };
        if (await picker.ShowAsync() == ContentDialogResult.None || picker.SelectedPrinting is not { } printing)
        {
            return;
        }

        if (picker.Action == ScryfallPickerAction.FindMpcArt)
        {
            await AddNewCardAsync(slot =>
            {
                slot.ScryfallId = printing.Id;
                ViewModel.AddCardToGroup(group, slot);
            }, printing.FrontFaceName);
            return;
        }

        string? failure = null;
        await WithLoadingOverlayAsync(async () =>
        {
            try
            {
                var path = await ViewModel.Scryfall.DownloadFrontPngAsync(printing, ScryfallImageDirectory);
                var newSlot = new CardSlot { FrontId = string.Empty, FrontName = string.Empty };
                newSlot.ApplyScryfallImage(path, printing.Id, printing.FrontFaceName);
                ViewModel.AddCardToGroup(group, newSlot);
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or IOException or FormatException)
            {
                failure = ex.Message;
            }
        });

        // After the overlay is gone, so the message is not shown over a loader.
        if (failure is not null)
        {
            await ShowMessageAsync("Could not download the Scryfall image", failure);
        }
    }

    /// <summary>
    /// Picks an image for a new card and hands its slot to <paramref name="add"/>, which places it
    /// (group "+" appends; "Add new card…" in the tile menu inserts after the tile).
    /// </summary>
    private async Task AddNewCardAsync(Action<CardSlot> add, string? seedQuery = null)
    {
        var dialog = new ImageSearchDialog(ViewModel, seedQuery, Hwnd) { XamlRoot = Content.XamlRoot };
        var result = await dialog.ShowAsync();

        if (result != ContentDialogResult.Primary)
        {
            return;
        }

        if (dialog.PendingCustomImagePath is { } localPath)
        {
            var name = await AskCustomImageNameAsync(localPath, suggestedName: null);
            if (!name.Accepted) return;
            await WithLoadingOverlayAsync(() =>
            {
                add(MainViewModel.NewLocalSlot(localPath, name.Name));
                return Task.CompletedTask;
            });
        }
        else if (dialog.SelectedId is { } selectedId)
        {
            await WithLoadingOverlayAsync(async () =>
            {
                var (name, query) = await PickedImageNameAsync(selectedId, dialog.LastSearchQuery);
                add(MainViewModel.NewDriveSlot(selectedId, name, query));
            });
        }
    }

    /// <summary>
    /// Covers the card area while <paramref name="work"/> runs (adding cards blocks the UI thread). Also
    /// busy, like the other card loads, so a drop or open cannot overlap and clear the overlay early.
    /// </summary>
    private async Task WithLoadingOverlayAsync(Func<Task> work)
    {
        ViewModel.IsBusy = true;
        ViewModel.IsLoadingCards = true;
        try
        {
            await Task.Delay(50); // let the overlay paint before synchronous card work blocks the UI thread
            await work();
        }
        finally
        {
            ViewModel.IsBusy = false;
            ViewModel.IsLoadingCards = false;
        }
    }

    /// <summary>
    /// Name/query stored for a Drive image picked in ImageSearchDialog: the catalogue's own
    /// "{name}.{ext}" and search query, or the dialog's search text when mpcfill.com cannot answer.
    /// </summary>
    private async Task<(string? Name, string? Query)> PickedImageNameAsync(string driveId, string? searchText)
    {
        MpcCardInfo? info = null;
        try
        {
            info = await ViewModel.LookupCardInfoAsync(driveId);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            // Offline/rate-limited: fall back to what the user searched for rather than the Drive id.
        }

        return (info?.OrderName ?? searchText, info?.SearchQ ?? searchText);
    }

    private async void OnRenameGroupTapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;
        if (GroupFor(sender) is not { } group)
        {
            return;
        }

        var nameBox = new TextBox { PlaceholderText = "Group name", Text = group.SourceFile };
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "Rename group",
            Content = nameBox,
            PrimaryButtonText = "Rename",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        if (!ViewModel.RenameGroup(group.SourceFile, nameBox.Text))
        {
            ViewModel.Status = "Enter a group name that isn't already in use.";
        }
    }

    private async void OnDeleteGroupTapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;
        if (GroupFor(sender) is not { } group)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "Delete group?",
            Content = $"This removes \"{group.SourceFile}\" and all {group.Cards.Count} card(s) in it.",
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            ViewModel.DeleteGroup(group.SourceFile);
        }
    }

    private async void OnGroupBackTapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;
        if (GroupFor(sender) is not { } group || await PickCardBackAsync() is not { } back)
        {
            return;
        }

        ViewModel.SetGroupBack(group.SourceFile, back);
        ViewModel.Status = $"Card back of \"{group.SourceFile}\" updated.";
    }

    /// <summary>Edits only the app-wide default card back, then offers it to groups still using the previous one.</summary>
    private async void OnDefaultCardback(object sender, RoutedEventArgs e)
    {
        var dialog = new CardbackPreviewDialog(ViewModel) { XamlRoot = Content.XamlRoot };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || await PickCardBackAsync() is not { } back)
        {
            return;
        }

        CardBack previous;
        try
        {
            previous = ViewModel.SetDefaultCardBack(back);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await ShowMessageAsync("Default card back not changed", ex.Message);
            return;
        }

        var newDefault = ViewModel.DefaultCardBack;
        ViewModel.Status = "Default card back updated.";

        var groups = ViewModel.GroupsUsing(previous);
        if (groups.Count == 0 || previous.IsSameAs(newDefault))
        {
            return;
        }

        var apply = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "Apply the new default?",
            Content = $"Apply the new default to {groups.Count} group(s) that use the previous default?",
            PrimaryButtonText = "Apply",
            CloseButtonText = "Keep",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await apply.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        foreach (var group in groups)
        {
            ViewModel.SetGroupBack(group, newDefault);
        }
    }

    /// <summary>
    /// Opens the tile's own flyout at the cursor. Selecting the card first means a subsequent
    /// Delete acts on what the user right-clicked rather than on a stale selection elsewhere.
    /// </summary>
    private void OnCardRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: CardSlotViewModel card } element)
        {
            return;
        }

        // Preserve an existing multi-selection that includes this card, so "Delete" can act on
        // the whole group (which may span multiple source-file sections); otherwise reduce the
        // selection to just the right-clicked tile.
        if (!card.IsSelected)
        {
            ClearSelection();
            card.IsSelected = true;
            _selectionAnchor = card;
        }

        if (FlyoutBase.GetAttachedFlyout(element) is not MenuFlyout flyout)
        {
            return;
        }

        // "Remove custom image" would be dead weight on a card that has no custom image, so it
        // is hidden rather than shown disabled. Located by name because the flyout lives in a
        // DataTemplate, where x:Bind cannot reach a converter (the lookup root is a Window).
        var boundToScryfall = SelectionOrCard(card).All(c => c.Slot.ScryfallId is not null);
        foreach (var item in flyout.Items)
        {
            if (item is MenuFlyoutItem { Name: "RemoveCustomImageItem" } removeItem)
            {
                // A placeholder-free front (ADR 0002) has nothing to revert to.
                removeItem.Visibility = card.CanRemoveCustomImage
                    ? Visibility.Visible : Visibility.Collapsed;
            }
            else if (item is MenuFlyoutItem { Name: "BindToScryfallItem" } bindItem)
            {
                // Already bound: the card details' "Change Scryfall card…" link edits the binding.
                bindItem.Visibility = boundToScryfall ? Visibility.Collapsed : Visibility.Visible;
            }
            else if (item is MenuFlyoutSubItem { Name: "MoveToGroupItem" } moveItem)
            {
                FillMoveToGroupMenu(moveItem, card);
            }
        }

        // ShowAttachedFlyout has no positional overload, so show it explicitly at the pointer.
        flyout.ShowAt(element, new FlyoutShowOptions
        {
            Position = e.GetPosition(element),
            ShowMode = FlyoutShowMode.Standard,
        });

        e.Handled = true;
    }

    /// <summary>
    /// Every other group in group order, then "+ New group…". Each entry moves the right-clicked
    /// card, or the whole selection when it is part of one.
    /// </summary>
    private void FillMoveToGroupMenu(MenuFlyoutSubItem menu, CardSlotViewModel card)
    {
        menu.Items.Clear();
        foreach (var group in ViewModel.GroupNames.Where(group => group != card.SourceFile))
        {
            var item = new MenuFlyoutItem { Text = group };
            item.Click += (_, _) => ViewModel.MoveCardsToGroup(SelectionOrCard(card), group);
            menu.Items.Add(item);
        }

        if (menu.Items.Count > 0)
        {
            menu.Items.Add(new MenuFlyoutSeparator());
        }

        var newGroup = new MenuFlyoutItem { Text = "+ New group…" };
        newGroup.Click += async (_, _) =>
        {
            var cards = SelectionOrCard(card);
            if (await CreateGroupAsync() is { } name)
            {
                ViewModel.MoveCardsToGroup(cards, name);
            }
        };
        menu.Items.Add(newGroup);
    }

    /// <summary>The selection when it includes <paramref name="card"/>, otherwise just that card.</summary>
    private List<CardSlotViewModel> SelectionOrCard(CardSlotViewModel card)
    {
        var selected = ViewModel.Cards.Where(c => c.IsSelected).ToList();
        return selected.Contains(card) ? selected : [card];
    }

    /// <summary>The view model behind the tile whose context-menu item was clicked.</summary>
    private static CardSlotViewModel? CardFor(object sender) =>
        (sender as FrameworkElement)?.DataContext as CardSlotViewModel;

    /// <summary>
    /// Stops the flip button's tap from bubbling to the tile's own Tapped handler
    /// (<see cref="OnCardTapped"/>), which would otherwise also open Update image every time the
    /// button is clicked on a selected card. The button's own Click/Command still fires normally.
    /// </summary>
    private void OnFlipButtonTapped(object sender, TappedRoutedEventArgs e) => e.Handled = true;

    /// <summary>
    /// Handles tile selection and opens Update image for an already-selected tile. Selection is tracked manually
    /// (<see cref="CardSlotViewModel.IsSelected"/>) rather than via native GridView selection,
    /// since each source-file section is its own GridView and ctrl/shift-click must be able to
    /// select across section boundaries. A plain click on an unselected card selects just that
    /// card; clicking it again opens Update image. Ctrl-click toggles it into/out of the
    /// selection; shift-click extends the selection from the last anchor card to this one, over
    /// the flat slot order. Details live in the context menu.
    /// </summary>
    private async void OnCardTapped(object sender, TappedRoutedEventArgs e)
    {
        if (CardFor(sender) is not { } card)
        {
            return;
        }

        var ctrl = IsKeyDown(VirtualKey.Control);
        var shift = IsKeyDown(VirtualKey.Shift);

        if (shift && _selectionAnchor is not null)
        {
            var cards = ViewModel.Cards;
            var from = cards.IndexOf(_selectionAnchor);
            var to = cards.IndexOf(card);
            if (from >= 0 && to >= 0)
            {
                ClearSelection();
                var (lo, hi) = from <= to ? (from, to) : (to, from);
                for (var i = lo; i <= hi; i++)
                {
                    cards[i].IsSelected = true;
                }
            }

            return;
        }

        if (ctrl)
        {
            card.IsSelected = !card.IsSelected;
            _selectionAnchor = card;
            return;
        }

        if (card.IsSelected)
        {
            await UpdateImageAsync(card);
            return;
        }

        ClearSelection();
        card.IsSelected = true;
        _selectionAnchor = card;
    }

    /// <summary>
    /// WinUI promotes a rapid second tap to DoubleTapped instead of sending it through the
    /// ordinary tap path, so open Update image explicitly for that gesture.
    /// </summary>
    private async void OnCardDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (CardFor(sender) is not { } card)
        {
            return;
        }

        if (!card.IsSelected)
        {
            ClearSelection();
            card.IsSelected = true;
            _selectionAnchor = card;
        }

        e.Handled = true;
        await UpdateImageAsync(card);
    }

    private void OnAddCardCopy(object sender, RoutedEventArgs e)
    {
        if (CardFor(sender) is { } card)
        {
            ViewModel.DuplicateCards(SelectionOrCard(card));
        }
    }

    private void OnAddNewCardAfter(object sender, RoutedEventArgs e)
    {
        if (CardFor(sender) is { } card)
        {
            _ = AddNewCardAsync(slot => ViewModel.AddCardAfter(card, slot));
        }
    }

    private async void OnShowCardDetails(object sender, RoutedEventArgs e)
    {
        if (CardFor(sender) is { } card)
        {
            await ShowCardDetailsAsync(card);
        }
    }

    /// <summary>Binds the right-clicked card, or the whole selection, to a picked Scryfall printing.</summary>
    private async void OnBindToScryfall(object sender, RoutedEventArgs e)
    {
        if (CardFor(sender) is not { } card)
        {
            return;
        }

        var cards = SelectionOrCard(card);
        await RunCardDialogAsync(() => BindToScryfallAsync(cards, card));
    }

    /// <summary>The picker opens searching the seed card's front name: the binding is the front's identity.</summary>
    private async Task BindToScryfallAsync(IReadOnlyList<CardSlotViewModel> cards, CardSlotViewModel seedCard)
    {
        var seedQuery = ScryfallClient.LookupName(seedCard.Slot.FrontName);
        var picker = new ScryfallPickerDialog(ViewModel, ScryfallPickerMode.Bind, cards.Count, seedQuery) { XamlRoot = Content.XamlRoot };
        if (await picker.ShowAsync() != ContentDialogResult.Primary || picker.SelectedPrinting is not { } printing)
        {
            return;
        }

        foreach (var bound in cards)
        {
            bound.SetScryfallBinding(printing.Id);
        }

        ViewModel.Status = $"Bound {cards.Count} card(s) to {printing.Name}.";
    }

    private Task ShowCardDetailsAsync(CardSlotViewModel card) => RunCardDialogAsync(async () =>
    {
        // Dialogs cannot nest: details closes before any follow-up dialog opens, then reopens on the same card.
        while (true)
        {
            var dialog = new CardDetailsDialog(ViewModel, card) { XamlRoot = Content.XamlRoot };
            await dialog.ShowAsync();
            switch (dialog.RequestedAction)
            {
                case CardDetailsAction.None: return;
                case CardDetailsAction.UpdateImage: await PickUpdatedImageAsync(card); break;
                case CardDetailsAction.CustomImage: await PickCustomImageAsync(card); break;
                case CardDetailsAction.RemoveCustomImage: ClearCustomImage(card); break;
                case CardDetailsAction.AddCopy: ViewModel.DuplicateCards([card]); break;
                case CardDetailsAction.MoveToGroup: ViewModel.MoveCardsToGroup([card], dialog.MoveTargetGroup!); break;
                case CardDetailsAction.MoveToNewGroup:
                    if (await CreateGroupAsync() is { } name)
                    {
                        ViewModel.MoveCardsToGroup([card], name);
                    }

                    break;
                case CardDetailsAction.EditScryfall: await BindToScryfallAsync([card], card); break;
                case CardDetailsAction.Flip: card.FlipCommand.Execute(null); break;
                case CardDetailsAction.Delete: ViewModel.RemoveCards([card]); return;
            }
        }
    });

    private async void OnUpdateImage(object sender, RoutedEventArgs e)
    {
        if (CardFor(sender) is { } card)
        {
            await UpdateImageAsync(card);
        }
    }

    private Task UpdateImageAsync(CardSlotViewModel card) => RunCardDialogAsync(() => PickUpdatedImageAsync(card));

    /// <summary>Runs one card dialog at a time; a second tap while one is open is ignored.</summary>
    private async Task RunCardDialogAsync(Func<Task> show)
    {
        if (_isShowingCardDialog)
        {
            return;
        }

        _isShowingCardDialog = true;
        try
        {
            await show();
        }
        finally
        {
            _isShowingCardDialog = false;
        }
    }

    private async Task PickUpdatedImageAsync(CardSlotViewModel card)
    {
        var seedQuery = card.ShowingBack
            ? card.Slot.BackQuery ?? card.Slot.BackName
            : card.Slot.FrontQuery ?? card.Slot.FrontName;

        var dialog = new ImageSearchDialog(ViewModel, seedQuery, Hwnd) { XamlRoot = Content.XamlRoot };
        var result = await dialog.ShowAsync();

        if (result != ContentDialogResult.Primary)
        {
            return;
        }

        if (dialog.PendingCustomImagePath is { } localPath)
        {
            var name = await AskCustomImageNameAsync(localPath, card.ShowingBack ? card.Slot.BackName : card.Slot.FrontName);
            if (!name.Accepted) return;
            card.SetCustomImage(localPath, name.Name);
        }
        else if (dialog.SelectedId is { } selectedId)
        {
            var (name, query) = await PickedImageNameAsync(selectedId, dialog.LastSearchQuery ?? seedQuery);
            if (card.ShowingBack) card.SetBackImageId(selectedId, name, query);
            else card.SetFrontImageId(selectedId, name, query);
        }
        else return;

        ViewModel.Status = $"Slot {card.SlotLabel} image updated.";
        _ = ViewModel.ValidateAgainstApiAsync();
    }

    /// <summary>
    /// Picks a card back for a group or the default: a Drive back, or a local file plus its
    /// placeholder. Null when cancelled.
    /// </summary>
    private async Task<CardBack?> PickCardBackAsync()
    {
        var dialog = new CardbackSearchDialog(ViewModel, Hwnd) { XamlRoot = Content.XamlRoot };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || dialog.SelectedId is not { } selectedId)
        {
            return null;
        }

        // A plain Drive pick replaces any previous custom back, like SetFrontImageId does for fronts.
        if (dialog.PendingCustomImagePath is not { } localPath)
        {
            var info = await ViewModel.LookupCardInfoAsync(selectedId);
            return new CardBack(selectedId, info?.OrderName, info?.SearchQ);
        }

        var placeholderName = (await ViewModel.LookupCardInfoAsync(selectedId))?.Name;
        if (string.IsNullOrWhiteSpace(placeholderName))
        {
            var name = await AskCustomImageNameAsync(localPath, suggestedName: null);
            if (!name.Accepted) return null;
            placeholderName = name.Name;
        }

        return new CardBack(selectedId, string.IsNullOrWhiteSpace(placeholderName) ? selectedId : placeholderName, null, localPath);
    }

    private async void OnSetCustomImage(object sender, RoutedEventArgs e)
    {
        if (CardFor(sender) is { } card)
        {
            await PickCustomImageAsync(card);
        }
    }

    private async Task PickCustomImageAsync(CardSlotViewModel card)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
        foreach (var ext in (string[])[".png", ".jpg", ".jpeg", ".webp", ".bmp"])
        {
            picker.FileTypeFilter.Add(ext);
        }

        WinRT.Interop.InitializeWithWindow.Initialize(picker, Hwnd);

        var file = await picker.PickSingleFileAsync();
        if (file is null)
        {
            return;
        }

        var destinationPath = CustomImagePaths.NewCroppedFilePath();
        var cropDialog = new ImageCropDialog(file.Path, destinationPath) { XamlRoot = Content.XamlRoot };
        var cropResult = await cropDialog.ShowAsync();
        if (cropResult != ContentDialogResult.Primary || cropDialog.CroppedImagePath is not { } croppedPath)
        {
            return;
        }

        var name = await AskCustomImageNameAsync(croppedPath, card.ShowingBack ? card.Slot.BackName : card.Slot.FrontName);
        if (!name.Accepted) return;
        card.SetCustomImage(croppedPath, name.Name);
        ViewModel.Status = $"Slot {card.SlotLabel} now uses {Path.GetFileName(file.Path)}.";
    }

    private async Task<(bool Accepted, string? Name)> AskCustomImageNameAsync(string path, string? suggestedName)
    {
        var nameBox = new TextBox
        {
            Text = suggestedName ?? string.Empty,
            PlaceholderText = "Optional name for search and export",
        };
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "Name local image",
            Content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = Path.GetFileName(path), Opacity = 0.7 },
                    nameBox,
                },
            },
            PrimaryButtonText = "Use image",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return (false, null);
        }

        return (true, string.IsNullOrWhiteSpace(nameBox.Text) ? null : nameBox.Text.Trim());
    }

    private void OnClearCustomImage(object sender, RoutedEventArgs e)
    {
        if (CardFor(sender) is { } card)
        {
            ClearCustomImage(card);
        }
    }

    private void ClearCustomImage(CardSlotViewModel card)
    {
        if (!card.HasCustomImage)
        {
            ViewModel.Status = "That card is not using a custom image.";
            return;
        }

        card.SetCustomImage(null);
        ViewModel.Status = $"Slot {card.SlotLabel} restored to its original image.";
    }

    /// <summary>
    /// Deletes the right-clicked card, or the whole selection when it is part of one.
    /// </summary>
    private void OnDeleteCard(object sender, RoutedEventArgs e)
    {
        if (CardFor(sender) is { } card)
        {
            ViewModel.RemoveCards(SelectionOrCard(card));
        }
    }

    private void OnRemoveSelected(object sender, RoutedEventArgs e) => RemoveSelectedCards();

    private void RemoveSelectedCards()
    {
        var selected = ViewModel.Cards.Where(c => c.IsSelected).ToList();
        if (selected.Count == 0)
        {
            ViewModel.Status = "Select one or more cards first (Ctrl/Shift-click for multiple).";
            return;
        }

        ViewModel.RemoveCards(selected);
    }

    private void OnExpandAllGroups(object sender, RoutedEventArgs e)
    {
        foreach (var group in ViewModel.GroupedCards)
        {
            group.IsExpanded = true;
        }
    }

    private void OnCollapseAllGroups(object sender, RoutedEventArgs e)
    {
        foreach (var group in ViewModel.GroupedCards)
        {
            group.IsExpanded = false;
        }
    }

    private void OnShrinkCards(object sender, RoutedEventArgs e) => CardSizeSlider.Value -= 1;

    private void OnGrowCards(object sender, RoutedEventArgs e) => CardSizeSlider.Value += 1;

    // The slider is the single writer of the size step; the -/+ buttons just move it (it clamps to 0..4).
    private void OnCardSizeSliderValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (ViewModel is not null)
        {
            ViewModel.CardLayout.SizeStep = (int)Math.Round(e.NewValue);
        }
    }

    // ListView Padding (2 x 12) plus room for its vertical scrollbar.
    private void OnGroupListSizeChanged(object sender, SizeChangedEventArgs e) =>
        ViewModel.CardLayout.AvailableWidth = Math.Max(0, e.NewSize.Width - 40);

    private void OnGroupListLoaded(object sender, RoutedEventArgs e)
    {
        if (_groupScrollViewer is not null)
        {
            return;
        }

        _groupScrollViewer = FindDescendant<ScrollViewer>(GroupList);
        if (_groupScrollViewer is not null)
        {
            _groupScrollViewer.ViewChanged += (_, _) => UpdateStickyGroupHeader();
        }
    }

    private static T? FindDescendant<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
            {
                return match;
            }

            if (FindDescendant<T>(child) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    /// <summary>
    /// Shows the header of the expanded group whose own header has scrolled above the list while
    /// some of its cards are still visible; hides the overlay when there is none.
    /// </summary>
    private void UpdateStickyGroupHeader()
    {
        CardGroupViewModel? current = null;
        for (var i = 0; i < ViewModel.GroupedCards.Count; i++)
        {
            // Unrealised (virtualised) containers are far from the viewport, so skipping them is safe.
            if (GroupList.ContainerFromIndex(i) is not ListViewItem container
                || ViewModel.GroupedCards[i] is not { IsExpanded: true } group)
            {
                continue;
            }

            var top = container.TransformToVisual(GroupList).TransformPoint(default).Y;
            if (top < -0.5 && top + container.ActualHeight > 0)
            {
                current = group;
                break;
            }
        }

        StickyGroupHeaderContent.Content = current;
        StickyGroupHeader.Visibility = current is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnStickyGroupHeaderTapped(object sender, TappedRoutedEventArgs e)
    {
        if (StickyGroupHeaderContent.Content is not CardGroupViewModel group)
        {
            return;
        }

        group.IsExpanded = !group.IsExpanded;
        GroupList.ScrollIntoView(group, ScrollIntoViewAlignment.Leading);
        QueueStickyGroupHeaderUpdate();
    }

    private async void OnNewProject(object sender, RoutedEventArgs e) => await NewProjectAsync();

    private async Task NewProjectAsync()
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "Start a new project?",
            Content = $"This removes all {ViewModel.Quantity} cards from the current project.",
            PrimaryButtonText = "New project",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            ViewModel.Reset();
            // With nothing left and no path, this deletes the session files.
            SetProjectFilePath(null);
        }
    }

    /// <summary>
    /// Kicks off the image fetch only once a tile is actually realised, so opening a large
    /// order does not queue hundreds of downloads for cards that are never scrolled to.
    /// </summary>
    private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue)
        {
            if (args.Item is CardSlotViewModel recycled)
            {
                recycled.CancelLoad();
            }

            return;
        }

        if (args.Item is CardSlotViewModel card)
        {
            _ = card.LoadImageAsync();
        }
    }

    private void OnGroupHandleDragStarting(UIElement sender, DragStartingEventArgs args)
    {
        if ((sender as FrameworkElement)?.DataContext is not CardGroupViewModel group)
        {
            args.Cancel = true;
            return;
        }

        args.Data.SetText($"MpcOrderManagerGroup:{group.SourceFile}");
        args.Data.RequestedOperation = DataPackageOperation.Move;
        args.AllowedOperations = DataPackageOperation.Move;
    }

    private async void OnGroupDragOver(object sender, DragEventArgs args)
    {
        var view = args.DataView;
        var hasText = view.Contains(StandardDataFormats.Text);
        if (!hasText && !view.Contains(StandardDataFormats.WebLink))
        {
            return;
        }

        // Handled keeps the root handler from overriding the answer given here.
        args.Handled = true;
        DropOverlay.Visibility = Visibility.Collapsed;
        var deferral = args.GetDeferral();
        try
        {
            if (hasText && (await view.GetTextAsync()).StartsWith(GroupDragPrefix, StringComparison.Ordinal))
            {
                args.AcceptedOperation = DataPackageOperation.Move;
                args.DragUIOverride.Caption = "Drop to place before this category";
            }
            else if ((sender as FrameworkElement)?.DataContext is CardGroupViewModel group
                && (await GetDroppedLinksAsync(view)).Any(LinkImporter.IsSupported))
            {
                args.AcceptedOperation = DataPackageOperation.Copy;
                args.DragUIOverride.Caption = $"Add cards to \"{group.SourceFile}\"";
            }
            else
            {
                args.AcceptedOperation = DataPackageOperation.None;
            }
        }
        catch (Exception)
        {
            args.AcceptedOperation = DataPackageOperation.None;
        }
        finally
        {
            deferral.Complete();
        }
    }

    private async void OnGroupDrop(object sender, DragEventArgs args)
    {
        args.Handled = true;
        DropOverlay.Visibility = Visibility.Collapsed;
        if ((sender as FrameworkElement)?.DataContext is not CardGroupViewModel target
            || !args.DataView.Contains(StandardDataFormats.Text) && !args.DataView.Contains(StandardDataFormats.WebLink))
        {
            return;
        }

        var deferral = args.GetDeferral();
        List<string> links;
        try
        {
            if (args.DataView.Contains(StandardDataFormats.Text))
            {
                var text = await args.DataView.GetTextAsync();
                if (text.StartsWith(GroupDragPrefix, StringComparison.Ordinal))
                {
                    ViewModel.MoveGroup(text[GroupDragPrefix.Length..], target.SourceFile);
                    return;
                }
            }

            links = (await GetDroppedLinksAsync(args.DataView)).Where(LinkImporter.IsSupported).ToList();
        }
        catch (Exception ex)
        {
            await ShowMessageAsync("Could not read the dropped links", ex.Message);
            return;
        }
        finally
        {
            deferral.Complete();
        }

        if (links.Count > 0)
        {
            await AddDroppedLinksAsync(links, target.SourceFile);
        }
    }

    private static async Task<IReadOnlyList<string>> GetDroppedLinksAsync(DataPackageView view)
    {
        if (view.Contains(StandardDataFormats.WebLink))
        {
            return [(await view.GetWebLinkAsync()).AbsoluteUri];
        }

        if (view.Contains(StandardDataFormats.Text))
        {
            return (await view.GetTextAsync())
                .Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Where(t => t.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    || t.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        return [];
    }

    private async Task AddDroppedLinksAsync(IReadOnlyList<string> links, string groupName)
    {
        if (ViewModel.IsBusy)
        {
            ViewModel.Status = "Wait for the current operation to finish before dropping cards.";
            return;
        }

        ViewModel.IsBusy = true;
        ViewModel.BeginImport([groupName]);
        ViewModel.Status = $"Adding {links.Count} dropped link(s)…";
        try
        {
            var result = await LinkImporter.ImportAsync(
                ViewModel.Api, ViewModel.CurrentSearchFilters, links, groupName,
                rateLimitWait: new Progress<TimeSpan>(wait => ViewModel.Status = RateLimitRetryPolicy.WaitingMessage(wait)),
                scryfall: ViewModel.Scryfall);
            if (result.Slots.Count > 0)
            {
                ViewModel.ImportBatch(groupName, result.Slots);
                if (result.UnresolvedCount > 0)
                {
                    ViewModel.Status += $" {result.UnresolvedCount} link(s) could not be used.";
                }
            }
            else
            {
                await ShowMessageAsync(
                    "No cards added",
                    result.Warnings.Count > 0
                        ? string.Join(" ", result.Warnings.Distinct())
                        : "None of the dropped links matched a card.");
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidDataException)
        {
            await ShowMessageAsync("Could not add dropped cards", ex.Message);
        }
        finally
        {
            ViewModel.EndImport([groupName]);
            ViewModel.IsBusy = false;
        }
    }

    private void OnCardsDragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        if (args.DropResult != DataPackageOperation.None
            && sender.DataContext is CardGroupViewModel group)
        {
            ViewModel.ReorderCards(group.SourceFile, group.Cards.ToList());
        }
    }

    private async Task ShowMessageAsync(string title, string message)
    {
        await new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = title,
            Content = message,
            CloseButtonText = "OK",
        }.ShowAsync();
    }
}

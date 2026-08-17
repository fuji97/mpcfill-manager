# MPC Order Manager codebase audit

Audit date: 2026-08-17  
Scope: correctness, undesirable behaviours, security, duplication, test coverage, and documentation.  
No source files were changed as part of the audit.

## Executive summary

The project is generally well structured and heavily commented, but it has four high-impact defects that can export incorrect printable artwork or corrupt saved state. The most serious problems are the custom-cardback merge identity being reduced to a Drive placeholder ID, and image filename collision handling being disconnected from the XML writer.

| Severity | Count | Main themes |
| --- | ---: | --- |
| High | 4 | Wrong cardback/image exported; partial package output; lossy project saves |
| Medium | 6 | UI crashes, async races, cache concurrency, resource exhaustion |
| Low / maintainability | 5 | Duplication, lifecycle leaks, performance, stale documentation |

## High-severity findings

### 1. Custom cardbacks sharing a placeholder ID can silently print the wrong back

`OrderMerger.FindCardbackOptions` correctly treats `(CardbackId, CustomCardbackImagePath)` as the identity of an option. The conflict dialog then discards the custom image path and returns only `CardbackId`. `OrderMerger.Merge` also compares only that ID.

If two orders use different local cardback files with the same placeholder ID, both orders are treated as having selected the winning back. The merger copies the first matching custom image to the result, while cards from the second order silently use that first image.

Relevant code:

- `src/MpcOrderManager/Services/OrderMerger.cs`, lines 32-40 and 62-85
- `src/MpcOrderManager/Views/CardbackConflictDialog.xaml.cs`, lines 15-23 and 49-58
- `src/MpcOrderManager/MainWindow.xaml.cs`, lines 800-805

The existing test only proves that two choices appear; it never merges those choices.

Recommendation: pass a complete `CardbackOption`, or a stable composite option key, from the dialog into `Merge`. Every custom back not selected must be rejected as unrepresentable rather than silently treated as identical.

### 2. Collision-renamed custom image files are not reflected in `order.xml`

`OrderPackageExporter.CustomImageWorkList` resolves filename collisions with `FilenameSanitizer.MakeUnique`. `OrderXmlSerializer.Build` independently derives the filename again with `LocalFileName`, with no knowledge of the unique name chosen during copying.

Consequences:

- Two different custom fronts that sanitize to the same name both reference the first filename.
- A custom cardback colliding with a front can reference the front file instead of its own file.
- The collision-renamed file exists in `cards/` but is not referenced by the order.

Relevant code:

- `src/MpcOrderManager/Services/OrderPackageExporter.cs`, lines 99-127
- `src/MpcOrderManager/Services/OrderXmlSerializer.cs`, lines 122-150 and 183-189

The collision test asserts that both files exist and have distinct contents, but does not assert that the XML references both names:

- `tests/MpcOrderManager.Tests/OrderPackageExporterTests.cs`, lines 204-229

Recommendation: build a single image-path-to-exported-filename mapping and pass it to both the XML writer and the copy phase. Add end-to-end tests that parse the resulting XML and verify every Local File ID exists exactly once in `cards/`.

### 3. Exporting into an existing package can reuse stale artwork

Package export writes directly into the selected directory, saves `order.xml` before copying images, and catches every image-copy exception. It neither stages the output nor removes stale files.

If a selected source image has been moved but an older file with the same name remains in `cards/`, the package can contain new XML paired with old artwork. Cancellation or a mid-export failure can likewise leave a partially updated package.

Relevant code:

- `src/MpcOrderManager/Services/OrderPackageExporter.cs`, lines 44-88

Recommendation: build and validate the package in a sibling temporary directory, then replace the final directory only after all required local images are copied successfully. A failed image copy should make the package incomplete/failed rather than potentially printable with stale art.

### 4. Saving a project with a missing custom image loses its placeholder identity

`ProjectSerializer.Save` silently skips a missing custom image, but still writes the `Local File` XML form. On load, the embedded image is absent, so the slot is no longer custom; its front identity becomes the exported filename instead of the original placeholder Drive ID. A missing custom global back has the same failure mode.

Relevant code:

- `src/MpcOrderManager/Services/ProjectSerializer.cs`, lines 58-74 and 164-210
- `src/MpcOrderManager/Services/OrderXmlSerializer.cs`, lines 134-145

The test only verifies that `HasCustomFrontImage` becomes false and does not verify the preserved front identity:

- `tests/MpcOrderManager.Tests/ProjectSerializerTests.cs`, lines 211-228

Recommendation: fail save with an actionable list of unavailable images, or store placeholder identity separately and restore it when an image could not be embedded.

## Medium-severity findings

### 5. Batch import can terminate the app on normal input or network failures

`OnPreviewClicked` is an `async void` UI event handler with a `try/finally` but no `catch`. Exceptions from search, JSON parsing, deck fetching, or parsing therefore escape through the UI dispatcher. Text parsing also calls `int.Parse` on unbounded user input, so a very large quantity causes `OverflowException`.

Relevant code:

- `src/MpcOrderManager/Views/BatchImportDialog.xaml.cs`, lines 54-85
- `src/MpcOrderManager/Services/BatchImportParser.cs`, line 62

Recommendation: use `int.TryParse`, enforce a practical quantity limit, and catch expected `HttpRequestException`, JSON, and parsing exceptions at the dialog boundary to show a status message.

### 6. API validation races and does not surface broken card backs

Validation is started fire-and-forget after loading and mutations. Several validations can overlap; an older response can apply its missing-ID state to a newer collection. Although per-slot back IDs are sent to the API, only front IDs result in a visible missing marker. The global cardback is not checked at all.

Relevant code:

- `src/MpcOrderManager/ViewModels/MainViewModel.cs`, lines 262 and 270-310

Recommendation: retain one cancellable/versioned validation task and apply its result only if it is current. Track missing front, per-slot back, and global-back identities independently.

### 7. ImageCache shares cancellation incorrectly and races full-image downloads

For thumbnails, the shared in-flight task inherits the cancellation token of the first caller. Cancelling that tile cancels every other tile awaiting the same ID; later callers cannot independently cancel their wait. Full-image downloads are not deduplicated and use the same `.tmp` target, so concurrent requests can race.

Relevant code:

- `src/MpcOrderManager/Services/ImageCache.cs`, lines 38-61
- `src/MpcOrderManager/Services/ImageCache.cs`, lines 69-109

Downloads also buffer whole responses without maximum size or image/content-type validation, allowing HTML/error responses to be cached and large responses to consume substantial memory.

Recommendation: share downloads without attaching a caller cancellation token; let each caller cancel only its own await. Deduplicate full images as well, use unique temporary files, stream with size limits, and validate decoded image content before promoting it into the cache.

### 8. Untrusted `.mpcproj` files have no resource limits

Project loading parses XML and extracts archive entries without limits on XML size, archive entry count, expansion ratio, individual image size, or total extracted bytes. Exact entry lookups and `Path.GetFileName` help avoid path traversal, but crafted archives can still exhaust memory or disk.

Relevant code:

- `src/MpcOrderManager/Services/ProjectSerializer.cs`, lines 97-210

Recommendation: set strict maximums for project XML size, archive entry count, individual entry size, aggregate extraction size, and image dimensions.

### 9. Project save is non-atomic

An existing project file is deleted before its replacement archive is created. A later compression or write failure permanently loses the previous project.

Relevant code:

- `src/MpcOrderManager/Services/ProjectSerializer.cs`, lines 78-83

Recommendation: create the archive as a temporary sibling file and atomically replace the destination only after successful completion.

### 10. Project provenance leaks paths and becomes stale

Projects include absolute source-file paths, exposing usernames and private directory layouts when shared. `LoadedFilePaths` is not cleared by “Clear all,” is not pruned when groups are deleted, and includes attempted paths rather than only successfully loaded files.

Relevant code:

- `src/MpcOrderManager/Services/ProjectSerializer.cs`, lines 258-262
- `src/MpcOrderManager/ViewModels/MainViewModel.cs`, lines 252-257 and 457-459
- `src/MpcOrderManager/MainWindow.xaml.cs`, lines 759-776

Recommendation: make full-path provenance opt-in, or store just display names by default. Keep provenance synchronized with successful source membership.

## Duplicate code and maintainability

The largest duplication is between `ImageSearchDialog` and `CardbackSearchDialog`. Both independently implement responsive grid sizing, paging, cancellation, thumbnail loading, selection state, local-file crop transitions, and notifier classes.

Relevant code:

- `src/MpcOrderManager/Views/ImageSearchDialog.xaml.cs`, lines 242-290 and 522-584
- `src/MpcOrderManager/Views/CardbackSearchDialog.xaml.cs`, lines 159-204 and 257-318

Other duplication includes:

- Near-identical oversize confirmation dialogs in both export handlers.
- Thumbnail and full-image download logic in `ImageCache`.
- Custom-cardback mutation logic in the model and view model.
- Aspect-ratio calculation in both `ImageCropper` and `ImageCropControl`.

Recommendation: extract a reusable paged image-picker controller/view model and shared export preflight. Centralizing filename mapping is especially important because it removes a current print-integrity defect.

## Additional undesirable behaviours

- Bulk load, import, and delete mutate `ObservableCollection` one slot at a time. Each mutation rebuilds displayed cards and groups, making large operations approximately quadratic.
- `IsBusy` drives only the progress ring; toolbar actions remain available during load/export, allowing reentrant operations.
- `MainViewModel.Dispose` is never called. `CardbackConflictDialog` also owns an `ImageCache` it never disposes.
- XML parsing silently overwrites duplicate slot declarations and compacts sparse slots instead of validating the documented input invariants.

Relevant code:

- `src/MpcOrderManager/ViewModels/MainViewModel.cs`, lines 41-51 and 569-583
- `src/MpcOrderManager/MainWindow.xaml`, lines 41-72 and 325-332
- `src/MpcOrderManager/App.xaml.cs`, lines 11-15
- `src/MpcOrderManager/Views/CardbackConflictDialog.xaml.cs`, line 28
- `src/MpcOrderManager/Services/OrderXmlSerializer.cs`, lines 51-76

## Documentation gaps and stale documentation

The public README omits major current workflows:

- `.mpcproj` save/load behaviour and privacy implications.
- Package export overwrite/failure semantics.
- Custom-image placeholders and crop workflow.
- Batch text, CSV, and URL import, including supported deck sites.
- Cache locations, retention, and cleanup.
- Real-corpus test configuration.

The API research document is stale: it says search is not yet called and documents `queries` as an object, while the implementation sends an array.

Relevant code and documentation:

- `README.md`
- `docs/mpcfill-api-research.md`, lines 7 and 49-58
- `src/MpcOrderManager/Services/MpcFillApiClient.cs`, lines 146-155

The repository also has no visible CI workflow, `global.json`, dependency lock file, `SECURITY.md`, contribution guide, changelog, or license.

## Verification performed

- `dotnet build MpcOrderManager.slnx` succeeded with 0 warnings and 0 errors.
- The WinUI executable was launched; its “MPC Order Manager” main window appeared successfully.
- Tests: 162 passed, 5 skipped, 2 failed because the real-order corpus was absent and two theories received no data.
- A live NuGet advisory scan found no known vulnerable direct or transitive packages.
- No hardcoded credentials, command injection, or obvious SSRF path was found.

## Recommended repair order

1. Preserve the complete custom-cardback option identity through merge resolution.
2. Create one image filename map shared by XML generation, package copying, and project serialization.
3. Make package and project writes transactional; never tolerate missing local artwork silently for a printable output.
4. Make batch-import parsing/network failures safe and user-visible.
5. Version/cancel validation and correct missing-back reporting.
6. Harden cache and project/archive resource handling.
7. Consolidate duplicated picker and export logic, then improve large-order batching and lifecycle disposal.
8. Update the README and API research documentation; add CI and project-policy files.

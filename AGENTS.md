# AGENTS.md

This file provides guidance to AI agents when working with code in this repository.

## Commands

```bash
dotnet build MpcOrderManager.slnx
dotnet test  MpcOrderManager.slnx
dotnet run   --project src/MpcOrderManager/MpcOrderManager.csproj

# One test / one class
dotnet test MpcOrderManager.slnx --filter "FullyQualifiedName~SparseBacks_SurviveRoundTrip"
dotnet test MpcOrderManager.slnx --filter "FullyQualifiedName~OrderMergerTests"
```

The solution is `.slnx` (not `.sln`) — passing `MpcOrderManager.sln` fails with MSB1009.

### Verifying the app actually runs

`dotnet build` succeeding does **not** mean the app starts — WinUI 3 startup failures and clean
shutdowns both produce exit code 0. Confirm a window really appeared:

```powershell
$exe = "src\MpcOrderManager\bin\Debug\net10.0-windows10.0.26100.0\win-x64\MpcOrderManager.exe"
$p = Start-Process $exe -PassThru; Start-Sleep -Seconds 10
$proc = Get-Process -Id $p.Id -ErrorAction SilentlyContinue
if ($proc -and $proc.MainWindowHandle -ne 0) { "OK: $($proc.MainWindowTitle)"; Stop-Process -Id $p.Id -Force }
```

## Changes, pull requests, and releases

- Commit with the git identity already configured for the user (global/`includeIf` config). Never set a repository-local `user.name`/`user.email`, never override `GIT_AUTHOR_*`/`GIT_COMMITTER_*`, and never invent a placeholder author such as "MPC Order Manager Contributors" or add `Co-authored-by` trailers for one.
- Work on a short-lived `feat/`, `fix/`, `docs/`, or `chore/` branch followed by a brief kebab-case description. Normal changes go through a pull request and are squash-merged.
- Local work-in-progress commits may use any message style. The pull-request title becomes the squash commit and **must** use Conventional Commits: `type(scope)!: summary` (scope and `!` optional). CI accepts `feat`, `fix`, `perf`, `refactor`, `docs`, `test`, `build`, `ci`, `chore`, and `revert`; scopes must begin with a lowercase alphanumeric character and may contain lowercase alphanumerics, `.`, `_`, `/`, or `-`.
- Use `feat` for user-facing capabilities, `fix` for bug fixes, and `perf` only for measured performance improvements. Mark breaking changes with `!` immediately before the colon. Examples: `feat(search): add source presets`, `fix(export): preserve custom cardbacks`, `docs: clarify portable installation`, `feat!: change the project format`.
- Do not edit `CHANGELOG.md` or `version.txt` in normal feature branches. Release Please consumes squash commits on `main`, maintains one automated release pull request, updates those files, and selects the semantic version: features bump minor; fixes and performance work bump patch; breaking changes bump minor while the project remains below 1.0.
- Merge the automated release pull request only when the accumulated changes are ready to ship. The release workflow creates a draft GitHub Release, rebuilds and tests the released revision, produces and verifies x64 and ARM64 setup and portable artifacts, uploads them, then publishes the release only if every prior step succeeds.
- Releases use the repository `GITHUB_TOKEN`; no personal access token is required. Repository administrators must enable squash merging and allow GitHub Actions to create pull requests.

## Architecture

### Three projects, and why

| Project | Role |
|---|---|
| `src/MpcOrderManager.Core` | UI-free library. **Compiles the `.cs` files that physically live under `src/MpcOrderManager/{Models,Services}`** via `<Compile Include="../MpcOrderManager/...">`. |
| `src/MpcOrderManager` | The WinUI 3 app. `<Compile Remove="Models/**;Services/**">` so those types aren't compiled twice. |
| `tests/MpcOrderManager.Tests` | xUnit, references Core only — so tests never need the Windows App SDK. |

**Consequence:** adding a new file under `Models/` or `Services/` is picked up automatically
(both are globbed in `MpcOrderManager.Core.csproj`).

Code in Models/Services must stay UI-free (no `Microsoft.UI.*`) or Core stops compiling.

### The central design decision: flat slots

The XML groups cards **by image** — one `<card>` entry can own several slots (`<slots>34,35,36</slots>`).
Everything in this app instead works on a **flat list of physical cards** (`MpcOrder.Slots`), where a
slot's *index in the list is its slot number*. `OrderXmlSerializer` expands on load and regroups on
save. This is what makes deletion and renumbering trivial — delete from the list and indices are
implicitly correct.

### Order XML invariants (verified against a real 12-file corpus)

- Slots are 0-based and contiguous; `quantity == max(slot) + 1`.
- Input is validated, not repaired: duplicate, sparse, negative, orphaned-back, or quantity-mismatched
  slot declarations must fail load rather than being overwritten or compacted.
- `<backs>` is **sparse** — only slots overriding the global `<cardback>` appear.
  In the app, backs belong to groups (see below); `MpcOrder.WithResolvedBacks()` turns group backs
  back into this one-global-plus-overrides shape for every exporter.
- `<bracket>` is the smallest value in MPC's ladder that fits the quantity. **Always recomputed on
  export, never carried over from input.** Ladder in `BracketCalculator` matches mpc-autofill's own
  frontend constants; max project size is 612.

### Card backs belong to groups (ADR 0001)

Every group has a **group back** (`MpcOrder.GroupBacks` / `MainViewModel._groupBacks`, keyed like
`CardSlot.SourceFile`, a `CardBack` record). It is never copied into `CardSlot.BackId`: that field
holds only **card back overrides**, which take precedence (`MpcOrder.EffectiveBack`). A card moved
to another group therefore adopts that group's back while its own override stays. A group back is
a snapshot: a user-created group copies the app-wide **default card back** (`AppSettings.DefaultCardBack`
in `app-settings.json`; a custom image is copied to `%LocalAppData%/MpcOrderManager/cardbacks/`
and never deleted, because groups snapshot the path), and a group created by opening an order XML
takes that file's `<cardback>`, or the default if it has none. "Default card back…" edits only
the default, then offers to apply it to groups that still use the previous one; the layers-icon
button in each group header (`OnGroupBackTapped`) sets that group's back. The icon turns accent
coloured when the group's back differs from the default (`CardGroupViewModel.IsDefaultBack`, kept
current by `MainViewModel.ShowGroupBack`), and its tooltip shows the back image.

**The safety property:** no card may silently change which back it prints with. Opening an XML
into a same-named group whose back differs pins each incoming card's own back as a card back
override (`OrderMerger.Merge`); there is no conflict dialog any more. On export,
`WithResolvedBacks()` makes the back used by the most cards `<cardback>` (tie: the back whose first
card comes first) and gives every other card an explicit `<backs>` entry (`Local File` for a custom
image). `CardbackIntegrityTests` asserts this across the whole sample corpus — treat it as a
load-bearing invariant, not an incidental test. Known XML limit: an *empty* back cannot be a
per-card override, so a backless card exported beside a winning `<cardback>` prints that back,
as backless orders always did.

Merging **keeps duplicates**: two 100-card orders always merge to 200 cards.

### The two top bars

Use **Window Command Title Bar** for `MainWindow.xaml`'s `TopBar` (row 0): it combines the app
identity, primary commands, draggable title-bar space, and native caption-button inset. Use
**Order Workspace Control Bar** for the unnamed row-1 strip directly below it: it contains
order-wide print settings, catalogue/card-view controls, quick search, summary, and validation
status. These names intentionally distinguish window chrome from controls that operate on the
currently open order.

`AppWindow.TitleBar.Height`/`RightInset` are physical pixels; `UpdateTitleBarMetrics` divides them
by `XamlRoot.RasterizationScale` (re-run on `XamlRoot.Changed` for monitor moves) before sizing the
DIP-based `TopBar`/`CaptionButtonSpacer`, or the bar doubles in height at 200% scale. The
window-wide shortcuts live in `RootGrid.KeyboardAccelerators` with
`KeyboardAcceleratorPlacementMode="Hidden"`; without it WinUI shows the first one's "Ctrl+N"
tooltip over the whole window. Menu items show shortcuts via `KeyboardAcceleratorTextOverride`.

### The grid never binds directly to `Cards`

`MainWindow.xaml`'s `GridView` binds to `MainViewModel.DisplayedCards`, a second
`ObservableCollection` kept in sync with `Cards` — never to `Cards` itself. This is what lets the
"Show backs" toggle filter the grid down to only the slots with a per-card back override (and flip
them to their back face) without touching the underlying order. `RefreshDisplayedCards()` rebuilds
it on every `Cards.CollectionChanged` and on `ShowOnlyCustomBacks` changes; selection/removal
handlers in `MainWindow.xaml.cs` still operate on the real `CardSlotViewModel` instances via
`CardGrid.SelectedItems`, so deleting while filtered removes from `Cards` correctly. Adding a new
way to mutate `Cards` means checking whether `DisplayedCards` needs an explicit refresh too.

Each group's `CardGroupViewModel.Cards` is swapped wholesale by `SetCards` (one Reset, no-op when
unchanged) rather than cleared and re-added per card, and `QueueStickyGroupHeaderUpdate` coalesces
its updates. Opening files/projects, restoring a session, batch import, dropped links and adding a
card cover row 2 with `LoadingOverlay` (`MainViewModel.IsLoadingCards`, separate from `IsBusy`,
which export/autofill also set); `MainWindow.WithLoadingOverlayAsync` waits 50 ms so it paints
before synchronous card work blocks the UI thread.

### Groups are derived, except when they're not

`MainViewModel.GroupedCards` is normally just `Cards` grouped by `CardSlotViewModel.SourceFile` —
there is no independent "group" entity, so a group with zero cards would vanish on the next
`RebuildGroups()`. The "New group…" toolbar button and the per-header add/delete buttons
(`MainWindow.xaml`'s `GroupHeaderTemplate`) need groups the user creates on purpose to survive being
empty, so `MainViewModel` tracks their source-file names separately in `_explicitGroups` and
`RebuildGroups()` re-adds an empty `CardGroupViewModel` for each one not already covered by actual
cards. `EmptyStateVisibility` checks `GroupedCards.Count` (not just `HasCards`) for the same
reason — otherwise the "No cards loaded" placeholder would render behind an empty explicit group,
since both occupy `Grid.Row="2"`.

The group objects live in `Models/GroupReconciler` (UI-free, unit-tested in `GroupReconcilerTests`),
which `RebuildGroups()` drives. It keeps one `CardGroupViewModel` per key as long as the key has any
card, even one hidden by Show backs/invalid-only/quick search, so collapse state survives filters,
imports, undo/redo and renames; only opening/replacing a project (`ApplyProject`) and New project
reset it. `MainViewModel.BatchCardChanges` runs several `Cards` changes with one
`OnCardsChanged` refresh (without it each added card rebuilt every group), and `LoadFilesAsync`
adds only the merged-in slots, so the existing working set keeps its card view models (selection,
thumbnails). While files or dropped links import, `BeginImport`/`EndImport` show the target group as
an empty, disabled header (`CardGroupViewModel.IsImporting`: spinner instead of the drag handle,
"Importing…" instead of the count) and raise `ImportStarted` so the window scrolls it into view;
these groups also count as "kept empty" in `RebuildGroups()`. Blocking operations set a status message
and `IsBusy`; XML import and dropped links no longer use `LoadingOverlay`.

An explicit group's name is deliberately **not** added to `LoadedFiles`/`order.SourceFiles` —
that list is provenance for XML files actually opened, used only for the "Loaded N cards from M
file(s)" status text and `.mpcproj`'s `<sourceFiles>`, and a created-not-loaded group isn't one.

Adding a card via a group's `+` button reuses `ImageSearchDialog` with `seedQuery: null`, same
dialog "Update image…" uses — an empty query just skips the auto-search on open; the user types
their own. The tile menu's "Add new card…" runs the same flow but passes the right-clicked card as
`after`, so `MainViewModel.AddCardToGroup(..., after)` inserts the new card directly after it.

Position-aware changes go through `Models/CardOrdering` (pure, unit-tested in
`CardOrderingTests`) and `MainViewModel.ApplyCardOrder`, which inserts cards it does not hold yet:
"Add copy" (`DuplicateCards`) places a `CardSlot.Clone()` directly after each selected original;
"Move to group ▸" (`MoveCardsToGroup`) moves the selected cards to the end of the target group in
their current relative order, leaving cards already there in place, and rewrites
`CardSlot.SourceFile`. Because a move can leave the flat order unchanged, it calls
`RefreshDisplayedCards()` explicitly. The submenu is rebuilt from `MainViewModel.GroupNames` (group
order, existing groups only) each time the tile menu opens; "+ New group…" reuses
`CreateGroupAsync`/`CreateGroup` validation, then moves. None of these paths enforce the 612-card
limit; like every other add path they only raise the oversize warning.

Group and tile sizes come from one shared `CardLayoutViewModel` (`MainViewModel.CardLayout`), handed
to every `CardSlotViewModel`/`CardGroupViewModel` as `Layout` so item templates can `x:Bind
Layout.*` without converters. The Control Bar's −/slider/+ picks one of five tile widths
(`Models/CardTileLayout.TileWidths`: 120/160/200/250/300 DIP; the image keeps the 196×274 box
ratio), persisted as `cardSizeStep` in `%LocalAppData%/MpcOrderManager/app-settings.json` via
`Services/AppSettingsStore`. Every group uses the same width: the most whole tile columns that fit
`min(list width − margins, 1600)` (`CardTileLayout.Columns`), recomputed from `GroupList.SizeChanged`
and on size change. The GridView is exactly that many columns wide and the Expander wraps it, so
headers align and nothing overflows horizontally.

The group header content (name, count, back, add, add from Scryfall, rename/delete) is one shared `GroupHeaderTemplate` in
`RootGrid.Resources`, used by each Expander header (behind its drag handle) and by the sticky
`StickyGroupHeader` overlay at the top of row 2. `UpdateStickyGroupHeader` runs on the list
ScrollViewer's `ViewChanged` and on `GroupedCards` changes, and shows the first expanded group whose
realised container starts above the list while still reaching into it. Tapping the overlay outside
its buttons toggles that group and scrolls its real header into view. New header buttons belong in
the shared template so both headers get them.

Renaming (the header's pencil icon) rewrites `CardSlot.SourceFile` — which is why that property is
a mutable `set`, not `init`, despite every other `CardSlot` field looking like it could be — on
every card currently in the group, via `MainViewModel.RenameGroup`. It reuses the same collision
check as `CreateGroup` and updates `_explicitGroups`/`LoadedFiles` in place so both explicit and
file-loaded groups can be renamed uniformly. The group's `CardGroupViewModel` survives: `SourceFile`
is observable, and `GroupReconciler.Rename` re-keys the object, so a rename keeps `IsExpanded`
(undoing a rename recreates the group expanded).

### mpcfill.com integration

Image URLs are derivable from the Google Drive id, so the grid renders with **no API call**:

```
https://drive.google.com/thumbnail?sz=w400-h400&id={ID}
```

`POST /2/cards/` is used only for metadata and dead-link detection. Two non-obvious details:
- the request field is **camelCase `cardIdentifiers`** — snake_case is rejected by the server;
- **unrecognised ids are silently omitted** from the response, so missing entries must be found by
  diffing requested vs returned (this is how dead Drive links are flagged).

Batch at 100 ids (~0.5s); a single ~800-id request is too slow.

mpcfill.com sits behind a Cloudflare rate limit: roughly 7–11 requests in ~10–15 s answer `429`
(`error code: 1015`, `Retry-After: 10`). The client's own `HttpClient` is built as
`RateLimitRetryHandler(MpcFillRequestPacer(SocketsHttpHandler))`:
- `MpcFillRequestPacer` lets at most 6 requests to `mpcfill.com` start per rolling 10 s, so the
  limit is rarely hit at all (retries are paced too). Other hosts sharing the client — deck sites
  and card links fetched by `LinkImporter` through `MpcFillApiClient.Http` — are not paced.
- `RateLimitRetryHandler` waits and resends on `429`. Its `RateLimitRetryPolicy` rides on the
  request (`RateLimitRetryHandler.PolicyOption`): `Default` retries 3 times and returns a
  `Retry-After` above 30 s immediately, so interactive dialogs never freeze; `Import(waiting)`
  (batch import) retries 8 times, honours up to 60 s, and reports each wait so the import UI can
  show "Waiting for mpcfill rate limit…". Live-verified: a retry on the edge of the window can get
  another `429` with `Retry-After: 0`, so the handler enforces a 1 s minimum delay.

`/2/editorSearch/` takes many `{query, cardType}` entries in one POST (server cap 300) and keys the
response by the literal query text, then card type. `SearchAsync(query, cardTypes, …)` sends every
card type of one query in one POST; `SearchManyAsync` (batch import via `BatchImportResolver`)
sends 50 distinct (query, type) pairs per POST, so a 100-card deck costs two search requests.

`BatchImportParser.ParseText` also accepts Moxfield/MTGA deck exports: a leading BOM, section
headers (`Commander`/`Companion`/`Deck`/`Main`/`Mainboard` imported; `Sideboard`/`Maybeboard`/
`Considering`/`Tokens` skipped, like Moxfield URL import), `*F*`/`*E*` markers and a trailing
` (SET) NUMBER` are stripped from the search text. Set code and collector number are kept on
`PendingImportLine.SetCode`/`CollectorNumber` for the Scryfall binding (see below).

A Drive image picked in `ImageSearchDialog` (Add card, Update image) is named from
`MpcCardInfo.OrderName` (`"{name}.{extension}"`, as order XML stores it) and `SearchQ` via
`MainWindow.PickedImageNameAsync`, falling back to the dialog's search text when the lookup fails.
Batch import still names cards by Drive id.

`MainViewModel` caches every `MpcCardInfo` returned by a lookup in `_cardInfoById` (keyed by Drive
id), exposed via `GetCardInfo(driveId)`. This is the only place API metadata (source name, DPI,
file size, search query, …) lives — it is never persisted to the order XML. The tile menu's "Show
details" opens `CardDetailsDialog` (`Views/CardDetailsDialog.xaml{.cs}`), which reads that cache for the
metadata table and separately calls `ImageCache.GetFullImageAsync` for a print-resolution preview
(not the grid's 400px thumbnail). If a card hasn't been looked up yet (or the API doesn't recognise
its id), `GetCardInfo` returns null and the dialog just omits those rows — it never triggers a
lookup itself. A placeholder-free front (ADR 0002) shows no MPC rows or identifier at all, and the
tile menu hides "Remove custom image" for it, since there is no Drive image to revert to. A plain click on an already-selected tile, or a double-click, opens "Update image…"
instead (`MainWindow.UpdateImageAsync`); one `_isShowingCardDialog` guard keeps the tap and the
double-tap that follows it from opening two dialogs.

`ImageCache` writes to a temp file then moves it, so an interrupted download can never leave a
truncated image that later runs treat as cached. It validates decoded content before promotion and
removes corrupt entries before retrying. It keeps two separate caches: `thumbs/` (400px,
for grid tiles) and `full/` (`GetFullImageAsync`, print resolution). **Package export must use the
`full/` one** — thumbnails are far too small to print.

Downloads are deduplicated per cache kind and Drive id. A caller cancellation token cancels only
that caller's wait, never the shared transfer used by other tiles; the cache itself limits transfers
to eight concurrent requests.

### Scryfall integration

`ScryfallClient` talks to `api.scryfall.com`, which requires an accurate `User-Agent`
(`MpcOrderManager/<assembly version>`) and `Accept: application/json` on every request, and allows
2 requests/s for `/cards/search|named|collection` and 10/s for everything else; a 429 blocks the
client for 30 s and repeated overload gets it banned. The client therefore spaces requests itself
(one per 500 ms / 100 ms via `RequestRateLimiter`, the rolling-window logic `MpcFillRequestPacer`
also uses) and waits out a 429 through `RateLimitRetryHandler` with a 30 s fallback when there is
no `Retry-After`. Images on `*.scryfall.io` are not limited, and are fetched through
`ScryfallClient.GetImageBytesAsync` (host-restricted) + `Views/ScryfallImageLoader`, never
`new BitmapImage(uri)`: the Windows network stack does a certificate-revocation check that fails
or stalls on some machines, while the app's .NET `HttpClient` works. `/cards/search` answers 404 for "no
results" (an empty page here) and `/cards/named?fuzzy=` 404s when ambiguous (null). Double-faced
cards have no top-level `image_uris`: use `ScryfallCard.FrontImageUris`/`FrontFaceName`.
`/cards/collection` (max 75 identifiers) omits unmatched identifiers from `data`, so
`GetCollectionAsync` matches results to requests by identity, never by position.

A card's **Scryfall binding** is `CardSlot.ScryfallId` (lower-case GUID; the setter normalises any
GUID form and stores null for a non-GUID, so callers assign raw ids). It lives only in
`.mpcproj` (`<scryfallBindings>` sidecar) — order XML never carries it — and is copied by
`CardSlot.Clone()`. Deck import binds every created card through `ScryfallImportBinder`: a Scryfall
id supplied by the deck site binds directly (Archidekt `card.uid`; Moxfield `scryfall_id`/
`scryfallId`, unverified, read defensively), else the line's set + collector number, else its exact
name, via one batched `/cards/collection` lookup. Binding is best-effort: Scryfall failures leave
cards unbound and never fail the import. `DeckSiteImporter` therefore returns
`PendingImportLine`s (JSON sites build them directly with the printing; text exports go through
`BatchImportParser.ParseText`), and `LinkImporter` applies the 612-card cap once over all URLs.
`ScryfallClient.LookupName` turns an MPC image name into a fuzzy-lookup name (drops the image
extension and trailing `(…)`/`[…]` groups).

UI: `MainViewModel.Scryfall` is the one shared client (so pacing is app-wide), and the pre-existing
raw Scryfall calls (`CardLinkResolver`, `DeckSiteImporter`'s Scryfall deck export) send the same
`ScryfallClient.UserAgent`. Every binding change goes through `CardSlotViewModel.SetScryfallBinding`,
which raises `PropertyChanged(nameof(Slot))` so the project is marked dirty; changing a card's art
keeps its binding. `Views/ScryfallPickerDialog` is the picker (debounced search, one tile per card
with a DFC flip button, printings strip newest first with its set/number/rarity/artist caption and
a "More printings" button past the first page,
error state with Retry). It runs in bind mode from the tile menu's "Bind to Scryfall…" (binds the
right-clicked card or the selection) and in add mode from the header's Scryfall button: "Find MPC
art" opens `ImageSearchDialog` seeded with `FrontFaceName` and binds the new card; "Use Scryfall
image" downloads the PNG to `%LocalAppData%/MpcOrderManager/scryfall/<id>.png` and adds a
placeholder-free front via `CardSlot.ApplyScryfallImage`. `CardDetailsDialog` shows a Scryfall
section (image, both faces' text via `ScryfallCardText`, set/number/rarity/artist, "Open on
Scryfall"); on an unbound card it fuzzy-matches `LookupName(FrontName)` and saves the match as the
binding. Any lookup failure hides the section. Batch import (text/CSV via
`ScryfallImportBinder`, links via `LinkImporter`'s `scryfall:` argument) and dropped links bind too.

### Search filters (`ImageSearchDialog`) and the mpcfill.com filter API

`MpcFillApiClient.SearchAsync`/`GetCardbacksAsync` accept an optional `SearchFilters` record —
card type, DPI range, max file size, language, include/exclude tags, fuzzy search, and which
sources are active. Every field maps 1:1 onto the real `/2/editorSearch/` request shape documented
in `docs/mpcfill-api-research.md`; omitting `filters` (or passing `null`) falls back to
`SearchFilters.Default`, which reproduces the old hardcoded behavior (search everywhere, DPI
0–1500, 30 MB cap, no language/tag restriction) — this is what keeps `CropCalibrationDialog`'s
existing no-filters call compiling and behaving unchanged.

`MainViewModel.CurrentSearchFilters` is the canonical **global** filter profile. Applying the
global Filters dialog writes it to `%LocalAppData%/MpcOrderManager/search-filters.json`, and a new
app session loads that profile before any search/import UI opens. Include/exclude selections must
be restored recursively: a saved nested tag is checked at its actual depth in the tree, not only
when it happens to be a root tag. Saved tags missing from the current remote catalogue remain
visible as checked root entries so the user can still remove them. A loaded profile counts as
applied (`HasAppliedGlobalFilters`), so invalid-card validation runs from startup and survives New Project.

Tag trees use native `TreeView SelectionMode="Multiple"` checkboxes and synchronize
`SelectionChanged` through the node's `TagCheckItem`. Do not replace them with checkboxes in an
item template: native TreeView selection supplies parent/child propagation and indeterminate
ancestor state, while custom two-way checkbox bindings have repeatedly lost that state at runtime.

`ImageSearchDialog` receives a fresh copy of the current global profile whenever an update-card
popup opens. Its editor is deliberately local to that one popup: changing it can refine that
search, but must never mutate or persist back into `MainViewModel.CurrentSearchFilters`. Opening a
later update-card popup starts from the global profile again. Because sources/tags load
asynchronously, building filters before the catalogue finishes loading must retain the copied
global selections rather than replacing them with empty lists.

Sources and tags are populated from `MpcFillApiClient.GetSourcesAsync`/`GetTagsAsync`, both cached
for the client's lifetime the same way the old private source-only cache worked — `SourceInfoDto`
now also captures `name`/`key`/`sourceType` (previously discarded, keeping only `pk`) so the
Sources flyout has display names to show. **`/2/tags/` is unverified** against a live request
(not covered by `docs/mpcfill-api-research.md`, unlike the other four endpoints); `GetTagsAsync`
treats any fetch/parse failure as "no tags," not an error, so a wrong response shape degrades the
tag pickers to empty rather than breaking the rest of the dialog.

`MainWindow` starts `MainViewModel.PreloadFilterCatalogAsync` immediately after constructing the
view model. It warms sources and tags concurrently without blocking window startup; filter editors
also load both concurrently and share the same cached/in-flight client requests. A failed tag
warm-up must not cache an empty result, so opening a dialog later can retry after connectivity
recovers.

The DPI range control is `CommunityToolkit.WinUI.Controls.RangeSelector` (package
`CommunityToolkit.WinUI.Controls.RangeSelector`, xmlns `using:CommunityToolkit.WinUI.Controls`) —
WinUI 3 has no built-in dual-thumb slider. Its properties are `RangeStart`/`RangeEnd` (the
user-selected sub-range), not `Minimum`/`Maximum` (the slider's absolute bounds, fixed 0–1500
here); the change event is `ValueChanged` with `RangeChangedEventArgs`. Include/exclude tags reuse
the same checkbox-flyout pattern as the Sources picker (`TagCheckItem`, mirroring
`SourceCheckItem`) rather than free-text entry, so both stay validated against the real tag list.

Thumbnail loading in `ImageSearchDialog`/`CardbackSearchDialog` fires every tile on a page
concurrently (`Task.WhenAll`) instead of awaiting one at a time — `ImageCache` already
self-throttles to 8 concurrent downloads and dedupes in-flight requests per id (see below), so the
sequential `await` in the loop was a pure serialization bug, not a necessary safeguard.

### PDF printing

The top-bar Autofill split button exposes a single **Export PDF** entry.  It opens
`Views/ExportPdfDialog.xaml{.cs}` before showing the save picker: the left side is a rendered
preview of page one, and the right side contains the export settings.  Do not restore a separate
Silhouette-only export command or an options dialog embedded in `MainWindow`.

`PdfExporter`/`PrintPdfOptions` in `MpcOrderManager.Autofill/SilhouettePdfExporter.cs` are the
generic export boundary.  There are currently two types:

- **Normal PDF** is a portrait, template-free 3 by 3 layout (A4 or Letter), centered on the page.
  Its duplex backs mirror columns but do not rotate the page.
- **Silhouette PDF** keeps the established Cameo-compatible template geometry, registration marks,
  and long-edge duplex behavior: it reverses rows and rotates backs 180 degrees.  Its paper and
  template controls must remain specific to this type.

The dialog must swap the settings below "Type of export" when the type changes, and its preview
must be generated through the same exporter/options as the final file.  Preview work is debounced
and cancellable, writes only temporary files, and renders page zero through `Windows.Data.Pdf`;
disposing the dialog cancels outstanding work and removes those files.  Keep full-resolution image
resolution, global/per-card backs, custom local images, cancellation, progress reporting, and
atomic final-file replacement working for both types.  The legacy `SilhouettePdfExporter.ExportAsync`
entry point remains a compatibility wrapper; new callers should use `PdfExporter`.

When changing the exporter, cover normal and Silhouette layout contracts in
`SilhouettePdfExporterTests`, then verify the actual dialog with a populated project: both setting
panes must switch correctly and each type must show a non-empty first-page preview.  Structural PDF
tests do not prove the rendered page; use Windows UI Automation and a screenshot for that path.

### Autofill setup and browser handoff

The researched upstream console flow and its native mapping live in
`docs/mpc-autofill-desktop-tool-research.md`. The source reference is pinned to upstream commit
`ceb7c3b2f39b8c8caebe396ec87f2bddba6c3743`; preserve that distinction when documenting later
upstream changes instead of silently treating current upstream behaviour as part of the pinned
snapshot.

Clicking the main action of the top-bar `Autofill` `SplitButton` first opens
`Views/AutofillSetupDialog.xaml{.cs}`. It is one `ContentDialog` whose content changes across four
steps, mirroring the desktop tool's decisions while omitting XML selection/combination because the
app already owns one merged in-memory order:

1. **Destination** — printing site, Edge/Chrome/Brave, and an optional browser executable;
2. **Project** — new/append/continue, account checkpoints, and optional custom project sizes for
   orders over 612 cards;
3. **Images** — image post-processing, maximum DPI, and sleep prevention;
4. **Review** — order/image counts, destination, project/account behaviour, processing, split
   plan, and the explicit review-only safety warning.

Defaults are MakePlayingCards, Edge, new project, checkpoints every five unique images, image
processing at 800 DPI, automatic 612-card splits, and keeping the computer awake. Append/continue
always require sign-in and saved-project selection; enabling checkpoints also requires sign-in for
a new project. Custom split values must each be 1--612 and sum exactly to the order quantity. A
custom browser path must name an existing file. Back/Next mutate this same dialog by cancelling
the intermediate button-close action; only **Start Autofill** returns `ContentDialogResult.Primary`
and supplies `AutofillOptions` to the caller.

`MainWindow.OnAutofill` builds a snapshot of the current order, waits for the setup dialog, and
creates/activates `AutofillProgressWindow` only after final confirmation. Cancelling setup must
therefore have no browser, download, or printing-site side effect. The engine and progress window
own later sign-in, saved-project selection, retry/skip/stop, cancellation, and multi-project pauses.
The automation boundary remains review: leave the external browser open, never add to cart,
checkout, or purchase.

XAML can raise a default-on `ToggleSwitch.Toggled` event before controls declared later in the file
have been assigned. `OnAutoSaveToggled` and `OnPostProcessingToggled` deliberately null-check their
dependent `NumberBox` fields; removing those guards makes the dialog fail during
`InitializeComponent`. For rendered verification, use a populated project and exercise
Destination -> Project -> Images -> Review, then Back and Cancel without invoking Start Autofill.
The public UI Automation provider for WinUI's `SplitButton` may not route its main `Click`; its raw
tree contains `PrimaryButton`/`SecondaryButton` children, so report the entry-click boundary
honestly if a test has to open the dialog through a temporary harness. Never leave such a harness
in production code.

### Package export and the desktop tool's image lookup

`OrderPackageExporter` writes `order.xml` + a `cards/` folder that the mpc-autofill *desktop tool*
can be pointed straight at. The layout is dictated by that tool (`desktop-tool/src/{order,io}.py`):

- the image directory is literally `<working dir>/cards`;
- for a Drive image it looks for `cards/{sanitize(name)}`, then falls back to
  `cards/{sanitize("{stem} ({id}).{ext}")}` — **the parenthesised form is what its own downloads
  produce**, so that is what we write, which is what makes it skip re-downloading;
- a `<card>` carrying `<sourceType>Local File</sourceType>` has its `<id>` treated as a *path*, and
  Drive is never contacted. This is how a user's custom image survives.

`FilenameSanitizer` is a deliberate port of the Python `sanitize_filename.sanitize` the tool calls
(NFKD, a 10-char blacklist, `rstrip(". ")`, `__` prefix for `CON`/`COM1`/…, 255-char cap). It is
not "a sanitiser" — it has to agree with that exact function or the tool silently re-downloads
images and discards custom ones. `FilenameSanitizerTests` pins it against values produced by
running the real Python implementation.

Note `sanitize` NFKD-decomposes: `"カード"` comes back as `ト` + a combining dakuten, so a sanitised
name can differ from its input while rendering identically.

### Custom local images require an explicit placeholder

A slot's front (`CardSlot.CustomFrontImagePath`) or back, or a group back
(`CardBack.CustomImagePath`) can point at a user-supplied local file instead of a Drive
image. Setting one is **never a bare file pick** — it's always paired with a placeholder identity
(a Drive id/name/query the local image "pretends to be"), via `CardSlot.ApplyCustomImage`/
`CardSlot.SetBackOverride`/a `CardBack` placeholder id. This placeholder is not cosmetic: it's what `CardDetailsDialog`/
`GetCardInfo` show as the card's identity, what `OrderXmlSerializer.LocalFileName` derives the
exported filename from, and what the slot/order reverts to if the custom image is later cleared.
Before this existed, `SetCustomImage` silently kept whatever front id a slot happened to have —
deliberately closed off so two different custom images can never end up sharing a stale or
accidental identity.

The UI enforces this by making the picker dialogs (`ImageSearchDialog` for fronts,
`CardbackSearchDialog` for group backs and the default card back) double as the placeholder picker: a "Use a local file
instead…" button opens a `FileOpenPicker`, then the **same dialog** switches into local-file mode
and repurposes its existing search/catalogue grid to choose the placeholder — there is no separate
dialog class for this. `PendingCustomImagePath` on the dialog signals local-file mode to the
caller; cancelling before a placeholder is chosen means nothing is applied. `MainWindow.xaml.cs`'s
`OnSetCustomImage` pre-supplies the file via `ImageSearchDialog`'s `initialLocalFilePath`
constructor parameter so the dialog opens already in placeholder mode for that entry point, while
`OnUpdateImage`'s dialog can switch into it mid-search via the in-dialog button.

A custom back (a group back, or a card back override from it after `WithResolvedBacks()`) exports
as a per-card `<backs>` entry with `<sourceType>Local File</sourceType>`, except when it wins
`<cardback>`: then `<cardback>` stays plain text (the placeholder id in packages, the sanitized
local filename otherwise), with no `sourceType`/`name`/`query` children. The desktop tool resolves
*any* Local-File entry from `cards/` by filename alone and never needs the placeholder itself.
Autofill resolves custom backs the same way: `AutofillPreflight.BuildImageRequests` keys a custom
per-card back by its path and `AutofillPreflight.LocalImagePath` maps every request back to its
local file, so the placeholder's Drive art is never uploaded instead.

The one exception to the placeholder rule (ADR 0002) is a front using a downloaded **Scryfall image**:
`CardSlot.ApplyScryfallImage` sets it with **no placeholder** (`FrontId` empty,
`FrontName`/`CustomFrontName` = `"<card name>.png"`); its identity is the Scryfall binding. Export
is unaffected (a Local File front never writes the Drive id), but anything that assumes a Drive id
must skip it: the tile thumbnail load (`CardSlotViewModel.LoadImageAsync`) returns early when the
front has no custom image and `CardSlot.HasFrontDriveId` is false, `CardDetailsDialog` calls
`GetCardInfo` only when `HasFrontDriveId` is true, the details full-image fetch shows the custom
file first, and `MainViewModel`'s metadata lookup and dead-link validation skip every slot where
`HasCustomFrontImage` is true (which covers all placeholder-free fronts).
`ProjectSerializer.Load` recognises such a
front as a Local File entry with a binding but no `<frontPlaceholders>` entry and clears the
`cards/<file>` path `Parse` left in `FrontId`.

### Save/load project (`.mpcproj`)

`ProjectSerializer` reads/writes a self-contained project file — a zip containing `project.xml`
(the same `<order>` element `OrderXmlSerializer.Build` produces, wrapped in `<project>` plus a
`<sourceFiles>` provenance list) and an `images/` folder holding **copies of every custom front/back
image** in use, plus every custom group back image. This is deliberately *not* just
`order.xml` with paths: the whole point is that reopening a project never depends on the original
source XMLs or custom image files still existing at their original locations —
`ProjectSerializerTests` pins this by deleting the source image after save and asserting load
still succeeds.

Drive-backed images are **not** embedded — they stay addressed by id and re-fetch through
`ImageCache` on load, same as opening plain XML. Embedding is custom-images-only, via the shared
`CustomImageExportPlan`: it assigns collision-safe names once, preflights every source before any
destination change, and is passed to both XML generation and image copying. It includes custom
group backs as well as custom fronts and card backs.

Package export builds and validates a sibling staging directory, then replaces the destination with
backup-and-rollback handling; it never incrementally updates old output. Project save writes the
complete zip to a sibling temporary file and only then replaces the existing `.mpcproj`. A missing
or unreadable custom image must leave the prior package/project untouched.

Project loading rejects unsafe archives before extraction: more than 625 entries, XML over 5 MiB,
an image over 50 MiB, more than 250 MiB total extracted bytes, unsafe compression ratios, invalid
images, or decoded images over 100 megapixels. New projects save only source display names; legacy
path provenance remains readable.

**`OrderXmlSerializer.Parse` intentionally does *not* resolve `<sourceType>Local File</sourceType>`
entries back into `CardSlot.CustomFrontImagePath`** — that was tried and reverted because
`OrderPackageExporterTests.ExportedLocalFileEntryReloadsWithTheFileNameAsId` already pinned the
opposite behavior (the bare filename is deliberately not treated as a real path when reloading
plain `order.xml`). `ProjectSerializer.Load` instead reads `<sourceType>`/`<id>` directly off the
raw XML itself to find which slots need an image extracted from `images/`, leaving the shared
serializer's behavior untouched for everyone else.

The project's `<order>` has no `<cardback>`: its `<backs>` holds exactly the card back overrides,
and each group's back (id, `backName`, `query`, embedded image `file`) is in a project-only
`<groupBacks><group name="..."/></groupBacks>` sidecar alongside `<groups>`/`<emptyExplicitGroups>`.
A project without `<groupBacks>` is **legacy**: its global `<cardback>` becomes every group's back.
A legacy custom global back is recognised by its `<cardback>` text matching an entry under
`images/` in *this* archive, with its placeholder name/query read from `<cardbackPlaceholder>`
(still read, no longer written).

Opening a project **replaces** the current working set (unlike Open XML, which merges into
whatever is already loaded) — confirmed via a dialog in `MainWindow.xaml.cs` when there are
unsaved cards on screen already.

### Session restore and unsaved changes

`SessionStore` (UI-free, tested in `SessionStoreTests`) autosaves the working set to
`%LocalAppData%/MpcOrderManager/session/`: `session.mpcproj` through `ProjectSerializer.Save`
and `session.json` (`{ "projectPath", "isDirty" }`). `MainWindow` writes it 2 s after the last
`MainViewModel.ProjectChanged` (debounced), right after Save/Open/New via `SetProjectFilePath`,
and synchronously in `Closed`; an empty working set with no project path deletes both files
instead. Writes run on the thread pool, chained so they land in call order, from a
`BuildProject()` snapshot with cloned slots. No write happens until the previous session has
been restored, otherwise an early close or edit would overwrite it. New Project calls
`MainViewModel.Reset()` (cards, explicit groups, group backs, stock/foil, dirty flag), so the empty
working set deletes the session.

Running instances share the session folder, so only the one holding `session.lock`
(`SessionStore.TryAcquireOwnership`, opened with `FileShare.None` and kept until `Closed`
disposes the store) restores and autosaves; any other instance never reads or writes the
session. Each restore extracts custom images into a new `session/images/<guid>` folder;
`SessionStore.Load` first deletes the earlier folders, which nothing references yet and whose
images `session.mpcproj` embeds anyway.

`App.OnLaunched` always enqueues `MainWindow.RestoreSessionAsync`, which restores the session
first and only then opens a command-line `.mpcproj`: the session's own project path keeps the
session (even if the file changed on disk); a dirty session asks the Open Project confirmation.
A session that fails to load is logged through `App.LogException`, renamed to
`session-<yyyyMMdd-HHmmss>.corrupt.mpcproj`, and the app starts empty.

`IsDirty` is set to true only through `MainViewModel.MarkDirty()`: card collection changes, stock/foil,
group backs (`SetGroupBack`), group create/rename/delete/reorder, and `CardSlotViewModel` edits, which raise
`PropertyChanged(nameof(Slot))` for this purpose. A new way to change saved content must call
`MarkDirty()` or raise that notification. The one exception is `ApplyProject`: it suppresses
`MarkDirty()` while loading and then assigns `IsDirty` directly, `false` for Open Project and
the saved flag for session restore. Lookup-derived name backfills after load
(`RestoreCustomCardbackNamesAsync`) are also exempt from `MarkDirty()`: they are not user edits.
A successful save and `Reset()` clear it, autosave
never does. The window command title bar shows it as `ProjectNameText` = file name (or
`Untitled`) plus ` •` while dirty; there is no window-title asterisk and no close prompt.

### Card face rendering (`Views/CardImage.xaml`)

Every place that shows a card face — the main grid, the image/cardback picker dialogs, the card
details dialog, the cardback preview dialog — uses the shared
`CardImage` `UserControl` instead of duplicating an `Image`. It exists because getting this right
took several rounds of visual debugging that would otherwise have to be repeated per call site:

- **`Stretch="Uniform"`, never `UniformToFill`.** WinUI's `UniformToFill` crop was confirmed (via
  the "Calibrate image crop…" dev tool, at `ScaleX=ScaleY=1.0` i.e. with no transform at all) to
  **not** be reliably centered — that was the actual cause of a left/bottom-heavy border, not any
  transform math. `Uniform` always fits-and-centers with no cropping, so a `CompositeTransform`
  zoom applied afterward stays centered.
- **MPC source scans carry a print-bleed margin** (measured ~26–27px per side on a 587×800 sample)
  that needs cropping out to match what mpcfill.com's own frontend shows. `ScaleX="1.073"
  ScaleY="1.073"` is the confirmed value — do not rederive it from the bleed measurement alone
  without also accounting for `Uniform`'s own letterbox gap (the source's ~587:800 ratio is wider
  than the card's real 63:88mm ratio), which the final value already folds in.
- **A plain `Border` does not clip an oversized child.** `CornerRadius` on `Border` only rounds its
  own background/stroke, not a child that overflows via `RenderTransform` — an explicit
  `Border.Clip` (`RectangleGeometry` sized to the tile) is required, or overflow bleeds out
  asymmetrically depending on whatever sibling layout happens to absorb it.
- **The control's rounding property is `CardCornerRadius`, not `CornerRadius`.** `UserControl`
  inherits `Control.CornerRadius`, so binding to the wrong name doesn't fail to build — it silently
  binds to the unused inherited property (always 0) and the card renders with square corners.
- `CropCalibrationDialog` is the standing dev tool for re-tuning the scale factor against a live
  search result if a future source scan needs a different crop; it intentionally does **not** use
  `CardImage` since its whole purpose is exposing adjustable sliders instead of the fixed value.
- Scryfall images (`ScryfallPickerDialog` tiles, the card details dialog's Scryfall image) also
  intentionally do **not** use `CardImage`: Scryfall art is bleed-free, so the fixed 1.073 bleed
  crop would cut into the card. They use a raw `Image` with `Stretch="Uniform"`.

## WinUI 3 constraints in this repo

These are non-obvious and have each already broken the build or the app:

- **`App.xaml` must use `<XamlControlsResources>`**, never a `ResourceDictionary` pointing at
  `ms-appx:///Microsoft.UI.Xaml/Themes/generic.xaml`. Unpackaged builds emit no `resources.pri`, so
  the `ms-appx` URI cannot resolve and the app dies at launch with `0xC000027B`.
- **Keep `<EnableMsixTooling>true</EnableMsixTooling>` in `MpcOrderManager.csproj`** even though the
  app is unpackaged. Without it the build falls back to `MrtCore.PriGen.targets`, which writes
  `MpcOrderManager.pri` (the compiled XAML) to `bin` but never adds it to `dotnet publish` output —
  so `dotnet run` works while the installer/portable builds die at launch with `0xC000027B` inside
  `Microsoft.UI.Xaml.dll`. A self-contained `.pri` must also contain the merged Windows App SDK
  framework XAML (`Files/Microsoft.UI.Xaml/Themes/generic.xbf`); the one from a normal
  `dotnet build` does not, and `publish` reuses it as up to date (property changes aren't PRI
  inputs). `New-ReleaseArtifacts.ps1` therefore runs `dotnet clean` with the publish properties
  before each publish and fails the release if the published `.pri` lacks those resources.
- **`x:Bind` converters do not work anywhere in `MainWindow.xaml`**, including inside `DataTemplate`s,
  because the binding lookup root is a `Window` (not a `FrameworkElement`). View models therefore
  expose `Visibility` properties directly (`FailedVisibility`, `EmptyStateVisibility`, …). Adding a
  converter there fails with `CS1503 ... cannot convert from MainWindow to FrameworkElement`.
- **`[ObservableProperty]` must annotate `partial` properties, not fields.** Fields trigger
  `MVVMTK0045` (AOT-incompatible WinRT marshalling). Requires CommunityToolkit.Mvvm ≥ 8.4.1.
- **File pickers need `WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd)`** with an HWND
  from `WindowNative.GetWindowHandle(this)`, or they throw at runtime.
- Computed properties (`SummaryText`, `IsOversize`, `MissingVisibility`, …) are **not** auto-notified;
  raise `OnPropertyChanged` for them from the `partial void On<Name>Changed` hooks or the
  `Cards.CollectionChanged` handler.

## Runtime dependency

Targets **Windows App SDK 2.4.0** and needs the matching **Windows App Runtime 2.4** installed:
`https://aka.ms/windowsappsdk/2.4/latest/windowsappruntimeinstall-x64.exe`.

**Do not install it via winget** — winget's newest `Microsoft.WindowsAppRuntime.2` is 2.2.0, i.e. a
downgrade. No Visual Studio is required; the CLI alone builds and runs this.

## Tests and fixtures

`RealOrderFiles` reads its corpus directory from the `MPCFILL_TEST_CORPUS` environment variable (a
folder of real order XMLs — 12 in the original corpus this was validated against). Tests needing it
are `[SkippableFact]`/`[SkippableTheory]` and call `Skip.IfNot(...)`, so they self-skip when the
variable is unset or the folder is absent. **A run reporting `Skipped: 0` is the signal the corpus was
actually exercised** — if you see skips, those tests verified nothing.

`AllRealOrdersData` supplies a single skipped theory case when the corpus is unavailable, so CI is
green without private fixtures. A local run with skipped corpus tests verifies the non-corpus suite;
set `MPCFILL_TEST_CORPUS` to exercise the real-order coverage.

## Agent skills

### Issue tracker

Issues are tracked in GitHub Issues on `fuji97/mpcfill-manager`, managed with the `gh` CLI. See `docs/agents/issue-tracker.md`.

### Triage labels

The five default triage labels are used as-is (`needs-triage`, `needs-info`, `ready-for-agent`, `ready-for-human`, `wontfix`). See `docs/agents/triage-labels.md`.

### Domain docs

Single-context: one root `GLOSSARY.md` plus `docs/adr/`, created lazily when needed. See `docs/agents/domain.md`.

# MPC Order Manager

A WinUI 3 desktop app for viewing and merging [MPC Autofill](https://mpcfill.com/) order XML files.

Open one or more order XMLs, see every card as an image grid, flip cards that have a custom
back, delete the ones you don't want, and export a single merged order ready to upload back
to mpcfill.com.

## Features

- **Open multiple XMLs at once** — they merge into one order; opening more files adds to it.
- **Card grid** with lazy-loaded thumbnails and a disk cache, so reopening is instant.
- **Front/back toggle** per card, enabled only when that card has a custom back.
- **Delete** single or multiple cards (Ctrl/Shift-click); slots are renumbered automatically.
- **Card back conflict resolution** — if the files disagree on the global card back, you pick
  which to keep, with both backs shown side by side.
- **Editable print details** — stock and foil; quantity and bracket are always recomputed.
- **Validation** against mpcfill.com, flagging image ids it doesn't recognise (dead Drive links).
- **Oversize warning** when an order exceeds MPC's 612-card project maximum.
- **Self-contained projects** (`.mpcproj`) that embed custom artwork and preserve groups.
- **Transactional package export** that verifies `order.xml` and custom artwork before replacement.
- **Silhouette Cameo PDF export** with official A4/Letter standard-card layouts, selectable
  3- or 4-mark registration, print bleed, and long-edge duplex back alignment.

## Requirements

- Windows 10 1809+ / Windows 11
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- **Windows App Runtime 2.4** — install from
  `https://aka.ms/windowsappsdk/2.4/latest/windowsappruntimeinstall-x64.exe`.
  Do *not* use winget: its newest `Microsoft.WindowsAppRuntime.2` is 2.2.0, which is older
  than what this app targets.

No Visual Studio required — the app builds and runs with the .NET CLI alone.

## Packaged installer (MSIX)

Create a self-contained, signed MSIX installer for the current architecture:

```powershell
.\scripts\New-AppPackage.ps1 -Version 1.0.0
```

The command writes the `.msix`, its public signing certificate (`.cer`), and
`Install-MpcOrderManager.ps1` to `artifacts/`. Install it with:

```powershell
.\artifacts\Install-MpcOrderManager.ps1 -PackagePath .\artifacts\MpcOrderManager-1.0.0.0-win-x64.msix -TrustSelfSignedCertificate
```

By default the script generates a development certificate for local/internal use. For a public
release, pass a CA-trusted code-signing PFX via `-CertificatePath` and
`-CertificatePassword`; the package manifest automatically uses that certificate's publisher.
`-TrustSelfSignedCertificate` is only for a package made with the generated development certificate;
it adds that certificate to the current user's trusted root store.

## Build and run

```bash
dotnet build MpcOrderManager.slnx
dotnet test  MpcOrderManager.slnx
dotnet run   --project src/MpcOrderManager/MpcOrderManager.csproj
```

(The solution uses the `.slnx` format, which needs the .NET 9+ SDK.)

## Project layout

| Project | Purpose |
|---|---|
| `src/MpcOrderManager.Core` | UI-free library: models, XML serializer, merger, API client, image cache. Compiles the files under `src/MpcOrderManager/{Models,Services}` so tests never need the Windows App SDK. |
| `src/MpcOrderManager.Autofill` | UI-free browser automation and native PDF export services. |
| `src/MpcOrderManager` | The WinUI 3 app (XAML, view models). |
| `tests/MpcOrderManager.Tests` | xUnit tests. Tests needing the real order corpus skip themselves when it is absent. |

## How it works

### Order XML

```xml
<order>
  <details><quantity/><bracket/><stock/><foil/></details>
  <fronts><card><id/><slots/><name/><query/></card>…</fronts>
  <backs>…only slots with a custom back…</backs>
  <cardback>DRIVE_ID</cardback>
</order>
```

Slots are 0-based and contiguous, `quantity == max(slot) + 1`, and `<slots>` may be a
comma-separated list when one image fills several slots. `<bracket>` is the smallest value in
MPC's ladder (18, 36, 55, 72, 90, 108, …, 612) that fits the quantity — it is always
recomputed on export, never carried over.

Internally the app flattens all of this into a list of physical card slots, which makes
deletion and renumbering trivial, then regroups on save.

### Images

Card images are Google Drive files. Their URLs are derivable from the id alone, so the grid
renders without any API call:

```
thumbnail : https://drive.google.com/thumbnail?sz=w400-h400&id={ID}
full size : https://drive.google.com/uc?export=download&id={ID}
```

`POST https://mpcfill.com/2/cards/` with `{"cardIdentifiers": [...]}` (camelCase) returns
metadata in batches of 100. Ids it does not recognise are silently omitted from the response,
which is how dead links are detected.

### Merging and card backs

Merging keeps duplicates — combining two 100-card orders always gives 200 cards.

## Custom artwork, projects, and cache

Custom front art and global cardbacks have a selected mpcfill placeholder identity. Package export
and project save preflight every custom image and leave the existing destination untouched if a file
is missing. `.mpcproj` embeds custom images and records source display names rather than absolute
paths. Malformed or oversized project archives are rejected.

Batch import accepts decklist text, five-column CSV, Drive file links, and the deck sites shown in
the dialog; it is capped at MPC's 612-card maximum. The cache is under
`%LOCALAPPDATA%\\MpcOrderManager`; deleting it is safe and simply re-downloads previews.

## PDF printing

Choose **Export PDF** from the title-bar command area. The dialog previews the first generated page
and supports two export types. **Normal PDF** produces centered 3 × 3 portrait sheets without
cutting-machine marks. **Silhouette PDF** produces eight standard 63 × 88 mm cards per landscape
sheet and supports:

- A4 with `a4-standard-v5.studio3`.
- US Letter with `letter-standard-v6.studio3`.
- Three registration marks for Cameo 1–5, or four marks for Cameo 5 Alpha.
- Optional back pages, mirrored for long-edge duplex printing.

Download the matching official cutting template from
[Silhouette Card Maker's `cutting_templates` folder](https://github.com/Alan-Cha/silhouette-card-maker/tree/main/cutting_templates).
Print the PDF at **actual size / 100%**; when backs are included, select **flip on long edge**.
Both types use the current order's full-resolution fronts, global back, per-card back overrides,
and local custom images. The PDF generator is native .NET and does not require Python or a separate
script installation.

## Tests

Run `dotnet test MpcOrderManager.slnx`. Set `MPCFILL_TEST_CORPUS` to a directory of real order XML
files to include corpus coverage; corpus tests skip when it is unavailable.

When orders disagree on the global `<cardback>`, cards from an order whose back was *not*
chosen keep their original back as an explicit `<backs>` entry. No card ever silently changes
which back it prints with; a unit test asserts this across the whole sample corpus.

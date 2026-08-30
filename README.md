# MPC Order Manager

<div align="center">

![Status: Vibe-Coded](https://img.shields.io/badge/status-100%25%20vibe--coded-ff6ec7?style=for-the-badge&logo=sparkles&logoColor=white&labelColor=0d0d0d)
![Built With](https://img.shields.io/badge/built%20by-AI%20%26%20vibes-7c3aed?style=for-the-badge&logo=openai&logoColor=white)
![Human Role](https://img.shields.io/badge/human-PM%20%2F%20QA%20only-22c55e?style=for-the-badge&logo=handshake&logoColor=white)

![Platform](https://img.shields.io/badge/platform-Windows%2010%20%2F%2011-0078d4?style=flat-square&logo=windows)
![.NET](https://img.shields.io/badge/.NET-10-512bd4?style=flat-square&logo=dotnet)
![UI](https://img.shields.io/badge/UI-WinUI%203-0064ff?style=flat-square)
![License](https://img.shields.io/badge/license-MIT-f1c40f?style=flat-square)
![Release](https://img.shields.io/github/v/release/repository-owner/mpcfill-manager?style=flat-square&logo=github)
![CI](https://img.shields.io/github/actions/workflow/status/repository-owner/mpcfill-manager/ci.yml?style=flat-square&logo=githubactions&label=CI)
![Release Build](https://img.shields.io/github/actions/workflow/status/repository-owner/mpcfill-manager/release.yml?style=flat-square&logo=githubactions&label=release)

---

> ### **⚠️ ENTIRELY VIBE-CODED ⚠️**
> This project is **100% vibe-coded**. Every line of XAML, every C# file, every test, every
> build script and every release pipeline was produced by an AI pair-programmer from a
> natural-language prompt. There is no human-authored source code in this repository.
> The human's only contributions are:
> - **Feature requests** in plain English.
> - **Manual QA**: launching the app, trying a flow, reporting what looked wrong.
> - **Release decisions**: when to tag, what to ship.
>
> If something is weird, that is not a bug — that is the vibe.

</div>

---

## What is this?

A **WinUI 3 desktop app for viewing and merging [MPC Autofill](https://mpcfill.com/) order XML files.**
Open one or more order XMLs, see every card as an image grid, flip cards that have a custom
back, delete the ones you don't want, and export a single merged order ready to upload back
to mpcfill.com.

You know that moment when you've downloaded fifteen decklist XMLs and the only way to
double-check what's in them is to load each one in mpcfill.com in a separate tab? This is
the app that fixes that moment.

![MPC Order Manager — main window showing an expanded "eldrazi" group with 8 cards in a 5×2 grid, plus the top command bar and search/filters strip](assets/screenshot.png)

---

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

---

## Download and install

Download the latest version from [GitHub Releases](https://github.com/repository-owner/mpcfill-manager/releases).
Each release provides x64 and ARM64 downloads in two formats:

- `*-setup.exe` installs MPC Order Manager for the current user, adds Start Menu and uninstall
  entries, and associates `.mpcproj` files with the installed app.
- `*-portable.zip` can be extracted anywhere and run without installation.

Release builds are self-contained and need neither the .NET runtime nor a separate Windows App
Runtime installation. They are currently unsigned, so Windows may show **Unknown publisher** or a
Microsoft Defender SmartScreen warning. Download releases only from this repository and compare the
file against `SHA256SUMS.txt` if you want to verify it. Updates are manual: install a newer setup over
the existing version, or replace the extracted portable directory.

Supported operating systems are Windows 10 1809+ and Windows 11.

---

## Build and run

Building from source requires the [.NET 10 SDK](https://dotnet.microsoft.com/download) and
**Windows App Runtime 2.4**. Install the runtime from
`https://aka.ms/windowsappsdk/2.4/latest/windowsappruntimeinstall-x64.exe`. Do *not* use winget:
its `Microsoft.WindowsAppRuntime.2` package may be older than the version targeted by this app.
No Visual Studio installation is required.

```powershell
dotnet build MpcOrderManager.slnx
dotnet test  MpcOrderManager.slnx
dotnet run   --project src/MpcOrderManager/MpcOrderManager.csproj
```

To build the same unsigned, self-contained setup and portable archives used by GitHub Releases,
install [Inno Setup](https://jrsoftware.org/isinfo.php) 6 or 7 and run:

```powershell
.\scripts\New-ReleaseArtifacts.ps1 -Version 0.1.0
```

(The solution uses the `.slnx` format, which needs the .NET 9+ SDK.)

---

## Project layout

| Project | Purpose |
|---|---|
| `src/MpcOrderManager.Core` | UI-free library: models, XML serializer, merger, API client, image cache. Compiles the files under `src/MpcOrderManager/{Models,Services}` so tests never need the Windows App SDK. |
| `src/MpcOrderManager.Autofill` | UI-free browser automation and native PDF export services. |
| `src/MpcOrderManager` | The WinUI 3 app (XAML, view models). |
| `tests/MpcOrderManager.Tests` | xUnit tests. Tests needing the real order corpus skip themselves when it is absent. |

---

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

---

## Custom artwork, projects, and cache

Custom front art and global cardbacks have a selected mpcfill placeholder identity. Package export
and project save preflight every custom image and leave the existing destination untouched if a file
is missing. `.mpcproj` embeds custom images and records source display names rather than absolute
paths. Malformed or oversized project archives are rejected.

Batch import accepts decklist text, five-column CSV, Drive file links, and the deck sites shown in
the dialog; it is capped at MPC's 612-card maximum. The cache is under
`%LOCALAPPDATA%\MpcOrderManager`; deleting it is safe and simply re-downloads previews.

---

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

---

## Tests

Run `dotnet test MpcOrderManager.slnx`. Set `MPCFILL_TEST_CORPUS` to a directory of real order XML
files to include corpus coverage; corpus tests skip when it is unavailable.

When orders disagree on the global `<cardback>`, cards from an order whose back was *not*
chosen keep their original back as an explicit `<backs>` entry. No card ever silently changes
which back it prints with; a unit test asserts this across the whole sample corpus.

---

<div align="center">

*Made with prompts, screenshots, and the occasional stare.*

</div>
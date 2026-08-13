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

## Requirements

- Windows 10 1809+ / Windows 11
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- **Windows App Runtime 2.4** — install from
  `https://aka.ms/windowsappsdk/2.4/latest/windowsappruntimeinstall-x64.exe`.
  Do *not* use winget: its newest `Microsoft.WindowsAppRuntime.2` is 2.2.0, which is older
  than what this app targets.

No Visual Studio required — the app builds and runs with the .NET CLI alone.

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

When orders disagree on the global `<cardback>`, cards from an order whose back was *not*
chosen keep their original back as an explicit `<backs>` entry. No card ever silently changes
which back it prints with; a unit test asserts this across the whole sample corpus.

<center># MPC Order Manager

[![Platform: Windows 10 / 11](https://img.shields.io/badge/platform-Windows%2010%20%2F%2011-0078D4?logo=windows&logoColor=white)](https://www.microsoft.com/windows)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![UI: WinUI 3](https://img.shields.io/badge/UI-WinUI%203-0064FF)](https://learn.microsoft.com/windows/apps/winui/winui3/)
[![License: MIT](https://img.shields.io/badge/license-MIT-F1C40F)](LICENSE)
[![Latest release](https://img.shields.io/github/v/release/repository-owner/mpcfill-manager?display_name=tag&logo=github)](https://github.com/repository-owner/mpcfill-manager/releases)
[![CI/CD](https://github.com/repository-owner/mpcfill-manager/actions/workflows/ci.yml/badge.svg)](https://github.com/repository-owner/mpcfill-manager/actions/workflows/ci.yml)
</center>

> [!WARNING]
> This project was developed entirely by an AI agent and has not undergone independent human code review. Evaluate, test, and use it at your own risk.

MPC Order Manager is a Windows desktop application for reviewing, editing, and combining [MPC Autofill](https://mpcfill.com/) order XML files. It presents an order as a card-image grid, preserves per-card back overrides, and exports a validated merged order for use with mpcfill.com.

![MPC Order Manager main window](assets/screenshot.png)

## Features

- Open multiple order XML files into a single working order.
- Browse card fronts and per-card back overrides in an image grid.
- Select and remove individual or multiple cards; slot numbering is updated automatically.
- Resolve conflicting global cardbacks without silently changing a card's printed back.
- Edit stock and foil settings; quantity and MPC bracket values are recalculated on export.
- Validate Drive image identifiers through mpcfill.com and identify unrecognised images.
- Warn when an order exceeds MPC's 612-card project limit.
- Save self-contained `.mpcproj` projects, including custom artwork and group definitions.
- Export an MPC Autofill package containing `order.xml` and the required artwork.
- Preview every page of a normal or Silhouette Cameo-compatible layout, then print or save the pages you select.
- Import supported decklists, CSV data, and Drive links through the application interface.

## Installation

Download the latest x64 or ARM64 release from the [Releases page](https://github.com/repository-owner/mpcfill-manager/releases).

Each release provides two distribution formats:

- `*-setup.exe` installs the application for the current user, creates Start menu and uninstall entries, and associates `.mpcproj` files with MPC Order Manager.
- `*-portable.zip` can be extracted and run without installation.

Release builds are self-contained and do not require a separate .NET or Windows App Runtime installation. They are currently unsigned, so Windows may display an Unknown publisher or Microsoft Defender SmartScreen warning. Download binaries only from this repository. To verify a download, compare its checksum with the corresponding entry in `SHA256SUMS.txt`.

To update, install a newer setup over the existing installation or replace the extracted portable directory.

### Supported platforms

Windows 10 version 1809 or later, and Windows 11.

## Build from source

Prerequisites:

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Windows App Runtime 2.4](https://aka.ms/windowsappsdk/2.4/latest/windowsappruntimeinstall-x64.exe)

Do not install the Windows App Runtime through winget; its `Microsoft.WindowsAppRuntime.2` package can be older than the runtime version required by this application. Visual Studio is not required.

```powershell
dotnet build MpcOrderManager.slnx
dotnet test MpcOrderManager.slnx
dotnet run --project src/MpcOrderManager/MpcOrderManager.csproj
```

The solution uses the `.slnx` format and requires .NET SDK 9 or later to load it.

### Release artifacts

To build the unsigned, self-contained installer and portable archive locally, install [Inno Setup](https://jrsoftware.org/isinfo.php) 6 or 7 and run:

```powershell
.\scripts\New-ReleaseArtifacts.ps1 -Version 0.1.0
```

## Usage

1. Open one or more MPC Autofill order XML files. Opening additional XML files adds their cards to the current order.
2. Review the card grid, remove unwanted cards, and resolve any global-cardback conflict.
3. Adjust print settings as needed.
4. Export the order XML or an MPC Autofill package. Save an `.mpcproj` file when custom artwork or group definitions must be retained for later editing.

The application stores thumbnail and full-image caches under `%LOCALAPPDATA%\MpcOrderManager`. Removing this directory is safe; previews are downloaded again when needed.

## Order handling

MPC order XML groups slots by image, while MPC Order Manager operates on a flat list of physical card slots. This allows removal and renumbering without modifying the card identities. The application regroups slots when exporting XML.

The exported order maintains the following invariants:

- Slots are zero-based and contiguous.
- The order quantity matches the number of slots.
- Per-card backs are emitted only for cards that override the global cardback.
- The MPC bracket is recalculated from the order quantity rather than retained from the input file.

When merged orders have different global cardbacks, the selected cardback becomes the global value. Cards originating from another global cardback retain their original back as an explicit per-card override. If this cannot be represented safely, such as for a losing custom local cardback, the merge is rejected rather than changing the printed artwork.

## PDF export

The **Export PDF** command provides two formats:

- **Normal PDF**: portrait A4 or Letter pages with a centered 3 × 3 card layout.
- **Silhouette PDF**: Cameo-compatible layouts with registration marks, template-specific geometry, and long-edge duplex back alignment.

Both formats use full-resolution card images, support global and per-card backs, and include custom local artwork. For Silhouette output, download the matching cutting template from [Silhouette Card Maker](https://github.com/Alan-Cha/silhouette-card-maker/tree/main/cutting_templates). When printing a saved PDF, use actual size (100%).

Select pages from the thumbnails or enter a range such as `1, 3–5`. Saving a PDF keeps just those pages in preview order. Automatic two-sided printing requires both pages of every selected sheet. Manual two-sided printing lets you select backs alone and tells you which sheets to re-feed. **Back layout & orientation** shows where backs land and which way the art faces: **Mirrored** reflects both artwork and placement, while **Positions only** keeps the artwork readable as drawn. **Reverse page order**, when available from your printer driver, is separate from the manual **Back pass order**.

## Project structure

| Project | Purpose |
| --- | --- |
| `src/MpcOrderManager.Core` | UI-independent models, XML serialization, merging, API access, and image caching. It compiles the shared model and service files under `src/MpcOrderManager`. |
| `src/MpcOrderManager.Autofill` | UI-independent browser automation and PDF export services. |
| `src/MpcOrderManager.Autofill.Cli` | Command-line entry point for preflighting and running the autofill workflow from an order XML or `.mpcproj` file. |
| `src/MpcOrderManager` | WinUI 3 application, XAML views, and view models. |
| `tests/MpcOrderManager.Tests` | xUnit test suite. |

## Testing

Run the complete test suite with:

```powershell
dotnet test MpcOrderManager.slnx
```

Some tests use a private corpus of real MPC order XML files. Set `MPCFILL_TEST_CORPUS` to the corpus directory to include them. Those tests skip automatically when the variable is unset or the directory is unavailable.

## License

This project is licensed under the [MIT License](LICENSE).

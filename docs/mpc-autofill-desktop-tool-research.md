# mpc-autofill desktop-tool research

This document records the behaviour inspected in `chilli-axe/mpc-autofill` commit
`ceb7c3b2f39b8c8caebe396ec87f2bddba6c3743` (2026-08-09). It is a behaviour
reference, not source to copy: upstream is GPL-3.0 while this application is MIT.

## What the desktop tool does

`autofill.py` parses XML files from a working folder, creates `cards/`, configures
logging and optional sleep prevention, then either exports PDFs or runs Selenium.
Supported browser choices are Chrome, Edge and Brave. Supported sites are
MakePlayingCards plus PrinterStudio `.com`, `.co.uk`, `.de`, `.es`, and `.fr`.
Its public options select browser/site, browser executable, autosave threshold,
image post-processing (100--1200 DPI, default Lanczos/800), PDF output, order
combining, sleep prevention, and diagnostic logging.

The Selenium path is a state machine:

1. Create a browser, open a local holding page, then authenticate if autosave or
   an existing project is needed.
2. For a new project, select cardstock, the smallest live site bracket, optional
   foil, enter the quantity in `sysifm_loginFrame`, and select different front
   images. For continue/append, the user selects a saved project; append offsets
   slots and caps the final project at 612.
3. Download unique images, optionally resize them, upload each once through
   `uploadId`, calculate the uppercase SHA-1 PID, and assign it to every slot by
   the editor's `PageLayout.prototype.applyDragPhoto` JavaScript.
4. Page to the back editor. A singleton global back uses the site's same-image
   mode; per-slot backs use different-image mode. When changing an existing
   singleton-back project to different backs, the existing PID is propagated to
   every slot that has no explicit override.
5. Optionally save every N mutations, then page twice to review. It deliberately
   does not add to cart, checkout, or purchase.

## Desktop user flow

The desktop tool is a console wizard rather than a conventional desktop window. Its
interactive path is split between startup questions, conditional order-planning
questions, and pauses while Selenium is running:

1. **Choose the runtime.** With no command-line arguments, the tool asks for a
   Chromium browser (Chrome by default), a target site (MakePlayingCards by
   default), whether to save periodically to the user's account (on by default),
   and whether to shrink oversized images to 800 DPI (on by default). Browser
   executable, save interval, maximum DPI, resize algorithm, sleep prevention,
   order combination, PDF mode, and logging are command-line options rather than
   part of the short interactive startup.
2. **Select and plan orders.** The working directory supplies the input. One XML
   is selected automatically; multiple XMLs produce a multi-select prompt. Orders
   with matching stock and foil finish are combined by default. A combined order
   over 612 cards asks whether to split every 612 cards or use a comma-separated
   list of custom sizes. The tool prints the resulting project list before opening
   the browser.
3. **Choose how to fulfil each planned project.** For every generated project the
   user chooses: create a new project (the default), add cards to the end of an
   existing project, or continue an existing project so its slots match the XML.
   Append and continue require an account. Periodic saving also requires an account,
   even for a new project.
4. **Complete conditional browser pauses.** When authentication is required, the
   browser opens the target site's login page and the tool resumes after sign-in.
   Append/continue then opens *My saved projects* and asks the user to click
   *Continue to edit*, wait for the editor, and confirm back in the tool. If the
   current URL has no project SSID, the same pause repeats instead of guessing.
5. **Observe automated work.** Console status and counters cover project count,
   downloads, uploads, project definition, fronts, backs, and review. Downloads run
   in the background while Selenium works. Generic action failures offer Retry,
   Skip, or Terminate. Periodic checkpoints are named from the source order and date.
6. **Take over at review.** The tool advances to the review page, asks the user to
   verify every image, and leaves the detached browser open. With multiple planned
   projects it pauses between them. The upstream prompt may tell an authenticated
   user to add the completed project to their cart before continuing, but cart and
   purchase actions remain manual.

The upstream wiki documents the same decision points: new is the normal path;
append preserves existing slots and adds new ones; continue may replace already
filled slots; autosave defaults to every five unique images; and image processing
defaults to 800 DPI. The source at the pinned commit is the authority for exact
prompt order and conditional behaviour.

### Native stepped-dialog mapping

Opening **Autofill** now presents the same decisions before starting Selenium. The
current in-memory order replaces upstream's working-directory/XML selection and the
app has already merged cards, so those earlier prompts are intentionally omitted.

| Step | Decisions | Conditional behaviour |
|---|---|---|
| 1. Destination | Printing site, Edge/Chrome/Brave, optional executable path | Defaults to MakePlayingCards and Edge, the native integration's tested path. |
| 2. Project | New/append/continue, checkpoint name and interval, optional custom splits over 612 | Append/continue explains the saved-project pause. Disabling checkpoints permits an anonymous new project. Blank splits use 612-card chunks. |
| 3. Images | Downscaling, 100--1200 maximum DPI, sleep prevention | DPI is disabled when processing is off; 800 DPI and keeping the computer awake remain defaults. |
| 4. Review | Cards, unique images, destination, project mode, account requirement, processing, split count | **Start Autofill** is the first action that opens the external browser. The warning states that the run stops at review and never enters cart or checkout. |

The existing dedicated progress window owns runtime-only interactions after the
wizard closes: sign-in, selecting a saved project, retry/skip/stop decisions,
cancellation, and final handoff. This keeps setup reversible with Back/Cancel and
keeps browser side effects behind the final confirmation.

Research sources: the pinned [`autofill.py`](https://github.com/chilli-axe/mpc-autofill/blob/ceb7c3b2f39b8c8caebe396ec87f2bddba6c3743/desktop-tool/autofill.py)
startup options, [`driver.py`](https://github.com/chilli-axe/mpc-autofill/blob/ceb7c3b2f39b8c8caebe396ec87f2bddba6c3743/desktop-tool/src/driver.py)
runtime prompts, [`order.py`](https://github.com/chilli-axe/mpc-autofill/blob/ceb7c3b2f39b8c8caebe396ec87f2bddba6c3743/desktop-tool/src/order.py)
selection/splitting logic, and the upstream [Desktop Tool user guide](https://github.com/chilli-axe/mpc-autofill/wiki/Desktop-Tool).

The implementation waits for the site loading spinner, retries image uploads and
insertions, and gives console users Retry/Skip/Terminate choices for generic
failures. It can split orders over 612 cards into automatic or user-entered
project sizes. Browser interaction depends on private DOM ids, an iframe, and
private editor globals, so target-site changes are the primary maintenance risk.

## Order and image model

An XML `<card>` can represent several physical slots. The tool groups fronts and
backs by ID, expands a global `<cardback>` to every uncovered back slot, and keeps
explicit `<backs>` entries as overrides. Local-file cards use `sourceType` exactly
`Local File`; Drive cards first look for `cards/{sanitized name}`, then
`cards/{sanitized stem (id).extension}`, before downloading. The local app already
uses a flat slot model, sparse back overrides, a matching filename sanitizer, custom
front/global-back images, a package exporter, and a full-image cache, so those
behaviours are reused rather than reimplemented.

Upstream accepts `(S27) Smooth`, `(S30) Standard Smooth`, `(S33) Superior Smooth`,
`(M31) Linen`, and `(P10) Plastic`. The old app UI labels S27/M31 differently and
does not expose P10; automation normalizes old values by their stock code before
selecting a site-specific label.

## PDF mode

PDF mode does not open a browser. It downloads the same images, then emits 2.73 by
3.71 inch portrait pages. Combined files place a card's back then front and split
after the requested number of cards. Separate-face mode writes one one-page PDF per
slot below `backs/` and `fronts/`.

## Native integration

`MpcOrderManager.Autofill` owns typed options/progress, Selenium adapters, target
configuration, slot splitting, and failure callbacks. WinUI supplies a current
in-memory `MpcOrder`, resolves Drive images through `ImageCache`, and displays an
external-browser progress window. The engine reports preparation, sign-in,
configuration, front/back upload, review, cancellation, and failure states. It
never reads credentials or cookies, never logs them, and never invokes cart/payment
navigation. Package export remains the recovery path if a target DOM changes.

The native approach is preferred over wrapping the Python/Nuitka executable because
the upstream console protocol has interactive stdin prompts and ANSI progress bars,
not stable machine-readable IPC. A wrapper would need a maintained GPL subprocess
adapter just to provide reliable app progress and failure controls.

## Verification

Unit tests should cover site mappings, stock aliases, splitting, image grouping,
PID generation, progress/cancellation, and PDF page ordering. Live browser tests
must be opt-in (`MPC_AUTOFILL_LIVE_TESTS=1`) and use disposable projects: single
and per-slot backs across all six targets, with manual authenticated coverage for
autosave/append/continue. Every live test ends at review and must not add a cart
item or submit an order.

For a repeatable local preflight, run `scripts/Test-Autofill.ps1 -InputPath <path>`.
It accepts either an exported `order.xml` or a self-contained `.mpcproj` and does
not open a browser by default. Add `-Live` to create a disposable project in Edge;
the default live path is anonymous and non-interactive, stops at the review page,
and leaves the browser open. Use `-Authenticated` or `-Interactive` only when the
corresponding manual account flow is intentionally being tested.

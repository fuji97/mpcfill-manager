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

# MPC Order Manager

Desktop tool for assembling MPC Autofill orders and printing card sheets.

## Language

**Back layout**:
How backs are positioned relative to their fronts: Positions only moves the cards for long-edge printing without reflecting artwork, Same positions keeps each card in its front cell, and Mirrored reflects both placement and artwork.
_Avoid_: duplex mode, flip mode

**Back pass order**:
The sequence of back pages in the second pass of manual two-sided printing. Distinct from the printer driver's reverse-order setting.
_Avoid_: reverse print order

**Back orientation**:
Whether back artwork is upright or rotated 180° on its page. It does not change the cells occupied by the backs.
_Avoid_: back layout, flip mode

**Card back override**:
A back chosen for one card that takes precedence over its group back.
_Avoid_: custom back, per-slot back

**Card link**:
A URL identifying a single card on a card-database or deck-building site (Scryfall, EDHREC, Moxfield, Archidekt), as opposed to a deck URL or a Drive file link.
_Avoid_: card URL, card page

**Color correction mode**:
Which system corrects print colors for a printer: Printer default (the driver's automatic correction), Printer driver (the driver's color controls, set from the app) or In app (the app corrects the card images and the driver makes no adjustment). Only one is active at a time.
_Avoid_: color profile, color management

**Color preset**:
A named, per-printer snapshot of the color correction mode, its in-app values, and the printer driver's settings.
_Avoid_: color profile (that is an ICC file)

**Cut test sheet**:
One Silhouette sheet printed with the registration marks and thin cut lines in place of card art, used to check the cutter's alignment, and front/back alignment, before printing real cards.
_Avoid_: test print, calibration sheet (calibration is the image-crop tool)

**Default card back**:
The back given to every newly created group; one per installation, shared by all projects.
_Avoid_: global cardback, project cardback

**Group**:
A named, ordered set of cards in a project, created by opening an order file or by the user; it owns a group back.
_Avoid_: source file, section

**Group back**:
The back every card in a group prints with unless the card has a card back override.
_Avoid_: group cardback setting

**Placeholder**:
The MPC Autofill card whose identity a custom local image borrows.
_Avoid_: dummy card, stand-in

**Print flow**:
How a print job handles card backs: Fronts only, Automatic two-sided (the printer turns the sheet), or Manual two-sided (the user re-feeds the sheets).
_Avoid_: print mode, duplex mode

**Print page**:
One rendered side of a sheet. Page numbers identify sides in preview order; a two-sided sheet has a front page and a back page.
_Avoid_: sheet, card image

**Re-feed**:
Putting sheets already printed with fronts back into the printer so their backs print.
_Avoid_: reload, reinsert

**Recent project**:
A project file the user recently opened or saved, offered in the File menu for reopening; at most five, shared by all projects.
_Avoid_: session (that is the restored working project), history

**Scryfall binding**:
The link from a card to one Scryfall printing, used to show the card's game details and, for a Scryfall image, as its identity in place of a placeholder.
_Avoid_: Scryfall link (clashes with card link), Scryfall match

**Session**:
The working project as the user last left it, saved or not, restored at the next launch.
_Avoid_: autosave, recent project

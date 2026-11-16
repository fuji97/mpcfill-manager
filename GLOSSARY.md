# MPC Order Manager

Desktop tool for assembling MPC Autofill orders and printing card sheets.

## Language

**Back layout**:
How back cards on a back page are positioned relative to their fronts: Mirrored (positioned for automatic long-edge duplex) or Linear (same cell as the front).
_Avoid_: duplex mode, flip mode

**Card link**:
A URL identifying a single card on a card-database or deck-building site (Scryfall, EDHREC, Moxfield, Archidekt), as opposed to a deck URL or a Drive file link.
_Avoid_: card URL, card page

**Color preset**:
A named, per-printer snapshot of the printer driver's settings, used to recall a color correction.
_Avoid_: color profile (that is an ICC file)

**Print flow**:
How a print job handles card backs: Fronts only, Automatic two-sided (the printer turns the sheet), or Manual two-sided (the user re-feeds the sheets).
_Avoid_: print mode, duplex mode

**Re-feed**:
Putting sheets already printed with fronts back into the printer so their backs print.
_Avoid_: reload, reinsert

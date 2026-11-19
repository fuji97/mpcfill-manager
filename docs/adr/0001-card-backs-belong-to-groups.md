# Card backs belong to groups

Order XML has one global `<cardback>` plus sparse per-card `<backs>`, so merging orders with different backs forced a lossy pick and refused custom local backs outright. A back is now a property of each group: the group back is snapshotted from the app-wide default card back when the group is created, or taken from an opened order's `<cardback>`, and card back overrides sit on top of it. We snapshot instead of falling back live to the default so that a saved project prints the same on any machine and changing the default never silently changes existing projects. On export the most-used back becomes `<cardback>` and every other card gets an explicit `<backs>` entry.

## Considered Options

- Live fallback to the default card back: rejected, because changing the default would silently change every project that never set its own back.
- One project-wide back with the conflict dialog: rejected, because merges stay lossy.

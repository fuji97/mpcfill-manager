# mpcfill.com / mpc-autofill API research

Reverse-engineered from the [chilli-axe/mpc-autofill](https://github.com/chilli-axe/mpc-autofill)
backend source (the software that runs mpcfill.com). This is the reference for building the
"browse alternate art" / "update image" picker feature. `MpcFillApiClient.cs` already implements
the `/2/cards/` endpoint documented here; this doc adds the search/catalogue endpoint needed to
list *all* available art for a card name, which the app calls through `MpcFillApiClient.SearchAsync`.

Authoritative source for exact field shapes: the repo publishes JSON Schema files at
`schemas/schemas/**` (auto-generated from the Pydantic models via `schemas/quicktype.ts`), which
is more reliable than reading the Django views by eye. All shapes below were pulled from those
schema files plus `MPCAutofill/cardpicker/views.py` and `models.py`.

## Base URL and known endpoints

Base: `https://mpcfill.com` (same as `MpcFillApiClient.BaseUrl`).

Routes (from `MPCAutofill/cardpicker/urls.py`), all under `/2/` unless noted:

| Route | Method | Purpose |
|---|---|---|
| `2/editorSearch/` | POST | **The one we need** — given search queries, return matching card identifiers |
| `3/editorSearch/` | POST | Newer version of the same (same shape, different route prefix — not yet checked for diffs) |
| `2/cards/` | POST | Already implemented in `MpcFillApiClient.LookupAsync`. Given identifiers, return full metadata |
| `2/sources/` | GET | List all card sources (Drive folders etc.) — needed to build `SourceSettings.sources` |
| `2/cardbacks/` | POST | Returns identifiers for all cards tagged as cardbacks — **this is the endpoint for the "update default back" picker** |
| `2/exploreSearch/` | POST | Powers mpcfill.com's own `/explore` browse-all-cards page (query + pagination + sort); not needed here since editorSearch + cards is sufficient and simpler |
| `2/tags/` | GET | Hierarchical catalogue for the include/exclude tag filters |
| `2/DFCPairs/`, `2/languages/`, `2/importSites/`, `2/sampleCards/`, `2/contributions/`, `2/info/`, `2/patreon/`, `2/searchEngineHealth/` | — | Not relevant to this feature |

## `GET /2/tags/` — tag catalogue

The endpoint returns a tree, not the flat `results` list used by several older endpoints. Each node
has a `name`, zero or more `children`, optional aliases, and a `parent` name. The UI keeps this
tree intact so broad categories can be expanded to select a specific child tag.

```jsonc
{
  "tags": [
    { "name": "Frame", "children": [
      { "name": "Borderless", "children": [] }
    ] }
  ]
}
```

## The key insight: `identifier` *is* the Google Drive id

`Card.identifier` in the Django model (`models.py`):

```python
identifier = models.CharField(max_length=200, unique=True)  # e.g. drive ID, root directory path
```

So `editorSearch` returning a list of `identifier` strings for a query is directly usable with the
app's existing Drive-id-based thumbnail URLs (`MpcFillApiClient.SmallThumbnailUrl`/
`MediumThumbnailUrl`/`FullImageUrl`) and with `ImageCache`, which is already keyed purely by Drive
id. No new caching or URL-building logic is needed — only the search call itself.

## `POST /2/editorSearch/` — search for alternate art

### Request (`EditorSearchRequest`)

```jsonc
{
  "queries": [
    // key is an arbitrary hash/label chosen by the caller; echoed back in the response.
    // A single query is fine — just send one entry.
    {
      "query": "Lightning Bolt",       // string | null — the search text
      "cardType": "CARD",              // "CARD" | "CARDBACK" | "TOKEN"
      "expansionCode": "",             // optional, omit or ""
      "collectorNumber": ""            // optional, omit or ""
    }
  ],
  "searchSettings": {
    "searchTypeSettings": {
      "fuzzySearch": false,
      "filterCardbacks": false
    },
    "sourceSettings": {
      // list of [sourcePrimaryKey, isActive] pairs, in the order sources should be searched.
      // Fetch from GET /2/sources/ and mark all active ([pk, true]) for "search everywhere".
      "sources": [[1, true], [2, true], ...]
    },
    "filterSettings": {
      "minimumDPI": 0,        // mpcfill.com's own frontend default
      "maximumDPI": 1500,     // mpcfill.com's own frontend default
      "maximumSize": 30,      // MB, mpcfill.com's own frontend default
      "languages": [],        // empty = all languages
      "includesTags": [],
      "excludesTags": []
    }
  }
}
```

Constants confirmed from `frontend/src/common/constants.ts`:
`MinimumDPI = 0`, `MaximumDPI = 1500`, `MaximumSize = 30` (MB).

Max query count per request: `EDITOR_SEARCH_MAX_QUERIES = 300` (server-enforced; upstream
`chilli-axe/mpc-autofill` commit `2223927`). The image search dialog sends 1 query; batch import
(`MpcFillApiClient.SearchManyAsync`) packs up to 50 distinct queries per POST
(`EditorSearchChunkSize`) to keep responses small and requests under the rate limit.

### Response (`EditorSearchResponse`)

```jsonc
{
  "results": ["driveId1", "driveId2", "driveId3", "..."]
}
```

**No server-side pagination** — this returns *all* matching identifiers for the query in one shot,
already ordered by the backend's relevance/priority ranking (`retrieve_card_identifiers`, which
sorts by the same `priority` field found in `Card.serialise()`). Any pagination for the "grid with
pages" UI must be done **client-side**: slice this id list into pages, and only call `/2/cards/`
(or just render thumbnails directly by id, since no `/2/cards/` call is even required for images)
for the ids on the currently visible page.

Since thumbnail/full image URLs are derivable from the id alone (see `MpcFillApiClient`'s static
URL builders), **the picker grid doesn't need `/2/cards/` at all for basic browsing** — it only
needs `/2/cards/` if the grid should show metadata (source name, DPI, etc.) per tile or in a
details flyout, exactly like `MainViewModel.GetCardInfo` does today for the main grid.

## `GET /2/sources/` — list of sources for `SourceSettings.sources`

### Response (`SourcesResponse`)

```jsonc
{
  "results": {
    // keyed by source key/slug; value is a Source object
    "some-source-key": {
      "pk": 1,
      "key": "some-source-key",
      "name": "Some Drive Folder",
      "sourceType": "Google Drive",   // "Google Drive" | "Local File" | "AWS S3"
      "externalLink": "https://...",
      "description": "..."
    }
  }
}
```

To search "everywhere" (matching mpcfill.com's default behavior), fetch this once, cache it for the
session, and build `sourceSettings.sources` as `[[pk, true], ...]` for every entry. This list
changes rarely — safe to cache in-memory per app run (no need to persist to disk).

## `POST /2/cardbacks/` — all available cardback art (for the "update default back" picker)

### Request (`CardbacksRequest`)

```jsonc
{
  "searchSettings": { /* same shape as above */ }
}
```

### Response (`CardbacksResponse`)

```jsonc
{
  "cardbacks": ["driveId1", "driveId2", "..."]
}
```

Same pattern as `editorSearch`: flat list of Drive ids, no query text needed (cardbacks aren't
searched by name — this just returns the full catalogue of cardback art). Same client-side
pagination approach applies. This is a separate, simpler entry point than routing a "CARDBACK"
`cardType` through `editorSearch`, and mirrors how mpcfill.com's own frontend fetches cardback
options.

## `Card` object shape (already modeled as `MpcCardInfo` in `MpcFillApiClient.cs`)

Full schema from `schemas/schemas/Card.json` (only a subset is currently mapped onto
`MpcCardInfo`):

```jsonc
{
  "identifier": "string",
  "cardType": "CARD" | "CARDBACK" | "TOKEN",
  "name": "string",
  "priority": 0,                 // NOT currently in MpcCardInfo — drives search result ordering
  "source": "string",            // source key
  "sourceName": "string",
  "sourceId": 0,                 // NOT currently in MpcCardInfo
  "sourceVerbose": "string",     // NOT currently in MpcCardInfo
  "sourceType": "Google Drive" | "Local File" | "AWS S3",  // NOT currently in MpcCardInfo
  "sourceExternalLink": "string",
  "dpi": 0,
  "searchq": "string",
  "extension": "string",
  "dateCreated": "string",
  "dateModified": "string",
  "size": 0,
  "smallThumbnailUrl": "string", // NOT currently in MpcCardInfo (app derives its own from id instead)
  "mediumThumbnailUrl": "string",
  "language": "string",
  "tags": ["string"],
  "canonicalCard": { /* CanonicalCard | null */ },
  "canonicalArtist": { /* CanonicalArtist | null */ }
}
```

`MpcCardInfo`'s existing fields are a strict subset (`identifier`, `name`, `cardType`, `extension`,
`dpi`, `size`, `language`, `sourceName`, `searchq`) — sufficient for the existing card-details
dialog. `priority` would be useful if the picker wants to preserve/display the backend's own
result ranking rather than re-sorting client-side.

## Open questions / things not yet verified against a live request

- Whether `3/editorSearch/` (the newer route) differs in shape from `2/editorSearch/` — not
  checked; `2/` is documented here since it matches the schema files pulled and is the one referenced
  by name in existing `MpcFillApiClient.cs` comments (`/2/cards/`).
- CSRF: endpoints are decorated `@csrf_exempt` in Django, so no CSRF token dance is needed for a
  plain POST from a non-browser HTTP client (confirmed by reading `views.py` decorators).

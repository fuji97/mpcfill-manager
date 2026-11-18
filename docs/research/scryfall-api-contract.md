# Scryfall API contract and deck-site Scryfall ids

## Question
What is the current Scryfall API contract for `/cards/search`, `/cards/{id}`, `/cards/named?fuzzy=`, `/cards/collection`, double-faced `image_uris` vs `card_faces`, required headers and rate limits? Do the Archidekt and Moxfield v3 deck APIs expose a Scryfall id per card, and in which field?

Checked 2026-11-19.

## Sources
- https://scryfall.com/docs/api (Required Headers)
- https://scryfall.com/docs/api/cards/search
- https://scryfall.com/docs/api/cards/named
- https://scryfall.com/docs/api/cards/collection
- https://scryfall.com/docs/api/cards (Card and Card Face objects)
- https://scryfall.com/docs/api/layouts
- https://scryfall.com/docs/api/images
- https://scryfall.com/docs/api/lists
- https://scryfall.com/docs/api/rate-limits
- Live GET `https://archidekt.com/api/decks/1/` (public deck "Fun With Fungus", HTTP 200, 17 card entries)
- Live GET `https://api2.moxfield.com/v3/decks/all/oEWXWHM5eEGMmopExLWRCA`

## Findings
### Required headers (docs/api)
Every request to `api.scryfall.com` MUST carry both `User-Agent` and `Accept`. The User-Agent must accurately name the app and version (e.g. `MpcOrderManager/1.0`); do not let the HTTP library pick it. `Accept` may be generic: `*/*` or `application/json;q=0.9,*/*;q=0.8`.

### Rate limits (docs/api/rate-limits)
- `/cards/search`, `/cards/named`, `/cards/random`, `/cards/collection`: 2/second (500 ms spacing).
- `/cards/manifest`: 10/minute. All other methods (including `/cards/{id}`): 10/second.
- `*.scryfall.io` file origins (card images) have no rate limit.
- HTTP 429 limits access for 30 s; continued abuse can get the app banned. Ignoring 429 is not acceptable. Cache data at least 24 h; use bulk data for large lookups.

### `/cards/search`
- `GET /cards/search?q=...`; `q` max 1000 characters, URL-encoded. Returns a List, 175 cards per page, `page` (default 1) selects the page. List fields: `has_more`, `next_page`, `total_cards`, `warnings` (docs/api/lists).
- `unique`: `cards` (default, one per gameplay object), `art` (one per unique artwork), `prints` (all prints, no rollup). Other params: `order` (name default, set, released, rarity, ...), `dir`, `include_extras`, `include_multilingual`, `include_variations`.
- No match returns an error object (404); the API does not auto-retry with `include:extras` or `lang:any`, and gives no spelling help. Use `unique=prints` to list printings of one card.

### `/cards/{id}`
Returns one Card by Scryfall `id` (UUID). Page not re-read in detail; the id is the Card `id` field ("unique ID for this card in Scryfall's database"). Not in the 2/s group, so 10/s applies.

### `/cards/named`
`exact=` or `fuzzy=`, optional `set=` code to limit the print. Case-insensitive. Exact: 404 if no card has that exact name. Fuzzy: an exact-name match is returned first; otherwise a fuzzy search runs and returns a card only if the server is confident of a unique name; otherwise 404 (ambiguous or none). Example: `/cards/named?fuzzy=aust+comm`.

### `/cards/collection`
- `POST`, `Content-Type: application/json`, body `{"identifiers":[...]}`, max 75 identifiers per request. Returns a List with `data` and a `not_found` array.
- Valid identifier schemas: `{id}`, `{mtgo_id}`, `{multiverse_id}`, `{oracle_id}` (newest edition), `{illustration_id}`, `{name}` (newest edition), `{name,set}`, `{collector_number,set}` (collector number is a string).
- Results come back in request order, but misses break positional mapping; map by `id` / `set`+`collector_number` / `name`, not index, and use `not_found` for misses. Each identifier returns at most one card. Rate limit 2/s, so 100 cards = 2 requests, 500 ms+ apart.
- Gap: a `name`+`set`+`collector_number` triple is not a listed schema; use `{set, collector_number}` when both are known.

### Double-faced cards (docs/api/cards, layouts, images)
- Multi-face cards are one Card with a `card_faces` array. Layouts `split`, `flip`, `transform`, `double_faced_token` always have `card_faces`.
- `image_uris` is nullable on the Card. Per the Card Face docs: for a double-sided card the `image_uris` is on each face; for non-double-sided cards it is on the parent. Use `card.image_uris ?? card_faces[0].image_uris` for the front image. Whether `modal_dfc`/`reversible_card`/split/flip follow the per-face rule was not separately verified.
- Image keys: `png` (744x1040, transparent PNG), `small`, `normal` (488x680), `large` (672x936), `border_crop`, `art_crop`, plus WEBP `thumb`, `grid`, `display`, `crop`, `art`. `image_status`: `missing|placeholder|lowres|highres_scan`.
- Card Face has its own `name`, `mana_cost`, `type_line`, `oracle_text`, `power`/`toughness`/`loyalty`, `artist`; top-level `name` is `Front // Back`.

### Archidekt `GET https://archidekt.com/api/decks/{id}/` (live, 200, no auth)
Per entry in `cards[]`: `quantity`, `categories`, and a nested `card` object containing:
- `card.uid` = Scryfall printing id (sample `92b0be6d-9183-4938-b7a1-ae7f04ba78a0`, Thelon of Havenwood, TSP). `card.id` (56946) is Archidekt's own integer id; do not confuse them.
- `card.edition.editioncode` (`tsp`), `card.collectorNumber` (`"227"`), `card.oracleCard.name`, `card.oracleCard.id`.
- Also: `card.displayName`, `card.multiverseid`, `card.mtgoNormalId`, `card.scryfallImageHash`.
- Verified on one deck sample only; sideboard/maybeboard representation was not examined (`categories` likely).

### Moxfield v3
UNVERIFIED live. `api2.moxfield.com` returned HTTP 403 (Cloudflare HTML challenge) from curl with default UA, with `Mozilla/5.0`, and with `--http1.1` plus `Accept: application/json`. The repo's `DeckSiteImporter.SendMoxfieldRequestWithRetryAsync` works around it (HTTP/1.1, Accept header); not reproduced here.
Secondary, unverified (web-search summary of third-party projects, not Moxfield docs): `boards.<board>.cards` is a map, each value with `quantity`, `finish`, and `card` containing `name` and a Scryfall id (third-party clients call it `scryfall_id`/`scryfallId`; exact JSON casing unconfirmed). Moxfield's API is undocumented. Repo code reads `boards.commanders.cards`, `boards.mainboard.cards`, `quantity`, `card.name`.
Before relying on it, capture one real response (e.g. via the app's working request) and confirm the field name.

## Unverified / gaps
- Moxfield Scryfall-id field name and structure (403 here).
- `/cards/{id}` page details.
- `modal_dfc` / `reversible_card` image placement.
- Archidekt `uid` invariance across all cards; sideboard/maybeboard representation.

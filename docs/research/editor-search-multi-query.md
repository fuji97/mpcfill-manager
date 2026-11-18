# Can mpcfill's editorSearch resolve many card names in one request?

## Question
Does `POST https://mpcfill.com/2/editorSearch/` accept many distinct query texts in one `queries` array? What is the cap, how are results keyed, does one multi-query POST count as one request against the Cloudflare rate limit, and is there another bulk name-resolving endpoint?

## Answer
**Yes.** Many distinct queries per POST work, capped at **300** entries. Results are keyed by the literal query text, then by card type. Batching therefore cuts HTTP requests by up to ~300x.

## Sources
- Upstream `chilli-axe/mpc-autofill` at commit `2223927a52f4975f0c6f1586ccfb113b4a941d17` (master HEAD when checked):
  - `MPCAutofill/cardpicker/constants.py:8`: `EDITOR_SEARCH_MAX_QUERIES = 300`, `CARDS_PAGE_SIZE = 1000`.
  - `MPCAutofill/cardpicker/urls.py`: `2/editorSearch/` -> `old_post_editor_search`; `3/editorSearch/` -> `post_editor_search`.
  - `MPCAutofill/cardpicker/views.py`: `old_post_editor_search` (~l.143-175), `post_editor_search` (l.113-140), `post_cards` (l.230).
  - `MPCAutofill/cardpicker/schema_types.py`: `OldEditorSearchRequest` (l.871), `OldEditorSearchResponse` (l.889), `EditorSearchRequest` (l.531), `EditorSearchResponse` (l.549).
- `docs/mpcfill-api-research.md` in this repo.
- Two live requests, 2026-11-19: `GET /2/sources/` (200), then one multi-query `POST /2/editorSearch/` (200).

## Findings
1. **Cap.** Both editorSearch views reject `len(queries) > EDITOR_SEARCH_MAX_QUERIES` (300) with a `BadRequestException`: "Invalid query count N. Must be less than or equal to 300." The existing doc's "send 1" is an app choice, not a server limit.
2. **`/2/editorSearch/` (legacy, what the app calls).** `queries` is a **list** of `{query, cardType, ...}`. The server dedups by `(query, cardType)`, skips `query == null`, runs one `retrieve_card_identifiers` per distinct pair, and returns `results: { "<query text>": { "<CARD|TOKEN|CARDBACK>": [driveIds...] } }`. The key is the literal query text, which matches `MpcFillApiClient.SearchAsync`'s lookup. The legacy view ignores `expansionCode` and `collectorNumber`. It is marked "kept for backwards compatibility... subject to removal".
3. **`/3/editorSearch/` (current).** `queries` is a **dict** `{ "<caller hash>": {query, cardType, expansionCode?, collectorNumber?} }`. It returns `results: { "<caller hash>": [driveIds...] }`, keyed by the caller's own key (no query-text collisions, no card-type nesting). The cap is the same 300. Only this route honours `expansionCode` and `collectorNumber`. It was not probed live; its shape comes from source only.
4. **Live probe (legacy route).** One POST with 4 queries (`Lightning Bolt`/CARD, `Sol Ring`/CARD, `Counterspell`/CARD, `Lightning Bolt`/TOKEN, all 283 sources active) returned 200 with `{Counterspell:{CARD:329}, Lightning Bolt:{CARD:300, TOKEN:1}, Sol Ring:{CARD:730}}`. So multiple distinct names work, and the same text with two card types nests under one key.
5. **Result size.** Each query returns every matching id with no server pagination (hundreds per popular card). 300 popular names could make a large response. A resolver only needs the first id per query, so use a moderate chunk size (suggest 50-100) rather than 300. That chunk size is a judgement, not measured.
6. **Rate limit.** Cloudflare limits per HTTP request, and a multi-query POST is one HTTP request. The probes (2 requests, spaced ~5 s) saw no 429 and no rate-limit headers. **Not verified**: the limiter's exact rule, and whether a very large or slow POST is treated differently.
7. **Other bulk endpoints.**
   - `POST /2/cards/` takes `cardIdentifiers` (max `CARDS_PAGE_SIZE` = 1000) and resolves **ids** to metadata, not names to ids.
   - `/2/cardbacks/` returns all cardbacks.
   - `/2/exploreSearch/` is a paged single-query browse (`pageSize` <= 100).
   - No other name-to-id bulk endpoint found in `urls.py`.

## Implication for the app
Batch distinct (query, cardType) pairs into `/2/editorSearch/` POSTs of at most ~50-100, and map results back by query text then card type. A 100-card deck then needs 1-2 requests instead of ~100. Alternatively migrate to `/3/editorSearch/`, which gives caller-keyed results and set/collector filtering, which the Scryfall binding work may want.

## Unverified
- Behaviour of `/3/editorSearch/` on the live server (source only).
- Cloudflare's exact rate rule and whether payload size matters.
- Response size and latency at 100-300 queries.
- Whether the live deployment runs the same commit as master HEAD.

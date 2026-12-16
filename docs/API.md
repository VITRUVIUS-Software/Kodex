# Kodex API

Every endpoint of the service, its request, its answer and its error codes. Written from the code in `Kodex/`; when they disagree, the code wins and this file is fixed.

## Conventions

- JSON in and out, property names in camelCase. Ids are UUID strings.
- An id that is not a UUID is treated as unknown: `404 not-found` (in lists, an empty answer).
- Absent fields in a `PATCH` body stay as they are.
- Times are ISO 8601 with an offset, UTC.
- The same address serves the web app: a path outside `/api` and `/health` that is not a file answers the app's `index.html` (`Cache-Control: no-cache`), so a link to a page opens cold; an unknown path under `/api` is `404 not-found`.

### Errors

An expected refusal is `application/problem+json` with the code in `detail`:

```json
{ "type": "https://tools.ietf.org/html/rfc9110#section-15.5.1", "title": "Bad Request", "status": 400, "detail": "query-invalid", "traceId": "…" }
```

Clients translate `detail`; `title` is for people reading logs. The framework refuses some requests before Kodex sees them, with no code: a body that is not valid JSON or has fields of the wrong type (`400`), a `limit` that is not an integer (`400`). A path under `/api` that no endpoint answers, with any method (also a page in `…/pages/{page}` that is not an integer), is `404 not-found`; a `GET` of any other path without a file extension answers the web app's `index.html`.

| Code | Status | Where |
|---|---|---|
| `query-invalid` | 400 | search: `q` empty or longer than 200 characters |
| `not-found` | 404 | any id that is unknown, not visible to the caller, or a document gone from the library |
| `file-missing` | 404 | `…/file`: the index has the document but the file cannot be opened now |
| `page-not-found` | 404 | `…/pages/{page}`: no such page (also every page of a scan) |
| `not-admitted` | 403 | the caller is signed in but waits for an administrator |
| `mark-invalid` | 400 | mark create or change: see the endpoint |
| `pack-invalid` | 400 | pack create or change: see the endpoint |
| `not-owner` | 403 | changing a mark or pack the caller can see but not change; making a pack «для всех» without being an administrator |
| `person-invalid` | 400 | name empty or over 120 characters, note over 500 |
| `self-change` | 400 | an administrator removing, demoting or un-admitting themselves |
| `settings-invalid` | 400 | settings with a field missing or out of range |
| `scan-running` | 409 | a scan is already running |
| `validity-invalid` | 400 | `…/validity`: `validity` missing or not one of `in-force`, `replaced`, `withdrawn` |
| `replaced-by-required` | 400 | `…/validity`: `replaced` without `replacedBy` |
| `replaced-by-too-long` | 400 | `…/validity`: `replacedBy` over 200 characters |
| `note-too-long` | 400 | `…/validity`: `note` over 500 characters |

Scan results (not HTTP errors, see `GET /api/admin/state`): `library-unavailable`, `scan-stopped`, `scan-failed`.

## Sign-in and access

A request signs in with `Authorization: Bearer <token>`:

- **Access key** `kdx_…` (36 characters). Made by `admin add` on the host or by an administrator (`POST /api/admin/people`). Checked on every request: a revoked key or a removed person gets `401` at the next request.
- **VITRUVIUS access token** (only when `Kodex__Identity__Authority` is set): a JWT of type `at+jwt` for audience `Kodex__Identity__Audience` (default `kodex`), issued to a person (it has `amr`). The first sign-in of an account adds a person; with `ssoAccess: "list"` that person waits (`403 not-admitted`) until an administrator admits them. The person is named by the token's `email` when it has one, otherwise by the account id, until an administrator renames them.
- **Browser cookie** (only when `Kodex__Identity__ClientId` is set too). `GET /api/sign-in?return=<local path>` goes to VITRUVIUS and comes back with the cookie `kodex.sign-in` (12 hours), or to `/sign-in?failed=1`. The cookie counts only in requests with the header `X-Kodex` and no `Authorization`. `GET /api/sign-out` ends it and the VITRUVIUS session; `POST /api/sign-out` ends only the cookie.

Four access levels:

| Level | Who | Without it |
|---|---|---|
| anonymous | anyone | — |
| reader | an admitted person, or anyone while `anonymousRead` is on | `401`; `403 not-admitted` for a waiting person |
| person | an admitted person | `401`; `403 not-admitted` |
| admin | an admitted administrator | `401`; `403` (no code) for a person who is not one |

A key that does not work is `401` at every level above anonymous, also while anonymous reading is on: a revoked client must learn it. The same for any other bearer token while VITRUVIUS sign-in is off.

## Service

### `GET /health` — anonymous

`200`, body `Healthy` (text).

### `GET /api/info` — anonymous

What the sign-in page shows.

```json
{ "name": "Kodex", "version": "1.0.0", "documents": 1240, "anonymousRead": false, "sso": true, "webSignIn": true, "cloudFragments": false }
```

`version` is the build's informational version (it may carry a `+<commit>` suffix); `documents` counts indexed documents; `sso` says whether VITRUVIUS tokens are taken; `webSignIn`, whether the browser can sign in through VITRUVIUS; `cloudFragments`, whether the organization lets Kaska Studio send fragments of the documents to cloud AI models (see `PUT /api/admin/settings`).

## Norms

### `GET /api/norms/search?q=&limit=&pack=&section=&document=` — reader

- `q` (required): 1–200 characters after trimming. Otherwise `400 query-invalid`.
- `limit`: default 20, clamped to 1–50.
- `pack`: only documents of that pack. A pack that does not exist or the caller cannot see: `404 not-found`.
- `section`: only documents of that section, exactly as `GET /api/norms/sections` gives it.
- `document`: only that document — search inside one document. A document that does not exist or is gone from the library: `404 not-found`.

The filters combine.

Answer: an array of hits, at most `limit`. First the documents whose designation starts with `q` (spelling noise ignored: `ГОСТ 26633` finds `ГОСТ 26633-2015`; an exact match first) or, when `q` has a number, holds it from one of its parts (`1992-1-1` finds `СП РК EN 1992-1-1:2004/2011`), then pages found by words and by meaning, best first. Only indexed documents. A document can appear in both parts.

- By words: pages that contain them (Russian stemming; PostgreSQL web search syntax: `"phrase"`, `-word`, `or`), the 50 best.
- By meaning: the 50 passages (parts of a page up to 1000 characters) nearest to the query in a local model (multilingual-e5-small, Russian and Kazakh, run inside Kodex: nothing leaves the server), the best passage standing for its page. A query in one's own words finds a page that says it otherwise. A page found by meaning alone comes only if its passage is near enough (cosine similarity at least 0.86, `Embeddings.Near`), which cuts most noise; a query near the library's subjects still gets pages by meaning, even where no norm answers it. A page the words found needs no such nearness.
- The two lists are merged by their places in them (reciprocal rank fusion): a page high in both comes first. A page found by words has a `snippet` with the hits marked; a page found by meaning alone has its passage as the `snippet`, nothing marked.
- A query that finds documents by designation gets no hits by meaning: it names what it wants, and the answer is as without search by meaning.
- A document is found by meaning once the scan has embedded it (`counts.embedded` in `GET /api/admin/state`); until then, and when the image has no model files, by words only. `GET /api/norms/sections` counts the documents found by designation and words, not by meaning.

```json
[
  { "documentId": "…", "designation": "ГОСТ 10060-2012", "title": "Бетоны. Методы определения морозостойкости", "section": "Бетоны", "page": 1,
    "snippet": "Морозостойкость бетона определяют базовым методом…", "validity": "in-force", "replacedBy": null, "validitySynced": false, "ocr": false }
]
```

- `designation` may be null (the file has none). `title` never repeats the designation (a file named only by its designation has it as the title).
- `page` is 1 for a designation hit.
- `validity`, `replacedBy`, `validitySynced`, `ocr`: as on the document; a replaced or withdrawn document is still found.
- `snippet`: up to 300 characters of plain text. A hit is between U+E000 and U+E001; everything else is text as it is in the norm (it may contain `<` or `&`) and must never be fed to an HTML renderer.

### `GET /api/norms/sections?q=&pack=` — reader

The sections of indexed documents, for the search filter, by name. `pack` narrows them to that pack's documents, as in search (`404 not-found` for a pack that does not exist or the caller cannot see). With `q` only the documents the search finds are counted, all of them, not the first `limit`; longer than 200 characters: `400 query-invalid`.

```json
[ { "section": "Бетоны", "count": 41 } ]
```

A section is the first-level folder (or the catalogue's group, or a sidecar's `section`); `""` for files at the top of the library.

### `GET /api/norms/documents?section=&pack=` — reader

The documents of a section, of a pack, or all of them, by designation, then by title; scans and unreadable files included. A pack that does not exist or the caller cannot see: `404 not-found`.

```json
[ { "id": "…", "designation": "ГОСТ 10060-2012", "title": "…", "section": "Бетоны", "status": "indexed", "validity": "in-force", "replacedBy": null, "validitySynced": false, "ocr": false } ]
```

### `GET /api/norms/documents/{id}` — reader

```json
{ "id": "…", "designation": "ГОСТ 10060-2012", "title": "…", "section": "…", "sourceUrl": null,
  "fileName": "ГОСТ 10060-2012 Бетоны.doc", "entry": null, "format": "doc", "status": "indexed", "reason": null, "pageCount": 1, "sha256": "…",
  "validity": "replaced", "replacedBy": "ГОСТ 10060-2022", "replacedById": "…", "validityNote": "Приказ № 12", "validitySetAt": "…", "validitySynced": false, "ocr": false }
```

- `sha256`: of the file. A file replaced in the library keeps its `id`: a client that keeps copies keys them by this.
- `entry`: the file's name inside a ZIP of the library; null for a plain file.
- `format`: `pdf`, `docx`, `doc`, `html`, `zip`, `rar`, `unknown`.
- `status`: `indexed`, `scan` (pictures only, no text), `unsupported` (could not be read; `reason` says why). A document gone from the library is `404 not-found`.
- `pageCount`: pages of a PDF; for DOCX, DOC and HTML, parts of about 3000 characters cut between paragraphs. 0 for scans and unsupported files.
- `validity`: whether the norm is in force, as an administrator said (`PUT …/validity`) or as the source instance says (`validitySynced`, see `GET /api/validity`): `in-force` (also every document nobody marked), `replaced`, `withdrawn`. A scan never changes it.
- `replacedBy`: the designation of the replacement as typed, for `replaced` only. `replacedById`: a document of the library with the same designation (spelling noise ignored), indexed ones first; null when there is none.
- `validityNote`, `validitySetAt`: the administrator's note and when it was set (with `validitySynced`, the source's); null for a document nobody marked.
- `validitySynced`: the validity came from the source instance (`Kodex__ValiditySource`), not from an administrator here. An administrator's mark always wins: after `PUT …/validity` it is false and the sync leaves the document alone for good, even when the mark is `in-force`.
- `ocr`: true when the text was recognized from a scan (Tesseract, after the files are read): it may have errors, and a client should say so and send the reader to the original pages. A scan that could not be recognized stays `scan`, its `reason` starting with `ocr:`. With `ocr: no text` or `ocr: timed out` it is not tried again until the file changes (`counts.unrecognized`); any other `ocr:` reason (a program failed, the file could not be read) is tried again at the next scan.

Errors: `404 not-found`.

### `PUT /api/norms/documents/{id}/validity` — admin

```json
{ "validity": "replaced", "replacedBy": "ГОСТ 10060-2022", "note": "Приказ № 12" }
```

Answer: the document, as `GET /api/norms/documents/{id}`, with `validitySynced: false`. Text is trimmed. `replacedBy` is kept for `replaced` only and required there; `note` is dropped for `in-force`.

Errors: `400 validity-invalid`, `replaced-by-required`, `replaced-by-too-long`, `note-too-long`; `404 not-found`.

### `GET /api/norms/documents/{id}/file` — reader

The original file. `Content-Type` by its extension (`application/octet-stream` when unknown), `Content-Disposition: attachment` with the file name. A plain file supports `Range`. A ZIP entry is unpacked on the fly.

Errors: `404 not-found`; `404 file-missing` when the file is gone or locked since the last scan.

### `GET /api/norms/documents/{id}/pages/{page}` — reader

```json
{ "documentId": "…", "designation": "…", "page": 1, "pageCount": 12, "validity": "in-force", "replacedBy": null, "validitySynced": false, "ocr": false, "text": "…", "marks": [ /* mark, see Marks */ ] }
```

`validity`, `replacedBy`, `validitySynced`, `ocr`: as on the document. `marks`: the marks on this page the caller can see, oldest first. Absent for an anonymous reader.

Errors: `404 not-found`; `404 page-not-found` (page outside 1…`pageCount`, or a scan).

### `GET /api/validity` — anonymous, also while anonymous reading is off; only with `Kodex__ValidityPublish`

The statuses this instance gives to others: Kodex VITRUVIUS to the instances of organizations (`Kodex__ValiditySource`). An instance without `Kodex__ValidityPublish=true` (the default) answers `404 not-found`: an organization's marks and notes are not given away.

```json
{ "documents": [ { "designation": "ГОСТ 10060-2012", "designationKey": "гост-10060-2012", "validity": "replaced", "replacedBy": "ГОСТ 10060-2022", "note": "Приказ № 12", "setAt": "…" } ] }
```

- Only `replaced` and `withdrawn` marked by an administrator here (`validitySynced: false`), of documents with a designation still in the library. Statuses taken from a source are not given on, so instances pointed at each other cannot keep a corrected status alive.
- Designations and statuses only: no titles, texts, paths or file names.

**The sync** (an instance with `Kodex__ValiditySource`): at start and then every 24 hours it asks `<source>/api/validity` (30 s for the whole answer, body included; at most 5 MB) and, in one transaction, sets the documents whose designation key matches exactly (the year included). The key is made here from `designation`, by this instance's rules; the source's `designationKey` is not used. Only documents no administrator here marked are set: `validity`, `replacedBy`, `validityNote`, `validitySetAt` from the source, `validitySynced: true`. Of several entries with one key the latest `setAt` wins. A document set by the sync whose key is gone from the source, or that has lost its designation here, is `in-force` again (the source corrected a mistake). A document without a designation is never set. `setAt` may carry any offset; it is kept in UTC. A source that fails, answers with anything but this object, or with an entry that is not a valid status (`null`, no `designation`, an unknown `validity`, `replaced` without `replacedBy`, too long) changes nothing: the error is in `GET /api/admin/state` and in the log.

## People

### `GET /api/me` — person

```json
{ "id": "…", "name": "Анна", "admin": false, "organizations": null }
```

`organizations`: `[{ "id", "name" }]` with organizations from VITRUVIUS (see Marks), otherwise null.

### `GET /api/people` — person

Admitted people, by name, for the share picker: `[{ "id": "…", "name": "…" }]`. With organizations from VITRUVIUS: colleagues, and those the caller has already shared something with.

### `GET /api/admin/people` — admin

Everyone not removed, those waiting first, then by name.

```json
[ { "id": "…", "name": "…", "note": "", "admin": false, "admitted": true, "signIn": "key", "keyHint": "Wx3k", "lastSeenAt": "2026-12-04T09:00:00+00:00" } ]
```

`signIn`: `key` or `vitruvius`. `keyHint`: the last 4 characters of the key, null when the person has none. `lastSeenAt` may be null.

### `POST /api/admin/people` — admin

Body `{ "name": "Анна", "note": "лаборатория бетонов" }` (`note` optional). Adds an admitted person who is not an administrator, with a new key.

`201` `{ "id": "…", "key": "kdx_…" }`. The key is shown only here; only its hash is kept.

Errors: `400 person-invalid` (name 1–120 characters after trimming, note up to 500).

### `PATCH /api/admin/people/{id}` — admin

Body `{ "name"?, "note"?, "admin"?, "admitted"? }`. `204`.

Errors: `404 not-found`; `400 person-invalid`; `400 self-change` (setting `admin` or `admitted` to false on yourself).

### `DELETE /api/admin/people/{id}` — admin

Removes the person: their next request is `401`; their marks and packs are seen by nobody but keep naming them. `204`.

Errors: `404 not-found`; `400 self-change`.

### `POST /api/admin/people/{id}/key` — admin

A new key, the old one stops working. Also for a VITRUVIUS person (e.g. for Studio). `200` `{ "key": "kdx_…" }`.

Errors: `404 not-found`.

### `DELETE /api/admin/people/{id}/key` — admin

Revokes the key. `204`. Errors: `404 not-found`.

## Marks

A mark is a quote on a page with an optional note.

```json
{ "id": "…", "documentId": "…", "page": 3, "quote": "…", "note": null, "visibility": "private",
  "document": { "designation": "ГОСТ 10060-2012", "title": "…", "status": "indexed" },
  "sharedWith": [], "owner": { "id": "…", "name": "Анна" }, "mine": true, "createdAt": "…" }
```

- `document`: enough to list the mark without asking for the document; `status` is `missing` once it is gone from the library (the mark stays).
- `sharedWith` is filled for the owner only; empty for everyone else.

`visibility`:

- `private` — the owner only;
- `organization` — every admitted person of the instance; with organizations from VITRUVIUS (below), the people who work in `organizationId` now;
- `people` — the owner and the people in `sharedWith` (ids).

The marks of a person who is removed or not admitted are seen by nobody.

**Organizations from VITRUVIUS** (`Kodex__Identity__ServerClientId` is set: our own instance). `GET /api/me` then lists where the person works, and marks and packs take and return `organizationId`. It may be left out when the person works in one organization; someone else's, or none to choose, is `400`. A person who leaves stops seeing what is shared there within a minute; what they shared stays with the organization. `sharedWith` takes colleagues only. While the sign-in server does not answer, the last answer holds for an hour. Things shared with the whole instance before this was switched on are seen by their owner only, until shared again.

### `GET /api/marks?document=` — person

Without `document`: all the caller's visible marks, newest first. With `document`: all visible marks of that document by page, then time.

### `POST /api/marks` — person

Body `{ "documentId", "page", "quote", "note"?, "visibility"?, "sharedWith"? }`; `visibility` defaults to `private`. `201` `{ "id": "…" }`.

Errors: `404 not-found` (no such document, or gone from the library); `400 mark-invalid`: page outside 1…`pageCount`, quote empty or over 2000 characters, note over 4000, unknown visibility, `sharedWith` naming someone not admitted or removed.

### `PATCH /api/marks/{id}` — person, the owner

Body `{ "note"?, "visibility"?, "sharedWith"? }`. `"note": ""` removes the note. Outside `people` the list is cleared. `204`.

Errors: `404 not-found`; `403 not-owner`; `400 mark-invalid`.

### `DELETE /api/marks/{id}` — person, the owner

`204`. Errors: `404 not-found`; `403 not-owner`.

### `GET /api/favorites` — person

The caller's favourites, newest first; a document gone from the library stays listed with `status: "missing"`.

```json
[ { "documentId": "…", "designation": "…", "title": "…", "status": "indexed", "addedAt": "…" } ]
```

### `PUT /api/favorites/{documentId}` — person

Adds; twice is the same as once. `204`. Errors: `404 not-found`.

### `DELETE /api/favorites/{documentId}` — person

`204`, also when it was not a favourite.

## Packs

A pack is a named set of documents.

```json
{ "id": "…", "name": "Бетоны", "visibility": "organization", "owner": { "id": "…", "name": "Анна" }, "mine": true,
  "sharedWith": [ { "id": "…", "name": "…" } ],
  "documents": [ { "id": "…", "designation": "…", "title": "…", "section": "…", "status": "indexed", "validity": "in-force", "replacedBy": null, "validitySynced": false, "ocr": false } ] }
```

- `visibility`: as for marks, plus `everyone` — a pack of the administrators («для всех»): no `owner` (null), seen by every admitted person and, while anonymous reading is on, by anonymous readers.
- `sharedWith` is filled for the owner only; empty for everyone else.
- `documents` by designation (or title); a document gone from the library stays with `status: "missing"`. `validity`, `replacedBy`, `validitySynced`, `ocr`: as on the document.
- Changed by its owner; a pack `everyone` by any administrator. The people it is shared with only read it.
- The packs of a person who is removed or not admitted are seen by nobody.

### `GET /api/packs` — reader

Visible packs by name. An anonymous reader sees `everyone` packs only.

### `POST /api/packs` — person

Body `{ "name", "visibility"?, "sharedWith"? }`; `visibility` defaults to `private`. `201` `{ "id": "…" }`.

Errors: `403 not-owner` (`everyone` by a non-administrator); `400 pack-invalid`: name empty or over 120 characters after trimming, unknown visibility, `sharedWith` naming someone not admitted or removed.

### `PATCH /api/packs/{id}` — person, who can change it

Body `{ "name"?, "visibility"?, "sharedWith"? }`. `204`. A pack does not move into or out of `everyone` (`400 pack-invalid`): make a new one.

Errors: `404 not-found`; `403 not-owner`; `400 pack-invalid`.

### `DELETE /api/packs/{id}` — person, who can change it

`204`. Errors: `404 not-found`; `403 not-owner`.

### `PUT /api/packs/{id}/documents/{documentId}` — person, who can change it

Adds the document; twice is the same as once. `204`. Errors: `404 not-found` (pack or document); `403 not-owner`.

### `DELETE /api/packs/{id}/documents/{documentId}` — person, who can change it

`204`, also when the document was not in it. Errors: `404 not-found`; `403 not-owner`.

## Library administration

### `GET /api/admin/state` — admin

```json
{
  "scan": { "running": false, "total": 4, "done": 4, "current": null, "recognizing": false, "embedding": false, "page": 0, "pages": 0, "startedAt": "…", "finishedAt": "…", "nextAt": "…",
            "last": { "indexed": 3, "unchanged": 0, "scans": 1, "unsupported": 0, "missing": 0, "recognized": 0, "unrecognized": 0, "embedded": 3, "error": null, "unlisted": [] } },
  "counts": { "indexed": 3, "scan": 1, "unsupported": 0, "missing": 0, "replaced": 1, "withdrawn": 0, "recognized": 0, "unrecognized": 0, "embedded": 3 },
  "pages": 3, "databaseBytes": 8140467, "libraryBytes": 42962, "scanMinutes": 10,
  "validitySync": { "source": "https://kodex.vitruvius.example", "checkedAt": "…", "applied": 12, "error": null }
}
```

- `scan`: the running scan (`total`, `done`, `current` file) and the last one. `last` is null before the first scan. `last.error`: `library-unavailable` (the folder is missing, cannot be listed, or is empty while documents are indexed: nothing was changed; or it went away during the scan: what was read before stays, the rest is as it was), `scan-stopped` (the service stopped), `scan-failed` (see the log).
- `scan.last.unlisted`: folders, relative to the library with `/` (`.` is the library itself), whose listing broke off or could not be opened in the last scan; sorted, at most 50, empty when none. Files there may be unseen: what was listed is scanned, and the documents of that folder that were not seen (its files, and those of its subfolders the scan did not reach) stay as they were, not missing. A subfolder listed to the end still marks its deleted files missing. The usual cause is a file name longer than 255 bytes (about 127 Cyrillic letters, extension included), which Linux cannot read; the fix is to shorten it. Also a folder the service may not read.
- `scan.recognizing`: the files are read and the scans not tried yet are being recognized, one by one; `current` is then the scan (`path/entry` for a file inside a ZIP), `page` of `pages` its page. `last.recognized` and `last.unrecognized`: scans recognized, and found without text or timed out, in that scan. A library gone during recognition ends the scan with `library-unavailable`; the scans left stay as they were.
- `scan.embedding`: the scans are done and documents are being embedded for search by meaning (passages and their vectors made from the text), one by one: the indexed documents not embedded yet, read anew, or embedded by another model; `current` is then the document, `page` of `pages` its place among them (document n of m). `last.embedded`: documents embedded in that scan. A scan embeds for at most 30 minutes (stopping between documents) and the next scan goes on, so new files are not held up for hours: the first scans after an upgrade to search by meaning embed the whole library over several scans; a stop leaves the document being embedded as it was, and the next scan goes on. A document that fails is left unembedded (found by words) and tried again at the next scan.
- `scan.nextAt`: when the timer scans next (it waits `scanMinutes` after its own scan ends; a manual scan does not move it); null while the timer is off.
- `counts`: documents by status; `replaced` and `withdrawn` count documents in the library by `validity`; `recognized`, indexed documents whose text was recognized from a scan; `unrecognized`, scans not tried again until their file changes (no text, or a page timed out; `scan` counts them too); `embedded`, indexed documents with passages of the current model, found by meaning too.
- `libraryBytes`: the size of the files in the library (a ZIP counted once).
- `validitySync`: null without `Kodex__ValiditySource`. `checkedAt`: the last try, null before the first. `applied`: documents in the library whose validity now comes from the source, as counted after the last successful sync. `error`: why the last try changed nothing — `source-unreachable` (no answer, timeout, an HTTP error), `source-invalid` (not the expected JSON, or an entry that is not a valid status), `source-too-large` (over 5 MB), `sync-failed` (see the log); null after a success.

### `GET /api/admin/problems?status=` — admin

Documents that are `scan` or `unsupported`, last read first. `id` opens the card (`GET /api/norms/documents/{id}`). `status=scan` or `status=unsupported` narrows it; any other value is ignored.

```json
[ { "id": "…", "path": "СН РК 1.03-00-2022.pdf", "entry": null, "status": "scan", "reason": "no text layer", "indexedAt": "…" } ]
```

### `GET /api/admin/problems.csv?status=` — admin

The same list as `kodex-problems.csv` (UTF-8 with BOM, for Excel): `path,entry,status,reason,indexedAt`.

### `POST /api/admin/scan` — admin

Starts a scan now; it runs on after the request ends. `202`. Errors: `409 scan-running`.

### `GET /api/admin/settings` — admin

```json
{ "name": "Kodex", "anonymousRead": false, "ssoAccess": "list", "scanMinutes": 10, "cloudFragments": false, "organizations": false }
```

`organizations` (read only): organizations come from VITRUVIUS.

### `PUT /api/admin/settings` — admin

The whole object without `organizations`, every field required (a missing one must not quietly switch anonymous reading off). `204`.

- `name`: 1–120 characters after trimming.
- `anonymousRead`: anyone who reaches the instance reads the norms without signing in.
- `ssoAccess`: `all` (anyone from VITRUVIUS sign-in gets in) or `list` (they wait for an administrator).
- `scanMinutes`: 1–1440, minutes between scans of the library.
- `cloudFragments`: Kaska Studio may send fragments of the documents (the pages its agent reads, never a whole document) to cloud AI models; off by default. Kodex itself blocks nothing: the web and the API serve the text as before. The switch is the organization's statement, and Kaska Studio carries it out: while it is off, a model that may be in the cloud gets the document and the page, not the text.

Errors: `400 settings-invalid`.

## Configuration

Environment variables of the image (everything else is in the settings above):

| Variable | Default | |
|---|---|---|
| `ConnectionStrings__Kodex` | — | PostgreSQL connection string |
| `Kodex__Library` | `/library` | the library folder, read-only |
| `Kodex__Identity__Authority` | empty | VITRUVIUS sign-in server; empty = keys only, Kodex connects nowhere |
| `Kodex__Identity__Audience` | `kodex` | the audience VITRUVIUS tokens must have |
| `Kodex__Identity__ServerClientId`, `Kodex__Identity__ServerSecret` | empty | a server client with the scope `identity.organizations`: organizations come from VITRUVIUS; empty = the whole instance is one organization |
| `Kodex__Identity__ClientId` | empty | this instance's client at the sign-in server; empty = no VITRUVIUS sign-in in the browser |
| `Kodex__ValidityPublish` | `false` | `true` only at Kodex VITRUVIUS: gives its statuses at `GET /api/validity`; otherwise that is `404` |
| `Kodex__ValiditySource` | empty | another Kodex (Kodex VITRUVIUS) to take validity from, its base address without `/api`; empty = no sync (see `GET /api/validity`) |
| `Kodex__Embeddings__Path` | `/app/model` | the folder with `model.onnx` and `sentencepiece.bpe.model` of multilingual-e5-small (in the image); without them search is by words only |
| `Kodex__PublicUrl` | empty | the address people open Kodex at; empty = taken from the request (wrong behind an HTTPS proxy) |

Commands of the image: `migrate` (brings the database schema up to date, then exits), `admin add "<name>"` (an administrator with a key, printed once), `admin add --account <sub> "<name>"` (an administrator who signs in with that VITRUVIUS account; a removed person with that account is restored, and the command says so). An `http://` authority is logged as a warning at start: the signing keys are fetched unencrypted.

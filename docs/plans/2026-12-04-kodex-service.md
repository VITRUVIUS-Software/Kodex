# Kodex service Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The Kodex server as one Docker image: it indexes a mounted folder of norms, serves search and reading, knows people (keys, VITRUVIUS sign-in), keeps marks, favourites and norm packs, and gives the admin API the web UI (plan 2) will use.

**Architecture:** One ASP.NET Core 10 app (minimal APIs) on PostgreSQL via EF Core, built the way Kaska.Cloud is built. The norms code (`Kaska.Cloud/Norms/`) is ported, not rewritten: text extraction, catalogue metadata, designations, Russian full-text search. New: a folder scanner that keeps the index in step with `/library`, people and two ways to sign in, marks/favourites/packs, admin endpoints, the image and `compose.yaml`.

**Tech Stack:** .NET 10, ASP.NET Core minimal APIs, EF Core 10 + Npgsql + EFCore.NamingConventions, PdfPig, DocumentFormat.OpenXml, AngleSharp, LibreOffice (`soffice`, in the image), xUnit v3 + Testcontainers.PostgreSql + Microsoft.AspNetCore.Mvc.Testing.

**Spec:** `docs/specs/2026-12-04-kodex-design.md`. Screens: `design/screens/*.png` (Penpot file «Kodex»).

**Plans:** this is plan 1 of 3. Plan 2 — the web UI (reader + admin, Angular + PrimeNG) on this API. Plan 3 — Vitruvius.Identity client `kodex`, organizations from Identity, removing `Norms/` from Kaska.Cloud, Kaska Studio. Each is written after the previous one is done.

## Global Constraints

- Repo `VITRUVIUS-Software/Kodex`, local `repos\VITRUVIUS\Kodex`, flat layout: `Kodex/` (app), `Kodex.Tests/`, `Kodex.slnx` at the root. Licence AGPL-3.0 (already in `LICENSE`).
- Copy from Kaska.Cloud as-is unless a task says otherwise: `Directory.Build.props`, `Directory.Packages.props` (keep only the packages this repo uses), `global.json`, `Platform/Id.cs`, `Platform/Result.cs`, the code style (TreatWarningsAsErrors, `this.` qualification, comments explain *why*).
- PostgreSQL 17 (`postgres:17` in compose and in tests). Schema `kodex`. Migrations history table `__ef_migrations_history` in that schema. `migrate` is a separate command run before start, as in Kaska.Cloud.
- Errors are `Result.Fail("<code>").ToProblem(status)`; codes are kebab-case English, listed in `docs/API.md`.
- Kodex makes no outgoing connections except to the VITRUVIUS sign-in server when `Kodex:Identity:Authority` is set (anti-goal in the spec).
- Files under `/library` are never written, copied or moved by Kodex (mounted read-only).
- Configuration (environment): `ConnectionStrings__Kodex`, `Kodex__Library` (default `/library`), `Kodex__Identity__Authority` (optional; empty = no VITRUVIUS sign-in), `Kodex__Identity__Audience` (default `kodex`). Everything else is in the `settings` table and changed through the admin API.
- Organization = the whole instance in this plan (Identity scopes organizations per product; plan 3 decides how SSO organizations reach Kodex). The visibility value is named `organization` already, so plan 3 changes who belongs, not the API.

## Review Focus

1. **The library mount is missing or empty** (Docker started before the network drive came up): a scan must not mark every document `missing`. Expected: the scan stops with error `library-unavailable`, documents stay as they were. Test in Task 3.
2. **A file that cannot be read mid-scan** (locked by a copy in progress, permission denied, truncated): that file gets status `unsupported` with the reason, the scan goes on. Test in Task 3.
3. **Two scans at once** (timer + «Обойти сейчас», or two admins): only one runs; the second request answers `409 scan-running`. Test in Task 8.
4. **A revoked key or a removed person** still holding a browser tab or a Studio session: the next request is `401`, and their private marks are visible to nobody. Test in Task 5.
5. **Anonymous reading switched off**: every `/api/norms/*` call including `/file` answers `401`, while `/api/info` still answers (the sign-in page needs the instance name). Test in Task 4.

---

## File Structure

```
Kodex.slnx  Directory.Build.props  Directory.Packages.props  global.json
Dockerfile  compose.yaml  INSTALL.md  INSTALL.ru.md  docs/API.md
Kodex/
  Program.cs                 host, auth, endpoint groups, commands (migrate, admin add)
  KodexDbContext.cs  Database.cs  Migrations/
  Platform/      Id.cs Result.cs (copied)
  Library/       Designations.cs SourceMetadata.cs TextExtraction.cs (ported)
                 Document.cs Page.cs LibraryScanner.cs ScanState.cs ScanLoop.cs
  Norms/         NormsSearch.cs NormsEndpoints.cs InfoEndpoint.cs
  People/        Person.cs AccessKeys.cs KeyAuthentication.cs Identity.cs PeopleEndpoints.cs AdminCommand.cs
  Settings/      Settings.cs SettingsEndpoints.cs
  Marks/         Mark.cs MarksEndpoints.cs Favorite.cs
  Packs/         Pack.cs PacksEndpoints.cs
  Visibility.cs  who can see a mark or a pack (one place)
  Admin/         AdminEndpoints.cs
Kodex.Tests/
  Testing/       KodexDatabase.cs (fixture) LibraryFolder.cs (ported NormsFolder) TestTokens.cs Api.cs (signed-in client helpers)
  DesignationsTests.cs ExtractionTests.cs ScannerTests.cs SearchTests.cs ReadTests.cs PeopleTests.cs
  MarksTests.cs PacksTests.cs AdminTests.cs
```

---

### Task 1: Solution, database, health

**Files:**
- Create: root build files (copied, see Global Constraints), `Kodex.slnx`, `Kodex/Kodex.csproj`, `Kodex/Program.cs`, `Kodex/KodexDbContext.cs`, `Kodex/Database.cs`, `Kodex/Platform/*`, `Kodex/Migrations/*_Initial.cs`, `Kodex.Tests/Kodex.Tests.csproj`, `Kodex.Tests/Testing/KodexDatabase.cs`, `Kodex.Tests/Testing/AssemblyFixture.cs`, `Kodex.Tests/HealthTests.cs`, `.gitignore`

**Interfaces:**
- Produces: `KodexDbContext` (schema `kodex`, snake_case), `Database.MigrateAsync(string connectionString, CancellationToken)`, `KodexDatabase` fixture with `ConnectionString`, `App(Action<IServiceCollection>? configure = null, Dictionary<string,string?>? settings = null) : WebApplicationFactory<Program>`, `QueryAsync<T>(string sql)` — same shape as Kaska.Cloud's `CloudDatabase`.

- [ ] **Step 1: Test** `HealthTests.Health_answers_without_sign_in`: `GET /health` → 200, body `Healthy`.
- [ ] **Step 2: Run** `dotnet test` → fails (no project).
- [ ] **Step 3: Implement** the projects, an empty `KodexDbContext` with schema `kodex`, `Initial` migration (empty), `migrate` command, `AddHealthChecks()` + `MapHealthChecks("/health").AllowAnonymous()`, fallback authorization policy = authenticated (as in Kaska.Cloud).
- [ ] **Step 4: Run** `dotnet test` → PASS.
- [ ] **Step 5: Commit** `feat: solution, database and health`.

### Task 2: Ported text extraction, metadata and designations

**Files:**
- Create: `Kodex/Library/Designations.cs`, `SourceMetadata.cs`, `TextExtraction.cs` (from `Kaska.Cloud/Kaska.Cloud/Norms/`, namespace `Kodex.Library`), `Kodex.Tests/Testing/LibraryFolder.cs` (from `NormsFolder.cs`), `Kodex.Tests/DesignationsTests.cs`, `Kodex.Tests/ExtractionTests.cs`

**Interfaces:**
- Produces: `Designations.Parse(string title) : string?`, `Designations.Key(string designation) : string`; `SourceMetadata.Load(string folder)` and its per-file `FileMetadata(string? Designation, string Title, string Section, string? SourceUrl, bool Skipped)`; `TextExtraction.Read(string path, string? nameHint, CancellationToken) : Task<Extraction>` with `Extraction(string Status, IReadOnlyList<string> Pages, string? Reason)`, statuses `indexed|scan|unsupported`. Keep the Kaska.Cloud signatures where they exist; rename only the namespace.

- [ ] **Step 1: Port the Kaska.Cloud tests that cover these three files** (extraction of PDF/DOCX/HTML, scan detection, catalogue metadata, Latin look-alikes) into the two test files, then add:

```csharp
[Theory]
[InlineData("ГОСТ 26633-2015 Бетоны тяжёлые", "ГОСТ 26633-2015")]
[InlineData("ГОСТ Р 52085-2003 Опалубка", "ГОСТ Р 52085-2003")]
[InlineData("ГОСТ ISO 6892-1-2015 Металлы", "ГОСТ ISO 6892-1-2015")]
[InlineData("ISO 9001:2015 Quality", "ISO 9001:2015")]
[InlineData("EN 1992-1-1:2004 Eurocode 2", "EN 1992-1-1:2004")]
[InlineData("СНиП 2.01.07-85 Нагрузки", "СНиП 2.01.07-85")]
[InlineData("СП 63.13330.2018 Бетонные конструкции", "СП 63.13330.2018")]
[InlineData("СТО-КЖ-04 Армирование колонн", "СТО-КЖ-04")]
[InlineData("СП РК 2.02-101-2022 Пожарная безопасность", "СП РК 2.02-101-2022")]
[InlineData("Пояснительная записка", null)]
public void Parse_finds_the_designation_at_the_start(string title, string? expected) =>
    Assert.Equal(expected, Designations.Parse(title));
```

and `SourceMetadata` sidecar test: `ГОСТ 1.pdf` + `ГОСТ 1.pdf.json` = `{"designation":"ГОСТ 1-2000","title":"Т","section":"Материалы"}` → all three fields come from the JSON.
- [ ] **Step 2: Run** `dotnet test --filter "FullyQualifiedName~Designations|FullyQualifiedName~Extraction"` → new cases FAIL.
- [ ] **Step 3: Extend** the `Head()` regex with the prefixes above (longest first; `сто` may be followed by `-` and letters, not only digits) and the sidecar reader with `designation` and `section`.
- [ ] **Step 4: Run** → PASS.
- [ ] **Step 5: Commit** `feat: port text extraction and metadata; more designation prefixes, richer sidecar`.

### Task 3: Library scanner

**Files:**
- Create: `Kodex/Library/Document.cs`, `Page.cs`, `LibraryScanner.cs`, `ScanState.cs`, `ScanLoop.cs`, migration `Library`, `Kodex.Tests/ScannerTests.cs`

**Interfaces:**
- Consumes: Task 2.
- Produces:
  - `Document { Id Id; string Path; string? Entry; string? Designation; string? DesignationKey; string Title; string Section; string? SourceUrl; string Format; string Status; string? Reason; string Sha256; long Size; DateTimeOffset Modified; int PageCount; DateTimeOffset IndexedAt }`. `Path` is relative to the library with `/`; `Entry` is the name inside a ZIP (null for a plain file). Unique index on `(path, entry)`. Statuses: `indexed`, `scan`, `unsupported`, `missing`.
  - `Page { Id DocumentId; int Number; string Text; NpgsqlTsVector Search }` — `Search` filled by the database as in Kaska.Cloud (title weighted above body).
  - `LibraryScanner.RunAsync(CancellationToken) : Task<ScanSummary>`; `ScanSummary(int Indexed, int Unchanged, int Scans, int Unsupported, int Missing, string? Error)`.
  - `ScanState` (singleton): `bool Running; int Total; int Done; string? Current; DateTimeOffset? StartedAt; DateTimeOffset? FinishedAt; ScanSummary? Last; bool TryStart(); void Finish(ScanSummary)`.
  - `ScanLoop : BackgroundService` — runs the scanner at start and then every `Settings.ScanMinutes`; uses `ScanState.TryStart()`, so it never overlaps a manual scan.

Rules (the spec's «Папка документов»):
- A document's identity is its `(Path, Entry)`. An existing row keeps its `Id` when the file changes; a new path is a new row.
- Unchanged `Size` and `Modified` → skip without reading. Changed → hash; same `Sha256` → only update `Size`/`Modified`; different → extract and replace pages.
- A path no longer on disk → `Status = missing`, pages deleted, row kept (marks keep their document).
- A path that comes back → indexed again under the same `Id`.
- The library root missing or containing no files while the database has non-missing documents → return `ScanSummary` with `Error = "library-unavailable"`, change nothing.
- One file failing (exception while reading) → that file `unsupported` with `Reason = "<ExceptionType>: <message>"`, the scan continues.
- ZIP entries become documents `(zip path, entry name)`, one level deep, limits from the Kaska.Cloud import (`MaxArchiveEntries = 1000`, `MaxArchiveBytes = 200_000_000`).

- [ ] **Step 1: Tests** (each builds a `LibraryFolder`, runs the scanner against the fixture database, asserts rows):
  - `New_pdf_is_indexed_with_its_pages` — 2-page PDF → status `indexed`, `PageCount == 2`, 2 rows in `pages`.
  - `Edited_file_keeps_its_id_and_gets_new_text` — scan, overwrite with other text, scan → same `Id`, page text is the new text.
  - `Removed_file_becomes_missing_and_returns_with_the_same_id` — scan, delete, scan → `missing`, 0 pages; put back, scan → `indexed`, same `Id`.
  - `Unchanged_file_is_not_read_again` — second scan `Unchanged == 1`, `Indexed == 0`.
  - `Zip_entries_are_documents` — zip with `a.pdf`,`b.docx` → two rows with `Entry` set.
  - `Empty_library_changes_nothing` — scan 1 file, empty the folder, scan → `Error == "library-unavailable"`, document still `indexed`. *(Review Focus 1)*
  - `Unreadable_file_is_unsupported_and_the_scan_goes_on` — one PDF plus one file opened with `FileShare.None` by the test during the scan → locked file `unsupported` with a reason, the PDF `indexed`. *(Review Focus 2)*
- [ ] **Step 2: Run** `dotnet test --filter FullyQualifiedName~Scanner` → FAIL.
- [ ] **Step 3: Implement.** Reuse the Kaska.Cloud import's page insert (100 pages per statement, tsvector built in SQL) and archive limits; progress goes into `ScanState` (`Total` = files found, `Done`, `Current` = relative path).
- [ ] **Step 4: Run** → PASS.
- [ ] **Step 5: Commit** `feat: library scanner keeps the index in step with the folder`.

### Task 4: Search, reading and instance info

**Files:**
- Create: `Kodex/Norms/NormsSearch.cs` (port), `NormsEndpoints.cs` (port), `InfoEndpoint.cs`, `Kodex/Settings/Settings.cs`, migration `Settings`, `Kodex.Tests/SearchTests.cs`, `Kodex.Tests/ReadTests.cs`
- Modify: `Kodex/Program.cs`

**Interfaces:**
- Consumes: Task 3 (`Document`, `Page`).
- Produces:
  - `Settings { string Name = "Kodex"; bool AnonymousRead = false; string SsoAccess = "list"; int ScanMinutes = 10 }` — one row, created by `migrate`; `SsoAccess` is `all|list`.
  - Policy `"Reader"`: passes for any signed-in person (Task 5 adds them; until then nobody), or for anyone when `Settings.AnonymousRead`. Settings are read per request (cached 30 s).
  - Endpoints under `/api/norms` with the Kaska.Cloud contract (`docs/STUDIO.md` there) and these changes: path prefix `/api/norms`; `search` gains `pack=<id>` (applied in Task 7, ignored until then); `documents/{id}` also returns `entry`, `status`, `reason`; `file` serves a ZIP entry by unpacking it (no ranges); documents with status `missing` are `404 not-found` everywhere and never in search.
  - `GET /api/info` (anonymous always): `{ name, version, documents, anonymousRead, sso }` — `documents` counts `indexed`, `sso` = Identity authority configured.

- [ ] **Step 1: Tests.** Port Kaska.Cloud `NormsSearchTests` to `SearchTests` (designation first, Latin look-alikes, title over body, snippet marks U+E000/U+E001, query limits) against the scanner instead of the import, with `AnonymousRead = true` set in the database. Add to `ReadTests`:
  - `Missing_document_is_not_found` — scan, delete file, scan → `GET /api/norms/documents/{id}` 404, search does not list it.
  - `Zip_entry_file_is_served_unpacked` — `GET .../file` returns the entry's bytes.
  - `Anonymous_read_off_closes_every_norms_endpoint_but_not_info` — `AnonymousRead = false`: search, document, page, file → 401; `GET /api/info` → 200 with `name`. *(Review Focus 5)*
- [ ] **Step 2: Run** → FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** → PASS.
- [ ] **Step 5: Commit** `feat: search, reading and instance info`.

### Task 5: People, keys and VITRUVIUS sign-in

**Files:**
- Create: `Kodex/People/Person.cs`, `AccessKeys.cs`, `KeyAuthentication.cs`, `Identity.cs`, `PeopleEndpoints.cs`, `AdminCommand.cs`, migration `People`, `Kodex.Tests/Testing/TestTokens.cs` (port), `Kodex.Tests/Testing/Api.cs`, `Kodex.Tests/PeopleTests.cs`
- Modify: `Kodex/Program.cs`

**Interfaces:**
- Produces:
  - `Person { Id Id; string Name; string Note; bool Admin; bool Admitted; string? KeyHash; string? KeyHint; string? AccountId; DateTimeOffset CreatedAt; DateTimeOffset? LastSeenAt; bool Removed }`. `KeyHint` = last 4 characters. Unique `AccountId`.
  - `AccessKeys.New() : (string Key, string Hash, string Hint)` — key `kdx_` + 32 base62 chars from `RandomNumberGenerator`; hash = SHA-256 hex; compare hashes with `CryptographicOperations.FixedTimeEquals`.
  - Auth schemes: `Key` (Bearer starting `kdx_`) and, only when `Kodex:Identity:Authority` is set, `JwtBearer` configured like Kaska.Cloud (`at+jwt`, audience `Kodex:Identity:Audience`, `amr` required). A policy scheme picks by the token prefix.
  - Signed-in principal carries claim `person` = `Person.Id`. Extension `ClaimsPrincipal.PersonId() : Id?`.
  - SSO: a valid token whose `sub` has no person → a `Person { AccountId = sub, Name = sub, Admitted = Settings.SsoAccess == "all" }` is created; a person not `Admitted`, or `Removed` → `403 not-admitted`. Name comes from the admin later (plan 3 may fill it from Identity).
  - Policies: `"Person"` (signed-in, admitted, not removed), `"Admin"` (`Person` + `Admin`). `"Reader"` from Task 4 now also passes for `Person`.
  - `GET /api/me` (`Person`): `{ id, name, admin }`. `GET /api/people` (`Person`): `[{ id, name }]` of admitted, not removed people — for the share picker.
  - Command: `dotnet Kodex.dll admin add "<name>"` creates an admitted admin with a key and prints the key once; `admin add --account <sub> "<name>"` creates an admitted admin for a VITRUVIUS account.
  - `LastSeenAt` updated at most once a minute per person.

- [ ] **Step 1: Tests** in `PeopleTests`:
  - `Key_signs_a_person_in` — person with key → `GET /api/me` 200 with name.
  - `Wrong_or_revoked_key_is_401` — random `kdx_` → 401; person's `KeyHash` set to null → 401. *(Review Focus 4)*
  - `Removed_person_is_401` — `Removed = true` → 401. *(Review Focus 4)*
  - `Sso_list_mode_creates_a_waiting_person` — `SsoAccess = list`, token for new `sub` → 403 `not-admitted`, a row exists with `Admitted = false`.
  - `Sso_all_mode_admits_at_once` — `SsoAccess = all` → 200.
  - `Admin_add_command_prints_a_working_key` — run `AdminCommand.RunAsync` with a `StringWriter`, take the printed key → `GET /api/me` 200, `admin = true`.
- [ ] **Step 2: Run** → FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** → PASS.
- [ ] **Step 5: Commit** `feat: people, access keys and VITRUVIUS sign-in`.

### Task 6: Marks and favourites

**Files:**
- Create: `Kodex/Visibility.cs`, `Kodex/Marks/Mark.cs`, `MarksEndpoints.cs`, `Favorite.cs`, migration `Marks`, `Kodex.Tests/MarksTests.cs`
- Modify: `Kodex/Norms/NormsEndpoints.cs` (page includes marks)

**Interfaces:**
- Consumes: Task 5 (`PersonId()`, `GET /api/people`).
- Produces:
  - `Visibility` values `private`, `organization`, `people` (+ `everyone` for packs, Task 7). `Visibility.CanSee(Id viewer, Id owner, string visibility, IReadOnlyCollection<Id> sharedWith) : bool` — owner always; `organization` → any admitted person of the instance; `people` → listed people. Removed owner → nobody (owner check also requires the owner not removed). One function used by marks and packs.
  - `Mark { Id Id; Id DocumentId; int Page; string Quote; string? Note; Id OwnerId; string Visibility; Id[] SharedWith; DateTimeOffset CreatedAt; DateTimeOffset UpdatedAt }`. `Quote` ≤ 2000 chars, `Note` ≤ 4000, `Page` within `1..PageCount`.
  - `GET /api/marks?document=<id>` (`Person`) → visible marks `[{ id, documentId, page, quote, note, visibility, sharedWith, owner: { id, name }, mine, createdAt }]`; without `document` → all visible marks, newest first, limit 200.
  - `POST /api/marks` `{ documentId, page, quote, note?, visibility = "private", sharedWith = [] }` → 201 `{ id }`. `PATCH /api/marks/{id}` (owner only) `{ note?, visibility?, sharedWith? }`. `DELETE /api/marks/{id}` (owner only) → 204. Errors: `mark-invalid` 400, `not-found` 404 (also for a mark the caller cannot see), `not-owner` 403.
  - `GET /api/norms/documents/{id}/pages/{n}` for a signed-in person adds `marks: [...]` (same shape) for that page.
  - `Favorite { Id PersonId; Id DocumentId; DateTimeOffset AddedAt }`; `GET /api/favorites` → `[{ documentId, designation, title, addedAt }]`; `PUT /api/favorites/{documentId}` 204; `DELETE` 204.

- [ ] **Step 1: Tests** in `MarksTests` (three people A, B, C):
  - `Private_mark_is_seen_by_its_owner_only` — A creates private → A sees, B gets empty list, B `PATCH` → 404.
  - `Organization_mark_is_seen_by_everyone_signed_in` — B sees it, B cannot `DELETE` (403 `not-owner`).
  - `People_mark_is_seen_by_the_listed_people` — shared with B → B sees, C does not.
  - `Page_answer_carries_the_page_marks` — page 1 has the mark, page 2 does not.
  - `Removed_owner_marks_are_hidden` — A removed → B no longer sees A's organization mark. *(Review Focus 4)*
  - `Mark_on_a_page_out_of_range_is_invalid` — 400 `mark-invalid`.
  - `Favorites_round_trip`.
- [ ] **Step 2: Run** → FAIL.
- [ ] **Step 3: Implement.** `SharedWith` as a `uuid[]` column (Npgsql array), checked in SQL with `= any(...)`.
- [ ] **Step 4: Run** → PASS.
- [ ] **Step 5: Commit** `feat: marks and favourites with visibility`.

### Task 7: Norm packs

**Files:**
- Create: `Kodex/Packs/Pack.cs`, `PacksEndpoints.cs`, migration `Packs`, `Kodex.Tests/PacksTests.cs`
- Modify: `Kodex/Norms/NormsSearch.cs` (`pack` filter)

**Interfaces:**
- Consumes: `Visibility` (Task 6).
- Produces:
  - `Pack { Id Id; string Name; Id? OwnerId; string Visibility; Id[] SharedWith; DateTimeOffset CreatedAt; DateTimeOffset UpdatedAt }` — `OwnerId == null` and `Visibility == "everyone"` is a pack «для всех», made and changed by admins only. `PackDocument { Id PackId; Id DocumentId; Id AddedBy; DateTimeOffset AddedAt }`.
  - `GET /api/packs` (`Reader`; anonymous sees only `everyone` packs) → `[{ id, name, visibility, owner: { id, name } | null, mine, documents: [{ id, designation, title, section, status }] }]` — this is what Studio reads (plan 3).
  - `POST /api/packs` `{ name, visibility = "private", sharedWith = [] }` (`Person`; `everyone` only for `Admin`) → 201 `{ id }`. `PATCH /api/packs/{id}` `{ name?, visibility?, sharedWith? }`, `DELETE /api/packs/{id}` — owner, or admin for `everyone` packs. `PUT /api/packs/{id}/documents/{documentId}` / `DELETE` — owner, or admin for `everyone` packs; people a pack is shared with only read it. Errors `pack-invalid`, `not-found`, `not-owner`.
  - Search `pack=<id>`: only documents of that pack; a pack the caller cannot see → `404 not-found`.

- [ ] **Step 1: Tests** in `PacksTests`:
  - `Everyone_pack_is_listed_for_every_person_and_anonymous_reader` (with `AnonymousRead = true`).
  - `Only_an_admin_makes_an_everyone_pack` — non-admin → 403.
  - `Shared_pack_lists_its_documents_for_the_listed_person` — status of a `missing` document shows as `missing`.
  - `Search_by_pack_returns_only_its_documents`.
  - `Search_by_someone_elses_private_pack_is_not_found`.
- [ ] **Step 2: Run** → FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** → PASS.
- [ ] **Step 5: Commit** `feat: norm packs`.

### Task 8: Admin API

**Files:**
- Create: `Kodex/Admin/AdminEndpoints.cs`, `Kodex/Settings/SettingsEndpoints.cs`, `Kodex.Tests/AdminTests.cs`
- Modify: `Kodex/People/PeopleEndpoints.cs`

**Interfaces:**
- Consumes: `ScanState`, `LibraryScanner` (Task 3), `Person`, `AccessKeys` (Task 5), `Settings` (Task 4).
- Produces (all `Admin`), the data behind `design/screens/admin-*.png`:
  - `GET /api/admin/state` → `{ scan: { running, total, done, current, startedAt, finishedAt, last }, counts: { indexed, scan, unsupported, missing }, pages, databaseBytes, libraryBytes, scanMinutes }` — `databaseBytes` = `pg_database_size(current_database())`, `libraryBytes` = sum of `Size` of non-missing plain files.
  - `GET /api/admin/problems?status=scan|unsupported` → `[{ path, entry, status, reason, indexedAt }]`, newest first; `GET /api/admin/problems.csv` same rows as CSV.
  - `POST /api/admin/scan` → 202, or `409 scan-running`. *(Review Focus 3)*
  - `GET /api/admin/people` → `[{ id, name, note, admin, admitted, signIn: "key"|"vitruvius", keyHint, lastSeenAt }]` (not removed).
  - `POST /api/admin/people` `{ name, note }` → 201 `{ id, key }` (key shown once). `POST /api/admin/people/{id}/key` → `{ key }` (replaces the old one). `DELETE /api/admin/people/{id}/key` → 204. `PATCH /api/admin/people/{id}` `{ name?, note?, admin?, admitted? }`. `DELETE /api/admin/people/{id}` → 204 sets `Removed`. An admin cannot remove or un-admin themselves (`400 self-change`) — the instance must keep an admin.
  - `GET /api/admin/settings` / `PUT` `{ name, anonymousRead, ssoAccess, scanMinutes }`; `scanMinutes` in `1..1440`, `name` 1..120 chars, else `400 settings-invalid`.

- [ ] **Step 1: Tests** in `AdminTests`:
  - `Reader_is_403_on_admin_endpoints`.
  - `Second_scan_request_while_one_runs_is_409` — hold `ScanState.TryStart()` in the test, `POST /api/admin/scan` → 409 `scan-running`. *(Review Focus 3)*
  - `New_key_replaces_the_old_one` — old key 401, new 200.
  - `Admin_cannot_remove_themselves` — 400 `self-change`.
  - `Problems_list_scans_and_unsupported_with_reasons`.
  - `Settings_round_trip_and_validation` — `scanMinutes = 0` → 400.
- [ ] **Step 2: Run** → FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** → PASS.
- [ ] **Step 5: Commit** `feat: admin API`.

### Task 9: Image, compose, install guide, API reference

**Files:**
- Create: `Dockerfile`, `compose.yaml`, `.dockerignore`, `INSTALL.md`, `INSTALL.ru.md`, `docs/API.md`
- Modify: `README.md`

**Interfaces:**
- Consumes: everything above.
- Produces: image `ghcr.io/vitruvius-software/kodex` (built locally here; publishing is plan 2's release step); `compose.yaml` with services `db` (`postgres:17`, volume `kodex-db`), `migrate` (same image, `command: ["migrate"]`, `depends_on: db healthy`), `kodex` (`depends_on: migrate completed successfully`, port `8080`, volume `${KODEX_LIBRARY}:/library:ro`).

- [ ] **Step 1: Dockerfile** — like Kaska.Cloud's (sdk build → aspnet runtime, `USER $APP_UID`) plus `apt-get install -y --no-install-recommends libreoffice-writer-nogui fonts-dejavu` in the runtime stage.
- [ ] **Step 2: Build** `docker build -t kodex .` → succeeds; `docker run --rm kodex sh -c "which soffice"` prints a path.
- [ ] **Step 3: compose.yaml** and **INSTALL** (ru and en): requirements, `KODEX_LIBRARY` and `POSTGRES_PASSWORD` in `.env`, `docker compose up -d`, first admin `docker compose run --rm kodex admin add "Имя"`, how to name files and write a sidecar JSON (`designation`, `title`, `section`), turning on VITRUVIUS sign-in (`Kodex__Identity__Authority`), update (`docker compose pull && docker compose up -d`), backup (`pg_dump` of `db` only — documents stay in the organization's folder), what «Сканы» and «Не прочитаны» mean and what to do.
- [ ] **Step 4: Live check** — folder with 3 files (a PDF, a DOCX, a DOC) plus one scan PDF; `docker compose up -d`; `admin add`; `curl -H "Authorization: Bearer <key>" localhost:8080/api/admin/state` shows `indexed: 3, scan: 1`; search finds a word from the DOC (proves LibreOffice in the image); `docker compose down`.
- [ ] **Step 5: docs/API.md** — every endpoint above with its request, answer and error codes (source for plan 2 and plan 3).
- [ ] **Step 6: Commit** `feat: image, compose and install guide`.

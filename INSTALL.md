# Installing Kodex

Kodex is a service for normative documents: it reads your organization's folder of norms, finds them by designation and by text, and serves them to your staff. The documents stay on your server: Kodex only reads the folder and never changes anything in it.

Russian version (primary): [INSTALL.ru.md](INSTALL.ru.md).

## Requirements

- A Linux server with Docker Engine and Docker Compose v2 (the `docker compose` command). Windows or macOS with Docker Desktop works too.
- 3 GB of memory (Kodex itself takes up to about 0.7 GB while the scan computes search by meaning, about 0.5 GB after it), 2 cores. Disk for the database: about as much as the text of the documents (usually less than the files themselves), plus about 1 GB per 90 thousand pages for search by meaning.
- The document folder, reachable on the server. A network share must be mounted on the server **before** Docker starts. Kodex runs as uid 1654, not root: the folder and its files must be readable by any user (or by uid 1654).
- Port 8080 free (another port is set in `.env`, see below).

## Install

1. Make a folder for Kodex and download `compose.yaml` into it:

   ```sh
   sudo mkdir -p /opt/kodex && cd /opt/kodex
   sudo curl -fsSLO https://raw.githubusercontent.com/VITRUVIUS-Software/Kodex/main/compose.yaml
   ```

2. Create a `.env` file next to it. `KODEX_LIBRARY` is the full path to the document folder, `POSTGRES_PASSWORD` a long random database password:

   ```sh
   sudo tee .env <<EOF
   KODEX_LIBRARY=/srv/norms
   POSTGRES_PASSWORD=$(openssl rand -hex 24)
   EOF
   sudo chmod 600 .env
   ```

   The file holds the database password, so only root may read it. A password of your own instead of the generated one: Latin letters and digits only; `;`, `$` and quotes break the settings.

   Another port instead of 8080: add the line `KODEX_PORT=8090`.

3. Start:

   ```sh
   sudo docker compose up -d
   ```

   This starts the database, then the `migrate` step (prepares the database and exits), then Kodex itself. Kodex reads the folder right after it starts; then it goes through it every 10 minutes and reads only new and changed files.

4. Check:

   ```sh
   sudo docker compose ps -a      # db and kodex running, migrate exited (0)
   curl http://localhost:8080/health   # Healthy
   ```

## The first administrator

```sh
sudo docker compose run --rm kodex admin add "Ivan Petrov"
```

The command prints an access key like `kdx_…`. **It is shown only once**: keep it in a password manager. With this key the administrator signs in to Kodex and adds the other staff. Open `http://<host>:<port>/` in a browser (for example `http://localhost:8080/`) and enter the key on the sign-in page. A lost key can be replaced: another administrator issues a new one (the old one stops working), or add one more administrator with the same command.

```sh
# the person's id is in the list: curl -H "Authorization: Bearer kdx_ADMIN_KEY" http://localhost:8080/api/admin/people
curl -X POST -H "Authorization: Bearer kdx_ADMIN_KEY" http://localhost:8080/api/admin/people/PERSON_ID/key
```

Check the key by reading the library state:

```sh
curl -H "Authorization: Bearer kdx_YOUR_KEY" http://localhost:8080/api/admin/state
```

In the answer, `counts` shows how many documents were read (`indexed`), how many turned out to be scans (`scan`), and how many could not be read (`unsupported`).

## Settings

Until Kodex has an administrator page, settings are changed with a request. The current ones:

```sh
curl -H "Authorization: Bearer kdx_ADMIN_KEY" http://localhost:8080/api/admin/settings
```

New ones are sent all five at once: a missing field is an error, not "keep as it was".

```sh
curl -X PUT -H "Authorization: Bearer kdx_ADMIN_KEY" -H "Content-Type: application/json" \
  -d '{"name":"Laboratory norms","anonymousRead":true,"ssoAccess":"list","scanMinutes":10,"cloudFragments":false}' \
  http://localhost:8080/api/admin/settings
```

- `name` — the name on the sign-in page;
- `anonymousRead` — "reading without sign-in": anyone who opens Kodex on the organization's network searches and reads the norms without a key; marks are seen only by signed-in staff;
- `ssoAccess` — VITRUVIUS sign-in: `list` — a new person waits until an administrator admits them, `all` — everyone with an account gets in;
- `scanMinutes` — how often the folder is scanned, in minutes (1 to 1440);
- `cloudFragments` — whether Kaska Studio may send fragments of the documents to cloud AI models (see below).

## Putting documents in the folder

- Formats: PDF, DOCX, DOC, HTML, and ZIP archives of them (Kodex reads the files inside an archive; the archive stays in the folder as it is).
- Links to folders (symbolic links, Windows junctions) inside the library are not followed: their files are not indexed. Put the documents in the folder itself.
- A first-level subfolder is a section: `Concrete/…`, `Reinforcement/…`.
- Start the file name with the document's designation, then the title:

  ```
  Бетоны/ГОСТ 10180-2012 Бетоны. Методы определения прочности по контрольным образцам.pdf
  Пожарная безопасность/СП РК 2.02-101-2022 Пожарная безопасность зданий и сооружений.docx
  ```

  Kodex finds the designation at the start of the name itself: ГОСТ, ГОСТ Р, СТ РК, СП, СП РК, СН РК, СНиП, ISO, EN, СТО and others. The title is the rest of the name after the designation.

  A name longer than 255 bytes (about 127 Cyrillic letters, extension included) cannot be read in the container: Kodex does not see that file, nor the files after it in the same folder. The «State» page of the administrator screens names such a folder under the last scan. Shorten the file name. If there are many and the folder is on a Windows disk, `dev/short-names.py` in the repository makes a mirror of it with short names (hard links: no extra disk space, the folder itself is not changed). If such a name lies in the library folder itself, the scan may report «library unavailable» instead; rename the file.

- If the file name cannot be changed, put a description next to it: a JSON file with the same name plus `.json`:

  `Арматура/scan_0457.pdf.json`

  ```json
  { "designation": "ГОСТ 34028-2016", "title": "Прокат арматурный для железобетонных конструкций", "section": "Арматура" }
  ```

  Any field can be left out; it then comes from the file name and the folder. Save the file as UTF-8.

- To replace a document, put the new file under the same name. A document deleted from the folder leaves the search at the next pass; staff notes on it are kept.
- To go through the folder now instead of waiting 10 minutes ("Scan now"):

  ```sh
  curl -X POST -H "Authorization: Bearer kdx_YOUR_KEY" http://localhost:8080/api/admin/scan
  ```

## "Scans" and "Not read"

The administrator sees two lists of problem files (also as an Excel file: `/api/admin/problems.csv`).

**Scans** are PDFs with only pictures of pages and no text layer. Kodex recognises them itself (Tesseract, Russian and Kazakh): once a pass has read every other file, it recognises the scans it has not tried yet, one by one. A recognised document is found and read like any other, but tagged "распознан" with the line "the text was recognised automatically and may have errors": check numbers and designations against the pages of the original. A scan in which no text was found (or a page took over 2 minutes) stays in the "Scans" list with the reason; Kodex does not try it again until the file changes. On any other error (the file could not be read, a program failed) the list shows the reason too, but the next pass tries again. What to do about it: find an electronic version of the document with text and put it under the same name.

Recognition is slow: about 6 seconds a page (one processor core, so as not to take the whole server). So the first pass after scans appear takes longer: 500 pages of scans add about 50 minutes, for example, and "Scan now" waits meanwhile. The "State" page shows the progress: "Распознавание: <document>, страница n из m". Stopping Kodex interrupts recognition; the unfinished document starts over at the next pass.

**Not read** are files Kodex could not open. The list gives the reason. Common cases:

- the file is damaged or password-protected: open it and save it again as PDF or DOCX;
- a RAR archive: unpack it or repack it as ZIP;
- an unknown format (XLS, a picture and so on): not a document to search, it can be taken out of the folder;
- the file was being copied during the pass: nothing to do, it is read at the next pass.

If the document folder is not reachable (the network drive did not mount or dropped during a pass, or Kodex may not read it), Kodex leaves what it has read untouched and waits for the next pass. The log shows `library-unavailable`:

```sh
sudo docker compose logs kodex
```

## Search by meaning

Kodex searches by meaning as well as by words: the query «сколько выдерживать образцы бетона перед испытанием» finds the page that says «кубы хранят в камере нормального твердения 28 суток». For this the pages are cut into passages of up to 1000 characters, and a model (multilingual-e5-small, which knows Russian and Kazakh) turns each passage into a set of numbers. The model is part of the Kodex image and runs on your server: the text of the documents is sent nowhere, and Kodex contacts nobody for it.

The scan computes the passages: after reading the files and recognising the scans, it takes the documents not yet in search by meaning, one by one. A scan spends at most 30 minutes on it and the next scan goes on, so new files are found by words no later than about 40 minutes after they appear (with scans every 10 minutes). The first pass after the update does the whole library and takes long: on 8 cores (Kodex takes half the server's cores) about 14 passages a second, so a library of 88 thousand pages (about 215 thousand passages) takes about 4 hours of work, over about 5½ hours of scans. On 2 cores (one for the model) it is about 3 times slower: count on about 13 hours of work. Meanwhile search works: documents the scan has not reached yet are found by words. The "State" page shows the progress: "Поиск по смыслу: <document>, n из m документов", and the "Поиск по смыслу" tile how many documents are done. Stopping Kodex interrupts the work; the next scan goes on. After that a scan only takes new and changed files.

The passages and their vectors take room in the database: about 1 GB for 88 thousand pages (on top of about 0.6 GB for the pages' text).

Kodex takes up to about 0.7 GB of memory while it computes passages, and keeps about 0.5 GB after (measured in the image: 0.6 GB at the peak, 0.5 GB at rest; without search by meaning about 0.1–0.2 GB).

## Validity from Kodex VITRUVIUS

Kodex can take the validity of norms from another instance, Kodex VITRUVIUS, where our administrators mark them. At start and then once a day it asks for the list of replaced and withdrawn documents and sets the status of its own documents with the same designation (exactly, the year included). A document without a designation is not matched. Above the text of such a document the date reads "по данным Kodex VITRUVIUS".

Your own status wins: once an administrator here sets one, even "in force", the sync never touches that document again. When Kodex VITRUVIUS drops a document from its list, a status that came from there goes back to "in force". The page «Состояние» shows when the sync ran and how many documents have their status from there; when it failed, it shows why, and no status was changed.

The source is `KODEX_VALIDITY_SOURCE` in `.env` (the variable `Kodex__ValiditySource`), its base address without `/api`. Empty: no sync, and Kodex connects nowhere. Only a GET goes out, without sign-in and without any data of the organization: no documents, names or marks. Your own statuses are not given to anyone: `/api/validity`, where an instance gives its designations and statuses without sign-in, is switched on only at Kodex VITRUVIUS (`KODEX_VALIDITY_PUBLISH=true`); everywhere else it answers 404.

## Fragments and cloud models

The Kaska Studio agent reads pages of the norms from Kodex and may send them to a cloud AI model, that is any model not running on the engineer's computer. An administrator allows it: "Админка → Настройки" (Administration → Settings), the switch "Разрешить отправлять фрагменты документов облачным моделям ИИ" (allow sending fragments of documents to cloud AI models). It is off by default. Switch it on if the documents' licenses allow it.

While it is off, Kaska Studio tells a cloud model the document and the page, but not the text. Models running on the engineer's computer always get the text. Whole documents are never sent.

Kodex itself blocks nothing: the web and the API serve the text as before. The switch is the organization's statement, and Kaska Studio carries it out.

## Signing in with VITRUVIUS

By default staff sign in with access keys. For them to sign in with their VITRUVIUS account, tell us the address people open Kodex at and add what we send you to `.env`:

```sh
KODEX_IDENTITY_AUTHORITY=https://vitruvius-sign-in-server-address
KODEX_IDENTITY_CLIENT_ID=name-of-your-kodex
KODEX_PUBLIC_URL=https://address-of-your-kodex
```

and restart: `sudo docker compose up -d`. This is the only outgoing connection Kodex makes; without this line Kodex connects nowhere.

An `http://` address is fit only for a sign-in server in your local network: the signing keys then travel unencrypted, and Kodex writes a warning to the log at start.

A new person waits after their first sign-in until an administrator admits them. The list shows their e-mail address. VITRUVIUS does not check these addresses: before admitting someone, make sure they really are your colleague. The settings can let in everyone who has an account. To add an administrator who signs in with VITRUVIUS (`<sub>` is the id of their account):

```sh
sudo docker compose run --rm kodex admin add --account <sub> "Ivan Petrov"
```

The same command brings back an administrator removed by mistake, and says so (`restored`).

## Updating

```sh
cd /opt/kodex
sudo docker compose pull && sudo docker compose up -d
```

The database is updated by itself (the `migrate` step) before the new version starts.

If `compose.yaml` was downloaded before search by meaning came (December 2026), its database is `image: postgres:17`. Change it to `pgvector/pgvector:pg17`: the same PostgreSQL 17 with the vector extension; the data stay as they are, nothing to move. Without the change the `migrate` step stops with `extension "vector" is not available`, and the new version does not start.

```sh
cd /opt/kodex
sudo sed -i 's|image: postgres:17|image: pgvector/pgvector:pg17|' compose.yaml
sudo docker compose pull && sudo docker compose up -d
```

## Backup

Only the database needs copying: it holds the staff, keys, notes, norm packs and settings. The documents stay in the organization's folder; back them up as usual.

```sh
cd /opt/kodex
sudo docker compose exec -T db pg_dump -U kodex -Fc kodex > kodex-$(date +%F).dump
```

Restoring from a copy:

```sh
sudo docker compose exec -T db pg_restore -U kodex -d kodex --clean --if-exists < kodex-2026-12-04.dump
sudo docker compose restart kodex
```

## Access from outside the network

Kodex answers over HTTP on port 8080. If it is reached from outside the local network, put it behind your organization's HTTPS proxy: access keys travel in every request.

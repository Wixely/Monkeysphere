# Monkeysphere

Monkeysphere is an open-source, private, self-hosted relationship-memory application for records about people, pets, places, interests, and administrator-defined entity types. It is a work in progress. Alpha releases are published; interfaces and data shapes are not yet stable.

## Screenshots

All screenshots use a fictional demonstration dataset.

![Monkeysphere Dashboard showing upcoming dates and people](docs/images/dashboard.png)

The Dashboard keeps upcoming recurring dates and selected record categories together.

![Monkeysphere relationship graph connecting people, pets, places, a vehicle, an event, and a game](docs/images/relationship-graph.png)

The relationship graph can show the whole selected sphere or focus on chosen records and their connections.

![Monkeysphere map showing fictional locations around central London](docs/images/map.png)

The map plots known coordinates, clusters nearby records, and visualizes approximate areas. External basemap tiles are off by default and require an explicit administrator choice in Settings.

## Current vertical slice

The current slice provides one administrator account, independently selectable data domains, configurable record types and reusable typed fields, previewed field and record-type schema evolution, record editing, searchable alternate names, universal tags, rich multi-image records, structured locations, directional and symmetric relationships, reusable saved record, gallery and graph views, merging of duplicate records, a configurable Dashboard, an exact-date calendar with an upcoming-date list, private in-app reminders, manual iCalendar export, previewed vCard contact import and scoped export, bounded search/filtering, SQLite/Dapper persistence, checksummed DnaX migrations, and disabled-by-default read-only HTTP API and scoped MCP surfaces. The renameable Default domain preserves existing data, while additional domains have isolated databases, media, setup, structures, records, and projections. Every record has one primary display name and can have multiple aliases, nicknames, short names, former names, and images. New domains open a four-level setup wizard with concrete examples, customizable preset selection, and a persistent blank-slate option. The catalogue currently ships 15 editable, versioned record-type presets with canonical field keys and applicable packaged relationships. Saved record views package one record type, selected columns, up to ten filters, optional grouping, and display-name or field sorting, and are drawn either as a grid or as a gallery; a gallery gives each record a panel led by a collage of its own images, captions it with the same selected fields, and draws the record's relationships as pictures. Saved graph views retain their display mode, selected records, and enabled record types. The Dashboard can show multiple ordered record categories and recurring upcoming dates, defaulting to People and birthdays when those presets are installed. The calendar can be filtered by record type and date field; it places exact-date values and non-approximate day-precision temporal values, while deliberately withholding coarser or approximate values from exact day cells. Authenticated users can schedule several local lead times, dismiss reminders, and download the selected month as a standards-compatible `.ics` file; Monkeysphere does not send reminder details to an outside service. The import/export page accepts bounded UTF-8 vCard 3.0 and 4.0 files for the Person preset, previews standard mappings and possible duplicates against both saved records and earlier contacts in the same domain and file, applies explicit create/skip/merge/replace choices in one transaction, semantically preserves unsupported properties and Apple labels, and exports only deliberately selected contacts as vCard 4.0. Recognized fields include text, multiline text, number, exact date, choice, tags, precision-aware temporal values, phone numbers, web links, and locations; unknown type identifiers retain a lossless text fallback.

## Requirements

- .NET SDK 10.0.300 or a compatible later 10.0 feature band.
- Windows PowerShell 5.1 for repository scripts.
- No credential setup is required for local testing. Configure a non-default administrator password before exposing a deployment outside a trusted local environment.

No Node.js or Python toolchain is used.

## Build and test

```powershell
.\eng\Build.ps1
```

### Test in VS Code

Open the repository root in VS Code, install the recommended C# Dev Kit extension if prompted, and press `F5`. Select **Monkeysphere Web** if VS Code asks for a configuration. The browser opens at `http://localhost:5080`; sign in with username `admin` and password `admin`.

VS Code stores this test deployment beneath the ignored `.local/vscode-data` directory so records survive debugging restarts without entering source control. Use **Terminal → Run Task → verify** to run the locked restore, Release build, and complete test suite.

A signed-in session lasts seven days of inactivity and thirty days in total by default. Shorten either with `MONKEYSPHERE_SESSION_IDLE_TIMEOUT_MINUTES` and `MONKEYSPHERE_SESSION_ABSOLUTE_LIFETIME_HOURS` (or the matching `Monkeysphere:Session:*` configuration keys) before exposing a deployment beyond a trusted network.

Without credential configuration, Monkeysphere uses  / . Override the username with `MONKEYSPHERE_ADMIN_USERNAME` and the password with either `MONKEYSPHERE_ADMIN_PASSWORD` or `MONKEYSPHERE_ADMIN_PASSWORD_FILE`. Docker Compose exposes the username and password as interpolated configuration values with the same defaults, so shell variables, a Compose `.env` file, or an override file can replace them.

Then run:

```powershell
.\eng\Run.ps1
```

The default development address is `http://localhost:5080`. Production deployments serve HTTP and must use a correctly configured trusted HTTPS reverse proxy when transport confidentiality is required.

Set `MONKEYSPHERE_TRUSTED_PROXIES` to the comma-separated IP addresses of trusted proxies.
Forwarded client address, scheme and hostname are accepted only from those proxies, so login
redirects retain the public HTTPS hostname. Recheck the addresses after proxy network changes.

## Optional remote access

HTTP API and MCP support are compiled in but unavailable by default. A deployment must explicitly enable the DnaX master gate and the desired surface, provide a stable deployment identifier, configure the trusted HTTPS/proxy boundary, and restart. The administrator can then create a one-time credential, rotate the randomized endpoint, and activate that surface from the Remote access page. API and MCP use separate credentials; anonymous MCP is not supported.

The first remote scope is `records.read`. It permits bounded domain and record-type listing, record search, and individual record retrieval only. HTTP requests default to the Default domain and select another with its ID in `X-Monkeysphere-Domain`; MCP record tools accept the same ID as an optional `domainId`. Invalid explicit selectors fail closed. See [security](docs/security.md) for excluded operations and the trust boundary.

MCP also exposes `get_instance_info` and `get_capabilities` for version, tool permissions, domain support, and effective transport limits. They accept the implemented read/write grants or the narrower `instance.read` scope; `instance.read` does not authorize record or domain queries. Remote access settings let the administrator select supported permissions when rotating a credential, preserving its existing grants by default. Paged domain/type/field/relationship discovery and field-type input schemas let clients inspect complete structures. Type reads include field configuration and choice options; record values retain the display text and add raw scalar and structured temporal data. An explicitly selected `records.write` grant permits validation, creation and revision-checked patching, with durable retry receipts. Clients can also preview and atomically apply batches of up to 100 creates/patches. Existing credentials do not gain writes automatically. A separate `records.delete` grant permits revision-checked deletion, with impact previews for dependent data and durable media cleanup. Relationship creation/removal uses an explicit `relationships.write` grant; record/relationship-type creation, field creation/attachment, preset installation and onboarding use `structure.write`. These commands check revisions and return durable retry receipts. Domain creation and rename use a separate `domains.manage` grant and durable registry receipts. Interrupted creation resumes the reserved identity on retry or startup. The read-only `query_records` tool combines typed filters and field/name sorting with strict paging bounds. A separate `contacts.import` grant permits bounded contact-file upload, validation, durable preview inspection and transactional application with paged retry outcomes. A further `contacts.export` grant permits reading explicitly selected Person records back out as one bounded vCard 4.0 document; importing and exporting are deliberately separate authorities and neither implies the other. Separate `media.write` and `media.read` grants transfer record images: an upload declares whether it is a contact file or an image, and bytes staged for one purpose can never be consumed as the other. Reading an original returns the retained bytes, which can still carry camera metadata the display copies remove, so it is gated apart from writing. Merging two records demands both `records.write` and `records.delete`: without deleting, a credential permitted only to edit could destroy any record by merging it away, and without writing, one permitted only to delete could write another record's data onto a record it may not touch. Running a saved view of the Gallery kind returns each record's image identifiers and its connected records, never image bytes, which stay behind the media grant. A separate `backstage` grant lets a credential observe records held back by backstage policy through the tools it already holds, and hidden domains through the same domain selection; unlike the browser activation it does not expire, so it applies on every call until the grant is removed, and it observes nothing while backstage is disabled for the deployment. Broader management remains planned. See the [current MCP contract](docs/mcp-contract.md) and [management implementation plan](docs/mcp-management-plan.md).

## Data

`MONKEYSPHERE_DATA_ROOT` selects the mutable data root and defaults to `data` beneath the content root. The domain catalogue, each domain's application data, and DnaX remote-access state use separate SQLite files and migration ledgers. The original `monkeysphere.db` remains the Default domain for backwards compatibility; additional domains use opaque directories beneath `domains/`.

The authenticated Backups page creates a deployment-wide, versioned `.monkeysphere-backup` package from SQLite online snapshots of the domain registry, every domain database, and remote-access state plus every database-referenced original image. A JSON manifest records the domain catalogue, backup identity, application schema version, byte lengths, entry kinds, and SHA-256 checksums; the completed package is reopened and validated before it is offered for download. Deployment configuration, data-protection keys, administrator credentials, temporary files, and regenerable image derivatives are deliberately excluded.

Restore is deliberately offline. Stop Monkeysphere, then run the same executable with `--restore-backup <package-path>` and the normal `MONKEYSPHERE_DATA_ROOT` setting. The process acquires the data-root instance lock, stages and revalidates the archive, checks every SQLite database, verifies each DnaX application ledger, domain registry, and original-media reference, replaces the complete domain data set and remote-access state, and retains the previous live data beneath `backups/rollback-*`. Display derivatives are regenerated from originals on first access after restore. Start Monkeysphere normally only after the restore command succeeds.

Scheduled backups default to `Off`. Configure `Monkeysphere__Backups__Frequency` as `Daily`, `Weekly`, or `Monthly`, with `Time`, `TimeZone`, `DayOfWeek`, `DayOfMonth`, and `RetentionCount` in the same configuration section. Docker Compose exposes matching `MONKEYSPHERE_BACKUP_*` variables and defaults to 02:00 UTC, Sunday/day 1, and 12 retained packages. Retention cleanup runs only after a new package has been completely created and verified.

Temporal values preserve century, decade, year, month, day, minute, or second precision plus optional approximation metadata. Before/after filters accept `19c`, `1980s`, `YYYY`, `YYYY-MM`, `YYYY-MM-DD`, `YYYY-MM-DDTHH:mm`, or `YYYY-MM-DDTHH:mm:ss`.

A date field declares whether its values come round again. A birthday repeats every year, a leap-year anniversary every four, and a release date not at all; the interval is a whole number of years up to 100. Recurrence belongs to the field rather than to a view, so the calendar, the Dashboard, and the upcoming-date list agree about what repeats. A date on 29 February states which way it rolls in a year that has no 29 February — back to 28 February or forward to 1 March — because neither answer is more correct than the other.

Every record carries tags unless an administrator removes them from its record type. They are freeform labels that cut across record types, separate from the `tags` field type, which still means one specific thing per field. Tags are searchable alongside names, aliases, and field values, and they are readable and writable over MCP under the existing record grants. Removing tags from a record type is not destructive: the values are retained and hidden, and re-enabling restores them.

Tags are shared across the whole deployment: the same label means the same tag in every domain, so typing one already used elsewhere joins that tag instead of creating a second with the same name. Each has a colour and an icon, editable under Structures / Tags along with which domains offer it. Suggestions are deliberately limited to the current domain, so the editor cannot be used to see what another domain holds. Renaming a tag reaches every domain that uses it, and because the text lives in each domain own database the change arrives there shortly after the rename rather than in the same instant.

Aliases are ordered, case-insensitively unique within a record, and cannot duplicate its primary display name. Record search matches aliases as well as primary names and field values.

Each record can hold up to 50 JPEG, PNG, or WebP images. Uploads are limited to 10 MB and 24 megapixels each. Images support captions, cover selection, manual ordering, and non-destructive quarter-turn rotation and pixel crop settings. Validated originals use opaque names beneath the private data root; ordinary display uses metadata-stripped WebP previews and thumbnails, while an explicit authenticated action can download the retained original.

Location fields accept descriptive context, an optional WGS84 latitude/longitude pair rounded to seven decimal places, optional coordinate accuracy in metres, and an optional approximation radius in kilometres. Descriptions and approximation radii work without coordinates, so uncertain locations do not masquerade as exact points. When coordinates are known, the editor offers a click-to-place OpenLayers pin on a local graticule; it deliberately makes no tile-provider or geocoding request. Search and text filters match location context; remote record retrieval returns both formatted and structured location data.

Preset-derived record types and fields retain their preset key and version while remaining locally editable. Home, Workplace, Favourite Place, and Event are catalogue version 2 presets using the structured location field. Already-installed version 1 schemas are not silently changed; preset upgrades remain an explicit future workflow.

The authenticated map plots coordinate-bearing records through bounded, paged spatial queries. Record-type and multi-select location-layer filters narrow the view, close pins cluster together, declared approximation radii appear as areas, and selecting a pin or cluster reveals linked record summaries. Both coordinate editing and multi-record visualization use the vendored OpenLayers client. The multi-record map starts with a private local graticule; an administrator may explicitly enable attributed OpenStreetMap tiles in Settings after acknowledging that tile requests disclose their IP address, browser metadata, site origin, and viewed area. Record names are never included in tile requests. No geocoding service is used.

The authenticated relationship graph uses a locally vendored Cytoscape.js build. With no record filter it shows all records in the enabled types. Name and alias search offers matching records and supports comma-separated selection; the display mode can show everything, the selected records with their immediate connections, or only the selected records. Per-type checkboxes are saved in browser-local storage, and the complete filter and canvas layout can be saved as a graph view. Existing coordinates remain anchored when a saved view gains newly matching records; new nodes are placed deterministically around their neighbours with minimum spacing, and nodes dropped too close together move to the nearest clear position. Shift-dragging an empty area selects several records, Ctrl-click adds or removes individual records from that selection, and dragging any selected record moves the group without changing its internal arrangement. Records with images use their authenticated cover thumbnail inside the graph node, with the standard amber circle as a fallback; an optional record-type symbol remains attached above the node while it moves. Right-click, long-press, the Context Menu key, or `Shift+F10` opens a direct record action. Each response is capped at 500 nodes and 2,000 edges; the page clearly reports truncation and asks for narrower filters rather than silently attempting an unbounded render.

The amber interface includes light and dark themes. The header control applies the selected theme immediately, saves it in browser-local storage, and restores it before the application stylesheet renders on later visits.

Field-definition merges require an explicit preview and exact type/configuration compatibility. If a record contains both fields, the administrator must choose to stop, keep the target value, or keep the source value. A merge moves record-type attachments and saved-view references before retiring the source. Field conversion creates a new local definition and first validates every stored value; any unsafe or lossy value blocks the entire transaction. Structured tags and locations are never flattened implicitly, and temporal approximation or precision metadata is not discarded. A revision fingerprint makes stale previews fail closed if another browser tab changes affected definitions, values, attachments, or views before confirmation.

Two records that turn out to be the same thing can be merged, across record types as well as within one. A
preview names the record that will be deleted and counts what moves. A field both records hold a value for is the only
decision: the surviving record's value is kept by default, and the administrator may take the other or keep both. Nothing
the merged-away record held is lost — values a choice discarded, and fields the surviving record's type has no place for,
are written to its retained source material and read beside an imported card's original lines. Aliases, tags, images and
relationships move across; a link between the two records, a link duplicating one the survivor already has, and a
reminder about a value that is not kept are dropped, and the preview says so first. A revision fingerprint covering both
records and everything hanging off them makes a stale preview fail closed. The merge is not reversible. DnaX migration 40
widens the retained-source kind to carry it.

Record types can be retired without deleting their records or saved views. Existing records on a retired type remain editable, while new records and field attachments are blocked. A previewed type merge moves records and saved views to an active target, keeps the target identity and preset provenance, appends source-only fields as optional, and relaxes required rules where necessary so existing records remain valid. The source type remains as retired history. DnaX migration 9 adds the record-type lifecycle state.

## Deployment

- Interactive Windows: use `eng/Run.ps1` or `dotnet run`.
- Windows Service: the host detects service execution; an explicit, self-cleaning lifecycle verifier is available, but live verification remains required before support is claimed.
- Linux/systemd: a unit template and interactive/static verification scripts are included; live lifecycle verification remains required.
- Docker: use `docker compose up --build`. It defaults to `admin` / `admin`; set `MONKEYSPHERE_ADMIN_USERNAME` and `MONKEYSPHERE_ADMIN_PASSWORD` in the Docker deployment environment to override them.
- Published alpha images are available from GitHub Container Registry for Linux x64: `docker pull ghcr.io/wixely/monkeysphere:alpha`. Use an immutable version tag such as `0.3.0-alpha.1` for repeatable deployments. Do not start a new deployment from the `0.1.0-alpha.1` or `0.1.0-alpha.2` ZIP downloads: their migration ledgers cannot be upgraded by any later version, and their release notes explain why.
- Contact imports can keep more of what the file carries. Categories, address, organisation, job title, family and given name, social handles and the Facebook ID that HTC phones bury inside a note are each offered during the import with a count of how many contacts they affect; tick one and Monkeysphere creates the field and fills it. A note containing an HTCData block is imported without it either way, so your notes stop filling up with markup. The same fields can be created and filled afterwards from the source data already retained, without the original file and without overwriting anything you have typed.
- Photos in a contact file are stored as record images. A photo held inside the card needs no network. A card that only links to a photo (as Google exports do) is never fetched until **you have read the addresses yourself**. The import lists every address it would contact, in full, grouped by host and labelled with the contact it belongs to, and you approve hosts individually after reading them. Monkeysphere then contacts only the addresses you approved, and tells you plainly that doing so reveals your IP address, the time, and that you hold those contacts. It is the only outbound request the application ever makes.
- One unusable contact does not cost you the rest of a bulk import. A vCard the parser cannot read — no formatted name, an unsupported version, a mangled property line — is listed with its position in the file, whatever identified it, and why, and every other contact imports normally. A file whose structure is broken outright, such as a missing END marker, is still refused whole, because there is no safe way to tell where one contact ends and the next begins.
- Imported contacts keep their raw source data, and you can look at it. Every record imported from a vCard gains an **Imported source data** panel showing where it came from and every line the file contained, including custom properties and embedded payloads that no field maps to. Lines marked *not used* exist only there. Large embedded values show a preview and a download for the whole thing. The same material is readable over MCP with `get_record_source` and `read_record_source_value`.
- Backstage is disabled by default. Set `MONKEYSPHERE_BACKSTAGE_AVAILABLE=true` in Docker (or `Monkeysphere__Backstage__Available=true` in .NET configuration) to expose **Settings → Backstage**, where an account can enter a 24-hour mode that reveals records marked hidden and adds the option to hide or unhide a record. Outside that mode a hidden record appears nowhere at all: not in search, the graph, the map, the calendar, reminders, contact export, or any relationship on a record that links to it. Turning the setting back off leaves already-hidden records hidden and unreachable by everyone, including remote credentials; the app warns at startup with the count and how to reach them again. Backstage also conceals whole domains: a domain can be marked hidden, and it then leaves the domain switcher and every listing and refuses selection with the same answer an unknown domain gives, so selecting one cannot be used to find it. The Default domain can never be hidden, because it is what an unusable selection falls back to. Hidden domains are still migrated, swept, and included in backups, since a backup that silently omitted a domain would be the worse failure. Backstage conceals records and domains from ordinary use of the app; it is not encryption and not protection from whoever administers the host, the volume, or the backups.
- Destructive debug controls are disabled by default. For a disposable test deployment only, set `MONKEYSPHERE_DEBUG_ALLOW_DATABASE_RESET=true` in Docker (or `Monkeysphere__Debug__AllowDatabaseReset=true` in .NET configuration) to expose **Settings → Debug**. The repository VS Code launch profiles enable it for local testing.

See the [roadmap](docs/roadmap.md), [architecture](docs/architecture.md), [security](docs/security.md), the [initial-release threat model](docs/threat-model.md), [universal tags](docs/universal-tags.md), [record mobility and hidden domains](docs/record-mobility.md), [accessibility](docs/accessibility.md), [performance and load boundaries](docs/performance-boundaries.md), [dependencies](docs/dependencies.md), [verification status](docs/verification.md), the [release process](docs/releasing.md), the [comparison with Monica](comparisons/monica.md), and [third-party notices](THIRD-PARTY-NOTICES.md).

The reproducible package, service, systemd, and Docker checks are documented in [deployment verification](docs/deployment-verification.md).

## License

MIT. See [LICENSE](LICENSE).

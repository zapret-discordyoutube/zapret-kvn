# Error reports and automatic journals (Windows and Android) — contract v2 (draft)

Owner order 2026-12-21 18:31–18:38 MSK: «такие же логи, как в Zapret GUI … чтобы быстрее и проще находить ошибки и отправлять их на наш сервер»; card 18:37:
server = the OWN KVN intake (the one that already takes `/v1/reports` and `/v1/diagnostics`), automatic sending «как в Zapret GUI»; 18:38: «нужно естественно более полные
логи отправлять, чтобы можно было отследить и улучшить дальше всё что есть». Model: Zapret GUI report intake (`private_zapretgui/another/report_intake/DESIGN.md`).

This changes contract v1 (`next/docs/design/diagnostics-upload.md`) in two places and adds one endpoint.

## 1. Automatic uploads carry the journal (change to `/v1/diagnostics`)

- Triggers: `memory`, `frozen`, `failures`, `crash` (as now) plus `engine` (a core process ended by itself while connected: exit code in `trigger_detail`)
  and `cpu` (one thread of the app above 80 % of a core for 5 minutes: thread priority and the page in `trigger_detail`; 2026-12-21 the owner's PC had a thread at 100 % for 32 min that nobody could explain afterwards).
- `log` is no longer empty: the journal of THIS run up to the trigger (Windows `logs/app.log` [+ `app.1.log` if the run started there]; Android the runtime-log segments of the run),
  **compacted** on the client: a line repeated with only numbers changed becomes one line with `×N` (first and last time kept), then gzip; at most **2 MB compressed** an upload
  in parts of 256 KB (same `upload_id`), the oldest lines dropped first when over. Domains and addresses stay (owner decision); secrets are masked on the client exactly as for the button
  (keys, passwords, tokens, subscription URLs, proxy logins, the Windows user name in paths).
- The server drops the `automatic_carries_raw` refusal for these triggers.
- Limits: one automatic upload per trigger per install per **6 h** (was 24 h), at most 8 automatic uploads per install per day.

## 2. New: error signatures (app_error schema 2 inside `POST /v1/reports`)

Agreed with the intake 2026-12-21 18:40–18:53 (c_m0ioo1n8ee): no new endpoint; the records go in the usual `/v1/reports` batch as `kind: "app_error"`, `schema: 2`, the error's own kind in `error_kind`, the rest of the envelope as schema 1 (`report_id`, `occurred_at` = last, `sent_via`, `count`, `network_token`, `app`, `install_id`); new fields `sig`, `error_kind`, `source`, `level`, `type`, `where`, `text`, `first`, `sample`; no `step`/`code`. LIVE on the server since 2026-12-22 09:56 MSK (vpnbot e1debf1227), compressed batches included; automatic journals (part 1) since 2026-12-21 19:25. Both apps send by default from the first release after 2026-12-22 (Windows 1.0.3, Android 0.7.1).

**Size of a request**: the body goes with `Content-Encoding: gzip` and stays under 8 KB COMPRESSED (`IngestHosts`), at most 40 signatures: the Russian filter freezes a connection to a foreign network after about 16 KB. Proof on the live intake 2026-12-22 10:25 MSK: 18 signatures of the real Windows journal in 2 939 B and 37 of the phone's in 3 654 B, both 202 with nothing refused.
 Admin: `python -m status_admin.client_reports_command --app-errors` with `--platform/--version/--days/--new-since/--sig/--install`.

The draft below was the first proposal (a separate `/v1/errors`); its fields are the ones used.

Every install sends, without any button, what went wrong in the app, grouped so that the server can count «how many installs hit the same error».

Batch (gzip JSON, at most 64 KB compressed, short connection, same hosts and route as `/v1/reports`):

```json
{"schema": 1, "install_id": "<32 hex>", "app": {"platform": "windows", "version": "1.0.1", "channel": "stable", "os": "10.0.19045"},
 "sent": "2026-12-21T15:40:00Z",
 "errors": [
   {"sig": "<16 hex>", "kind": "exception", "type": "System.IO.IOException", "where": ["Kvn.Services.Updates.PackFetcher.FetchRangeAsync", "…"],
    "text": "архив файлов оборвался", "count": 3, "first": "…Z", "last": "…Z", "sample": "2026-12-21 17:26:15.886 WARN update …"},
   {"sig": "<16 hex>", "kind": "log", "source": "update", "level": "WARN", "text": "update: через VPN failed: сервер не ответил за # с", "count": 7, "first": "…", "last": "…", "sample": "…"}
 ]}
```

- **Kinds**: `exception` (unhandled and caught-and-logged exceptions: type, our frames only (`Kvn.*` / `io.github.zapretkvn.*`), first line of the message), `log` (every journal line
  of level WARN or ERROR), `core` (a core process exit code / Go panic first line), `stall` (window frozen ≥ 2 s: where, module names only), `cpu` (busy thread, as above).
- **Signature** (client): `sig = first 16 hex of SHA-256(kind | source | type | normalized text | top 3 frames)`; normalized text = the message with numbers → `#`, quoted names
  «…» → «…», IP addresses → `<ip>`, host names → `<host>`, hex runs ≥ 8 → `<hex>`, GUIDs → `<id>`. The `sample` is the first real line of that group in the window, masked of secrets but
  with its addresses and names (owner decision), at most 1 KB.
- **Rollup**: per signature per 15-minute window on the client (`count`, `first`, `last`), at most 200 signatures a window (the rest counted in one `overflow` entry).
- **When**: every 15 minutes (±2 min jitter) while something new is there, at start (what is left from the last run) and at exit. Queue on disk, JSONL, 2 MB / 7 days cap, oldest out.
- **Replies**: `202` drop from the queue; `400`/`413` split the batch in halves until the bad record stands alone, then drop it; `429` honours `Retry-After`; no answer → next host.

## Server (report intake, zone c_m0ioo1n8ee)

- `/v1/errors`: schema check, caps, `install_id` kept as now; table `errors(day, platform, version, sig, kind, source, type, text, where, installs, count, sample_last)`
  with exact distinct installs per (day, sig); raw batches 7 days; aggregates kept.
- `/v1/diagnostics`: accept `log` for automatic triggers, new triggers `engine`, `cpu`, limits as above.
- Admin, readable by the KVN chat (`c_cdxsq7bmrc`) without printing secrets: top errors (by installs, for a platform/version, new since a version), one signature with its samples
  and versions, an install by its code with its uploads and journals. A CLI like Zapret GUI's `zr-report` (run through the panel's exec on the intake host) is enough.

## Client stages

1. Windows: collector (journal sink → rollup), queue, sender to `/v1/errors`; compactor; automatic triggers send the journal; new triggers `engine`, `cpu`. Real-data tests:
   the compactor and the signature on the owner's real `app.log` (2026-12-21), the queue round-trip of every field.
2. Android: the same on the runtime log (`RuntimeLog` levels W/E), the crash handler, the core exit.
3. Release both after the server answers 202 for each endpoint (switch stays off until then, as in v1).

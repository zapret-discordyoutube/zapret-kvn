# Diagnostics upload (Windows and Android) — contract v1

Owner order 2026-12-07 17:41–17:42 MSK: one button sends the app's diagnostics to the server (no zip for the user), automatic sending when the app itself sees trouble, and an
identifier per installation shown everywhere (errors, next to the button), so a user's photo leads straight to that install's logs. Agreed with vpnbot main (c_vvhyx9swv5) at
17:55 MSK; the server half lives in the report intake (owner c_m0ioo1n8ee), same process as `/v1/reports`.

## Identity and the short code

- `install_id`: the existing `client-reports/install-id` of each app (32 lowercase hex, 128 random bits, already sent with every `/v1/reports` batch and `GET /v1/network`). No new id;
  no account id is ever sent (the server knows «for whom» from its own data).
- Short code shown to the person: `KVN-` + the first 12 hex of `install_id`, uppercased, in groups of 4: `install_id = 3f9ac21b7e04…` → `KVN-3F9A-C21B-7E04`. The full value is
  copyable next to it. The admin lookup accepts the code with or without dashes, any case.
- Shown: Settings › Diagnostics (with «Скопировать»), every failure notice, next to «Отправить диагностику», and in the toast after a send.

## Transport

`POST https://<intake host>/v1/diagnostics`, the same host family and route as `/v1/reports` (`reports.zapret.moe` + the learned pool; direct first, then through the tunnel).

- Headers: `Content-Type: application/json`, `Content-Encoding: gzip`.
- Body: `gzip(UTF-8 JSON of one part object)`. At most **256 KB compressed** per request; at most **4 MB decompressed** per `upload_id` in total (server: 413 above).
- One request = one part. Parts of one upload share `upload_id`, are numbered from 1, and are sent in order, one at a time (the next only after the 202 of the previous).
  A repeated `(upload_id, part)` is idempotent: the server answers 202 again and keeps the first copy.

## Part object (schema 1)

| field | type | rule |
|---|---|---|
| `schema` | int | `1` |
| `install_id` | string | `^[0-9a-f]{32}$` |
| `upload_id` | string | `^[0-9a-f]{32}$`, new random value per button press or automatic trigger |
| `part` | int | `>= 1` |
| `parts` | int | the total when known (`>= part`); `0` while the upload is open (live tail) |
| `final` | bool | `true` on the last part of the upload (always true when `parts == part`) |
| `trigger` | string | `button`, `live`, `memory`, `frozen`, `failures`, `crash` |
| `app` | object | `{"platform": "windows" \| "android", "version": "0.9.30", "channel": "stable" \| "dev"}` |
| `created` | string | ISO 8601 UTC time the part was made |
| `summary` | object | only in part 1 (later parts omit it); at most 64 KB as JSON; see below |
| `log` | string | UTF-8 text, lines separated by `\n`; may be empty |

### Button upload (`trigger: "button"`, then `"live"`)

1. Parts `1..M` (`parts = M`): part 1 carries the `summary` and the start of the journal tail; the rest carry the remaining tail (Windows: `logs/app.log` + `app.1.log`, newest last;
   Android: the newest runtime-log segments), capped by the 4 MB budget, oldest lines dropped first.
2. Live tail: for 10 minutes after the press, every 30 s, the new journal lines go out as parts `M+1, M+2, …` of the **same** `upload_id` with `trigger: "live"` and `parts: 0`;
   the last one has `final: true`. Nothing is sent for a 30 s window with no new lines (but the final part is always sent, possibly with an empty `log`).
3. The log of a button upload may contain domains and IP addresses: the person presses the button on purpose and the screen says what is sent (engineering rule 6).
   Secrets are masked on the client (keys, passwords, tokens, subscription URLs), server addresses of the person's own servers are replaced by node refs (`<node_ref …>`).

### Automatic upload (`memory`, `frozen`, `failures`, `crash`)

- **`log` is always empty.** Everything goes into `summary` as structured fields; no free text from the journal.
- The server refuses (400 `automatic_carries_raw`) an automatic part whose `log` is not empty, or whose `summary` contains, in any string value, an IPv4 address
  (`(?<![\d.])(25[0-5]|2[0-4]\d|1?\d?\d)(\.(25[0-5]|2[0-4]\d|1?\d?\d)){3}(?![\d.])`), an IPv6 address (v2: `(?i)(?<![0-9a-f:.])(?=[0-9a-f:]*(?:::|[a-f]|(?:[0-9a-f]*:){3}))(?:[0-9a-f]{0,4}:){2,7}[0-9a-f]{0,4}(?![0-9a-f:.])`; compressed forms
  such as `2001:db8::1` match, clock times such as `14:13:09` do not), or a URL (`[a-z][a-z0-9+.-]*://`). Versions are fields (`app.version`), never inside scanned strings, so a version never trips the IPv4 rule.
- One automatic upload per trigger per install per 24 h (client and server).

### `summary` keys

All optional; unknown keys are kept as they are.

- `state`: connection state, mode (`proxy`/`tun`), the protocol/core of the current line, the server as a node ref, uptime seconds.
- `memory`: `{"private_mb", "working_set_mb", "managed_heap_mb", "loh_mb", "gc": [g0,g1,g2], "threads", "handles", "history": [{"t": iso, "private_mb": n}, … last 60 minutes]}`.
- `stalls`: the last window stalls `[{"t": iso, "ms": n, "where": "win32u ← USER32 ← Microsoft.UI.Windowing.Core …"}]` (module names only).
- `failures`: the last connection failures `[{"t": iso, "code": "LOCAL_…", "stage": "…", "core": "naive"}]`.
- `crash`: `{"code", "frames": ["Kvn.Services.X.Method", …]}` (Kvn frames only, as in app errors).
- `settings`: the settings without secrets (booleans, numbers, modes).
- `trigger_detail`: why an automatic trigger fired (`{"private_mb": 2150, "threshold_mb": 1500}`, `{"stall_ms": 9000}`, `{"failures": 5, "minutes": 10}`).

## Replies

- `202 {"code": "KVN-3F9A-C21B-7E04", "upload_id": "…"}`: accepted; the client shows «Диагностика отправлена · KVN-…».
- `400` (bad part, `automatic_carries_raw`) and `413` (too big): dropped, not retried.
- `429` with `Retry-After`: the client waits that long (the button's live tail is then cut short).
- Server limits: ≤5 button uploads per install per day, automatic 1 per trigger per install per 24 h, plus a per-IP limit. Retention 14 days.

## Sample (button, part 1 of 3, before gzip)

```json
{"schema":1,"install_id":"3f9ac21b7e04d5a6b7c8d9e0f1a2b3c4","upload_id":"9b1e0c6f2a7d48e3b5c4d1f0e9a8b7c6","part":1,"parts":3,"final":false,"trigger":"button",
 "app":{"platform":"windows","version":"0.9.30","channel":"stable"},"created":"2026-12-07T15:10:04Z",
 "summary":{"state":{"connection":"on","mode":"proxy","core":"naive","server":"<node_ref 7c1a>","uptime_s":2380},
            "memory":{"private_mb":319,"working_set_mb":296,"managed_heap_mb":192,"loh_mb":146,"gc":[3,0,0],"threads":55,"handles":1500},
            "stalls":[{"t":"2026-12-07T14:13:09Z","ms":674,"where":"d3d11 ← ntdll ← dcomp ← ucrtbase ← dcomp"}]},
 "log":"2026-12-07 17:38:52.514 INFO  perf     работа: сборки мусора 3/1/0 …\n2026-12-07 17:39:24.230 INFO  update   update: the server answered …\n"}
```

## Switch

Both clients ship with the upload behind a switch that stays off until the intake answers 202 (the button is hidden; automatic triggers only log locally). Release gate: a real built
client (Windows and Android) presses the button against the live endpoint, and the admin lookup (status.zapret.moe/admin) shows the upload by its code.

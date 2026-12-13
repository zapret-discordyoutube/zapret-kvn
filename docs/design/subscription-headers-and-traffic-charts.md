# Provider headers and traffic charts (2026-12-13)

## Provider headers of a subscription reply

Both apps read the de-facto standard that Happ, v2RayTun, 3x-ui and Remnawave use
(https://www.happ.su/main/dev-docs/app-management). Each value comes from a reply header
or, when the header is missing, from a `#name: value` line in the first ten lines of the
body; the header wins.

| Header | What the app does |
|---|---|
| `subscription-userinfo` | traffic used / limit and paid-until date on the subscription card |
| `announce` (`base64:` or plain, ≤ 200 chars) | the provider's notice on the card |
| `support-url`, `profile-web-page-url` | support button / web page (http(s) and `tg:` only) |
| `new-url`, `new-domain`, our older `moved-permanently-to` | **the link is replaced by itself** (https only, owner decision 2026-12-13, like Happ); the old link becomes a backup; the card says «Подписка переехала на …» for three days |
| `fallback-url` | kept as a backup link; tried in order when the link itself fails |

A backup link that answers serves that refresh only; the stored link changes only by a
move header or by the person. Backup links carry the provider's token like the link itself
and are stored next to it (Android `noBackupFilesDir/subscriptions/backup-links.json`, Windows
`StoredSubscription.FallbackUrls`), never in a log.

Before this change Windows kept a move to another host in `PendingUrl` and never showed or
applied it, so such a move was silently lost.

Code: Android `importer/SubscriptionProviderInfo.kt` (pure, tests
`SubscriptionProviderInfoTest`), store `SubscriptionSourceStore.noteProviderInfo`; Windows
`SubscriptionMetadata.Parse`, `Library.ApplySuccess` / `FetchWithFallbacks` (tests
`SubscriptionProviderHeadersTests`). The bot side (our own subscriptions) is the vpnbot
subscription module, asked on 2026-12-13.

## Traffic charts (Windows «История» and a program's details)

`Kvn.Services.TrafficCharts` turns finished sessions into: bytes per day split by route
(через VPN / напрямую / смешанный, from each program's route in the session), a weekday ×
hour map, and the busiest programs (top 8 + «Другие»). A session's bytes are spread evenly
over its own time hour by hour, so a 40-hour session lands on the days it ran; the parts
sum back to the recorded bytes exactly. A session without an end that is not the last one
was never closed (the app was killed): it ends where the next session starts — the owner's
real history has such a session, which read as «running» smeared over three days.

Controls `DayBarsChart`, `WeekHeatChart`, `ProgramBarsChart` (`app/ui-shared/Controls/TrafficCharts.cs`):
categorical slots 1-3 of the dataviz reference palette (validated all-pairs in both themes;
the light steps sit under 3:1 on white, so each chart has a legend, the peak is labelled and
the page keeps the day table), a sequential blue for the heat map (square-root scale), a
hover card on every bar, cell and row. Proof: `TrafficChartsTests` on the owner's real
history (env `KVN_TRAFFIC_HISTORY`, the file stays on the test machine), renders by
`tools/win10_charts_shots.ps1`.

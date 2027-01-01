# One row per server, the entry inside

Owner, 2027-01-01 13:05 MSK (passed on by main): «Список один но вход если что обязательно можно переключить». Same on Windows and Android.

## What the list is today (real VLESS subscription, 2027-01-01)

571 rows are 23 servers. A row is a LINE: «Serln · Tiraven», «Serln · Tiraven · 2». An ordinary server has 28 lines = 14 entries x 2 ways (VLESS gRPC; «· 2» = WebSocket). NaiveProxy has one line for an entry, Hysteria 2 too. Every line has its own `server_id` + `product` (+ `via`) in `zapret-server-ids`, its own mark in `/v1/lines`, its own `weight`.

## Rules

1. Only rows of our subscriptions (a row found in `zapret-server-ids`) are folded: key = subscription + server name of `ProviderName` (+ «через Россию»: another road, a row of its own, confirmed 13:06). Other subscriptions stay as they are. One line only = an ordinary row without an entry.
2. The entry is «Автоматически» or one picked by hand. A pick holds until the person returns to «Автоматически», also through an update of the subscription (the line is found again by `server_id` + `product` + `via`).
3. Automatic choice at a NEW connect only (`EntryChoice`, pure, the same cases on both platforms), best first:
   - not taken: `weight` 0 (full), egress_scope ru_only / by hand only, a red mark of this device (`LineMarks`), a line in back-off, «Не работает», a planned restart;
   - the entry that worked here last, while its weight is not 0 and nothing above speaks against it: changing for the sake of changing breaks sites that remember the address;
   - else by weight, then by own breaks and failed starts on that entry, then by latency measured here; equal ones at random by weight, so that people do not gather on one entry.
4. A running connection is never moved for a «better» entry (owner 2026-12-31). A dead line is replaced as today; inside «Автоматически» the other entries of the SAME server come first, then other servers.
5. The word of the row is the word of the line the program will go through (rule 3, computed for show; the connected line while connected). The entries inside carry their own.
6. Who has a line chosen keeps it: after the update the server is chosen with this entry picked by hand. Nothing reconnects.
7. Favourites, sorting, latency, speed, reports, complaints and breaks keep the exact line. A star on a folded row = the server; old stars of lines mark their server. Latency and speed of the row = those of the line it would take. A check «Пинг» of a row checks one line, of the list one line for every server: 23 requests and not 571.
8. Reports: the same `server_id`, `product`, `via` of the real line.

## The words (approved by the owner 2027-01-01 13:07: «Да, подходит»)

Row: «Serln», under it small «Вход: автоматически» or «Вход: Tiraven». Button at the row (Android: the line «Вход …» itself): «Выбрать вход».
List: title «Вход на Serln»; first «Автоматически», under it «Сейчас: Tiraven» or «Приложение выберет само»; then the entries by name with mark, latency and weight order; one entry is ONE line of the list («Tiraven»). A tap on it opens its ways: «Автоматически» (the default), «gRPC», «WebSocket»; a way picked by hand holds until the person returns «Автоматически» (owner 13:07: «Также как и входа протокол можно выбрать по нажатию внутри а так один вход»).
Under a pick by hand: «Вход держится, пока вы не вернёте «Автоматически»».
A picked entry that fails, only after a connect that did not succeed and never beside a running connection (main, 13:06): «Вход Tiraven не отвечает. Вернуть «Автоматически»?» with «Вернуть» and «Оставить».

## Proof that nothing is broken (owner 2027-01-01 13:07: «Главное потом по логам проверить что мы ничего не сломали»)

- Reports, `attempt` of the next schema: `entry_pick` and `way_pick` = `auto` / `hand` / `fallback` (another entry after the chosen one failed); `pick_before` = `line` / `server` / `none`, once, in the first attempt after the update: what was chosen before it; `pick_kept` = whether the same line is chosen now.
- Before the release on both systems, real subscription: the released version with a line chosen (also a starred one, one of «через Россию», one of a foreign subscription) → update in place → the same line is chosen, connects, and its `server_id` + `product` + `via` in the report are the same.
- The minute of each release goes to main and c_m0ioo1n8ee; he compares with the version before after 2, 12 and 24 hours.
- **The way back is fast and needs no release.** The folding is a view and a choice over the same stored lines; nothing stored is rewritten or removed. The service can switch it off for everybody: `"view":"lines"` in `/v1/lines` (absent or `"servers"` = the new list). The apps read it when the list opens and every 10 to 15 minutes, keep it on disk and then show the old list with the line that was in use chosen; a running connection is not touched. Besides, a setting «Показывать входы отдельными строками» for the person.

## Order of work

1. `EntryChoice` + folding as pure code with cases from the real subscription, both platforms.
2. Store: the pick (automatic / line ref) per server; migration of the chosen line.
3. Lists, the sheet / flyout of entries, Home, tray, search («Tiraven» finds the servers that have it), share and PC control.
4. Pictures of both themes to main for the owner before the release.

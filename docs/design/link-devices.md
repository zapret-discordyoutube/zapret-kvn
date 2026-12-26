# The subscription link follows the bot

Owner, 2026-12-21: «чтобы само KVN тоже обновляло все подписки, без участия человека», «речь ТОЛЬКО о наших подписках!».
A person who changed the link in the bot left the app with an address that answers 404 and had to paste the new one by hand.

State: on in both apps (`LinkDevices.Live` on Windows, `LinkDevices.LIVE` on Android). The doors of the service are public since 2026-12-26.
Proven against the live service with the test person of vpnbot, 2026-12-26: a made-up link is `401 link_not_current`, a made-up key is `401 unknown` (the
word is in the field `reason`), three subscriptions of one person are one device, the answer names the product and the slot of each link. Then the links were changed
on the service: the bound program took all three new ones at its next refresh and lost no server, a program without a binding said «Ссылка заменена» and kept
its servers too. The Android app was held to the same in the emulator (key store, browser transport). The runs are
`LinkDevicesLiveTests` (Windows) and `LinkDevicesLiveInstrumentedTest` (Android): `bind`, a change of the links, `follow`.

A key outlives a change of the link: a stranger's device that was bound by a leaked link takes the new one too. So after a leak the devices are unbound first
and the link is changed second; the bot says so where the link is changed. The bot tells the person about every new binding (owner 2026-12-26: in calm words,
because after the update everybody gets it once).

## The idea

The app is bound to the person once, by the link that works at that moment: a working link is the proof that the device is the person's. It
gets a key of its own and asks for the working links before every refresh. No code to type, no question to the person.

## Whose subscriptions

A link of our service only: the address has the service's shape, `https://<host>/<vless|hysteria2|naive>/v1/<public id>/<token>` or
`https://<host>/mihomo/v1/<token>/config.yaml` (what follows `#` is the name of the profile and is no part of the link), AND the last reply carried `zapret-vpn-service`. The doors are looked for on the host of the link itself, so nothing about a foreign subscription is sent
anywhere, and a foreign subscription is never replaced.

## The doors

Final contract of the service: vpnbot `docs/architecture/link-devices.md`, told 2026-12-22 11:01 MSK.

| Request | Answer |
|---|---|
| `POST /devices/v1/bind` `{"schema":1,"link":"…","platform":"windows"}` | 200 `{"schema":1,"credential":"…","device":"…"}`; 400 `request_invalid`; 401 `link_not_current`; 403 `access_lost`; 409 `device_limit` (thirty devices); 503. Body at most 1 KB |
| `GET /devices/v1/links`, `Authorization: Bearer <key>` | 200 `{"schema":1,"links":[{"product","slot","url"}]}`; 401 `unknown` or `revoked`; 403 `access_lost`; 503 |

503 brings `Retry-After`, kept per door; after a 409 the app does not ask to bind by that link for 6 hours. A Mihomo binding sees only the slot it was made by. Not sent: the install id, the KVN code, the device's model. The way: through the VPN first when it
is up, then directly, then (Windows) the bypass route. A redirect is not followed: the key is only for the host that gave it.

## The rules (one file of cases for both apps: `shared/link-devices-cases.json`)

1. The link the app has is in the answer: it stays.
2. Otherwise the link of the same product with the slot the subscription had; when no slot is known, the only link of that product. Otherwise the
   stored link stays: a product or a slot that is not in the answer is not a removal (the service cannot name some old links).
3. The new link takes the place of the old one in the same subscription: the servers, their marks and the person's choice stay. The old link is
   dead by the person's own will, so it does not become a backup link.
4. 401 `revoked`: the key is dropped. The stored link goes on while it works; the same link does not bind the device again (the person took it off in the
   bot on purpose); when the link dies, the error says to copy the new one. A link pasted later is another link and binds again.
   401 `unknown` (the service forgot the key): the key is dropped too, but a link that still works binds the device again right after the refresh.
   Another 401 is a page on the way and changes nothing.
5. 403 `access_lost`: «Подписка закончилась», the servers and the key stay.
6. Anything else (no answer, a filter's page, a newer schema): nothing changes, the next refresh asks again.
7. Two subscriptions of one person are one device: a key the app already has is tried first. The subscriptions of a family get a key each.

## Where the key lies

Windows: in the encrypted state file. Android: `subscriptions/link-devices.json`, encrypted with a key of the Android key store. A phone whose key
store does not work is never bound: otherwise each start would add a device to the person's list in the bot.

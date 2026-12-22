# The subscription link follows the bot

Owner, 2026-12-21: «чтобы само KVN тоже обновляло все подписки, без участия человека», «речь ТОЛЬКО о наших подписках!».
A person who changed the link in the bot left the app with an address that answers 404 and had to paste the new one by hand.

State: written in both apps and switched off (`LinkDevices.Live` on Windows, `LinkDevices.LIVE` on Android). The service opens the doors on
2026-12-30. The switch is turned on after a run on the test person of vpnbot against the live service; until then the live part is unproven.

## The idea

The app is bound to the person once, by the link that works at that moment: a working link is the proof that the device is the person's. It
gets a key of its own and asks for the working links before every refresh. No code to type, no question to the person.

## Whose subscriptions

A link of our service only: the address has the service's shape, `https://<host>/<vless|mihomo|hysteria2|naive>/v1/<public id>/<token>`, AND the
last reply carried `zapret-vpn-service`. The doors are looked for on the host of the link itself, so nothing about a foreign subscription is sent
anywhere, and a foreign subscription is never replaced.

## The doors

| Request | Answer |
|---|---|
| `POST /devices/v1/bind` `{"schema":1,"link":"…","platform":"windows"}` | 200 `{"schema":1,"credential":"…","device":"…"}`; 401 `link_not_current` |
| `GET /devices/v1/links`, `Authorization: Bearer <key>` | 200 `{"schema":1,"links":[{"product","slot","url"}]}`; 401 unknown or taken off; 403 `access_lost` |

429 and 503 bring `Retry-After`, kept per door. Not sent: the install id, the KVN code, the device's model. The way: through the VPN first when it
is up, then directly, then (Windows) the bypass route. A redirect is not followed: the key is only for the host that gave it.

## The rules (one file of cases for both apps: `shared/link-devices-cases.json`)

1. The link the app has is in the answer: it stays.
2. Otherwise the link of the same product with the slot the subscription had; otherwise the only link of that product. Several and no slot: nothing is guessed.
3. The new link takes the place of the old one in the same subscription: the servers, their marks and the person's choice stay. The old link is
   dead by the person's own will, so it does not become a backup link.
4. 401: the key is dropped. The stored link goes on while it works; the same link does not bind the device again (the person took it off in the
   bot on purpose); when the link dies, the error says to copy the new one. A link pasted later is another link and binds again.
5. 403 `access_lost`: «Подписка закончилась», the servers and the key stay.
6. Anything else (no answer, a filter's page, a newer schema): nothing changes, the next refresh asks again.
7. Two subscriptions of one person are one device: a key the app already has is tried first. The subscriptions of a family get a key each.

## Where the key lies

Windows: in the encrypted state file. Android: `subscriptions/link-devices.json`, encrypted with a key of the Android key store. A phone whose key
store does not work is never bound: otherwise each start would add a device to the person's list in the bot.

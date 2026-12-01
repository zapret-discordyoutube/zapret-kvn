# Zapret KVN для Windows

VPN-клиент для Windows с выборочной маршрутизацией: VLESS, VMess, Trojan, Hysteria2, NaiveProxy, WireGuard/AmneziaWG, Shadowsocks и другие протоколы,
подписки, быстрая замена мёртвого сервера, проверка задержки и скорости, обход блокировок через Zapret и маскировку.

Это **новое приложение**: оно написано заново на C# (.NET 10, WinUI 3), работает одним процессом и заменяет прежнее приложение на Python.

## Скачать

Установщик `ZapretKVN-Setup-<версия>.exe` (Windows 10 и 11, 64 бита) лежит на странице выпусков:

- https://git.zapret.moe/zapretkvn/zapret-kvn/releases
- https://github.com/zapret-discordyoutube/zapret-kvn/releases

Приложение само проверяет подписанный список выпуска и скачивает только изменившиеся файлы. Первые шаги: [docs/guides/first-steps.md](docs/guides/first-steps.md).

## Как устроено

У каждого протокола своё полное родное ядро: VLESS, VMess и Trojan работают на Xray-core, Hysteria2 на официальной Hysteria, NaiveProxy на naive,
WireGuard/AmneziaWG на Amnezia, остальные протоколы на sing-box. sing-box только прокладка: он один владеет TUN, маршрутами и DNS.
Подробнее: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

- `app/` — приложение (WinUI 3), лаунчер, установщик
- `src/` — библиотеки: импорт ссылок, планировщик конфигов, ядра, маршрутизация, обновления, маскировка
- `tests/` — тесты на реальных данных
- `tools/` — сборка, выпуск и проверка
- `docs/` — архитектура, решения, заметки к выпускам

## Прежнее приложение на Python

Весь код прежнего приложения сохранён в ветке `python-legacy` (последний выпуск отмечен тегом `python-final`). Оно больше не развивается:
его пользователей переводит на новое приложение мостовой выпуск.

## Лицензия

GNU General Public License v3.0, см. [LICENSE](LICENSE).

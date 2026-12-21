"""Announcements of the C# app's releases (Dev and stable) in the Zapret KVN channel (owner decision 2026-11-29: the same channel, automatic, with the Russian notes,
the first line says which update channel it is).

Lives in the bot (CT 202, /root/zapretgpt) next to `zapretkvn_publisher.py`; this copy is the one that is tested (`tools/bot/test_announce.py`). The bot's admin socket calls
`announce_from_local_payload` (route `/admin/zkvn_announce`, same trust as `/admin/zkvn_publish`: a Unix socket only). The files a person downloads (the installer and the portable zip) are copied to the bot by the release tool and
attached to the post (one message, or one album when there are several); the signed lists stay on the release pages.

Rules kept here, not in the caller: the channel/version shapes, only known release pages as links, one announcement per (channel, version) unless forced, a text that fits Telegram,
and `dry_run` to see the exact post without sending it.
"""
from __future__ import annotations

import json
import re
from pathlib import Path
from typing import Awaitable, Callable

LABELS = {"dev": "Dev", "stable": "Стабильный"}
VERSION = {"dev": re.compile(r"^\d+\.\d+\.\d+-dev\d+$"), "stable": re.compile(r"^\d+\.\d+\.\d+$")}
#: Only the project's own release pages may be linked from a post.
ALLOWED_LINK_PREFIXES = (
    "https://git.zapret.moe/zapretkvn/zapret-kvn/",
    "https://github.com/zapret-discordyoutube/zapret-kvn/",
)
MAX_POST = 3800          # Telegram's limit is 4096 characters; the rest is headroom for the entry-link rewrite
#: A bot account (the bot's MTProto session is one; Premium is not possible for it) may put 1024 characters under a file. A post that carries the installer is ONE message: the file with this caption (owner 2026-12-01: "send one message"); the full notes stay on the release page.
MAX_CAPTION = 1024
CAPTION_BUDGET = 900     # before the entry-link rewrite, which can make the links longer
MAX_NOTES_INPUT = 20000
MAX_LINKS = 6
#: The files a person downloads, attached to a post: the installer and the portable zip of the project's own names, from the folder the release tool copied them to (never a path from the request).
#: Owner 2026-12-21: «добавь все файлы для пользователей», «делай альбом» — several files go as ONE album (Telegram media group), the post as the caption of the last one.
FILE_NAME = re.compile(r"^ZapretKVN-(?:Setup-\d+\.\d+\.\d+(?:-dev\d+)?\.exe|\d+\.\d+\.\d+(?:-dev\d+)?-portable-win-x64\.zip)$")
MAX_FILES = 4
#: What a file sent later, as a reply to the post, says under it.
LATE_CAPTION = {".exe": "📎 Установщик {label} {version} для Windows 10/11 (64-бит)", ".zip": "📦 Версия без установки (portable) {label} {version} для Windows 10/11 (64-бит): распакуйте и запустите ZapretKVN.exe"}


class AnnounceError(ValueError):
    """The request is refused; the message says why (it goes back to the publisher)."""


def notes_to_text(markdown: str) -> str:
    """The release notes (Markdown as on the release page) as a plain post body: no title, headings as «Заголовок:», bullets as «•», no emphasis marks."""
    lines: list[str] = []
    for raw in markdown.replace("\r\n", "\n").split("\n"):
        line = raw.rstrip()
        if re.match(r"^#\s", line):          # the title repeats what the first line of the post says
            continue
        if m := re.match(r"^#{2,6}\s+(.*)$", line):
            if lines and lines[-1] != "":
                lines.append("")
            lines.append(m.group(1).strip() + ":")
            continue
        if m := re.match(r"^\s*[-*]\s+(.*)$", line):
            line = "• " + m.group(1)
        line = re.sub(r"\*\*(.+?)\*\*", r"\1", line)
        line = re.sub(r"`([^`]+)`", r"\1", line)
        lines.append(line)
    text = "\n".join(lines).strip()
    return re.sub(r"\n{3,}", "\n\n", text)


def build_post(channel: str, version: str, notes_markdown: str, links: list[tuple[str, str]], limit: int = MAX_POST) -> str:
    head = {
        "dev": f"🧪 Dev {version} — пробная сборка нового приложения Zapret KVN для Windows",
        "stable": f"✅ Стабильный {version} — новое приложение Zapret KVN для Windows",
    }[channel]
    link_block = "\n".join(f"🔗 {label}: {url}" for label, url in links)
    body = notes_to_text(notes_markdown)
    room = limit - len(head) - len(link_block) - 8
    if len(body) > room:   # cut at the last whole line that fits, and say so
        cut = body[: max(0, room - 40)]
        cut = cut[: cut.rfind("\n")] if "\n" in cut else cut
        body = cut.rstrip() + "\n…полный список — на странице выпуска"
    parts = [head, body, link_block]
    return "\n\n".join(p for p in parts if p)


def validate(payload: object) -> tuple[str, str, str, list[tuple[str, str]], bool, bool, list[str]]:
    if not isinstance(payload, dict):
        raise AnnounceError("JSON object expected")
    channel = payload.get("channel")
    if channel not in LABELS:
        raise AnnounceError("channel is dev or stable")
    version = payload.get("version")
    if not isinstance(version, str) or not VERSION[channel].match(version):
        raise AnnounceError(f"a {channel} version looks like " + ("X.Y.Z-devN" if channel == "dev" else "X.Y.Z"))
    notes = payload.get("notes")
    if not isinstance(notes, str) or not notes.strip() or len(notes) > MAX_NOTES_INPUT:
        raise AnnounceError("notes: a non-empty text up to 20000 characters")
    raw_links = payload.get("links", [])
    if not isinstance(raw_links, list) or len(raw_links) > MAX_LINKS:
        raise AnnounceError(f"links: a list of up to {MAX_LINKS}")
    links: list[tuple[str, str]] = []
    for item in raw_links:
        if not (isinstance(item, list) and len(item) == 2 and all(isinstance(x, str) for x in item)):
            raise AnnounceError("a link is [label, url]")
        label, url = item
        if not 1 <= len(label) <= 40 or "\n" in label or not url.startswith(ALLOWED_LINK_PREFIXES) or any(c in url for c in " \n\r\t"):
            raise AnnounceError("a link must be a release page of the project")
        links.append((label, url))
    files = payload.get("files")
    if files is None:
        files = [payload["file"]] if payload.get("file") else []
    if not isinstance(files, list) or len(files) > MAX_FILES or len(set(map(str, files))) != len(files):
        raise AnnounceError(f"files: a list of up to {MAX_FILES} different names")
    for name in files:
        if not isinstance(name, str) or not FILE_NAME.match(name):
            raise AnnounceError("a file is the installer ZapretKVN-Setup-<version>.exe or the portable ZapretKVN-<version>-portable-win-x64.zip")
    return channel, version, notes, links, bool(payload.get("dry_run")), bool(payload.get("force")), files


def _load(path: Path) -> dict:
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
        return data if isinstance(data, dict) else {}
    except (OSError, json.JSONDecodeError):
        return {}


async def announce_from_local_payload(
    payload: object,
    *,
    send: Callable[[str], Awaitable[int]],
    state_path: Path,
    rewrite: Callable[[str], str] = lambda text: text,
    send_file: Callable[[Path, str, int | None], Awaitable[int]] | None = None,
    files_dir: Path | None = None,
    send_files: Callable[[list[Path], str, int | None], Awaitable[list[int]]] | None = None,
) -> dict:
    """Validate, build the post, and (unless `dry_run`) send it once. `send` takes the final text and returns the message id; `rewrite` is the entry-link rewrite of the channel posts.
    With `files` (the installer and the portable zip, found in `files_dir`) the post is ONE message or ONE album: the files with the post as the caption of the last one (at most 1024 characters, the notes cut at a whole line,
    the full list on the release page). A post that went out earlier gets the files it does not carry yet as a reply (status `file-attached`): one file as a document, several as an album."""
    channel, version, notes, links, dry_run, force, files = validate(payload)
    if files:
        budget = CAPTION_BUDGET
        text = rewrite(build_post(channel, version, notes, links, limit=budget))
        while len(text) > MAX_CAPTION and budget > 300:      # the rewrite lengthened the links: cut the notes more
            budget -= 50; text = rewrite(build_post(channel, version, notes, links, limit=budget))
        if len(text) > MAX_CAPTION:
            raise AnnounceError("the caption does not fit under the file")
    else:
        text = rewrite(build_post(channel, version, notes, links))
    if len(text) > 4096:
        raise AnnounceError("the post is longer than Telegram allows")
    paths: list[Path] = []
    if files:
        if send_file is None or files_dir is None:
            raise AnnounceError("this bot cannot attach files")
        if len(files) > 1 and send_files is None:
            raise AnnounceError("this bot cannot send an album")
        for name in files:
            path = files_dir / name
            if not path.is_file():
                raise AnnounceError(f"the file {name} is not in the folder of the release tool")
            paths.append(path)
    if dry_run:
        return {"status": "dry-run", "channel": channel, "version": version, "length": len(text), "text": text, "files": files, "file": files[0] if files else None,
                "file_bytes": paths[0].stat().st_size if paths else None, "files_bytes": [p.stat().st_size for p in paths]}
    state = _load(state_path)
    done = state.setdefault("announced", {}).setdefault(channel, {})

    def save() -> None:
        state_path.parent.mkdir(parents=True, exist_ok=True)
        tmp = state_path.with_suffix(".tmp"); tmp.write_text(json.dumps(state, ensure_ascii=False, indent=2), encoding="utf-8"); tmp.replace(state_path)

    async def deliver(chosen: list[Path], caption: str, reply_to: int | None) -> list[int]:
        if len(chosen) == 1:
            return [await send_file(chosen[0], caption, reply_to)]
        ids = list(await send_files(chosen, caption, reply_to))
        if len(ids) != len(chosen):
            raise RuntimeError("Telegram returned an incomplete album")
        return ids

    from datetime import datetime
    now = lambda: datetime.now().astimezone().isoformat(timespec="seconds")
    entry = done.get(version)
    if entry is not None and not force:
        carried = set(entry.get("files", [])) | ({entry["file"]} if entry.get("file") else set())
        if "file" not in entry and "files" not in entry and "file_message_id" in entry:
            carried |= {n for n in files if n.endswith(".exe")}   # an older record: its file was the installer
        missing = [p for p in paths if p.name not in carried]
        if missing:
            label = LABELS[channel]
            caption = LATE_CAPTION[missing[0].suffix].format(label=label, version=version) if len(missing) == 1 else f"📎 Файлы {label} {version} для Windows 10/11 (64-бит): установщик и версия без установки"
            ids = await deliver(missing, caption, entry["message_id"])
            entry["files"] = sorted(carried | {p.name for p in missing}); entry.setdefault("file_message_id", ids[-1]); entry.setdefault("file_message_ids", []).extend(ids); save()
            return {"status": "file-attached", "channel": channel, "version": version, "message_id": entry["message_id"], "file_message_id": ids[-1], "file_message_ids": ids, "files": [p.name for p in missing]}
        return {"status": "already-announced", "channel": channel, "version": version, "message_id": entry.get("message_id"), "file_message_id": entry.get("file_message_id")}
    if paths:
        ids = await deliver(paths, text, None)
        done[version] = {"message_id": ids[-1], "file_message_id": ids[-1], "file_message_ids": ids, "file": files[0], "files": files, "at": now()}; save()
        return {"status": "sent", "channel": channel, "version": version, "message_id": ids[-1], "file_message_id": ids[-1], "file_message_ids": ids, "length": len(text)}
    message_id = await send(text)
    done[version] = {"message_id": message_id, "at": now()}; save()
    return {"status": "sent", "channel": channel, "version": version, "message_id": message_id, "length": len(text)}

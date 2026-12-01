"""Announcements of the C# app's releases (Dev and stable) in the Zapret KVN channel (owner decision 2026-11-29: the same channel, automatic, with the Russian notes,
the first line says which update channel it is).

Lives in the bot (CT 202, /root/zapretgpt) next to `zapretkvn_publisher.py`; this copy is the one that is tested (`tools/bot/test_announce.py`). The bot's admin socket calls
`announce_from_local_payload` (route `/admin/zkvn_announce`, same trust as `/admin/zkvn_publish`: a Unix socket only). Nothing here uploads files: the installer, the portable zip and
the signed lists are public on the release pages, so the post carries the notes and the links.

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
#: The installer that may be attached to a post: one file of the project's own name, from the folder the release tool copied it to (never a path from the request).
FILE_NAME = re.compile(r"^ZapretKVN-Setup-\d+\.\d+\.\d+(?:-dev\d+)?\.exe$")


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


def validate(payload: object) -> tuple[str, str, str, list[tuple[str, str]], bool, bool, str]:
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
    file = payload.get("file", "")
    if file and (not isinstance(file, str) or not FILE_NAME.match(file)):
        raise AnnounceError("file is the installer: ZapretKVN-Setup-<version>.exe")
    return channel, version, notes, links, bool(payload.get("dry_run")), bool(payload.get("force")), file or ""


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
) -> dict:
    """Validate, build the post, and (unless `dry_run`) send it once. `send` takes the final text and returns the message id; `rewrite` is the entry-link rewrite of the channel posts.
    With `file` (the installer, found in `files_dir`) the post is ONE message: the installer with the post as its caption (at most 1024 characters, the notes cut at a whole line, the full list on the release page).
    A post that went out earlier as text without its file gets the file as a reply later (status `file-attached`)."""
    channel, version, notes, links, dry_run, force, file = validate(payload)
    if file:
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
    path = None
    if file:
        if send_file is None or files_dir is None:
            raise AnnounceError("this bot cannot attach files")
        path = files_dir / file
        if not path.is_file():
            raise AnnounceError(f"the installer {file} is not in the folder of the release tool")
    if dry_run:
        return {"status": "dry-run", "channel": channel, "version": version, "length": len(text), "text": text, "file": file or None, "file_bytes": path.stat().st_size if path else None}
    state = _load(state_path)
    done = state.setdefault("announced", {}).setdefault(channel, {})

    def save() -> None:
        state_path.parent.mkdir(parents=True, exist_ok=True)
        tmp = state_path.with_suffix(".tmp"); tmp.write_text(json.dumps(state, ensure_ascii=False, indent=2), encoding="utf-8"); tmp.replace(state_path)

    from datetime import datetime
    now = lambda: datetime.now().astimezone().isoformat(timespec="seconds")
    entry = done.get(version)
    if entry is not None and not force:
        if path is not None and "file_message_id" not in entry:
            caption = f"📎 Установщик {LABELS[channel]} {version} для Windows 10/11 (64-бит)"
            entry["file_message_id"] = await send_file(path, caption, entry["message_id"]); entry["file"] = file; save()
            return {"status": "file-attached", "channel": channel, "version": version, "message_id": entry["message_id"], "file_message_id": entry["file_message_id"]}
        return {"status": "already-announced", "channel": channel, "version": version, "message_id": entry.get("message_id"), "file_message_id": entry.get("file_message_id")}
    if path is not None:
        message_id = await send_file(path, text, None)
        done[version] = {"message_id": message_id, "file_message_id": message_id, "file": file, "at": now()}; save()
        return {"status": "sent", "channel": channel, "version": version, "message_id": message_id, "file_message_id": message_id, "length": len(text)}
    message_id = await send(text)
    done[version] = {"message_id": message_id, "at": now()}; save()
    return {"status": "sent", "channel": channel, "version": version, "message_id": message_id, "length": len(text)}

"""Tests of the announcement module on the REAL release notes of the published Dev builds (docs/release/devN-notes.md) and a real file for the state. Run: python3 -m unittest discover -s tools/bot"""
import asyncio
import json
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import zapretkvn_next_announce as a  # noqa: E402

NOTES = Path(__file__).resolve().parents[2] / "docs" / "release"
LINKS = [["Forgejo", "https://git.zapret.moe/zapretkvn/zapret-kvn/releases/tag/v0.9.0-dev20"], ["GitHub", "https://github.com/zapret-discordyoutube/zapret-kvn/releases/tag/v0.9.0-dev20"]]


def payload(version="0.9.0-dev20", channel="dev", **extra):
    return {"channel": channel, "version": version, "notes": (NOTES / "dev20-notes.md").read_text(encoding="utf-8"), "links": LINKS, **extra}


class PostTests(unittest.TestCase):
    def test_the_real_notes_become_a_plain_post_that_names_the_channel_in_the_first_line(self):
        text = a.build_post("dev", "0.9.0-dev20", payload()["notes"], [tuple(x) for x in LINKS])
        first = text.split("\n", 1)[0]
        self.assertIn("Dev 0.9.0-dev20", first)
        self.assertNotIn("**", text); self.assertNotIn("#", text.replace("№", ""))   # no Markdown marks left
        self.assertIn("• ", text); self.assertIn("Что нового:", text)
        self.assertIn("https://git.zapret.moe/zapretkvn/zapret-kvn/releases/tag/v0.9.0-dev20", text)
        self.assertLess(len(text), 4096)
        stable = a.build_post("stable", "1.0.0", payload()["notes"], [])
        self.assertTrue(stable.startswith("✅ Стабильный 1.0.0"))

    def test_every_real_dev_note_fits_and_a_long_one_is_cut_on_a_whole_line(self):
        for path in sorted(NOTES.glob("dev*-notes.md")):
            text = a.build_post("dev", "0.9.0-dev1", path.read_text(encoding="utf-8"), [])
            self.assertLessEqual(len(text), 4096, path.name)
        long_notes = (NOTES / "dev20-notes.md").read_text(encoding="utf-8") + "\n" + "\n".join(f"- пункт {i} " + "слово " * 30 for i in range(80))
        text = a.build_post("dev", "0.9.0-dev20", long_notes, [("Forgejo", LINKS[0][1])])
        self.assertLessEqual(len(text), a.MAX_POST); self.assertIn("полный список — на странице выпуска", text); self.assertTrue(text.rstrip().endswith(LINKS[0][1]))


class ValidationTests(unittest.TestCase):
    def test_shapes_and_links_are_checked(self):
        for bad in (payload(channel="beta"), payload(version="0.9.0"), payload(channel="stable"), payload(version="v0.9.0-dev20"), {**payload(), "notes": ""}, {**payload(), "links": [["x", "https://evil.example/zapret-kvn/"]]},
                    {**payload(), "links": [["x", "https://git.zapret.moe/zapretkvn/zapret-kvn/ x"]]}, {**payload(), "links": [["x"]]}, [], {**payload(), "links": [LINKS[0]] * 7}):
            with self.assertRaises(a.AnnounceError, msg=str(bad)[:80]): a.validate(bad)
        self.assertEqual("1.0.0", a.validate(payload(version="1.0.0", channel="stable"))[1])


class SendTests(unittest.TestCase):
    def run_it(self, p, state, **kw):
        sent = []
        async def send(text): sent.append(text); return 4242 + len(sent)
        return asyncio.run(a.announce_from_local_payload(p, send=send, state_path=state, **kw)), sent

    def test_dry_run_sends_nothing_and_a_send_happens_once_per_version(self):
        with tempfile.TemporaryDirectory() as d:
            state = Path(d) / "state.json"
            r, sent = self.run_it(payload(dry_run=True), state); self.assertEqual("dry-run", r["status"]); self.assertEqual([], sent); self.assertFalse(state.exists())
            r, sent = self.run_it(payload(), state); self.assertEqual(("sent", 4243), (r["status"], r["message_id"])); self.assertEqual(1, len(sent))
            r, sent = self.run_it(payload(), state); self.assertEqual("already-announced", r["status"]); self.assertEqual([], sent)   # a second publish of the same version never posts twice
            r, sent = self.run_it(payload(force=True), state); self.assertEqual("sent", r["status"]); self.assertEqual(1, len(sent))
            r, sent = self.run_it(payload(version="0.9.0-dev21"), state); self.assertEqual("sent", r["status"])
            self.assertEqual({"0.9.0-dev20", "0.9.0-dev21"}, set(json.loads(state.read_text())["announced"]["dev"]))

    def test_the_installer_is_one_message_with_the_post_as_caption_and_an_old_text_post_gets_it_as_a_reply(self):
        notes = (NOTES / "dev20-notes.md").read_text(encoding="utf-8")
        with tempfile.TemporaryDirectory() as d:
            folder = Path(d); (folder / "ZapretKVN-Setup-0.9.0-dev20.exe").write_bytes(b"MZ" + b"\0" * 100); state = folder / "state.json"; sent_text, sent_files = [], []
            async def send(text): sent_text.append(text); return 7
            async def send_file(path, caption, reply_to): sent_files.append((path.name, caption, reply_to)); return 8
            run = lambda payload: asyncio.run(a.announce_from_local_payload(payload, send=send, state_path=state, send_file=send_file, files_dir=folder))
            base = {"channel": "dev", "version": "0.9.0-dev20", "notes": notes, "links": LINKS}
            dry = run({**base, "file": "ZapretKVN-Setup-0.9.0-dev20.exe", "dry_run": True}); self.assertEqual("dry-run", dry["status"]); self.assertEqual(102, dry["file_bytes"]); self.assertEqual([], sent_files)
            # a post without a file, then the file later
            self.assertEqual("sent", run(base)["status"]); self.assertEqual([], sent_files)
            later = run({**base, "file": "ZapretKVN-Setup-0.9.0-dev20.exe"}); self.assertEqual("file-attached", later["status"]); self.assertEqual([("ZapretKVN-Setup-0.9.0-dev20.exe", sent_files[0][1], 7)], sent_files); self.assertEqual(8, later["file_message_id"])
            again = run({**base, "file": "ZapretKVN-Setup-0.9.0-dev20.exe"}); self.assertEqual("already-announced", again["status"]); self.assertEqual(1, len(sent_files)); self.assertEqual(1, len(sent_text))   # neither is sent twice
            # a new version with its file in one go
            both = run({**base, "version": "0.9.0-dev21", "file": "ZapretKVN-Setup-0.9.0-dev20.exe"}); self.assertEqual("sent", both["status"]); self.assertEqual(2, len(sent_files)); self.assertEqual(1, len(sent_text))   # ONE message: the file with the post as its caption, no separate text
            self.assertIsNone(sent_files[1][2]); self.assertLessEqual(len(sent_files[1][1]), 1024); self.assertIn("Dev 0.9.0-dev21", sent_files[1][1]); self.assertIn("https://", sent_files[1][1]); self.assertEqual(8, both["message_id"])
            for bad in ("../evil.exe", "setup.exe", "ZapretKVN-Setup-0.9.0-dev20.exe.bat", "C:\\x\\ZapretKVN-Setup-0.9.0-dev20.exe"):
                with self.assertRaises(a.AnnounceError): run({**base, "version": "0.9.0-dev22", "file": bad})
            with self.assertRaises(a.AnnounceError): run({**base, "version": "0.9.0-dev22", "file": "ZapretKVN-Setup-0.9.0-dev99.exe"})   # not in the folder

    def test_all_files_go_as_one_album_and_a_post_with_only_the_installer_gets_the_portable_zip_as_a_reply(self):
        # owner 2026-12-21: «добавь все файлы для пользователей», «делай альбом»; the real notes of the stable 1.0.1
        notes = (NOTES / "stable-1.0.1-notes.md").read_text(encoding="utf-8"); links = [["Страница выпуска", "https://git.zapret.moe/zapretkvn/zapret-kvn/releases/tag/v1.0.1"]]
        exe, zipf = "ZapretKVN-Setup-1.0.1.exe", "ZapretKVN-1.0.1-portable-win-x64.zip"
        with tempfile.TemporaryDirectory() as d:
            folder = Path(d); (folder / exe).write_bytes(b"MZ" + b"\0" * 10); (folder / zipf).write_bytes(b"PK" + b"\0" * 20); state = folder / "state.json"; singles, albums = [], []
            async def send(text): raise AssertionError("no text-only post when files are attached")
            async def send_file(path, caption, reply_to): singles.append((path.name, caption, reply_to)); return 300 + len(singles)
            async def send_files(paths, caption, reply_to): albums.append(([p.name for p in paths], caption, reply_to)); return [400 + i for i in range(len(paths))]
            run = lambda p: asyncio.run(a.announce_from_local_payload(p, send=send, state_path=state, send_file=send_file, files_dir=folder, send_files=send_files))
            base = {"channel": "stable", "notes": notes, "links": links}
            # 1.0.1 as it was posted: the installer alone; then the portable zip comes as a reply, once
            self.assertEqual("sent", run({**base, "version": "1.0.1", "file": exe})["status"]); self.assertEqual(1, len(singles)); self.assertIsNone(singles[0][2])
            later = run({**base, "version": "1.0.1", "files": [exe, zipf]}); self.assertEqual("file-attached", later["status"]); self.assertEqual([zipf], later["files"])
            self.assertEqual((zipf, singles[1][1], 301), singles[1]); self.assertIn("portable", singles[1][1]); self.assertIn("1.0.1", singles[1][1])
            self.assertEqual("already-announced", run({**base, "version": "1.0.1", "files": [exe, zipf]})["status"]); self.assertEqual(2, len(singles)); self.assertEqual([], albums)
            # the next version: both files in ONE album, the post under the last one
            (folder / "ZapretKVN-Setup-1.0.2.exe").write_bytes(b"MZ"); (folder / "ZapretKVN-1.0.2-portable-win-x64.zip").write_bytes(b"PK")
            new = run({**base, "version": "1.0.2", "files": ["ZapretKVN-Setup-1.0.2.exe", "ZapretKVN-1.0.2-portable-win-x64.zip"]})
            self.assertEqual("sent", new["status"]); self.assertEqual([401], [new["message_id"]]); self.assertEqual([400, 401], new["file_message_ids"])
            names, caption, reply = albums[0]; self.assertEqual(["ZapretKVN-Setup-1.0.2.exe", "ZapretKVN-1.0.2-portable-win-x64.zip"], names); self.assertIsNone(reply)
            self.assertIn("Стабильный 1.0.2", caption); self.assertLessEqual(len(caption), 1024)
            dry = run({**base, "version": "1.0.3", "files": [exe, zipf], "dry_run": True}); self.assertEqual([12, 22], dry["files_bytes"])
            for bad in (["x.zip"], ["ZapretKVN-1.0.1-portable-win-x64.zip.exe"], [exe, exe], [exe] * 5):
                with self.assertRaises(a.AnnounceError): run({**base, "version": "1.0.4", "files": bad})
            async def no_album(*_): raise AssertionError
            with self.assertRaises(a.AnnounceError): asyncio.run(a.announce_from_local_payload({**base, "version": "1.0.5", "files": [exe, zipf]}, send=send, state_path=state, send_file=send_file, files_dir=folder))   # an album needs send_files

    def test_a_failed_send_records_nothing_and_the_rewrite_is_applied_to_the_final_text(self):
        with tempfile.TemporaryDirectory() as d:
            state = Path(d) / "state.json"
            async def boom(text): raise RuntimeError("telegram down")
            with self.assertRaises(RuntimeError): asyncio.run(a.announce_from_local_payload(payload(), send=boom, state_path=state))
            self.assertFalse(state.exists())
            r, sent = self.run_it(payload(), state, rewrite=lambda t: t.replace("git.zapret.moe", "entry.example")); self.assertIn("entry.example", sent[0]); self.assertNotIn("git.zapret.moe", sent[0])


if __name__ == "__main__":
    unittest.main()

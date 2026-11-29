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

    def test_a_failed_send_records_nothing_and_the_rewrite_is_applied_to_the_final_text(self):
        with tempfile.TemporaryDirectory() as d:
            state = Path(d) / "state.json"
            async def boom(text): raise RuntimeError("telegram down")
            with self.assertRaises(RuntimeError): asyncio.run(a.announce_from_local_payload(payload(), send=boom, state_path=state))
            self.assertFalse(state.exists())
            r, sent = self.run_it(payload(), state, rewrite=lambda t: t.replace("git.zapret.moe", "entry.example")); self.assertIn("entry.example", sent[0]); self.assertNotIn("git.zapret.moe", sent[0])


if __name__ == "__main__":
    unittest.main()

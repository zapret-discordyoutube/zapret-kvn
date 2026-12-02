"""Run: python3 tools/test_publish_guards.py   (stdlib only). The versions are the real ones of the incident of 2026-12-02: stable 0.9.3.0 was live and a stale publish pushed 0.9.2.0 over it."""
import sys
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import publish_release as pr  # noqa: E402


class DowngradeGuard(unittest.TestCase):
    def test_the_real_incident_is_refused(self):
        with self.assertRaises(RuntimeError) as caught:
            pr.refuse_downgrade("0.9.3.0", "0.9.2.0", allow=False)
        self.assertIn("0.9.3.0", str(caught.exception)); self.assertIn("--allow-downgrade", str(caught.exception))

    def test_numbers_not_text_decide(self):
        pr.refuse_downgrade("0.9.4.0", "0.9.10.0", allow=False)   # 10 is newer than 4, a string compare would say older
        with self.assertRaises(RuntimeError):
            pr.refuse_downgrade("0.9.10.0", "0.9.4.0", allow=False)

    def test_a_newer_or_equal_pointer_and_a_first_pointer_pass(self):
        pr.refuse_downgrade("0.9.3.0", "0.9.4.0", allow=False); pr.refuse_downgrade("0.9.4.0", "0.9.4.0", allow=False); pr.refuse_downgrade(None, "0.9.4.0", allow=False)
        pr.refuse_downgrade("0.9.0.44", "0.9.0.45", allow=False)   # the dev channel has four numbers too

    def test_a_deliberate_rollback_is_allowed_by_its_flag(self):
        pr.refuse_downgrade("0.9.4.0", "0.9.3.0", allow=True)


if __name__ == "__main__":
    unittest.main()

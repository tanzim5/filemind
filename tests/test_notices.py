"""The third-party notices gate: it should catch real drift and ignore wheel metadata wording."""
import importlib.util
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
_spec = importlib.util.spec_from_file_location("fm_notices", ROOT / "packaging/notices.py")
notices = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(notices)


def rendered(rows):
    return notices.render(rows)


class ListedTests(unittest.TestCase):
    def test_reads_linked_and_plain_rows(self):
        text = rendered([("httpx", "0.28.1", "BSD-3-Clause", "https://github.com/encode/httpx"),
                         ("soxr", "1.0.0", "LGPL", "")])
        found = notices.listed(text)
        self.assertEqual(found["httpx"][0], "0.28.1")
        self.assertEqual(found["soxr"][0], "1.0.0")

    def test_skips_the_header_row(self):
        self.assertNotIn("package", notices.listed(rendered([])))

    def test_normalises_underscores(self):
        text = rendered([("my_pkg", "2.0", "MIT", "")])
        self.assertIn("my-pkg", notices.listed(text))


class CompareTests(unittest.TestCase):
    rows = [("httpx", "0.28.1", "BSD-3-Clause", "https://github.com/encode/httpx"),
            ("pillow", "12.3.0", "MIT-CMU", "https://python-pillow.org")]

    def test_matching_file_has_no_problems(self):
        self.assertEqual(notices.compare(self.rows, rendered(self.rows)), [])

    def test_licence_wording_and_url_do_not_matter(self):
        # The same pinned version reports different metadata from different wheels. That is not drift.
        other = [("httpx", "0.28.1", "BSD License", "https://github.com/encode/httpx"),
                 ("pillow", "12.3.0", "MIT-CMU", "https://python-pillow.github.io")]
        self.assertEqual(notices.compare(self.rows, rendered(other)), [])

    def test_catches_a_new_package(self):
        problems = notices.compare(self.rows + [("certifi", "2026.7.22", "MPL-2.0", "")], rendered(self.rows))
        self.assertEqual(len(problems), 1)
        self.assertIn("certifi", problems[0])
        self.assertIn("not listed", problems[0])

    def test_catches_a_changed_version(self):
        bumped = [("httpx", "0.29.0", "BSD-3-Clause", ""), self.rows[1]]
        problems = notices.compare(bumped, rendered(self.rows))
        self.assertEqual(len(problems), 1)
        self.assertIn("0.28.1", problems[0])
        self.assertIn("0.29.0", problems[0])

    def test_catches_a_dropped_package(self):
        problems = notices.compare(self.rows[:1], rendered(self.rows))
        self.assertEqual(len(problems), 1)
        self.assertIn("does not ship", problems[0])

    def test_catches_a_licence_nobody_read(self):
        unread = [("httpx", "0.28.1", "not resolved — install it and run this again", ""), self.rows[1]]
        problems = notices.compare(self.rows, rendered(unread))
        self.assertEqual(len(problems), 1)
        self.assertIn("no licence", problems[0])


class ShippedFileTests(unittest.TestCase):
    def test_the_committed_file_covers_what_ships(self):
        rows, _ = notices.collect()
        self.assertTrue(rows, "requirements-windows.txt should pin something")
        current = (ROOT / "THIRD-PARTY-NOTICES.md").read_text(encoding="utf-8")
        self.assertEqual(notices.compare(rows, current), [])


if __name__ == "__main__":
    unittest.main()

import logging
import os
import tempfile
import unittest

os.environ.setdefault("FILEMIND_DATA", tempfile.mkdtemp())

from app import main, media_meta  # noqa: E402


class DurationTests(unittest.TestCase):
    def test_na_and_junk_are_unknown(self):
        for v in ("N/A", "", None, "nan", "inf", "-1", "0", "abc"):
            self.assertIsNone(media_meta.parse_duration(v), v)

    def test_numbers_parse(self):
        self.assertEqual(media_meta.parse_duration("12.5\n"), 12.5)
        self.assertEqual(media_meta.parse_duration(3), 3.0)


class ClientGoneFilterTests(unittest.TestCase):
    def rec(self, exc):
        return logging.LogRecord("asyncio", logging.ERROR, "x", 1, "m", None, (type(exc), exc, None) if exc else None)

    def test_resets_are_dropped_other_errors_kept(self):
        f = main._ClientGone()
        self.assertFalse(f.filter(self.rec(ConnectionResetError(10054))))
        self.assertTrue(f.filter(self.rec(ValueError("real"))))
        self.assertTrue(f.filter(self.rec(None)))


if __name__ == "__main__":
    unittest.main()

"""Questions asked the way memory works: "that red picture from about 2 weeks ago"."""
import unittest
from datetime import datetime, timezone

from app.understand import understand

NOW = datetime(2026, 11, 28, 12, 0, tzinfo=timezone.utc).timestamp()     # a Saturday


def day(y, m, d):
    return datetime(y, m, d, tzinfo=timezone.utc).timestamp()


def U(text, now=NOW):
    return understand(text, now, 0, True)


def chip(r, key):
    return next((c for c in r["chips"] if c["key"] == key), None)


class SoftDateTests(unittest.TestCase):
    def soft(self, text, after, before, label, now=NOW):
        r = U(text, now)
        self.assertNotIn("after", r["filters"], text)
        self.assertNotIn("before", r["filters"], text)
        self.assertEqual((r["soft"]["after"], r["soft"]["before"]), (after, before), text)
        c = chip(r, "date")
        self.assertEqual((c["value"], c["soft"]), (label, True), text)
        return r

    def test_about_weeks_ago(self):
        r = self.soft("that red picture from about 2 weeks ago", day(2026, 11, 7), day(2026, 11, 22), "About 2 weeks ago")
        self.assertEqual((r["text"], r["kinds"]), ("", ["image"]))

    def test_around_a_month_ago(self):
        self.soft("around a month ago", day(2026, 10, 14), day(2026, 11, 14), "About 1 month ago")

    def test_a_few_and_a_couple(self):
        self.soft("a few days ago", day(2026, 11, 21), day(2026, 11, 28), "A few days ago")
        self.soft("a few weeks ago", day(2026, 10, 16), day(2026, 11, 22), "A few weeks ago")
        self.soft("a couple of weeks ago", day(2026, 11, 6), day(2026, 11, 22), "A couple of weeks ago")

    def test_the_other_day(self):
        self.soft("photos from the other day", day(2026, 11, 18), day(2026, 11, 29), "The other day")

    def test_earlier_this_year(self):
        self.soft("earlier this year", day(2025, 12, 29), day(2026, 11, 29), "Earlier this year")

    def test_seasons(self):
        self.soft("last summer", day(2026, 5, 18), day(2026, 9, 15), "Last summer")
        self.soft("last winter", day(2025, 11, 17), day(2026, 3, 15), "Last winter")
        spring = understand("last spring", day(2026, 4, 10), 0, True)    # spring has not finished yet: last year's
        self.assertEqual(spring["soft"]["after"], day(2025, 2, 15))

    def test_months_with_and_without_helpers(self):
        r = self.soft("a pdf about taxes from around March", day(2026, 2, 19), day(2026, 4, 11), "Around March")
        self.assertEqual((r["text"], r["kinds"]), ("taxes", ["doc"]))
        self.soft("about may", day(2026, 4, 21), day(2026, 6, 11), "Around May")
        self.soft("early March", day(2026, 2, 24), day(2026, 3, 13), "Early March")
        self.soft("in late may 2025", day(2025, 5, 19), day(2025, 6, 6), "Late May 2025")
        self.soft("the end of june", day(2026, 6, 19), day(2026, 7, 6), "Late June")
        self.soft("sometime in december", day(2025, 11, 21), day(2026, 1, 11), "Around December 2025")
        r = U("in March")                             # a plain month stays an exact filter
        self.assertEqual((r["filters"]["after"], r["filters"]["before"]), (day(2026, 3, 1), day(2026, 4, 1)))
        self.assertEqual(r["soft"], {})


class HardDateTests(unittest.TestCase):
    def hard(self, text, after, before):
        r = U(text)
        self.assertEqual((r["filters"]["after"], r["filters"]["before"]), (after, before), text)
        self.assertNotIn("after", r["soft"])
        self.assertFalse(chip(r, "date")["soft"])
        return r

    def test_exact_phrases_stay_filters(self):
        self.hard("yesterday", day(2026, 11, 27), day(2026, 11, 28))
        self.hard("in 2025", day(2025, 1, 1), day(2026, 1, 1))
        self.hard("on 5/8", day(2026, 8, 5), day(2026, 8, 6))
        self.hard("last year", day(2025, 1, 1), day(2026, 1, 1))
        self.hard("2 weeks ago", day(2026, 11, 10), day(2026, 11, 18))

    def test_weekdays(self):
        r = self.hard("last tuesday", day(2026, 11, 24), day(2026, 11, 25))
        self.assertEqual(chip(r, "date")["value"], "Tuesday 24 Nov 2026")
        self.hard("photos on friday", day(2026, 11, 27), day(2026, 11, 28))
        self.hard("on saturday", day(2026, 11, 21), day(2026, 11, 22))   # today is Saturday: the one before
        self.assertEqual(U("monday meeting notes")["text"], "monday meeting notes")

    def test_weekends(self):
        self.hard("over the weekend", day(2026, 11, 28), day(2026, 11, 30))
        self.hard("last weekend", day(2026, 11, 21), day(2026, 11, 23))
        r = understand("over the weekend", day(2026, 12, 2), 0, True)    # a Wednesday
        self.assertEqual(r["filters"]["after"], day(2026, 11, 28))


class MemoryWordsTests(unittest.TestCase):
    def test_filler_goes_content_stays(self):
        cases = {
            "the beach video I saw last month": "beach",
            "i remember that one with mum at the beach": "mum at the beach",
            "something with a dog": "a dog",
            "i think i made it in photoshop, a logo": "photoshop a logo",
            "the poster i made": "poster",
            "if i remember correctly there was a cat on a sofa": "a cat on a sofa",
            "a remember me card": "a remember me card",
            "a cake made of chocolate": "a cake made of chocolate",
        }
        for q, want in cases.items():
            self.assertEqual(U(q)["text"], want, q)

    def test_the_whole_memory(self):
        r = U("something with a dog, last summer, probably on my desktop")
        self.assertEqual(r["text"], "a dog")
        self.assertEqual(r["filters"], {})
        self.assertEqual(r["soft"]["place"], "desktop")
        self.assertIn("after", r["soft"])
        self.assertTrue(chip(r, "place")["soft"])

    def test_places(self):
        self.assertEqual(U("in downloads a receipt")["soft"]["place"], "downloads")
        self.assertEqual(U("an invoice in my documents")["soft"]["place"], "documents")
        self.assertEqual(U("in my documents an invoice")["kinds"], [])          # the folder, not the kind
        r = U("a cat in pictures")                                             # no "my": not a place
        self.assertNotIn("place", r["soft"])
        r = U("from my downloads")                                             # the existing source filter stays
        self.assertEqual(r["source"], "downloads")


class SoftColourTests(unittest.TestCase):
    def test_colour_with_content_is_soft(self):
        r = U("a red picture of a car")
        self.assertIsNone(r["color"])
        self.assertEqual((r["soft"]["color"], r["text"], r["kinds"]), ("red", "a car", ["image"]))
        c = chip(r, "color")
        self.assertEqual((c["label"], c["value"], c["soft"]), ("Colour (preferred)", "Red", True))

    def test_colour_alone_filters(self):
        r = U("red photos")
        self.assertEqual((r["color"], r["text"]), ("red", ""))
        self.assertNotIn("color", r["soft"])
        self.assertFalse(chip(r, "color")["soft"])


if __name__ == "__main__":
    unittest.main()

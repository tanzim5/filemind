"""Finding a file from half a memory: "the red one I was working on 10 minutes ago", in English, Bangla and Banglish."""
import json
import os
import struct
import tempfile
import unittest
from datetime import datetime, timezone
from pathlib import Path
from unittest.mock import patch

os.environ.setdefault("FILEMIND_DATA", tempfile.mkdtemp())

import numpy as np  # noqa: E402

from app import bangla, colors, db, looks, main, opened, recall, when  # noqa: E402
from app.understand import understand  # noqa: E402

NOW = datetime(2026, 11, 28, 15, 0, tzinfo=timezone.utc).timestamp()     # a Saturday afternoon
MIN, HOUR, DAY = 60, 3600, 86400


def U(text):
    return understand(text, NOW, 0, True)


def ages(r):
    """The window of a question as (newest age, oldest age)."""
    s = {**r["filters"], **r["soft"]}
    return NOW - s["before"], NOW - s["after"]


class TimeWords(unittest.TestCase):
    def inside(self, text, *points):
        near, far = ages(U(text))
        for p in points:
            self.assertTrue(near <= p <= far, f"{text}: {p / 60:.0f} min is not between {near / 60:.0f} and {far / 60:.0f}")

    def test_minutes_and_hours_are_times_not_lengths(self):
        r = U("I was working on a red file 10 minutes ago")
        self.assertEqual((r["text"], r["color"], r["filters"]), ("", "red", {}))
        self.assertEqual(r["soft"]["touch"], "worked")
        self.inside("I was working on a red file 10 minutes ago", 5 * MIN, 10 * MIN, 16 * MIN)
        self.inside("an hour ago", 40 * MIN, HOUR, 1.5 * HOUR)
        self.inside("half an hour ago", 20 * MIN, 45 * MIN)
        self.inside("an hour or two ago", HOUR, 2 * HOUR)
        self.assertEqual(U("a 10 minute video of a cat")["filters"]["max_duration"], 750)      # still a length

    def test_loose_times(self):
        self.inside("just now", 0, 10 * MIN)
        self.inside("a little while ago", HOUR)
        self.inside("two or three weeks ago", 14 * DAY, 21 * DAY)
        self.inside("half a year ago", 180 * DAY)
        self.inside("a while ago", 60 * DAY)
        self.inside("a long time ago", 800 * DAY)
        self.inside("recently", DAY)
        self.inside("in the last hour", 50 * MIN)

    def test_parts_of_a_day(self):
        self.inside("this morning", 6 * HOUR)                    # 9:00
        self.inside("last night", 18 * HOUR)                     # 21:00 yesterday
        self.inside("yesterday afternoon", DAY)
        self.inside("around 11 am", 4 * HOUR)
        self.inside("around 3 pm yesterday", DAY)

    def test_a_couple_of_years_is_not_a_long_time_ago(self):
        self.assertEqual(next(c["value"] for c in U("a couple of years ago")["chips"]), "A couple of years ago")

    def test_ago(self):
        for age, said in ((20, "Just now"), (12 * MIN, "12 minutes ago"), (5 * HOUR, "5 hours ago"), (3 * DAY, "3 days ago"),
                          (21 * DAY, "3 weeks ago"), (61 * DAY, "2 months ago"), (800 * DAY, "2 years ago")):
            self.assertEqual(when.ago(NOW - age, NOW), said)


class SpokenSentences(unittest.TestCase):
    def test_thinking_out_loud(self):
        r = U("so I was, like, working on, uh, a cartoon, um, two months ago I think, it was, uh, pastel colour or something")
        self.assertEqual((r["text"], r["soft"]["moods"]), ("a cartoon", ["pastel"]))
        self.assertEqual(r["soft"]["touch"], "worked")

    def test_all_colours_stay_where_they_were_said(self):
        r = U("a woman in a green saree with pink flowers")
        self.assertEqual(r["soft"]["colors"], ["green", "pink"])
        self.assertEqual(r["phrase"], "a woman in a green saree with pink flowers")

    def test_what_was_done_decides_the_date(self):
        self.assertEqual(U("photos I took last summer")["soft"]["touch"], "taken")
        self.assertEqual(U("the video I was editing last week")["soft"]["touch"], "worked")
        self.assertNotIn("touch", U("photos from last summer")["soft"])

    def test_moods_need_their_meaning(self):
        self.assertEqual(U("black and white portrait")["soft"]["moods"], ["bw"])
        self.assertNotIn("moods", U("a cool car")["soft"])
        self.assertEqual(U("something without red")["soft"], {})

    def test_screens(self):
        self.assertEqual(U("screen recording from yesterday")["source"], "screenrec")
        self.assertIsNone(U("a title screen")["source"])


class Commands(unittest.TestCase):
    def test_said_to_the_app(self):
        for said, order in (("Start over.", "clear"), ("okay, scratch that", "back"), ("that's it", "done"), ("stop listening", "done"), ("বাদ দাও", "back")):
            self.assertEqual(U(said).get("command"), order, said)

    def test_put_them_in_a_space(self):
        for said, name in (("Put them in a space called farm.", "Farm"), ("okay, add these to the Farm space", "Farm"), ("put all of them in a new space called Old Dhaka", "Old Dhaka"),
                           ("Save the selected photos to my collection named night shots, please", "Night shots"), ("make a space called Farm with these", "Farm"),
                           ("এগুলো ফার্ম নামে একটা স্পেসে রাখো", "ফার্ম"), ("এগুলা Farm স্পেসে রাখো।", "Farm"), ("egula farm name ekta space e rakho", "Farm"),
                           ("ফার্ম নামে একটা নতুন স্পেস বানাও", "ফার্ম")):
            r = U(said)
            self.assertEqual((r.get("command"), r.get("name")), ("space", name), said)
        for said in ("a space ship", "an astronaut in space", "put the cup in a box", "a space called home, the poster", "red things in space", "these two in the living space"):
            self.assertIsNone(U(said).get("command"), said)

    def test_corrections(self):
        for said in ("no, the blue one", "no the blue one", "actually it was blue", "না, নীল"):
            r = U(said)
            self.assertTrue(r.get("instead"), said)
            self.assertEqual((r["soft"].get("color") or r["color"], r["without"]), ("blue", None), said)
        self.assertNotIn("instead", U("no people, a beach"))

    def test_said_about_a_file(self):
        for said in ("a stop sign", "a clear sky", "the back of a car", "a done deal poster"):
            self.assertIsNone(U(said).get("command"), said)


class Bangla(unittest.TestCase):
    def test_the_red_file(self):
        for said in ("আমি 10 মিনিট আগে রেড কালারে একটা ফাইলে কাজ করতেছিলাম", "১০ মিনিট আগে লাল রঙের ফাইলে কাজ করছিলাম",
                     "10 minute age ami ekta lal color er file niye kaj kortechilam"):
            r = U(said)
            self.assertEqual((r["text"], r["color"], r["soft"].get("touch")), ("", "red", "worked"), said)
            near, far = ages(r)
            self.assertTrue(near < 10 * MIN < far < HOUR, said)

    def test_the_cartoon(self):
        r = U("আমি একটা কার্টুনে কাজ করতেছিলাম 2 মাস আগে, সেটা ছিল প্যাস্টেল কালার")
        self.assertEqual((r["text"], r["soft"]["moods"]), ("a cartoon", ["pastel"]))
        near, far = ages(r)
        self.assertTrue(near < 60 * DAY < far)

    def test_words_under_their_endings(self):
        self.assertEqual(bangla.to_english("গাছের নিচে গরুগুলো")[0], "under tree cow")
        self.assertIn("last week", bangla.to_english("গত সপ্তাহের ছবি")[0])
        self.assertIn("yesterday", bangla.to_english("গতকাল")[0])

    def test_english_is_left_alone(self):
        for said in ("my age is 10", "a man in a red car", "lal bagh fort", "the band at noon", "harry at the wedding", "math homework", "a cat on a chair",
                     "rangpur", "neon sign", "what a nice short dress", "two toys in a box"):
            self.assertEqual(bangla.to_english(said), (said, False))

    def test_bangla_in_latin_letters_however_it_is_spelled(self):
        for spellings, english in (("nodi nadi nodite nodir", "river"), ("mohila mohilaa", "woman"), ("biral birale", "cat"), ("ful phul", "flowers"),
                                   ("nouka nauka noukay", "boat"), ("brishti bristi", "rain"), ("ghora ghorar", "horse"), ("khabar khabarer", "food")):
            for said in spellings.split():
                self.assertEqual(bangla.to_english(said), (english, True), said)
        for said, english in (("pastel color chilo", "pastel colour"), ("ekta cartoon", "a cartoon"), ("am gach", "mango tree"), ("rater shohor", "night city"), ("ekjon lok nachche", "one person dancing"),
                              ("dariwala buro lok", "old man with a beard"), ("cartoon choritro", "cartoon character"), ("a gari near the river", "a car near the river")):
            self.assertEqual(bangla.to_english(said), (english, True))

    def test_both_scripts_say_the_same(self):
        for one, other in (("মাঠে একটা গরু", "mathe ekta goru"), ("নদীতে নৌকা", "nodite nouka"), ("টেবিলে খাবার", "tebile khabar"), ("শাড়ি পরা মহিলা", "shari pora mohila")):
            self.assertEqual(bangla.to_english(one), bangla.to_english(other))

    def test_the_word_as_it_was_typed_is_kept_for_names(self):
        self.assertEqual(understand("nodite nouka", 0)["typed"], ["nodi", "nouka"])
        self.assertEqual(understand("নদীতে নৌকা", 0)["typed"], ["নদী", "নৌকা"])
        self.assertNotIn("typed", understand("a boat on a river", 0))


class Looks(unittest.TestCase):
    def measure(self, *stripes):
        from PIL import Image
        with tempfile.TemporaryDirectory() as folder:
            im = Image.new("RGB", (80, 80))
            for i, rgb in enumerate(stripes):
                im.paste(rgb, (i * 80 // len(stripes), 0, (i + 1) * 80 // len(stripes), 80))
            path = Path(folder) / "x.png"
            im.save(path)
            row = looks.row(looks.measure(path))
        return {m: float(looks.fit(row, m)[0]) for m in looks.LABEL}

    def test_moods(self):
        soft = self.measure((250, 205, 215), (200, 225, 250), (215, 240, 210))
        loud = self.measure((255, 0, 200), (0, 255, 60), (20, 20, 25))
        night = self.measure((12, 14, 25), (30, 20, 24), (4, 4, 4))
        grey = self.measure((20, 20, 20), (240, 240, 240), (128, 128, 128))
        self.assertGreater(soft["pastel"], 0.8)
        self.assertLess(max(loud["pastel"], night["pastel"], grey["pastel"]), 0.1)
        self.assertGreater(loud["neon"], 0.8)
        self.assertGreater(night["dark"], 0.9)
        self.assertGreater(grey["bw"], 0.9)
        self.assertLess(soft["bw"], 0.1)

    def test_a_picture_that_was_never_measured_fits_nothing(self):
        self.assertEqual([float(looks.fit(looks.row(None), m)[0]) for m in looks.LABEL], [0] * len(looks.LABEL))


class Fit(unittest.TestCase):
    def test_time_falls_off_by_proportion(self):
        near = lambda age, a, b: float(recall.time_fit(np.array([NOW - age]), NOW - a, NOW - b, NOW)[0])
        self.assertGreater(near(10 * MIN, 18 * MIN, 4 * MIN), 0.9)
        self.assertLess(near(DAY, 18 * MIN, 4 * MIN), 0.01)
        self.assertGreater(near(91 * DAY, 90 * DAY, 60 * DAY), 0.7)                  # one day late hardly matters after three months
        self.assertEqual(float(recall.time_fit(np.array([0.0]), NOW - DAY, NOW, NOW)[0]), 0)

    def test_a_rare_match_says_more_than_a_common_one(self):
        rare, common = np.zeros(1000), np.ones(1000)
        rare[3] = 1; common[500:] = 0
        self.assertGreater(recall._points(rare, 0.9, None)[3], recall._points(common, 0.9, None)[3] + 5)
        self.assertGreater(recall._points(rare, 0.9, None)[0], -4)                  # a clue that does not fit never rules a file out


def link(path: str) -> bytes:
    """A Windows shortcut to a local file, as small as the format allows."""
    name = path.encode("latin-1") + b"\0"
    volume = struct.pack("<4I", 17, 3, 0, 16) + b"\0"
    header = 28
    info = struct.pack("<7I", header + len(volume) + len(name) + 1, header, 1, header, header + len(volume), 0, header + len(volume) + len(name)) + volume + name + b"\0"
    return struct.pack("<I16xI", 76, 2)[:4] + b"\0" * 16 + struct.pack("<I", 2) + b"\0" * 52 + info


@unittest.skipUnless("tmp" in str(db.DATA_DIR).lower(), "needs its own empty data folder")
class Search(unittest.TestCase):
    """Five pictures; the words fit all of them equally, so only the other clues can decide."""

    def setUp(self):
        db.init()
        c = db.conn()
        c.execute("DELETE FROM files"); c.execute("DELETE FROM roots")
        opened._table(); c.execute("DELETE FROM opened")
        c.execute("INSERT INTO roots(id, path, added) VALUES(1, 'C:/lib', 0)")
        soft = json.dumps(dict(zip(looks.PARTS, (85, 25, .9, 0, 0, 0, .5, 0, .4, .4))))
        hard = json.dumps(dict(zip(looks.PARTS, (20, 10, 0, 0, 0, .9, 0, .5, .1, .1))))
        rows = [(1, 9 * MIN, "red", hard), (2, 11 * MIN, "blue", hard), (3, 60 * DAY, "pink", soft), (4, 61 * DAY, "black", hard), (5, 400 * DAY, "red", hard)]
        for fid, age, colour, look in rows:
            c.execute("INSERT INTO files(id,root_id,path,parent,name,ext,kind,size,mtime,taken,pal,look,status) VALUES(?,1,?,'c:\\lib',?,'.jpg','image',9,?,0,?,?,'done')",
                      (fid, f"C:\\lib\\{fid}.jpg", f"{fid}.jpg", NOW - age, json.dumps({colour: 0.6, "white": 0.4}), look))
        c.commit()
        vec = np.ones(768, np.float32) / np.sqrt(768)
        for target, name, value in ((main.indexer, "matrix", lambda: (np.arange(1, 6), np.vstack([vec] * 5))), (main.embedder, "embed_query", lambda text: vec),
                                    (opened, "use_windows", False), (opened, "_looked", 0.0)):
            p = patch.object(target, name, value); p.start(); self.addCleanup(p.stop)

    def ask(self, q, **more):
        return main.search({"qs": [q], "contextual": True, "now": NOW, "utc_offset_min": 0, **more})

    def test_ten_minutes_ago_in_red(self):
        for q in ("10 minutes ago I was working on a file in red colour", "10 মিনিট আগে রেড কালারে একটা ফাইলে কাজ করতেছিলাম"):
            r = self.ask(q)
            self.assertEqual(r["files"][0]["id"], 1, q)
            self.assertEqual(r["files"][0]["why"], ["9 minutes ago", "Red"], q)
            self.assertEqual([c["value"] for c in r["understood"]], ["10 minutes ago", "Red"], q)

    def test_the_pastel_cartoon(self):
        r = self.ask("2 months ago a cartoon in pastel colours")
        self.assertEqual(r["files"][0]["id"], 3)
        self.assertEqual(len(r["files"]), 5)                      # clues rank, they never throw anything out

    def test_a_sound_that_is_a_little_like_everything_does_not_win(self):
        # File 6 is a jingle: closer to this question than the picture that shows it, because it is close to every question.
        def unit(*at):
            v = np.zeros(768, np.float32); v[list(at)] = 1
            return v / np.linalg.norm(v)
        asked, common = unit(0, 1), unit(1)
        mat = np.vstack([unit(2)] * 3 + [unit(3), unit(0, 1, 4), unit(1, 0, 1)])
        c = db.conn()
        c.execute("INSERT INTO files(id,root_id,path,parent,name,ext,kind,size,mtime,status) VALUES(6,1,'C:\\lib\\6.wav','c:\\lib','6.wav','.wav','audio',9,?,'done')", (NOW - 60 * DAY,))
        c.commit()
        mat[5] = 0.97 * unit(1) + 0.24 * unit(0)
        mat[4] = 0.60 * unit(0) + 0.35 * unit(1) + 0.7 * unit(4)
        with patch.object(main.indexer, "matrix", lambda: (np.arange(1, 7), mat)), patch.object(main.embedder, "embed_query", lambda text: asked):
            with patch.object(main.tags_mod, "common", lambda: None):
                self.assertEqual(self.ask("a cartoon")["files"][0]["id"], 6)                      # how it was
            with patch.object(main.tags_mod, "common", lambda: common):
                self.assertEqual(self.ask("a cartoon")["files"][0]["id"], 5)
        # A sound has no colours: asked for a look, it counts less than a picture that does not have that look either.
        clues = recall.Clues(main._recall_library(), {"moods": ["pastel"]}, set(), NOW)
        self.assertLess(clues.points[clues.where(np.array([6]))[0]], clues.points[clues.where(np.array([4]))[0]] - 5)

    def test_a_clue_can_be_taken_back(self):
        self.assertEqual(self.ask("2 months ago, red")["files"][0]["why"][0], "2 months ago")
        r = self.ask("the red one from 14 months ago", ignore=["color|the red one from 14 months ago", "date|some other question"])
        self.assertEqual([c["key"] for c in r["understood"]], ["date"])
        self.assertEqual(r["files"][0]["id"], 5)

    def test_an_answer_while_the_model_is_loading(self):
        db.conn().execute("UPDATE files SET name='harbour cat.jpg', path='C:\\lib\\harbour cat.jpg' WHERE id IN (4)"); db.conn().commit()
        with patch.object(main.embedder, "loaded", lambda: False), patch.object(main.embedder, "embed_query", lambda text: self.fail("the model is not there yet")):
            r = self.ask("the cats at the harbour, 2 months ago", first=True)
            self.assertTrue(r["waiting"])
            self.assertEqual((r["files"][0]["id"], r["files"][0]["why"]), (4, ["2 months ago", "In the name"]))
            self.assertEqual([f["id"] for f in self.ask("a cat", first=True)["files"]], [4])
            self.assertEqual(self.ask("100% giraffe_", first=True)["files"], [])
            self.assertNotIn("waiting", self.ask("the red one from 10 minutes ago", first=True))          # needs no model at all
        self.assertNotIn("waiting", self.ask("a cat 2 months ago", first=True) if main.embedder.loaded() else {})

    def test_thoughts_add_up(self):
        r = self.ask("2 months ago", qs=["2 months ago", "it was pastel", "with some pink"])
        self.assertEqual(r["files"][0]["id"], 3)
        self.assertEqual([(c["key"], c["q"]) for c in r["understood"]], [("date", 0), ("mood", 1), ("color", 2)])

    def test_a_correction_takes_the_place_of_the_first_guess(self):
        r = self.ask("", qs=["10 minutes ago, a red one", "no, the blue one"])
        self.assertEqual([c["value"] for c in r["understood"]], ["10 minutes ago", "Blue"])
        self.assertEqual(r["files"][0]["id"], 2)
        r = self.ask("", qs=["2 months ago", "pastel", "no wait, it was dark"])
        self.assertEqual([c["value"] for c in r["understood"]], ["About 2 months ago", "Dark"])
        r = self.ask("", qs=["the red one from today", "maybe 2 months ago"])
        self.assertEqual([c["value"] for c in r["understood"]], ["Red", "About 2 months ago"])

    def test_the_narrower_time_is_kept(self):
        r = self.ask("", qs=["10 minutes ago", "it was today"])
        self.assertEqual([c["value"] for c in r["understood"]], ["10 minutes ago"])

    def test_windows_history_requires_an_opt_in(self):
        with patch.object(opened, "use_windows", None), patch.object(opened, "db") as stub:
            stub.conn.return_value.execute.return_value.fetchone.return_value = None
            self.assertFalse(opened._windows_allowed())

    def test_the_windows_list_can_be_left_out(self):
        self.addCleanup(main.set_prefs, {"windows_recent": True})
        self.assertFalse(main.set_prefs({"windows_recent": False})["windows_recent"])
        opened.use_windows = None                                 # as after a restart
        self.assertFalse(opened._windows_allowed())

    def test_an_opened_file_counts_as_worked_on(self):
        with patch.object(opened.time, "time", lambda: NOW - 12 * MIN):
            opened.note(5)                                        # an old picture, looked at 12 minutes ago
        r = self.ask("the red file I was working on 12 minutes ago")
        self.assertEqual({f["id"] for f in r["files"][:2]}, {1, 5})

    def test_windows_recent_files(self):
        with tempfile.TemporaryDirectory() as folder:
            shortcut = Path(folder) / "4.jpg.lnk"
            shortcut.write_bytes(link("C:\\lib\\4.jpg"))
            os.utime(shortcut, (NOW - 5 * MIN, NOW - 5 * MIN))
            (Path(folder) / "broken.lnk").write_bytes(b"L\0\0\0 nothing useful")
            with patch.object(opened, "use_windows", True), patch.object(opened, "recent_folder", lambda: Path(folder)), patch.object(opened, "_looked", 0.0):
                self.assertEqual(opened.times(), {4: NOW - 5 * MIN})

    def test_changes_are_picked_up(self):
        main._recall_library()
        db.conn().execute("UPDATE files SET mtime=? WHERE id=4", (NOW - 10 * MIN,)); db.conn().execute("DELETE FROM files WHERE id=2"); db.conn().commit()
        lib = main._recall_library()
        self.assertEqual(lib.ids.tolist(), [1, 3, 4, 5])
        self.assertEqual(lib.mtime.tolist(), [NOW - 9 * MIN, NOW - 60 * DAY, NOW - 10 * MIN, NOW - 400 * DAY])


class Shortcuts(unittest.TestCase):
    def test_target(self):
        self.assertEqual(opened.link_target(link("D:\\a\\b c.png")), "D:\\a\\b c.png")
        self.assertIsNone(opened.link_target(b""))
        self.assertIsNone(opened.link_target(b"MZ" + b"\0" * 200))


class Families(unittest.TestCase):
    def test_every_named_colour_is_a_real_one(self):
        keys = {k for k, _, _ in colors.SWATCHES}
        self.assertEqual(set(recall.FAMILY), keys)
        self.assertTrue(all(set(v) <= keys for v in recall.FAMILY.values()))


if __name__ == "__main__":
    unittest.main()

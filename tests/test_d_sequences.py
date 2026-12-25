import json
import os
import tempfile
import shutil
import subprocess
import unittest
from pathlib import Path
from unittest.mock import patch

_tmp = tempfile.mkdtemp()
os.environ.setdefault("FILEMIND_DATA", _tmp)

from PIL import Image  # noqa: E402

from app import db, indexer, main, sequences  # noqa: E402


def names(prefix, a, b, pad=4, ext=".png", sep="_", skip=()):
    return [f"{prefix}{sep}{i:0{pad}d}{ext}" for i in range(a, b + 1) if i not in skip]


class DetectTests(unittest.TestCase):
    def test_padded_sequence_is_found_with_its_gaps(self):
        found = sequences.detect(names("render", 1, 100, skip=(40, 41)) + ["notes.txt"])
        self.assertEqual(len(found), 1)
        g = found[0]
        self.assertEqual((g["prefix"], g["sep"], g["pad"], g["first"], g["last"], g["count"]), ("render", "_", 4, 1, 100, 98))
        self.assertEqual(g["missing"], [40, 41])
        self.assertEqual(sequences.pattern(g), "render_####.png")

    @unittest.skipUnless(shutil.which("ffmpeg") and shutil.which("ffprobe"), "requires FFmpeg")
    def test_preview_holds_gaps_without_adding_frames(self):
        with tempfile.TemporaryDirectory() as tmp, patch.object(sequences, "PROXY_DIR", Path(tmp)):
            files = names("shot", 1, 120, skip=(7, 8, 10, 40, 90))
            for name in files:
                Image.new("RGB", (64, 48), "red").save(Path(tmp) / name)
            seq, = sequences.detect(files)
            seq["dir"] = tmp
            for fps in (23.976, 24, 25, 30, 60):
                with self.subTest(fps=fps):
                    proxy = sequences.build_proxy(seq, fps)
                    data = subprocess.check_output(["ffprobe", "-v", "error", "-show_entries",
                                                    "stream=nb_frames,duration", "-of", "json", str(proxy)])
                    stream = json.loads(data)["streams"][0]
                    self.assertEqual(int(stream["nb_frames"]), 120)
                    self.assertAlmostEqual(float(stream["duration"]), 120 / fps, delta=0.001)

    def test_large_render_keeps_every_gap_and_limits_summary(self):
        files = names("pass", 1, 4000, skip=set(range(100, 701)))
        seq, = sequences.detect(files)
        seq["dir"] = "renders"
        self.assertEqual(len(sequences.frame_paths(seq)), len(files))
        self.assertEqual(sequences.brief(seq, 25)["missing_frames"], list(range(100, 112)))
        self.assertEqual(sequences.span(seq), 4000)
        self.assertNotEqual(sequences.proxy_path(seq, 25), sequences.proxy_path(dict(seq, sep="."), 25))

    def test_unpadded_and_two_passes_in_one_folder(self):
        files = [f"beauty.{i}.exr" for i in range(100, 130)] + names("depth", 1, 50, pad=3)
        found = {g["prefix"]: g for g in sequences.detect(files)}
        self.assertEqual(set(found), {"beauty", "depth"})
        self.assertEqual(sequences.frame_name(found["beauty"], 101), "beauty.101.exr")

    def test_photos_screenshots_and_short_runs_are_not_sequences(self):
        self.assertEqual(sequences.detect(names("IMG", 1, 300, sep="_")), [])             # camera photos
        self.assertEqual(sequences.detect(names("Screenshot", 1, 60, sep=" ")), [])
        self.assertEqual(sequences.detect(names("frame", 1, 11)), [])                      # too few
        self.assertEqual(sequences.detect(names("page", 1, 60, pad=3, sep="-")), [])       # a comic is read, not played
        jumpy = [1, 2, 9, 10, 31, 33, 60, 61, 62, 90, 130, 131, 170, 220, 221, 300]
        self.assertEqual(sequences.detect([f"x_{i:04d}.png" for i in jumpy]), [])           # numbers all over the place
        self.assertEqual(sequences.detect([f"x_{i:04d}.png" for i in range(1, 9000, 60)]), [])      # too far apart

    def test_a_render_that_skips_frames_is_one_sequence_with_nothing_missing(self):
        # Blender at 24 frames a second, rendered as 10: 0, 3, 5, 8, 10, 12, 15...
        rendered = [int(i * 2.4 + 0.5) for i in range(231)]
        for files in ([f"{n:04d}.png" for n in rendered], [f"p{n}.jpg" for n in rendered]):
            seq, = sequences.detect(files)
            seq["dir"] = "x"
            self.assertEqual((seq["first"], seq["last"], seq["count"], seq["missing_count"]), (0, 552, 231, 0))
            self.assertAlmostEqual(seq["step"], 2.4, delta=0.02)
            self.assertEqual([os.path.basename(p) for p in sequences.frame_paths(seq)], files)
            self.assertEqual(sequences.span(seq), 553)                # played at the speed it was made for
        self.assertEqual(sequences.detect([f"x_{i:04d}.png" for i in range(1, 200, 5)])[0]["step"], 5)

    def test_the_layer_of_a_blender_render_is_read_from_its_header(self):
        def exr(*channels):
            body = b"".join(c.encode() + b"\0" + bytes(16) for c in channels) + b"\0"
            path = Path(tempfile.mkdtemp()) / "0001.exr"
            path.write_bytes(b"\x76\x2f\x31\x01\x02\x14\0\0" + b"channels\0chlist\0" + len(body).to_bytes(4, "little") + body)
            return str(path)
        blender = exr("ViewLayer.Combined.A", "ViewLayer.Combined.B", "ViewLayer.Combined.G", "ViewLayer.Combined.R",
                      "ViewLayer.Depth.Z", "ViewLayer.AO.B", "ViewLayer.AO.G", "ViewLayer.AO.R")
        self.assertEqual(sequences.exr_layer(blender)[:2], ["-layer", "ViewLayer.Combined"])
        self.assertEqual(sequences.exr_layer(exr("A", "B", "G", "R")), [])          # ordinary: ffmpeg needs no help
        self.assertEqual(sequences.exr_layer(exr("ViewLayer.Depth.Z")), [])
        self.assertEqual(sequences.exr_layer("missing.exr"), [])
        self.assertEqual(sequences.exr_layer("frame.png"), [])

    def test_plain_numbers_and_short_runs_have_to_look_alike(self):
        with tempfile.TemporaryDirectory() as tmp:
            for i in range(1, 21):
                Image.new("RGB", (64, 48), (60 + i, 90, 120)).save(Path(tmp) / f"swing{i}.png")        # drifts slowly
                Image.new("RGB", (64, 48), (i * 97 % 255, i * 53 % 255, i * 29 % 255)).save(Path(tmp) / f"idea{i}.png")
            found = {s["prefix"]: dict(s, dir=tmp) for s in sequences.detect(os.listdir(tmp))}
            self.assertEqual(set(found), {"swing", "idea"})
            self.assertTrue(sequences.verify(found["swing"]))
            self.assertFalse(sequences.verify(found["idea"]))
            with patch.object(sequences, "_look_alike") as look:
                self.assertFalse(sequences.verify(found["idea"]))      # remembered
                self.assertTrue(sequences.verify(found["swing"], known=True))
                look.assert_not_called()


@unittest.skipUnless(os.path.samefile(db.DATA_DIR, os.environ["FILEMIND_DATA"]) and "tmp" in str(db.DATA_DIR).lower(), "needs its own empty data folder")
class ScanTests(unittest.TestCase):
    def setUp(self):
        db.init()
        self.c = db.conn()
        for t in ("files", "roots"):
            self.c.execute(f"DELETE FROM {t}")
        self.c.execute("INSERT INTO roots(id, path, added) VALUES(1, 'x', 0)")
        self.c.commit()
        self.dir = Path(tempfile.mkdtemp())
        for n in names("shot", 1, 30):
            Image.new("RGB", (64, 48), "red").save(self.dir / n)
        Image.new("RGB", (64, 48), "blue").save(self.dir / "lonely.png")
        (self.dir / "lonely.png").write_bytes((self.dir / "lonely.png").read_bytes() + b"0" * 5000)

    def test_scan_collapses_frames_into_one_row_and_a_new_frame_triggers_a_reread(self):
        indexer.scan(1, str(self.dir))
        rows = self.c.execute("SELECT * FROM files ORDER BY name").fetchall()
        self.assertEqual([r["name"] for r in rows], ["lonely.png", "shot_####.png"])
        seq = rows[1]
        self.assertEqual((seq["kind"], seq["codec"], seq["width"], seq["height"]), ("video", "sequence", 64, 48))
        self.assertTrue(seq["path"].endswith("shot_0001.png"))
        self.c.execute("UPDATE files SET status='done' WHERE id=?", (seq["id"],)); self.c.commit()
        indexer.scan(1, str(self.dir))
        self.assertEqual(self.c.execute("SELECT status FROM files WHERE id=?", (seq["id"],)).fetchone()[0], "done")     # unchanged
        Image.new("RGB", (64, 48), "red").save(self.dir / "shot_0031.png")
        indexer.scan(1, str(self.dir))
        self.assertEqual(self.c.execute("SELECT status FROM files WHERE id=?", (seq["id"],)).fetchone()[0], "pending")
        self.assertEqual(json.loads(self.c.execute("SELECT seq_json FROM files WHERE id=?", (seq["id"],)).fetchone()[0])["count"], 31)

    def test_frames_listed_one_by_one_become_one_item_and_keep_their_marks(self):
        folder = Path(tempfile.mkdtemp())
        for i in range(1, 15):
            Image.new("RGB", (640, 480), (100, 80 + i, 60)).save(folder / f"pass_{i:04d}.bmp")
        with patch.object(sequences, "detect", return_value=[]):       # as an older version listed them
            indexer.scan(1, str(folder))
        self.c.execute("UPDATE files SET status='done'")
        rows = {r["name"]: r["id"] for r in self.c.execute("SELECT id, name FROM files")}
        self.assertEqual(len(rows), 14)
        self.c.execute("INSERT INTO file_labels(file_id, label) VALUES(?, 'green')", (rows["pass_0007.bmp"],))
        self.c.execute("INSERT INTO file_tags(file_id, tag) VALUES(?, 'Favourites')", (rows["pass_0009.bmp"],))
        self.c.execute("INSERT INTO project_files(project_id, file_id) VALUES(5, ?)", (rows["pass_0010.bmp"],))
        self.c.commit()
        indexer.scan(1, str(folder))
        seq, = self.c.execute("SELECT * FROM files").fetchall()
        self.assertEqual((seq["id"], seq["name"], seq["kind"]), (rows["pass_0001.bmp"], "pass_####.bmp", "video"))
        self.assertEqual(json.loads(seq["seq_json"])["count"], 14)
        self.assertNotIn("check", json.loads(seq["seq_json"]))
        for table, column, value in (("file_labels", "label", "green"), ("file_tags", "tag", "Favourites"), ("project_files", "project_id", 5)):
            self.assertEqual([tuple(r) for r in self.c.execute(f"SELECT file_id, {column} FROM {table}")], [(seq["id"], value)])
            self.c.execute(f"DELETE FROM {table}")
        self.c.commit()

    def test_numbered_pictures_that_are_no_animation_are_only_looked_at_once(self):
        folder = Path(tempfile.mkdtemp())
        for i in range(1, 15):
            Image.new("RGB", (640, 480), (250 * (i % 2), 40, 200 * (i % 3 == 0))).save(folder / f"photo_{i:04d}.bmp")
        info, = sequences.detect(sorted(p.name for p in folder.iterdir()))
        info["dir"] = str(folder)
        self.assertFalse(sequences.verify(dict(info)))
        sequences._unlike = None                                          # File Mind was started again
        with patch.object(sequences, "_look_alike", side_effect=AssertionError("opened again")):
            self.assertFalse(sequences.verify(dict(info)))
        self.assertNotIn("photo", (sequences.DATA_DIR / "not_sequences.txt").read_text())

    def test_backfill_never_uses_first_png_as_video_metadata(self):
        from app import media_meta
        indexer.scan(1, str(self.dir))
        self.c.execute("UPDATE files SET status='done',fps=24,taken=NULL WHERE seq_json IS NOT NULL")
        self.c.commit()
        with patch.object(media_meta, "probe") as probe:
            media_meta.backfill()
            probe.assert_not_called()
        self.assertEqual(self.c.execute("SELECT fps FROM files WHERE seq_json IS NOT NULL").fetchone()[0], 24)

    def test_render_growth_preserves_rate_and_gap_timing(self):
        (self.dir / "shot_0012.png").unlink()
        indexer.scan(1, str(self.dir))
        row = self.c.execute("SELECT * FROM files WHERE seq_json IS NOT NULL").fetchone()
        self.assertAlmostEqual(row["duration"], 30 / 24)
        main.sequence_fps(row["id"], {"fps": 25})
        Image.new("RGB", (64, 48)).save(self.dir / "shot_0031.png")
        indexer.scan(1, str(self.dir))
        row = self.c.execute("SELECT * FROM files WHERE seq_json IS NOT NULL").fetchone()
        self.assertEqual(row["fps"], 25)
        self.assertAlmostEqual(row["duration"], 31 / 25)

    def test_deleting_a_sequence_trashes_every_frame(self):
        indexer.scan(1, str(self.dir))
        fid = self.c.execute("SELECT id FROM files WHERE seq_json IS NOT NULL").fetchone()[0]
        self.c.execute("UPDATE files SET status='done'"); self.c.commit()
        with patch.object(main, "send2trash", lambda paths: [os.remove(p) for p in paths]):
            main.file_actions({"action": "delete", "file_ids": [fid]})
        self.assertEqual(sorted(os.listdir(self.dir)), ["lonely.png"])
        self.assertEqual(self.c.execute("SELECT COUNT(*) FROM files WHERE seq_json IS NOT NULL").fetchone()[0], 0)

    def test_frame_with_a_different_size_means_not_a_sequence(self):
        Image.new("RGB", (10, 10), "red").save(self.dir / "shot_0015.png")
        indexer.scan(1, str(self.dir))
        self.assertEqual(self.c.execute("SELECT COUNT(*) FROM files WHERE seq_json IS NOT NULL").fetchone()[0], 1)    # samples match: still one
        for n in (1, 16, 30):
            Image.new("RGB", (10 + n, 10), "red").save(self.dir / f"shot_{n:04d}.png")
        self.c.execute("DELETE FROM files"); self.c.commit()
        indexer.scan(1, str(self.dir))
        self.assertEqual(self.c.execute("SELECT COUNT(*) FROM files WHERE seq_json IS NOT NULL").fetchone()[0], 0)    # plain pictures instead

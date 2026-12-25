import os
import tempfile
import unittest
import unittest.mock

_tmp = tempfile.mkdtemp()
os.environ.setdefault("FILEMIND_DATA", _tmp)

from app import db, main  # noqa: E402


@unittest.skipUnless(os.path.samefile(db.DATA_DIR, os.environ["FILEMIND_DATA"]) and "tmp" in str(db.DATA_DIR).lower(), "needs its own empty data folder")
class OcrTests(unittest.TestCase):
    def setUp(self):
        db.init()
        c = db.conn()
        c.execute("DELETE FROM files")
        for i, (ext, kind) in enumerate(((".png", "image"), (".jpg", "image"), (".png", "video")), 1):
            c.execute("INSERT INTO files(id, root_id, path, name, ext, kind, size, mtime, status) VALUES(?,?,?,?,?,?,?,?,?)",
                      (i, 1, f"C:/x/Screenshots/{i}{ext}" if i == 1 else f"C:/x/{i}{ext}", f"{i}{ext}", ext, kind, 9, 9, "done"))
        c.commit()
        self.gone = set()
        real = os.path.exists
        patcher = unittest.mock.patch("os.path.exists", lambda q: (str(q).startswith("C:/x/") and str(q) not in self.gone) or real(q))
        patcher.start()
        self.addCleanup(patcher.stop)

    def test_pictures_gone_from_disk_are_not_offered_and_not_asked_again(self):
        self.gone.add("C:/x/2.jpg")
        self.assertEqual([f["id"] for f in main.ocr_pending(mode="all")["files"]], [1])
        self.gone.clear()
        self.assertEqual([f["id"] for f in main.ocr_pending(mode="all")["files"]], [1])    # 2 was marked as looked-at

    def test_pending_depends_on_mode_and_a_stored_result_is_not_asked_for_again(self):
        self.assertEqual([f["id"] for f in main.ocr_pending(mode="screens")["files"]], [1])
        self.assertEqual(sorted(f["id"] for f in main.ocr_pending(mode="all")["files"]), [1, 2])
        self.assertEqual(main.ocr_pending(mode="off")["files"], [])
        main.ocr_store({"id": 1, "text": "Invoice   number\n 4711"})
        self.assertEqual([f["id"] for f in main.ocr_pending(mode="screens")["files"]], [])
        c = db.conn()
        self.assertEqual(c.execute("SELECT ocr FROM files WHERE id=1").fetchone()[0], "Invoice number 4711")
        c.execute("UPDATE files SET mtime=10 WHERE id=1"); c.commit()                      # the file changed: read again
        self.assertEqual([f["id"] for f in main.ocr_pending(mode="screens")["files"]], [1])

    def test_a_picture_with_a_real_date_is_read_once(self):
        """Dates on disk have seven digits after the point. SQLite writes fewer of them than Python: the same pictures were read for ever."""
        c = db.conn()
        c.execute("UPDATE files SET size=19433, mtime=1798162890.5269396 WHERE id=1")
        c.execute("UPDATE files SET size=235036, mtime=1784282509.909547 WHERE id=2"); c.commit()
        main.ocr_store({"read": [{"id": 1, "text": ""}, {"id": 2, "text": "Hello there"}, {"id": 99, "text": "deleted meanwhile"}]})
        self.assertEqual(main.ocr_pending(mode="all")["files"], [])
        c.execute("UPDATE files SET ocr_key=(size || ':' || mtime)"); c.commit()             # as marked by an earlier version
        self.assertEqual(main.ocr_pending(mode="all")["files"], [])
        c.execute("UPDATE files SET mtime=mtime+0.02 WHERE id=2"); c.commit()                # written again
        self.assertEqual([f["id"] for f in main.ocr_pending(mode="all")["files"]], [2])

    def test_words_in_the_picture_are_found(self):
        main.ocr_store({"id": 2, "text": "Quarterly report totals"})
        self.assertEqual(main._ocr_matches(["quarterly", "report"]), [2])
        self.assertEqual(main._ocr_matches(["quarterly", "missing"]), [])
        self.assertEqual(main._ocr_matches(["port"]), [])                                             # a piece of "report" is not a word
        self.assertEqual(main._ocr_matches(["ab"]), [])                                     # too short to mean anything

    def test_media_only_leaves_out_text_and_sound(self):
        c = db.conn()
        for i, (ext, kind) in enumerate(((".txt", "text"), (".mp3", "audio")), 10):
            c.execute("INSERT INTO files(id, root_id, path, name, ext, kind, size, mtime, status) VALUES(?,?,?,?,?,?,?,?,?)",
                      (i, 1, f"C:/x/{i}{ext}", f"{i}{ext}", ext, kind, 9, 9, "done"))
        c.commit()
        everything = set(main.files(ids_only=True)["ids"])
        media = set(main.files(ids_only=True, media=True)["ids"])
        self.assertTrue({10, 11} <= everything)
        self.assertEqual(media & {10, 11}, set())
        self.assertTrue({1, 2, 3} <= media)

import io
import os
import struct
import tempfile
import unittest
import zlib
from pathlib import Path
from unittest.mock import patch

from PIL import Image

from app import db, indexer, keywords, main

OLD = ('<?xpacket begin="" id="W5M0MpCehiHzreSzNTczkc9d"?><x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">'
       '<rdf:Description rdf:about="uuid:7" xmlns:xmp="http://ns.adobe.com/xap/1.0/" xmp:Rating="4"%s</rdf:RDF></x:xmpmeta><?xpacket end="w"?>')
WITH = OLD % ' xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:subject><rdf:Bag><rdf:li>Sea &amp; sky</rdf:li><rdf:li>boat</rdf:li></rdf:Bag></dc:subject></rdf:Description>'


def picture(kind="JPEG", **more) -> bytes:
    out = io.BytesIO()
    im = Image.effect_noise((160, 120), 60).convert("RGB")
    im.save(out, kind, **more)
    return out.getvalue()


def segment(marker: int, body: bytes) -> bytes:
    return bytes([0xFF, marker]) + struct.pack(">H", len(body) + 2) + body


def chunk(kind: bytes, body: bytes) -> bytes:
    return struct.pack(">I", len(body)) + kind + body + struct.pack(">I", zlib.crc32(kind + body))


def words(data: bytes) -> list[str]:
    xmp = (keywords._jpeg if data[:2] == b"\xff\xd8" else keywords._png)(data)[2]
    return keywords.read(xmp) if xmp else []


class InTheFile(unittest.TestCase):
    def test_in_and_out_again(self):
        for kind in ("JPEG", "PNG"):
            data = picture(kind)
            new, added = keywords.change(data, ["নৌকা", "a < b"], [])
            self.assertEqual((words(new), added), (["নৌকা", "a < b"], ["নৌকা", "a < b"]))
            im = Image.open(io.BytesIO(new)); im.load()
            self.assertEqual(im.tobytes(), Image.open(io.BytesIO(data)).tobytes())
            start, end, _ = (keywords._jpeg if kind == "JPEG" else keywords._png)(new)
            self.assertEqual(new[:start] + new[end:], data)                      # nothing else moved or changed
            self.assertEqual(words(keywords.change(new, [], ["a < b"])[0]), ["নৌকা"])
            self.assertIs(keywords.change(new, ["নৌকা"], [])[0], new)               # already there: not written again

    def test_what_was_in_the_block_stays(self):
        head = picture()
        data = head[:2] + segment(0xE1, keywords._XAP + WITH.encode()) + head[2:]
        new, added = keywords.change(data, ["Boat", "night"], [])
        self.assertEqual((words(new), added), (["Sea & sky", "boat", "night"], ["night"]))
        self.assertIn(b'xmp:Rating="4"', new)
        empty = WITH[:WITH.index("<rdf:Bag>")] + "<rdf:Bag/>" + WITH[WITH.index("</dc:subject>"):]
        self.assertEqual(words(keywords.change(head[:2] + segment(0xE1, keywords._XAP + empty.encode()) + head[2:], ["night"], [])[0]), ["night"])
        new, _ = keywords.change(head[:2] + segment(0xE1, keywords._XAP + (OLD % "/>").encode()) + head[2:], ["night"], [])
        self.assertEqual(new.count(b'rdf:about="uuid:7"'), 2)                       # one file, one subject
        png = picture("PNG")
        packed = png[:33] + chunk(b"iTXt", b"XML:com.adobe.xmp\0\1\0\0\0" + zlib.compress(WITH.encode())) + png[33:]
        self.assertEqual(words(keywords.change(packed, ["night"], [])[0]), ["Sea & sky", "boat", "night"])

    def test_the_block_goes_behind_the_camera_data(self):
        exif = Image.Exif(); exif[0x010F] = "Camera"
        new, _ = keywords.change(picture(exif=exif), ["night"], [])
        self.assertEqual(Image.open(io.BytesIO(new)).getexif()[0x010F], "Camera")
        self.assertLess(new.index(b"Exif\0"), new.index(keywords._XAP))

    def test_left_alone(self):
        jpg, png = picture(), picture("PNG")
        xmp = segment(0xE1, keywords._XAP + WITH.encode())
        for data in (jpg[:2] + segment(0xEB, b"JP\0\1\0\0\0\1\0\0\0\x20jumb") + jpg[2:], png[:33] + chunk(b"caBX", b"x") + png[33:],          # signed
                     jpg[:2] + segment(0xE2, b"MPF\0II") + xmp + jpg[2:], jpg[:2] + xmp + xmp + jpg[2:],                                 # places that would shift, two blocks
                     jpg[:2] + segment(0xE1, keywords._XAP + b"<x") + jpg[2:], jpg[:10], png[:200], b"GIF89a", b"",
                     jpg[:2] + segment(0xE1, keywords._XAP + b"<!DOCTYPE a>" + WITH.encode()) + jpg[2:],
                     jpg[:2] + segment(0xE1, keywords._XAP + WITH.replace("dc:", "me:").replace(":dc", ":me").encode()) + jpg[2:]):
            with self.assertRaises(keywords.Skip):
                keywords.change(data, ["night"], [])
        with self.assertRaises(keywords.Skip):
            keywords.change(jpg, [f"{i:040}" for i in range(1500)], [])


class KeepingUp(unittest.TestCase):
    def setUp(self):
        db.init()
        self.dir = Path(tempfile.mkdtemp())
        c = db.conn()
        for t in ("files", "file_tags", "tags", "file_keywords"):
            c.execute(f"DELETE FROM {t}")
        for i, (name, kind) in enumerate((("1.jpg", "JPEG"), ("2.png", "PNG"), ("3.webp", "WEBP")), 1):
            p = self.dir / name
            p.write_bytes(picture(kind)); os.utime(p, (1700000000.123, 1700000000.123))
            st = p.stat()
            c.execute("INSERT INTO files(id,root_id,path,name,ext,kind,size,mtime,status,ocr_key) VALUES(?,1,?,?,?,'image',?,?,'done',?)",
                      (i, str(p), name, p.suffix, st.st_size, st.st_mtime, f"{st.st_size}:{st.st_mtime}"))
        c.commit(); main._forget_metadata(); main.undo_mod.clear()
        p = patch.object(keywords, "kick", lambda: None); p.start(); self.addCleanup(p.stop)
        self.addCleanup(keywords.switch, False)

    def words(self, name="1.jpg"):
        return words((self.dir / name).read_bytes())

    def test_off_until_asked_for(self):
        before = (self.dir / "1.jpg").read_bytes()
        main.tags_apply({"ids": [1], "add": ["night"]}); keywords.sync()
        self.assertEqual((self.dir / "1.jpg").read_bytes(), before)
        self.assertEqual(main.tags_in_files(), {"on": False, "written": 0, "skipped": 0, "waiting": 0})
        self.assertEqual(main.set_tags_in_files({"on": True})["waiting"], 1)
        keywords.sync(); self.assertEqual(self.words(), ["night"])                   # tags from before count too

    def test_the_files_follow_the_tags(self):
        keywords.switch(True)
        main.tags_apply({"ids": [1, 2, 3], "add": ["night", "boat"]}); main.tags_apply({"ids": [1], "add": [main.FAVOURITE]})
        self.assertEqual(keywords.sync(), 0)
        self.assertEqual((self.words(), self.words("2.png")), (["boat", "night"], ["boat", "night"]))
        self.assertEqual([p.name for p in sorted(self.dir.iterdir())], ["1.jpg", "2.png", "3.webp"])     # nothing left beside them
        for r in db.conn().execute("SELECT path, size, mtime, ocr_key FROM files WHERE id<3"):
            st = os.stat(r["path"])
            self.assertEqual((r["size"], r["mtime"], r["ocr_key"]), (st.st_size, st.st_mtime, f"{st.st_size}:{st.st_mtime}"))     # not read again
            self.assertAlmostEqual(st.st_mtime, 1700000000.123, 3)
        main.tags_define({"name": "night", "rename": "evening"}); keywords.sync()
        self.assertEqual(self.words(), ["boat", "evening"])
        main.undo_run({}); main.undo_run({}); keywords.sync()
        self.assertNotIn("boat", self.words())
        self.assertEqual(keywords._todo(db.conn()), [])

    @unittest.skipUnless(os.name == "nt", "Windows keeps this note")
    def test_where_it_came_from_and_when_stay(self):
        p = str(self.dir / "1.jpg")
        with open(p + ":Zone.Identifier", "w") as f:
            f.write("[ZoneTransfer]")
        os.utime(p, ns=(10**18, 10**18))
        keywords.write(p, ["night"], [])
        self.assertEqual((os.stat(p).st_mtime_ns, Path(p + ":Zone.Identifier").read_bytes()), (10**18, b"[ZoneTransfer]"))

    def test_a_keyword_from_elsewhere_is_never_taken_out(self):
        p = self.dir / "1.jpg"
        p.write_bytes(keywords.change(p.read_bytes(), ["boat"], [])[0])
        keywords.switch(True)
        main.tags_apply({"ids": [1], "add": ["boat", "night"]}); keywords.sync()
        main.tags_apply({"ids": [1], "remove": ["boat", "night"]}); keywords.sync()
        self.assertEqual(self.words(), ["boat"])

    def test_a_file_in_use_waits_and_an_odd_one_is_counted(self):
        keywords.switch(True)
        (self.dir / "2.png").write_bytes(b"not a picture")
        main.tags_apply({"ids": [1, 2], "add": ["night"]})
        with patch.object(keywords, "_replace", side_effect=PermissionError):
            self.assertEqual(keywords.sync(), 1)
        self.assertEqual((self.words(), len(list(self.dir.iterdir()))), ([], 3))
        self.assertEqual(main.tags_in_files(), {"on": True, "written": 0, "skipped": 1, "waiting": 1})
        self.assertEqual(keywords.sync(), 0); self.assertEqual(self.words(), ["night"])
        indexer.drop_files(db.conn(), "id=1")
        self.assertEqual(db.conn().execute("SELECT COUNT(*) FROM file_keywords WHERE file_id=1").fetchone()[0], 0)


if __name__ == "__main__":
    unittest.main()

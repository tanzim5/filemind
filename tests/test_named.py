"""Words of the question in a file's own name or its folders."""
import os
import tempfile
import unittest

os.environ.setdefault("FILEMIND_DATA", tempfile.mkdtemp())

import numpy as np  # noqa: E402

from app import db, named  # noqa: E402

FILES = {1: r"C:\Work\Tea Stall\final_cat.png", 2: r"C:\Work\Tea Stall\location 3.png", 3: r"C:\Pics\TeaStall_v2 (1).png", 4: r"C:\Pics\nouka.jpg",
         5: r"C:\Pics\cartoons\hero.png", 6: r"C:\Pics\নদী ও নৌকা.png", 7: r"C:\Pics\IMG_2031.jpg", 8: r"C:\Pics\cats of rome.png"}


class Words(unittest.TestCase):
    def test_split(self):
        self.assertEqual(named.split("TeaStall_v2 (1).png"), ["tea", "stall", "v", "2", "1", "png"])
        self.assertEqual(named.split("নদী ও নৌকা.png"), ["নদী", "ও", "নৌকা", "png"])
        self.assertEqual(named.words("a picture of the cat in Rome"), ["picture", "cat", "rome"])


@unittest.skipUnless("tmp" in str(db.DATA_DIR).lower(), "needs its own empty data folder")
class Matching(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        db.init()
        c = db.conn()
        c.execute("DELETE FROM files")
        for i in range(100, 400):
            c.execute("INSERT INTO files(id,root_id,path,name,ext,kind,size,mtime,status) VALUES(?,1,?,?,'.png','image',1,1,'done')", (i, rf"C:\Other\frame {i}.png", f"frame {i}.png"))
        for i, p in FILES.items():
            c.execute("INSERT INTO files(id,root_id,path,name,ext,kind,size,mtime,status) VALUES(?,1,?,?,'.png','image',1,1,'done')", (i, p, p.rsplit("\\", 1)[1]))
        c.commit()

    def best(self, *thoughts):
        m = named.match([[named.words(t)] for t in thoughts])
        return [int(i) for i in m.ids[np.argsort(-m.points, kind="stable")] if m.where([i])[0] > 0], m

    def test_whole_words_only(self):
        self.assertEqual(set(self.best("cat")[0]), {1, 8})              # not lo-cat-ion

    def test_all_words_beat_some(self):
        ids, m = self.best("tea stall final cat")
        self.assertEqual(ids[0], 1)
        self.assertEqual(self.best("img_2031")[0][0], 7)

    def test_a_folder_counts_less_than_a_name(self):
        ids, m = self.best("tea stall")
        self.assertEqual(ids[0], 3)
        self.assertEqual(set(ids), {1, 2, 3})
        self.assertEqual((m.why(3), m.why(1), m.why(4)), (["In the name"], ["In the folder name"], []))

    def test_a_word_on_every_file_says_little(self):
        common, rare = self.best("frame")[1].points.max(), self.best("nouka")[1].points.max()
        self.assertLess(common, 0.2)
        self.assertGreater(rare, 0.9)

    def test_translated_or_as_typed(self):
        m = named.match([[["boat"], ["nouka"]]])
        self.assertEqual(m.why(4), ["In the name"])
        self.assertEqual(named.match([[["boat"], ["নৌকা"]]]).why(6), ["In the name"])

    def test_nothing_said_and_files_that_come_and_go(self):
        self.assertFalse(named.match([]))
        self.assertEqual(named.match([[["zebra"]]]).where([1, 9999]).tolist(), [0, 0])
        c = db.conn()
        c.execute("INSERT INTO files(id,root_id,path,name,ext,kind,size,mtime,status) VALUES(900,1,'C:\\Pics\\zebra.png','zebra.png','.png','image',1,1,'done')"); c.commit()
        self.assertEqual(self.best("zebra")[0], [900])
        c.execute("DELETE FROM files WHERE id=900"); c.commit()
        self.assertEqual(self.best("zebra")[0], [])


if __name__ == "__main__":
    unittest.main()

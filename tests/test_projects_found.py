import os
import sqlite3
import tempfile
import unittest
from unittest.mock import patch

_tmp = tempfile.mkdtemp()
os.environ.setdefault("FILEMIND_DATA", _tmp)

import numpy as np  # noqa: E402

from app import autoprojects, db, discover, hide, main  # noqa: E402

DAY = 86400
ROOT = os.path.join("C:" + os.sep, "Users", "me", "Desktop")


def row(fid, *parts, day=100.0, kind="image"):
    path = os.path.join(ROOT, *parts)
    return {"id": fid, "path": path, "name": os.path.basename(path), "kind": kind, "mtime": day * DAY, "thumb": "x.jpg"}


def near(axis, wobble, n, seed):
    """n unit vectors close to one direction."""
    v = np.random.default_rng(seed).normal(0, wobble, (n, 64)).astype(np.float32)
    v[:, axis] += 1
    return v / np.linalg.norm(v, axis=1, keepdims=True)


class WorkFolderTests(unittest.TestCase):
    def folder(self, *parts):
        f = autoprojects.work_folder(os.path.join(ROOT, *parts), [ROOT])
        return f and os.path.relpath(f, ROOT)

    def test_the_first_folder_with_a_name_of_its_own(self):
        self.assertEqual(self.folder("Harbour Film Shots", "Daylight", "cg11", "0000.png"), "Harbour Film Shots")
        self.assertEqual(self.folder("New folder (2)", "Client Film", "a.png"), os.path.join("New folder (2)", "Client Film"))
        self.assertEqual(self.folder("hf_20260525_052551_fa34", "Walton", "a.png"), os.path.join("hf_20260525_052551_fa34", "Walton"))
        self.assertEqual(self.folder("বাংলা নববর্ষ", "a.png"), "বাংলা নববর্ষ")
        for loose in (("a.png",), ("New folder", "a.png"), ("MISC", "a.png"), ("15.12.26", "a.png"), ("Higgsfield", "a.png"),
                      ("Site", "node_modules", "logo.png"), ("Site", ".cache", "logo.png")):
            self.assertIsNone(self.folder(*loose), loose)
        self.assertIsNone(autoprojects.work_folder(os.path.join("D:" + os.sep, "x", "a.png"), [ROOT]))

    def test_titles_read_like_names(self):
        self.assertEqual(autoprojects.title_of(r"C:\x\Helio_SwitchX (2)".replace("\\", os.sep)), "Helio SwitchX")
        self.assertEqual(autoprojects.title_of(os.path.join("x", "For AI-20261219T190059Z-1-001")), "For AI")


class FindTests(unittest.TestCase):
    def library(self):
        rows = [row(i, "Orchard Film", "Avocado Field" if i % 3 else "Avacado kit", f"take_{i}.png", day=100 + i / 10) for i in range(1, 21)]
        rows += [row(i, "Orchard Film (2)", f"extra_{i}.png", day=101) for i in range(21, 24)]
        rows += [row(i, "Tax", f"receipt_{i}.pdf", day=50, kind="doc") for i in range(24, 40)]
        rows += [row(40, "download (1).png", day=101), row(41, "download (2).png", day=300), row(42, "cat.png", day=101)]
        rows += [row(i, f"Paragliding_{i}.mp4", day=200, kind="video") for i in range(50, 64)]
        rows.append(row(70, "Small", "one.png"))
        vecs = np.vstack([near(0, .02, 23, 1), near(5, .02, 16, 2), near(0, .02, 2, 3), near(9, .02, 1, 4), near(20, .02, 14, 5), near(30, .02, 1, 6)])
        return rows, (np.array([r["id"] for r in rows]), vecs)

    def test_folders_become_projects_and_loose_files_join_by_look_and_time(self):
        rows, vectors = self.library()
        found = {p["name"]: p for p in autoprojects.find(rows, vectors, [ROOT])}
        self.assertEqual(set(found), {"Orchard Film", "Tax", "Paragliding"})
        film = found["Orchard Film"]
        self.assertEqual(set(film["ids"]), set(range(1, 24)) | {40})          # with "(2)" and the look-alike; not the one made months later, not the cat
        self.assertEqual(film["ids"][0], 20)                                    # newest first
        self.assertEqual([(t, len(i)) for t, i in film["tags"]], [("avocado", 20), ("field", 14)])      # both spellings of the first
        self.assertEqual((film["by"], found["Paragliding"]["by"]), ("folder", "look"))
        self.assertEqual(len(film["cover"]), 4)
        self.assertEqual(len(set(film["cover"])), 4)
        self.assertEqual([p["name"] for p in autoprojects.find(rows, vectors, [ROOT])], ["Paragliding", "Orchard Film", "Tax"])     # last worked on first

    def test_keys_stay_the_same_as_the_library_grows(self):
        rows, (ids, mat) = self.library()
        before = {p["name"]: p["key"] for p in autoprojects.find(rows, (ids, mat), [ROOT])}
        rows.append(row(99, "Orchard Film", "new.png", day=120))
        after = {p["name"]: p["key"] for p in autoprojects.find(rows, (np.append(ids, 99), np.vstack([mat, near(0, .02, 1, 9)])), [ROOT])}
        self.assertEqual(before, after)

    def test_an_empty_or_unread_library(self):
        self.assertEqual(autoprojects.find([], (np.zeros(0, int), np.zeros((0, 1), np.float32)), [ROOT]), [])
        rows = [row(i, "Shoot", f"{i}.png") for i in range(1, 15)]
        found, = autoprojects.find(rows, (np.zeros(0, int), np.zeros((0, 1), np.float32)), [ROOT])
        self.assertEqual((found["name"], len(found["ids"]), found["cover"]), ("Shoot", 14, []))


@unittest.skipUnless(os.path.samefile(db.DATA_DIR, os.environ["FILEMIND_DATA"]) and "tmp" in str(db.DATA_DIR).lower(), "needs its own empty data folder")
class LibraryTests(unittest.TestCase):
    def setUp(self):
        db.init()
        self.c = db.conn()
        for t in ("files", "roots", "found_projects", "discover_cache"):
            self.c.execute(f"DELETE FROM {t}")
        self.c.execute("DELETE FROM meta WHERE key IN ('min_side','min_side_mode','hide')")
        self.c.execute("INSERT INTO roots(id, path, added) VALUES(1, ?, 0)", (ROOT,))
        main.indexer.invalidate() if hasattr(main.indexer, "invalidate") else None
        discover._cache.update(key=None, groups=[], ids={})
        hide.save({"show_hidden": False})
        self.addCleanup(lambda: hide.save({"min_side": 0, "textures": False, "types": [], "show_hidden": False}))

    def add(self, fid, *parts, w=2000, h=1000, kind="image", codec=None):
        r = row(fid, *parts, kind=kind)
        self.c.execute("INSERT INTO files(id,root_id,path,parent,name,ext,kind,size,mtime,status,width,height,codec) VALUES(?,1,?,?,?,?,?,1,?,'done',?,?,?)",
                       (fid, r["path"], os.path.normcase(os.path.dirname(r["path"])), r["name"], os.path.splitext(r["name"])[1].lower(), kind, r["mtime"], w, h, codec))
        self.c.commit()

    def shown(self):
        return sorted(main.files(ids_only=True, limit=1000)["ids"])

    def test_discover_offers_projects_and_the_library_opens_them(self):
        for i in range(1, 15):
            self.add(i, "Orchard", "avocado" if i < 8 else "crew", f"{i}.jpg")
        self.add(20, "loose.jpg")
        with patch.object(discover.embedder, "ready", return_value=False):
            discover.groups()
            group = next(g for g in discover.request_groups()["groups"] if g["key"].startswith("project:"))
            self.assertEqual((group["title"], group["count"]), ("Orchard", 14))
            tag = next(t for t in group["tags"] if t["title"] == "avocado")
            self.assertEqual(sorted(main.files(discover=group["key"], ids_only=True)["ids"]), list(range(1, 15)))
            self.assertEqual(sorted(main.files(discover=tag["key"], ids_only=True)["ids"]), list(range(1, 8)))
            self.assertEqual([p["title"] for p in discover.projects_of(3)], ["Orchard"])
            self.assertEqual([t["title"] for t in discover.projects_of(3)[0]["tags"]], ["avocado"])
            self.assertEqual(discover.projects_of(20), [])
            main.discover_project({"key": group["key"], "name": "Mango film"})
            self.assertEqual(discover.projects_of(3)[0]["title"], "Mango film")
            main.discover_project({"key": group["key"], "hidden": True})
            self.assertEqual(discover.projects_of(3), [])
            main.discover_project({"key": group["key"], "name": "", "hidden": False})
            again = next(g for g in discover.request_groups()["groups"] if g["key"] == group["key"])
            self.assertEqual((again["title"], again["hidden"]), ("Orchard", False))
            with self.assertRaises(Exception):
                main.discover_project({"key": tag["key"], "hidden": True})

    def test_textures_types_and_small_pictures_can_be_hidden_and_brought_back(self):
        self.add(1, "Kit", "T_Rock_BaseColor.png"); self.add(2, "Kit", "T_Rock_Normal.png"); self.add(3, "Kit", "Rock hero.png")
        self.add(4, "Kit", "textures", "bark.jpg"); self.add(5, "note.txt", kind="text", w=None, h=None); self.add(6, "icon.png", w=64, h=64)
        self.add(7, "Kit", "render_####.png", kind="video", codec="sequence")
        self.assertEqual(self.shown(), [1, 2, 3, 4, 5, 6, 7])
        main.set_prefs({"textures": True})
        self.assertEqual(self.shown(), [3, 5, 6, 7])
        self.assertEqual(main.get_prefs()["texture_count"], 3)
        main.set_prefs({"min_side": 256, "types": [".TXT", "../x"]})
        self.assertEqual(self.shown(), [3, 7])
        now = main.get_prefs()
        self.assertEqual((now["hidden"], now["types"], now["textures"]), (5, ["txt"], True))
        self.assertEqual(main.stats()["hidden"], 5)
        self.assertEqual(main.stats()["kinds"], {"image": 1, "video": 1})
        self.assertEqual(sum(d["files"] for d in main.directories()), 2)
        self.assertEqual(hide.ids(), {1, 2, 4, 5, 6})
        main.set_prefs({"types": ["png"]})
        self.assertIn(7, self.shown())                                          # a rendered animation is not "a png"
        main.set_prefs({"show_hidden": True})
        self.assertEqual(self.shown(), [1, 2, 3, 4, 5, 6, 7])
        self.assertEqual((main.stats()["hidden"] > 0, hide.ids()), (True, frozenset()))
        main.set_prefs({"show_hidden": False, "types": []})
        self.add(8, "Kit", "T_Moss_ORM.png")                                    # new files are looked at too
        self.assertNotIn(8, self.shown())
        self.c.execute("UPDATE files SET path=?, name='Moss.png' WHERE id=8", (os.path.join(ROOT, "Kit", "Moss.png"),)); self.c.commit()
        self.assertIn(8, self.shown())                                          # and renamed ones again


class TextureTests(unittest.TestCase):
    def test_maps_are_known_by_name_siblings_or_folder(self):
        yes = ["oak_basecolor_2k.png", "oak_rough_2k.png", "T_Skin_N.png", "T_Skin_ORM.png", "leaf_albedo.jpg",
               "wall-Base-Color.tif", "wall-Ambient-Occlusion.tif", "bark_diff.jpg", "bark_disp.jpg"]
        no = ["normal.png", "my favourite color.png", "face mask.png", "menu_color.jpg", "menu_mask.jpg", "mountain height.jpg", "IMG_0001.jpg", "plan_n.png"]
        self.assertEqual(hide.textures_in(os.path.join("x", "kit"), yes + no), set(yes))
        self.assertEqual(hide.textures_in(os.path.join("x", "Textures"), ["a.png"]), {"a.png"})
        self.assertEqual(hide.textures_in(os.path.join("x", "Fluid-Textures"), ["a.png"]), set())


if __name__ == "__main__":
    unittest.main()

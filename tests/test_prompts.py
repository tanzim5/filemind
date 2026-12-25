"""The prompt a generated picture carries: read, kept, searched and compared."""
import json
import os
import tempfile
import unittest
import zlib
from pathlib import Path
from unittest.mock import patch

os.environ.setdefault("FILEMIND_DATA", tempfile.mkdtemp())

from PIL import Image, PngImagePlugin  # noqa: E402

from app import db, discover, main, prompts  # noqa: E402

COMFY = {
    "3": {"class_type": "KSampler", "inputs": {"seed": 77, "positive": ["10", 0], "negative": ["7", 0], "model": ["4", 0]}},
    "4": {"class_type": "CheckpointLoaderSimple", "inputs": {"ckpt_name": "sdxl\\juniper_v9.safetensors"}},
    "6": {"class_type": "CLIPTextEncode", "inputs": {"text": ["12", 0], "clip": ["4", 1]}},
    "7": {"class_type": "CLIPTextEncode", "inputs": {"text": "blurry, low quality and a long list of other things nobody wants to see", "clip": ["4", 1]}},
    "10": {"class_type": "FluxGuidance", "inputs": {"conditioning": ["6", 0], "guidance": 3.5}},
    "12": {"class_type": "Simple String", "inputs": {"string": "a paper boat on a pond"}},
}


class Reading(unittest.TestCase):
    def setUp(self):
        self.folder = Path(tempfile.mkdtemp())

    def png(self, name="a.png", **fields):
        info = PngImagePlugin.PngInfo()
        for key, value in fields.items():
            if isinstance(value, tuple):
                info.add_itxt(key, value[0], zip=True)
            else:
                info.add_text(key, value, zip=len(value) > 2000)
        path = self.folder / name
        Image.new("RGB", (8, 8)).save(path, pnginfo=info)
        return path

    def test_comfy_follows_the_wires(self):
        found = prompts.read(self.png(prompt=json.dumps(COMFY), workflow="{}"))
        self.assertEqual((found["text"], found["model"], found["seed"], found["tool"]), ("a paper boat on a pond", "juniper_v9", "77", "ComfyUI"))
        self.assertTrue(found["negative"].startswith("blurry"))

    def test_comfy_that_wrote_a_number_that_is_no_number(self):
        self.assertEqual(prompts.read(self.png(prompt=json.dumps(COMFY).replace("3.5", "NaN")))["text"], "a paper boat on a pond")

    def test_comfy_with_wires_in_a_circle_ends(self):
        g = {"1": {"class_type": "KSampler", "inputs": {"positive": ["2", 0]}}, "2": {"class_type": "X", "inputs": {"conditioning": ["2", 0]}}}
        self.assertIsNone(prompts.read(self.png(prompt=json.dumps(g))))

    def test_a_graph_without_words_is_no_prompt(self):
        self.assertIsNone(prompts.read(self.png(prompt=json.dumps({"8": {"class_type": "VHS_LoadVideo", "inputs": {"video": "clip one.mp4"}}}))))

    def test_automatic1111(self):
        text = "a fox, snow\nNegative prompt: text, watermark\nSteps: 20, Sampler: Euler a, Seed: 5, Size: 8x8, Model: pine_2"
        want = {"text": "a fox, snow", "negative": "text, watermark", "tool": "Stable Diffusion", "model": "pine_2", "seed": "5"}
        self.assertEqual(prompts.read(self.png(parameters=text)), want)
        self.assertEqual(prompts.read(self.png(parameters=(text,))), want)                       # compressed, in UTF-8
        exif = Image.Exif(); exif.get_ifd(0x8769)[0x9286] = b"UNICODE\0" + text.encode("utf-16-le")
        path = self.folder / "b.jpg"; Image.new("RGB", (8, 8)).save(path, exif=exif)
        self.assertEqual(prompts.read(path), want)

    def test_midjourney(self):
        found = prompts.read(self.png(Description="a tall lighthouse, dusk --ar 3:4 --v 7 Job ID: 01234567-89ab-cdef-0123-456789abcdef"))
        self.assertEqual(found, {"text": "a tall lighthouse, dusk --ar 3:4 --v 7", "tool": "Midjourney", "model": "V7"})

    def test_an_ordinary_description_is_not_a_prompt(self):
        self.assertIsNone(prompts.read(self.png(Description="Scan of page 4", Software="Paint")))
        self.assertIsNone(prompts.read(self.png()))

    def test_broken_files_are_quietly_skipped(self):
        path = self.png(prompt=json.dumps(COMFY))
        data = path.read_bytes()
        for cut in (3, 9, 30, 60, len(data) // 2):
            path.write_bytes(data[:cut])
            prompts.read(path)
        (self.folder / "z.png").write_bytes(b"\x89PNG\r\n\x1a\n" + (12).to_bytes(4, "big") + b"zTXt" + b"prompt\0\0" + zlib.compress(b"x")[:4] + b"\0\0\0\0")
        self.assertIsNone(prompts.read(self.folder / "z.png"))
        self.assertIsNone(prompts.read(self.folder / "gone.png"))

    def test_an_enormous_picture_does_not_stop_the_others(self):
        path = self.folder / "big.jpg"
        Image.new("RGB", (64, 64)).save(path)
        with patch.object(Image, "MAX_IMAGE_PIXELS", 100):
            self.assertIsNone(prompts.read(path))


@unittest.skipUnless("tmp" in str(db.DATA_DIR).lower(), "needs its own empty data folder")
class InTheLibrary(Reading):
    def setUp(self):
        super().setUp()
        db.init()
        c = db.conn(); c.execute("DELETE FROM files")
        said = ["a paper boat on a pond, soft light, morning mist, reeds, calm water, film grain", "a paper boat on a pond, soft light, morning mist, reeds, calm water, heavy grain",
                "a steam train in the hills", None]
        for i, text in enumerate(said, 1):
            path = self.png(f"{i}.png", **({"parameters": text + "\nSteps: 20, Seed: 1"} if text else {}))
            c.execute("INSERT INTO files(id,root_id,path,name,ext,kind,size,mtime,status) VALUES(?,1,?,?,'.png','image',9,?,'done')", (i, str(path), f"{i}.png", 1000 + i))
        c.commit()

    def test_filled_in_once(self):
        waits = []
        self.assertEqual(prompts.backfill(wait=lambda: waits.append(1)), 4)
        self.assertEqual(prompts.backfill(), 0)
        self.assertEqual(db.conn().execute("SELECT prompt FROM files WHERE id=4").fetchone()[0], "")

    def test_the_same_prompt(self):
        prompts.backfill()
        self.assertEqual((prompts.same(1), prompts.same(3), prompts.same(4)), ({1, 2}, {3}, {4}))
        self.assertEqual(discover.file_ids("prompt:2"), {1, 2})
        self.assertEqual(discover.file_ids("prompt:x"), set())
        self.assertEqual([f["id"] for f in main.files(kind=None, discover="prompt:1", limit=10, offset=0)["files"]], [2, 1])
        db.conn().execute("DELETE FROM files WHERE id=2"); db.conn().commit()
        self.assertEqual(prompts.same(1), {1})

    def test_words_and_details(self):
        prompts.backfill()
        self.assertEqual(prompts.matches(["steam", "train"]), {3})
        self.assertEqual(prompts.matches(["a", "of"]), set())
        self.assertEqual((main.info(1)["prompt"]["files"], main.info(1)["prompt"]["seed"]), (2, "1"))
        self.assertNotIn("prompt", main.info(4))


if __name__ == "__main__":
    unittest.main()

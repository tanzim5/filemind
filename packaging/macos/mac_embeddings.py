"""EmbeddingGemma 2 on Apple Silicon. One thread owns all MLX execution streams."""
import json
import os
from concurrent.futures import ThreadPoolExecutor

import numpy as np
import soundfile
from PIL import Image


class Encoder:
    def __init__(self, directory):
        self.worker = ThreadPoolExecutor(max_workers=1, thread_name_prefix="filemind-mlx")
        self.worker.submit(self._load, directory).result()

    def _load(self, directory):
        import mlx.core as mx
        self.cpu = os.getenv("FILEMIND_ACCEL") == "cpu" or not mx.metal.is_available()
        mx.set_default_device(mx.cpu if self.cpu else mx.gpu)
        self.device = "MLX (CPU)" if self.cpu else "MLX (Metal)"
        from mlx_vlm import load
        self.model, self.processor = load(str(directory))
        self.prompts = json.loads((directory / "config_sentence_transformers.json").read_text())["prompts"]
        print(f"File Mind: {self.device}", flush=True)

    def encode(self, items, prompt_name=None, normalize_embeddings=True, batch_size=8):
        if isinstance(items, (list, tuple)):
            return np.stack([self.worker.submit(self._one, x, prompt_name).result() for x in items])
        return self.worker.submit(self._one, items, prompt_name).result()

    def _one(self, item, prompt):
        import mlx.core as mx
        args = {}
        if isinstance(item, dict):
            text = item["text"]
            if "image" in item:
                frames = []
                for path in item["image"]:
                    with Image.open(path) as image:
                        frames.append(image.convert("RGB"))
                args["images"] = [frames]
                text = text.replace("<|image|>", self.processor.image_token)
            if "audio" in item:
                audio, rate = soundfile.read(item["audio"], dtype="float32")
                if rate != 16000 or audio.ndim != 1:
                    raise ValueError("Expected mono 16 kHz audio")
                args["audio"] = audio
                text = text.replace("<|audio|>", self.processor.audio_token)
        else:
            text = item
        if prompt:
            text = self.prompts[prompt] + text
        inputs = self.processor(text=[text], return_tensors="mlx", **args)
        vector = np.array(self.model(**inputs).text_embeds.astype(mx.float32)).reshape(-1)
        if vector.size != 768 or not np.isfinite(vector).all() or np.linalg.norm(vector) < 1e-6:
            raise ValueError("Invalid MLX embedding")
        return vector / np.linalg.norm(vector)

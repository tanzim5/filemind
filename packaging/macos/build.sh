#!/bin/bash
set -euo pipefail
[[ $(uname -m) == arm64 && $(uname -s) == Darwin ]]
out="$(mktemp -d)"
app="$out/File Mind.app"
engine="$app/Contents/Resources/engine"
mkdir -p "$engine/bin" "$app/Contents/MacOS" dist
cp packaging/macos/Info.plist "$app/Contents/"
sed '/^---$/,$d' LICENSE > "$app/Contents/Resources/LICENSE"
notices="$app/Contents/Resources/Third-party notices.txt"
echo 'Python package licences are included in engine/python/lib/python3.12/site-packages.' > "$notices"
cp dist/FileMind "$app/Contents/MacOS/"
mkdir "$out/FileMind.iconset"
for size in 16 32 128 256 512; do
  sips -z "$size" "$size" packaging/filemind.png --out "$out/FileMind.iconset/icon_${size}x${size}.png" >/dev/null
  sips -z "$((size*2))" "$((size*2))" packaging/filemind.png --out "$out/FileMind.iconset/icon_${size}x${size}@2x.png" >/dev/null
done
iconutil -c icns "$out/FileMind.iconset" -o "$app/Contents/Resources/FileMind.icns"
uv python install 3.12 --install-dir "$out/runtime" --no-bin
cp -R "$out"/runtime/cpython-3.12.*-macos-aarch64-* "$engine/python"
py="$engine/python/bin/python3.12"
uv pip install --target "$engine/python/lib/python3.12/site-packages" --python "$py" -r packaging/macos/requirements.txt
cp -R app "$engine/"
rev=c2e03f26442ab2e4b9e14c3919a85eede2f86d84
mkdir -p "$engine/TinyASR" "$out/asr"
git -C "$out/asr" init -q
git -C "$out/asr" remote add origin https://github.com/dkaraush/tinyasr.git
git -C "$out/asr" sparse-checkout set src include
git -C "$out/asr" fetch --depth 1 --filter=blob:none origin "$rev"
git -C "$out/asr" checkout --detach "$rev"
(cd "$out/asr" && cargo rustc --release --offline --features c-api --lib --crate-type cdylib)
cp "$out/asr/target/release/libtinyasr.dylib" "$engine/TinyASR/"
cp packaging/macos/TinyASR-* "$engine/TinyASR/"
for pack in bn.tzf.gz en-es-it-pt.tzf.gz silero_vad.onnx.gz; do
  curl -fsSL --retry 4 "https://raw.githubusercontent.com/dkaraush/tinyasr/$rev/models/$pack" -o "$engine/TinyASR/$pack"
done
FILEMIND_ASR="$engine/TinyASR" "$py" -B -c 'from app import tiny_asr as a; a.read("en"); a.read("bn")'

cp packaging/macos/{engine,mac_embeddings}.py "$engine/"
npm install --ignore-scripts --prefix "$out/media" @ffmpeg-installer/darwin-arm64@4.1.5 @ffprobe-installer/darwin-arm64@5.0.1
for tool in ffmpeg ffprobe; do
  cp "$out/media/node_modules/@$tool-installer/darwin-arm64/$tool" "$engine/bin/"
  chmod +x "$engine/bin/$tool"
  "$engine/bin/$tool" -version >> "$notices"
  "$engine/bin/$tool" -hide_banner -L >> "$notices" 2>&1
  cp "$out/media/node_modules/@$tool-installer/darwin-arm64/package.json" "$engine/bin/$tool-package.json"
done
"$py" -I -B -c 'import importlib.metadata as m; print("\n".join(sorted(d.name+" "+d.version for d in m.distributions())))' >> "$notices"
export PYTHONDONTWRITEBYTECODE=1
"$py" -I -B -c 'import mlx_vlm.models.embedding_gemma2, fastapi, mlx.core as mx; print(mx.metal.is_available())'
codesign --force --deep --sign - "$app"
codesign --verify --deep "$app"
mkdir "$out/disk"
mv "$app" "$out/disk/"
ln -s /Applications "$out/disk/Applications"
hdiutil create -volname 'File Mind' -srcfolder "$out/disk" -format UDZO -ov dist/FileMind-AppleSilicon.dmg
hdiutil verify dist/FileMind-AppleSilicon.dmg
engine="$out/disk/File Mind.app/Contents/Resources/engine"
echo "ENGINE=$engine" >> "$GITHUB_ENV"

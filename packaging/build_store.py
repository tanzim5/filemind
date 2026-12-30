"""Build a separate unsigned x64 MSIX from the published Windows app folder."""
import argparse
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import xml.etree.ElementTree as ET
from xml.sax.saxutils import escape, quoteattr
from zipfile import ZipFile

from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
APP = ROOT / "dist/app/FileMind"


def manifest(name, publisher, display, version):
    return fr"""<?xml version="1.0" encoding="utf-8"?>
<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
 xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
 xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities"
 IgnorableNamespaces="uap rescap">
 <Identity Name={quoteattr(name)} Publisher={quoteattr(publisher)} Version={quoteattr(version)} ProcessorArchitecture="x64"/>
 <Properties>
  <DisplayName>File Mind</DisplayName>
  <PublisherDisplayName>{escape(display)}</PublisherDisplayName>
  <Logo>StoreAssets\StoreLogo.png</Logo>
 </Properties>
 <Dependencies>
  <TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.19041.0" MaxVersionTested="10.0.26100.0"/>
 </Dependencies>
 <Resources><Resource Language="en-us"/></Resources>
 <Applications>
  <Application Id="FileMind" Executable="FileMind.exe" EntryPoint="Windows.FullTrustApplication">
   <uap:VisualElements DisplayName="File Mind" Description="Search local files by meaning"
    BackgroundColor="transparent" Square150x150Logo="StoreAssets\Medium.png" Square44x44Logo="StoreAssets\Small.png"/>
  </Application>
 </Applications>
 <Capabilities>
  <rescap:Capability Name="runFullTrust"/>
  <DeviceCapability Name="microphone"/>
 </Capabilities>
</Package>
"""


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--test", action="store_true", help="use a disposable local identity")
    for field in ("name", "publisher", "display"):
        parser.add_argument("--" + field)
    args = parser.parse_args()
    identity = (args.name, args.publisher, args.display)
    if args.test and not any(identity):
        identity = ("FileMind.LocalTest", "CN=FileMind.LocalTest", "File Mind Test")
    elif args.test or not all(v and v.strip() for v in identity):
        parser.error("Supply all three Partner Center values or --test alone.")
    sdk = Path(os.environ["ProgramFiles(x86)"]) / "Windows Kits/10/bin"
    tool = shutil.which("makeappx") or max(sdk.glob("10.*/x64/makeappx.exe"),
                                          key=lambda p: tuple(map(int, p.parents[1].name.split("."))))
    version = ET.parse(ROOT / "native/FileMind.WinUI/FileMind.WinUI.csproj").findtext(".//Version")
    # The Store reserves the fourth field and requires a positive major version.
    major, minor, patch = map(int, version.split("."))
    package_version = f"{max(1, major)}.{minor}.{patch}.0"
    output = ROOT / ("dist/FileMind-test.msix" if args.test else "dist/FileMind-store.msix")
    required = ["FileMind.exe", "FileMind.dll", "TinyASR/tinyasr.dll", "TinyASR/LICENSE", "TinyASR/Silero-LICENSE.txt", "TinyASR/bn.tzf.gz", "TinyASR/en-es-it-pt.tzf.gz", "TinyASR/silero_vad.onnx.gz", "engine/FileMind.exe", "engine/_internal/runtime.json",
                "engine/_internal/ffmpeg/ffmpeg.exe", "engine/_internal/ffmpeg/ffprobe.exe",
                "LICENSE", "THIRD-PARTY-NOTICES.md", "engine/LICENSE", "engine/THIRD-PARTY-NOTICES.md",
                "engine/_internal/docx/templates/default.docx"]
    for path in required:
        if not (APP / path).is_file():
            raise SystemExit(f"Missing published file: {path}")
    with tempfile.TemporaryDirectory() as folder:
        work = Path(folder)
        assets = work / "StoreAssets"
        assets.mkdir()
        with Image.open(ROOT / "packaging/filemind.png") as img:
            for key, size in (("StoreLogo", 50), ("Medium", 150), ("Small", 44)):
                img.convert("RGBA").resize((size, size), Image.Resampling.LANCZOS).save(assets / (key + ".png"))
        (work / "AppxManifest.xml").write_text(manifest(*identity, package_version), encoding="utf8")
        (work / "store-channel.txt").write_text("Microsoft Store\n", encoding="utf8")
        files = {}
        for base in (APP, work):
            for src in base.rglob("*"):
                if not src.is_file() or src.suffix.lower() == ".pdb":
                    continue
                if src.is_relative_to(APP / "engine" / "runtime") or src.suffix.lower() in {".part", ".pfx", ".p12"}:
                    raise SystemExit(f"Unexpected runtime or signing data: {src.name}")
                if src.name.lower() in {"installed-by-msi.txt", "settings.json", "index.db", ".env"}:
                    raise SystemExit(f"Unexpected local or installer data: {src.name}")
                dest = src.relative_to(base)
                # MSIX reserves _rels paths. python-docx loads the intact default.docx
                # beside this redundant source tree, which contains three reserved paths.
                if dest.is_relative_to("engine/_internal/docx/templates/default-docx-template"):
                    continue
                if dest in files:
                    raise SystemExit(f"Duplicate entry: {dest}")
                files[dest] = src
        mapping = work / "mapping.txt"
        mapping.write_text("[Files]\n" + "".join(f'"{src}" "{dest}"\n' for dest, src in files.items()),
                           encoding="utf-8-sig")
        subprocess.run([tool, "pack", "/o", "/f", mapping, "/p", output], check=True)
        with ZipFile(output) as package:
            missing = set(required + ["store-channel.txt", "AppxManifest.xml"]) - set(package.namelist())
            if missing or package.testzip():
                raise SystemExit(f"Invalid package, missing entries: {missing}")
    print(f"Verified unsigned {output.name} ({package_version}) for {identity[0]}")


if __name__ == "__main__":
    main()

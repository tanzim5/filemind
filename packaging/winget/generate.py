"""Generate a local WinGet submission candidate from the exact release MSI."""
import argparse
import hashlib
from pathlib import Path
import re


def generate(msi, version, output, license_name):
    if msi.name != "FileMind-x64.msi" or not re.fullmatch(r"\d+\.\d+\.\d+", version):
        raise ValueError("Expected FileMind-x64.msi and a three-part version")
    with msi.open("rb") as stream:
        digest = hashlib.file_digest(stream, "sha256").hexdigest().upper()
    output.mkdir(parents=True, exist_ok=True)
    import json
    base = f"PackageIdentifier: Tanzim.FileMind\nPackageVersion: {version}\n"
    url = f"https://github.com/tanzim5/filemind/releases/download/v{version}/{msi.name}"
    parts = {
        "version": ("", "DefaultLocale: en-US"),
        "installer": (".installer", f"""InstallerType: wix
Scope: user
MinimumOSVersion: 10.0.19041.0
Installers:
  - Architecture: x64
    InstallerUrl: {url}
    InstallerSha256: {digest}"""),
        "defaultLocale": (".locale.en-US", f"""PackageLocale: en-US
Publisher: Tanzim
PackageName: File Mind
PackageUrl: https://github.com/tanzim5/filemind
License: {json.dumps(license_name)}
LicenseUrl: https://github.com/tanzim5/filemind/blob/main/LICENSE
Copyright: © 2026 Tanzim
CopyrightUrl: https://github.com/tanzim5/filemind/blob/main/THIRD-PARTY-NOTICES.md
PrivacyUrl: https://github.com/tanzim5/filemind/blob/main/PRIVACY.md
ShortDescription: Search photos, videos, sound and documents on your PC by describing them."""),
    }
    for kind, (suffix, fields) in parts.items():
        text = base + fields + f"\nManifestType: {kind}\nManifestVersion: 1.6.0\n"
        (output / f"Tanzim.FileMind{suffix}.yaml").write_text(text, encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("msi", type=Path)
    parser.add_argument("version")
    parser.add_argument("output", type=Path)
    parser.add_argument("--license", default="MIT", help="SPDX id of the application licence (see LICENSE)")
    args = parser.parse_args()
    generate(args.msi, args.version, args.output, args.license)

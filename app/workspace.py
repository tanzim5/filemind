"""On-demand suggestions. No files, tags or collections are modified."""
import os
import re
from collections import defaultdict

_VERSION = re.compile(r"(?i)[ ._-]+(?:v(?:er(?:sion)?)?[ ._-]*\d+|rev[ ._-]*\d+|final(?:[ ._-]*\d+)?)$")


def groups(c):
    versions, projects = defaultdict(list), defaultdict(list)
    kinds = defaultdict(set)
    for fid, path, name, kind in c.execute(
            "SELECT id,path,name,kind FROM files WHERE status='done' ORDER BY mtime DESC,id"):
        folder = os.path.dirname(path)
        stem, ext = os.path.splitext(name)
        base = _VERSION.sub("", stem)
        if base:
            versions[folder, base.casefold(), ext.lower()].append((fid, base, base != stem))
        # Recognise a production folder with sibling Footage, Audio, Graphics, etc.
        if os.path.basename(folder).casefold() in {
                "audio", "video", "footage", "graphics", "assets", "renders", "exports", "stills", "music", "sfx"}:
            folder = os.path.dirname(folder)
        projects[folder].append(fid)
        kinds[folder].add(kind)
    result = []
    for (folder, _, ext), items in versions.items():
        if len(items) > 1 and any(v for _, _, v in items):
            result.append(dict(kind="Versions", name=items[0][1]+ext, folder=folder, ids=[i for i, _, _ in items]))
    for folder, ids in projects.items():
        if len(ids) >= 3 and len(kinds[folder]) >= 2 and os.path.basename(folder):
            result.append(dict(kind="Projects", name=os.path.basename(folder), folder=folder, ids=ids))
    return result

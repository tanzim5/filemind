"""Projects, found rather than made: what somebody has been working on, read from how the files already lie.

A project starts from a work folder, the first folder below a library folder that has a name of its own ("Harbour Film Shots",
not "New folder" or "Downloads"). A loose picture or clip joins when it looks like the files of a project and was made while
that was going on. Loose ones that belong to no folder's project but clearly to each other become a project of their own.
The likeness comes from the embeddings File Mind already has; no other model is involved.

Its tags are the words its files and folders use far more than the rest of the library does, and what the pictures show.
Nothing is moved, renamed or asked. It is a view, and it follows the library by itself."""
import difflib
import hashlib
import math
import os
import re
from collections import Counter, defaultdict

import numpy as np

from . import names as names_mod

MIN_FILES = 12                    # smaller folders stay ordinary folders
JOIN_SIMILARITY = 0.86            # a stray file has to be about this close to files of the project...
JOIN_NEIGHBOURS = 5               # ...and most of its nearest neighbours have to be in it
GROUP_SIMILARITY = 0.90           # files without a folder make a project of their own when each is this close to the next
JOIN_DAYS = 4                     # made while the project was going on, give or take
GROUP_DAYS = 3
WORD_FILES = 4                    # a word is a tag once this many files use it
WORD_TAGS, LOOK_TAGS = 4, 3

# Folder names that say nothing about what is inside.
_GENERIC = set("""new folder untitled misc miscellaneous stuff other others random temp tmp test tests old older archive archives
    backup backups copy desktop downloads download documents document docs pictures picture photos photo images image img imgs
    videos video clips clip music audio sounds media files file assets asset work works working output outputs out input inputs
    final finals export exports render renders result results raw src source sources project projects public static dist build
    library data shared screenshots screenshot camera daily main all various my
    session sessions midjourney downloaded folders""".split())
_PROGRAMS = {"node_modules", "custom_nodes", "site-packages", "dist-packages", "venv", ".venv", "env", "__pycache__", "dist", "build",
             "vendor", "bower_components", "program files", "appdata", "packages", "locales", "icons", "i18n", "examples", "example", "samples", "sample"}
# Words in names that are about the file, not about its subject.
_DULL = _GENERIC | set("""the and for with from this that into over under of on in to by at is it as or an be are was not you your
    his her its our one two three four five six seven eight nine ten first last next v ver version rev copy edit edited
    png jpg jpeg webp gif mp4 mov mkv avi pdf txt wav mp3 exr tif tiff psd svg html web app page
    hf gpt chatgpt gemini generated midjourney openai sora veo runway kling flux comfyui higgsfield seedance ltx nano banana pro
    instagram facebook whatsapp telegram twitter snapinsta youtube pinterest behance dribbble download downloaded screen screenshot recording
    upscaled upscale upscaler topaz magnific enhanced preview thumb thumbnail frame frames shot shots scene scenes seq sequence
    jan feb mar apr may jun jul aug sep oct nov dec january february march april june july august september october november december
    am pm utc user users prompt prompts image images picture photo video style high low res resolution quality ultra full hd uhd fhd
    left right top bottom front back side center middle bg background fg layer mask alpha color colour normal rough basecolor diff disp height
    ref reference references option options variant variation take pass comp composite cut proof review notes note script draft idea ideas
    large small medium big mini size square wide portrait landscape vertical horizontal width height
    presentation kit update updated plugin plugins readme template templates artifact artifacts cover covers pre repo preview previews
    chrome extension extensions install installed clone default index standard error trial embed embeded embedded easy python license
    licence reveal page pages tool tools shareable original originals still stills cinematic film footage caption captions dreamina
    realistic photorealistic create generate generator make making add remove change keep same use using based style styled
    scale pack catalog section session sessions workflow workflows research brief basic auto free contact home intermediate class
    analysis combined comparison compare label outro intro seconds second minutes live real clean desktop mobile
    win bin native pool visual visuals genid task then open opens there here while will can has have been more most very camera
    worktree worktrees agent agents inside outside around visiting feeling pulled scenen""".split())
# True of so many pictures that it doesn't tell one project from another.
_VAGUE = set("film still,app screen,3d render,cinematic,wide shot,close-up,actor,model,singer,table,shop,document,exterior,interior".split(","))
_PLACES = {re.sub(r"\W", "", label[0]).lower() for label in names_mod.LABEL.values()}        # a folder called "Higgsfield" says where from
_WORD = re.compile(r"[^\W\d_]{3,}")
_CAMEL = re.compile(r"(?<=[a-z])(?=[A-Z])")
_COPY = re.compile(r"(?i)[\s_\-]*(\(\d+\)|copy( of)?|\d+)$")
_ID = re.compile(r"(?i)^(hf_\d{8}|[0-9a-f]{8}-|\d+$|\d[\d.\-_ ]+$)")


def _meaningful(folder: str) -> bool:
    name = _COPY.sub("", folder.strip()).strip(" ._-").lower()
    if len(name) < 3 or folder.startswith(".") or _ID.match(folder):
        return False
    words = _WORD.findall(name)
    if re.sub(r"[\W_]", "", name) in _PLACES:
        return False
    return bool(words) and not all(w in _GENERIC for w in words)


def work_folder(path: str, roots: list[str]) -> str | None:
    """The folder a file's project is named after, or None for a loose file (or one that belongs to a program)."""
    low = path.lower()
    root = max((r for r in roots if low.startswith(r.lower().rstrip("\\/") + os.sep)), key=len, default=None)
    if root is None:
        return None
    base = root.rstrip("\\/")
    parts = path[len(base) + 1:].split(os.sep)[:-1]
    if any(p.startswith(".") or p.lower() in _PROGRAMS for p in parts):
        return None
    for i, part in enumerate(parts):
        if _meaningful(part):
            return os.path.join(base, *parts[:i + 1])
    return None


def _of_program(path: str) -> bool:
    return any(p.startswith(".") or p.lower() in _PROGRAMS for p in path.split(os.sep)[1:-1])


def words_of(text: str) -> set[str]:
    return {w for w in (x.lower() for x in _WORD.findall(_CAMEL.sub(" ", text))) if w not in _DULL and len(w) < 20}


def _likely_word(w: str) -> bool:
    return not w.isascii() or (len(w) >= 3 and any(ch in "aeiouy" for ch in w) and not re.search(r"(.)\1\1", w))


def title_of(folder: str) -> str:
    """'Helio_SwitchX (2)' reads better as 'Helio SwitchX'."""
    name = re.sub(r"[-_ ]*\d{8}T\d{6}Z(-\d+)*$", "", os.path.basename(folder))      # how Google Drive names a download
    name = re.sub(r"(?i)[\s_\-]*(\(\d+\)|copy( of)?)$", "", name).replace("_", " ")
    return re.sub(r"\s+", " ", name).strip(" -.") or os.path.basename(folder)


def _alike(a: str, b: str) -> bool:
    """avocado and avacado, stamp and stamps."""
    return a == b or (min(len(a), len(b)) >= 5 and a[0] == b[0] and difflib.SequenceMatcher(None, a, b).ratio() >= 0.85)


def _same_word(a: str, b: str) -> bool:
    """The same, and paragli (a name cut short) for paragliding."""
    return _alike(a, b) or (min(len(a), len(b)) >= 5 and (a.startswith(b) or b.startswith(a)))


def _key(kind: str, what: str) -> str:
    return f"project:{kind}{hashlib.sha1(what.lower().encode('utf-8', 'replace')).hexdigest()[:10]}"


def _folder_projects(rows, roots):
    """{folder: [row positions]} for the work folders, with "Shoot", "Shoot (2)" and "Shot" of one place taken together."""
    of = [work_folder(r["path"], roots) for r in rows]
    members = defaultdict(list)
    for i, f in enumerate(of):
        if f:
            members[f].append(i)
    kept = {}
    for f in sorted(members, key=lambda f: -len(members[f])):
        plain = re.sub(r"[\W\d_]+", "", title_of(f).lower())
        for (parent, name), first in kept.items():
            if parent == os.path.dirname(f) and len(plain) >= 5 and _alike(plain, name):
                members[first] += members[f]
                break
        else:
            kept[(os.path.dirname(f), plain)] = f
    return {f: members[f] for f in kept.values() if len(members[f]) >= MIN_FILES}


def _nearest(mat, wanted, among, count):
    """For each wanted row of mat: its nearest rows among <among>, itself left out. Yields (position in wanted, [(row, similarity)])."""
    pool = mat[among]
    count = min(count + 1, len(among))
    for start in range(0, len(wanted), 512):
        part = wanted[start:start + 512]
        sims = mat[part] @ pool.T
        best = np.argpartition(-sims, count - 1, axis=1)[:, :count]
        for k, row in enumerate(part):
            order = best[k][np.argsort(-sims[k][best[k]])]
            yield start + k, [(int(among[j]), float(sims[k][j])) for j in order if among[j] != row][:count - 1]


def _join(home, mat, usable, media, when, spans):
    """Loose files that look like a project's files and were made while it was going on. New members may bring in the next ones."""
    for _ in range(3):
        loose = np.array([i for i in np.flatnonzero(usable & media) if home[i] is None], dtype=int)
        found = {}
        for at, near in _nearest(mat, loose, np.flatnonzero(usable), JOIN_NEIGHBOURS) if len(loose) else ():
            votes = Counter(home[j] for j, s in near if s >= JOIN_SIMILARITY and home[j])
            if not votes:
                continue
            project, n = votes.most_common(1)[0]
            first, last = spans[project]
            if n * 2 > JOIN_NEIGHBOURS and first - JOIN_DAYS * 86400 <= when[loose[at]] <= last + JOIN_DAYS * 86400:
                found[int(loose[at])] = project
        if not found:
            return
        for i, project in found.items():
            home[i] = project


def _loose_groups(home, mat, usable, media, when):
    """Loose files that clearly belong together: a chain of near-identical looks made within days of each other."""
    loose = np.array([i for i in np.flatnonzero(usable & media) if home[i] is None], dtype=int)
    if len(loose) < MIN_FILES:
        return []
    lead = {int(i): int(i) for i in loose}

    def find(x):
        while lead[x] != x:
            lead[x] = lead[lead[x]]
            x = lead[x]
        return x

    for at, near in _nearest(mat, loose, loose, 6):
        i = int(loose[at])
        for j, s in near:
            if s >= GROUP_SIMILARITY and abs(when[i] - when[j]) < GROUP_DAYS * 86400:
                lead[find(i)] = find(j)
    groups = defaultdict(list)
    for i in lead:
        groups[find(i)].append(i)
    return [g for g in groups.values() if len(g) >= MIN_FILES]


def _word_tags(members, words, everywhere, name, folders):
    """[(tag, [row positions])]: the words this project uses and the rest of the library hardly does."""
    own = {w.lower() for w in _WORD.findall(_CAMEL.sub(" ", name))} | {re.sub(r"[\W\d_]+", "", name).lower()}
    use = defaultdict(list)
    for i in members:
        for w in words[i]:
            use[w].append(i)
    ranked = []
    for w, files in use.items():
        share = len(files) / everywhere[w]
        if len(files) < WORD_FILES or share < 0.5 or not _likely_word(w) or any(_same_word(w, o) or w in o for o in own):
            continue
        ranked.append((math.sqrt(len(files)) * share ** 1.5 * math.log(1 + len({folders[i] for i in files})), w, files))
    tags: list[list] = []
    for _, w, files in sorted(ranked, key=lambda x: (-x[0], x[1])):
        same = next((t for t in tags if _same_word(t[0], w)), None)
        if same:
            same[1].update(files)
            if w.startswith(same[0]) and len(w) > len(same[0]) + 1:          # the whole word, not the part that fitted in a name
                same[0] = w
        elif len(tags) < WORD_TAGS:
            tags.append([w, set(files)])
    return [(w, files) for w, files in tags]


def _look_tags(members, mat, looks, have):
    """[(tag, {row positions})]: what the pictures show, where it stands out from the library. <looks> = (names, vectors, mean, spread)."""
    if looks is None or not len(members):
        return []
    names, vectors, mean, spread = looks
    fit = (vectors @ mat[members].T - mean[:, None]) / spread[:, None]        # tags x members
    typical = np.median(fit, axis=1)
    out = []
    for t in np.argsort(-typical):
        if len(out) == LOOK_TAGS or typical[t] < 1.5:
            break
        if names[t] in _VAGUE or any(_same_word(names[t], h) or names[t] in h or h in names[t] for h in have + [o[0] for o in out]):
            continue
        out.append((names[t], {members[k] for k in np.flatnonzero(fit[t] >= 1.0)}))
    return out


def _phrase(words: list[str], names: list[str]) -> str:
    """'Red Car' when the files say so, 'Baby & Superhero' when the two only go together."""
    for a, b in (words, words[::-1]) if len(words) == 2 else ():
        if sum(bool(re.search(rf"{re.escape(a)}[\W_]*{re.escape(b)}", n)) for n in names) >= WORD_FILES:
            return f"{a.capitalize()} {b.capitalize()}"
    return " & ".join(w.capitalize() for w in words)


def _cover(members, mat, pictures):
    """Up to four files that show what the project is: typical ones first, but not four times the same picture."""
    pick = [i for i in members if pictures[i]][:400]
    if len(pick) <= 4:
        return pick
    v = mat[pick]
    middle = v.mean(axis=0)
    typical = v @ (middle / (np.linalg.norm(middle) + 1e-9))
    good = np.flatnonzero(typical >= np.median(typical))
    chosen = [int(good[np.argmax(typical[good])])]
    while len(chosen) < 4:
        near = (v[good] @ v[chosen].T).max(axis=1)                             # how close each is to something already shown
        chosen.append(int(good[np.argmin(near)]))
    return [pick[k] for k in chosen]


def find(rows, vectors, roots, looks=None):
    """The projects of a library, the one worked on last first.

    rows: id, path, name, kind, mtime, thumb of every file that may be shown. vectors: (ids, matrix) as the index keeps them.
    Returns [{key, name, folder, by: 'folder'|'look', ids (newest first), cover, first, last, tags: [(tag, ids)]}]."""
    if not rows:
        return []
    ids, stored = vectors
    at = {int(fid): n for n, fid in enumerate(ids)}
    place = np.array([at.get(int(r["id"]), -1) for r in rows])
    mat = np.zeros((len(rows), stored.shape[1] if len(ids) else 1), np.float32)
    if len(ids):
        mat[place >= 0] = stored[place[place >= 0]]
    when = np.array([r["mtime"] or 0 for r in rows], dtype=float)
    media = np.array([r["kind"] in ("image", "video") for r in rows])
    program = np.array([_of_program(r["path"]) for r in rows])
    usable = (place >= 0) & ~program
    pictures = (place >= 0) & np.array([bool(r["thumb"]) for r in rows])

    folders = _folder_projects(rows, roots)
    home: list = [None] * len(rows)
    spans = {}
    for f, members in folders.items():
        for i in members:
            home[i] = f
        times = np.sort(when[members])
        spans[f] = times[len(times) // 50], times[-1 - len(times) // 50]          # a stray old file doesn't stretch it
    _join(home, mat, usable, media, when, spans)

    inside = defaultdict(list)
    for i, f in enumerate(home):
        if f:
            inside[f].append(i)
    found = [(f, "folder", title_of(f), inside[f]) for f in folders]
    found += [(None, "look", "", g) for g in _loose_groups(home, mat, usable, media, when)]

    parents = [os.path.dirname(r["path"]) for r in rows]
    start = [len(f) + 1 if (f := work_folder(r["path"], roots)) else None for r in rows]
    words = [words_of(r["path"][s:]) if s else words_of(r["name"]) for r, s in zip(rows, start)]
    everywhere = Counter(w for ws in words for w in ws)

    out = []
    for folder, by, name, members in found:
        members.sort(key=lambda i: -when[i])
        tags = _word_tags(members, words, everywhere, name, parents)
        shown = [i for i in members if place[i] >= 0]
        looks_like = _look_tags(shown, mat, looks, [t[0] for t in tags])
        if by == "look":                            # named after what its files are called, or else what they show
            said = [t for t in tags if len(t[1]) >= len(members) * 0.25]
            best = (said or looks_like)[:2]
            if not best:
                continue
            name = _phrase([t[0] for t in best], [rows[i]["name"].lower() for i in members])
            tags = [t for t in tags if t not in best]
            looks_like = [t for t in looks_like if t not in best]
        times = np.sort(when[members])
        out.append({"key": _key("", folder) if folder else _key("look-", str(min(int(rows[i]["id"]) for i in members))),
                    "name": name, "folder": folder, "by": by, "ids": [int(rows[i]["id"]) for i in members],
                    "cover": [int(rows[i]["id"]) for i in _cover(members, mat, pictures)],
                    "first": float(times[len(times) // 50]), "last": float(times[-1 - len(times) // 50]),
                    "tags": [(t, sorted(int(rows[i]["id"]) for i in files)) for t, files in tags + looks_like]})
    return sorted(out, key=lambda p: -p["last"])

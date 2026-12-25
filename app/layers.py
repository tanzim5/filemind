"""The passes of one shot: plate, mattes, tracks and renders that were written as frames into folders next to each other.

They are one piece of work, so they show as one tile. What tells them apart from other shots needs nothing but names and counts:
the layers of a shot all run as long as the shot does, they lie below the shot's own folder (or right beside each other), and
no two shots with a number or a name of their own ("SH07", "Shot_Crate") are ever put together."""
import os
import re

_NUMBER = re.compile(r"(?i)(?:shot|scene|(?<![a-z])(?:sh|sc|cut|cam))[ _\-]?0*(\d{1,4})(?!\d)")
_NAMED = re.compile(r"(?i)(?<![a-z])shot[ _\-]([a-z]{3,}(?:[ _\-][a-z]{3,})?)")
_COLLECTED = "(footage)"             # where After Effects gathers everything one project uses
_NEAR = 2                            # folders up to the place the layers have in common, when no shot is named


def shot_of(text: str) -> str | None:
    """'07' for SH07, Shot_7 or scene 07; 'crate' for Shot_Crate."""
    if found := _NUMBER.findall(text):
        return found[-1]
    found = _NAMED.findall(text)
    return found[-1].lower() if found else None


def _as_long(a: int, b: int) -> bool:
    return abs(a - b) <= max(1, 0.02 * max(a, b))


def _place(folder: str, name: str):
    """(the folder one shot's layers have in common, the shot, how far up that is)"""
    parts = folder.split(os.sep)
    low = [p.lower() for p in parts]
    if _COLLECTED in low:
        return os.sep.join(parts[:low.index(_COLLECTED) + 1]), _COLLECTED
    shot = shot_of(name)
    for n in range(len(parts), 0, -1):
        if (here := shot_of(parts[n - 1])) and (shot is None or here == shot):
            return os.sep.join(parts[:n]), here
    return None, shot


def group(found: list[tuple]) -> list[list[int]]:
    """found: (id, folder, name in front of the frame number, frames). Groups of two or more ids."""
    lead = {f[0]: f[0] for f in found}

    def top(i):
        while lead[i] != i:
            lead[i] = lead[lead[i]]
            i = lead[i]
        return i

    known = [(fid, os.path.normcase(folder), frames, *_place(os.path.normcase(folder), name)) for fid, folder, name, frames in found]
    for n, (a, folder_a, frames_a, place_a, shot_a) in enumerate(known):
        for b, folder_b, frames_b, place_b, shot_b in known[n + 1:]:
            if shot_a == shot_b == _COLLECTED:
                same = place_a == place_b
            elif not _as_long(frames_a, frames_b) or (shot_a and shot_b and shot_a != shot_b):
                same = False
            elif place_a and place_a == place_b:
                same = True
            else:
                both = _common(folder_a, folder_b)
                same = bool(both) and all(f[len(both):].count(os.sep) <= _NEAR for f in (folder_a, folder_b))
            if same:
                lead[top(b)] = top(a)
    groups: dict[int, list[int]] = {}
    for f in found:
        groups.setdefault(top(f[0]), []).append(f[0])
    return [g for g in groups.values() if len(g) > 1]


def _common(a: str, b: str) -> str:
    try:
        return os.path.commonpath((a, b)) if a != b else a
    except ValueError:                                   # on two drives
        return ""

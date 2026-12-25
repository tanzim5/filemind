"""Times as people half remember them: "10 minutes ago", "just now", "this morning", "two or three weeks ago", "a while back".

read(T, now, today0) takes one such time out of the sentence and returns (after, before, label), or None. The windows are
wide on purpose: they rank files, they do not cut any off. Longer spans with an exact meaning (dates, months, "last week")
stay with understand.py."""
import re

MIN, HOUR, DAY = 60, 3600, 86400
_UNIT = {"second": 1, "sec": 1, "minute": MIN, "min": MIN, "hour": HOUR, "hr": HOUR, "day": DAY, "week": 7 * DAY, "month": 30 * DAY, "year": 365 * DAY}
_VAGUE = r"(?:about|around|roughly|approximately|approx|maybe|probably|perhaps|like|say|almost|nearly|some|over|more than)"
_LEAD = rf"\b(?:(?:from|in|since|at|of)\s+)?(?:{_VAGUE}\s+)*"
_AGO = r"(?:ago|back|earlier|before now)\b"
_PART = {"morning": (4, 12), "noon": (11, 14), "afternoon": (12, 18), "evening": (16, 24), "night": (18, 29)}


def _plural(n: float, unit: str) -> str:
    n = int(n) if n == int(n) else n
    return f"{n} {unit}{'s' if n != 1 else ''}"


def _name(unit: str) -> str:
    return {"sec": "second", "min": "minute", "hr": "hour"}.get(unit, unit)


def read(T, now: float, today0: float):
    # "two or three weeks ago", "5-6 months ago"
    if (m := T.take(_LEAD + rf"(\d+)\s*(?:or|to|-|–|,)\s*(\d+)\s+({'|'.join(_UNIT)})s?\s+{_AGO}")):
        a, b, unit = sorted((int(m.group(1)), int(m.group(2)))) + [m.group(3)]
        span = _UNIT[unit]
        slack = 0.35 * span * max(a, 1)
        return now - b * span - slack - span * 0.5, min(now, now - a * span + slack), f"{a} to {b} {_name(unit)}s ago"
    if (m := T.take(_LEAD + rf"(?:(\d+)\s+(week|month|year)s?\s+and\s+a\s+half|half\s+(?:an?|1)\s+(year)|(\d+\.5)\s+(day|week|month|year)s?)\s+{_AGO}")):
        n, unit = (0.5, "year") if m.group(3) else (float(m.group(4)), m.group(5)) if m.group(4) else (int(m.group(1)) + 0.5, m.group(2))
        span = n * _UNIT[unit]
        return now - 1.3 * span, now - 0.7 * span, "Half a year ago" if m.group(3) else f"About {_plural(n, unit)} ago"
    # "10 minutes ago", "about an hour ago" (understand.py has turned "an hour" into "1 hour")
    if (m := T.take(_LEAD + rf"(\d+(?:\.\d+)?)\s+(second|sec|minute|min|hour|hr)s?\s+{_AGO}")):
        n, unit = float(m.group(1)), m.group(2)
        span = n * _UNIT[unit]
        early = max(1.8 * span, span + 5 * MIN)
        return now - early, now - 0.35 * span, f"{_plural(n, _name(unit))} ago"
    if (m := T.take(_LEAD + rf"(?:a\s+)?(few|couple(?:\s+of)?|several)\s+(second|minute|min|hour|hr)s?\s+{_AGO}")):
        span = _UNIT[m.group(2)]
        few = m.group(1).startswith("couple")
        return now - (5 if few else 12) * span, now - span * 0.5, f"A {'couple of' if few else 'few'} {_name(m.group(2))}s ago"
    if T.take(r"\b(?:just\s+now|right\s+now|(?:just\s+)?(?:a\s+)?(?:moments?|seconds?|sec)\s+ago|1\s+(?:second|moment)\s+ago)\b"):
        return now - 20 * MIN, now, "Just now"
    if T.take(r"\b(?:just\s+)?a\s+(?:(?:little|short|small)\s+(?:while|bit|time)|bit)\s+(?:ago|back|earlier)\b"):
        return now - 6 * HOUR, now, "A little while ago"
    if T.take(r"\b(?:quite\s+)?a\s+(?:(?:good|long)\s+)?while\s+(?:ago|back)\b|\bsome\s+time\s+(?:ago|back)\b"):
        return now - 300 * DAY, now - 10 * DAY, "A while ago"
    if T.take(r"\b(?:a\s+)?(?:very\s+|really\s+)?(?:long\s+time\s+(?:ago|back)|(?:long|ages)\s+ago)\b|(?<!\d )(?<!of )(?<!few )(?<!couple )(?<!several )\byears\s+(?:ago|back)\b"):
        return now - 15 * 365 * DAY, now - 300 * DAY, "A long time ago"
    if T.take(r"\b(?:recently|lately|not\s+(?:so\s+|too\s+)?long\s+ago|these\s+days|the\s+(?:latest|most\s+recent)(?:\s+one)?)\b"):
        return now - 10 * DAY, now, "Recently"
    if T.take(r"\b(?:(?:the|my)\s+)?(?:very\s+)?last\s+(?=(?:thing|file|one|picture|photo|image|video|project|design)\b)"):
        return now - 2 * DAY, now, "The latest"
    # "in the last hour", "the past few minutes", "last 30 minutes"
    if (m := T.take(r"\b(?:(?:in|from|within|during|over)\s+)?(?:the\s+)?(?:last|past)\s+(?:(\d+|few|couple(?:\s+of)?)\s+)?(minute|min|hour|hr)s?\b")):
        how, unit = m.group(1), m.group(2)
        n = 1 if how is None else int(how) if how.isdigit() else 2 if how.startswith("couple") else 5
        return now - max(n * _UNIT[unit], 5 * MIN), now, "Last hour" if how is None and unit in ("hour", "hr") else f"Last {_plural(n, _name(unit))}"
    # parts of a day
    if (m := T.take(r"\b(?:(?:from|in|on)\s+)?(yesterday|last|this|today)\s+(?:in\s+the\s+)?(morning|noon|afternoon|evening|night)\b")):
        day, part = m.group(1), m.group(2)
        a, b = _PART[part]
        base = today0 - DAY if day == "yesterday" or day == "last" else today0
        if day == "this" and base + a * HOUR > now:          # "this evening" said in the morning is yesterday's
            base -= DAY
        label = f"Last {part}" if day == "last" else f"{'Yesterday' if day == 'yesterday' else 'This'} {part}"
        return base + a * HOUR, min(base + b * HOUR, now), label
    if T.take(r"\btonight\b"):
        return today0 + 17 * HOUR if now - today0 > 17 * HOUR else today0 - 7 * HOUR, now, "Tonight"
    if T.take(r"\b(?:earlier\s+today|earlier\s+on\s+today|today\s+earlier)\b"):
        return today0, now, "Earlier today"
    if T.take(r"\b(?:the\s+)?day\s+before\s+yesterday\b"):
        return today0 - 2 * DAY, today0 - DAY, "The day before yesterday"
    # "around 3 pm", "at 10:30 am yesterday"
    if (m := T.take(r"\b(?:at|around|about|by)\s+(\d{1,2})(?:[:.](\d\d))?\s*(a\.?m\.?|p\.?m\.?|o'?clock)\b(?:\s+(yesterday|today))?")):
        h, mins, half, day = int(m.group(1)), int(m.group(2) or 0), m.group(3).replace(".", ""), m.group(4)
        if h <= 23:
            if half == "pm" and h < 12:
                h += 12
            elif half == "am" and h == 12:
                h = 0
            at = today0 + h * HOUR + mins * MIN - (DAY if day == "yesterday" else 0)
            if half.startswith("o") and h < 12 and at + 12 * HOUR <= now:   # "3 o'clock" is the latest one there was
                at += 12 * HOUR
            if at > now:
                at -= DAY
            hour = f"{(h - 1) % 12 + 1}{f':{mins:02d}' if mins else ''} {'pm' if (at - today0) % DAY >= 12 * HOUR else 'am'}"
            return at - 75 * MIN, at + 75 * MIN, f"Around {hour}" + ("" if at >= today0 else " yesterday")
    # the edges of longer spans: "early this year", "at the end of last month"
    if (m := T.take(r"\b(?:(?:in|at|from|around)\s+)?(?:the\s+)?(early|start of|beginning of|middle of|mid|late|end of)\s+(this|last)\s+(week|month|year)\b")):
        part, which, unit = m.groups()
        span = _UNIT[unit]
        from datetime import datetime, timezone
        d = datetime.fromtimestamp(today0 + 12 * HOUR, timezone.utc)
        begin = {"week": today0 - d.weekday() * DAY, "month": today0 - (d.day - 1) * DAY, "year": today0 - (d.timetuple().tm_yday - 1) * DAY}[unit]
        if which == "last":
            begin -= span
        lo, hi = (0, 0.4) if part in ("early", "start of", "beginning of") else (0.3, 0.7) if part.startswith("mid") else (0.6, 1)
        word = "Early" if lo == 0 else "Mid" if lo == 0.3 else "Late"
        return begin + lo * span, min(begin + hi * span, now), f"{word} {which} {unit}"
    return None


def ago(ts: float, now: float) -> str:
    """How long ago a file was worked on, in the words a person would use."""
    s = max(0, now - ts)
    if s < 90:
        return "Just now"
    if s < 90 * MIN:
        return _plural(round(s / MIN), "minute") + " ago"
    if s < 36 * HOUR:
        return _plural(round(s / HOUR), "hour") + " ago"
    if s < 14 * DAY:
        return _plural(round(s / DAY), "day") + " ago"
    if s < 60 * DAY:
        return _plural(round(s / (7 * DAY)), "week") + " ago"
    if s < 540 * DAY:
        return _plural(round(s / (30.4 * DAY)), "month") + " ago"
    return _plural(round(s / (365.25 * DAY)), "year") + " ago"

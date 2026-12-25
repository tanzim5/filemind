"""Reads a typed or spoken question ("find me a file from 5th August, red colour") into exact filters plus the words left
over for the meaning search. Pure: no database, no model, so it is instant and easy to test.

understand(text, now, utc_offset_min, day_first) -> {text, phrase, without, filters, soft, kinds, color, source, favourite, chips}
phrase is text with the colour words still in their places ("a woman in a green saree"), which is what the model should read.
Filters use the engine's own names (after, before, min_size, max_size, min_pixels, min_duration, max_duration, min_fps, aspect, codec).
"""
import calendar
import re
from datetime import datetime, timezone

from . import bangla, colors, looks, names, when

MONTHS = {"january": 1, "jan": 1, "february": 2, "feb": 2, "march": 3, "mar": 3, "april": 4, "apr": 4, "may": 5, "june": 6, "jun": 6,
          "july": 7, "jul": 7, "august": 8, "aug": 8, "september": 9, "sept": 9, "sep": 9, "october": 10, "oct": 10,
          "november": 11, "nov": 11, "december": 12, "dec": 12}
MON_ABBR = ["", "Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"]
_MON = "|".join(sorted(MONTHS, key=len, reverse=True))
_PREP = r"(?:from|on|in|during|of|since|before|after|until|till|through|between|taken|made|dated|at)"

_ONES = {"zero": 0, "one": 1, "two": 2, "three": 3, "four": 4, "five": 5, "six": 6, "seven": 7, "eight": 8, "nine": 9, "ten": 10,
         "eleven": 11, "twelve": 12, "thirteen": 13, "fourteen": 14, "fifteen": 15, "sixteen": 16, "seventeen": 17, "eighteen": 18,
         "nineteen": 19, "twenty": 20, "thirty": 30, "forty": 40, "fifty": 50, "sixty": 60, "seventy": 70, "eighty": 80, "ninety": 90}
_ORD = {"first": 1, "second": 2, "third": 3, "fourth": 4, "fifth": 5, "sixth": 6, "seventh": 7, "eighth": 8, "ninth": 9, "tenth": 10,
        "eleventh": 11, "twelfth": 12, "thirteenth": 13, "fourteenth": 14, "fifteenth": 15, "sixteenth": 16, "seventeenth": 17,
        "eighteenth": 18, "nineteenth": 19, "twentieth": 20, "thirtieth": 30}
_UNIT_S = {"second": 1, "sec": 1, "minute": 60, "min": 60, "hour": 3600, "hr": 3600}
_DAY = 86400

FILLERS = [r"um+", r"uh+", r"er+m?", r"please", r"can you", r"could you", r"would you", r"will you", r"i'?m looking for", r"i am looking for",
           r"i need", r"i want", r"show me", r"find me", r"get me", r"search(?:ing)?(?: for)?", r"look(?:ing)?(?: for| up)?",
           r"find(?:ing)?", r"show(?:ing)?(?: me)?", r"trying to find", r"where (?:is|are)", r"do i have", r"open",
           r"give me", r"pull up", r"get", r"only", r"just(?! now)", r"no(?=,)", r"actually", r"instead", r"rather", r"all of the", r"all the", r"all", r"some", r"any", r"the", r"my", r"a file", r"files?", r"stuff", r"things?"]
GLUE_END = {"of", "with", "from", "a", "an", "the", "that", "file", "files", "and", "in", "on", "at", "for", "by", "to", "which", "taken",
            "made", "is", "are", "was", "were", "have", "has", "me", "my", "about", "showing", "where", "or", "than", "over", "under"}
GLUE_START = {"of", "with", "from", "that", "file", "files", "and", "in", "on", "at", "for", "by", "to", "which", "taken", "made", "is", "are",
              "was", "were", "have", "has", "showing", "where", "or", "than"}

KIND_WORDS = [("video", r"videos?|clips?|footage|reels?|movies?"), ("image", r"photos?|photographs?|images?|pictures?|pics?|stills?|renders?"),
              ("audio", r"songs?|music|audio|sounds?|tracks?|voice ?overs?|recordings?"), ("doc", r"pdfs?|documents?|docs?")]
_KIND_LABEL = {"video": "Videos", "image": "Photos", "audio": "Sounds", "doc": "Documents"}

# Colour words that are only ever colours, and ones (sky, forest...) that also name things, so need "colour" after them.
_COLOR_BARE = {"red": "red", "orange": "orange", "yellow": "yellow", "green": "green", "teal": "teal", "cyan": "cyan", "blue": "blue",
               "purple": "purple", "magenta": "magenta", "pink": "pink", "brown": "brown", "white": "white", "grey": "grey", "gray": "grey",
               "black": "black", "violet": "purple", "turquoise": "teal", "beige": "tan", "reddish": "red", "bluish": "blue",
               "light blue": "sky", "sky blue": "sky", "dark blue": "navy", "navy blue": "navy", "light green": "lime", "lime green": "lime", "hot pink": "pink",
               "greenish": "green", "yellowish": "yellow", "pinkish": "pink", "purplish": "purple", "orangish": "orange", "brownish": "brown"}
_COLOR_NEEDS_WORD = {k: k for k, _, _ in colors.SWATCHES if k not in _COLOR_BARE}
_COLOR_NEEDS_WORD.update({"golden": "amber", "gold": "amber", "dark blue": "navy", "light blue": "sky", "sky blue": "sky", "dark green": "forest",
                          "light green": "lime", "lime green": "lime", "hot pink": "pink", "off white": "cream"})
_COLOR_LABEL = {k: lab for k, lab, _ in colors.SWATCHES}

_AMBIGUOUS_SOURCES = {"camera", "screenshot", "creation", "flow", "downloads", "attachments"}

# How people say they half remember something. Taken out of the meaning text; real content words stay.
MEMORY_FILLERS = [
    r"what (?:was|were|did) (?:i|we)(?: (?:working(?: on)?|doing|making|editing|do|make|edit|open))?",
    r"if (?:i|we) (?:remember|recall)(?: (?:rightly|correctly))?", r"i'?m (?:pretty |fairly |almost )?sure",
    r"(?:i|we) (?:think|thought|remember|recall|believe|guess|reckon)(?: (?:it|that|there) (?:was|is|had|were))?",
    r"(?:i|we)(?:'ve| have| had)? (?:saw|seen|see|watched|took|taken|made|shot|filmed|recorded|downloaded|saved|created|edited|"
    r"got|received|sent|looked at|was looking at|was working on|worked on|used|had)(?: (?:it|them))?",
    r"(?:that|this|the) one", r"(?:that|this|the|some|a) thing(?: with| about| of)?(?! in\b)",
    r"(?:something|anything|some ?thing)(?: (?:with|about|of|like|showing))?",
    r"there (?:was|is|were)", r"(?:it|that) (?:was|is|had)",
    r"some (?:kind|sort) of", r"(?:kind|sort) of", r"probably", r"maybe", r"perhaps", r"possibly", r"somewhere",
    r"(?:that )?(?:i|we) (?:was |were |had been |have been |am |'m )?(?:working on|editing|making|designing|rendering|using|looking at|opened|had open|worked with|worked in)(?: (?:it|them))?",
    r"(?:worked on|working on|opened|downloaded|was working)(?: (?:it|them))?", r"had (?:it |them )?open", r"it (?:has|had|looked|looks|contains)",
    r"or something(?: like (?:that|this))?", r"or whatever", r"and so on", r"et cetera", r"such and such", r"you know", r"i mean", r"i guess",
    r"details?(?= ?$)", r"what was (?:it|that)"]
_MEMORY = r"\b(?:" + "|".join(MEMORY_FILLERS) + r")\b"
# Sounds and words people make while they look for the next one. They can sit anywhere in a spoken sentence.
_HESITATION = (r"\b(?:u+m+|u+h+m*|e+rm+|h+m+|a+h+)\b[,.]*|(?<=[a-z]),?\s+(?:like|you know|i mean)\s*,|^\s*(?:(?:so|okay|ok|well|yeah|hey|hi|now|then|and|also|but)\b[\s,]*)+"
               r"|(?<=,)\s*(?:so|and then|then|also|well|yeah)\b|(?<=\bwas)\s+like\b|(?<=\bi)\s+(?:was\s+)?like(?=\s+(?:working|editing|making|looking))")
# What the person did with the file decides which of its dates counts.
_WORKED = (r"\b(?:work(?:ed|ing)|edit(?:ed|ing)?|mak(?:e|ing)|made|open(?:ed)?|using|used|render(?:ed|ing)|export(?:ed|ing)|sav(?:ed|ing)|creat(?:ed|ing)|"
           r"design(?:ed|ing)|download(?:ed|ing)?|chang(?:ed|ing)|animat(?:ed|ing)|had it)\b")
_TOOK = r"\b(?:i|we)(?:'ve|'d)?\s+(?:have\s+|had\s+)?(?:took|taken|shot|filmed|photographed|captured|recorded)\b|\b(?:taken|shot|filmed) (?:on|in|at|by|last|this|yesterday)\b"
# Said to File Mind, not about a file.
_COMMANDS = [("clear", r"(?:start (?:over|again|from scratch)|clear(?: (?:it|that|all|everything|the search))?|new search|forget (?:it|that|everything)|reset)"),
             ("back", r"(?:go back|undo(?: that)?|scratch that|take that back|remove (?:that|the last one)|not that)"),
             ("done", r"(?:that'?s (?:it|all|the one)|stop(?: listening)?|i'?m done|done|thanks?(?: you)?|found it|that is it|got it)")]
_COMMANDS_BN = {"clear": "আবার শুরু করো|নতুন করে|সব মুছো|বাদ দাও সব", "back": "এটা বাদ|এটা বাদ দাও|বাদ দাও|আগেরটা", "done": "হইছে|হয়েছে|ব্যাস|থামো|পাইছি|পেয়েছি|ধন্যবাদ"}


def command(text: str) -> str | None:
    """"start over", "scratch that", "that's it": what to do with the search, when the sentence is nothing else."""
    said = re.sub(r"[.,!?।]+", " ", (text or "").lower().replace("’", "'")).strip()
    said = re.sub(r"^(?:(?:ok|okay|no|yeah|well|now|please|and|so)\s+)+|\s+please$", "", said)
    for name, pattern in _COMMANDS:
        if re.fullmatch(pattern, said) or said in _COMMANDS_BN[name].split("|"):
            return name
    return None


# "Put them in a space called Farm": what was found (or picked) goes together under a name.
_THESE = (r"(?:(?:all|both)\s+(?:of\s+)?)?(?:them|these|those|this|it|everything)(?:\s+(?:all|files?|ones?|pictures?|photos?|images?|videos?|clips?))?"
          r"|(?:the\s+)?(?:selected|chosen|picked)(?:\s+(?:files?|ones?|pictures?|photos?|images?|videos?|clips?))?")
_SPACE = r"(?:space|collection|স্পেস|কালেকশন)"
_NAMED = r"(?:called|named|name|with\s+the\s+name)"
_THESE_BN = (r"(?:এগুলো|এগুলা|এইগুলো|এইগুলা|ওগুলো|ওগুলা|সবগুলো|সবগুলা|সব|এটা|এইটা|এটি|egulo|egula|eigulo|eigula|ogulo|ogula|sobgulo|sobgula|shobgulo|shobgula|"
             r"sob|shob|eta|eita|them|these|this)(?:কে|ke)?")
_PUT_BN = (r"(?:রাখো|রাখ|রাখেন|রাখুন|রেখে\s+দাও|দাও|দেও|যোগ\s+(?:করো|কর|করে\s+দাও)|অ্যাড\s+(?:করো|কর|করে\s+দাও)|বানাও|তৈরি\s+করো|"
           r"rakho|rakh|rakhen|rekhe\s+dao|dao|deo|(?:add|jog)\s+(?:koro|kor|kore\s+dao)|banao|toiri\s+koro)")
_ONE_BN = r"(?:(?:একটা|একটি|নতুন|ekta|ekti|notun|new|a|the)\s+)*"
_TO_SPACE = [re.compile(bangla._n(p), re.I) for p in (
    rf"(?:put|add|move|save|group|collect|drop|throw|place|keep)\s+(?:{_THESE})\s+(?:together\s+)?(?:in|into|to|as|inside|under)\s+(?:(?:a|an|another|one|the|my|new)\s+)*{_SPACE}\s+(?:{_NAMED}\s+)?(?P<name>.+)",
    rf"(?:put|add|move|save|drop|throw|place|keep)\s+(?:{_THESE})\s+(?:in|into|to|inside|under)\s+(?:(?:the|my)\s+)?(?P<name>.+?)\s+{_SPACE}",
    rf"(?:make|create|start)\s+(?:(?:a|an|another|one|new)\s+)*{_SPACE}\s+{_NAMED}\s+(?P<name>.+?)(?:\s+(?:with|from|out\s+of|for)\s+(?:{_THESE}))?",
    rf"(?:{_THESE_BN}\s+)?(?P<name>.+?)\s+(?:নামে|নামের|নাম\s+দিয়ে|name|namer|nam\s+diye)\s+{_ONE_BN}{_SPACE}(?:\s*-?\s*(?:এ|ে|তে|e|te))?\s+(?:{_THESE_BN}\s+)?{_PUT_BN}",
    rf"{_THESE_BN}\s+(?P<name>.+?)\s+{_SPACE}(?:\s*-?\s*(?:এ|ে|তে|e|te))?\s+{_PUT_BN}",
)]


def to_space(text: str) -> str | None:
    """The name of the space that "put them in a space called Farm" asks for, as it was said."""
    said = re.sub(r"[.,!?।\"“”]+", " ", bangla._n(text or "").replace("’", "'"))
    said = re.sub(r"\s+", " ", said).strip()
    said = re.sub(r"^(?:(?:ok|okay|yeah|well|now|please|and|so|then|can you|could you|তাহলে|এখন|এবার|আচ্ছা)\s+)+|\s+(?:please|now|প্লিজ)$", "", said, flags=re.I)
    for rx in _TO_SPACE:
        if m := rx.fullmatch(said):
            name = m.group("name").strip(" '-")[:60].strip()
            if name:
                return name[0].upper() + name[1:] if name == name.lower() else name
    return None


_INSTEAD = re.compile(r"\s*(?:(?:no|nope|nah)(?:\s*[,.]|\s+(?:the|it|it's|its|i|that|wait|sorry|actually)\b)|(?:actually|sorry|wait|i mean)\b|না(?:\s*[,।]|\s+))", re.I)


_EMPTY = {"thing", "things", "one", "ones", "it", "was", "ago", "this", "that", "there", "something", "stuff", "item", "work", "project", "colour", "with", "i", "had", "just",
          "and", "then", "so", "like", "no", "last", "only", "ones", "the", "some", "bit", "lot", "lots", "little", "of", "in", "too", "also", "were", "is", "much", "mostly"}

_VAGUE = r"(?:about|around|roughly|approximately|approx|maybe|probably|perhaps|like|sometime|some time|give or take)"
_VAGUE_MON = r"(?:about|around|roughly|approximately|sometime(?:\s+(?:in|around))?|some time in|probably in|maybe in)"
_WEEKDAYS = ["monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday"]
_MONTH_NAME = ["", "January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"]
_UNIT_DAYS = {"day": 1, "week": 7, "month": 30, "year": 365}

# Folder places people name ("on my desktop"). Some need "my" so "a cat in pictures" stays a search.
_PLACE_LABEL = {"desktop": "Desktop", "downloads": "Downloads", "documents": "Documents", "pictures": "Pictures",
                "videos": "Videos", "music": "Music", "onedrive": "OneDrive", "dropbox": "Dropbox"}
_PLACE_PATS = [r"\b(?:probably\s+|maybe\s+)?(?:on|in|from)\s+(?:my\s+|the\s+)?(desktop|onedrive|dropbox)(?:\s+folder)?\b",
               r"\b(?:probably\s+|maybe\s+)?(?:on|in)\s+(?:my\s+|the\s+)?(downloads?)(?:\s+folder)?\b",
               r"\b(?:probably\s+|maybe\s+)?in\s+my\s+(documents|pictures|videos|music)(?:\s+folder)?\b",
               r"\b(?:probably\s+|maybe\s+)?(?:in|from)\s+the\s+(documents|pictures|videos|music)\s+folder\b"]


def _fuzzy_date(T, today_dt, today0, off, day_start, add_months):
    """Half-remembered times. Returns (after, before, label, soft) or None. Soft windows are already widened:
    search ranks files inside them higher instead of dropping everything outside."""
    D = _DAY
    pre = rf"\b(?:{_PREP}\s+)?"
    ty = today_dt.year

    def month_bounds(mo, y):
        if y is None:
            y = ty if day_start(ty, mo, 1) <= today0 + D else ty - 1
        y2, mo2 = add_months(y, mo, 1)
        return y, day_start(y, mo, 1), day_start(y2, mo2, 1)

    # "about 2 weeks ago", "around a month ago"
    if (m := T.take(pre + _VAGUE + r"\s+(\d+)\s+(day|week|month|year)s?\s+(?:ago|back)\b")):
        n, unit = int(m.group(1)), m.group(2)
        span = n * _UNIT_DAYS[unit] * D
        point = today0 - span
        half = max(span * 0.5, 2 * D)
        return point - half, min(point + half + D, today0 + D), f"About {n} {unit}{'s' if n != 1 else ''} ago", True
    # "a few days ago", "a couple of weeks ago", "several months back"
    if (m := T.take(pre + rf"(?:{_VAGUE}\s+)?(?:a\s+)?(few|couple(?:\s+of)?|several)\s+(day|week|month|year)s?\s+(?:ago|back)\b")):
        how, unit = m.group(1), m.group(2)
        u = _UNIT_DAYS[unit] * D
        if how.startswith("couple"):
            a, b, label = today0 - 3 * u - D, today0 - u + D, f"A couple of {unit}s ago"
        else:
            a, b, label = today0 - 6 * u - D, today0 - u + D, f"A few {unit}s ago"
        return a, max(b, a + D), label, True
    if T.take(pre + r"the other day\b"):
        return today0 - 10 * D, today0 + D, "The other day", True
    if T.take(pre + r"the other week\b"):
        return today0 - 24 * D, today0 - 3 * D, "The other week", True
    if (m := T.take(pre + r"earlier this (year|month|week)\b")):
        unit = m.group(1)
        a = {"year": day_start(ty, 1, 1), "month": day_start(ty, today_dt.month, 1),
             "week": today0 - today_dt.weekday() * D}[unit]
        return a - 3 * D, today0 + D, f"Earlier this {unit}", True
    # "last summer": the most recent season that has finished, widened by two weeks either side
    if (m := T.take(pre + r"(?:the\s+)?(?:last|past|this past)\s+(spring|summer|autumn|fall|winter)\b")):
        season = m.group(1)
        start_m, end_m = {"spring": (3, 6), "summer": (6, 9), "autumn": (9, 12), "fall": (9, 12), "winter": (12, 3)}[season]
        y = ty
        for _ in range(3):
            if season == "winter":
                a, b = day_start(y - 1, 12, 1), day_start(y, 3, 1)
            else:
                a, b = day_start(y, start_m, 1), day_start(y, end_m, 1)
            if b <= today0 + D:
                break
            y -= 1
        return a - 14 * D, b + 14 * D, "Last " + season, True
    # "around March", "early March", "late May 2025", "the end of June"
    if (m := T.take(pre + rf"(?:the\s+)?(early|mid|middle of|late|start of|beginning of|end of)[\s-]+(?:the\s+)?({_MON})\b(?:,?\s+(\d{{4}}))?")) or \
            (m := T.take(pre + rf"{_VAGUE_MON}\s+(?:(early|mid|late)[\s-]+)?({_MON})\b(?:,?\s+(\d{{4}}))?")):
        part = (m.group(1) or "").replace("middle of", "mid").replace("start of", "early").replace("beginning of", "early").replace("end of", "late")
        mo = MONTHS[m.group(2)]
        y, a, b = month_bounds(mo, int(m.group(3)) if m.group(3) else None)
        if part == "early":
            win, word = (a - 5 * D, a + 12 * D), "Early"
        elif part == "mid":
            win, word = (a + 7 * D, a + 23 * D), "Mid"
        elif part == "late":
            win, word = (a + 18 * D, b + 5 * D), "Late"
        else:
            win, word = (a - 10 * D, b + 10 * D), "Around"
        return win[0], win[1], f"{word} {_MONTH_NAME[mo]}" + (f" {y}" if y != ty else ""), True
    # Exact ones: "over the weekend", "last Tuesday"
    if (m := T.take(r"\b(?:(?:on|over|during|from|at)\s+)?(the|this|last|this past|past)\s+weekend\b")):
        sat = today0 - ((today_dt.weekday() - 5) % 7) * D
        if m.group(1) in ("last", "past") and today_dt.weekday() >= 5:
            sat -= 7 * D
        return sat, sat + 2 * D, "Weekend of " + _fmt_day(sat, off), False
    wd = "|".join(_WEEKDAYS)
    if (m := T.take(rf"\b(?:(?:on|from|taken|made|dated)\s+(?:last\s+|this past\s+|past\s+)?|(?:last|this past)\s+)({wd})\b")):
        want = _WEEKDAYS.index(m.group(1))
        back = (today_dt.weekday() - want) % 7 or 7
        a = today0 - back * D
        return a, a + D, f"{m.group(1).title()} {_fmt_day(a, off)}", False
    return None


def _place(T):
    for pat in _PLACE_PATS:
        if (m := T.take(pat)):
            word = m.group(1)
            return "downloads" if word == "download" else word
    return None


def _norm_numbers(t: str) -> str:
    counts = "|".join(sorted(_ONES, key=len, reverse=True))
    t = re.sub(rf"\b({counts})(?=\s*(?:or|to|-)\s*(?:{counts}|\d+)\s+(?:minute|hour|day|week|month|year)s?\b)", lambda m: str(_ONES[m.group(1)]), t)
    t = re.sub(r"\b(?:an?|one)\s+(minute|hour|day|week|month|year)\s+or\s+(?:two|so)\b", lambda m: f"1 or 2 {m.group(1)}s" if m.group(0).endswith("two") else f"1 {m.group(1)}", t)
    # Dictation often separates units and spells out media terms.
    t = re.sub(r"\bframes? (?:per|a) second\b", "fps", t)
    t = re.sub(r"\bten eighty p\b", "1080p", t)
    t = re.sub(r"\bhalf an? (minute|hour)\b", lambda m: "30 seconds" if m.group(1) == "minute" else "30 minutes", t)
    t = re.sub(r"\b(an?|one) (second|minute|hour|day|week|month|year)s?\b", r"1 \2", t)
    tens = "|".join(k for k, v in _ONES.items() if v >= 20)
    ones = "|".join(k for k, v in _ONES.items() if 0 < v < 10)
    t = re.sub(rf"\b({tens})[ -]({ones})\b", lambda m: str(_ONES[m.group(1)] + _ONES[m.group(2)]), t)
    t = re.sub(rf"\b({'|'.join(sorted(_ONES, key=len, reverse=True))})\b(?=\s*(?:seconds?|secs?|minutes?|mins?|hours?|days?|weeks?|months?|years?|"
               rf"mb|gb|kb|tb|fps|megabytes?|gigabytes?|k\b|p\b))", lambda m: str(_ONES[m.group(1)]), t)
    t = re.sub(rf"\b(twenty|thirty)[ -]({'|'.join(k for k in _ORD if _ORD[k] < 10)})\b",
               lambda m: f"{_ONES[m.group(1)] + _ORD[m.group(2)]}th", t)
    t = re.sub(rf"\b({'|'.join(sorted(_ORD, key=len, reverse=True))})\b(?=\s+(?:of\s+)?(?:{_MON})\b)", lambda m: f"{_ORD[m.group(1)]}th", t)
    t = re.sub(rf"\b({_MON})\s+(?:the\s+)?({'|'.join(sorted(_ORD, key=len, reverse=True))})\b", lambda m: f"{m.group(1)} {_ORD[m.group(2)]}th", t)
    t = re.sub(r"\b(\d{1,2})(?:st|nd|rd|th)\b", r"\1", t)         # "5th" -> "5" once the ordinal words are numbers
    return t


class _Text:
    """The sentence being read; each rule takes what it understands out of it."""

    def __init__(self, s: str):
        self.s = s

    def take(self, pattern: str, flags=re.I):
        m = re.search(pattern, self.s, flags)
        if m:
            self.s = (self.s[:m.start()] + " " + self.s[m.end():])
        return m

    def take_all(self, pattern: str, flags=re.I):
        found = list(re.finditer(pattern, self.s, flags))
        self.s = re.sub(pattern, " ", self.s, flags=flags)
        return found


def _utc(ts):
    return datetime.fromtimestamp(ts, timezone.utc).replace(tzinfo=None)


def _fmt_day(ts: float, off: int, year=True) -> str:
    d = _utc(ts + off * 60)
    return f"{d.day} {MON_ABBR[d.month]}" + (f" {d.year}" if year else "")


def _range_label(a: float, b: float, off: int) -> str:
    last = b - 1
    if last - a < _DAY:
        return _fmt_day(a, off)
    da, db_ = _utc(a + off * 60), _utc(last + off * 60)
    if da.year == db_.year:
        return f"{_fmt_day(a, off, False)} – {_fmt_day(last, off)}"
    return f"{_fmt_day(a, off)} – {_fmt_day(last, off)}"


def understand(text: str, now: float, utc_offset_min: int = 0, day_first: bool = True) -> dict:
    off = int(utc_offset_min)
    today_dt = _utc(now + off * 60)

    def day_start(y, m, d) -> float:
        return calendar.timegm(datetime(y, m, d).timetuple()) - off * 60

    def add_months(y, m, n):
        k = y * 12 + (m - 1) + n
        return k // 12, k % 12 + 1

    today0 = day_start(today_dt.year, today_dt.month, today_dt.day)
    original = (text or "").strip()
    low = original.lower().replace("’", "'")
    low, spoken_bangla = bangla.to_english(low)
    low = re.sub(r"[?!;]+", " ", low)
    for _ in range(2):
        low = re.sub(r"\s+", " ", re.sub(_HESITATION, " ", low))
    low = re.sub(r"\bcolou?rs?\b", "colour", low)
    low = _norm_numbers(low)
    low = re.sub(r"\b([48])\s+k\b", r"\1k", low)
    low = re.sub(r"\b(720|1080|2160)\s+p\b", r"\1p", low)
    low = re.sub(r"\b(?:now |and )?(?:show me |give me )?(?:just |only )?(?:the |those |these )?"
                 r"(vertical|horizontal|square|4k|8k|1080p|720p) ones[., ]*$", r"\1", low)
    low = re.sub(r"\b(?:now |and )?(?:show me )?(?:only |just )?(?:the )?(nighttime|night|daytime|outdoor|indoor|sunset) ones\b", r"\1", low)
    out = {"text": "", "phrase": "", "without": None, "filters": {}, "kinds": [], "color": None, "source": None, "favourite": False,
           "soft": {}, "chips": []}
    if (order := command(original)):
        out["command"] = order
        return out
    if (name := to_space(original)):
        out["command"], out["name"] = "space", name
        return out
    if _INSTEAD.match(original):                       # "no, the blue one": takes the place of what was said before
        out["instead"] = True
        low = re.sub(r"^\s*(?:(?:no|nope|nah|actually|sorry|wait|i mean|rather)\b[\s,.]*)+", "", low)
    if not low.strip():
        return out
    T = _Text(" " + low + " ")
    chips = []
    f = out["filters"]

    # ---- fillers at the start ("um can you show me ...")
    for _ in range(6):
        m = re.match(r"^\s*(?:" + "|".join(FILLERS) + r")\b[\s,]*", T.s, re.I)
        if not m or m.end() == 0:
            break
        T.s = " " + T.s[m.end():]

    # ---- favourites
    if T.take(r"\b(?:my\s+)?(?:favou?rites?|favou?rited|starred)\b"):
        out["favourite"] = True
        chips.append(("favourite", "Favourites", "yes"))

    # ---- dates
    date_chip = None

    def set_range(a, b, label=None):
        nonlocal date_chip
        f["after"], f["before"] = float(a), float(b)
        date_chip = label or _range_label(a, b, off)

    soft = out["soft"]
    recent = when.read(T, now, today0)
    fuzzy = (*recent, True) if recent else _fuzzy_date(T, today_dt, today0, off, day_start, add_months)
    m = None if fuzzy else T.take(rf"\b(?:{_PREP}\s+)?(?:the\s+)?(today)\b")
    if fuzzy:
        a, b, label, is_soft = fuzzy
        if is_soft:
            soft["after"], soft["before"] = float(a), float(b)
            chips.append(["date", "Date", label, True])
        else:
            set_range(a, b, label)
    elif m:
        set_range(today0, today0 + _DAY, "Today")
    elif T.take(rf"\b(?:{_PREP}\s+)?yesterday\b"):
        set_range(today0 - _DAY, today0, "Yesterday")
    elif (m := T.take(rf"\b(?:{_PREP}\s+)?(this|last|past|previous)\s+(week|month|year)\b")):
        which, unit = m.group(1), m.group(2)
        if which == "this":
            if unit == "week":
                a = today0 - today_dt.weekday() * _DAY
            elif unit == "month":
                a = day_start(today_dt.year, today_dt.month, 1)
            else:
                a = day_start(today_dt.year, 1, 1)
            set_range(a, today0 + _DAY, "This " + unit)
        else:                                               # "last week/month/year": the previous calendar span
            if unit == "week":
                mon = today0 - today_dt.weekday() * _DAY
                set_range(mon - 7 * _DAY, mon, "Last week")
            elif unit == "month":
                y, mo = add_months(today_dt.year, today_dt.month, -1)
                set_range(day_start(y, mo, 1), day_start(today_dt.year, today_dt.month, 1), "Last month")
            else:
                set_range(day_start(today_dt.year - 1, 1, 1), day_start(today_dt.year, 1, 1), "Last year")
    elif (m := T.take(rf"\b(?:{_PREP}\s+)?(?:the\s+)?(?:last|past|previous)\s+(\d+)\s+(day|week|month|year)s?\b")):
        n, unit = int(m.group(1)), m.group(2)
        if unit == "day":
            a = today0 - (n - 1) * _DAY
        elif unit == "week":
            a = today0 - n * 7 * _DAY
        elif unit == "month":
            y, mo = add_months(today_dt.year, today_dt.month, -n)
            a = day_start(y, mo, min(today_dt.day, 28))
        else:
            a = day_start(today_dt.year - n, today_dt.month, min(today_dt.day, 28))
        set_range(a, today0 + _DAY, f"Last {n} {unit}{'s' if n != 1 else ''}")
    elif (m := T.take(r"\b(\d+)\s+(day|week|month|year)s?\s+ago\b")):
        n, unit = int(m.group(1)), m.group(2)
        if unit == "month":
            y, mo = add_months(today_dt.year, today_dt.month, -n)
            point, span = day_start(y, mo, min(today_dt.day, 28)), n * 30 * _DAY
        elif unit == "year":
            point, span = day_start(today_dt.year - n, today_dt.month, min(today_dt.day, 28)), n * 365 * _DAY
        else:
            span = n * (7 if unit == "week" else 1) * _DAY
            point = today0 - span
        half = max(span * 0.25, _DAY)
        a = point - half
        a -= (a - today0) % _DAY                              # snap to a day start
        b = point + half
        b += (-(b - today0)) % _DAY
        set_range(a, b + (_DAY if b <= a else 0), f"About {n} {unit}{'s' if n != 1 else ''} ago")
    else:
        date_chip = _absolute_dates(T, f, today_dt, today0, off, day_first, day_start, add_months, _range_label)

    if date_chip:
        chips.append(["date", "Date", date_chip, False])

    # ---- "I was working on", "I took": which of a file's dates the time is about
    if date_chip or "after" in soft:
        touch = "taken" if re.search(_TOOK, low) else "worked" if re.search(_WORKED, low) or recent and now - recent[0] < 3 * _DAY else None
        if touch:
            soft["touch"] = touch

    # ---- a folder place ("probably on my desktop"): a soft hint, read before the kinds so "in my videos" is a place
    place = _place(T)
    if place:
        soft["place"] = place
        chips.append(["place", "Place (preferred)", _PLACE_LABEL[place], True])

    # ---- how people half remember things ("I think I saw", "that one", "something with")
    T.take_all(_MEMORY)

    # ---- length of a video or sound
    dur_unit = r"(seconds?|secs?|minutes?|mins?|hours?|hrs?)\b"
    num = r"(\d+(?:\.\d+)?)"

    def secs(v, u):
        return float(v) * next(s for k, s in _UNIT_S.items() if u.startswith(k))
    m = T.take(rf"\b(?:between\s+)?{num}\s*(?:and|to|-|–)\s*{num}\s*{dur_unit}")
    if m:
        lo, hi = secs(m.group(1), m.group(3)), secs(m.group(2), m.group(3))
        f["min_duration"], f["max_duration"] = min(lo, hi), max(lo, hi)
        chips.append(("length", "Length", f"{m.group(1)}–{m.group(2)} {m.group(3)}"))
    else:
        if (m := T.take(rf"\b(?:over|longer than|more than|at least|above|exceeding|longer)\s+{num}\s*{dur_unit}")):
            f["min_duration"] = secs(m.group(1), m.group(2))
            chips.append(("length", "Length", f"Over {m.group(1)} {m.group(2)}"))
        if (m := T.take(rf"\b(?:under|shorter than|less than|at most|below|within|up to|shorter)\s+{num}\s*{dur_unit}")):
            f["max_duration"] = secs(m.group(1), m.group(2))
            chips.append(("length", "Length", f"Under {m.group(1)} {m.group(2)}"))
        if not any(k in f for k in ("min_duration", "max_duration")) and (m := T.take(rf"\b{num}[ -]{dur_unit}(?:\s+long)?")):
            v = secs(m.group(1), m.group(2))
            f["min_duration"], f["max_duration"] = round(v * 0.75, 2), round(v * 1.25, 2)
            chips.append(("length", "Length", f"About {m.group(1)} {m.group(2)}"))

    # ---- file size
    size_unit = r"(kb|mb|gb|tb|kilobytes?|megabytes?|gigabytes?)\b"
    mult = {"k": 1000, "m": 1_000_000, "g": 1_000_000_000, "t": 1_000_000_000_000}
    if (m := T.take(rf"\b(?:over|bigger than|larger than|more than|at least|above|exceeding)\s+{num}\s*{size_unit}")):
        f["min_size"] = int(float(m.group(1)) * mult[m.group(2)[0]])
        chips.append(("size", "Size", f"Over {m.group(1)} {m.group(2).upper()}"))
    if (m := T.take(rf"\b(?:under|smaller than|less than|at most|below|up to)\s+{num}\s*{size_unit}")):
        f["max_size"] = int(float(m.group(1)) * mult[m.group(2)[0]])
        chips.append(("size", "Size", f"Under {m.group(1)} {m.group(2).upper()}"))
    if "min_size" not in f and T.take(r"\bhuge\b(?:\s+files?)?"):
        f["min_size"] = 500_000_000
        chips.append(("size", "Size", "Over 500 MB"))
    if "max_size" not in f and T.take(r"\b(?:tiny|small)\s+files\b"):
        f["max_size"] = 1_000_000
        chips.append(("size", "Size", "Under 1 MB"))

    # ---- resolution, shape, motion, codec
    if T.take(r"\b8k\b"):
        f["min_pixels"] = 7680 * 4320; chips.append(("res", "Resolution", "8K"))
    elif T.take(r"\b(?:4k|uhd|ultra hd|2160p)\b"):
        f["min_pixels"] = 3840 * 2160; chips.append(("res", "Resolution", "4K"))
    elif T.take(r"\b(?:1080p|full hd|fhd|hd)\b"):
        f["min_pixels"] = 1920 * 1080; chips.append(("res", "Resolution", "HD"))
    elif T.take(r"\b720p\b"):
        f["min_pixels"] = 1280 * 720; chips.append(("res", "Resolution", "720p"))
    kind_after = r"(?=\s+(?:videos?|clips?|footage|photos?|images?|pictures?|pics?|reels?|orientation|format|mode)\b)"
    if T.take(r"\b(?:vertical|tall)\b") or T.take(rf"\bportrait\b{kind_after}") or T.take(r"\bportrait\s+(?:orientation|format|mode)\b"):
        f["aspect"] = "portrait"; chips.append(("shape", "Shape", "Vertical"))
    elif T.take(r"\bhorizontal\b") or T.take(rf"\blandscape\b{kind_after}"):
        f["aspect"] = "landscape"; chips.append(("shape", "Shape", "Horizontal"))
    elif T.take(r"\bsquare\b"):
        f["aspect"] = "square"; chips.append(("shape", "Shape", "Square"))
    elif T.take(r"\b(?:widescreen|cinematic|16\s*:\s*9|ultra ?wide)\b"):
        f["aspect"] = "wide"; chips.append(("shape", "Shape", "Widescreen"))
    if (m := T.take(r"\b(\d{2,3})\s*fps\b")):
        n = int(m.group(1)); f["min_fps"] = 50 if n >= 50 else max(int(n * 0.85), 1)
        chips.append(("fps", "Frame rate", f"{n} fps"))
    elif T.take(r"\b(?:high frame ?rate|slow[ -]?mo(?:tion)?|slo[ -]?mo)\b"):
        f["min_fps"] = 50; chips.append(("fps", "Frame rate", "High frame rate"))
    for pat, codec in ((r"\bh\.?264\b|\bavc\b", "h264"), (r"\bhevc\b|\bh\.?265\b", "hevc"), (r"\bav1\b", "av1"),
                       (r"\bprores\b", "prores"), (r"\bvp9\b", "vp9")):
        if T.take(pat):
            f["codec"] = codec; chips.append(("codec", "Codec", codec.upper())); break

    if T.take(r"\bscreen\s*(?:recordings?|records?|captures?\s+videos?)\b"):
        out["source"] = "screenrec"

    # ---- kinds
    kinds = []
    if T.take(r"\bmusic videos?\b"):
        kinds.append("video")
    for k, pat in KIND_WORDS:
        for _ in range(3):
            m = T.take(rf"(?:\b(?:an?|the)\s+)?\b(?:{pat})\b(?:\s+(?:of|with|showing|where|that|about|from)\b)?")
            if not m:
                break
            if k not in kinds:
                kinds.append(k)
    out["kinds"] = kinds
    for k in kinds:
        chips.append(("kind", "Type", _KIND_LABEL[k]))

    # ---- colour
    plain = re.sub(r"\s+", " ", T.s)
    if "black and white" not in plain and "monochrome" not in plain and "b&w" not in plain:
        needs = "|".join(sorted(map(re.escape, _COLOR_NEEDS_WORD), key=len, reverse=True))
        bare = "|".join(sorted(_COLOR_BARE, key=len, reverse=True))
        m = T.take(rf"\b(?:in\s+(?:a\s+)?)?(?:{needs})\s+(?:colou?r(?:ed|s)?|tones?|tinted|hues?|shades?)\b")
        key = None
        found_colours, spot = [], None
        if m:
            spot = m.start()
            word = re.sub(r"^(?:in\s+(?:a\s+)?)", "", m.group(0).strip())
            word = re.sub(r"\s+(?:colou?r(?:ed|s)?|tones?|tinted|hues?|shades?)$", "", word)
            key = _COLOR_NEEDS_WORD.get(word)
            if key:
                found_colours.append(key)
                T.s = T.s[:spot] + f" \u2039{word.replace(' ', '_')}\u203a " + T.s[spot + 1:]
        # Every colour that was named counts; the word leaves a mark where it stood, so the model still reads it in place.
        for _ in range(4):
            m = re.search(rf"(?<!without )(?<!\bno )(?<!\bnot )\b(?:(?:in\s+(?:a\s+)?)?({bare})\s+(?:colou?r(?:ed|s)?|tones?|tinted|hues?|shades?)|({bare}))\b(?!\u203a)", T.s)
            if not m:
                break
            word = m.group(1) or m.group(2)
            T.s = f"{T.s[:m.start()]} \u2039{word.replace(' ', '_')}\u203a {T.s[m.end():]}"
            if _COLOR_BARE[word] not in found_colours:
                found_colours.append(_COLOR_BARE[word])
        if found_colours:
            out["color"] = key = found_colours[0]
            color_chip = ["color", "Colour", ", ".join(_COLOR_LABEL.get(k, k.title()) for k in found_colours), False]
            chips.append(color_chip)
    # ---- how the colours feel: pastel, dark, neon...
    moods = []
    for word in sorted(looks.WORDS, key=len, reverse=True):
        m = re.search(rf"\b{re.escape(word)}(?:\s+(?:colou?r(?:ed|s)?|tones?|hues?|shades?|look|style))?(?!\w)", T.s)
        if m and not (word in ("cool", "cold", "warm", "bright", "faded") and not re.search(r"colour|tone|hue|shade|look|light", m.group(0) + T.s[m.end():m.end() + 9])):
            T.s = f"{T.s[:m.start()]} \u2039{word.replace(' ', '_')}\u203a {T.s[m.end():]}"
            if looks.WORDS[word] not in moods:
                moods.append(looks.WORDS[word])
    if moods:
        soft["moods"] = moods
        chips.append(["mood", "Look", ", ".join(looks.LABEL[k] for k in moods), True])
    # ---- where it came from
    if out["source"]:
        pass
    elif T.take(r"\b(?:exclude|excluding|without|no)\s+(?:ai[ -]?)?generated(?:\s+(?:images|content|ones|files))?\b"):
        out["source"] = "non_generated"
    elif T.take(r"\bscreenshots?\b"):
        out["source"] = "screenshot"
    elif T.take(r"\b(?:from|on)\s+(?:my\s+)?(?:phone|camera|iphone|android)\b"):
        out["source"] = "camera"
    elif T.take(r"\bfrom\s+(?:my\s+)?downloads\b"):
        out["source"] = "downloads"
    else:
        for key, (label, _) in names.LABEL.items():
            if key in _AMBIGUOUS_SOURCES:
                continue
            words = {key.replace("_", " "), label.lower() if key in ("huggingface", "screenrec") or label.lower().startswith("screen") else label.lower().split(" ")[0]} | ({"hf"} if key == "higgsfield" else set())
            alt = "|".join(map(re.escape, words))
            if T.take(rf"\b(?:from|by|made (?:with|in|by)|generated (?:with|by|in)|in|on|using|with)?\s*\b({alt})\b(?:\s+(?:images?|videos?|pics?|clips?|files?|generations?))?"):
                out["source"] = key
                break
    if out["source"]:
        key = out["source"]
        label = "Exclude known generators" if key == "non_generated" else names.LABEL.get(key, (key,))[0]
        chips.append(("source", "Source", label))

    # ---- "without ..."
    rest = re.sub(r"\s+", " ", T.s).strip()
    m = re.search(r"(?:^|\s)(?:without|but not|except|excluding|no)\s+(?:any\s+)?(.+)$", rest)
    if m and (m.start() > 0 or kinds or f or out["color"] or out["source"]):
        out["without"] = rest[m.start(1):].strip(" .,")
        rest = rest[:m.start()].strip()

    # ---- what is left is the search
    everything = [w.strip(".,;:!?") for w in re.split(r"\s+", rest.replace(",", " "))]
    leftover = _tidy([w for w in everything if w and w[0] != "\u2039"])
    leftover = _bare(leftover)
    if all(w in _EMPTY or w in ("a", "an", "the") for w in leftover.split()):
        leftover = ""                                 # "that thing", "the one": nothing to search by meaning
    out["text"] = leftover
    out["phrase"] = _bare(_tidy([w.strip("\u2039\u203a").replace("_", " ") for w in everything if w])) if leftover else ""
    if spoken_bangla and leftover and (typed := bangla.typed(original)):
        out["typed"] = typed                          # a file can carry the word as it was typed in its name
    # A colour beside other content ("a red picture of a car") ranks red higher; a colour alone ("red photos") filters.
    if out["color"] and leftover:
        soft["color"] = out["color"]
        out["color"] = None
        color_chip[1], color_chip[3] = "Colour (preferred)", True
    if out["color"] or soft.get("color"):
        if len(found_colours) > 1:
            soft["colors"] = found_colours
        if leftover and (of := _things_coloured(everything)):
            soft["colors_of"] = of
    if leftover:
        chips.append(("text", "Text", leftover))
    if out["without"]:
        chips.append(("without", "Without", out["without"]))
    out["chips"] = [{"key": c[0], "label": c[1], "value": c[2], "soft": bool(c[3]) if len(c) > 3 else False} for c in chips]
    return out


def _things_coloured(words: list[str]) -> list[str]:
    """The colours said about one thing in the picture ("a red car"), not about the picture ("a cartoon in red")."""
    out = []
    for word, after in zip(words, words[1:]):
        if word.startswith("\u2039") and after[0] != "\u2039" and after not in _EMPTY and after not in GLUE_START:
            key = _COLOR_BARE.get(word.strip("\u2039\u203a").replace("_", " "))
            if key:
                out.append(key)
    return out


def _bare(said: str) -> str:
    """"the one with a truck too" -> "a truck"."""
    said = re.sub(r" (?:too|also|as well)$", "", said)
    return re.sub(r"^(?:the )?ones? (?:with|where|that has|that had|which had|which has) (?=\w)", "", said)


def _tidy(words: list[str]) -> str:
    """The words left to search for, without the lead-ins, loose articles and joining words around them."""
    # Lead-ins can end up in front only once the dates and kinds have been taken out ("from october, photos
    # i'm looking for"), so sweep them again here.
    for _ in range(4):
        before = len(words)
        joined = " ".join(words)
        m = re.match(r"^\s*(?:" + "|".join(FILLERS) + r")\b[\s,]*", joined, re.I)
        if not m or m.end() == 0:
            break
        words = [w for w in re.split(r"\s+", joined[m.end():]) if w]
        if len(words) == before:
            break
    while words and words[0] in GLUE_START:
        words.pop(0)
    while words and words[-1] in GLUE_END:
        words.pop()
    # an article left in front of another article or glue word lost its noun ("a a car", "a from")
    words = [w for i, w in enumerate(words) if not (w in ("a", "an", "the") and i + 1 < len(words) and
                                                     (words[i + 1] in ("a", "an", "the") or words[i + 1] in GLUE_START))]
    if all(w in ("a", "an", "the") for w in words):
        words = []                                    # only an article is left: nothing to search by meaning
    return " ".join(words).strip(" .,")


def _absolute_dates(T, f, today_dt, today0, off, day_first, day_start, add_months, range_label):
    """'5th August', 'August 5 2024', '5/8', 'in March', 'since 2023', 'between 1 and 5 May', 'from X to Y'."""
    year_now = today_dt.year
    s = T.s
    spans = []                          # (start, end, y, m, d or None, text span start, end)

    def past_year(mo, d=None):
        y = year_now
        if d is not None:
            try:
                if day_start(y, mo, d) > today0 + _DAY:
                    y -= 1
            except ValueError:
                pass
        elif day_start(y, mo, 1) > today0 + _DAY:
            y -= 1
        return y

    def day_range(y, mo, d):
        try:
            a = day_start(y, mo, d)
        except ValueError:
            return None
        return a, a + _DAY

    pats = [
        rf"\b(\d{{1,2}})\s+(?:of\s+)?({_MON})\b(?:,?\s+(\d{{4}}))?",           # 5 august [2024]
        rf"\b({_MON})\s+(\d{{1,2}})\b(?!\s*(?::|\d))(?:,?\s+(\d{{4}}))?",         # august 5 [2024]
    ]
    found = []
    for i, p in enumerate(pats):
        for m in re.finditer(p, s, re.I):
            d, mo, y = (int(m.group(1)), MONTHS[m.group(2).lower()], m.group(3)) if i == 0 else (int(m.group(2)), MONTHS[m.group(1).lower()], m.group(3))
            if not 1 <= d <= 31:
                continue
            yy = int(y) if y else past_year(mo, d)
            r = day_range(yy, mo, d)
            if r:
                found.append((m.start(), m.end(), r))
    for m in re.finditer(r"\b(\d{1,2})/(\d{1,2})(?:/(\d{2,4}))?\b|\b(\d{1,2})[./-](\d{1,2})[./-](\d{2,4})\b", s):
        g = m.groups()
        a, b, y = (g[0], g[1], g[2]) if g[0] else (g[3], g[4], g[5])
        d, mo = (int(a), int(b)) if day_first else (int(b), int(a))
        if not (1 <= mo <= 12 and 1 <= d <= 31):
            if day_first and 1 <= int(b) <= 31 and 1 <= int(a) <= 12:
                d, mo = int(b), int(a)
            else:
                continue
        yy = (int(y) + 2000 if y and len(y) == 2 else int(y)) if y else past_year(mo, d)
        r = day_range(yy, mo, d)
        if r:
            found.append((m.start(), m.end(), r))
    # a month on its own ("in March", "March 2024"); "may"/"march" need a helper word
    covered = [(a, b) for a, b, _ in found]
    for m in re.finditer(rf"\b(?:{_PREP}\s+)?({_MON})\b(?:,?\s+(\d{{4}}))?", s, re.I):
        word = m.group(1).lower()
        if any(a <= m.start(1) < b for a, b in covered):
            continue
        if word in ("may", "march", "mar") and not (m.group(2) or re.match(rf"\s*{_PREP}\s", m.group(0), re.I)):
            continue
        mo = MONTHS[word]
        y = int(m.group(2)) if m.group(2) else past_year(mo)
        y2, mo2 = add_months(y, mo, 1)
        found.append((m.start(), m.end(), (day_start(y, mo, 1), day_start(y2, mo2, 1))))
        covered.append((m.start(), m.end()))
    for m in re.finditer(r"\b(?:in|from|during|of|since|before|after|until|year)\s+((?:19|20)\d\d)\b", s, re.I):
        if any(a <= m.start(1) < b for a, b in covered):
            continue
        y = int(m.group(1))
        found.append((m.start(), m.end(), (day_start(y, 1, 1), day_start(y + 1, 1, 1))))
        covered.append((m.start(), m.end()))
    if not found:
        return None
    found.sort()
    # drop overlaps, keep the first of each
    clean = []
    for it in found:
        if not clean or it[0] >= clean[-1][1]:
            clean.append(it)
    first = clean[0]
    before_txt = s[max(0, first[0] - 14):first[0] + 14].lower()
    # a range: "between X and Y" / "from X to Y|until Y"
    if len(clean) >= 2:
        gap = s[clean[0][1]:clean[1][0]].lower()
        lead = s[max(0, clean[0][0] - 9):clean[0][0]].lower()
        if re.fullmatch(r"\s*(?:and|to|until|till|through|-|–)\s*", gap) and re.search(r"(between|from)\s*$", lead + s[clean[0][0]:clean[0][0]]) or \
                re.fullmatch(r"\s*(?:and|to|until|till|through|-|–)\s*", gap):
            a, b = clean[0][2][0], clean[1][2][1]
            T.s = s[:clean[0][0]] + " " + s[clean[1][1]:]
            T.s = re.sub(r"\bbetween\b", " ", T.s, count=1) if "between" in lead else T.s
            f["after"], f["before"] = float(a), float(b)
            return range_label(a, b, off)
    a, b = first[2]
    text = s[first[0]:first[1]].lower()
    kw = re.match(r"\s*(since|before|after|until|till)\b", text)
    lead = None if kw else re.search(r"\b(since|before|after|until|till)\s+(?:the\s+)?$", s[:first[0]].lower() + " ")
    if lead:                                    # the keyword sits just before the date: take it out too
        kw = lead
        T.s = s[:lead.start()] + " " + s[first[1]:]
    else:
        T.s = s[:first[0]] + " " + s[first[1]:]
    if kw:
        w = kw.group(1)
        if w == "since":
            f["after"] = float(a); label = "Since " + _fmt_day(a, off)
        elif w == "after":
            f["after"] = float(b); label = "After " + _fmt_day(b - 1, off)
        else:
            f["before"] = float(a if w == "before" else b); label = ("Before " if w == "before" else "Until ") + _fmt_day(a, off)
        return label
    f["after"], f["before"] = float(a), float(b)
    return range_label(a, b, off)

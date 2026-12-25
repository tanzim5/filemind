"""Bangla, and Bangla typed in Latin letters, turned into the plain English the question reader understands.

"২ মাস আগে একটা লাল রঙের কার্টুনে কাজ করতেছিলাম" -> "2 months ago a red colour cartoon worked on". People mix the two languages in
one sentence, so only the words that are known here change and everything else stays as it was said. A word list, not a
translator: it holds how people name times, colours, kinds of files and the things most pictures show.

to_english(text) -> (text, whether anything was Bangla)"""
import re
import unicodedata
from difflib import SequenceMatcher
from functools import lru_cache

_n = lambda s: unicodedata.normalize("NFC", s)      # য় can be stored two ways; one of them is used everywhere here

_DIGITS = str.maketrans("০১২৩৪৫৬৭৮৯", "0123456789")
_LETTERS = "\u0980-\u09ff\u200c\u200d"


def _table(text: str) -> dict:
    """'a b c = english' lines -> {a: english, b: english, c: english}; nothing after '=' drops the word."""
    out = {}
    for line in text.strip().splitlines():
        keys, _, value = line.partition("=")
        for key in keys.split():
            out[_n(key)] = value.strip()
    return out


_NUM = _table("""
এক একটা একটি = 1
দেড় = 1.5
দুই দু দুইটা দুটি দুটো = 2
আড়াই = 2.5
তিন তিনটা তিনটি = 3
চার = 4
পাঁচ পাচ = 5
ছয় = 6
সাত = 7
আট = 8
নয় = 9
দশ = 10
এগারো = 11
বারো = 12
পনেরো পনের = 15
বিশ কুড়ি = 20
পঁচিশ = 25
ত্রিশ = 30
চল্লিশ = 40
পঞ্চাশ = 50
""")
_UNIT = _table("""
সেকেন্ড = second
মিনিট = minute
ঘণ্টা ঘন্টা = hour
দিন = day
সপ্তাহ হপ্তা = week
মাস = month
বছর বৎসর = year
""")
_MONTH = _table("""
জানুয়ারি জানুয়ারী = january
ফেব্রুয়ারি ফেব্রুয়ারী = february
মার্চ = march
এপ্রিল = april
মে = may
জুন = june
জুলাই = july
আগস্ট অগাস্ট = august
সেপ্টেম্বর = september
অক্টোবর = october
নভেম্বর = november
ডিসেম্বর = december
""")
_WEEKDAY = _table("""
শনিবার = saturday
রবিবার রোববার = sunday
সোমবার = monday
মঙ্গলবার = tuesday
বুধবার = wednesday
বৃহস্পতিবার = thursday
শুক্রবার = friday
""")

# Said about a file, not about what it shows. An empty meaning drops the word.
_TALK = _table("""
আমি আমার আমরা আমাদের আমাকে তুমি আপনি সে তার তখন যখন এখন যে যেটা যেই সেই ওই ঐ এই সেটা সেটাতে ওইটা ঐটা এইটা এটা ওটা =
একটা একটি একটু কোনো কোন কিছু যেন তো না নাই হ্যাঁ আচ্ছা মানে আরকি আর কি কী ভাই প্লিজ দয়া হয়তো বোধহয় সম্ভবত মনে হয় আছে ছিল ছিলো ছিলাম =
হইতে হবে হতে পারে করে করা করার করতে দাও দেন দেখাও দেখান দেখি খুঁজে খুঁজ খুঁজো খোঁজো বের চাই লাগবে যেখানে মধ্যে ভিতরে ভেতরে ছিলোনা নিয়ে নিয়া থেকে জন্য দিয়ে দিয়া =
দেওয়া দেয়া হইছিল হয়েছিল হইছে হয়েছে ধরনের টাইপের টাইপ রকমের রকম উমুক অমুক ডিটেইলস ডিটেলস জিনিস জিনিসটা মতো মত মতন =
এবং ও সাথে সঙ্গে সহ = with
অথবা বা = or
ছাড়া বাদে = without
শুধু খালি কেবল = only
""")
_KIND = _table("""
ফাইল = file
ছবি ফটো ইমেজ পিকচার = picture
ভিডিও ক্লিপ ফুটেজ = video
গান মিউজিক = song
অডিও সাউন্ড আওয়াজ = sound
ডকুমেন্ট ডক পিডিএফ = document
স্ক্রিনশট = screenshot
ড্রয়িং আঁকা = drawing
পেইন্টিং = painting
কার্টুন = cartoon
অ্যানিমেশন এনিমেশন = animation
থ্রিডি = 3d
লোগো = logo
পোস্টার = poster
ব্যানার = banner
ওয়েবসাইট = website
ডিজাইন = design
বিজ্ঞাপন এড অ্যাড = ad
""")
_COLOUR = _table("""
লাল রেড = red
নীল ব্লু = blue
সবুজ গ্রিন গ্রীন = green
হলুদ ইয়েলো = yellow
কমলা অরেঞ্জ = orange
বেগুনি বেগুনী পার্পল পারপেল = purple
গোলাপি গোলাপী পিঙ্ক পিংক = pink
কালো কালা ব্ল্যাক = black
সাদা হোয়াইট = white
ধূসর ছাই গ্রে = grey
বাদামি বাদামী খয়েরি খয়েরী ব্রাউন = brown
আকাশি আকাশী = light blue
সোনালি সোনালী গোল্ডেন = golden
ফিরোজা টিল = teal
প্যাস্টেল পেস্টেল পাস্টেল = pastel
নিয়ন = neon
উজ্জ্বল ব্রাইট = bright
রঙিন রঙ্গিন কালারফুল = colourful
গাঢ় গাড় ডার্ক অন্ধকার = dark
হালকা লাইট = light
সাদাকালো = black and white
রং রঙ রঙ্গ কালার = colour
""")
# What pictures show. Nouns and a few plain adjectives, English where the English word is what people say.
_THING = _table("""
মানুষ লোক = person
ছেলে = boy
মেয়ে = girl
মহিলা নারী = woman
পুরুষ = man
বাচ্চা শিশু = child
বুড়ো বৃদ্ধ = old man
মুখ চেহারা = face
চোখ = eyes
চুল = hair
হাত = hand
দাড়ি = beard
পরিবার = family
বন্ধু বন্ধুরা = friends
কৃষক চাষি চাষী = farmer
জেলে = fisherman
শাড়ি = saree
শার্ট জামা = shirt
পাঞ্জাবি = punjabi kurta
জুতা জুতো = shoes
টুপি = hat
চশমা = glasses
ঘড়ি = watch
ব্যাগ = bag
গরু গাভী = cow
ছাগল = goat
মুরগি মুরগী = chicken
হাঁস = duck
মাছ = fish
কুকুর = dog
বিড়াল = cat
পাখি = bird
ঘোড়া = horse
হাতি = elephant
বাঘ = tiger
সিংহ = lion
প্রজাপতি = butterfly
গাছ = tree
গাছপালা = trees
পাতা = leaves
ফুল = flowers
ঘাস = grass
ফল = fruit
আম = mango
কলা = banana
আপেল = apple
অ্যাভোকাডো এভোকাডো = avocado
কাঁঠাল = jackfruit
লিচু = lychee
সবজি = vegetables
ধান = rice paddy
ভাত = rice
বাগান = garden orchard
বন জঙ্গল = forest
মাঠ = field
ক্ষেত খেত = farm field
খামার = farm
গ্রাম = village
শহর = city
রাস্তা = road
নদী = river
নদীর = river
সমুদ্র সাগর = sea
সৈকত = beach
পুকুর = pond
লেক হ্রদ = lake
পানি জল = water
পাহাড় = mountain
আকাশ = sky
মেঘ = clouds
বৃষ্টি = rain
সূর্য = sun
সূর্যাস্ত = sunset
সূর্যোদয় = sunrise
চাঁদ = moon
তারা = stars
আগুন = fire
ধোঁয়া = smoke
কুয়াশা = fog
বরফ = ice snow
আলো = light
ছায়া = shadow
রাত রাতের = night
বাড়ি বাসা ঘর = house
রুম কামরা = room
বেডরুম = bedroom
রান্নাঘর = kitchen
অফিস = office
স্কুল = school
দোকান = shop
বাজার = market
মসজিদ = mosque
মন্দির = temple
বিল্ডিং দালান = building
জানালা = window
দরজা = door
চেয়ার = chair
টেবিল = table
বিছানা খাট = bed
বই = book
কলম = pen
ফোন মোবাইল = phone
কম্পিউটার ল্যাপটপ = computer
স্ক্রিন = screen
ক্যামেরা = camera
গাড়ি কার = car
বাস = bus
ট্রেন = train
সাইকেল = bicycle
মোটরসাইকেল বাইক = motorcycle
রিকশা রিক্সা = rickshaw
নৌকা = boat
জাহাজ = ship
প্লেন বিমান = plane
চাকা = wheel
খাবার = food
চা = tea
কফি = coffee
কেক = cake
ক্রিম = cream
বোতল = bottle
বক্স বাক্স = box
খেলনা = toy
পুতুল = doll
যন্ত্র মেশিন = machine
রোবট = robot
সুপারহিরো = superhero
টাকা = money
পতাকা = flag
বিয়ে বিয়ের = wedding
পার্টি = party
খেলা = game sport
ফুটবল = football
ক্রিকেট = cricket
নাচ = dancing
হাসি হাসছে হাসতেছে = smiling
দৌড় দৌড়াচ্ছে = running
কান্না কাঁদছে = crying
বসে বসা = sitting
দাঁড়িয়ে দাঁড়ানো = standing
হাঁটছে = walking
ঘুমাচ্ছে = sleeping
সুন্দর = beautiful
পুরনো পুরানো পুরোনো = old
নতুন = new
বড় = big
ছোট = small
লম্বা = tall
গোল = round
ভেজা = wet
শুকনা শুকনো = dry
অনেক = many
অনেকগুলো = many
দুইজন = two people
চরিত্র ক্যারেক্টার = character
নাচছে নাচতেছে নাচতেসে নাচানাচি = dancing
গাইছে গাচ্ছে = singing
খাচ্ছে খাইতেছে = eating
পড়ছে পড়তেছে = reading
উড়ছে উড়তেছে = flying
সাঁতার = swimming
লাফ লাফাচ্ছে = jumping
পরা পরনে পরে = wearing
দাড়িওয়ালা = with a beard
চশমাপরা = with glasses
রাগী রাগ = angry
ভয় ভয়ংকর ভয়ানক = scary
দুঃখ মনখারাপ = sad
খুশি আনন্দ = happy
প্রেম ভালোবাসা = love
নায়ক হিরো = hero
নায়িকা = actress
রাজা = king
রানী রানি = queen
ভূত = ghost
পরী = fairy
ডাক্তার = doctor
পুলিশ = police
শিক্ষক টিচার = teacher
ছাত্র ছাত্রী = student
শ্রমিক = worker
মা আম্মু = mother
বাবা আব্বু = father
দাদা দাদু নানা = grandfather
দাদি নানি নানী = grandmother
ভাইবোন = siblings
বর = groom
বউ বৌ কনে = bride
মহিষ = buffalo
ভেড়া = sheep
বানর বাঁদর = monkey
সাপ = snake
ব্যাঙ = frog
মৌমাছি = bee
পিঁপড়া = ant
কাক = crow
কবুতর = pigeon
ইলিশ = hilsa fish
চিংড়ি = shrimp
গোলাপ = rose
সূর্যমুখী = sunflower
শাপলা = water lily
কাশফুল = white kans grass flowers
নারিকেল নারকেল ডাব = coconut
তালগাছ = palm tree
বাঁশ = bamboo
তরমুজ = watermelon
আনারস = pineapple
পেঁপে = papaya
পেয়ারা = guava
কমলালেবু = orange fruit
লেবু = lemon
আলু = potato
টমেটো = tomato
মরিচ = chilli
পেঁয়াজ = onion
ডিম = egg
মাংস গোশত = meat
রুটি = bread
মিষ্টি = sweets
বিরিয়ানি = biryani
দুধ = milk
ঝড় = storm
বজ্রপাত বিদ্যুৎ = lightning
বন্যা = flood
ঝর্ণা ঝরনা = waterfall
দ্বীপ = island
মরুভূমি = desert
শীত শীতকাল = winter
গরমকাল গ্রীষ্ম = summer
বর্ষা বর্ষাকাল = rainy season
বসন্ত = spring season
শরৎ = autumn
সকালবেলা ভোর = early morning
বিকেলবেলা = afternoon light
সন্ধ্যা সন্ধ্যাবেলা গোধূলি = dusk
সেতু ব্রিজ = bridge
টাওয়ার = tower
স্টেশন = station
বিমানবন্দর এয়ারপোর্ট = airport
হাসপাতাল = hospital
কারখানা ফ্যাক্টরি = factory
গুদাম = warehouse
উঠান = courtyard
ছাদ = roof
দেয়াল ওয়াল = wall
সিঁড়ি = stairs
মেঝে = floor
বারান্দা = balcony
গলি = alley
হোটেল রেস্টুরেন্ট = restaurant
চায়ের = tea
কাপ = cup
গ্লাস = glass
প্লেট থালা = plate
চামচ = spoon
ছুরি = knife
হাঁড়ি পাতিল = cooking pot
ছাতা = umbrella
আয়না = mirror
ঘুড়ি = kite
বেলুন = balloon
উপহার গিফট = gift
চাবি = key
তালা = lock
মোমবাতি = candle
বাতি ল্যাম্প = lamp
পাখা ফ্যান = fan
পোশাক কাপড় ড্রেস = clothes
লুঙ্গি = lungi
গহনা গয়না = jewellery
আংটি = ring
মালা হার = necklace
মুকুট = crown
মুখোশ মাস্ক = mask
তলোয়ার = sword
বন্দুক = gun
ট্রাক = truck
ট্রাক্টর = tractor
অটো সিএনজি = auto rickshaw
লঞ্চ ফেরি = ferry
রকেট = rocket
গ্রহ = planet
মহাকাশ = space
ঈদ = eid
পূজা পুজা = puja festival
মেলা = fair
জন্মদিন = birthday
মিছিল = procession
যুদ্ধ = war
মিউজিয়াম জাদুঘর = museum
মূর্তি ভাস্কর্য = statue
মাটি = soil
পাথর = stone
কাঠ = wood
ইট = brick
লোহা = iron
কাগজ = paper
বালি = sand
ঢেউ = waves
জাল = fishing net
কাদা = mud
ধুলা = dust
কাছাকাছি ক্লোজআপ = close-up
ভাঙা = broken
খালি = empty
ভরা = full
মোটা = fat
চিকন = thin
পরিষ্কার = clean
ময়লা = dirty
গরম = hot
ঠান্ডা = cold
একজন = one person
লেখা টেক্সট = text
দাগ = marks
ব্যাকগ্রাউন্ড = background
টেক্সচার = texture
আইকন = icon
বাটন = button
""")
_PLACE = _table("""
নিচে নীচে = under
উপরে ওপরে উপর ওপর = above
পাশে = next to
সামনে = in front of
পেছনে পিছনে = behind
কাছে = near
""")

_WORDS = {**_NUM, **_UNIT, **_MONTH, **_WEEKDAY, **_THING, **_COLOUR, **_KIND, **_TALK, **_PLACE}
for _k in ("একটা", "একটি"):
    _WORDS[_n(_k)] = "a"
_WORDS[_n("মে")] = "may"
# Endings that change a word's role, longest first: "ছবিগুলোর" -> "ছবি", "রঙের" -> "রঙ", "গাছে" -> "গাছ".
_ENDINGS = [_n(e) for e in ("গুলোতে", "গুলোর", "গুলোকে", "গুলার", "গুলো", "গুলা", "গুলি", "টাকে", "টাতে", "টার", "টির", "টায়", "টা", "টি",
                            "দের", "য়ের", "ের", "েতে", "েও", "কে", "তে", "য়", "ে", "র", "ই", "ও")]

_num = "|".join(sorted(map(re.escape, _NUM), key=len, reverse=True))
_unit = "|".join(sorted(map(re.escape, _UNIT), key=len, reverse=True))
_ago = _n(r"আগ(?:েরটা|েরটায়|েকার|ের|েই|ে)")
_B = rf"(?<![{_LETTERS}])"
_E = rf"(?![{_LETTERS}])"


def _rx(pattern: str):
    return re.compile(_B + "(?:" + _n(pattern) + ")" + _E)


def _amount(word: str) -> str:
    return _NUM.get(word, word)


def _ago_text(m) -> str:
    return f" {_amount(m.group(1))} {_UNIT[m.group(2)]}s ago "


# Whole phrases, read before single words.
_PHRASES = [
    (re.compile(_B + _n(r"(?:প্রায়|মোটামুটি|আনুমানিক|মেবি|হয়তো|ধরো)") + _E + r"(?=\s*(?:\d|" + _num + r"))"), " about "),
    (re.compile(_B + rf"(\d+(?:\.\d+)?|{_num})\s*(?:{_n('টা')}\s*)?({_unit})(?:{_n('খানেক')})?(?:{_n('ের')})?\s*{_ago}" + _E), _ago_text),
    (re.compile(_B + rf"({_unit})\s*{_n('খানেক')}\s*{_ago}" + _E), lambda m: f" about 1 {_UNIT[m.group(1)]} ago "),
    (re.compile(_B + _n(r"আধা?\s*ঘণ্?ন?্?টা") + r"\s*" + _ago + _E), " 30 minutes ago "),
    (re.compile(_B + _n(r"(?:কয়েক|কিছু)\s*") + rf"({_unit})\s*{_ago}" + _E), lambda m: f" a few {_UNIT[m.group(1)]}s ago "),
    (re.compile(_B + _n(r"(?:একটু|কিছুক্ষণ|কিছুক্ষন|খানিক|খানিকক্ষণ)\s*") + _ago + _E), " a little while ago "),
    (_rx(r"এই\s*মাত্র|এইমাত্র|মাত্রই"), " just now "),
    (re.compile(_B + _n(r"(?:অনেক|বহু)\s*(?:দিন|কাল|বছর)?\s*") + _ago + _E), " a long time ago "),
    (_rx(r"(?:গত|গেলো|গেল|আগের|শেষ)\s*সপ্তাহ(?:ে|ের|েও)?"), " last week "),
    (_rx(r"(?:গত|গেলো|গেল|আগের)\s*মাস(?:ে|ের)?"), " last month "),
    (_rx(r"(?:গত|গেলো|গেল|আগের)\s*বছর(?:ে|ের)?"), " last year "),
    (_rx(r"এই\s*সপ্তাহ(?:ে|ের)?"), " this week "),
    (_rx(r"এই\s*মাস(?:ে|ের)?"), " this month "),
    (_rx(r"এই\s*বছর(?:ে|ের)?"), " this year "),
    (_rx(r"(?:গত|গতকাল|কালকে?|কাল)\s*রাত(?:ে|ের)?"), " last night "),
    (_rx(r"(?:গতকাল|কালকে|কাল)\s*সকাল(?:ে|ের)?"), " yesterday morning "),
    (_rx(r"(?:গতকাল|কালকে|কাল)\s*(?:দুপুর|বিকাল|বিকেল)(?:ে|ের)?"), " yesterday afternoon "),
    (_rx(r"(?:গতকাল|কালকে|কাল)\s*সন্ধ্যা(?:য়|র)?"), " yesterday evening "),
    (_rx(r"(?:আজ|আজকে)?\s*সকাল(?:ে|ের)"), " this morning "),
    (_rx(r"(?:আজ|আজকে)?\s*(?:দুপুর|বিকাল|বিকেল)(?:ে|ের)"), " this afternoon "),
    (_rx(r"(?:আজ|আজকে)\s*(?:সন্ধ্যা(?:য়|র)?|রাত(?:ে|ের)?)"), " this evening "),
    (_rx(r"গতকাল(?:ের|কে)?|গত\s*কাল(?:কে|ের)?|কালকে(?:র)?|কাল"), " yesterday "),
    (_rx(r"আজকে(?:র)?|আজ"), " today "),
    (_rx(r"(?:গত\s*)?পরশু(?:দিন|র)?"), " 2 days ago "),
    (_rx(r"গত\s*(?=[^\s]*বার)"), " last "),
    (re.compile(_B + "(" + "|".join(sorted(_MONTH, key=len, reverse=True)) + ")" + _n(r"(?:ের|র)?\s*(?:দিকে|আশেপাশে)") + _E),
     lambda m: f" around {_MONTH[m.group(1)]} "),
    (re.compile(_B + "(" + "|".join(sorted((k for k in _MONTH if len(k) > 2), key=len, reverse=True)) + ")" + _n(r"(?:ে|ের|তে|র)?\s*(?:মাসে|মাসের)?") + _E),
     lambda m: f" in {_MONTH[m.group(1)]} "),
    (_rx(r"মে\s*মাস(?:ে|ের)?"), " in may "),
    (_rx(r"সাদা\s*-?\s*কালো|সাদাকালো"), " black and white "),
    # what was done with the file
    (_rx(r"(?:কাজ|এডিট|এডিটিং|ডিজাইন|রেন্ডার)\s*(?:টা\s*)?কর[ঀ-৿]*"), " worked on "),
    (_rx(r"ডাউনলোড\s*(?:দি|কর)[ঀ-৿]*"), " downloaded "),
    (_rx(r"বানা(?:ই|চ্ছি|তে)[ঀ-৿]*|বানিয়ে[ঀ-৿]*|তৈরি\s*কর[ঀ-৿]*"), " worked on "),
    (_rx(r"খুল(?:ে|ছি|তে)[ঀ-৿]*|ওপেন\s*কর[ঀ-৿]*"), " opened "),
    (_rx(r"(?:ছবি|ভিডিও)\s*তুল[ঀ-৿]*"), " picture i took "),
    (_rx(r"শুট\s*কর[ঀ-৿]*"), " i shot "),
    (_rx(r"দেখ(?:ছি|েছি|তেছি|সি)[ঀ-৿]*"), " i saw "),
]
_BANGLA_RUN = re.compile(f"[{_LETTERS}]+")
# "পানির নিচে" (water-of under) -> "under water"
_POST = re.compile(rf"([{_LETTERS}]+{_n('র')})\s+(" + "|".join(sorted(_PLACE, key=len, reverse=True)) + ")" + _E)


def _word(w: str) -> str:
    """One Bangla word in English, looking under its endings; unknown ones stay as they are."""
    if w in _WORDS:
        return _WORDS[w]
    stem = w
    for _ in range(2):
        for end in _ENDINGS:
            if stem.endswith(end) and len(stem) - len(end) >= 2:
                stem = stem[: -len(end)]
                break
        else:
            break
        if stem in _WORDS:
            return _WORDS[stem]
    # a verb about the person ("করতেছিলাম", "রাখছিলাম") says nothing about the picture
    return "" if re.search(_n(r"(?:ছিলাম|সিলাম|তেছি|েছি|চ্ছি|ছিলো|ছিল|লাম)$"), w) else w


# ---- the sound of a word, the same for both scripts --------------------------------------------------------------------
# নদী, nodi and nadi; মহিলা, mohila and mohilaa. Everyone spells Bangla in Latin letters their own way, so a word is known by a
# rough key of its sound: one letter for each family of consonants, no doubled letters, and no "o", which is what the
# unwritten vowel turns into (or does not).
_SOUNDS = {**{_n(k): v for k, v in (pair.split(":") for pair in
           "ক:k খ:K গ:g ঘ:g ঙ:N চ:c ছ:c জ:j ঝ:j ঞ:n ট:t ঠ:T ড:d ঢ:d ণ:n ত:t থ:T দ:d ধ:d ন:n প:p ফ:f ব:b ভ:v ম:m য:j র:r ল:l শ:s ষ:s স:s হ:h "
           "ৎ:t ং:N ঁ: ঃ: অ: আ:a ই:i ঈ:i উ:u ঊ:u ঋ:ri এ:e ঐ:i ও: ঔ:u া:a ি:i ী:i ু:u ূ:u ৃ:ri ে:e ৈ:i ো: ৌ:u".split(" "))}}
_LATIN = [("chh", "c"), ("ch", "c"), ("sh", "s"), ("kh", "K"), ("gh", "g"), ("jh", "j"), ("th", "T"), ("dh", "d"), ("ph", "f"), ("bh", "v"), ("rh", "r"),
          ("ng", "N"), ("ee", "i"), ("oo", "u"), ("aa", "a"), ("ck", "k"), ("q", "k"), ("x", "ks"), ("z", "j"), ("w", ""), ("y", ""), ("o", "")]


def _squeeze(s: str) -> str:
    return re.sub(r"(.)\1+", r"\1", s)


def _plain_letters(word: str) -> str:
    w = _n(word).replace(_n("ড়"), "র").replace(_n("ঢ়"), "র").replace(_n("য়"), "")
    w = w.replace(_n("অ্যা"), "A").replace("ক্ষ", "খ").replace("জ্ঞ", "গ").replace("র্য", "রজ")
    w = re.sub("(?<=[সশদতজহ])্ব", "", w).replace("্য", "")
    return w


def _sound(word: str) -> str:
    """The key of a Bangla word."""
    return _squeeze("".join("e" if c == "A" else _SOUNDS.get(c, "") for c in _plain_letters(word))).replace("Ng", "N")


_SPELLED = {**{k: v for k, v in _SOUNDS.items() if v}, **dict(zip("খচছঠথশষভঘধঝংও", ["kh", "ch", "chh", "th", "th", "sh", "sh", "bh", "gh", "dh", "jh", "ng", "o"])),
            _n("ো"): "o", _n("ৌ"): "ou", _n("ঐ"): "oi", _n("ৈ"): "oi", "ঙ": "ng", "A": "a"}


_OU = (_n("ৌ"), "ঔ")


def _spell(word: str, unwritten: str = "o") -> str:
    """A Bangla word the way most people type it: নদী -> nodi (or nadi)."""
    w, out = _plain_letters(word), ""
    for i, c in enumerate(w):
        out += "au" if unwritten == "a" and c in _OU else _SPELLED.get(c, "")
        after = w[i + 1:i + 2]
        if "ক" <= c <= "হ" and after and "ক" <= after <= "হ" and i + 2 < len(w):          # a bare consonant before another one
            out += unwritten
    return out.replace("ngg", "ng")


def _sound_latin(word: str) -> str:
    if len(word) > 2 and word[-1] == "y" and word[-2] not in "aeiou":
        word = word[:-1] + "i"
    for a, b in _LATIN:
        word = word.replace(a, b)
    return _squeeze(word).replace("Ng", "N")


# ---- Bangla in Latin letters ------------------------------------------------------------------------------------------
_L_UNIT = {"minute": "minute", "minit": "minute", "min": "minute", "ghonta": "hour", "ghanta": "hour", "gonta": "hour", "hour": "hour",
           "din": "day", "day": "day", "shoptaho": "week", "shoptah": "week", "soptaho": "week", "saptaho": "week", "week": "week",
           "mash": "month", "mas": "month", "month": "month", "bochor": "year", "bosor": "year", "bochhor": "year", "year": "year"}
_L_NUM = {"ek": "1", "dui": "2", "tin": "3", "char": "4", "pach": "5", "panch": "5", "choy": "6", "chhoy": "6", "shat": "7", "sat": "7",
          "at": "8", "noy": "9", "dosh": "10", "ponero": "15", "bish": "20", "trish": "30"}
_L_AGE = r"(?:age|aage|agey|agei|ager)"
_l_unit = "|".join(sorted(_L_UNIT, key=len, reverse=True))
_l_num = "|".join(sorted(_L_NUM, key=len, reverse=True))
_L_PHRASES = [
    (re.compile(rf"\b(?:pray|prai|motamuti|dhoro)\s+(?=\d|{_l_num})"), " about "),
    (re.compile(rf"\b(\d+(?:\.\d+)?|{_l_num})\s*(?:ta\s+)?({_l_unit})s?\s+{_L_AGE}\b"),
     lambda m: f" {_L_NUM.get(m.group(1), m.group(1))} {_L_UNIT[m.group(2)]}s ago "),
    (re.compile(rf"\b({_l_unit})\s*(?:khanek|khanik)\s+{_L_AGE}\b"), lambda m: f" about 1 {_L_UNIT[m.group(1)]} ago "),
    (re.compile(rf"\badha?\s*(?:ghonta|ghanta)\s+{_L_AGE}\b"), " 30 minutes ago "),
    (re.compile(rf"\b(?:koyek|koek|kichu|kisu)\s*({_l_unit})\s+{_L_AGE}\b"), lambda m: f" a few {_L_UNIT[m.group(1)]}s ago "),
    (re.compile(rf"\b(?:ektu|kichukkhon|kisukkhon|khanik)\s+{_L_AGE}\b"), " a little while ago "),
    (re.compile(r"\b(?:ei\s*matro|matroi)\b"), " just now "),
    (re.compile(rf"\bonek\s*(?:din\s+)?{_L_AGE}\b"), " a long time ago "),
    (re.compile(r"\b(?:goto|gelo|last)\s+(?:shoptah?o?|soptaho|saptaho|week)(?:e|er)?\b"), " last week "),
    (re.compile(r"\b(?:goto|gelo)\s+(?:mash|mas)(?:e|er)?\b"), " last month "),
    (re.compile(r"\b(?:goto|gelo)\s+(?:bochor|bosor|bochhor)(?:e|er)?\b"), " last year "),
    (re.compile(r"\b(?:goto\s*kal|gotokal|kalke|kal)\s+(?:raat|rat)(?:e|er)?\b"), " last night "),
    (re.compile(r"\b(?:goto\s*kal|gotokal|kalke|kal)\s+(?:shokal|sokal)(?:e|er)?\b"), " yesterday morning "),
    (re.compile(r"\b(?:aj|ajke|aaj)?\s*(?:shokal|sokal)(?:e|er)\b"), " this morning "),
    (re.compile(r"\b(?:aj|ajke|aaj)?\s*(?:dupur|bikal|bikel)(?:e|er)\b"), " this afternoon "),
    (re.compile(r"\b(?:goto\s*kal|gotokal|kalke(?:r)?)\b"), " yesterday "),
    (re.compile(r"\b(?:ajke(?:r)?|aajke)\b"), " today "),
    (re.compile(r"\bporshu(?:din)?\b"), " 2 days ago "),
    (re.compile(r"\b(?:kaj|kaaj|edit|design|render)\s+k[ao]r\w*"), " worked on "),
    (re.compile(r"\bbana(?:i|cch|t)\w*"), " worked on "),
    (re.compile(r"\bdownload\s+(?:di|k[ao]r)\w*"), " downloaded "),
    (re.compile(r"\bkhul(?:s|ch|t|e)\w*"), " opened "),
    (re.compile(r"\bdekh(?:s|ch|t|es|ec)\w*l(?:am|um)\b"), " i saw "),
    (re.compile(r"\bk[ao]r(?:t|ch|s)\w*l(?:am|um)\b"), " "),
]
_L_WORDS = _table("""
ami amar amra amader amake tumi shei sei oi ei eita oita sheta seta eta ota jeta je jei tokhon ekhon chilo silo chhilo chilam silam =
mone hoy hoyto shomvoboto kichu kisu konta kon kono dao den dekhao dekhan khuje khuj khujo ber koro lagbe chai theke jonno niye diye dhoroner type moto moton er e te ke ta ti to na nai =
ekta ekti akta = a
ar ebong shathe sathe shoho = with
charha chara bade = without
shudhu sudhu = only
file = file
chobi chhobi sobi photo = picture
bhidio = video
gan gaan = song
ta te = 
lal = red
nil neel = blue
shobuj sobuj = green
holud = yellow
komla = orange
beguni = purple
golapi = pink
kalo = black
shada sada = white
badami khoyeri = brown
akashi = light blue
sonali = golden
rong rongg rang color colour kalar rong-er ronger colorer = colour
halka = light
garo ondhokar = dark
manush = person
chele = boy
meye = girl
mohila = woman
bachcha baccha = child
goru = cow
chagol = goat
murgi = chicken
mach = fish
kukur = dog
biral = cat
pakhi = bird
gach gachh = tree
pata = leaves
ful phul = flowers
fol phol foler = fruit
aam = mango
mach = fish
bagan = garden orchard
math = field
khamar = farm
gram = village
shohor = city
rasta = road
nodi nodir = river
shomudro somudro = sea
pukur = pond
pani panir = water
pahar = mountain
akash = sky
megh = clouds
brishti bristi = rain
shurjo = sun
chad chand = moon
agun = fire
bari basha ghor = house
dokan dokane dokaner = shop
bajar = market
gari = car
nouka = boat
putul = doll
khelna = toy
shari = saree
juta = shoes
boi = book
khabar = food
hashi hashche hashtese = smiling
purano = old
notun = new
boro = big
choto = small
niche = under
upore = above
pashe = next to
shamne = in front of
""")
_THINGS = frozenset(v for v in _THING.values() if v)
_L_THINGS = frozenset(k for k, v in _L_WORDS.items() if v and v not in ("a", "with", "without", "only"))
_L_ENGLISH = frozenset("the a an with of in on at is are was were my and for from this that it i to by near under next".split())
# Sound like a Bangla word and are words or names of their own: read as Bangla only when the rest of the sentence is.
_L_BOTH = frozenset((
    "aad aaj aand abu add adder addr adh adher ado ador aka akar akka allo alo aloe alu alue amm amo amor amu ana anaer anand anna anod anode anwar anya "
    "aonde apel appel appell appelle awd baba backs bag bagg baik bali balliye bana bang bangor baos barrie barrier barrio bas basa base basey bash bass "
    "bassa basse basta baton bawang bays bazar bharati bhatt bho bie bier bio bior biota biy black blak blake blu blue blur boas bon bona bone bor border "
    "bore borr bose bottle bou bour boute bouw bowser braun brid bride bro broke bsa bse bur bure burke burr burrow buy buyer bwr byu cad cade cadr caer "
    "cashier casi cata catar cele cha chad chadd chai chair chao char chay color colore colour cul curie dab dabb dada dag dage dagger dago dan dane danke "
    "dante daran dari dario dark darker deal dealer deu deur dha dhar dhawan dim dime dimer dimmer dio dior dip diper diyor doa doar dok dokument dour dres "
    "dress dresser dring drying dud dude dur dure dwres dyke edd edhe edo edw fail fan fat fate fato fator fatta fatti fatto fawn ferrite file filer fios "
    "fis fish fisher fiss flo flor flota fois fol folder fon fonte fonti fot foto foul foule full fuller futbol gali gan gana ganar gann gar garder "
    "gare garo garr gas gase ghan ghana ghar ghost gift glas glass gli glider goalie gol golden gole goll gonna gora gore gori gost gosto gram gramm gre "
    "gree greer greta grew grey grin grinder groe groin gru gwar gyan haar hait har harder hare hari harr harrier harta harte has hase hash hasher hass "
    "hasta haste hat hate hatt hatta hatte hatter hays hir hire hiro horde hotel idd ido iit iod iot ito itt jal jeweler jol judd jut jute kadar kako kal "
    "kala kale kalor kamala kamera kana kane kanya kanye kap kapp kar kare karo karoti karta karte kath kayla kayna kek kla klar klm kne knee kofi kola "
    "kolay kone krim kuasa laf laff lait lamp lampe lanc lance lancer laptop lek lekk lekker loaf lock locke locker log logo loke loko lynch maa maar mache "
    "macho machte mala malay malla manuss mao mask masker math mati maw may mayer mee meer meg mesin meyer mla mma molar mta nac nace nadie nak nakk nana "
    "ndi neck neel nek neke neko nice nicer niche niin nil nile nin nine nino noin nyil obi obie obr obu odio odk odour oed oid okada olaf olok oma omar "
    "opr opro orang orange oto otor panier para parar pare parete pari pariy paroi parti partie partir partita partite party pase paseo passe passer pastel "
    "pepe peper pepper photo plen pleno polen pollen popraw pore postwar pra prata prati prayer pre prem prer preta pri prie proche prone purus racket rag "
    "rage raggi rajya rang range ranger rango rani rat rate rato ratt red redd rede redo redor rhum rng robot roboto rocket rum rumor sap sape saper sapp "
    "sari sart shape shit short shorter sing singer singh siri sit site skul skull skulle soap sobie sonda sort sorte swap swing tala talla tara tekst til "
    "tile till tille tiller toil toile tot tote tow towar tower toy track tracker trak tren trener trente two twor upor wad wade wakati wam wana wchar wed "
    "weder what wid wide wider wit witte wrang wrong wto yad yam yana yed yhat "
).split())
_OURS = frozenset("a about ago minutes minute hours hour days day weeks week months month years year just now few little while long time last this "
                  "night morning afternoon evening yesterday today worked on downloaded opened i saw".split())
# Words no English sentence has. Two of them (or one that is a whole verb) mean the sentence is Bangla.
_L_MARKS = re.compile(r"\b(?:ekta|ekti|akta|ami|amar|kaj|kaaj|chilo|silo|chhilo|goto|gotokal|kalke|ajke|porshu|chobi|chhobi|sobi|shobuj|sobuj|holud|golapi|beguni|kalo|"
                      r"lal|niye|niya|diye|theke|sheta|seta|jeta|oita|eita|moto|khuje|dekhao|dao|ghonta|ghanta|mash|bochor|shoptaho|soptaho|din|rong|ronger|"
                      r"meye|chele|gari|goru|gach|dokan\w*|hoy|mone|shathe|sathe|er|age|aage|ektu)\b")
# Said about anything at all, and no word of another language: enough on its own to know the sentence is Bangla.
_L_TALK = frozenset("ekta ekti akta ami amar amra chilo silo chhilo chilam jeta sheta oita eita gotokal kalke ajke porshu niye theke khuje khujo dekhao dekhan mone hoyto "
                    "kortechi kortesi kortechilam kortesilam korchilam korsilam".split())
_L_VERB = re.compile(r"\b(?:k[ao]r(?:t|ch|s)\w*l(?:am|um)|\w{2,}(?:techi|tesi|chi|si)l(?:am|um))\b")


@lru_cache(maxsize=1)
def _by_sound() -> dict[str, list[tuple[str, str]]]:
    """{key: [(as it is mostly typed, English)]} of what can be seen in a picture or said about its looks."""
    out: dict[str, list] = {}
    for table in (_THING, _COLOUR, _KIND, _PLACE):
        for word, english in table.items():
            for unwritten in "oa" if english else "":
                typed = _spell(word, unwritten)
                for key in dict.fromkeys((_sound(word), _sound_latin(typed))):
                    if len(typed) > 1 and all(e[0] != typed for e in out.setdefault(key, [])):
                        out[key].append((typed, english))
    return out


_L_ENDINGS = ("gulote", "gulor", "guloke", "gulo", "gula", "guli", "take", "tate", "tar", "der", "yer", "ta", "ti", "er", "te", "ke", "ye", "e", "r")


@lru_cache(maxsize=4096)
def _heard_as(token: str) -> tuple[str, str] | None:
    """(English, the word without its ending) of a Bangla word in Latin letters, however it was spelled; None when it is none."""
    stems = [token] + [token[: -len(e)] for e in _L_ENDINGS if token.endswith(e) and len(token) - len(e) >= 3]
    for stem in stems:
        if _L_WORDS.get(stem) and stem in _L_THINGS:
            return _L_WORDS[stem], stem
        found = [(SequenceMatcher(None, stem, typed).ratio(), english) for typed, english in _by_sound().get(_sound_latin(stem), ())]
        if found and (best := max(found, key=lambda x: x[0]))[0] >= 0.8:
            return best[1], stem
    return None


def _heard(token: str) -> str | None:
    found = _heard_as(token)
    return found and found[0]


def _smooth(t: str) -> str:
    """What word for word leaves behind: "one person person", "with a beard old man"."""
    t = re.sub(r"\s+", " ", t).strip()
    t = re.sub(r"\bcolour\s+colour\b", "colour", t)
    t = re.sub(r"\b(one person|two people|people|old man|woman|man|boy|girl|child)( person)+\b", r"\1", t)
    t = re.sub(r"^(a )?(with (?:a beard|glasses)) (.+)$", r"\1\3 \2", t)
    return re.sub(r"\s+([,.])", r"\1", t).strip()


# Places are called by their names, whatever the names mean.
_L_PLACES = re.compile(r"\b(?:lal\s*bagh?|shah\s*bagh?|aram\s*bagh?|hatir\s*jheel|hatir\s*pool|cox'?s?\s*ba[zj]ar|kaw?ran\s*ba[zj]ar|bangla\s*ba[zj]ar|moulvi\s*ba[zj]ar|"
                       r"raja\s*ba[zj]ar|shona\s*r?\s*gao?n|sonar\s*gao?n|chand\s*pur|rang\s*pur|rang\s*a?\s*mati|khagra\s*chh?ari|banani|pahar\s*pur)\b")


def _latin(t: str) -> tuple[str, bool]:
    if places := _L_PLACES.findall(t):
        rest, bangla = _latin(_L_PLACES.sub(" 0place0 ", t))
        for name in places:
            rest = rest.replace("0place0", name, 1)
        return (rest, True) if bangla else (t, False)
    tokens = re.findall(r"[a-z]+", t)
    marks = set(_L_MARKS.findall(t))
    sure = bool(_L_VERB.search(t)) or len(marks) >= 2
    # One word that can only be Bangla is enough as well ("nodi", "am gach"). In an English sentence only such words are changed.
    only = {w for w in tokens if w in _L_TALK or (len(w) > 2 and w not in _L_BOTH and _heard(w))}
    if not sure and not only:
        return t, False
    if not sure and _L_ENGLISH.intersection(tokens):
        return _smooth(re.sub(r"[a-z]+", lambda m: f" {_L_WORDS.get(m.group(0)) or _heard(m.group(0)) or ''} " if m.group(0) in only else m.group(0), t)), True
    for rx, to in _L_PHRASES:
        t = rx.sub(to, t)
    english = _L_ENGLISH.intersection(tokens)

    def one(m):
        w = m.group(0)
        if w in _L_WORDS:
            return f" {_L_WORDS[w]} "
        if w in _OURS or (english and w in _L_BOTH):          # put there by the phrases above, or as good as English here
            return w
        return f" {_heard(w)} " if _heard(w) else w
    return _smooth(re.sub(r"[a-z]+", one, t)), True


def typed(text: str) -> list[str]:
    """The words of a Bangla question that may be in a file's name just as they were typed: "nouka", not "boat"."""
    out = []
    for w in re.findall(rf"[{_LETTERS}]+|[a-z0-9]+", _n(text).lower()):
        if _BANGLA_RUN.match(w):
            if _word(w) in _THINGS:
                out.append(next((w[: -len(e)] for e in _ENDINGS if w.endswith(e) and w[: -len(e)] in _THING), w))
        elif (found := _heard_as(w)) and _L_WORDS.get(w, found[0]) in _THINGS:
            out.append(found[1])
    return out[:6]


def to_english(text: str) -> tuple[str, bool]:
    if not _BANGLA_RUN.search(text):
        return _latin(text)
    t = _n(text).translate(_DIGITS).replace("।", " ")
    for rx, to in _PHRASES:
        t = rx.sub(to, t)
    t = _POST.sub(lambda m: f"{_PLACE[m.group(2)]} {m.group(1)}", t)
    t = _BANGLA_RUN.sub(lambda m: f" {_word(m.group(0))} ", t)
    return _smooth(t), True

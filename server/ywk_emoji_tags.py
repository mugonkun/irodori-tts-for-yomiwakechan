"""Emoji -> tags for the v5 checkpoint (docs/design/cpu-fast.md §4-5).

Why this exists
---------------
v4 was trained to read 45 emoji as style annotations (``ywk_emoji``).  v5 was
not: its author replaced them with *tags* -- ``[tearful, trembling]``,
``[pause]``, ``<whisper>…</whisper>`` -- and an emoji left in a v5 text is only
stray bytes to the tokenizer.  This module turns the same 45 emoji into v5 tags
so that a chat comment keeps its colour on either model.

Three facts about v5 shape everything below (sources: the model repo's
``docs/inference.md``, ``docs/tag_examples.md`` and ``docs/tags.csv``):

* **Tags are English, in lower case.**  "Tags in other languages are not
  expected to work"; ``[笑い]`` is wrong even though a README shows it.
* **A delivery tag colours what FOLLOWS it**, up to the next delivery tag, while
  a chat emoji comes AFTER its phrase.  Replacing in place would colour the
  wrong sentence, so feelings move to the head of their sentence.  Only sounds
  (``[sharp gasp]``) and pauses belong where the emoji stood.
* **The runtime has no tag whitelist.**  Whatever stands between ``[`` and ``]``
  is taken for a tag and not read aloud, so brackets a viewer typed must be
  neutralised *before* our own tags go in.

Order of use (v5 only; every step before it is the same as for v4)::

    filter_text -> clip_graphemes -> neutralise_brackets
        -> is-there-anything-to-say check on strip_for_speech_check(text)
        -> split into chunks (whole split_sentences pieces)
        -> emit_tags(chunk) for EACH chunk

The check comes before the tags because tags are Latin letters: ``[pause]``
alone would pass for speech.  Never clip after ``emit_tags``: a tag cut open
is read as text.

None of the wordings has been tuned by ear yet; the table and the constants are
the place to change after listening.  This module has no I/O and imports
neither torch nor the upstream package: stdlib plus ``ywk_emoji`` (``regex``).
"""

from __future__ import annotations

import re
import unicodedata
from collections import Counter
from dataclasses import dataclass, field

import ywk_emoji

__all__ = [
    "neutralise_brackets",
    "strip_for_speech_check",
    "split_sentences",
    "emit_tags",
    "alone_tag",
    "TagResult",
    "EmojiTag",
    "EMOJI_TAGS",
    "TAG_ONLY_SPEAKS",
    "RESET_TAG",
    "MAX_TAGS_PER_CHUNK",
]

#: Whether an input with emoji but no words is sent as a lone tag (``😭`` ->
#: ``[sobbing gasp]``) or answered with silence.  False (既定): no official
#: example is tag-only and nobody has listened to one yet.
TAG_ONLY_SPEAKS = False

#: Put before a sentence without a feeling when the one before it had one;
#: a delivery tag otherwise runs on (``負けた😭 明日はがんばる`` would be tearful
#: to the end).  ``""`` switches the reset off.
RESET_TAG = "[casual, conversational]"

#: Tags in one chunk, a scope pair counting as one.  Beyond it the later ones
#: are left out.  Our own number: a tag costs 3-9 tokens of the 1024.
MAX_TAGS_PER_CHUNK = 12

_PAUSE_TAG = "[pause]"


# ---------------------------------------------------------------------------
# The mapping table
# ---------------------------------------------------------------------------
@dataclass(frozen=True)
class EmojiTag:
    """What one supported emoji becomes.  An all-empty row is just removed."""

    emoji: str
    #: Delivery descriptors, moved to the head of the sentence.  The first is
    #: the primary: the one kept when two feelings share a sentence.
    delivery: tuple[str, ...] = ()
    #: One of the seven scoped tags, wrapped around the sentence.
    scope: str = ""
    #: A sound, placed where the emoji stood (the head or the end of the
    #: sentence, after its punctuation).
    event: str = ""
    #: How often the emoji must appear in one run before ``event`` sounds.
    #: 2 keeps v4's "repeating it makes it stronger": ``😭`` is a tearful
    #: reading, ``😭😭`` adds the sob.
    event_min: int = 1
    #: The sound that stands for the emoji when the input has no words.
    alone: str = ""
    #: True for ⏸️ only: ``[pause]`` in place, outside the sentence rules.
    pause: bool = False

    @property
    def kinds(self) -> tuple[str, ...]:
        """Any of ``delivery`` ``scope`` ``event`` ``pause``; ``("remove",)`` if none."""
        found = tuple(
            name for name in ("delivery", "scope", "event", "pause") if getattr(self, name)
        )
        return found or ("remove",)


# ywk_emoji.SUPPORTED_EMOJIS order.  Wordings come from the author's tags.csv,
# preferring its commonest tier; "rare" marks the ones seldom seen in training,
# whose effect varies.
_ROWS: tuple[EmojiTag, ...] = (
    EmojiTag("\U0001F442", scope="whisper"),  # 👂 囁き
    EmojiTag(  # 😮‍💨 吐息
        "\U0001F62E\U0000200D\U0001F4A8", event="long breathy sigh", alone="long breathy sigh"
    ),
    EmojiTag("\U000023F8\U0000FE0F", pause=True),  # ⏸️ 間
    EmojiTag("\U0001F92D", event="soft breathy giggle", alone="soft breathy giggle"),  # 🤭 笑い
    EmojiTag(  # 🥵 喘ぎ
        "\U0001F975",
        delivery=("breathless", "strained"),
        event="panting",
        event_min=2,
        alone="panting",
    ),
    EmojiTag("\U0001F4E2"),  # 📢 エコー: no echo or reverb in the vocabulary
    EmojiTag("\U0001F60F", delivery=("teasing", "playful"), alone="amused giggle"),  # 😏 からかう
    EmojiTag("\U0001F97A", delivery=("trembling", "hesitant"), alone="soft whimper"),  # 🥺 震え声
    EmojiTag("\U0001F32C\U0000FE0F", event="panting", alone="panting"),  # 🌬️ 息切れ
    EmojiTag("\U0001F62E", event="sharp gasp", alone="sharp gasp"),  # 😮 息をのむ
    EmojiTag("\U0001F445", event="wet mouth sound", alone="wet mouth sound"),  # 👅 舐める音
    EmojiTag("\U0001F48B", event="lip smack", alone="lip smack"),  # 💋 リップノイズ
    EmojiTag("\U0001FAF6", delivery=("gentle", "tender"), scope="soft"),  # 🫶 優しく
    EmojiTag(  # 😭 泣き声
        "\U0001F62D",
        delivery=("tearful", "trembling"),
        event="sobbing gasp",
        event_min=2,
        alone="sobbing gasp",
    ),
    EmojiTag(  # 😱 悲鳴
        "\U0001F631",
        delivery=("panicked", "screaming"),
        event="high-pitched shriek",
        event_min=2,
        alone="high-pitched shriek",
    ),
    EmojiTag("\U0001F62A", delivery=("sleepy", "languid"), alone="soft sleepy sigh"),  # 😪 眠そう
    # 😴 寝言: snoring is not in the vocabulary.
    EmojiTag("\U0001F634", delivery=("drowsy", "mumbled"), alone="soft sleepy murmur"),
    EmojiTag("\U000023E9", scope="fast"),  # ⏩ 早口
    EmojiTag("\U0001F4DE", delivery=("muffled",)),  # 📞 電話越し: no telephone either; nearest
    EmojiTag("\U0001F422", scope="slow"),  # 🐢 ゆっくり
    EmojiTag("\U0001F964", event="audible gulp", alone="audible gulp"),  # 🥤 飲み込む (rare)
    EmojiTag("\U0001F927", event="coughing", alone="coughing"),  # 🤧 咳・鼻 (rare)
    EmojiTag(  # 😒 舌打ち (rare; if the click fails to sound, the mood remains)
        "\U0001F612",
        delivery=("annoyed",),
        event="irritated tongue click",
        alone="irritated tongue click",
    ),
    EmojiTag("\U0001F630", delivery=("flustered", "stammering"), alone="shaky breath"),  # 😰 慌てる
    EmojiTag(  # 😆 喜び
        "\U0001F606",
        delivery=("cheerful", "excited"),
        event="laughing",
        event_min=2,
        alone="laughing",
    ),
    EmojiTag("\U0001F4A5", delivery=("energetic",), scope="forceful"),  # 💥 勢いよく
    EmojiTag("\U0001F620", delivery=("angry", "indignant")),  # 😠 怒り
    EmojiTag("\U0001F632", delivery=("surprised", "amazed"), alone="startled gasp"),  # 😲 驚き
    EmojiTag("\U0001F971", delivery=("sleepy",), event="yawning", alone="yawning"),  # 🥱 (rare)
    EmojiTag("\U0001F616", delivery=("pained", "strained"), alone="strained groan"),  # 😖 苦しげ
    EmojiTag("\U0001F61F", delivery=("worried", "concerned")),  # 😟 心配
    EmojiTag("\U0001FAE3", delivery=("shy", "embarrassed"), alone="soft nasal giggle"),  # 🫣 照れ
    EmojiTag(  # 🙄 呆れ
        "\U0001F644", delivery=("exasperated", "resigned"), alone="soft exasperated exhale"
    ),
    EmojiTag("\U0001F60A", delivery=("cheerful", "warm"), alone="soft giggle"),  # 😊 楽しげ
    EmojiTag("\U0001F60E", delivery=("confident", "smug"), alone="smug chuckle"),  # 😎 得意げ
    EmojiTag(  # 👌 相槌
        "\U0001F44C", event="soft closed-mouth hum", alone="soft closed-mouth hum"
    ),
    EmojiTag("\U0001F64F", delivery=("pleading", "earnest")),  # 🙏 懇願
    EmojiTag("\U0001F974", delivery=("slurred", "tipsy"), alone="slurred murmur"),  # 🥴 酔う
    EmojiTag("\U0001F3B5", delivery=("sing-song", "cheerful"), alone="soft hum"),  # 🎵 鼻歌
    EmojiTag(  # 🤐 口を塞ぐ
        "\U0001F910", delivery=("muffled", "closed-mouth"), alone="muffled vocalization"
    ),
    EmojiTag("\U0001F60C", delivery=("relieved", "content"), alone="soft sigh"),  # 😌 安堵
    EmojiTag(  # 🤔 疑問
        "\U0001F914", delivery=("puzzled", "questioning"), alone="soft questioning hum"
    ),
    EmojiTag("\U0001F4AA", delivery=("determined",), scope="forceful"),  # 💪 力強く
    EmojiTag("\U0001F443", event="sniffing", alone="sniffing"),  # 👃 嗅ぐ音 (rare)
    EmojiTag("\U0001F4D6", delivery=("calm", "measured narration")),  # 📖 朗読
)

#: emoji (canonical spelling) -> its row, in ``ywk_emoji.SUPPORTED_EMOJIS`` order.
EMOJI_TAGS: dict[str, EmojiTag] = {row.emoji: row for row in _ROWS}
assert tuple(EMOJI_TAGS) == ywk_emoji.SUPPORTED_EMOJIS

#: Longest first, so that 😮‍💨 is not taken for 😮 plus leftovers.
_EMOJI_RE = re.compile("|".join(sorted(map(re.escape, EMOJI_TAGS), key=len, reverse=True)))


# ---------------------------------------------------------------------------
# Brackets typed by the viewer
# ---------------------------------------------------------------------------
#: Every character whose NFKC form contains one of ``[ ] < >``, bar those four
#: themselves (scanned over all of Unicode; the tests repeat the scan).  The
#: runtime looks for tags before its own NFKC, but the tokenizer looks after
#: it, so ``＜whisper＞`` would slip past the former and act in the latter.
_BRACKET_FOLD = str.maketrans(
    {
        "\U0000FE47": "[",
        "\U0000FE48": "]",
        "\U0000FE64": "<",
        "\U0000FE65": ">",
        "\U0000FF1C": "<",
        "\U0000FF1E": ">",
        "\U0000FF3B": "[",
        "\U0000FF3D": "]",
    }
)
_SCOPED_TAG_RE = re.compile(
    r"</?(?:whisper|emphasis|soft|fast|slow|stress|forceful)>", re.IGNORECASE
)
#: ``[`` ``]`` become full-width parentheses -- NOT ``［ ］``, which NFKC turns
#: straight back -- so the words inside are still read.  Stray ``<`` ``>`` go.
_BRACKET_FINAL = str.maketrans({"[": "\U0000FF08", "]": "\U0000FF09", "<": None, ">": None})


def neutralise_brackets(text: str) -> str:
    """Make every bracket a viewer typed harmless to v5.

    ``[screaming]`` would act as a tag, ``[お知らせ]`` would be skipped as one,
    and an unclosed ``<whisper>`` would whisper the rest.  The last step leaves
    no ``[ ] < >`` at all, so deleted pieces cannot recombine into a tag
    (``<whi<fast>sper>`` ends as ``whisper``) and a second call changes nothing.
    """
    # v4's normalize_text drops the literal "[n]" (a line-break mark), escaped
    # or not; done first so that the "n" is not read out here either.
    text = text.replace("\\[n\\]", "").replace("[n]", "")
    text = text.translate(_BRACKET_FOLD)
    text = _SCOPED_TAG_RE.sub("", text)
    return text.translate(_BRACKET_FINAL)


# ---------------------------------------------------------------------------
# Is there anything to say?
# ---------------------------------------------------------------------------
#: Digits by category, but the normalisers of both v4 and v5 delete ①-⑥ (⑦ and
#: up survive as 7, 8, ...) and turn 〇 into the symbol ○: never voiced.
_UNVOICED = frozenset("①②③④⑤⑥〇")
#: Both wave dashes are normalised to the long-vowel mark.
_WAVES = frozenset("\U0000301C\U0000FF5E")


def _voiced_form(ch: str) -> str:
    """``ch`` as the model's normaliser leaves it (what matters of it here)."""
    if ch in _UNVOICED:
        return ""
    return "ー" if ch in _WAVES else unicodedata.normalize("NFKC", ch)


def _is_word(ch: str) -> bool:
    """Judged after normalisation, as the server's own check does: ``㈱`` is
    read as 株, and ``〜`` as a long vowel."""
    return any(unicodedata.category(one)[0] in ("L", "N") for one in _voiced_form(ch))


def strip_for_speech_check(text: str) -> str:
    """``text`` without what v5 cannot voice as words.

    ``ywk_emoji.is_pronounceable`` accepts a supported emoji on its own, which
    is right for v4 (``😭`` is a sob).  On v5 ask it about this string instead:
    it then answers for the words alone, the same before and after the
    normaliser -- hence a symbol that is read as a word (``℃``) appears here in
    its normalised form.
    """
    out: list[str] = []
    for ch in _EMOJI_RE.sub("", ywk_emoji.filter_text(text).text):
        looks_like_word = unicodedata.category(ch)[0] in ("L", "N")
        if looks_like_word == _is_word(ch):
            out.append(ch)
        elif not looks_like_word:
            out.append(_voiced_form(ch))
    return "".join(out)


def alone_tag(text: str) -> str | None:
    """The one tag to send for an input without words, or None.

    None when there are words, and when no emoji in it has a sound of its own.
    Independent of ``TAG_ONLY_SPEAKS``: the caller decides whether to use it.
    """
    text = ywk_emoji.filter_text(text).text
    if any(_is_word(ch) for ch in text):
        return None
    for match in _EMOJI_RE.finditer(text):
        row = EMOJI_TAGS[match.group(0)]
        if row.alone:
            return f"[{row.alone}]"
    return None


# ---------------------------------------------------------------------------
# Emoji -> tags
# ---------------------------------------------------------------------------
@dataclass
class TagResult:
    """``mapped`` and ``dropped`` count emoji *occurrences* and together cover
    every emoji of the input.  An emoji is mapped if it had a part in a tag of
    the output: all of ``😊😊😊`` is, though one tag stands for the three."""

    text: str
    mapped: Counter[str] = field(default_factory=Counter)
    dropped: Counter[str] = field(default_factory=Counter)


@dataclass(frozen=True)
class _Seen:
    """One occurrence of an emoji."""

    at: int  # position in the order of appearance; its identity
    run: int  # emoji with nothing but spaces between them share a run
    row: EmojiTag


@dataclass
class _Piece:
    """One stretch of the output.  ``tag`` pieces with the same ``group`` are
    the two halves of a scope pair and live or die together."""

    text: str
    kind: str = "text"  # "text" | "space" (at a sentence border) | "tag"
    group: int = -1
    sources: set[int] = field(default_factory=set)  # _Seen.at
    pause: bool = False
    sounds: bool = False  # an event: something is heard at this very point
    delivery: bool = False  # a feeling or the reset: in force until the next one


@dataclass
class _Segment:
    """A sentence, as far as tags are concerned."""

    start: int = 0  # where it begins in the text
    body: list[str | _Seen] = field(default_factory=list)  # characters and ⏸️
    lead: list[_Seen] = field(default_factory=list)
    trail: list[_Seen] = field(default_factory=list)
    #: len(body) when the first trailing emoji came.
    trail_at: int | None = None
    #: Finished, but still taking the punctuation and spaces that follow.
    closed: bool = False
    has_word: bool = False
    #: A comma came after the trailing emoji: a further emoji opens the next
    #: phrase (疲れた😭、😊もう寝る).
    parted: bool = False
    line: int = 0


_NEWLINES = frozenset("\n\r\v\f\x1c\x1d\x1e\x85\u2028\u2029")
_TERMINATORS = frozenset("。｡．.!！?？…")
_CLOSERS = frozenset("」｣』）)】〉》〕｝}”’〞〟\"'")
_COMMAS = frozenset("、､，,・･：:；;")
#: What else stays with a finished sentence: drawn-out vowels and ornaments.
_ORNAMENTS = _WAVES | frozenset("ー♪♫♬♡♥☆★")
_STAYS = _TERMINATORS | _CLOSERS | _COMMAS | _ORNAMENTS
#: So does a laugh -- but not the "w" of a word, nor 笑 in 笑った.
_LAUGH_RE = re.compile(r"[wｗ]+(?![0-9A-Za-z０-９Ａ-Ｚａ-ｚ])|[（(]笑+[）)]|笑+(?!\w)")
#: Scopes with the delivery tag inside; the other three take it in front.
#: Both as the official examples have it.
_DELIVERY_INSIDE = frozenset({"soft", "whisper"})


def _dot_ends(text: str, at: int) -> bool:
    """Is the dot at ``at`` a full stop?  Not in ``3.5``, ``No.1`` or
    ``example.com``: a tag there would cut a word in two.  ``．`` is the same dot
    after NFKC, and so are full-width letters and digits behind it."""
    after = text[at + 1 : at + 2]
    if not after or after.isspace():
        return True
    folded = unicodedata.normalize("NFKC", after)
    return not after.isascii() and not (folded.isascii() and folded.isalnum())


def _split(text: str) -> tuple[list[_Segment], list[_Seen]]:
    """Cut ``text`` into sentences and attach every emoji to one of them."""
    segments = [_Segment()]
    seen: list[_Seen] = []
    run = 0
    line = 0
    at = 0
    while at < len(text):
        cur = segments[-1]
        match = _EMOJI_RE.match(text, at)
        if match is not None:
            at = match.end()
            row = EMOJI_TAGS[match.group(0)]
            if row.pause:
                run += 1
                one = _Seen(len(seen), run, row)
                run += 1
                cur.body.append(one)  # in place; it does not end the sentence
            else:
                one = _Seen(len(seen), run, row)
                if cur.parted:
                    cur = _Segment(match.start(), line=line)
                    segments.append(cur)
                if cur.has_word:  # 疲れた😭 -- it is about what was just said
                    if cur.trail_at is None:
                        cur.trail_at = len(cur.body)
                    cur.trail.append(one)
                    cur.closed = True
                else:  # 😭まじか -- it is about what comes next
                    cur.lead.append(one)
            seen.append(one)
            continue

        ch = text[at]
        if ch in _NEWLINES:
            run += 1
            line += 1
            cur.body.append(ch)
            segments.append(_Segment(at + 1, line=line))
        elif ch.isspace():
            cur.body.append(ch)
        else:
            run += 1
            laugh = _LAUGH_RE.match(text, at) if cur.closed else None
            if laugh is not None:
                cur.body.extend(laugh.group(0))
                cur.has_word = True
                at = laugh.end()
                continue
            if cur.closed and ch not in _STAYS:
                cur = _Segment(at, line=line)
                segments.append(cur)
            cur.body.append(ch)
            if ch in _TERMINATORS and (ch not in ".．" or _dot_ends(text, at)):
                cur.closed = True
            cur.parted = cur.parted or (bool(cur.trail) and ch in _COMMAS)
            cur.has_word = cur.has_word or _is_word(ch)
        at += 1

    homes = _homes(segments)
    ahead: list[_Seen] = []
    for index, segment in enumerate(segments):
        if homes[index] == index:
            segment.lead[:0] = ahead
            ahead = []
        elif homes[index] < index:
            segments[homes[index]].trail.extend(segment.lead)
            segment.lead = []
        else:
            ahead.extend(segment.lead)
            segment.lead = []
    return segments, seen


def _homes(segments: list[_Segment]) -> list[int]:
    """For every segment the index of the sentence it goes with.

    One with words is its own.  One without has nothing to colour: it, and any
    emoji in it, goes to the sentence before, except where that is on another
    line and words follow on this one (負けた。⏎…😭まじか); and forward when
    nothing came before.  Without any words all of it is one, the first.
    """
    homes: list[int] = []
    previous: int | None = None
    for index, segment in enumerate(segments):
        if not segment.has_word:
            homes.append(-1)
            continue
        for back in range(index - 1, -1 if previous is None else previous, -1):
            forward = previous is None or (
                segments[back].line == segment.line != segments[previous].line
            )
            homes[back] = index if forward else previous
        homes.append(index)
        previous = index
    return [(previous or 0) if home < 0 else home for home in homes]


def split_sentences(text: str) -> list[str]:
    """Cut ``text`` at the borders ``emit_tags`` works with.  Pure.

    The pieces join up to exactly ``text``.  Every piece has words (unless the
    text has none; then it is one piece), its closing marks and brackets, and
    all the emoji that ``emit_tags`` counts to it.  So the feelings come out the
    same whether ``emit_tags`` sees the whole or groups of whole pieces.  A
    newline always ends a sentence; blank or wordless lines go with a neighbour.
    """
    if not text:
        return []
    segments, _ = _split(text)
    homes = _homes(segments)
    cuts = [
        segment.start
        for index, segment in enumerate(segments)
        if index and homes[index] != homes[index - 1] and segment.start < len(text)
    ]
    return [text[a:b] for a, b in zip([0, *cuts], [*cuts, len(text)])]


def _choose_delivery(emojis: list[_Seen]) -> tuple[str, list[EmojiTag]]:
    """The delivery tag for one sentence and the emoji it stands for.

    One feeling: its whole description.  Several: the first two, one word each.
    When both start with the same word (😆😊 are both "cheerful") the second
    gives its next one, and if it has none left it adds nothing.
    """
    rows = list(dict.fromkeys(one.row for one in emojis if one.row.delivery))[:2]
    if not rows:
        return "", []
    words = rows[0].delivery
    if len(rows) == 2:
        extra = next((word for word in rows[1].delivery if word != words[0]), None)
        if extra is not None:
            words = (words[0], extra)
    return f"[{', '.join(words)}]", rows


def _choose_event(segment: _Segment) -> _Seen | None:
    """The first emoji whose sound is due, counting repeats within its run."""
    both = segment.lead + segment.trail
    counts = Counter((one.run, one.row.emoji) for one in both)
    for one in both:
        if one.row.event and counts[one.run, one.row.emoji] >= one.row.event_min:
            return one
    return None


def _render(segments: list[_Segment]) -> list[_Piece]:
    out: list[_Piece] = []
    in_force: _Piece | None = None  # the delivery tag still colouring the text
    group = 0

    def tag(text: str, sources: set[int], **flags: bool) -> _Piece:
        nonlocal group
        group += 1
        return _Piece(text, "tag", group, sources, **flags)

    def body(parts: list[str | _Seen]) -> list[_Piece]:
        pieces: list[_Piece] = []
        for part in parts:
            if isinstance(part, _Seen):
                pieces.append(tag(_PAUSE_TAG, {part.at}, pause=True))
            elif pieces and pieces[-1].kind == "text":
                pieces[-1].text += part
            else:
                pieces.append(_Piece(part))
        return pieces

    def is_space(part: str | _Seen) -> bool:
        return isinstance(part, str) and part.isspace()

    for segment in segments:
        parts = segment.body
        emojis = segment.lead + segment.trail

        # Spaces at the two ends stay outside the tags.
        start, end = 0, len(parts)
        while start < end and is_space(parts[start]):
            start += 1
        while end > start and is_space(parts[end - 1]):
            end -= 1
        # A ⏸️ typed after the trailing emoji stays after its sound:
        # 疲れた😮‍💨⏸️ is a sigh, then a pause.
        after = end
        if segment.trail_at is not None:
            for index in range(segment.trail_at, end):
                if isinstance(parts[index], _Seen):
                    after = index
                    break

        def sources(row: EmojiTag, emojis: list[_Seen] = emojis) -> set[int]:
            return {one.at for one in emojis if one.row is row}

        delivery_text, delivery_rows = _choose_delivery(emojis)
        delivery: _Piece | None = None
        if delivery_text:
            standing_for = set().union(*map(sources, delivery_rows))
            if in_force is not None and in_force.text == delivery_text:
                in_force.sources |= standing_for  # still colouring; say it once
            else:
                delivery = tag(delivery_text, standing_for, delivery=True)
        elif segment.has_word and RESET_TAG and in_force and in_force.text != RESET_TAG:
            delivery = tag(RESET_TAG, set(), delivery=True)
        if delivery is not None:
            in_force = delivery

        scope = next((one.row for one in emojis if one.row.scope), None)
        opening = closing = None
        if scope is not None:
            opening = tag(f"<{scope.scope}>", sources(scope))
            closing = _Piece(f"</{scope.scope}>", "tag", opening.group, opening.sources)

        chosen = _choose_event(segment)
        event = None
        if chosen is not None:
            event = tag(f"[{chosen.row.event}]", sources(chosen.row), sounds=True)
        event_leads = chosen is not None and chosen in segment.lead

        head = [delivery, opening]
        if scope is not None and scope.scope in _DELIVERY_INSIDE:
            head = [opening, delivery]
        row = [
            *(_Piece(part, "space") for part in parts[:start]),
            event if event_leads else None,
            *head,
            *body(parts[start:after]),
            closing,
            None if event_leads else event,
            *body(parts[after:end]),
            *(_Piece(part, "space") for part in parts[end:]),
        ]
        out.extend(piece for piece in row if piece is not None)
    return out


def _tidy_pauses(pieces: list[_Piece]) -> list[_Piece]:
    """One ``[pause]`` for several in a row, none before the first or after the
    last thing that is heard."""

    def heard(piece: _Piece) -> bool:
        return piece.sounds or (piece.kind == "text" and not piece.text.isspace())

    where = [index for index, piece in enumerate(pieces) if heard(piece)]
    first, last = (where[0], where[-1]) if where else (len(pieces), -1)
    out: list[_Piece] = []
    pending: _Piece | None = None  # the pause nothing has been heard since
    for index, piece in enumerate(pieces):
        if piece.pause:
            if not first < index < last:
                continue
            if pending is not None:
                pending.sources |= piece.sources
                continue
            pending = piece
        elif heard(piece):
            pending = None
        out.append(piece)
    return out


def _cap(pieces: list[_Piece]) -> list[_Piece]:
    """Keep the first ``MAX_TAGS_PER_CHUNK`` tags, whole pairs only.

    A feeling must not run on because the tag that ends it fell to the cap.
    Then either the feeling goes too (it was the last tag kept), or a reset
    takes the place of what followed it.
    """
    groups = list(dict.fromkeys(piece.group for piece in pieces if piece.kind == "tag"))
    kept = set(groups[:MAX_TAGS_PER_CHUNK])
    deliveries = [piece for piece in pieces if piece.delivery]
    inside = [piece for piece in deliveries if piece.group in kept]
    if RESET_TAG and inside and len(inside) < len(deliveries) and inside[-1].text != RESET_TAG:
        last = groups[len(kept) - 1]
        ending = deliveries[len(inside)]
        if inside[-1].group == last:
            ending = inside.pop()
        kept.discard(last)
        if inside and inside[-1].text != RESET_TAG:
            ending.text, ending.sources = RESET_TAG, set()
            kept.add(ending.group)
    return [piece for piece in pieces if piece.kind != "tag" or piece.group in kept]


def _join(pieces: list[_Piece]) -> str:
    """Drop the spaces that touch a tag at a sentence border, keep the others.

    ``負けた😭 明日は…`` needs no space once a tag stands between the two, but
    ``Hello📢 World`` (📢 leaves nothing behind) must not become one word.
    Newlines are always kept.
    """
    out: list[str] = []
    index = 0
    while index < len(pieces):
        if pieces[index].kind != "space":
            out.append(pieces[index].text)
            index += 1
            continue
        end = index
        while end < len(pieces) and pieces[end].kind == "space":
            end += 1
        spaces = [piece.text for piece in pieces[index:end]]
        beside_tag = (index > 0 and pieces[index - 1].kind == "tag") or (
            end < len(pieces) and pieces[end].kind == "tag"
        )
        if beside_tag:
            spaces = [ch for ch in spaces if ch in _NEWLINES]
        out.extend(spaces)
        index = end
    return "".join(out)


def emit_tags(text: str) -> TagResult:
    """Replace the 45 emoji of one chunk with v5 tags.  Pure; never raises.

    ``text`` has been through ``ywk_emoji.filter_text`` and
    ``neutralise_brackets``.  No emoji is left in the result.  Per sentence at
    most one delivery tag, one scope pair and one sound are chosen; the other
    emoji are dropped.  A text without emoji is returned as it is.

    Without any words the result depends on ``TAG_ONLY_SPEAKS``: the lone tag of
    ``alone_tag``, or (False) just the text with its emoji gone, which the
    caller should have answered with silence before coming here.
    """
    # A no-op on input that was filtered as documented; it makes "no emoji is
    # left" true for any input at all.
    filtered = ywk_emoji.filter_text(text)
    text = filtered.text
    dropped: Counter[str] = Counter(filtered.removed)
    if _EMOJI_RE.search(text) is None:
        return TagResult(text, Counter(), dropped)

    segments, seen = _split(text)
    if not any(segment.has_word for segment in segments):
        everything = Counter(one.row.emoji for one in seen)
        lone = alone_tag(text) if TAG_ONLY_SPEAKS else None
        if lone is None:
            return TagResult(_EMOJI_RE.sub("", text), Counter(), everything + dropped)
        speaker = next(one.row.emoji for one in seen if one.row.alone)
        mapped = Counter({speaker: everything.pop(speaker)})
        return TagResult(lone, mapped, everything + dropped)

    # Pauses again after the cap: it may have removed the sound behind one.
    pieces = _tidy_pauses(_cap(_tidy_pauses(_render(segments))))
    used = set().union(*(piece.sources for piece in pieces))
    mapped = Counter(one.row.emoji for one in seen if one.at in used)
    dropped.update(one.row.emoji for one in seen if one.at not in used)
    return TagResult(_join(pieces), mapped, dropped)

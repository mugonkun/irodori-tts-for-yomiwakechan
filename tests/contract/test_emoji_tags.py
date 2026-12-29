"""docs/design/cpu-fast.md §4-5: emoji -> v5 tags, and the viewer's brackets.

v5 does not know v4's 45 emoji; it takes English tags instead.  The module under
test is pure text in, text out, so everything here is unit level.  What the
tests fix:

* the mapping table, spelled out once more by hand (``EXPECTED``) so that a
  slip in the module's table does not test itself;
* the 22 sentences of the investigation (its section E);
* where a tag lands, what a sentence is, and what is left out;
* that nothing a viewer types can reach the model as a tag, and that no emoji
  is ever left over -- on seeded random mixes as well.

**The space at a sentence border** (sentences 4 and 22 leave it open): it is
dropped where a tag touches it and kept where none does.
"""

from __future__ import annotations

import os
import random
import re
import subprocess
import sys
import unicodedata
from collections import Counter
from pathlib import Path

import pytest

import ywk_emoji
import ywk_emoji_tags as tags

SERVER = Path(__file__).resolve().parents[2] / "server"
SCOPES = ("whisper", "emphasis", "soft", "fast", "slow", "stress", "forceful")
SIGH = "\U0001F62E\U0000200D\U0001F4A8"  # 😮‍💨
PAUSE = "\U000023F8\U0000FE0F"  # ⏸️
BREATH = "\U0001F32C\U0000FE0F"  # 🌬️
RESET = "[casual, conversational]"

#: emoji: ("あ" + emoji, "あ" + emoji twice, the lone tag)
EXPECTED: dict[str, tuple[str, str, str | None]] = {
    "👂": ("<whisper>あ</whisper>", "<whisper>あ</whisper>", None),
    SIGH: ("あ[long breathy sigh]", "あ[long breathy sigh]", "[long breathy sigh]"),
    PAUSE: ("あ", "あ", None),  # nothing after it to pause before
    "🤭": ("あ[soft breathy giggle]", "あ[soft breathy giggle]", "[soft breathy giggle]"),
    "🥵": ("[breathless, strained]あ", "[breathless, strained]あ[panting]", "[panting]"),
    "📢": ("あ", "あ", None),
    "😏": ("[teasing, playful]あ", "[teasing, playful]あ", "[amused giggle]"),
    "🥺": ("[trembling, hesitant]あ", "[trembling, hesitant]あ", "[soft whimper]"),
    BREATH: ("あ[panting]", "あ[panting]", "[panting]"),
    "😮": ("あ[sharp gasp]", "あ[sharp gasp]", "[sharp gasp]"),
    "👅": ("あ[wet mouth sound]", "あ[wet mouth sound]", "[wet mouth sound]"),
    "💋": ("あ[lip smack]", "あ[lip smack]", "[lip smack]"),
    "🫶": ("<soft>[gentle, tender]あ</soft>", "<soft>[gentle, tender]あ</soft>", None),
    "😭": ("[tearful, trembling]あ", "[tearful, trembling]あ[sobbing gasp]", "[sobbing gasp]"),
    "😱": (
        "[panicked, screaming]あ",
        "[panicked, screaming]あ[high-pitched shriek]",
        "[high-pitched shriek]",
    ),
    "😪": ("[sleepy, languid]あ", "[sleepy, languid]あ", "[soft sleepy sigh]"),
    "😴": ("[drowsy, mumbled]あ", "[drowsy, mumbled]あ", "[soft sleepy murmur]"),
    "⏩": ("<fast>あ</fast>", "<fast>あ</fast>", None),
    "📞": ("[muffled]あ", "[muffled]あ", None),
    "🐢": ("<slow>あ</slow>", "<slow>あ</slow>", None),
    "🥤": ("あ[audible gulp]", "あ[audible gulp]", "[audible gulp]"),
    "🤧": ("あ[coughing]", "あ[coughing]", "[coughing]"),
    "😒": (
        "[annoyed]あ[irritated tongue click]",
        "[annoyed]あ[irritated tongue click]",
        "[irritated tongue click]",
    ),
    "😰": ("[flustered, stammering]あ", "[flustered, stammering]あ", "[shaky breath]"),
    "😆": ("[cheerful, excited]あ", "[cheerful, excited]あ[laughing]", "[laughing]"),
    "💥": (
        "[energetic]<forceful>あ</forceful>",
        "[energetic]<forceful>あ</forceful>",
        None,
    ),
    "😠": ("[angry, indignant]あ", "[angry, indignant]あ", None),
    "😲": ("[surprised, amazed]あ", "[surprised, amazed]あ", "[startled gasp]"),
    "🥱": ("[sleepy]あ[yawning]", "[sleepy]あ[yawning]", "[yawning]"),
    "😖": ("[pained, strained]あ", "[pained, strained]あ", "[strained groan]"),
    "😟": ("[worried, concerned]あ", "[worried, concerned]あ", None),
    "🫣": ("[shy, embarrassed]あ", "[shy, embarrassed]あ", "[soft nasal giggle]"),
    "🙄": ("[exasperated, resigned]あ", "[exasperated, resigned]あ", "[soft exasperated exhale]"),
    "😊": ("[cheerful, warm]あ", "[cheerful, warm]あ", "[soft giggle]"),
    "😎": ("[confident, smug]あ", "[confident, smug]あ", "[smug chuckle]"),
    "👌": ("あ[soft closed-mouth hum]", "あ[soft closed-mouth hum]", "[soft closed-mouth hum]"),
    "🙏": ("[pleading, earnest]あ", "[pleading, earnest]あ", None),
    "🥴": ("[slurred, tipsy]あ", "[slurred, tipsy]あ", "[slurred murmur]"),
    "🎵": ("[sing-song, cheerful]あ", "[sing-song, cheerful]あ", "[soft hum]"),
    "🤐": ("[muffled, closed-mouth]あ", "[muffled, closed-mouth]あ", "[muffled vocalization]"),
    "😌": ("[relieved, content]あ", "[relieved, content]あ", "[soft sigh]"),
    "🤔": ("[puzzled, questioning]あ", "[puzzled, questioning]あ", "[soft questioning hum]"),
    "💪": (
        "[determined]<forceful>あ</forceful>",
        "[determined]<forceful>あ</forceful>",
        None,
    ),
    "👃": ("あ[sniffing]", "あ[sniffing]", "[sniffing]"),
    "📖": ("[calm, measured narration]あ", "[calm, measured narration]あ", None),
}


def prepare(text: str) -> str:
    """What the server does before ``emit_tags``."""
    return tags.neutralise_brackets(ywk_emoji.filter_text(text).text)


def emit(text: str) -> str:
    return tags.emit_tags(prepare(text)).text


def has_emoji(text: str) -> bool:
    """No pictograph and no orphaned part of one: the filter finds nothing and
    none of the 45 (which it lets through) is there."""
    result = ywk_emoji.filter_text(text)
    return result.changed or any(emoji in text for emoji in ywk_emoji.SUPPORTED_EMOJIS)


TAG_RE = re.compile(r"\[[^\[\]<>]*\]|</?[a-z]+>")


def count_tags(text: str) -> int:
    """A scope pair counts once."""
    return sum(1 for tag in TAG_RE.findall(text) if not tag.startswith("</"))


def assert_well_formed(text: str) -> None:
    """Every bracket belongs to a tag of ours and scopes are closed in order."""
    assert not set("[]<>") & set(TAG_RE.sub("", text)), text
    open_scope = None
    for tag in TAG_RE.findall(text):
        if tag.startswith("</"):
            assert open_scope == tag[2:-1], text
            open_scope = None
        elif tag.startswith("<"):
            assert open_scope is None and tag[1:-1] in SCOPES, text
            open_scope = tag[1:-1]
    assert open_scope is None, text


# ---------------------------------------------------------------------------
# The table
# ---------------------------------------------------------------------------


def test_the_table_covers_exactly_the_45_in_their_order():
    assert tuple(tags.EMOJI_TAGS) == ywk_emoji.SUPPORTED_EMOJIS
    assert set(EXPECTED) == set(ywk_emoji.SUPPORTED_EMOJIS)
    assert all(row.emoji == emoji for emoji, row in tags.EMOJI_TAGS.items())


@pytest.mark.parametrize("emoji", list(ywk_emoji.SUPPORTED_EMOJIS))
def test_each_row(emoji):
    once, twice, alone = EXPECTED[emoji]
    assert tags.emit_tags(f"あ{emoji}").text == once
    assert tags.emit_tags(f"あ{emoji}{emoji}").text == twice
    assert tags.alone_tag(emoji) == alone


def test_wordings_are_lower_case_english():
    """The model's author: "Write in English, in lower case"."""
    for row in tags.EMOJI_TAGS.values():
        for words in (*row.delivery, row.event, row.alone):
            assert re.fullmatch(r"(?:[a-z]+(?:[- ][a-z]+)*)?", words), row
        assert row.scope in ("", *SCOPES), row
        assert row.event_min in (1, 2), row
        assert row.kinds


def test_kinds():
    assert tags.EMOJI_TAGS["📢"].kinds == ("remove",)
    assert tags.EMOJI_TAGS[PAUSE].kinds == ("pause",)
    assert tags.EMOJI_TAGS["😭"].kinds == ("delivery", "event")
    assert tags.EMOJI_TAGS["🫶"].kinds == ("delivery", "scope")


def test_the_defaults_the_spec_names():
    assert tags.TAG_ONLY_SPEAKS is False
    assert tags.RESET_TAG == RESET
    assert tags.MAX_TAGS_PER_CHUNK == 12


# ---------------------------------------------------------------------------
# The investigation's sentences (section E; 17-19 are the wordless ones below)
# ---------------------------------------------------------------------------


@pytest.mark.parametrize(
    ("text", "expected"),
    [
        ("こんにちは😊", "[cheerful, warm]こんにちは"),
        ("今日も負けた😭", "[tearful, trembling]今日も負けた"),
        ("今日も負けた😭😭😭", "[tearful, trembling]今日も負けた[sobbing gasp]"),
        (
            "負けた😭 明日はがんばる💪",
            "[tearful, trembling]負けた[determined]<forceful>明日はがんばる</forceful>",
        ),
        ("やった！😆次もいこう", f"[cheerful, excited]やった！{RESET}次もいこう"),
        ("😱え、まじで？", "[panicked, screaming]え、まじで？"),
        (f"今日は疲れた{SIGH}。", "今日は疲れた。[long breathy sigh]"),
        ("ここだけの話👂", "<whisper>ここだけの話</whisper>"),
        (f"正解は{PAUSE}3番！", "正解は[pause]3番！"),
        ("おつかれさま🫶", "<soft>[gentle, tender]おつかれさま</soft>"),
        ("時間ないから急いで⏩", "<fast>時間ないから急いで</fast>"),
        ("おねがい😭🙏", "[tearful, pleading]おねがい"),
        ("それほんと？🤔", "[puzzled, questioning]それほんと？"),
        ("ばれちゃった🤭", "ばれちゃった[soft breathy giggle]"),
        ("ありがとう🙏🏻", "[pleading, earnest]ありがとう"),
        ("やったー🎉🎉🎉", "やったー"),
        ("[screaming]こんにちは", "（screaming）こんにちは"),
        ("＜whisper＞ないしょ", "ないしょ"),
        (
            "また遅刻かよ🙄 もう帰る😪",
            "[exasperated, resigned]また遅刻かよ[sleepy, languid]もう帰る",
        ),
    ],
)
def test_the_sentences_of_the_investigation(text, expected):
    assert emit(text) == expected


@pytest.mark.parametrize(
    ("text", "lone"),
    [
        ("😭", "[sobbing gasp]"),  # 17
        ("😆😆😆", "[laughing]"),  # 18
        ("🎉", None),  # 19
        (PAUSE, None),
        ("📢", None),
        ("👂📢😮！", "[sharp gasp]"),  # the first that has a sound
        ("①😭", "[sobbing gasp]"),  # ① is deleted by the model's normaliser
        ("", None),
        ("あ😭", None),  # has words
        ("3😭", None),
    ],
)
def test_input_without_words(monkeypatch, text, lone):
    text = prepare(text)
    assert tags.alone_tag(text) == lone
    worded = any(ch in text for ch in "あ3")

    silent = tags.emit_tags(text)
    if not worded:  # the default: no tag at all, every emoji accounted as dropped
        assert not set("[]<>") & set(silent.text)
        assert not has_emoji(silent.text)
        assert not silent.mapped

    monkeypatch.setattr(tags, "TAG_ONLY_SPEAKS", True)
    assert tags.alone_tag(text) == lone
    speaking = tags.emit_tags(text)
    if lone is not None:
        assert speaking.text == lone
        assert len(speaking.mapped) == 1
    else:
        assert speaking == silent
    assert speaking.mapped + speaking.dropped == silent.mapped + silent.dropped


# ---------------------------------------------------------------------------
# Is there anything to say
# ---------------------------------------------------------------------------


@pytest.mark.parametrize("emoji", list(ywk_emoji.SUPPORTED_EMOJIS))
def test_speech_check_sees_words_not_emoji(emoji):
    assert tags.strip_for_speech_check(f"{emoji}{emoji}！") == "！"
    assert ywk_emoji.is_pronounceable(emoji)  # v4: a sob is a sound
    assert not ywk_emoji.is_pronounceable(tags.strip_for_speech_check(emoji))
    assert ywk_emoji.is_pronounceable(tags.strip_for_speech_check(f"{emoji}あ"))


def test_speech_check_ignores_digits_the_model_deletes():
    assert tags.strip_for_speech_check("①②③④⑤⑥") == ""
    assert tags.strip_for_speech_check("⑦です") == "⑦です"


@pytest.mark.parametrize(
    ("text", "speaks"),
    [
        *((text, True) for text in ("〜〜〜", "～", "♪〜", "!〜", "㈱", "㌔", "℃", "㍿😊", "㊥", "⑦")),
        *((text, False) for text in ("〇", "①", "ﾞ", "♪", "…！", "😊", "")),
    ],
)
def test_speech_check_agrees_before_and_after_the_normaliser(text, speaks):
    """The server asks after ``normalize_text``, the backend before it."""
    from irodori_tts.text_normalization import normalize_text

    check = tags.strip_for_speech_check(text)
    assert ywk_emoji.is_pronounceable(check) is speaks
    assert ywk_emoji.is_pronounceable(normalize_text(check)) is speaks


def test_a_symbol_read_as_a_word_keeps_its_emoji():
    assert emit("㈱😭") == "[tearful, trembling]㈱"
    assert emit("〜😭") == "[tearful, trembling]〜"
    assert tags.alone_tag("㈱😭") is None


# ---------------------------------------------------------------------------
# Leading and trailing emoji, sentence borders
# ---------------------------------------------------------------------------


@pytest.mark.parametrize(
    ("text", "expected"),
    [
        # Leading: applies to what follows; its sound comes first.
        ("😭まじか", "[tearful, trembling]まじか"),
        ("😭😭まじか", "[sobbing gasp][tearful, trembling]まじか"),
        ("😮えっ", "[sharp gasp]えっ"),
        ("😒もういい", "[irritated tongue click][annoyed]もういい"),
        ("「😊ね」", "[cheerful, warm]「ね」"),
        # Trailing: applies to what was just said, across its punctuation.
        ("もういい😒", "[annoyed]もういい[irritated tongue click]"),
        ("やった😆！", "[cheerful, excited]やった！"),
        ("「やった！」😆", "[cheerful, excited]「やった！」"),
        ("やった🤭！？」よし", "やった！？」[soft breathy giggle]よし"),
        # Only the sentence the emoji belongs to.
        ("はい。やった😆", "はい。[cheerful, excited]やった"),
        ("はい。やった。よし👂", "はい。やった。<whisper>よし</whisper>"),
        # The same sentence led and trailed: one tag, not two.
        ("😭負けた😭", "[tearful, trembling]負けた"),
        # Emoji separated by spaces are one run, by anything else two.
        ("負けた😭 😭", "[tearful, trembling]負けた[sobbing gasp]"),
        ("負けた😭！😭", "[tearful, trembling]負けた！"),
        # Wordless sentences pass theirs on: back, or forward from the start.
        ("負けた。\n😭😭", "[tearful, trembling]負けた。[sobbing gasp]\n"),
        ("…😭まじか", "…[tearful, trembling]まじか"),
        ("😭\nまじか", "\n[tearful, trembling]まじか"),
    ],
)
def test_leading_and_trailing_runs(text, expected):
    assert emit(text) == expected


@pytest.mark.parametrize(
    ("text", "expected"),
    [
        ("3.5点だった😊", "[cheerful, warm]3.5点だった"),
        ("３．５点だった😊", "[cheerful, warm]３．５点だった"),
        ("😭3.5点", "[tearful, trembling]3.5点"),
        ("終わり.次😊", "終わり.[cheerful, warm]次"),
        ("2.次😊", "2.[cheerful, warm]次"),
        # Names, abbreviations, addresses, versions.
        ("No.1だ😊", "[cheerful, warm]No.1だ"),
        ("Mr.Children好き😊", "[cheerful, warm]Mr.Children好き"),
        ("vol.2😭", "[tearful, trembling]vol.2"),
        ("ｖｏｌ．２😭", "[tearful, trembling]ｖｏｌ．２"),
        ("example.com見て😊", "[cheerful, warm]example.com見て"),
        ("負けた😭 v2.1.4とa.b", f"[tearful, trembling]負けた{RESET}v2.1.4とa.b"),
        # A full stop: before a space, the end, anything not ASCII.
        ("Hello. World😊", "Hello.[cheerful, warm]World"),
        ("Hello.😊World", f"[cheerful, warm]Hello.{RESET}World"),
        ("え...まじ😊", "え...[cheerful, warm]まじ"),
        ("Hello😊.World", f"[cheerful, warm]Hello.{RESET}World"),
    ],
)
def test_a_dot_inside_a_word_or_number_does_not_end_the_sentence(text, expected):
    assert emit(text) == expected


@pytest.mark.parametrize(
    ("text", "expected"),
    [
        ("疲れた😭、もう寝る", f"[tearful, trembling]疲れた、{RESET}もう寝る"),
        ("疲れた😭,もう寝る", f"[tearful, trembling]疲れた,{RESET}もう寝る"),
        ("りんご😊・みかん😭", "[cheerful, warm]りんご・[tearful, trembling]みかん"),
        ("疲れた🤭、寝る", "疲れた、[soft breathy giggle]寝る"),
        # Past the comma a second emoji belongs to the next phrase, if any.
        ("疲れた😭、😊もう寝る", "[tearful, trembling]疲れた、[cheerful, warm]もう寝る"),
        ("疲れた😭、😊", "[tearful, cheerful]疲れた、"),
        *(
            (f"負けた😭{mark}と言った", f"[tearful, trembling]負けた{mark}{RESET}と言った")
            for mark in "”’〉》〕」"
        ),
        ("負けた😭「次」", f"[tearful, trembling]負けた{RESET}「次」"),
        ("ありがとう😊〜 また", f"[cheerful, warm]ありがとう〜{RESET}また"),
        ("ありがとう😊♪また", f"[cheerful, warm]ありがとう♪{RESET}また"),
        ("負けた😭ｗｗ", "[tearful, trembling]負けたｗｗ"),
        ("負けた😭w次", f"[tearful, trembling]負けたw{RESET}次"),
        ("負けた😭（笑）次", f"[tearful, trembling]負けた（笑）{RESET}次"),
        ("負けた😭笑", "[tearful, trembling]負けた笑"),
        ("負けた😭笑った", f"[tearful, trembling]負けた{RESET}笑った"),
        ("負けた😭win", f"[tearful, trembling]負けた{RESET}win"),
    ],
)
def test_what_stays_with_the_finished_sentence(text, expected):
    assert emit(text) == expected


@pytest.mark.parametrize(
    ("text", "expected"),
    [
        ("負けた。\n…😭まじか", "負けた。\n…[tearful, trembling]まじか"),
        ("負けた。\n...😭まじか", "負けた。\n...[tearful, trembling]まじか"),
        ("負けた。\n😭…まじか", "負けた。\n…[tearful, trembling]まじか"),
        ("負けた😊\n…😭「まじか」", "[cheerful, warm]負けた\n…[tearful, trembling]「まじか」"),
        # No words on that line: back, as for an emoji alone on it.
        ("負けた。\n…😭\nまじか", f"[tearful, trembling]負けた。\n…\n{RESET}まじか"),
        ("負けた。\n…😭", "[tearful, trembling]負けた。\n…"),
        # On the same line the emoji still ends the sentence before it.
        ("負けた。…😭まじか", f"[tearful, trembling]負けた。…{RESET}まじか"),
    ],
)
def test_an_emoji_after_leading_dots_belongs_to_its_own_line(text, expected):
    assert emit(text) == expected


@pytest.mark.parametrize(
    ("text", "expected"),
    [
        ("負けた😭\n次いこう", f"[tearful, trembling]負けた\n{RESET}次いこう"),
        ("負けた\n😆次いこう", "負けた\n[cheerful, excited]次いこう"),
        ("負けた🤭\r\n次", "負けた[soft breathy giggle]\r\n次"),
        ("負けた🤭 \n 次😊", "負けた[soft breathy giggle]\n[cheerful, warm]次"),
    ],
)
def test_newlines_end_a_sentence_and_are_kept(text, expected):
    assert emit(text) == expected


@pytest.mark.parametrize(
    ("text", "expected"),
    [
        ("疲れた🤭　もう寝る", "疲れた[soft breathy giggle]もう寝る"),  # U+3000
        (" 😊 こんにちは ", "[cheerful, warm]こんにちは "),
        ("Hello📢 World", "Hello World"),  # no tag there: the space stays
        ("Hello🎉 World", "Hello World"),
        ("負けた😭 くやしい😭", "[tearful, trembling]負けた くやしい"),
        ("a b c😊", "[cheerful, warm]a b c"),  # inside a sentence: untouched
    ],
)
def test_spaces_go_only_where_a_tag_touches_them(text, expected):
    assert emit(text) == expected


# ---------------------------------------------------------------------------
# ⏸️
# ---------------------------------------------------------------------------


@pytest.mark.parametrize(
    ("text", "expected"),
    [
        (f"え{PAUSE}{PAUSE} {PAUSE}まじ", "え[pause] まじ"),
        (f"{PAUSE}まじ{PAUSE}", "まじ"),
        (f"😭{PAUSE}まじ", "[tearful, trembling]まじ"),  # nothing heard before it
        (f"{SIGH}{PAUSE}もう寝る", "[long breathy sigh][pause]もう寝る"),
        (f"疲れた{SIGH}{PAUSE}寝る", "疲れた[long breathy sigh][pause]寝る"),
        (f"疲れた{PAUSE}{SIGH}寝る", "疲れた[pause][long breathy sigh]寝る"),
        (f"疲れた{SIGH}。{PAUSE}寝る", "疲れた。[long breathy sigh][pause]寝る"),
        (f"え{PAUSE}まじ😊", "[cheerful, warm]え[pause]まじ"),  # still one sentence
        (f"急いで⏩{PAUSE}ね", "<fast>急いで</fast>[pause]ね"),
        (f"え{PAUSE}\n{PAUSE}\nまじ", "え[pause]\n\nまじ"),
    ],
)
def test_pause(text, expected):
    assert emit(text) == expected


# ---------------------------------------------------------------------------
# Choosing between several, the tag in force, the reset
# ---------------------------------------------------------------------------


@pytest.mark.parametrize(
    ("text", "expected"),
    [
        ("あ😭🙏😠", "[tearful, pleading]あ"),  # the first two
        ("あ😆😊", "[cheerful, warm]あ"),  # the same first word: the next one
        ("あ😊😆", "[cheerful, excited]あ"),
        ("あ🤐📞", "[muffled, closed-mouth]あ"),  # 📞 has nothing to add
        ("あ⏩👂", "<fast>あ</fast>"),  # one scope
        ("あ🤭😮", "あ[soft breathy giggle]"),  # one sound
        ("あ😭😮", "[tearful, trembling]あ[sharp gasp]"),  # a single 😭 has no sound due
        ("あ👂😊", "<whisper>[cheerful, warm]あ</whisper>"),  # inside whisper / soft
        ("あ⏩😊", "[cheerful, warm]<fast>あ</fast>"),  # before the others
        ("😮あ👂😊", "[sharp gasp]<whisper>[cheerful, warm]あ</whisper>"),
    ],
)
def test_one_of_each_kind_per_sentence(text, expected):
    assert emit(text) == expected


def test_a_tag_still_in_force_is_not_repeated():
    result = tags.emit_tags("あ😊。い😊。う😭。え😊")
    assert result.text == "[cheerful, warm]あ。い。[tearful, trembling]う。[cheerful, warm]え"
    assert result.mapped == Counter({"😊": 3, "😭": 1})
    assert not result.dropped


def test_reset_comes_once_and_only_before_words(monkeypatch):
    assert emit("あ😭。い。う。") == f"[tearful, trembling]あ。{RESET}い。う。"
    assert emit("あ😭\n…\nい") == f"[tearful, trembling]あ\n…\n{RESET}い"
    assert emit("あ👂 い") == "<whisper>あ</whisper>い"  # a scope ends by itself
    assert emit("あ😭 い👂") == f"[tearful, trembling]あ<whisper>{RESET}い</whisper>"
    assert emit("あ😭 い。う😭") == f"[tearful, trembling]あ{RESET}い。[tearful, trembling]う"

    monkeypatch.setattr(tags, "RESET_TAG", "")
    assert emit("あ😭 い。う😭") == "[tearful, trembling]あ い。う"


# ---------------------------------------------------------------------------
# The cap and the counts
# ---------------------------------------------------------------------------


def test_the_cap_drops_from_the_end_in_whole_pairs():
    result = tags.emit_tags("あ👂" * 20)
    assert result.text == "<whisper>あ</whisper>" * 12 + "あ" * 8
    assert result.mapped == Counter({"👂": 12})
    assert result.dropped == Counter({"👂": 8})


def test_the_cap_counts_every_kind_and_leaves_no_pause_at_the_end(monkeypatch):
    monkeypatch.setattr(tags, "MAX_TAGS_PER_CHUNK", 3)
    assert emit("あ💪い💪う💪") == (
        "[determined]<forceful>あ</forceful><forceful>い</forceful>う"
    )
    # The pause was the third tag and the sound behind it the fourth.
    assert emit(f"あ🤭い🤭う{PAUSE}😮") == "あ[soft breathy giggle]い[soft breathy giggle]う"
    monkeypatch.setattr(tags, "MAX_TAGS_PER_CHUNK", 0)
    assert emit("Hello😊 World🤭") == "Hello World"  # the space comes back with the tag gone


def test_the_cap_does_not_let_a_feeling_run_on(monkeypatch):
    cry, reset = "[tearful, trembling]", RESET
    # 1 pause + 6 pairs = 13 tags: the last feeling goes with its reset.
    result = tags.emit_tags(f"え{PAUSE}" + "あ😭い。" * 6)
    assert result.text.count(cry) == result.text.count(reset) == 5
    assert result.text.endswith(f"{cry}あ{reset}い。あい。")
    assert result.dropped == Counter({"😭": 1})

    monkeypatch.setattr(tags, "MAX_TAGS_PER_CHUNK", 1)
    assert emit("あ😭い") == "あい"
    assert emit("あ😭") == f"{cry}あ"  # nothing was to end it
    monkeypatch.setattr(tags, "MAX_TAGS_PER_CHUNK", 2)
    assert emit("あ😭😭い") == f"{cry}あ{reset}い"  # the sob makes room for the reset
    assert emit("あ😭い😊う😠") == f"{cry}あ{reset}いう"  # ended by a dropped feeling
    monkeypatch.setattr(tags, "RESET_TAG", "")
    assert emit("あ😭い。う😊え😠") == f"{cry}あい。[cheerful, warm]うえ"


def _colours(text: str) -> list[tuple[str, str]]:
    """Every character with the delivery tag in force there."""
    sounds = {f"[{row.event}]" for row in tags._ROWS if row.event} | {"[pause]"}
    now, out, at = "", [], 0
    for tag in TAG_RE.finditer(text):
        out += [(ch, now) for ch in text[at : tag.start()] if not ch.isspace()]
        at = tag.end()
        name = tag.group(0)
        if name.startswith("[") and name not in sounds:
            now = "" if name == RESET else name
    return out + [(ch, now) for ch in text[at:] if not ch.isspace()]


def test_under_any_cap_a_sentence_has_its_own_feeling_or_none(monkeypatch):
    rng = random.Random(6)
    emojis = list(ywk_emoji.SUPPORTED_EMOJIS)
    for _ in range(3000):
        text = prepare(_mix(rng, [_WORDS, _MARKS, emojis]))
        monkeypatch.setattr(tags, "MAX_TAGS_PER_CHUNK", 1000)
        free = _colours(tags.emit_tags(text).text)
        cap = rng.randrange(0, 9)
        monkeypatch.setattr(tags, "MAX_TAGS_PER_CHUNK", cap)
        result = tags.emit_tags(text).text
        assert count_tags(result) <= cap
        capped = _colours(result)
        assert len(free) == len(capped)
        for (ch, wanted), (other, got) in zip(free, capped):
            assert ch == other and (got in ("", wanted) or not tags._is_word(ch)), repr(text)


@pytest.mark.parametrize(
    ("text", "pieces"),
    [
        ("", []),
        ("負けた", ["負けた"]),
        ("負けた！！😭明日", ["負けた！！😭", "明日"]),
        ("「負けた。」😭 明日", ["「負けた。」😭 ", "明日"]),
        ("負けた。\n😊明日", ["負けた。\n", "😊明日"]),
        ("負けた。\n\n…😭明日", ["負けた。\n\n", "…😭明日"]),
        ("負けた。\n😭", ["負けた。\n😭"]),
        ("！😭\n！負けた", ["！😭\n！負けた"]),
        ("疲れた😭、😊もう寝る", ["疲れた😭、", "😊もう寝る"]),
        ("No.1だ。3.5点", ["No.1だ。", "3.5点"]),
        ("。😭\n！", ["。😭\n！"]),
    ],
)
def test_split_sentences(text, pieces):
    assert tags.split_sentences(text) == pieces


def test_split_sentences_loses_nothing():
    rng = random.Random(9)
    emojis = list(ywk_emoji.SUPPORTED_EMOJIS)
    for _ in range(3000):
        text = _mix(rng, [_WORDS, _MARKS, emojis, _OTHER_EMOJI])  # unfiltered too
        pieces = tags.split_sentences(text)
        assert "".join(pieces) == text and all(pieces), repr(text)
        for piece in pieces if len(pieces) > 1 else ():
            assert any(map(tags._is_word, piece)), repr(text)


def test_counts_cover_every_emoji_once():
    result = tags.emit_tags(f"あ😭😭😭🙏😠📢{PAUSE}い{PAUSE}")
    assert result.text == f"[tearful, pleading]あ[sobbing gasp][pause]{RESET}い"
    assert result.mapped == Counter({"😭": 3, "🙏": 1, PAUSE: 1})
    assert result.dropped == Counter({"😠": 1, "📢": 1, PAUSE: 1})


@pytest.mark.parametrize("text", ["", "テスト。(´・ω・`) www 888 〜ー々 ①②", "Hello.  World\n\n次 "])
def test_text_without_emoji_is_untouched(text):
    assert tags.emit_tags(text) == tags.TagResult(text, Counter(), Counter())


# ---------------------------------------------------------------------------
# Brackets
# ---------------------------------------------------------------------------


@pytest.mark.parametrize(
    ("text", "expected"),
    [
        ("[お知らせ]です", "（お知らせ）です"),
        ("［お知らせ］です", "（お知らせ）です"),
        ("﹇お知らせ﹈", "（お知らせ）"),
        ("[a[b]c]", "（a（b）c）"),  # nested
        ("[閉じない", "（閉じない"),
        ("開かない]", "開かない）"),
        ("<whisper>ないしょ", "ないしょ"),  # unclosed
        ("<WhisPer>な</WHISPER>い", "ない"),
        ("＜／whisper＞な", "／whisperな"),  # a full-width slash was never a tag
        ("﹤fast﹥な＜/fast＞い", "ない"),
        ("<whi<fast>sper>な", "whisperな"),  # deletion must not build a tag
        ("[<soft>n]", "（n）"),
        ("<s><pad><|system|>", "spad|system|"),  # special tokens of the vocabulary
        ("1<2>0", "120"),
        ("あ[n]い", "あい"),  # as v4
        ("あ\\[n\\]い", "あい"),
        ("あ［n］い", "あ（n）い"),  # v4 does not drop this one either
        ("（笑）「」【】《》", "（笑）「」【】《》"),
    ],
)
def test_neutralise(text, expected):
    assert tags.neutralise_brackets(text) == expected
    assert tags.neutralise_brackets(expected) == expected


@pytest.mark.parametrize("name", SCOPES)
def test_every_scoped_tag_is_deleted(name):
    for spelled in (name, name.upper(), name.title()):
        assert tags.neutralise_brackets(f"あ<{spelled}>い</{spelled}>う") == "あいう"
        assert tags.neutralise_brackets(f"あ＜{spelled}＞い") == "あい"


def test_no_character_of_unicode_brings_a_bracket_back():
    """Every code point whose NFKC contains an ASCII bracket is handled; with
    this Python's Unicode tables there are 12, the four themselves included."""
    risky = [
        chr(cp)
        for cp in range(sys.maxunicode + 1)
        if not 0xD800 <= cp <= 0xDFFF and set("[]<>") & set(unicodedata.normalize("NFKC", chr(cp)))
    ]
    assert len(risky) == 12
    for ch in risky:
        out = tags.neutralise_brackets(f"あ{ch}い")
        assert not set("[]<>") & set(unicodedata.normalize("NFKC", out)), hex(ord(ch))


# ---------------------------------------------------------------------------
# Properties over random mixes
# ---------------------------------------------------------------------------

_WORDS = ["あ", "負けた", "3", "5", "Hello", "ー", "w", "①", "n", "whisper", "/", "が"]
_MARKS = ["。", "！", "？", "…", ".", "．", "、", "」", "「", ")", '"', " ", "　", "\n", "\r\n", "\\"]
_BRACKETS = [
    *"[]<>［］＜＞﹇﹈﹤﹥",
    "[n]",
    "\\[n\\]",
    *(f"<{name}>" for name in SCOPES),
    *(f"</{name}>" for name in SCOPES),
    "[screaming]",
    "＜WHISPER＞",
]
_OTHER_EMOJI = ["🎉", "🏻", "\U0000FE0F", "\U0000200D", "🇯", "🇯🇵", "❤️", "1️⃣", "💨", "⏸", "㊗"]


def _mix(rng: random.Random, pools: list[list[str]]) -> str:
    return "".join(rng.choice(rng.choice(pools)) for _ in range(rng.randrange(0, 40)))


def test_random_mixes_keep_every_promise():
    rng = random.Random(20261229)
    emojis = list(ywk_emoji.SUPPORTED_EMOJIS)
    for _ in range(6000):
        raw = _mix(rng, [_WORDS, _MARKS, _BRACKETS, emojis, emojis, _OTHER_EMOJI])

        clean = tags.neutralise_brackets(ywk_emoji.filter_text(raw).text)
        assert tags.neutralise_brackets(clean) == clean, repr(raw)
        assert not set("[]<>") & set(unicodedata.normalize("NFKC", clean)), repr(raw)

        result = tags.emit_tags(clean)
        assert not has_emoji(result.text), repr(raw)
        assert_well_formed(result.text)
        assert count_tags(result.text) <= tags.MAX_TAGS_PER_CHUNK, repr(raw)

        # The words and marks survive in order; only spaces may go.
        def body(text: str) -> str:
            return re.sub(r"[ 　]", "", text)

        expected = clean
        for emoji in sorted(emojis, key=len, reverse=True):
            expected = expected.replace(emoji, "")
        assert body(TAG_RE.sub("", result.text)) == body(expected), repr(raw)

        # Every emoji is counted, once.
        rest, total = clean, Counter()
        for emoji in sorted(emojis, key=len, reverse=True):
            total[emoji] = rest.count(emoji)
            rest = rest.replace(emoji, "")
        assert result.mapped + result.dropped == +total, repr(raw)


def test_every_pair_of_the_45_leaves_no_emoji():
    for first in ywk_emoji.SUPPORTED_EMOJIS:
        for second in ywk_emoji.SUPPORTED_EMOJIS:
            for text in (f"{first}{second}", f"{first}あ{second}い", f"あ{first}{second}"):
                out = tags.emit_tags(text).text
                assert not has_emoji(out), text
                assert_well_formed(out)


def test_unfiltered_input_still_leaves_no_emoji():
    """The server filters first; should that ever be skipped, nothing leaks."""
    result = tags.emit_tags("あ🎉⏸い🙏🏻")
    assert result.text == "[pleading, earnest]あ[pause]い"
    assert result.dropped == Counter({"🎉": 1})


# ---------------------------------------------------------------------------
# Imports
# ---------------------------------------------------------------------------


def test_the_module_needs_neither_torch_nor_the_upstream():
    """cpu-fast runs on a small Python without torch."""
    code = (
        "import sys; sys.path.insert(0, sys.argv[1]); import ywk_emoji_tags;"
        "bad = [m for m in sys.modules if m.split('.')[0] in"
        " ('torch', 'numpy', 'transformers', 'irodori_tts', 'irodori_openai_tts')];"
        "assert not bad, bad"
    )
    done = subprocess.run(
        [sys.executable, "-c", code, str(SERVER)],
        capture_output=True,
        text=True,
        env={**os.environ, "PYTHONDONTWRITEBYTECODE": "1"},
        check=False,
    )
    assert done.returncode == 0, done.stderr

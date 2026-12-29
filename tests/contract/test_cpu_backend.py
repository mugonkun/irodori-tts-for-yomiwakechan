"""docs/design/cpu-fast.md §2〜§5: the child-process backend, against a fake worker.

The other contract tests run with torch in this interpreter; one interpreter
holds one backend.  So the parts are tested directly here, and the whole --
``ywk_server`` imported with torch *blocked* -- in a subprocess at the end.
"""

from __future__ import annotations

import dataclasses
import hashlib
import io
import json
import os
import random
import subprocess
import sys
import threading
import time
import types
import wave
from pathlib import Path

import numpy as np
import pytest
import soundfile as sf

import ywk_cpu_backend as cpu
import ywk_emoji
import ywk_emoji_tags
from conftest import ROOT, SERVER, UPSTREAM_CORE, UPSTREAM_SERVER

FAKE = Path(__file__).resolve().parents[1] / "fake_irodori_cpu.py"
JA = "つくよみちゃん＝仮"


def spec(voice_id, **kwargs):
    base = dict(voice_id=voice_id, no_ref=False, ref_wav=None)
    return types.SimpleNamespace(**{**base, **kwargs})


NO_REF = spec("デフォルト", no_ref=True)


class World:
    """A data folder, a fake program, and the backend objects on top of them."""

    def __init__(self, tmp: Path, monkeypatch, **config) -> None:
        self.root = tmp / "声 voices"
        self.root.mkdir()
        self.log = tmp / "log.jsonl"
        monkeypatch.setenv("FAKE_LOG", str(self.log))
        self.model = tmp / "model.gguf"
        self.model.write_bytes(b"GGUF....")
        self.config = cpu.Config(FAKE, self.model, threads=4, **config)
        self.voices = [NO_REF]
        self.backend = cpu.Backend(self.config)
        self.backend.connect(
            cpu.VoiceHooks(
                root=lambda: self.root,
                sources=lambda v: ([v.ref_wav], None) if v.ref_wav else ([], "参照 wav が無い"),
                stem=lambda i: "ywk-" + hashlib.sha256(i.encode()).hexdigest()[:12],
                digest=lambda p: hashlib.sha256(p.read_bytes()).hexdigest() if p.is_file() else None,
                all=lambda: self.voices,
            )
        )
        self.client = self.backend.client
        self.store = self.backend.store
        self.runtime = cpu.CpuRuntime(self.client, self.store, self.backend.fixed)

    def recording(self, name="ref.wav", seconds=1.0, level=0.1):
        path = self.root / name
        sf.write(str(path), np.full(int(8000 * seconds), level), 8000)
        return path

    def speaker(self, voice_id=JA, **kwargs):
        voice = spec(voice_id, ref_wav=str(self.recording(**kwargs)))
        self.voices.append(voice)
        return voice

    def entries(self):
        if not self.log.exists():
            return []
        return [json.loads(line) for line in self.log.read_text(encoding="utf-8").splitlines()]

    def requests(self):
        return [entry for entry in self.entries() if entry.get("type") == "synthesize"]

    def workers(self):
        return [entry for entry in self.entries() if "worker" in entry]

    def made(self):
        return [entry for entry in self.entries() if "voice" in entry and "out" in entry]

    def speak(self, text="こんにちは。", voice=NO_REF, **kwargs):
        return self.runtime.synthesize(cpu.SamplingRequest(text=text, voice=voice, **kwargs))


@pytest.fixture()
def world(tmp_path, monkeypatch):
    made = World(tmp_path, monkeypatch)
    yield made
    made.backend.shutdown()


# --------------------------------------------------------------- configuration


def test_config_reads_the_four_names(tmp_path, capsys):
    exe, model = tmp_path / "a.exe", tmp_path / "m.gguf"
    exe.touch()
    model.touch()
    env = {cpu.EXE_ENV: str(exe), cpu.MODEL_ENV: str(model)}
    config = cpu.read_config(env)
    assert (config.threads, config.decoder) == (min(8, max(2, os.cpu_count() // 2)), "w768-48k")
    config = cpu.read_config({**env, cpu.THREADS_ENV: "3", cpu.DECODER_ENV: "original"})
    assert (config.threads, config.decoder) == (3, "original")
    assert capsys.readouterr().err == ""
    config = cpu.read_config({**env, cpu.THREADS_ENV: "0", cpu.DECODER_ENV: "best"})
    assert (config.threads, config.decoder) == (cpu.default_threads(), "w768-48k")
    assert capsys.readouterr().err.count("ywk_server: ") == 2


@pytest.mark.parametrize(
    ("cores", "want"), [(None, 2), (1, 2), (4, 2), (6, 3), (12, 6), (16, 8), (32, 8)]
)
def test_half_the_cpu_and_eight_at_most(monkeypatch, cores, want):
    monkeypatch.setattr(os, "cpu_count", lambda: cores)  # the sentence the launcher shows
    assert cpu.default_threads() == want


@pytest.mark.parametrize("name", [cpu.EXE_ENV, cpu.MODEL_ENV])
def test_a_missing_file_is_one_line_without_a_path(tmp_path, name):
    here = tmp_path / "x"
    here.touch()
    env = {cpu.EXE_ENV: str(here), cpu.MODEL_ENV: str(here)}
    for bad in ("", str(tmp_path / "gone")):
        with pytest.raises(cpu.ConfigError) as caught:
            cpu.read_config({**env, name: bad})
        assert name in str(caught.value)
        assert str(tmp_path) not in str(caught.value) and "\n" not in str(caught.value)


# ------------------------------------------------------------------ the client


def test_the_command_line(world):
    world.speak()
    assert world.workers()[0]["worker"] == ["--threads", "4", "--codec-decoder", "w768-48k"]


def test_chunks_are_joined_and_checked(world):
    world.client.start()
    spoken = world.client.synthesize("あ" * 25, voice=None, options={"seed": 7})
    assert len(spoken.pcm) == int(2.5 * 48000) * 2  # three lines, each over 64 KiB
    assert spoken.seed == 7
    assert spoken.worked_s == pytest.approx(0.06)


def test_a_fatal_answer_is_a_load_failure(world):
    world.model.write_bytes(b"nope")
    with pytest.raises(RuntimeError, match="not a GGUF file"):
        world.client.start()


def test_a_program_that_is_not_one_is_a_load_failure(world, tmp_path):
    bad = tmp_path / "bad.exe"
    bad.write_bytes(b"not a program")
    client = cpu.Client(dataclasses.replace(world.config, exe=bad), world.store.folder)
    with pytest.raises(RuntimeError, match="could not be started"):
        client.start()


def test_a_crash_in_mid_audio_is_retried_once(world):
    result = world.speak("CRASH1です")
    assert len(world.requests()) == 2
    assert world.client.starts == 2
    # Nothing of the first try is left in the audio.
    assert result.audio.shape[1] == int(len("CRASH1です") * 0.1 * 48000)


def test_a_second_crash_is_a_failure_and_the_next_request_works(world):
    with pytest.raises(RuntimeError, match="exit code 7.*twice"):
        world.speak("CRASHです")
    assert len(world.requests()) == 2
    assert world.speak().audio.shape[1] > 0


def test_a_hang_is_cut_off_and_retried(world):
    world.client._request_timeout = 1.0
    started = time.monotonic()
    with pytest.raises(RuntimeError, match="no answer in time"):
        world.speak("HANG")
    assert time.monotonic() - started < 15
    assert len(world.requests()) == 2


def test_a_child_that_died_while_idle_is_replaced_quietly(world):
    world.speak()
    world.client._child.process.kill()
    world.client._child.process.wait()
    assert world.client.pid is None
    world.speak()
    assert world.client.pid is not None
    assert len(world.requests()) == 2


def test_audio_before_an_error_is_not_returned(world):
    with pytest.raises(RuntimeError, match="something broke inside"):
        world.speak("LATE")
    assert len(world.requests()) == 1, "an internal error is an answer, not a dead child"
    assert world.client.starts == 1


def test_a_gap_in_the_audio_is_noticed(world):
    with pytest.raises(RuntimeError, match="skipped a piece"):
        world.speak("GAP" + "あ" * 30)


def test_an_answer_without_audio_is_retried_once(world):
    result = world.speak("ZERO1です")
    assert len(world.requests()) == 2
    assert world.client.starts == 2, "the child is replaced, as after a crash"
    assert result.audio.shape[1] == int(len("ZERO1です") * 0.1 * 48000)
    assert result.audio.any()


def test_no_audio_twice_is_a_failure_and_not_silence(world):
    with pytest.raises(RuntimeError, match="sent no audio.*twice"):
        world.speak("ZEROです")
    assert len(world.requests()) == 2
    assert world.speak().audio.any()


def test_only_listed_options_can_leave(world):
    with pytest.raises(RuntimeError, match="num_steps"):
        world.client.synthesize("x", voice=None, options={"num_steps": 40})
    assert world.requests() == []


def test_stop_starts_nothing_new_until_reopened(world):
    world.speak()
    child = world.client._child
    world.backend.shutdown()
    assert not child.alive
    with pytest.raises(RuntimeError, match="shutting down"):
        world.speak()
    world.backend.resume()
    assert world.speak().audio.shape[1] > 0


@pytest.mark.skipif(os.name != "nt", reason="job objects are Windows'")
def test_the_child_dies_with_a_parent_that_is_killed(world, tmp_path):
    code = (
        "import sys, os, pathlib; sys.path.insert(0, sys.argv[1])\n"
        "import ywk_cpu_backend as c\n"
        "p = c._start_child([sys.executable, '-c', 'import time; time.sleep(120)'], cwd=pathlib.Path('.'))\n"
        "print(p.pid, flush=True); os._exit(4)"
    )
    done = subprocess.run(
        [sys.executable, "-B", "-c", code, str(SERVER)], capture_output=True, text=True, timeout=60
    )
    pid = int(done.stdout)
    for _ in range(50):
        listed = subprocess.run(["tasklist", "/FI", f"PID eq {pid}", "/NH"], capture_output=True).stdout
        if str(pid).encode() not in listed:
            return
        time.sleep(0.1)
    subprocess.run(["taskkill", "/F", "/PID", str(pid)], capture_output=True)
    pytest.fail("the child outlived its parent")


# ------------------------------------------------------- options and the traps


def test_what_a_default_request_sends(world):
    world.speak(seed=5)
    sent = world.requests()[0]
    sent.pop("id")
    assert sent == {
        "type": "synthesize",
        "text": "こんにちは。",
        "voice": "none",
        "seed": 5,
        "tail_window_size": 20,
        "tail_std_threshold": 0.05,
        "tail_mean_threshold": 0.1,
    }


def test_every_v4_only_value_stays_here(world):
    values = dict(
        num_steps=12, cfg_scale_text=1.0, cfg_scale=2.0, sway_coeff=0.5, t_schedule_mode="sway",
        rescale_k=1.0, speaker_kv_scale=1.0, min_seconds=1.0, max_seconds=9.0, num_candidates=3,
        max_text_len=9, truncation_factor=0.5,
    )  # fmt: skip
    world.speak(**values)
    assert not set(values) & set(world.requests()[0])


@pytest.mark.parametrize("seed", [2**53, 2**63 - 1, 2**53 + 17])
def test_t1_a_large_seed_is_folded_and_reported(world, seed):
    result = world.speak(seed=seed)
    assert result.used_seed == seed & (2**53 - 1) == world.requests()[0]["seed"]
    assert world.speak(seed=result.used_seed).used_seed == result.used_seed


def test_a_drawn_seed_is_shared_by_the_chunks_and_new_per_request(world):
    request = cpu.SamplingRequest(text="一。", voice=NO_REF)
    seeds = {
        world.runtime.synthesize(dataclasses.replace(request, text=text)).used_seed
        for text in ("一。", "二。", "三。")
    }
    assert len(seeds) == 1
    assert world.speak().used_seed not in seeds


def test_t2_a_caption_over_the_limit_is_shortened_once(world):
    result = world.speak(voice_caption="声" * 2048, instructions="話" * 300)
    asked = world.requests()
    assert len(asked) == 3
    assert 150 < len(asked[-1]["voice_caption"]) <= 252
    assert 150 < len(asked[-1]["instructions"]) <= 252
    assert len(result.messages) == 2 and all(m.isascii() for m in result.messages)  # a header


def test_t3_short_text_at_high_speed(world):
    result = world.speak("草", duration_scale=1 / 3)
    assert result.audio.shape[1] == 24000
    assert world.requests()[-1]["seconds"] == 0.5
    assert "duration_scale" not in world.requests()[-1]


def test_t3_long_text_at_low_speed_is_split(world):
    text = "きょうはいいてんきですね。" * 4  # 5.2 s, times 12
    result = world.speak(text, duration_scale=12.0)
    spoken = [r["text"] for r in world.requests()][1:]
    assert "".join(spoken) == text and len(spoken) == 2
    assert result.audio.shape[1] == pytest.approx(5.2 * 12 * 48000, abs=4)


def test_a_short_sentence_in_a_long_text_does_not_shorten_the_text(world):
    # The child cuts a text over 60 s itself and refuses one sentence of it.
    long = "あいうえおかきくけこさしすせそたちつて。" * 60  # 120 s, 80 s at this speed
    result = world.speak(long + "草｡" + long, voice=world.speaker(), duration_scale=1 / 1.5)
    fixed = [r["text"] for r in world.requests() if "seconds" in r]
    assert all(len(text) <= cpu.SHORT_TEXT and "草" in text for text in fixed)
    assert result.audio.shape[1] > 155 * 48000


@pytest.mark.parametrize(("given", "want"), [(0.1, 0.5), (5.0, 5.0), (600.0, 60.0)])
def test_t4_seconds_are_clamped_and_go_alone(world, given, want):
    world.speak(seconds=given, duration_scale=0.7)
    assert world.requests()[0]["seconds"] == want
    assert "duration_scale" not in world.requests()[0]


def test_t5_keep_tail_goes_without_tail_values(world):
    world.speak(trim_tail=False, tail_window_size=99, tail_std_threshold=0.9)
    sent = world.requests()[0]
    assert sent["keep_tail"] is True
    assert not [key for key in sent if key.startswith("tail_")]


def test_a_tail_threshold_of_zero_becomes_tiny(world):
    world.speak(tail_std_threshold=0.0, tail_mean_threshold=0)
    assert 0 < world.requests()[0]["tail_std_threshold"] < 1e-3
    assert 0 < world.requests()[0]["tail_mean_threshold"] < 1e-3


@pytest.mark.parametrize("with_reference", [False, True])
def test_t6_a_text_too_long_for_one_pass_is_split_under_one_seed(world, with_reference):
    voice = world.speaker() if with_reference else NO_REF
    text = "あいうえおかきくけこ" * 150  # 150 s, not one mark to cut at
    result = world.speak(text, voice=voice)
    spoken = [r for r in world.requests() if len(r["text"]) <= 600]
    assert "".join(r["text"] for r in spoken) == text
    assert {r["seed"] for r in world.requests()} == {result.used_seed}
    assert result.audio.shape[1] == 150 * 48000


def test_t7_a_refusal_nobody_expected_is_the_callers_400(world, monkeypatch):
    monkeypatch.setattr(cpu, "_too_long", lambda refusal: False)
    with pytest.raises(ValueError, match="takes several requests"):
        world.speak("あ" * 700)


def test_lone_surrogates_do_not_reach_the_pipe(world):
    world.speak("こん\ud800にちは")
    assert world.requests()[0]["text"] == "こんにちは"


@pytest.mark.parametrize(
    ("text", "want"),
    [
        ("一二三。四五六。", ("一二三。", "四五六。")),
        ("「一二三。」四五六", ("「一二三。」", "四五六")),
        ("一二三。\U0001F62D四五六", ("一二三。\U0001F62D", "四五六")),
        ("一二三、四五六", ("一二三、", "四五六")),
        ("一二｡三四五六七八", ("一二｡", "三四五六七八")),
        ("円周率は3.14159です", ("円周率は3.", "14159です")),  # no mark at all: the middle
        ("一二三四", ("一二", "三四")),
        ("一二三！！\U0001F62D四五六七", ("一二三！！\U0001F62D", "四五六七")),
        ("「一二三。」\U0001F62D四五六七", ("「一二三。」\U0001F62D", "四五六七")),
        ("一二三。\n\U0001F62D四五六七", ("一二三。", "\U0001F62D四五六七")),
        ("一。二三四、五六七八\U0001F62D", ("一。", "二三四、五六七八\U0001F62D")),
        ("一二三四、五六七八\U0001F62D", ("一二三四、", "五六七八\U0001F62D")),  # too long all the same
        ("一", None),
    ],
)
def test_split_in_two(text, want):
    got = cpu.split_in_two(text)
    if text.startswith("円"):  # only the cut at the full stop is ruled out
        assert "".join(got) == text
    else:
        assert got == want


# -------------------------------------------------------------- captions (§4-2)

SINGLE, VOICE, STYLE = "ひとつ", "こえ", "はなしかた"


@pytest.mark.parametrize(
    ("given", "without", "with_recording"),
    [
        ((None, None, None), {}, {}),
        ((SINGLE, None, None), {"voice_caption": SINGLE, "instructions": SINGLE}, {"instructions": SINGLE}),
        ((None, VOICE, None), {"voice_caption": VOICE}, {}),
        ((None, None, STYLE), {"instructions": STYLE}, {"instructions": STYLE}),
        ((None, VOICE, STYLE), {"voice_caption": VOICE, "instructions": STYLE}, {"instructions": STYLE}),
        # 裁定 10: the pair alone, even where nothing of it can be used.
        ((SINGLE, VOICE, None), {"voice_caption": VOICE}, {}),
        ((SINGLE, " ", ""), {"voice_caption": SINGLE, "instructions": SINGLE}, {"instructions": SINGLE}),
    ],
)
def test_the_caption_table(given, without, with_recording):
    assert cpu.route_captions(*given, has_reference=False) == without
    assert cpu.route_captions(*given, has_reference=True) == with_recording


def test_the_single_caption_policy_is_one_constant(monkeypatch):
    monkeypatch.setattr(cpu, "SINGLE_CAPTION_WITHOUT_REFERENCE", ("instructions",))
    assert cpu.route_captions(SINGLE, None, None, has_reference=False) == {"instructions": SINGLE}


# ------------------------------------------------------------- text and emoji


def test_tags_go_in_at_the_last_step(world):
    world.speak("負けた\U0001F62D")
    assert world.requests()[0]["text"] == ywk_emoji_tags.emit_tags("負けた\U0001F62D").text
    assert world.requests()[0]["text"].startswith("[")


def test_a_piece_without_words_is_not_sent(world):
    result = world.speak("\U0001F62D")
    assert world.requests() == []
    assert not result.audio.any() and result.audio.shape == (1, 4800)


def bound_splitter(**options):
    """The upstream's own ``_speech_chunks`` with our borders bound into it, and
    the chunks it makes of a text -- options read, defaults applied, by the upstream."""
    from irodori_openai_tts import app as upstream

    options.setdefault("chunking_enabled", True)  # conftest's environment turns it off
    names = ("_build_sampling_request", "_split_text_for_speech", "encode_audio")
    before = {name: getattr(upstream, name) for name in names}

    def chunks(text, bind=True):
        payload = upstream.SpeechRequest(
            model="irodori-tts", input=text, voice="x", irodori=upstream.IrodoriOptions(**options)
        )
        request = types.SimpleNamespace(seconds=options.get("seconds"))
        try:
            if bind:
                cpu.Backend.bind_upstream(None, upstream)
            return upstream._speech_chunks(payload, request)
        finally:
            for name, value in before.items():
                setattr(upstream, name, value)

    return chunks


#: 91 characters, over the upstream's default of 80; no mark inside.
LOST = "きのうのたいかいは" * 9 + "負け方をしたんだよなあ"
WON = "明日は絶対に勝つから見ていてね"
CRY = "[tearful, trembling]"
WARM = "[cheerful, warm]"


@pytest.mark.parametrize(
    ("text", "want"),
    [
        (f"{LOST}！！😭{WON}", [f"{CRY}{LOST}！！", WON]),
        (f"{LOST}！？😭{WON}", [f"{CRY}{LOST}！？", WON]),
        (f"{LOST}。。。😭{WON}", [f"{CRY}{LOST}。。。", WON]),
        (f"「{LOST}。」😭{WON}", [f"{CRY}「{LOST}。」", WON]),
        (f"{LOST}。😭😭 {WON}", [f"{CRY}{LOST}。[sobbing gasp]", WON]),
        (f"{LOST}😭{WON}", [f"{CRY}{LOST}", WON]),
        (f"{LOST}😭、😊{WON}", [f"{CRY}{LOST}、", f"{WARM}{WON}"]),
        (f"{LOST}。\n😊{WON}", [f"{LOST}。", f"{WARM}{WON}"]),
        (f"{LOST}！\n\n😭{WON}", [f"{LOST}！", f"{CRY}{WON}"]),
        (f"{LOST}、\n😭{WON}", [f"{LOST}、", f"{CRY}{WON}"]),
        (f"{LOST}。\r\n…😭{WON}", [f"{LOST}。", f"…{CRY}{WON}"]),
        (f"{LOST}。\n😭", [f"{CRY}{LOST}。\n"]),  # nothing follows: about what was said
        (f"😊。{LOST}。😭", [f"。[cheerful, tearful]{LOST}。"]),
        (f"{LOST}！、ｗｗ「{WON}😊", [f"{LOST}！、ｗｗ", f"{WARM}「{WON}"]),
        # A comma does not part an emoji from the head of its sentence ...
        (f"{LOST}、{WON}😭", [f"{CRY}{LOST}、{WON}"]),
        # ... and is a border as ever where there is none.
        (f"{LOST}、{WON}。", [f"{LOST}、", f"{WON}。"]),
    ],
    ids=range(16),
)  # fmt: skip
def test_an_emoji_stays_with_its_sentence_when_a_text_is_cut(text, want):
    chunks = bound_splitter()(text)
    assert [ywk_emoji_tags.emit_tags(chunk).text for chunk in chunks] == want


def test_the_chunk_options_are_still_the_upstreams():
    text = "はじめに。つぎです！さいご？おわり"
    both = [f"{LOST}。{WON}。{LOST}、{LOST}。{WON}", "短い。", text, "  \n", "3.5、1,000円です。" * 30]
    for options in (
        {}, {"chunk_min_chars": 1}, {"chunk_min_chars": 7}, {"chunking_enabled": False},
        {"first_sentence_chunk_min_chars": 1}, {"first_sentence_chunk_min_chars": 6}, {"seconds": 5.0},
    ):  # fmt: skip
        chunks = bound_splitter(**options)
        for one in both[:4]:  # with single marks and no emoji: the very same cuts
            assert chunks(one) == chunks(one, bind=False), (options, one)
    assert bound_splitter(chunk_min_chars=1)(text) == ["はじめに。", "つぎです！", "さいご？", "おわり"]
    assert bound_splitter(first_sentence_chunk_min_chars=1)(text) == ["はじめに。", "つぎです！さいご？おわり"]
    for chunk in bound_splitter(chunk_min_chars=1)(both[4]):  # the upstream cuts these numbers in two
        assert chunk in ("3.5、", "1,000円です。")
    from fastapi import HTTPException

    with pytest.raises(HTTPException, match="chunk_min_chars must be greater"):
        bound_splitter(chunk_min_chars=0)(text)


_SPOKEN = ["負けた", "明日は勝つ", "No.1", "3.5", "1,000", "え", "Hello", "ｗｗ", "笑", "ー", "㈱", LOST]
_POINTS = ["。", "！！", "！？", "。。。", "…", "、", ".", "」", "「", "）", " ", "　", "\n", "\r\n", "\n\n"]
#: Without ⏸️, which belongs to no sentence: at a cut the gap between two chunks is the pause.
_FEELINGS = [e for e in ywk_emoji_tags.EMOJI_TAGS if not ywk_emoji_tags.EMOJI_TAGS[e].pause]


def _in_force(text):
    """Every character that is no space, with the feeling or scope that colours it
    (the reset counts as none), and the sounds where they are heard.  Marks come
    without their colour: a "…" that opens a line has that of the line before,
    unless a cut lies between."""
    feelings = {f"[{', '.join(row.delivery)}]" for row in ywk_emoji_tags._ROWS if row.delivery}
    sounds = {f"[{row.event}]" for row in ywk_emoji_tags._ROWS if row.event}
    feeling = scope = ""
    out, at = [], 0
    while at < len(text):
        if text[at] in "[<":
            end = text.index("]" if text[at] == "[" else ">", at) + 1
            tag, at = text[at:end], end
            if tag.startswith("<"):
                scope = "" if tag.startswith("</") else tag
            elif tag in sounds and tag not in feelings:
                out.append(tag)
            else:
                feeling = "" if tag == ywk_emoji_tags.RESET_TAG else tag
            continue
        if not text[at].isspace():
            word = ywk_emoji_tags._is_word(text[at])
            out.append((text[at], feeling, scope) if word else text[at])
        at += 1
    return out


def test_cutting_a_text_changes_no_feeling(monkeypatch):
    """Tags of the chunks == tags of the uncut text, whatever the text."""
    monkeypatch.setattr(ywk_emoji_tags, "MAX_TAGS_PER_CHUNK", 10**6)  # counted per chunk
    rng = random.Random(8)
    cut = 0
    for round_ in range(4000):
        pools = [_SPOKEN, _SPOKEN, _POINTS, _POINTS, _FEELINGS]
        raw = "".join(rng.choice(rng.choice(pools)) for _ in range(rng.randrange(1, 60)))
        text = ywk_emoji_tags.neutralise_brackets(ywk_emoji.filter_text(raw).text)
        least = 80 if round_ % 2 else rng.choice([1, 5, 20])
        chunks = cpu.split_for_speech(
            text, min_chars=least, first_sentence_min_chars=rng.choice([None, 1, 10])
        )
        cut += len(chunks) > 1

        def dense(value):
            return "".join(value.split())

        assert dense("".join(chunks)) == dense(text), repr(text)
        if cpu.has_words(text):
            assert all(cpu.has_words(chunk) for chunk in chunks), repr(text)
        for chunk in chunks[1:-1]:
            assert len(dense(chunk)) >= least, repr(text)
        parts = [ywk_emoji_tags.emit_tags(chunk).text for chunk in chunks]
        whole = ywk_emoji_tags.emit_tags(text).text
        assert [x for part in parts for x in _in_force(part)] == _in_force(whole), repr(text)
    assert cut > 2000


def test_cutting_is_fast_enough():
    for text in ("あ、" * 2048, "あ。😭" * 1365, "、" * 4096, "。😭" * 2048, "1," * 2048, "\n" * 4096, "あ " * 2048):
        started = time.perf_counter()
        cpu.split_for_speech(text, min_chars=1, first_sentence_min_chars=1)
        cpu.split_in_two(text)
        assert time.perf_counter() - started < 2


# ---------------------------------------------------------------------- voices


def test_a_japanese_speaker_gets_an_ascii_name(world):
    voice = world.speaker()
    world.speak(voice=voice)
    name = world.requests()[0]["voice"]
    assert name.isascii() and "=" not in name and name != "none"
    files = [p.name for p in world.store.folder().iterdir()]
    assert len(files) == 1 and files[0].isascii() and files[0].endswith(".voice.gguf")
    # Relative, so that no user name has to survive the command line.
    assert f"{name}={files[0]}" in world.workers()[-1]["worker"]


def test_a_voice_is_made_once_and_adding_one_restarts_the_child(world):
    first = world.speaker("甲", name="a.wav")
    world.speak(voice=first)
    world.speak(voice=first)
    assert (len(world.made()), len(world.workers())) == (1, 1)
    second = world.speaker("乙", name="b.wav", level=0.2)
    world.speak(voice=second)
    assert (len(world.made()), len(world.workers())) == (2, 2)
    world.speak(voice=first)
    assert len(world.workers()) == 2, "the new child knows both"


def added(world):
    return [entry["path"] for entry in world.entries() if entry.get("type") == "add_voice"]


def test_a_worker_that_takes_voices_is_not_restarted(world, monkeypatch):
    monkeypatch.setenv("FAKE_ADD_VOICE", "1")
    world.client.start()
    first = world.speaker("甲", name="a.wav")
    world.speak(voice=first)
    second, third = world.speaker("乙", name="b.wav", level=0.2), world.speaker("丙", name="c.wav", level=0.3)
    world.backend.sync_voices()
    for voice in (second, third, first):
        world.speak(voice=voice)
    assert len(world.workers()) == 1 and len(added(world)) == 3
    assert all(path.isascii() and os.sep not in path for path in added(world))
    # It cannot forget a voice: a speaker that is gone still takes a new child.
    world.voices.remove(second)
    world.backend.sync_voices()
    assert len(world.workers()) == 2 and world.workers()[-1]["worker"].count("--add-voice") == 2
    # A child started later knows the voices that were added to the one before.
    world.client._child.kill()
    world.speak(voice=third)
    assert len(added(world)) == 3


def test_a_worker_that_does_not_take_voices_is_asked_once(world):
    world.client.start()
    for index in range(3):
        world.speak(voice=world.speaker(f"声{index}", name=f"{index}.wav", level=0.1 + index / 20))
    assert len(added(world)) == 1
    assert len(world.workers()) == 4


def test_a_damaged_file_given_to_a_running_worker_is_made_again(world, monkeypatch):
    monkeypatch.setenv("FAKE_ADD_VOICE", "1")
    world.client.start()
    voice = world.speaker()
    _, filename = world.store.ensure(voice)
    (world.store.folder() / filename).write_bytes(b"junk")
    assert world.speak(voice=voice).audio.shape[1] > 0
    assert len(world.made()) == 2


def test_a_finished_voice_does_not_wait_for_one_in_the_making(world):
    voice = world.speaker()
    world.store.ensure(voice)
    with world.store._lock:  # what the background maker holds, a second or two per speaker
        done = []
        thread = threading.Thread(target=lambda: done.append(world.store.ensure(voice)), daemon=True)
        thread.start()
        thread.join(5)
        assert done


def test_a_replaced_recording_is_another_voice(world):
    voice = world.speaker()
    world.speak(voice=voice)
    world.recording(level=0.3)
    world.speak(voice=voice)
    names = [r["voice"] for r in world.requests()]
    assert names[0] != names[1]
    assert len(list(world.store.folder().glob("*.voice.gguf"))) == 1


def test_a_recording_that_is_not_wav_and_too_long_is_converted(world, tmp_path):
    source, target = tmp_path / "長い.flac", tmp_path / "out.wav"
    sf.write(str(source), np.zeros((8000 * 130, 2)), 8000)
    assert cpu._write_plain_wav(source, target, 120.0) == 120.0
    with wave.open(str(target)) as out:
        assert (out.getnchannels(), out.getsampwidth(), out.getnframes()) == (2, 3, 8000 * 120)


def test_a_bad_recording_hurts_only_its_speaker(world):
    bad = spec("壊", ref_wav=str(world.root / "bad.wav"))
    Path(bad.ref_wav).write_bytes(b"RIFF\0\0\0\0WAVE")
    for _ in range(2):
        with pytest.raises(ValueError, match="cannot be used") as caught:
            world.speak(voice=bad)
        assert str(world.root) not in str(caught.value)
    with pytest.raises(ValueError, match="cannot be read"):
        world.speak(voice=spec("無", ref_wav=str(world.root / "none.wav")))
    with pytest.raises(ValueError, match="not supported by the running model"):
        world.speak(voice=spec("潜在だけ"))
    assert world.speak(voice=world.speaker()).audio.shape[1] > 0
    assert [p.name for p in world.store.folder().iterdir() if p.name.startswith("tmp-")] == []


def pieces_made(world, monkeypatch, *seconds):
    """How long the recordings are that ``irodori-cpu voice`` gets."""
    paths = [str(world.recording(f"{i}.wav", seconds=s)) for i, s in enumerate(seconds)]
    world.store.hooks = dataclasses.replace(world.store.hooks, sources=lambda v: (paths, None))
    lengths = []
    write = cpu._write_plain_wav

    def spy(source, target, room):
        lengths.append(write(source, target, room))
        return lengths[-1]

    monkeypatch.setattr(cpu, "_write_plain_wav", spy)
    world.store.ensure(spec("複数"))
    return lengths


@pytest.mark.parametrize(
    ("seconds", "count"), [((130.0,), 1), ((50.013, 90.007), 2), ((119.5, 30.0), 1), ((0.5, 0.5), 2), ((37.01,) * 5, 4)]
)
def test_several_recordings_fit_together_when_counted_in_frames(world, monkeypatch, seconds, count):
    lengths = pieces_made(world, monkeypatch, *seconds)
    assert len(lengths) == count
    assert sum(-(-round(length * 48000) // 1920) for length in lengths) <= 3000  # encoder.cpp
    assert sum(lengths) > min(sum(seconds), 120.0) - 1.5


def test_a_full_disk_is_not_the_recordings_fault(world, monkeypatch):
    voice = world.speaker()
    write = sf.write

    def full(file, *args, **kwargs):
        raise sf.LibsndfileError(2, prefix=f"Error opening {file!r}: ")

    monkeypatch.setattr(sf, "write", full)
    with pytest.raises(RuntimeError, match="could not be copied") as caught:
        world.speak(voice=voice)
    assert str(world.root) not in str(caught.value)
    monkeypatch.setattr(sf, "write", write)
    assert world.speak(voice=voice).audio.shape[1] > 0


@pytest.mark.skipif(os.name != "nt", reason="share modes are Windows'")
def test_a_locked_recording_is_not_a_bad_recording(world, tmp_path):
    import ctypes  # noqa: PLC0415
    from ctypes import wintypes  # noqa: PLC0415

    kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel32.CreateFileW.restype = wintypes.HANDLE
    path = world.recording()
    handle = kernel32.CreateFileW(str(path), 0x80000000, 0, None, 3, 0, None)  # shared with nobody
    try:
        with pytest.raises(RuntimeError, match="just now: ref.wav") as caught:
            cpu._write_plain_wav(path, tmp_path / "out.wav", 120.0)
        assert str(world.root) not in str(caught.value)
    finally:
        kernel32.CloseHandle(wintypes.HANDLE(handle))
    assert cpu._write_plain_wav(path, tmp_path / "out.wav", 120.0) == 1.0


@pytest.mark.parametrize(
    ("says", "fault", "tries"),
    [
        ("the reference is shorter than one frame of the codec", ValueError, 1),
        ("cannot resample 7 to 48000 Hz: their ratio", ValueError, 1),
        ("cannot write made.voice.gguf", RuntimeError, 2),
        ("bad allocation", RuntimeError, 2),
    ],
)
def test_only_verdicts_about_the_recording_are_remembered(world, monkeypatch, says, fault, tries):
    voice = world.speaker()
    monkeypatch.setenv("FAKE_VOICE_SAYS", says)
    for _ in range(2):
        with pytest.raises(fault, match=says):
            world.store.ensure(voice)
    assert len(world.made()) == tries
    monkeypatch.delenv("FAKE_VOICE_SAYS")
    if fault is RuntimeError:
        world.store.ensure(voice)


def busy_replace(monkeypatch, times):
    replace, left = os.replace, [times]

    def busy(source, target):
        if left[0] > 0:
            left[0] -= 1
            raise PermissionError(13, "Access is denied", str(source), 5, str(target))
        replace(source, target)

    monkeypatch.setattr(cpu.os, "replace", busy)
    monkeypatch.setattr(cpu.time, "sleep", lambda seconds: None)


def test_a_new_voice_file_held_by_a_scanner_is_waited_for(world, monkeypatch):
    busy_replace(monkeypatch, 3)
    world.store.ensure(world.speaker())
    assert len(world.made()) == 1


def test_one_failure_does_not_end_the_round_and_the_round_is_repeated(world, monkeypatch):
    voices = [world.speaker(f"声{i}", name=f"{i}.wav", level=0.1 + i / 20) for i in range(2)]
    world.client.start()
    busy_replace(monkeypatch, 6)  # the first voice, for good
    assert world.backend.sync_voices() is False
    assert [world.store.ready(v) is not None for v in voices] == [False, True]
    assert len(world.workers()[-1]["worker"]) == 6, "the other voice reached the child"
    assert world.backend.sync_voices() is True
    assert world.store.ready(voices[0]) is not None


def test_the_error_of_a_busy_file_has_no_path(world, monkeypatch):
    busy_replace(monkeypatch, 99)
    with pytest.raises(RuntimeError, match=r"could not be written: \[WinError 5\] Access is denied$"):
        world.store.ensure(world.speaker())


def test_the_keeper_repeats_a_failed_round_and_rests_after_a_good_one(world, monkeypatch):
    monkeypatch.setattr(cpu, "VOICE_POLL_S", 0.01)
    monkeypatch.setattr(cpu, "VOICE_RETRY_S", (0.02, 0.05))
    outcomes = [False, OSError("disk"), True]
    rounds = []

    def sync():
        rounds.append(1)
        outcome = outcomes.pop(0)
        if isinstance(outcome, Exception):
            raise outcome
        return outcome

    monkeypatch.setattr(world.backend, "sync_voices", sync)
    world.backend._start_keeper()
    deadline = time.monotonic() + 10
    while outcomes and time.monotonic() < deadline:
        time.sleep(0.01)
    time.sleep(0.3)
    assert len(rounds) == 3
    assert world.backend._keeper.is_alive()


def test_leftovers_of_an_interrupted_making_are_removed_at_load(world):
    left = world.store.folder() / "tmp-0123456789ab"
    left.mkdir(parents=True)
    (left / "ref0.wav").write_bytes(b"somebody's voice")
    voice = world.speaker()
    _, filename = world.store.ensure(voice)
    world.backend._load(None)
    assert not left.exists()
    assert (world.store.folder() / filename).is_file()


def test_work_in_progress_is_not_a_leftover(world):
    left = world.store.folder() / "tmp-0123456789ab"
    left.mkdir(parents=True)
    with world.store._lock:
        world.store.clear_leftovers()
    assert left.exists()


SAC = OSError(22, "アプリケーション制御ポリシーによってこのファイルがブロックされました。", None, 4551)


@pytest.mark.skipif(os.name != "nt", reason="Windows error numbers")
def test_a_blocked_program_keeps_its_windows_error(world, monkeypatch):
    voice = world.speaker()

    def blocked(command, **kwargs):
        raise SAC

    monkeypatch.setattr(cpu, "_start_child", blocked)
    for attempt in (world.client.start, lambda: world.store.ensure(voice), world.speak):
        with pytest.raises(RuntimeError, match=r"could not be started: \[WinError 4551\] アプリ"):
            attempt()
    assert cpu._os_reason(OSError(13, "No", r"C:\Users\a b\x.exe", 5)) == "[WinError 5] No"
    assert cpu._os_reason(OSError("just words")) == "just words"


def test_a_damaged_voice_file_is_made_again(world):
    good, hurt = world.speaker("良", name="a.wav"), world.speaker("傷", name="b.wav", level=0.2)
    world.speak(voice=good)
    world.speak(voice=hurt)
    (world.store.folder() / world.store.ready(hurt)[1]).write_bytes(b"junk")
    world.client._child.kill()
    assert world.speak(voice=good).audio.shape[1] > 0
    assert world.speak(voice=hurt).audio.shape[1] > 0
    assert len(world.made()) == 3


def test_a_voice_file_the_child_never_accepts_is_reported(world, monkeypatch):
    voice = world.speaker()
    monkeypatch.setattr(
        world.store, "_make", lambda recordings, target, threads: target.parent.mkdir(exist_ok=True) or target.write_bytes(b"junk")
    )
    for _ in range(2):
        with pytest.raises(ValueError, match="could not be read|cannot be read by irodori-cpu"):
            world.speak(voice=voice)
    assert world.speak().audio.shape[1] > 0
    # Not for good: what kept the child from reading it may have passed.
    monkeypatch.undo()
    rest = time.monotonic() + cpu.SPOILED_REST_S
    monkeypatch.setattr(cpu.time, "monotonic", lambda: rest)
    assert world.store.ensure(voice)


def test_sync_makes_the_missing_drops_the_gone_and_restarts_once(world):
    voices = [world.speaker(f"声{i}", name=f"{i}.wav", level=0.1 + i / 20) for i in range(3)]
    broken = spec("壊", ref_wav=str(world.root / "none.wav"))
    world.voices.append(broken)
    world.client.start()
    world.backend.sync_voices()
    assert len(world.made()) == 3 and len(world.workers()) == 2
    world.backend.sync_voices()
    assert len(world.workers()) == 2, "nothing changed"
    world.voices.remove(voices[0])
    world.backend.sync_voices()
    assert len(list(world.store.folder().glob("*.voice.gguf"))) == 2
    assert len(world.workers()) == 3
    # An unreadable voices.json does not mean that everybody is gone.
    world.store.hooks = dataclasses.replace(world.store.hooks, all=lambda: None)
    world.backend.sync_voices()
    assert len(list(world.store.folder().glob("*.voice.gguf"))) == 2


def test_the_command_line_has_a_limit(world, monkeypatch):
    voices = [world.speaker(f"声{i}", name=f"{i}.wav", level=0.1 + i / 20) for i in range(3)]
    for voice in voices:
        world.store.ensure(voice)
    monkeypatch.setattr(cpu, "_COMMAND_LINE_ROOM", len(subprocess.list2cmdline(cpu.worker_command(world.config, {}))) + 120)
    for voice in voices:
        world.speak(voice=voice)
    assert all(entry["worker"].count("--add-voice") == 1 for entry in world.workers())


# --------------------------------------------------- fixed caption voices (§10)

RATE = cpu.SAMPLE_RATE
CAPTION = "年配の男性。"


def noise(below=None, seconds=2.0):
    samples = np.random.default_rng(3).normal(0, 3000, int(RATE * seconds))
    if below is not None:
        spectrum = np.fft.rfft(samples)
        spectrum[np.fft.rfftfreq(len(samples), 1 / RATE) >= below] = 0
        samples = np.fft.irfft(spectrum, len(samples))
    return samples.clip(-32768, 32767).astype("<i2").tobytes()


@pytest.mark.parametrize(("below", "wide", "top"), [(None, True, 24), (15900, True, 16), (11900, False, 12), (7900, False, 8)])
def test_the_band_of_a_take(below, wide, top):
    measured = cpu.measure_band(noise(below), RATE)
    assert cpu.wide_enough(measured) is wide
    assert measured["top_khz"] == top
    assert (measured["mid_db"] > -35) is (below != 7900)


def test_silence_is_not_wide_and_the_limit_is():
    assert not cpu.wide_enough(cpu.measure_band(bytes(9600), RATE))
    assert not cpu.wide_enough(cpu.measure_band(b"", RATE))
    assert cpu.wide_enough({"high_db": -35.0}) and not cpu.wide_enough({"high_db": -35.1})


def test_the_candidate_seeds():
    assert cpu.candidate_seeds(14) == [14 + k * 7919 for k in range(8)]
    top = cpu.candidate_seeds(2**53 - 1)
    assert top[:2] == [2**53 - 1, 7918] and all(0 <= seed < 2**53 for seed in top)


@pytest.mark.parametrize(("raw", "want"), [("1", True), (" TRUE ", True), ("0", False), ("", False), ("yes", False), (None, False)])
def test_the_switch_is_off_unless_it_says_on(tmp_path, raw, want):
    file = tmp_path / "x"
    file.touch()
    env = {cpu.EXE_ENV: str(file), cpu.MODEL_ENV: str(file)}
    assert cpu.read_config(env if raw is None else {**env, cpu.FIX_ENV: raw}).fix_caption_voice is want


def test_the_sound_key_names_what_changes_the_sound(world):
    def key(**changes):
        described = cpu.Backend(dataclasses.replace(world.config, model=ours, **changes)).describe()
        return described["sound_key"], described["render"]["caption_voice"]

    ours = Path("Irodori-TTS-1.3B-PDD-4step-v5-Q8_0.gguf")
    assert key() == key(threads=1) == ("v5-pdd4-q8_0/w768-48k/int8", "per_request")
    assert key(fix_caption_voice=True) == ("v5-pdd4-q8_0/w768-48k/int8/capfix2", "fixed")
    assert key(decoder="original")[0] == "v5-pdd4-q8_0/original/int8"
    assert cpu.model_label("Irodori-TTS-2B-PDD-4step-v5-Q8_0.gguf")[0] == "irodori-tts-2b-pdd-4step-v5-q8_0"
    assert cpu.model_label("私の 声.gguf")[0].isascii()


@pytest.fixture()
def fixing(tmp_path, monkeypatch):
    """The feature on, our own build of the child, and seed 14's third candidate wide."""
    monkeypatch.setenv("FAKE_ADD_VOICE", "1")
    monkeypatch.setenv("FAKE_WIDE", str(14 + 2 * 7919))
    made = World(tmp_path, monkeypatch, fix_caption_voice=True)
    yield made
    made.backend.shutdown()


def takes(world):
    """The candidates that were asked for."""
    return [r for r in world.requests() if r["text"] == cpu.FIX_TEXT]


def spoken(world):
    return [r for r in world.requests() if r["text"] != cpu.FIX_TEXT]


def notes(world):
    return [json.loads(p.read_text(encoding="utf-8")) for p in (world.store.folder() / "fixed").glob("*.json")]


def test_off_asks_the_child_what_it_always_asked(world, monkeypatch):
    monkeypatch.setenv("FAKE_WIDE", "14")
    world.speak(seed=14, voice_caption=CAPTION, instructions="小声で")
    sent = world.requests()
    assert len(sent) == 1 and world.made() == [] and not (world.store.folder() / "fixed").exists()
    assert (sent[0]["voice"], sent[0]["voice_caption"], sent[0]["instructions"]) == ("none", CAPTION, "小声で")


def test_the_widest_take_becomes_the_voice(fixing):
    result = fixing.speak(seed=14, voice_caption=CAPTION, instructions="小声で")
    asked = takes(fixing)
    assert [r["seed"] for r in asked] == cpu.candidate_seeds(14), "all of them, not only up to the first that passes"
    for request in asked:
        assert set(request) == {"type", "id", "text", "voice", "seed", "voice_caption"}
        assert (request["voice"], request["voice_caption"]) == ("none", CAPTION)
    assert len(fixing.made()) == 1
    (last,) = spoken(fixing)
    assert last["voice"].startswith("cap") and last["voice"].isascii()
    assert (last["seed"], last["instructions"]) == (14, "小声で") and "voice_caption" not in last
    assert (result.used_seed, result.messages) == (14, [])
    (note,) = notes(fixing)
    assert (note["fixed"], note["chosen"], note["caption"], note["seed"], note["recipe"]) == (True, 2, CAPTION, 14, "capfix2")
    assert [one["high_db"] >= -35 for one in note["candidates"]] == [False, False, True] + [False] * 5
    assert sorted(p.suffix for p in (fixing.store.folder() / "fixed").iterdir()) == [".gguf", ".json"], "nothing left over"


def test_a_take_that_only_just_passes_loses_to_a_wider_one(fixing, monkeypatch):
    # The first candidate passes, the fourth is wider: a voice made from a take that
    # only just passes is cut again in other texts (measured 2026-12-30: 36 -> 65 of 84).
    monkeypatch.setenv("FAKE_FAIR", "14")
    monkeypatch.setenv("FAKE_WIDE", str(14 + 3 * 7919))
    fixing.speak(seed=14, voice_caption=CAPTION)
    (note,) = notes(fixing)
    highs = [one["high_db"] for one in note["candidates"]]
    assert cpu.wide_enough(note["candidates"][0]) and highs[3] > highs[0]
    assert (note["chosen"], len(highs), len(fixing.made())) == (3, 8, 1)


def test_a_known_voice_costs_nothing_also_after_a_restart(fixing):
    fixing.speak(seed=14, voice_caption=CAPTION)
    fixing.speak("つぎ。", seed=14, voice_caption=CAPTION, instructions="元気に")
    assert (len(takes(fixing)), len(fixing.made()), len(fixing.workers())) == (8, 1, 1)
    fixing.backend.shutdown()
    again = cpu.Backend(fixing.config)
    again.connect(fixing.store.hooks)
    runtime = again._load(None)
    try:
        runtime.synthesize(cpu.SamplingRequest(text="また。", voice=NO_REF, seed=14, voice_caption=CAPTION))
    finally:
        again.shutdown()
    assert (len(takes(fixing)), len(fixing.made())) == (8, 1)
    assert len({r["voice"] for r in spoken(fixing)}) == 1


def test_no_wide_take_means_as_before_and_is_not_tried_again(fixing):
    for _ in range(2):
        fixing.speak(seed=3, voice_caption=CAPTION, instructions="淡々と")
    assert [r["seed"] for r in takes(fixing)] == cpu.candidate_seeds(3)
    assert fixing.made() == []
    for request in spoken(fixing):
        assert (request["voice"], request["voice_caption"], request["instructions"]) == ("none", CAPTION, "淡々と")
    assert [(note["fixed"], note["chosen"], len(note["candidates"])) for note in notes(fixing)] == [(False, None, 8)]
    fresh = cpu.FixedVoices(fixing.store)  # what a restart leaves: the note
    assert fresh.ensure(CAPTION, 3, lambda *_: pytest.fail("searched again")) is None


def test_the_key(fixing):
    key = fixing.backend.fixed.key
    assert len({key(CAPTION, 1), key(CAPTION, 2), key("", 1), key(CAPTION + "1", 1)}) == 4
    original = cpu.VoiceStore(dataclasses.replace(fixing.config, decoder="original"), fixing.store.hooks)
    assert cpu.FixedVoices(original).key(CAPTION, 1) != key(CAPTION, 1)


def test_requests_that_are_left_alone(fixing):
    fixing.speak(voice_caption=CAPTION)  # no seed
    fixing.speak(voice=fixing.speaker(), seed=14, voice_caption=CAPTION)  # a recording
    with pytest.raises(ValueError, match="not supported by the running model"):
        fixing.speak(voice=spec("潜在だけ"), seed=14)
    fixing.speak("\U0001F62D", seed=14)  # nothing to say
    assert takes(fixing) == [] and notes(fixing) == []
    assert spoken(fixing)[0]["voice_caption"] == CAPTION


def test_an_empty_description_and_a_single_caption_are_fixed_too(fixing):
    fixing.speak(seed=14, instructions="小声で")
    assert not any("voice_caption" in r for r in fixing.requests())
    fixing.speak(seed=14, caption=CAPTION)  # goes to both places, as without the feature
    assert [r["voice_caption"] for r in takes(fixing)[8:]] == [CAPTION] * 8
    assert not any("instructions" in r for r in takes(fixing))
    assert spoken(fixing)[-1]["instructions"] == CAPTION and spoken(fixing)[-1]["voice"] != "none"


def test_all_the_chunks_share_one_decision(fixing):
    request = cpu.SamplingRequest(text="", voice=NO_REF, seed=14, voice_caption=CAPTION)
    for text in ("一。", "二。", "三。"):
        fixing.runtime.synthesize(dataclasses.replace(request, text=text))
    assert [r["text"] for r in fixing.requests()] == [cpu.FIX_TEXT] * 8 + ["一。", "二。", "三。"]
    assert request.fixed["voice"].voice[0] == spoken(fixing)[0]["voice"]


def test_two_requests_at_once_search_once(fixing):
    threads = [
        threading.Thread(target=fixing.speak, kwargs=dict(seed=14, voice_caption=CAPTION), daemon=True) for _ in range(3)
    ]
    for thread in threads:
        thread.start()
    for thread in threads:
        thread.join(60)
    assert (len(takes(fixing)), len(fixing.made()), len(spoken(fixing))) == (8, 1, 3)
    assert "none" not in {r["voice"] for r in spoken(fixing)}


def test_a_failure_costs_the_improvement_and_not_the_request(fixing, monkeypatch, caplog):
    monkeypatch.setenv("FAKE_VOICE_SAYS", "bad allocation")
    for _ in range(3):
        assert fixing.speak(seed=14, voice_caption=CAPTION).audio.any()
    assert {(r["voice"], r["voice_caption"]) for r in spoken(fixing)} == {("none", CAPTION)}
    assert len(fixing.made()) == 2, "tried again once, then only after a rest"
    lines = [r.getMessage() for r in caplog.records if "could not be fixed" in r.getMessage()]
    assert len(lines) == 2 and all("\n" not in x and str(fixing.root) not in x and CAPTION not in x for x in lines)
    assert notes(fixing) == [], "no verdict about the voice"
    monkeypatch.delenv("FAKE_VOICE_SAYS")
    rest = time.monotonic() + cpu.SPOILED_REST_S + 1
    monkeypatch.setattr(cpu.time, "monotonic", lambda: rest)
    fixing.speak(seed=14, voice_caption=CAPTION)
    assert spoken(fixing)[-1]["voice"] != "none"


def test_a_note_that_cannot_be_written_does_not_matter(fixing, monkeypatch):
    replace = os.replace

    def refuse(source, target):
        if str(target).endswith(".json"):
            raise PermissionError(13, "Access is denied", str(source), 5, str(target))
        replace(source, target)

    monkeypatch.setattr(cpu.os, "replace", refuse)
    monkeypatch.setattr(cpu.time, "sleep", lambda seconds: None)
    for seed in (14, 14, 3, 3):
        fixing.speak(seed=seed, voice_caption=CAPTION)
    assert len(takes(fixing)) == 8 + 8
    assert [r["voice"] == "none" for r in spoken(fixing)] == [False, False, True, True]


def test_a_damaged_fixed_voice_is_made_again(fixing):
    fixing.speak(seed=14, voice_caption=CAPTION)
    (file,) = (fixing.store.folder() / "fixed").glob("*.gguf")
    file.write_bytes(b"junk")
    fixing.client._child.kill()
    fixing.speak(seed=14, voice_caption=CAPTION)
    assert len(fixing.made()) == 2 and spoken(fixing)[-1]["voice"] != "none"


def test_a_fixed_voice_the_child_never_accepts_is_given_up_for_now(fixing, monkeypatch):
    def junk(recordings, target, threads):
        target.write_bytes(b"junk")

    monkeypatch.setattr(fixing.store, "_make", junk)
    for _ in range(2):
        assert fixing.speak(seed=14, voice_caption=CAPTION).audio.any()
    assert [r["voice"] for r in spoken(fixing)] == ["none", "none"]
    assert len(takes(fixing)) == 16


def test_the_other_voices_and_the_fixed_ones_keep_out_of_each_others_way(fixing):
    fixing.speak(seed=14, voice_caption=CAPTION)
    voice = fixing.speaker()
    fixing.backend.sync_voices()
    assert len(fixing.workers()) == 1, "a new speaker takes no new child"
    left = fixing.store.folder() / "fixed" / "tmp-0123456789ab"
    left.mkdir()
    fixing.store.clear_leftovers()
    assert not left.exists()
    fixing.voices.remove(voice)
    fixing.backend.sync_voices()
    fixing.speak(seed=14, voice_caption=CAPTION)
    assert len(takes(fixing)) == 8, "no sweep takes it"


def test_a_description_over_the_limit_is_shortened_and_said_every_time(fixing):
    results = [fixing.speak(seed=14, voice_caption="声" * 2048) for _ in range(2)]
    assert [len(result.messages) for result in results] == [1, 1]
    assert spoken(fixing)[-1]["voice"] != "none"


FIXED_WHOLE = r'''
import json, os, sys, time
import ywk_server as ywk
from fastapi.testclient import TestClient

out = {}
def speech(**body):
    r = c.post("/v1/audio/speech", json={"model": "irodori-tts", "input": "こんにちは。", **body})
    return {"status": r.status_code, "fixed": r.headers.get("x-ywk-voice-fixed"), "ignored": r.headers.get("x-ywk-ignored"),
            "seed": r.headers.get("x-irodori-seed"), "text": r.text if "event-stream" in r.headers["content-type"] else None}
with TestClient(ywk.app, raise_server_exceptions=False) as c:
    while not c.get("/ywk/status").json()["runtime"]["loaded"]:
        time.sleep(0.05)
    out["status"], out["params"] = c.get("/ywk/status").json()["model"], c.get("/params").json()["model"]
    long = "あいうえおかきくけこ。" * 20
    hit = {"seed": 14, "voice_caption": "声", "instructions": "話"}
    out["sse"] = speech(input=long, stream_format="sse", irodori=hit)
    out["first"] = speech(irodori={**hit, "num_steps": 40, "caption": "x"})
    out["default"] = speech(voice="デフォルト", irodori=hit)
    out["long"] = speech(input=long, irodori=hit)
    out["no_seed"] = speech(irodori={"voice_caption": "声"})
    out["hopeless"] = speech(irodori={"seed": 3, "voice_caption": "声"})
    out["hopeless_sse"] = speech(stream_format="sse", irodori={"seed": 3, "voice_caption": "声"})
    out["emoji"] = speech(input="\U0001F62D", irodori=hit)
    out["broken_sse"] = speech(input="ZEROです", stream_format="sse", irodori=hit)
    out["synthesis"] = c.get("/ywk/status").json()["synthesis"]
sys.stdout.reconfigure(encoding="utf-8")
print("RESULT" + json.dumps(out, ensure_ascii=False))
'''


@pytest.mark.parametrize("on", [True, False])
def test_whole_fixed_caption_voices(tmp_path, on):
    env = whole_env(
        tmp_path, FAKE_ADD_VOICE="1", FAKE_WIDE=str(14 + 7919), **({cpu.FIX_ENV: "1"} if on else {})
    )
    done = subprocess.run(
        [sys.executable, "-B", "-c", FIXED_WHOLE], cwd=str(ROOT), env=env, capture_output=True, encoding="utf-8", timeout=120,
    )  # fmt: skip
    lines = [line for line in done.stdout.splitlines() if line.startswith("RESULT")]
    assert lines, done.stderr[-4000:]
    out = json.loads(lines[0][6:])
    log = [json.loads(x) for x in (tmp_path / "log.jsonl").read_text(encoding="utf-8").splitlines()]
    searched = [e["seed"] for e in log if e.get("text") == cpu.FIX_TEXT]

    assert out["status"] == out["params"]
    assert out["status"]["sound_key"] == "model/w768-48k/int8" + ("/capfix2" if on else "")
    assert out["status"]["render"] == {
        "decoder": "w768-48k", "precision": "int8", "weights": "model", "caption_voice": "fixed" if on else "per_request",
    }  # fmt: skip
    mark = "1" if on else None
    assert all(out[name]["status"] == 200 for name in out if name not in ("status", "params", "synthesis"))
    assert {name: out[name]["fixed"] for name in ("sse", "first", "default", "long")} == dict.fromkeys(
        ("sse", "first", "default", "long"), mark
    )
    assert [out[name]["fixed"] for name in ("no_seed", "hopeless", "hopeless_sse", "emoji")] == [None] * 4
    assert (out["first"]["ignored"], out["first"]["seed"]) == ("caption,num_steps", "14")
    assert out["default"]["ignored"] is None
    assert searched == ([*cpu.candidate_seeds(14), *cpu.candidate_seeds(3)] if on else [])
    assert out["sse"]["text"].count("event: audio_chunk") == 3 and "event: done" in out["sse"]["text"]
    # A failure in the first piece is still a frame of the stream, counted once.
    assert "sent no audio" in out["broken_sse"]["text"] and out["synthesis"]["consecutive_failures"] == 1


# --------------------------------------------------------- stand-ins and audio


def test_the_request_copy_matches_the_upstream():
    from irodori_tts.inference_runtime import RuntimeKey, SamplingRequest, SamplingResult

    def shape(cls):
        return [(f.name, f.default) for f in dataclasses.fields(cls)]

    theirs = shape(SamplingRequest)
    assert shape(cpu.SamplingRequest)[: len(theirs)] == theirs
    assert [n for n, _ in shape(cpu.SamplingResult)] == [n for n, _ in shape(SamplingResult)]
    assert {n for n, _ in shape(cpu.RuntimeKey)} == {n for n, _ in shape(RuntimeKey)}


def test_a_stand_in_is_loud():
    torch = cpu._StandIn("torch")
    with pytest.raises(cpu.StandInUsed):
        torch.cuda  # noqa: B018
    with pytest.raises(cpu.StandInUsed):
        getattr(torch, "cuda", None)
    assert getattr(torch, "__file__", None) is None


def test_the_wav_is_pcm16_mono_48k():
    audio = np.array([[0, 1, -1, 32767, -32768]], dtype="<i2")
    data = cpu.encode_wav(audio, 48000, "wav")
    with wave.open(io.BytesIO(data)) as wav:
        assert (wav.getnchannels(), wav.getsampwidth(), wav.getframerate()) == (1, 2, 48000)
        assert wav.readframes(9) == audio.tobytes()
    assert len(data) == 44 + 10


# ------------------------------------------------------ the whole, without torch

WHOLE = r'''
import importlib.abc, json, os, sys, threading, time

class Block(importlib.abc.MetaPathFinder):
    def find_spec(self, name, path=None, target=None):
        if name.split(".")[0] in ("torch", "torchaudio", "transformers", "safetensors"):
            raise ImportError("blocked: " + name)
sys.meta_path.insert(0, Block())

import ywk_server as ywk
from fastapi.testclient import TestClient

out = {"drift": ywk.OPENAPI_DRIFT, "banner": ywk.banner()}
def speech(**body):
    r = c.post("/v1/audio/speech", json={"model": "irodori-tts", "input": "こんにちは。", **body})
    return {"status": r.status_code, "headers": dict(r.headers), "size": len(r.content), "head": r.content[:4].decode("latin1"),
            "text": r.text if r.status_code != 200 or "event-stream" in r.headers["content-type"] else None}
with TestClient(ywk.app, raise_server_exceptions=False) as c:
    for _ in range(200):
        status = c.get("/ywk/status").json()
        if status["runtime"]["loaded"] or status["runtime"]["error"]:
            break
        time.sleep(0.05)
    out["status"] = status
    out["params"] = c.get("/params").json()
    out["health"] = c.get("/health").status_code
    out["plain"] = speech(irodori={"seed": 2**63 - 1, "num_steps": 40})
    out["ref"] = speech(voice="ずんだもん", irodori={"caption": "x", "voice_caption": "声", "instructions": "話"})
    out["latent_only"] = speech(voice="他人")
    out["emoji_only"] = speech(input="\U0001F62D")
    out["emoji_mixed"] = speech(input="やった\U0001F606\U0001F389です\U0001F4E2")
    out["brackets"] = speech(input="[お知らせ]です<whisper>")
    long = "あいうえおかきくけこ。" * 8  # 88 characters: cut right in front of the emoji
    out["long"] = speech(input=long + "\U0001F62D" + long)
    out["sse"] = speech(input=long + "\U0001F62D" + long, stream_format="sse")
    out["marks"] = speech(input=long[:-1] + "！！\U0001F62D" + "かきくけこ" * 18 + "。\n\U0001F60Aさしすせそ")
    out["crash"] = [speech(input="CRASHです")["status"] for _ in range(3)]
    out["after"] = c.get("/ywk/status").json()
    out["recovered"] = speech()["status"]
    out["zero"] = speech(input="ZEROです")
    out["zero_after"] = c.get("/ywk/status").json()
    out["zero_once"] = speech(input="ZERO1です")
    out["zero_sse"] = speech(input="ZEROです", stream_format="sse")
    out["zero_sse_after"] = c.get("/ywk/status").json()
    out["recovered_again"] = speech()["status"]
    out["warmup"] = c.post("/ywk/warmup", json={}).json()
    time.sleep(1)
    out["precompute"] = c.post("/ywk/voices/precompute", json={"all": True}).status_code
    time.sleep(0.5)
    out["end"] = c.get("/ywk/status").json()
    child = ywk.CPU_BACKEND.client._child
    if os.name == "nt":
        import ywk_cpu_backend
        def blocked(command, **kwargs):
            raise OSError(22, "このファイルがブロックされました。", None, 4551)
        ywk_cpu_backend._start_child = blocked
        child.kill()
        out["blocked"] = speech()
        c.post("/ywk/warmup", json={})
        time.sleep(1)
        out["blocked_status"] = c.get("/ywk/status").json()
out["child_alive"] = child.alive
out["torch_is"] = type(sys.modules["torch"]).__name__
sys.stdout.reconfigure(encoding="utf-8")
print("RESULT" + json.dumps(out, ensure_ascii=False))
'''


def whole_env(tmp_path, **changes):
    env = {k: v for k, v in os.environ.items() if not k.startswith(("IRODORI_", "YWK_"))}
    model = tmp_path / "model.gguf"
    model.write_bytes(b"GGUF....")
    env.update(
        YWK_VARIANT="cpu-fast",
        YWK_CPU_FAST_EXE=str(FAKE),
        YWK_CPU_FAST_MODEL=str(model),
        YWK_DATA_DIR=str(tmp_path / "data"),
        FAKE_LOG=str(tmp_path / "log.jsonl"),
        PYTHONPATH=os.pathsep.join(map(str, (SERVER, UPSTREAM_SERVER, UPSTREAM_CORE))),
        PYTHONDONTWRITEBYTECODE="1",
        PYTHONUTF8="1",
    )
    env.update(changes)
    return env


@pytest.fixture(scope="module")
def whole(tmp_path_factory):
    tmp = tmp_path_factory.mktemp("whole")
    voices = tmp / "data" / "voices"
    (voices / "latents").mkdir(parents=True)
    sf.write(str(voices / "z.wav"), np.full(8000, 0.1), 8000)
    # What a Radeon PC has: the alias names the v4 latent, the sidecar the wav.
    stem = "ywk-" + hashlib.sha256("ずんだもん".encode()).hexdigest()[:12]
    (voices / "latents" / f"{stem}.pt").write_bytes(b"x")
    (voices / "latents" / f"{stem}.json").write_text(
        json.dumps({"sources": [{"path": "z.wav", "sha256": "0"}]}), encoding="utf-8"
    )
    (voices / "voices.json").write_text(
        json.dumps(
            {
                "デフォルト": {"no_ref": True},
                "ずんだもん": {"ref_latent": f"latents/{stem}.pt"},
                "他人": {"ref_latent": "latents/other.pt"},
            },
            ensure_ascii=False,
        ),
        encoding="utf-8",
    )
    done = subprocess.run(
        [sys.executable, "-B", "-c", WHOLE], cwd=str(ROOT), env=whole_env(tmp),
        capture_output=True, encoding="utf-8", timeout=120,
    )  # fmt: skip
    lines = [line for line in done.stdout.splitlines() if line.startswith("RESULT")]
    assert lines, done.stderr[-4000:]
    out = json.loads(lines[0][6:])
    out["stderr"] = done.stderr
    out["log"] = [json.loads(x) for x in (tmp / "log.jsonl").read_text(encoding="utf-8").splitlines()]
    return out


def asked(whole, needle):
    return [e for e in whole["log"] if e.get("type") == "synthesize" and needle in e["text"]]


def test_whole_status_and_params(whole):
    status = whole["status"]
    assert whole["torch_is"] == "_StandIn"
    assert whole["drift"] == []
    assert status["runtime"] == {"loaded": True, "loading": False, "error": None}
    assert (status["device"]["actual"], status["device"]["precision"]) == ("cpu", "int8")
    assert status["torch"] == {"version": None, "cuda": None, "hip": None}
    assert status["memory"]["device"] == "cpu"
    assert status["model"] == whole["params"]["model"]
    assert whole["params"]["checkpoint"]["hf"] == "dena-ai/Irodori-TTS-v5-Small-PDD-4step"
    assert len(whole["params"]["irodori"]) == 46
    assert whole["health"] == 200


def test_whole_prints_the_lines_the_launcher_reads(whole):
    assert whole["banner"].endswith("variant=cpu-fast device=cpu/cpu precision=int8")
    assert "ywk_server: device actual=cpu dtype=int8" in whole["stderr"]
    assert "ywk_server: runtime load failed" not in whole["stderr"]


def test_whole_wav(whole):
    plain = whole["plain"]
    assert (plain["status"], plain["head"]) == (200, "RIFF")
    assert plain["headers"]["x-irodori-seed"] == str(2**53 - 1)
    assert plain["headers"]["x-ywk-ignored"] == "num_steps"
    assert plain["size"] == 44 + int(0.6 * 48000) * 2


def test_whole_reference_voice_found_through_the_sidecar(whole):
    ref = whole["ref"]
    assert ref["status"] == 200, ref
    assert ref["headers"]["x-ywk-ignored"] == "caption,voice_caption"
    sent = [e for e in whole["log"] if e.get("instructions") == "話"]
    assert len(sent) == 1 and sent[0]["voice"] != "none" and "voice_caption" not in sent[0]


def test_whole_latent_without_a_recording_is_a_clear_400(whole):
    error = json.loads(whole["latent_only"]["text"])["error"]
    assert (whole["latent_only"]["status"], error["code"]) == (400, "ywk_unsupported_on_model")


def test_whole_text_path(whole):
    assert whole["emoji_only"]["headers"]["x-ywk-silent"] == "1"
    assert whole["emoji_only"]["headers"]["x-ywk-emoji-removed"] == "1"
    assert asked(whole, "お知らせ")[0]["text"] == "（お知らせ）です"
    first, second, *_ = asked(whole, "あいう")
    assert "[" in first["text"] and "[" not in second["text"], "the feeling stays with its own sentence"
    assert first["seed"] == second["seed"] == int(whole["long"]["headers"]["x-irodori-seed"])
    assert whole["long"]["size"] > 44 + 176 * 4800 * 2 - 100


def test_whole_an_emoji_after_two_marks_and_one_on_a_new_line(whole):
    assert whole["marks"]["status"] == 200
    sent = [e["text"] for e in whole["log"] if e.get("type") == "synthesize"]
    at = next(index for index, text in enumerate(sent) if "！！" in text)
    assert sent[at].endswith("。" + CRY + "あいうえおかきくけこ！！")
    assert sent[at + 1 : at + 3] == ["かきくけこ" * 18 + "。", WARM + "さしすせそ"]


def test_whole_counts_the_emoji_that_had_no_effect(whole):
    # One emoji becomes a tag, one is unknown to the model, one has no tag.
    assert whole["emoji_mixed"]["headers"]["x-ywk-emoji-removed"] == "2"
    assert "x-ywk-emoji-removed" not in whole["long"]["headers"]


@pytest.mark.skipif(os.name != "nt", reason="Windows error numbers")
def test_whole_a_program_blocked_later_is_named_where_the_launcher_looks(whole):
    error = json.loads(whole["blocked"]["text"])["error"]
    assert whole["blocked"]["status"] == 500 and "[WinError 4551] このファイル" in error["message"]
    status = whole["blocked_status"]
    assert status["warmup"]["state"] == "failed" and "[WinError 4551]" in status["warmup"]["error"]
    assert status["runtime"]["loaded"] is True


@pytest.mark.skipif(os.name != "nt", reason="Windows error numbers")
def test_whole_a_program_blocked_at_the_start_is_a_load_failure(tmp_path):
    code = """
import json, time, ywk_cpu_backend
import ywk_server as ywk
from fastapi.testclient import TestClient
def blocked(command, **kwargs):
    raise OSError(22, "このファイルがブロックされました。", None, 4551)
ywk_cpu_backend._start_child = blocked
with TestClient(ywk.app) as c:
    for _ in range(200):
        status = c.get("/ywk/status").json()
        if status["runtime"]["error"]:
            break
        time.sleep(0.05)
print("RESULT" + json.dumps(status))
"""
    done = subprocess.run(
        [sys.executable, "-B", "-c", code], cwd=str(ROOT), env=whole_env(tmp_path),
        capture_output=True, encoding="utf-8", timeout=60,
    )  # fmt: skip
    line = next(line for line in done.stdout.splitlines() if line.startswith("RESULT"))
    assert "[WinError 4551]" in json.loads(line[6:])["runtime"]["error"]
    assert "runtime load failed: RuntimeError: irodori-cpu could not be started: [WinError 4551]" in done.stderr
    assert str(tmp_path) not in line


def test_whole_stream_shows_text_and_not_tags(whole):
    frames = [json.loads(line[6:]) for line in whole["sse"]["text"].splitlines() if line.startswith("data: ")]
    assert frames[-1] == {"chunks": 2}
    assert "[" not in frames[0]["text"] and frames[0]["text"].endswith("\U0001F62D")
    assert frames[0]["seed"] == frames[1]["seed"]


def test_whole_a_dead_child_is_a_synthesis_failure_not_a_load_failure(whole):
    assert whole["crash"] == [500, 500, 500]
    assert whole["after"]["runtime"] == {"loaded": True, "loading": False, "error": None}
    assert whole["after"]["synthesis"]["broken"] is True
    assert whole["recovered"] == 200
    assert whole["end"]["synthesis"]["consecutive_failures"] == 0


def test_whole_no_audio_for_real_text_is_a_500_and_not_a_silent_200(whole):
    zero = whole["zero"]
    assert zero["status"] == 500
    error = json.loads(zero["text"])["error"]
    assert "sent no audio" in error["message"] and error["code"] == "ywk_server_error"
    assert whole["zero_after"]["synthesis"]["consecutive_failures"] == 1
    assert whole["zero_after"]["runtime"] == {"loaded": True, "loading": False, "error": None}
    # In a stream the 200 is already out; the failure is a frame, and counted.
    assert "sent no audio" in whole["zero_sse"]["text"] and "audio_chunk" not in whole["zero_sse"]["text"]
    assert whole["zero_sse_after"]["synthesis"]["consecutive_failures"] == 1
    assert whole["recovered_again"] == 200


def test_whole_no_audio_once_is_repaired_without_a_word(whole):
    once = whole["zero_once"]
    assert once["status"] == 200 and "x-ywk-silent" not in once["headers"]
    assert once["size"] == 44 + int(len("ZERO1です") * 0.1 * 48000) * 2


def test_whole_warmup_and_precompute_end_well(whole):
    assert whole["warmup"]["shots_total"] == 1
    assert whole["end"]["warmup"]["state"] == "done"
    assert whole["precompute"] == 202
    assert whole["end"]["precompute"]["state"] == "done"
    assert whole["end"]["precompute"]["failed"] == 0


def test_whole_the_child_is_gone_after_shutdown(whole):
    assert whole["child_alive"] is False


def test_whole_a_missing_program_exits_2_with_one_line(tmp_path):
    env = whole_env(tmp_path, YWK_CPU_FAST_EXE=str(tmp_path / "gone.exe"))
    done = subprocess.run(
        [sys.executable, "-B", "-c", "import ywk_server"], cwd=str(ROOT), env=env,
        capture_output=True, encoding="utf-8", timeout=60,
    )  # fmt: skip
    assert done.returncode == 2
    assert done.stderr.splitlines() == ["ywk_server: YWK_CPU_FAST_EXE does not name a file (gone.exe)"]

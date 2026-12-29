"""docs/design/cpu-fast.md §4-1〜§4-3: the model family, the caption pair, inert fields.

Two model families answer on the same contract.  The family comes from
``YWK_VARIANT`` alone, so both sides can be exercised here with the fake
runtime: no child process is needed for anything in this file.
"""

from __future__ import annotations

import json
import subprocess
import sys
from pathlib import Path

import pytest

import ywk_emoji
import ywk_emoji_tags
import ywk_params
from conftest import DEFAULT_VOICE, JA_VOICE, SERVER, speech_body, write_voices

V4 = {"family": "v4", "name": "Aratako/Irodori-TTS-v4.1-Small"}
V5 = {"family": "v5", "name": "dena-ai/Irodori-TTS-v5-Small-PDD-4step"}

#: Written out rather than read from ``ywk_params``: this is the contract.
UNSUPPORTED = ["ref_wav", "ref_latent", "ref_embed", "ref_wavs", "ref_latents", "lora_adapter"]
EFFECTIVE_ON_V5 = {
    "caption",
    "voice_caption",
    "instructions",
    "no_ref",
    "seconds",
    "duration_scale",
    "seed",
    "trim_tail",
    "tail_window_size",
    "tail_std_threshold",
    "tail_mean_threshold",
    "chunking_enabled",
    "chunk_min_chars",
    "first_sentence_chunk_min_chars",
}


@pytest.fixture()
def v4(monkeypatch):
    monkeypatch.delenv("YWK_VARIANT", raising=False)


@pytest.fixture()
def v5(monkeypatch):
    monkeypatch.setenv("YWK_VARIANT", "cpu-fast")


@pytest.fixture(params=["cuda", "cpu-fast"])
def either(request, monkeypatch):
    monkeypatch.setenv("YWK_VARIANT", request.param)
    return request.param


def post(client, **overrides):
    return client.post("/v1/audio/speech", json=speech_body(**overrides))


def refused(response, code):
    assert response.status_code == 400, response.text
    error = response.json()["error"]
    assert error["code"] == code
    return error


# ------------------------------------------------------------------ the family


@pytest.mark.parametrize(
    ("variant", "want"),
    [
        ("cpu-fast", V5),
        (" CPU-Fast ", V5),
        ("cuda", V4),
        ("cpu", V4),
        ("rocm-gfx1151", V4),
        ("cpu-fast-2", V4),
        ("", V4),
        (None, V4),
    ],
)
def test_the_family_comes_from_the_variant_name(variant, want):
    assert ywk_params.model_info(variant) == want
    assert ywk_params.model_family(variant) == want["family"]


@pytest.mark.parametrize(
    ("variant", "want"),
    [
        ("cpu-fast", "CPU（高速）"),
        ("cpu", "CPU"),
        ("cuda", "RTX（CUDA）"),
        ("cu130", "RTX（CUDA）"),
        ("cu126", "RTX（CUDA）"),
        ("rocm-gfx1151", "Radeon（ROCm）"),
        ("rocm-gfx1100", "Radeon（ROCm）"),
        ("something-new", None),
    ],
)
def test_the_way_of_running_has_the_name_the_screen_uses(variant, want):
    assert ywk_params.variant_label(variant) == want


@pytest.mark.parametrize(("variant", "want"), [("cpu-fast", "CPU（高速）"), ("rocm-gfx1151", "Radeon（ROCm）")])
def test_both_routes_carry_the_name_of_the_way_of_running(client, unloaded, monkeypatch, variant, want):
    monkeypatch.setenv("YWK_VARIANT", variant)
    assert client.get("/ywk/status").json()["model"]["variant_label"] == want
    assert client.get("/params").json()["model"]["variant_label"] == want


def test_the_family_needs_neither_torch_nor_the_upstream():
    code = (
        "import sys; sys.modules['torch'] = None; sys.modules['irodori_tts'] = None\n"
        "import ywk_params; print(ywk_params.model_family('cpu-fast'))"
    )
    done = subprocess.run(
        [sys.executable, "-B", "-c", code], cwd=str(SERVER), capture_output=True, text=True, timeout=60
    )
    assert done.stdout.strip() == "v5", done.stderr


@pytest.mark.parametrize(("variant", "want"), [(None, V4), ("rocm-gfx1151", V4), ("cpu-fast", V5)])
def test_both_routes_name_the_model_before_the_load(client, unloaded, monkeypatch, variant, want):
    if variant is None:
        monkeypatch.delenv("YWK_VARIANT", raising=False)
    else:
        monkeypatch.setenv("YWK_VARIANT", variant)
    status = client.get("/ywk/status").json()
    params = client.get("/params").json()
    assert status["runtime"]["loaded"] is False
    assert status["model"] == params["model"]
    assert {key: status["model"][key] for key in want} == want
    assert params["schema"] == 1


def test_v4_has_a_sound_key_that_the_load_does_not_change(client, unloaded, ywk, monkeypatch):
    def model():
        status = client.get("/ywk/status").json()["model"]
        assert status == client.get("/params").json()["model"]
        return status

    monkeypatch.setenv("YWK_VARIANT", "rocm-gfx1151")
    monkeypatch.setattr(ywk.upstream.settings, "model_precision", "bf16")
    before = model()
    assert before["sound_key"] == "Irodori-TTS-v4.1-Small/rocm-gfx1151/bf16/fp32"
    assert before["render"] == {
        "variant": "rocm-gfx1151", "precision": "bf16", "codec_precision": "fp32", "caption_voice": "per_request",
    }  # fmt: skip
    unloaded.is_loaded = True
    assert model() == before
    seen = {before["sound_key"]}
    monkeypatch.setattr(ywk.upstream.settings, "codec_precision", "bf16")
    seen.add(model()["sound_key"])
    monkeypatch.setenv("YWK_VARIANT", "cu130")
    seen.add(model()["sound_key"])
    assert len(seen) == 3


# ------------------------------------------------------------------ /params


def test_every_row_is_effective_on_v4(client, v4):
    rows = client.get("/params").json()["irodori"]
    assert all(row["effective"] is True for row in rows)


def test_v5_marks_the_inert_rows_and_changes_nothing_else(client, monkeypatch):
    monkeypatch.setenv("YWK_VARIANT", "cuda")
    before = {row["key"]: row for row in client.get("/params").json()["irodori"]}
    monkeypatch.setenv("YWK_VARIANT", "cpu-fast")
    after = {row["key"]: row for row in client.get("/params").json()["irodori"]}

    assert list(after) == list(before)
    assert {key for key, row in after.items() if row["effective"]} == EFFECTIVE_ON_V5
    assert all(isinstance(row["effective"], bool) for row in after.values())
    for key, row in after.items():
        changed = {name for name in row if row[name] != before[key][name]}
        assert changed <= {"effective", "description"}, key
    # Not 4: a stored 4 would come back after a return to v4.
    assert after["num_steps"]["default"] == 40
    assert after["num_steps"]["exposed_to_ywk"] is True


def test_the_exposed_set_is_the_same_on_both(client, either):
    params = client.get("/params").json()
    exposed = {row["key"] for row in params["irodori"] if row["exposed_to_ywk"]}
    assert exposed == set(ywk_params.EXPOSED_TO_YWK)
    assert not exposed & {"voice_caption", "instructions"}


def test_the_caption_rule_announces_the_pair(client, either):
    params = client.get("/params").json()
    assert params["rules"]["captions"] == {
        "single": "caption",
        "pair": ["voice_caption", "instructions"],
        "when_both": {"v4": "single", "v5": "pair"},
    }
    by_key = {row["key"]: row for row in params["irodori"]}
    for key in ("voice_caption", "instructions"):
        row = by_key[key]
        assert row["type"] == "string"
        assert row["max_length"] == 2048
        assert row["default"] == ""
        assert row["nullable"] is True
        assert row["group"] == "emotion"
        assert "wrapper_only" not in row


def test_the_emoji_rule_per_family(client, monkeypatch):
    supported = list(ywk_emoji.SUPPORTED_EMOJIS)
    monkeypatch.setenv("YWK_VARIANT", "cuda")
    v4_rule = client.get("/params").json()["rules"]["emoji"]
    assert v4_rule == {
        "passthrough": supported,
        "others": "removed",
        "nothing_to_pronounce": "silent_wav_200",
    }
    monkeypatch.setenv("YWK_VARIANT", "cpu-fast")
    params = client.get("/params").json()
    assert params["rules"]["emoji"] == {
        "passthrough": [],
        "mapped_to_tags": [emoji for emoji in supported if emoji != "\U0001F4E2"],
        "removed": ["\U0001F4E2"],  # no tag comes near an echo
        "others": "removed",
        "nothing_to_pronounce": "silent_wav_200",
    }
    assert len(supported) == 45
    assert "そのまま通し" not in params["request"]["input"]["description"]


# ------------------------------------------------- the pair: checks (both families)


@pytest.mark.parametrize("key", ["voice_caption", "instructions"])
def test_the_pair_is_checked_like_caption(client, baseline, either, key):
    for body in ({"irodori": {key: 5}}, {key: 5}):
        assert refused(post(client, **body), "ywk_type_error")["param"].endswith(key)
    error = refused(post(client, irodori={key: "あ" * 2049}), "ywk_out_of_range")
    assert error["param"] == f"irodori.{key}"
    assert post(client, irodori={key: "あ" * 2048}).status_code == 200


@pytest.mark.parametrize("key", ["voice_caption", "instructions"])
@pytest.mark.parametrize("unset", ["", "  ", "　", None])
def test_unset_spellings_of_the_pair(client, baseline, either, key, unset):
    """Unset means unset: no caption reaches v4, and ``caption`` is not displaced."""
    response = post(client, irodori={key: unset}, **{key: unset})
    assert response.status_code == 200, response.text
    assert baseline.requests[-1].caption is None
    response = post(client, irodori={"caption": "明るく", key: unset}, **{key: unset})
    assert response.status_code == 200, response.text
    assert baseline.requests[-1].caption == "明るく"


BOTH = [
    {"irodori": {"caption": "明るく", "voice_caption": "低い声", "instructions": "ゆっくり"}},
    {"caption": "明るく", "irodori": {"voice_caption": "低い声", "instructions": "ゆっくり"}},
    {"irodori": {"caption": "明るく"}, "voice_caption": "低い声", "instructions": "ゆっくり"},
]


@pytest.mark.parametrize("body", BOTH)
def test_v4_given_both_forms_takes_caption_alone(client, baseline, v4, body):
    """裁定 10: a caller need not know the family.  Not joined, and not an error."""
    response = post(client, **json.loads(json.dumps(body)))
    assert response.status_code == 200, response.text
    assert baseline.requests[-1].caption == "明るく"
    assert response.headers["X-Ywk-Ignored"] == "voice_caption,instructions"


@pytest.mark.parametrize("body", BOTH)
def test_v5_given_both_forms_takes_the_pair_alone(client, baseline, v5, body):
    response = post(client, **json.loads(json.dumps(body)))
    assert response.status_code == 200, response.text
    assert baseline.requests[-1].caption is None
    assert response.headers["X-Ywk-Ignored"] == "caption"


@pytest.mark.parametrize("unset", ["", " ", None])
def test_an_unset_caption_does_not_displace_the_pair(client, baseline, either, unset):
    body = {"caption": unset, "irodori": {"caption": unset, "instructions": "ゆっくり"}}
    response = post(client, **body)
    assert response.status_code == 200
    assert "X-Ywk-Ignored" not in response.headers
    if either == "cuda":
        assert baseline.requests[-1].caption == "ゆっくり"


def test_v5_names_a_voice_caption_that_a_recording_displaces(client, baseline, monkeypatch):
    write_voices(aliases={DEFAULT_VOICE: {"no_ref": True}, JA_VOICE: {"ref_wav": "a.wav"}}, files=("a.wav",))
    body = {"irodori": {"voice_caption": "低い声", "instructions": "ゆっくり", "num_steps": 8}}
    monkeypatch.setenv("YWK_VARIANT", "cpu-fast")
    assert post(client, voice=JA_VOICE, **body).headers["X-Ywk-Ignored"] == "num_steps,voice_caption"
    assert post(client, **body).headers["X-Ywk-Ignored"] == "num_steps"
    monkeypatch.setenv("YWK_VARIANT", "cuda")
    assert "X-Ywk-Ignored" not in post(client, voice=JA_VOICE, **body).headers


# ------------------------------------------------------------------ text on v5


def test_v5_makes_typed_brackets_harmless_and_v4_leaves_them(client, baseline, monkeypatch):
    text = "[お知らせ]です<fast>はやい"
    monkeypatch.setenv("YWK_VARIANT", "cpu-fast")
    post(client, input=text)
    assert baseline.requests[-1].text == "（お知らせ）ですはやい"
    monkeypatch.setenv("YWK_VARIANT", "cuda")
    post(client, input=text)
    assert baseline.requests[-1].text == text


def test_an_emoji_alone_is_silence_on_v5_and_speech_on_v4(client, baseline, monkeypatch):
    monkeypatch.setenv("YWK_VARIANT", "cpu-fast")
    assert post(client, input="\U0001F62D").headers["X-Ywk-Silent"] == "1"
    assert baseline.requests == []
    monkeypatch.setattr(ywk_emoji_tags, "TAG_ONLY_SPEAKS", True)
    assert "X-Ywk-Silent" not in post(client, input="\U0001F62D").headers
    monkeypatch.setattr(ywk_emoji_tags, "TAG_ONLY_SPEAKS", False)
    monkeypatch.setenv("YWK_VARIANT", "cuda")
    assert "X-Ywk-Silent" not in post(client, input="\U0001F62D").headers


def test_v5_warms_up_with_one_short_shot(ywk, monkeypatch):
    monkeypatch.setenv("YWK_VARIANT", "cpu-fast")
    shots = ywk.warmup_plan([4.0, 8.0, 12.0], [JA_VOICE])
    assert [(s["kind"], s["seconds"]) for s in shots] == [("no_ref", 1.5)]
    monkeypatch.setenv("YWK_VARIANT", "cuda")
    assert len(ywk.warmup_plan([4.0, 8.0, 12.0], [JA_VOICE])) == 4


# ------------------------------------------------------------- the pair on v4


@pytest.mark.parametrize(
    ("options", "want"),
    [
        ({"voice_caption": "低い男性の声"}, "低い男性の声"),
        ({"instructions": "ゆっくり話す"}, "ゆっくり話す"),
        ({"voice_caption": "低い男性の声", "instructions": "ゆっくり話す"}, "低い男性の声。ゆっくり話す"),
        ({"instructions": "ゆっくり話す", "voice_caption": "低い声。"}, "低い声。ゆっくり話す"),
        ({"voice_caption": " 低い声 \n", "instructions": " ゆっくり "}, "低い声。ゆっくり"),
    ],
)
def test_v4_binds_the_pair_into_one_caption(client, baseline, v4, options, want):
    for body in ({"irodori": dict(options)}, dict(options), {"irodori": None, **options}):
        response = post(client, **body)
        assert response.status_code == 200, response.text
        assert baseline.requests[-1].caption == want
        assert "X-Ywk-Ignored" not in response.headers


def test_nested_beats_top_level_for_the_pair(client, baseline, v4):
    post(client, instructions="外", irodori={"instructions": "内"})
    assert baseline.requests[-1].caption == "内"


def test_binding_leaves_no_trace_of_the_pair(ywk):
    body = {"input": "x", "instructions": "外", "voice_caption": None, "irodori": {"voice_caption": "声", "seed": 3}}
    assert ywk.bind_captions(body, "v4") == {
        "input": "x",
        "irodori": {"seed": 3, "caption": "声。外"},
    }


def test_binding_does_not_touch_a_body_without_the_pair(ywk):
    body = {"input": "x", "irodori": {"caption": "明るく"}}
    assert ywk.bind_captions(dict(body), "v4") == body
    assert ywk.bind_captions({"input": "x"}, "v4") == {"input": "x"}


def test_v5_keeps_the_pair_for_the_backend(ywk):
    body = {"instructions": "外", "irodori": {"voice_caption": "声"}}
    assert ywk.bind_captions(body, "v5") == {"instructions": "外", "irodori": {"voice_caption": "声"}}


def test_a_joined_caption_may_exceed_the_single_limit(client, baseline, v4):
    """The 2048 is per field; v4 cuts by tokens itself."""
    response = post(client, irodori={"voice_caption": "声" * 2048, "instructions": "話" * 2048})
    assert response.status_code == 200, response.text
    assert len(baseline.requests[-1].caption) == 4097


@pytest.mark.parametrize("ending", ["。", "．", ".", "!", "！", "？", "?", "…", "。」", "！）", "。』）"])
def test_no_second_full_stop(ending):
    assert ywk_params.join_captions("低い声" + ending, "速く") == "低い声" + ending + "速く"


@pytest.mark.parametrize("ending", ["", "、", "」", "）", "♪"])
def test_a_full_stop_where_the_sentence_is_open(ending):
    assert ywk_params.join_captions("低い声" + ending, "速く") == "低い声" + ending + "。速く"


# ------------------------------------------------- fields v5 cannot use


@pytest.mark.parametrize("key", UNSUPPORTED)
def test_v5_refuses_what_would_change_the_speaker(client, baseline, v5, key):
    value = ["a.wav"] if key in ("ref_wavs", "ref_latents") else "a.wav"
    # With ``voice`` too: "drop one of the two" would be the wrong advice here.
    for body in ({"irodori": {key: value}}, {key: value}, {key: value, "voice": None}):
        error = refused(post(client, **body), "ywk_unsupported_on_model")
        assert error["param"] == f"irodori.{key}"
    assert baseline.requests == []
    assert post(client, irodori={key: None}).status_code == 200


def test_v4_answers_the_same_fields_as_before(client, baseline, v4):
    refused(post(client, irodori={"ref_wav": "a.wav"}), "ywk_voice_and_reference")
    assert post(client, voice=None, irodori={"ref_wav": "a.wav"}).status_code == 200
    assert baseline.requests[-1].ref_wav == "a.wav"


def test_v5_accepts_inert_fields_and_names_them(client, baseline, v5):
    response = post(client, num_steps=8, irodori={"cfg_scale_text": 2.0, "num_steps": 12, "seed": 7})
    assert response.status_code == 200, response.text
    assert response.headers["X-Ywk-Ignored"] == "num_steps,cfg_scale_text"


def test_v5_still_checks_inert_fields(client, v5):
    refused(post(client, irodori={"num_steps": 121}), "ywk_out_of_range")
    refused(post(client, irodori={"num_steps": "40"}), "ywk_type_error")
    refused(post(client, irodori={"decode_mode": "zigzag"}), "ywk_invalid_enum")
    refused(post(client, irodori={"nope": 1}), "ywk_unknown_field")


def test_no_ignored_header_when_nothing_was_ignored(client, baseline, v5):
    assert "X-Ywk-Ignored" not in post(client, irodori={"seed": 7, "num_steps": None}).headers


def test_v4_ignores_nothing(client, baseline, v4):
    assert "X-Ywk-Ignored" not in post(client, irodori={"num_steps": 12}).headers
    assert baseline.requests[-1].num_steps == 12


def test_the_silent_answer_and_the_stream_carry_the_header_too(client, baseline, v5):
    silent = post(client, input="\U0001F389", irodori={"num_steps": 12})
    assert silent.headers["X-Ywk-Silent"] == "1"
    assert silent.headers["X-Ywk-Ignored"] == "num_steps"
    stream = post(client, stream_format="sse", irodori={"num_steps": 12})
    assert stream.status_code == 200
    assert stream.headers["X-Ywk-Ignored"] == "num_steps"


# ------------------------------------------------------------------ no torch


@pytest.fixture(params=["v5", "absent"])
def no_torch(request, monkeypatch):
    """The two ways there is no torch: not wanted (v5), and not installed."""
    if request.param == "v5":
        monkeypatch.setenv("YWK_VARIANT", "cpu-fast")
    else:
        monkeypatch.setenv("YWK_VARIANT", "cpu")
        monkeypatch.setitem(sys.modules, "torch", None)
    return request.param


def test_status_answers_without_torch(client, no_torch):
    response = client.get("/ywk/status")
    assert response.status_code == 200, response.text
    payload = response.json()
    assert payload["torch"] == {"version": None, "cuda": None, "hip": None}
    assert payload["device"]["actual"] == "cpu"
    assert payload["memory"]["allocated"] is None
    assert "error" not in payload["memory"]


def test_the_load_reserve_step_is_skipped_without_torch(ywk, no_torch, monkeypatch):
    monkeypatch.delenv("YWK_RELEASE_LOAD_RESERVE", raising=False)
    assert ywk.release_load_reserve() == "no-torch"


def test_the_silent_audio_check_survives_without_torch(ywk, no_torch):
    import numpy as np

    assert ywk.audio_fault(np.zeros((1, 100), dtype=np.float32)) == "出た音が無音でした"
    assert ywk.audio_fault(np.array([0.0, np.nan])) == "出た音に、数ではない値が混じっていました"
    assert ywk.audio_fault([]) == "出た音が空でした"
    assert ywk.audio_fault(np.array([0.0, 0.2], dtype=np.float32)) is None
    assert ywk.audio_fault(np.array([0, 900], dtype=np.int16)) is None
    assert ywk.audio_fault(None) is None
    assert ywk.audio_fault(object()) is None


def test_v5_precomputes_nothing_and_leaves_the_alias_alone(ywk, v5, monkeypatch):
    from conftest import VOICES

    write_voices(aliases={DEFAULT_VOICE: {"no_ref": True}, JA_VOICE: {"ref_wav": "a.wav"}}, files=("a.wav",))
    before = (VOICES / "voices.json").read_bytes()
    monkeypatch.setenv("YWK_PRECOMPUTE_ON_START", "1")
    assert ywk.precompute_on_start_enabled() is False
    done = ywk.precompute_one(JA_VOICE, force=True)
    assert done["state"] == "skipped"
    assert "要らない" in done["reason"]
    assert (VOICES / "voices.json").read_bytes() == before
    assert not Path(VOICES / ywk.PRECOMPUTE_SUBDIR).exists()

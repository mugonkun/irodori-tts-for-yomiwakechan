"""契約 ⑺ 7-2 の追補: a warmup shot that returns silence or NaN is a failure.

Why: a GPU generation nobody has run this on (RX 7000／9000 are shipped as 試作,
司令官の裁定 2026-12-24) can compute nothing without raising.  The warmup is the
one synthesis that runs before a listener hears anything, so that is where the
result is looked at.
"""

from __future__ import annotations

import time

import pytest
import torch


def _wait_done(client, timeout: float = 10.0) -> dict:
    deadline = time.time() + timeout
    while time.time() < deadline:
        warmup = client.get("/ywk/status").json()["warmup"]
        if warmup["state"] != "running":
            return warmup
        time.sleep(0.02)
    raise AssertionError("the warmup did not finish")


def test_audio_fault_names_the_three_faults(ywk):
    assert ywk.audio_fault(torch.zeros(1, 100)) == "出た音が無音でした"
    assert ywk.audio_fault(torch.tensor([0.0, float("nan"), 0.1])) == "出た音に、数ではない値が混じっていました"
    assert ywk.audio_fault(torch.tensor([0.0, float("inf")])) == "出た音に、数ではない値が混じっていました"
    assert ywk.audio_fault(torch.zeros(0)) == "出た音が空でした"


def test_audio_fault_passes_anything_that_is_sound(ywk):
    assert ywk.audio_fault(torch.tensor([0.0, 0.001, -0.2])) is None
    # bf16 on a GPU is still sound.
    assert ywk.audio_fault(torch.tensor([0.0, 0.25], dtype=torch.bfloat16)) is None
    # Something the check cannot read is not a failure.
    assert ywk.audio_fault(object()) is None
    assert ywk.audio_fault(None) is None


@pytest.mark.parametrize("value", ["0", "false", "OFF", " no "])
def test_the_check_can_be_switched_off(ywk, monkeypatch, value):
    monkeypatch.setenv("YWK_WARMUP_AUDIO_CHECK", value)
    assert ywk.warmup_audio_check_enabled() is False


@pytest.mark.parametrize("value", ["", "1", "true", "yes"])
def test_the_check_is_on_by_default(ywk, monkeypatch, value):
    if value:
        monkeypatch.setenv("YWK_WARMUP_AUDIO_CHECK", value)
    else:
        monkeypatch.delenv("YWK_WARMUP_AUDIO_CHECK", raising=False)
    assert ywk.warmup_audio_check_enabled() is True


def test_a_silent_warmup_shot_fails_the_run_with_the_marker(client, baseline, ywk, monkeypatch):
    """題目＝`暖機で出た音が無音なら失敗`（偽の runtime は 0 を返す）."""
    monkeypatch.setenv("YWK_WARMUP_AUDIO_CHECK", "1")
    started = client.post("/ywk/warmup", json={"stages": [4], "voices": []})
    assert started.status_code == 202
    warmup = _wait_done(client)
    assert warmup["state"] == "failed"
    assert warmup["error"].startswith(ywk.AUDIO_CHECK_MARKER + ": 出た音が無音でした")
    assert warmup["shots_done"] == 0
    # Not a synthesis failure of the serving path: nobody asked for speech.
    assert client.get("/ywk/status").json()["synthesis"]["consecutive_failures"] == 0


def test_the_same_run_passes_with_the_check_off(client, baseline, monkeypatch):
    monkeypatch.setenv("YWK_WARMUP_AUDIO_CHECK", "0")
    client.post("/ywk/warmup", json={"stages": [4], "voices": []})
    warmup = _wait_done(client)
    assert warmup["state"] == "done"
    assert warmup["error"] is None

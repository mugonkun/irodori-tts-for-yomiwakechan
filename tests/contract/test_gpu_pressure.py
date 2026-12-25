"""``gpu_pressure`` (契約 ⑹・⑽ 10-2, decisions.md 172).

"Reading got slow because the GPU memory is contended": the judging itself
(``ywk_gpu_pressure``, no GPU and no clock needed) and its wiring into
``POST /v1/audio/speech`` and ``GET /ywk/status``.
"""

from __future__ import annotations

import asyncio
import json
import threading
import time

import pytest
import torch

import ywk_gpu_pressure as gp
from conftest import speech_body
from irodori_tts.inference_runtime import SamplingResult

GIB = 1024**3
FULL = gp.GpuMemory(free=1 * GIB, total=24 * GIB, reserved=2 * GIB)
ROOMY = gp.GpuMemory(free=18 * GIB, total=24 * GIB, reserved=2 * GIB)
#: The OS figures of a process whose memory is where it should be.
RESIDENT = gp.OsMemory(process=2 * GIB, adapter_used=None)

NEUTRAL = {
    "state": "ok",
    "cause": None,
    "affected_total": 0,
    "affected_consecutive": 0,
    "slow_count": 0,
    "slow_since": None,
    "last_affected_at": None,
    "last_checked_at": None,
    "last_ratio": None,
}


class Rig:
    """A detector whose two probes and clock are plain attributes."""

    def __init__(self) -> None:
        self.memory = FULL
        self.os_memory = RESIDENT
        self.memory_reads = 0
        self.os_reads = 0
        self.ticks = 0
        self.detector = gp.GpuPressureDetector(
            memory=self._memory, os_memory=self._os_memory, clock=self._clock
        )

    def _memory(self):
        self.memory_reads += 1
        if isinstance(self.memory, Exception):
            raise self.memory
        return self.memory

    def _os_memory(self):
        self.os_reads += 1
        if isinstance(self.os_memory, Exception):
            raise self.os_memory
        return self.os_memory

    def _clock(self) -> str:
        self.ticks += 1
        return f"2026-12-25T08:00:{self.ticks:02d}Z"

    def learn(self, wall_s: float, audio_s: float, times: int = 3, **kwargs) -> None:
        for _ in range(times):
            assert self.detector.judge(wall_s, audio_s, **kwargs) is None

    @property
    def status(self) -> dict:
        return self.detector.snapshot()


@pytest.fixture()
def rig() -> Rig:
    return Rig()


# ---- both conditions -------------------------------------------------------


def test_nothing_judged_is_the_neutral_object(rig):
    assert rig.status == NEUTRAL == gp.neutral_snapshot()


def test_slow_and_full_is_affected(rig):
    rig.learn(0.8, 3.0)
    assert rig.detector.judge(9.6, 3.0) == pytest.approx(12.0)
    assert rig.status == {
        "state": "ok",
        "cause": "vram_full",
        "affected_total": 1,
        "affected_consecutive": 1,
        "slow_count": 0,
        "slow_since": None,
        "last_affected_at": "2026-12-25T08:00:04Z",
        "last_checked_at": "2026-12-25T08:00:04Z",
        "last_ratio": 12.0,
    }


def test_slow_alone_counts_nothing(rig):
    rig.memory = ROOMY
    rig.learn(0.8, 3.0)
    assert rig.detector.judge(9.6, 3.0) is None
    assert rig.status == {**NEUTRAL, "last_checked_at": "2026-12-25T08:00:04Z"}


def test_pressure_alone_counts_nothing_and_asks_no_probe(rig):
    rig.learn(0.8, 3.0, times=5)
    assert rig.status == {**NEUTRAL, "last_checked_at": "2026-12-25T08:00:05Z"}
    assert (rig.memory_reads, rig.os_reads) == (0, 0)


def test_the_slow_line_is_three_times_the_expected(rig):
    rig.learn(1.0, 3.0)
    assert rig.detector.judge(3.0, 3.0) is None
    rig = Rig()
    rig.learn(1.0, 3.0)
    assert rig.detector.judge(3.1, 3.0) == pytest.approx(3.1)


def test_the_memory_line_is_a_tenth_of_the_card(rig):
    rig.learn(0.8, 3.0)
    rig.memory = gp.GpuMemory(free=1000, total=10_000, reserved=0)
    assert rig.detector.judge(9.6, 3.0) is None
    rig = Rig()
    rig.learn(0.8, 3.0)
    rig.memory = gp.GpuMemory(free=999, total=10_000, reserved=0)
    assert rig.detector.judge(9.6, 3.0) is not None


def test_other_processes_are_seen_through_the_os_counter(rig):
    # On Windows torch's own figure does not move when another process takes the card.
    rig.memory = ROOMY
    rig.learn(0.8, 3.0)
    rig.os_memory = gp.OsMemory(process=2 * GIB, adapter_used=int(22.3 * GIB))
    assert rig.detector.judge(9.6, 3.0) == pytest.approx(12.0)
    assert rig.status["cause"] == "vram_full"
    rig.os_memory = gp.OsMemory(process=2 * GIB, adapter_used=12 * GIB)
    assert rig.detector.judge(9.6, 3.0) is None


# ---- the baseline ----------------------------------------------------------


def test_the_expected_time_knows_the_length(rig):
    # 3 s costs 0.26 s per second, 36 s a third of that (measured on the RTX 3090).
    rig.learn(0.78, 3.0)
    rig.learn(3.1, 36.0)
    assert rig.detector.judge(4.5, 36.0) is None
    assert rig.detector.judge(4.5, 3.0) == pytest.approx(4.5 / 0.78)


def test_the_nearest_bucket_stands_in_for_an_empty_one(rig):
    rig.learn(0.78, 3.0)
    # Longer: proportional (0.78 * 12 = 9.4 s expected); it must not invent a slow one.
    assert rig.detector.judge(25.0, 36.0) is None
    rig = Rig()
    rig.learn(0.78, 3.0)
    assert rig.detector.judge(60.0, 36.0) == pytest.approx(60.0 / 9.36)
    # Shorter: a little less than the long one, not a twelfth of it.
    rig = Rig()
    rig.learn(3.1, 36.0)
    assert rig.detector.judge(1.5, 3.0) is None


def test_chunks_are_compared_with_chunks(rig):
    rig.learn(1.0, 8.0)
    assert rig.detector.judge(4.4, 32.0, pieces=4) is None
    assert rig.detector.judge(16.0, 32.0, pieces=4) == pytest.approx(4.0, rel=0.05)


def test_the_number_of_steps_keeps_its_own_baseline(rig):
    rig.learn(0.5, 3.0, profile=10)
    # Four times the steps, four times the time: that is not the GPU.
    assert rig.detector.judge(2.0, 3.0, profile=40) is None
    assert rig.detector.judge(2.0, 3.0, profile=10) is not None


def test_an_affected_synthesis_does_not_become_normal(rig):
    rig.learn(0.8, 3.0)
    for _ in range(20):
        assert rig.detector.judge(9.6, 3.0) == pytest.approx(12.0)


def test_only_the_recent_ones_are_kept(rig):
    rig.memory = ROOMY
    rig.learn(0.8, 3.0, times=gp.BASELINE_SAMPLES)
    rig.learn(2.0, 3.0, times=gp.BASELINE_SAMPLES)
    rig.memory = FULL
    assert rig.detector.judge(5.0, 3.0) is None
    assert rig.detector.judge(9.0, 3.0) is not None


@pytest.mark.parametrize(
    ("wall_s", "audio_s", "affected"),
    [
        (4.6, 3.0, True),  # clearly longer than the audio
        (4.4, 3.0, False),  # not by 1.5
        (1.9, 0.5, False),  # under two seconds: too short to say
    ],
)
def test_without_a_baseline_real_time_is_the_line(rig, wall_s, audio_s, affected):
    ratio = rig.detector.judge(wall_s, audio_s)
    assert ratio == (pytest.approx(wall_s / audio_s) if affected else None)


def test_a_seed_is_used_until_the_first_real_one(rig):
    rig.detector.seed(1.0, 3.0)
    assert rig.status == NEUTRAL  # a warmup shot is not judged
    assert rig.detector.judge(3.5, 3.0) == pytest.approx(3.5)
    assert rig.detector.judge(0.5, 3.0) is None
    assert rig.detector.judge(2.0, 3.0) == pytest.approx(4.0)
    rig.detector.seed(1.4, 3.0)  # a later warmup does not push real ones out
    assert rig.detector.judge(2.0, 3.0) == pytest.approx(4.0)


def test_a_slow_seed_is_refused(rig):
    rig.detector.seed(12.0, 4.0)
    assert rig.detector.judge(12.0, 4.0) == pytest.approx(3.0)


# ---- the state machine -----------------------------------------------------


def test_two_in_a_row_turn_it_slow_and_two_turn_it_back(rig):
    rig.learn(0.8, 3.0)
    seen = []
    for wall_s in (9.6, 0.8, 9.6, 9.6, 0.8, 9.6, 0.8, 0.8):
        rig.detector.judge(wall_s, 3.0)
        status = rig.status
        seen.append((status["state"], status["affected_consecutive"], status["affected_total"]))
    assert seen == [
        ("ok", 1, 1),
        ("ok", 0, 1),
        ("ok", 1, 2),
        ("slow", 2, 3),
        ("slow", 0, 3),
        ("slow", 1, 4),
        ("slow", 0, 4),
        ("ok", 0, 4),
    ]


def test_every_slow_episode_is_counted_and_dated(rig):
    rig.learn(0.8, 3.0)
    seen = []
    for wall_s in (9.6, 9.6, 9.6, 0.8, 9.6, 0.8, 0.8, 9.6, 9.6):
        rig.detector.judge(wall_s, 3.0)
        status = rig.status
        seen.append((status["state"], status["slow_count"], status["slow_since"]))
    first, second = "2026-12-25T08:00:05Z", "2026-12-25T08:00:12Z"
    assert seen == [
        ("ok", 0, None),
        ("slow", 1, first),
        ("slow", 1, first),
        ("slow", 1, first),  # one unaffected in between is the same episode
        ("slow", 1, first),
        ("slow", 1, first),
        ("ok", 1, None),
        ("ok", 1, None),
        ("slow", 2, second),
    ]


def test_the_last_affected_one_stays_after_recovery(rig):
    rig.learn(0.8, 3.0)
    rig.detector.judge(3.04, 3.0)
    rig.learn(0.8, 3.0, times=2)
    status = rig.status
    assert status["state"] == "ok"
    assert (status["cause"], status["last_ratio"]) == ("vram_full", 3.8)
    assert status["last_affected_at"] == "2026-12-25T08:00:04Z"
    assert status["last_checked_at"] == "2026-12-25T08:00:06Z"


# ---- the cause -------------------------------------------------------------


@pytest.mark.parametrize(
    ("os_memory", "cause"),
    [
        (gp.OsMemory(int(0.64 * GIB), 23 * GIB), "evicted"),
        (gp.OsMemory(int(0.64 * GIB), None), "evicted"),
        (gp.OsMemory(2 * GIB, 23 * GIB), "vram_full"),
        (gp.OsMemory(2 * GIB - gp.EVICTED_MARGIN_BYTES, None), "vram_full"),  # not *clearly* below
        (None, "vram_full"),
        (OSError("pdh"), "vram_full"),
    ],
)
def test_the_cause_is_the_most_precise_one_known(rig, os_memory, cause):
    rig.os_memory = os_memory
    rig.learn(0.8, 3.0)
    assert rig.detector.judge(3.4, 3.0) is not None
    assert rig.status["cause"] == cause


# ---- it never raises -------------------------------------------------------


@pytest.mark.parametrize("memory", [None, RuntimeError("driver"), gp.GpuMemory(0, 0, 0)])
def test_a_memory_that_cannot_be_read_is_not_affected(rig, memory):
    rig.learn(0.8, 3.0)
    rig.memory = memory
    assert rig.detector.judge(9.6, 3.0) is None
    assert rig.status["affected_total"] == 0


@pytest.mark.parametrize(
    ("wall_s", "audio_s"),
    [(1.0, 0.0), (0.0, 1.0), (float("nan"), 3.0), (3.0, float("inf")), (None, 3.0), ("x", 3.0)],
)
def test_nonsense_is_not_judged(rig, wall_s, audio_s):
    assert rig.detector.judge(wall_s, audio_s) is None
    rig.detector.seed(wall_s, audio_s)
    assert rig.status == NEUTRAL


def test_threads_do_not_lose_a_count(rig):
    rig.learn(0.8, 3.0)
    threads = [
        threading.Thread(target=lambda: [rig.detector.judge(9.6, 3.0) for _ in range(50)])
        for _ in range(8)
    ]
    for thread in threads:
        thread.start()
    for thread in threads:
        thread.join()
    assert rig.status["affected_total"] == 400


def test_the_os_counter_never_raises():
    # No GPU memory in this process, or no such counter at all: unknown.
    assert gp.read_os_memory() is None or gp.read_os_memory().process >= 0
    assert gp.read_os_memory(0) is None


def test_the_card_is_the_one_this_process_sits_on():
    processes = {
        "pid_42_luid_0x00000000_0x00014333_phys_0": 10,
        "pid_42_luid_0x00000000_0x0001661a_phys_0": 2000,
    }
    adapters = {
        "luid_0x00000000_0x00014333_phys_0": 7,
        "luid_0x00000000_0x0001661A_phys_0": 9000,
    }
    assert gp.fold_os_memory(processes, adapters) == gp.OsMemory(2010, 9000)
    assert gp.fold_os_memory(processes, {}) == gp.OsMemory(2010, None)
    assert gp.fold_os_memory({"odd": 5}, adapters) == gp.OsMemory(5, None)
    assert gp.fold_os_memory({}, adapters) is None


# ---- the wiring ------------------------------------------------------------


@pytest.fixture()
def gpu(ywk, monkeypatch):
    """A pretend GPU: 3 s of audio per synthesis, the wall time from a list."""

    class Gpu:
        memory = FULL
        os_memory = RESIDENT
        walls: list[float] = []

    def timing(_wall_s, request, _result, pieces):
        return ywk._SynthesisTiming(Gpu.walls.pop(0), 3.0, request.num_steps, pieces)

    monkeypatch.setattr(ywk, "_gpu_index", lambda: 0)
    monkeypatch.setattr(ywk, "_probe_gpu_memory", lambda: Gpu.memory)
    monkeypatch.setattr(gp, "read_os_memory", lambda: Gpu.os_memory)
    monkeypatch.setattr(ywk, "_synthesis_timing", timing)
    return Gpu


def _speak(client, **overrides):
    response = client.post("/v1/audio/speech", json=speech_body(**overrides))
    assert response.status_code == 200
    return response


def _pressure(client) -> dict:
    return client.get("/ywk/status").json()["gpu_pressure"]


def _headers(response) -> tuple:
    return (
        response.headers.get("X-Irodori-Gpu-Pressure"),
        response.headers.get("X-Irodori-Synth-Ratio"),
    )


def test_status_carries_the_object_at_the_top_level(client):
    status = client.get("/ywk/status").json()
    assert status["gpu_pressure"] == NEUTRAL
    assert "gpu_pressure" not in status["memory"]


def test_the_headers_ride_only_on_an_affected_synthesis(client, gpu):
    gpu.walls = [0.8, 0.8, 3.04, 9.6, 0.8]
    assert _headers(_speak(client)) == (None, None)
    assert _headers(_speak(client)) == (None, None)
    assert _headers(_speak(client)) == ("1", "3.8")
    assert _headers(_speak(client)) == ("1", "12.0")
    status = _pressure(client)
    assert (status["state"], status["affected_total"], status["last_ratio"]) == ("slow", 2, 12.0)
    assert status["last_affected_at"].endswith("Z") and len(status["last_affected_at"]) == 20
    assert _headers(_speak(client)) == (None, None)


def test_the_upstream_headers_stay(client, gpu):
    gpu.walls = [9.6]
    response = _speak(client)
    assert _headers(response) == ("1", "3.2")
    assert "X-Irodori-Seed" in response.headers and "X-Irodori-Total-To-Decode" in response.headers


def test_a_stream_is_neither_marked_nor_judged(client, gpu):
    gpu.walls = [9.6]
    response = _speak(client, stream_format="sse")
    assert "event: done" in response.text
    assert _headers(response) == (None, None)
    assert _pressure(client) == NEUTRAL


def test_a_failed_synthesis_is_not_judged(client, gpu, baseline):
    def explode(req, *, log_fn=None):
        raise RuntimeError("out of memory")

    baseline.synthesize = explode
    assert client.post("/v1/audio/speech", json=speech_body()).status_code == 500
    assert _pressure(client) == NEUTRAL


def test_on_the_cpu_nothing_is_judged(client, ywk, monkeypatch):
    # The fake runtime of these tests sits on the CPU.
    monkeypatch.setattr(ywk, "_probe_gpu_memory", lambda: pytest.fail("asked on a CPU"))
    assert _headers(_speak(client)) == (None, None)
    assert _pressure(client) == NEUTRAL


def test_the_switch_turns_it_off_and_leaves_the_object(client, gpu, monkeypatch):
    gpu.walls = [9.6, 9.6]
    _speak(client)
    _speak(client)
    assert _pressure(client)["state"] == "slow"
    monkeypatch.setenv("YWK_GPU_PRESSURE", "0")
    gpu.walls = [9.6]
    assert _headers(_speak(client)) == (None, None)
    assert _pressure(client) == NEUTRAL


def test_a_broken_detector_does_not_reach_the_request(client, ywk, gpu, monkeypatch):
    def broken(*_args, **_kwargs):
        raise RuntimeError("bug")

    gpu.walls = [9.6]
    monkeypatch.setattr(ywk._gpu_pressure, "judge", broken)
    assert _headers(_speak(client)) == (None, None)
    monkeypatch.setattr(ywk, "_synthesis_timing", broken)
    assert _headers(_speak(client)) == (None, None)


def test_the_synthesis_itself_is_what_is_timed(ywk, monkeypatch):
    async def slow(_runtime, _request, _chunks):
        await asyncio.sleep(0.05)
        audio = torch.zeros(1, 48000)
        return SamplingResult(
            audio=audio, audios=[audio], sample_rate=16000, stage_timings=[],
            total_to_decode=0.1, used_seed=1, messages=[],
        )

    class Request:
        num_steps = 40

    monkeypatch.setattr(ywk, "_upstream_synthesize_chunks", slow)
    timings: list = []

    async def run():
        ywk._synthesis_timings.set(timings)
        await ywk.upstream._synthesize_chunks(None, Request(), ["一。", "二。"])

    asyncio.run(run())
    (timing,) = timings
    assert (timing.audio_s, timing.steps, timing.pieces) == (3.0, 40, 2)
    assert 0.04 <= timing.wall_s < 5.0


def test_the_warmup_seeds_the_baseline(client, gpu):
    gpu.walls = [1.0]
    assert client.post("/ywk/warmup", json={"stages": [4], "voices": []}).status_code == 202
    deadline = time.monotonic() + 10
    while client.get("/ywk/status").json()["warmup"]["state"] == "running":
        assert time.monotonic() < deadline
        time.sleep(0.02)
    assert _pressure(client) == NEUTRAL
    # 3.4 s for 3 s of audio is fine without a baseline and 3.4 times the seed with one.
    gpu.walls = [3.4]
    assert _headers(_speak(client)) == ("1", "3.4")


def test_the_samples_the_client_copies_have_this_shape():
    from conftest import ROOT

    path = ROOT / "tests" / "contract" / "control-samples.json"
    samples = json.loads(path.read_text(encoding="utf-8"))
    controls = {name: s["body"] for name, s in samples.items() if name.startswith("control.")}
    assert all(list(body["gpu_pressure"]) == list(NEUTRAL) for body in controls.values())
    stale = controls["control.gpu_pressure_slow_stale"]
    assert stale["state"] == "ready" and stale["gpu_pressure"]["state"] == "slow"
    assert stale["gpu_pressure"]["last_checked_at"] < stale["since"]

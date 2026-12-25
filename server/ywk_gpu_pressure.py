"""Did reading get slow because the GPU memory is contended?  (decisions.md 172)

Measured (RTX 3090, 2026-12-25): with another process holding the card down to
~1.7 GiB free, a short sentence went from 0.78 s to 9.4-11.6 s.  Past full,
Windows evicted this process's memory and requests took 3.2-3.6 s.  Nothing
failed and the state stayed ``ready``, so a client could only see "slow".

A synthesis is **affected** only when both hold:

1. it took more than ``SLOW_RATIO`` times what audio of that length usually
   takes here (or, with nothing to compare against, clearly longer than the
   audio itself), and
2. the card has less than ``FREE_FRACTION_MIN`` of its memory free -- by torch's
   ``mem_get_info`` or by the OS counter of the card, whichever says less.  On
   Windows the first one does not see other processes (measured, RTX 3090,
   torch 2.10+cu130: 3 GiB taken by another process moved it by 0 MiB and
   nvidia-smi by 3,342), and other processes are the whole point.

Slow alone (a shape seen for the first time on ROCm, a busy CPU) and pressure
alone (a card that is always full and still quick) count nothing.

The detector is pure: the clock and the two probes are handed in, so the tests
need no GPU.  The probes are asked only once condition 1 already holds.
**Nothing here raises into a request** -- an internal error means "not affected".
"""

from __future__ import annotations

import ctypes
import logging
import math
import os
import statistics
import sys
import threading
from collections import deque
from collections.abc import Callable
from typing import Any, NamedTuple

logger = logging.getLogger("ywk_server")

#: Wall time over expected time above which a synthesis is slow.
SLOW_RATIO = 3.0
#: Without any baseline: slower than real time by this factor ...
NO_BASELINE_RATIO = 1.5
#: ... and at least this long, so that a tiny utterance cannot qualify.
NO_BASELINE_MIN_WALL_S = 2.0
#: Free memory of the card, as a fraction of its total, below which it is contended.
FREE_FRACTION_MIN = 0.10
#: How far the OS figure has to be below torch's before it reads as "evicted".
EVICTED_MARGIN_BYTES = 512 * 1024 * 1024
#: Affected syntheses in a row before ``state`` says ``slow``.
SLOW_AFTER = 2
#: Unaffected syntheses in a row before it says ``ok`` again.
OK_AFTER = 2
#: Syntheses remembered per length bucket.
BASELINE_SAMPLES = 8
#: Wall time grows roughly with ``seconds ** 0.56``: a second of audio costs
#: about a third as much in a 36 s utterance as in a 3 s one (measured).
LENGTH_EXPONENT = 0.56
#: Everything shorter than this shares one bucket.
SHORTEST_BUCKET_S = 0.5

STATE_OK = "ok"
STATE_SLOW = "slow"
CAUSE_VRAM_FULL = "vram_full"
CAUSE_EVICTED = "evicted"

OFF_ENV = "YWK_GPU_PRESSURE"


class GpuMemory(NamedTuple):
    """Bytes.  ``free``/``total`` are the card's, ``reserved`` is torch's own."""

    free: int
    total: int
    reserved: int


class OsMemory(NamedTuple):
    """Dedicated GPU memory as Windows counts it, in bytes."""

    #: What this process holds.
    process: int
    #: What everybody holds on the same card; ``None`` when it could not be read.
    adapter_used: int | None


class _Sample(NamedTuple):
    audio_s: float
    wall_s: float
    seeded: bool


def enabled() -> bool:
    """On unless ``YWK_GPU_PRESSURE`` says ``0`` / ``false`` / ``off`` / ``no``."""
    raw = (os.environ.get(OFF_ENV) or "").strip().lower()
    return raw not in {"0", "false", "off", "no"}


def neutral_snapshot() -> dict[str, Any]:
    """The object of a process that has judged nothing."""
    return {
        "state": STATE_OK,
        "cause": None,
        "affected_total": 0,
        "affected_consecutive": 0,
        "slow_count": 0,
        "slow_since": None,
        "last_affected_at": None,
        "last_checked_at": None,
        "last_ratio": None,
    }


def _scaled(sample: _Sample, audio_s: float) -> float:
    """The wall time ``sample`` predicts for ``audio_s`` seconds of audio.

    Always the larger of the plausible answers: proportional going up, the
    flatter curve going down.  A wrong guess then misses a slow synthesis
    instead of inventing one.
    """
    factor = audio_s / sample.audio_s
    return sample.wall_s * (factor if factor > 1.0 else factor**LENGTH_EXPONENT)


class GpuPressureDetector:
    """Thread-safe.  ``judge`` returns the ratio of an affected synthesis, else ``None``."""

    def __init__(
        self,
        *,
        memory: Callable[[], GpuMemory | None],
        os_memory: Callable[[], OsMemory | None],
        clock: Callable[[], str],
    ) -> None:
        self._memory = memory
        self._os_memory = os_memory
        self._clock = clock
        self._lock = threading.Lock()
        #: ``profile`` (the number of sampling steps: it multiplies the cost) ->
        #: length bucket -> the most recent unaffected syntheses.
        self._baseline: dict[Any, dict[int, deque[_Sample]]] = {}
        self._status = neutral_snapshot()
        self._unaffected_run = 0

    # ---- reading --------------------------------------------------------

    def snapshot(self) -> dict[str, Any]:
        with self._lock:
            return dict(self._status)

    # ---- feeding --------------------------------------------------------

    def seed(self, wall_s: float, audio_s: float, *, profile: Any = None) -> None:
        """A warmup shot: something to compare the first real syntheses with.

        Weaker than a real one (the first shots pay one-time costs), so it goes
        away as soon as its bucket has a real one, and a shot that is itself
        slow is not taken: a server started on a full card must not learn that
        as normal.
        """
        try:
            if not _usable(wall_s, audio_s):
                return
            with self._lock:
                if self._slow_ratio(wall_s, audio_s, profile, 1) is None:
                    self._remember(_Sample(audio_s, wall_s, True), profile)
        except Exception:  # noqa: BLE001 -- see the module docstring
            logger.debug("gpu pressure: seed failed", exc_info=True)

    def judge(
        self, wall_s: float, audio_s: float, *, profile: Any = None, pieces: int = 1
    ) -> float | None:
        """Judge one finished synthesis.

        ``pieces``: how many chunks were synthesised one after another.  Four
        chunks of 9 s cost four times one 9 s chunk, not one 36 s utterance.
        """
        try:
            return self._judge(float(wall_s), float(audio_s), profile, max(1, int(pieces)))
        except Exception:  # noqa: BLE001 -- see the module docstring
            logger.debug("gpu pressure: judge failed", exc_info=True)
            return None

    def _judge(self, wall_s: float, audio_s: float, profile: Any, pieces: int) -> float | None:
        if not _usable(wall_s, audio_s):
            return None
        with self._lock:
            ratio = self._slow_ratio(wall_s, audio_s, profile, pieces)
        # The probes run outside the lock: /ywk/status must not wait for the driver.
        cause = None if ratio is None else self._pressure_cause()
        now = self._clock()
        with self._lock:
            status = self._status
            status["last_checked_at"] = now
            if ratio is None or cause is None:
                self._remember(_Sample(audio_s / pieces, wall_s / pieces, False), profile)
                status["affected_consecutive"] = 0
                self._unaffected_run += 1
                if self._unaffected_run >= OK_AFTER:
                    status["state"] = STATE_OK
                    status["slow_since"] = None
                return None
            self._unaffected_run = 0
            status["affected_total"] += 1
            status["affected_consecutive"] += 1
            status["cause"] = cause
            status["last_affected_at"] = now
            status["last_ratio"] = round(ratio, 1)
            if status["state"] != STATE_SLOW and status["affected_consecutive"] >= SLOW_AFTER:
                status["state"] = STATE_SLOW
                status["slow_count"] += 1
                status["slow_since"] = now
        return ratio

    # ---- condition 1: slow (the lock is held) ---------------------------

    def _slow_ratio(
        self, wall_s: float, audio_s: float, profile: Any, pieces: int
    ) -> float | None:
        """Wall over expected when that is slow, else ``None``."""
        expected = self._expected(audio_s / pieces, profile)
        if expected is None:
            ratio = wall_s / audio_s
            slow = ratio > NO_BASELINE_RATIO and wall_s >= NO_BASELINE_MIN_WALL_S
        else:
            ratio = wall_s / (expected * pieces)
            slow = ratio > SLOW_RATIO
        return ratio if slow else None

    def _expected(self, audio_s: float, profile: Any) -> float | None:
        buckets = self._baseline.get(profile)
        if not buckets:
            return None
        wanted = _bucket(audio_s)
        nearest = min(buckets, key=lambda bucket: (abs(bucket - wanted), bucket))
        return statistics.median(_scaled(sample, audio_s) for sample in buckets[nearest])

    def _remember(self, sample: _Sample, profile: Any) -> None:
        buckets = self._baseline.setdefault(profile, {})
        kept = buckets.setdefault(_bucket(sample.audio_s), deque(maxlen=BASELINE_SAMPLES))
        # A bucket holds seeds or real ones, never both.
        if sample.seeded and any(not old.seeded for old in kept):
            return
        if not sample.seeded and any(old.seeded for old in kept):
            kept.clear()
        kept.append(sample)

    # ---- condition 2: the card is contended -----------------------------

    def _pressure_cause(self) -> str | None:
        memory = self._memory()
        if memory is None or memory.total <= 0:
            return None
        try:
            os_memory = self._os_memory()
        except Exception:  # noqa: BLE001 -- unknown: torch's figure has to do
            os_memory = None
        free = memory.free
        if os_memory is not None and os_memory.adapter_used is not None:
            free = min(free, memory.total - os_memory.adapter_used)
        if free >= memory.total * FREE_FRACTION_MIN:
            return None
        if os_memory is not None and os_memory.process < memory.reserved - EVICTED_MARGIN_BYTES:
            return CAUSE_EVICTED
        return CAUSE_VRAM_FULL


def _usable(wall_s: float, audio_s: float) -> bool:
    return math.isfinite(wall_s) and math.isfinite(audio_s) and wall_s > 0 and audio_s > 0


def _bucket(audio_s: float) -> int:
    return math.floor(math.log2(max(audio_s, SHORTEST_BUCKET_S)))


# --------------------------------------------------------------------------
# The OS figures: \GPU Process Memory(pid_<pid>_*)\Dedicated Usage and
# \GPU Adapter Memory(*)\Dedicated Usage
# --------------------------------------------------------------------------

_PDH_FMT_LARGE = 0x00000400
_PDH_MORE_DATA = 0x800007D2
#: ``PDH_CSTATUS_VALID_DATA`` / ``PDH_CSTATUS_NEW_DATA``.
_PDH_GOOD = (0, 1)


class _CounterValue(ctypes.Structure):
    # A union of LONG / double / LONGLONG / pointers after the status; eight
    # bytes wide, so the compiler (and ctypes) pads it to an offset of eight.
    _fields_ = [("status", ctypes.c_uint32), ("large", ctypes.c_int64)]


class _CounterItem(ctypes.Structure):
    _fields_ = [("name", ctypes.c_wchar_p), ("value", _CounterValue)]


def read_os_memory(pid: int | None = None) -> OsMemory | None:
    """The two dedicated-memory figures of Windows for this process, or ``None``.

    One query opened, read once and closed: it is asked only after a synthesis
    that was slow.  Any failure is "unknown".
    """
    if sys.platform != "win32":
        return None
    try:
        return _read_os_memory(os.getpid() if pid is None else int(pid))
    except Exception:  # noqa: BLE001 -- unknown
        logger.debug("gpu pressure: the OS counters could not be read", exc_info=True)
        return None


def fold_os_memory(processes: dict[str, int], adapters: dict[str, int]) -> OsMemory | None:
    """Instance name -> bytes, folded into the two figures.

    ``pid_<pid>_luid_<high>_<low>_phys_<n>`` sits on ``luid_<high>_<low>_phys_<n>``.
    The card is the one this process holds the most on.
    """
    if not processes:
        return None
    name = max(processes, key=lambda instance: processes[instance])
    adapter = name[name.index("luid_") :].lower() if "luid_" in name else ""
    used = {key.lower(): value for key, value in adapters.items()}.get(adapter)
    return OsMemory(process=sum(processes.values()), adapter_used=used)


def _load_pdh() -> Any:
    pdh = ctypes.WinDLL("pdh")
    handle, dword, text = ctypes.c_void_p, ctypes.c_uint32, ctypes.c_wchar_p
    pdh.PdhOpenQueryW.argtypes = [text, ctypes.c_size_t, ctypes.POINTER(handle)]
    pdh.PdhAddEnglishCounterW.argtypes = [handle, text, ctypes.c_size_t, ctypes.POINTER(handle)]
    pdh.PdhCollectQueryData.argtypes = [handle]
    pdh.PdhGetFormattedCounterArrayW.argtypes = [
        handle, dword, ctypes.POINTER(dword), ctypes.POINTER(dword), ctypes.c_void_p,
    ]
    pdh.PdhCloseQuery.argtypes = [handle]
    for function in (
        pdh.PdhOpenQueryW,
        pdh.PdhAddEnglishCounterW,
        pdh.PdhCollectQueryData,
        pdh.PdhGetFormattedCounterArrayW,
        pdh.PdhCloseQuery,
    ):
        function.restype = dword
    return pdh


def _read_os_memory(pid: int) -> OsMemory | None:
    pdh = _load_pdh()
    query = ctypes.c_void_p()
    if pdh.PdhOpenQueryW(None, 0, ctypes.byref(query)) != 0:
        return None
    try:
        process = _add_counter(pdh, query, f"\\GPU Process Memory(pid_{pid}_*)\\Dedicated Usage")
        adapter = _add_counter(pdh, query, "\\GPU Adapter Memory(*)\\Dedicated Usage")
        if process is None or pdh.PdhCollectQueryData(query) != 0:
            return None
        return fold_os_memory(
            _counter_values(pdh, process),
            {} if adapter is None else _counter_values(pdh, adapter),
        )
    finally:
        pdh.PdhCloseQuery(query)


def _add_counter(pdh: Any, query: Any, path: str) -> Any:
    counter = ctypes.c_void_p()
    if pdh.PdhAddEnglishCounterW(query, path, 0, ctypes.byref(counter)) != 0:
        return None
    return counter


def _counter_values(pdh: Any, counter: Any) -> dict[str, int]:
    """Instance name -> value of one wildcard counter; empty when it has none."""
    size, count = ctypes.c_uint32(0), ctypes.c_uint32(0)
    status = pdh.PdhGetFormattedCounterArrayW(
        counter, _PDH_FMT_LARGE, ctypes.byref(size), ctypes.byref(count), None
    )
    if status != _PDH_MORE_DATA or size.value == 0:
        return {}
    # The items come first and their names after them, in one block.
    buffer = (ctypes.c_uint64 * (size.value // 8 + 1))()
    status = pdh.PdhGetFormattedCounterArrayW(
        counter, _PDH_FMT_LARGE, ctypes.byref(size), ctypes.byref(count), buffer
    )
    if status != 0:
        return {}
    items = ctypes.cast(buffer, ctypes.POINTER(_CounterItem))
    return {
        str(items[index].name): int(items[index].value.large)
        for index in range(count.value)
        if items[index].value.status in _PDH_GOOD
    }

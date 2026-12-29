"""ywk_server -- the distribution's wrapper around the upstream Irodori-TTS server.

One file.  It imports the upstream FastAPI app unmodified and adds what the
本体 (yomiwakechan2) needs but upstream does not have:

* ``GET /params``          -- the machine-readable parameter table (design §4-2)
* ``GET /ywk/status``      -- version, real device, voices, warmup (§4-3)
* ``POST``/``DELETE /ywk/warmup`` -- the 便 C warmup: one background thread fires
  the upstream synthesis function itself, no_ref ``seconds`` stages first and
  then one short shot per speaker, yielding to every real request (便 C 設計書
  §2-3).  Radeon needs it -- an unseen output/reference shape costs seconds the
  first time MIOpen meets it (research/lab/notes/40).
* ``POST``/``DELETE /ywk/voices/precompute`` -- the 裁定 65 reference-latent
  cache: the reference wav of every speaker is encoded once into
  ``<voices_dir>/latents/<ascii-stem>.pt`` and ``voices.json``'s alias is pointed
  at it, which takes ``prepare_reference`` from 0.95..1.44 s per speaker switch
  to ~11 ms (research/lab/notes/40 §6-2).  Default-on for the ``rocm-*``
  variants only; decisions.md 11 keeps the CUDA build without it.
* ``DELETE /ywk/voices/{id}/latent`` -- the road back out of that bake: the alias
  goes back on the wav and the two files are removed, so deleting a speaker is
  an API call rather than a hand edit of ``voices.json`` (contract ⑷ 4-3).
* ``GET /v1/audio/voices`` -- replaced: absolute paths dropped, 「デフォルト」
  always present and first, ``display_name`` / ``preset`` added, and a broken
  ``voices.json`` answers "0 件＋理由" instead of 500 (§4-4, contract ⑼ D-8).
  ``GET /ywk/voices`` too.
* ``POST /v1/audio/speech``-- replaced: the upstream's no-reference voice
  aliases are normalised to 「デフォルト」, three fields whose explicit ``null``
  upstream reads as "specified" are folded away, and whitelist + range +
  Literal-nesting + ``voice``/reference exclusivity checks run *before* the
  upstream handler, which is then called unchanged (§4-4, §4-5).
* ``POST``/``PUT``/``DELETE /v1/audio/voices`` -- dropped.  The distribution owns
  ``voices/`` (contract ⑷ 4-3) and the port has no api_key.
* ``POST /ywk/voices/import`` / ``GET /ywk/voices/import/{id}`` -- the 裁定 160
  inbox: the 本体 hands over a reference voice as JSON (base64 audio), the wrapper
  drops it in ``<voices_dir>/inbox`` and answers 202, and the **launcher** turns it
  into a speaker.  JSON only, ``Origin``/``Referer`` refused, 32 MiB cap -- the
  reasons the three upstream write ports were dropped all still hold, so this is
  an inbox and not a registration (contract ␷4-5).
* precision follows the device (§4-6), and a bad device string exits 2 before
  the six-to-eleven second model load instead of after it.
* **port first** (decisions.md 105): ``IRODORI_PRELOAD`` is baked ``false`` and
  ``ywk_lifespan`` starts one background thread that calls the upstream
  ``runtime_manager.get()``.  uvicorn therefore binds within a second instead of
  after the 20-70 s load, ``/health`` answers 200 from that moment, and the mark
  of "can synthesise" is ``/ywk/status.runtime.loaded``.  A load that fails
  leaves the process alive with the reason in ``runtime.error`` (§4-9).
* an error-shaping middleware so no error body carries an absolute path (§4-7),
  including the SSE ``event: error`` frames, which ride inside a 200 and would
  otherwise slip past it.

The upstream packages ``irodori_openai_tts`` and ``irodori_tts`` are never
edited; the only source change the distribution makes lives in ``patches/`` and
is applied to the *copy* under ``build/out/``.

Run it with::

    python -m ywk_server --host 127.0.0.1 --port 18088
"""

from __future__ import annotations

import argparse
import asyncio
import base64
import binascii
import concurrent.futures
import hashlib
import json
import logging
import math
import os
import re
import sys
import threading
import time
import uuid
from contextlib import asynccontextmanager
from contextvars import ContextVar
from dataclasses import dataclass
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

YWK_VERSION = "2.2.1"
UPSTREAM_IRODORI_TTS = "8224daf"
UPSTREAM_SERVER = "841fb7c"

logger = logging.getLogger("ywk_server")

# --------------------------------------------------------------------------
# 0. stdout/stderr that cannot fail a request (2026-12-22 の事故)
#
# The launcher reads this process's stdout and stderr through two pipes.  When
# the launcher dies those pipes lose their reader, and on Windows every write
# to them raises ``OSError: [Errno 22] Invalid argument``.  ``logging`` swallows
# that, so every GET kept answering 200 -- but ``silentcipher`` (third party,
# never edited) calls a bare ``print()`` twice per synthesis, so every
# ``POST /v1/audio/speech`` became a 500 while ``/health`` and ``/ywk/status``
# said the server was fine.  The launcher now takes the server down with it
# (a job object, plus ``YWK_PARENT_PID`` below); this is the second guard: a
# line we cannot write is dropped, never raised.
#
# Installed only on the ``python -m ywk_server`` road, and before the upstream
# and torch imports further down, so their import-time prints are covered too.
# Importing the module (the contract tests) leaves ``sys.stdout`` alone.
# --------------------------------------------------------------------------

#: Lines dropped because the stream would not take them (tests read this).
_stdio_dropped = 0


class _TolerantStream:
    """A text stream whose ``write``/``flush`` never raise ``OSError``.

    ``ValueError`` is the other shape of the same failure ("I/O operation on
    closed file").  Everything else is the wrapped stream's own.
    """

    def __init__(self, inner: Any) -> None:
        self._inner = inner

    def write(self, text: str) -> int:
        global _stdio_dropped
        try:
            return self._inner.write(text)
        except (OSError, ValueError):
            _stdio_dropped += 1
            return len(text)

    def writelines(self, lines: Any) -> None:
        for line in lines:
            self.write(line)

    def flush(self) -> None:
        try:
            self._inner.flush()
        except (OSError, ValueError):
            pass

    def __getattr__(self, name: str) -> Any:
        return getattr(self._inner, name)


def install_stdio_guard() -> None:
    """Wrap ``sys.stdout`` and ``sys.stderr`` once.  ``None`` stays ``None``."""
    for name in ("stdout", "stderr"):
        stream = getattr(sys, name, None)
        if stream is None or isinstance(stream, _TolerantStream):
            continue
        setattr(sys, name, _TolerantStream(stream))


# --------------------------------------------------------------------------
# 0b. the parent watch (裁定 2026-12-23「親の見張りを足す」)
#
# The launcher puts this process in a job object that dies with it.  This is
# the second guard, for a machine where that assignment failed: the launcher
# hands over its pid in ``YWK_PARENT_PID``, and one daemon thread waits on that
# process.  When it is gone, so are we -- a server nobody is reading from is the
# 2026-12-22 accident (alive on the port, every synthesis a 500).  No env, no
# watch: a server started by hand lives as long as its console does.
#
# The handle is opened here, before the torch import: that import takes
# seconds, and a launcher that dies inside them would leave a pid that names
# nobody -- or, worse, somebody else.  Hence the second check: a "parent" that
# was created *after* this process is a reused pid, and the launcher is gone.
# --------------------------------------------------------------------------

#: Exit code of "the launcher is gone" (2 = precheck, 3 = upstream startup).
PARENT_GONE_EXIT = 4

_SYNCHRONIZE = 0x00100000
_PROCESS_QUERY_LIMITED_INFORMATION = 0x1000
_ERROR_INVALID_PARAMETER = 87


def _watch_note(message: str) -> None:
    try:
        sys.stderr.write(f"ywk_server: {message}\n")
        sys.stderr.flush()
    except (OSError, ValueError):
        pass


def parent_pid_from_env() -> int | None:
    raw = (os.environ.get("YWK_PARENT_PID") or "").strip()
    if not raw.isdigit():
        return None
    pid = int(raw)
    return pid if pid > 0 else None


def control_port_from_env() -> int | None:
    """契約 ⑽: the port the launcher's control endpoint really opened.

    The launcher owns that endpoint (18089); this process only repeats what it
    was told in ``YWK_CONTROL_PORT``.  Unset, empty or not a port -> ``None``,
    which the app reads as "this build has the control endpoint but it is not
    open this run".  An instance without the field at all is an older build.
    """
    raw = (os.environ.get("YWK_CONTROL_PORT") or "").strip()
    if not raw.isdigit():
        return None
    port = int(raw)
    return port if 0 < port < 65536 else None


def gpu_id_from_env() -> str | None:
    """契約 ⑽ 10-3: the launcher's id for the GPU it started this process on.

    Opaque here: the launcher builds it, the app hands it back to the launcher.
    Bounded and single-line so an odd environment cannot put a path or a page
    of text into ``/ywk/status``.
    """
    raw = (os.environ.get("YWK_GPU_ID") or "").strip()
    if not raw or len(raw) > 128 or any(ord(ch) < 0x20 for ch in raw):
        return None
    return raw


def _exit_because_parent_is_gone(pid: int) -> None:
    # ``sys.exit`` in a thread would only end the thread, and uvicorn's graceful
    # shutdown waits on requests nobody is going to read.  The OS returns the
    # VRAM.  ``finally``: nothing the note does may keep this process alive.
    try:
        _watch_note(f"the launcher (pid {pid}) is gone; exiting")
    finally:
        os._exit(PARENT_GONE_EXIT)


def _process_created_at(kernel32: Any, handle: Any) -> int | None:
    """Creation time of a process as one integer (100 ns ticks), or ``None``."""
    import ctypes  # noqa: PLC0415
    from ctypes import wintypes  # noqa: PLC0415

    created, exited, kernel, user = (wintypes.FILETIME() for _ in range(4))
    if not kernel32.GetProcessTimes(
        handle, ctypes.byref(created), ctypes.byref(exited), ctypes.byref(kernel), ctypes.byref(user)
    ):
        return None
    return (created.dwHighDateTime << 32) | created.dwLowDateTime


def start_parent_watch(
    pid: int | None = None, on_gone: Any = None, *, check_reuse: bool = True
) -> threading.Thread | None:
    """Wait on the launcher; call ``on_gone(pid)`` when it is gone.

    Returns the watching thread, or ``None`` when there is nothing to watch (no
    pid, not Windows, or the process could not be opened for a reason other
    than "no such process").  ``on_gone`` is the test seam; the default exits.
    ``check_reuse`` is the pid-reuse check described above -- a test whose
    "parent" is its own child has to turn it off.
    """
    if pid is None:
        pid = parent_pid_from_env()
    if pid is None or sys.platform != "win32":
        return None
    on_gone = on_gone or _exit_because_parent_is_gone

    import ctypes  # noqa: PLC0415
    from ctypes import wintypes  # noqa: PLC0415

    kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel32.OpenProcess.restype = wintypes.HANDLE
    kernel32.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
    kernel32.WaitForSingleObject.restype = wintypes.DWORD
    kernel32.WaitForSingleObject.argtypes = [wintypes.HANDLE, wintypes.DWORD]
    kernel32.CloseHandle.argtypes = [wintypes.HANDLE]
    kernel32.GetCurrentProcess.restype = wintypes.HANDLE
    kernel32.GetProcessTimes.argtypes = [wintypes.HANDLE] + [ctypes.POINTER(wintypes.FILETIME)] * 4
    kernel32.GetProcessTimes.restype = wintypes.BOOL

    handle = kernel32.OpenProcess(_SYNCHRONIZE | _PROCESS_QUERY_LIMITED_INFORMATION, False, pid)
    if not handle:
        if ctypes.get_last_error() != _ERROR_INVALID_PARAMETER:
            _watch_note(f"could not watch the launcher (pid {pid}); the job object is the only guard")
            return None
    elif check_reuse:
        parent_born = _process_created_at(kernel32, handle)
        own_born = _process_created_at(kernel32, kernel32.GetCurrentProcess())
        if parent_born is not None and own_born is not None and parent_born > own_born:
            # Born after us: not our parent.  The launcher died and its pid was reused.
            kernel32.CloseHandle(handle)
            handle = None

    def watch() -> None:
        if handle:
            try:
                result = kernel32.WaitForSingleObject(handle, 0xFFFFFFFF)
            finally:
                kernel32.CloseHandle(handle)
            if result != 0:  # WAIT_OBJECT_0
                return
        # No handle: the pid named no process (or not ours) -- the launcher died first.
        on_gone(pid)

    thread = threading.Thread(target=watch, name="ywk-parent-watch", daemon=True)
    thread.start()
    return thread


if __name__ == "__main__":
    install_stdio_guard()
    start_parent_watch()

# --------------------------------------------------------------------------
# 1. env defaults -- MUST run before the upstream package is imported.
#    ``irodori_openai_tts.config.get_settings`` is ``lru_cache``'d and
#    ``app.py`` calls it at module import time, so anything set afterwards is
#    ignored.  ``setdefault`` throughout: the launcher's env always wins.
# --------------------------------------------------------------------------


def _data_dir() -> Path:
    """Per-user data root (first-run downloads land here; see design §2)."""
    override = os.environ.get("YWK_DATA_DIR")
    if override:
        return Path(override)
    local = os.environ.get("LOCALAPPDATA")
    if local:
        return Path(local) / "irodori-tts-ywk"
    return Path.home() / ".irodori-tts-ywk"


def apply_env_defaults() -> None:
    # ``ywk_params`` is pure stdlib (no upstream import), so reading the one
    # constant here cannot freeze ``get_settings`` early.
    from ywk_params import DEFAULT_VOICE_ID as _DEFAULT_VOICE_ID  # noqa: PLC0415

    data = _data_dir()
    voices = data / "voices"
    models = data / "models"

    defaults = {
        "IRODORI_HOST": "127.0.0.1",
        "IRODORI_PORT": "18088",
        "IRODORI_HF_CHECKPOINT": "Aratako/Irodori-TTS-v4.1-Small",
        # decisions.md 105 (便 G「ポート先行」) overturns the ``preload=true`` of
        # decisions.md 7.  ``true`` made the upstream ``startup()`` load the model
        # *inside* the lifespan, i.e. **before uvicorn binds**, so nothing answered
        # on the port for 20-70 s.  ``false`` lets the lifespan yield at once -- the
        # port opens in well under 3 s -- and ``ywk_lifespan`` starts one background
        # thread that calls ``runtime_manager.get()`` itself (§4-9).  The mark of
        # "can synthesise" moves from "the port answers" to
        # ``/ywk/status.runtime.loaded``, which is what the 本体 and the launcher
        # already read (contract ⑵).
        "IRODORI_PRELOAD": "false",
        "IRODORI_EMPTY_CACHE_INTERVAL": "0",
        "IRODORI_ALLOW_NO_REF_VOICE": "false",
        # decisions.md 45.  ``/params`` reports ``request.voice`` with
        # ``default: "デフォルト"`` (design §4-2 ⑵ forbids a null default on an
        # exposed field), so a request that omits ``voice`` must not become the
        # upstream's 400 ("No voice was provided and IRODORI_DEFAULT_VOICE is
        # not set." -- voices.py:75-79).  Baking the same id here makes the
        # advertised default true; ``resolve_default_voice`` then folds it into
        # the reference-free request the alias stands for when ``voices.json``
        # cannot resolve it.  ``setdefault``: the launcher can still override.
        "IRODORI_DEFAULT_VOICE": _DEFAULT_VOICE_ID,
        "IRODORI_DEFAULT_NUM_STEPS": "40",
        "IRODORI_DEFAULT_RESPONSE_FORMAT": "wav",
        "IRODORI_VOICES_DIR": str(voices),
        "IRODORI_VOICE_ALIASES_FILE": str(voices / "voices.json"),
        "IRODORI_MODEL_DEVICE": "auto",
        "IRODORI_CODEC_DEVICE": "auto",
        "HF_HOME": str(models),
        # These four only bite a *child* interpreter; the launcher and the
        # ._pth set them for this one.  Kept here so a hand-started
        # ``python -m ywk_server`` still hands them down.
        "PYTHONUTF8": "1",
        "PYTHONDONTWRITEBYTECODE": "1",
        "PYTHONUNBUFFERED": "1",
    }
    for key, value in defaults.items():
        os.environ.setdefault(key, value)


_DEVICE_RE = re.compile(r"^(cpu|auto|cuda(:\d+)?)$")


def _die(message: str, code: int = 2) -> None:
    sys.stderr.write(f"ywk_server: {message}\n")
    sys.stderr.flush()
    raise SystemExit(code)


#: What the launcher built this runtime from: ``cuda`` (the default, decisions.md
#: 4), ``cpu``, or ``rocm-<arch>`` -- ``rocm-gfx1151`` is the one variant the
#: distribution has a machine for (decisions.md 5).  Read as a *name*, never as a
#: capability: what actually loaded is ``/ywk/status.device.actual``.
DEFAULT_VARIANT = "cuda"

_FP32_SPELLINGS = frozenset({"fp32", "float32", "f32"})


def current_variant() -> str:
    value = str(os.environ.get("YWK_VARIANT", "") or "").strip()
    return value or DEFAULT_VARIANT


def variant_is_rocm(variant: str | None = None) -> bool:
    name = current_variant() if variant is None else str(variant)
    return name.strip().lower().startswith("rocm")


def current_model_family() -> str:
    """``"v4"`` / ``"v5"`` for the configured variant (``ywk_params.model_family``).

    Usable from the first line of start-up on: ``ywk_params`` imports neither
    torch nor the upstream.
    """
    from ywk_params import model_family  # noqa: PLC0415

    return model_family(current_variant())


def _torch_or_none() -> Any:
    """``torch``, or ``None`` where this process has no use for it.

    The v5 family runs in a child process and its runtime ships without torch.
    The family is asked *first*, on purpose: a stand-in ``torch`` may sit in
    ``sys.modules`` there so that the upstream package imports, and a stand-in
    must never be reported as the real thing.
    """
    from ywk_params import FAMILY_V5  # noqa: PLC0415

    if current_model_family() == FAMILY_V5:
        return None
    try:
        import torch  # noqa: PLC0415
    except ImportError:
        return None
    return torch


def apply_variant_defaults() -> dict[str, str]:
    """The Radeon variant's two rules.  Runs **before** the upstream import.

    ⑴ **bf16 is fixed** (decisions.md 5・36).  fp32 on this chip is not merely
    slower: the same shot measured 32.1 s against bf16's 2.84 s, because MIOpen
    falls back to a zero-workspace solver whose decode is slower than the CPU's
    (``research/lab/notes/40-rocm-warmup.md`` §8).  Rather than serve that, the
    wrapper exits 2 with one line -- *before* ``irodori_openai_tts`` is imported,
    i.e. before the model load, exactly like the device check below.
    ``IRODORI_MODEL_DEVICE=cpu`` is still allowed and still means fp32: the
    upstream rejects bf16 on cpu outright (inference_runtime.py:304-312).

    ⑵ **MIOpen's two databases live under ``YWK_DATA_DIR``** so the first-run
    penalty is paid once per machine instead of once per process
    (``40-rocm-warmup.md`` §5: a cold db costs 11.2 s on a shot that costs 2.5 s
    warm, and the effect survives process restarts).  The names were read out of
    ``MIOpen.dll`` itself (§5-2), not guessed.  ``setdefault``: the launcher wins.

    Returns the variant and the two paths, for the banner and the tests.
    """
    variant = current_variant()
    if not variant_is_rocm(variant):
        return {"variant": variant}

    for role, device_env, precision_env in (
        ("model", "IRODORI_MODEL_DEVICE", "IRODORI_MODEL_PRECISION"),
        ("codec", "IRODORI_CODEC_DEVICE", "IRODORI_CODEC_PRECISION"),
    ):
        device = str(os.environ.get(device_env, "auto")).strip().lower()
        precision = str(os.environ.get(precision_env, "")).strip().lower()
        if (
            role == "model"
            and precision in _FP32_SPELLINGS
            and str(os.environ.get("YWK_ROCM_FP32_MODEL", "")).strip() == "1"
            and str(os.environ.get("IRODORI_CODEC_DEVICE", "auto")).strip().lower() == "cpu"
        ):
            # The older Radeon generations (RX 6000 / RX 5700, experimental): the model runs in
            # fp32 because bf16 is reported to crash there, and the decode -- the part whose fp32
            # path measured 11x slower on gfx1151 -- sits on the CPU, so that path is never taken.
            continue
        if precision in _FP32_SPELLINGS and device != "cpu":
            _die(
                f"{precision_env}={precision} is not supported on variant "
                f"{variant}: the Radeon build is fixed to bf16 (decisions.md 5/36; "
                f"fp32 measured 32.1s against bf16 2.84s on gfx1151). "
                f"Unset {precision_env} or set {device_env}=cpu."
            )

    miopen = _data_dir() / "miopen"
    paths = {"MIOPEN_USER_DB_PATH": miopen / "db", "MIOPEN_CUSTOM_CACHE_DIR": miopen / "cache"}
    for name, path in paths.items():
        os.environ.setdefault(name, str(path))
        try:
            Path(os.environ[name]).mkdir(parents=True, exist_ok=True)
        except OSError as exc:  # noqa: PERF203 -- diagnostics only; MIOpen falls back
            sys.stderr.write(f"ywk_server: could not create {name}: {exc}\n")

    return {
        "variant": variant,
        "miopen_db": os.environ["MIOPEN_USER_DB_PATH"],
        "miopen_cache": os.environ["MIOPEN_CUSTOM_CACHE_DIR"],
    }


def resolve_devices_and_precision() -> dict[str, str]:
    """Validate the device env and fold precision into it (design §4-6).

    * ``IRODORI_MODEL_DEVICE`` / ``IRODORI_CODEC_DEVICE`` must match
      ``^(cpu|auto|cuda(:\\d+)?)$``.
    * ``cuda`` with ``torch.cuda.is_available()`` false exits 2 *here* rather
      than letting the upstream loader fail six to eleven seconds in -- and it
      stops the silent fp32-on-CPU fallback the survey warned about.
    * ``cuda:N`` outside ``torch.cuda.device_count()`` exits 2 the same way.
    * ``IRODORI_MODEL_PRECISION`` / ``IRODORI_CODEC_PRECISION`` are set only
      when unset: ``bf16`` on cuda, ``fp32`` on cpu.  ``resolve_runtime_dtype``
      rejects bf16 on cpu outright (inference_runtime.py:304-312), so guessing
      wrong is a hard failure, not a slow one.
    """
    import torch  # noqa: PLC0415 -- deliberately after the env defaults

    cuda_available = bool(torch.cuda.is_available())
    device_count = torch.cuda.device_count() if cuda_available else 0

    effective: dict[str, str] = {}
    for role, env_name in (("model", "IRODORI_MODEL_DEVICE"), ("codec", "IRODORI_CODEC_DEVICE")):
        raw = str(os.environ.get(env_name, "auto")).strip().lower()
        if _DEVICE_RE.fullmatch(raw) is None:
            _die(
                f"{env_name}={raw!r} is not supported. Use cpu, auto, cuda or cuda:<index>."
            )
        if raw == "auto":
            resolved = "cuda" if cuda_available else "cpu"
        else:
            resolved = raw
        if resolved.startswith("cuda"):
            if not cuda_available:
                _die(
                    f"{env_name}={raw!r} but torch.cuda.is_available() is False "
                    f"(torch {torch.__version__}). Install the CUDA runtime variant "
                    f"or set {env_name}=cpu."
                )
            if ":" in resolved:
                index = int(resolved.split(":", 1)[1])
                if index >= device_count:
                    _die(
                        f"{env_name}={raw!r} but torch.cuda.device_count() is "
                        f"{device_count}. Valid indices are 0..{device_count - 1}."
                    )
        effective[role] = resolved

    for role, env_name in (
        ("model", "IRODORI_MODEL_PRECISION"),
        ("codec", "IRODORI_CODEC_PRECISION"),
    ):
        want = "bf16" if effective[role].startswith("cuda") else "fp32"
        os.environ.setdefault(env_name, want)

    _warn_if_rocm_torch_is_untagged(torch)
    return effective


def _warn_if_rocm_torch_is_untagged(torch: Any) -> str | None:
    """``YWK_VARIANT`` is a label, not a capability -- say so when they disagree.

    ``apply_variant_defaults`` keys both Radeon guards off that label, so a
    Radeon machine started **without** it (the default is ``cuda``) silently
    loses ⑴ the fp32 exit 2 -- the 32.1 s/shot setting decisions.md 5/36 forbade
    goes straight through -- and ⑵ the MIOpen redirection, whose db then lands
    in ``~/.miopen`` instead of ``YWK_DATA_DIR`` (C-7, and the uninstaller's
    sweep misses it).  Both were measured on this machine by the 是正席.

    This runs *after* torch is imported, which is too late to fix either: the
    MIOpen env has to be in place before that import, and the precision has
    already been folded in.  So it warns rather than repairs -- and it leaves
    ``/ywk/status.variant`` alone, which contract ⑹ says echoes the env
    verbatim.  Reporting and behaviour stay separate.
    """
    hip = getattr(getattr(torch, "version", None), "hip", None)
    if not hip or variant_is_rocm():
        return None
    arch = ""
    try:
        if torch.cuda.is_available() and torch.cuda.device_count() > 0:
            arch = str(getattr(torch.cuda.get_device_properties(0), "gcnArchName", "") or "")
    except Exception:  # noqa: BLE001 -- a diagnostic line must never be the failure
        arch = ""
    line = (
        f"ywk_server: torch is a ROCm build (hip={hip}"
        f"{' gcn=' + arch if arch else ''}) but YWK_VARIANT={current_variant()}: "
        f"the bf16 guard (decisions.md 5/36) and the MIOpen db redirection are off. "
        f"Set YWK_VARIANT=rocm-<gfx> to turn them on."
    )
    sys.stderr.write(line + "\n")
    sys.stderr.flush()
    return line


def _gpu_memory_limit_bytes() -> int | None:
    """``YWK_GPU_MEMORY_LIMIT_MIB`` (the launcher's 設定「GPU メモリの上限」, 裁定 160) in bytes.

    Unset, empty or ``0`` means *no limit*.  Anything that is not a positive
    integer is reported once on stderr and treated as *no limit* -- a typo in a
    hand-edited settings.json must not stop the server.
    """
    raw = str(os.environ.get("YWK_GPU_MEMORY_LIMIT_MIB", "") or "").strip()
    if not raw:
        return None
    try:
        mib = int(raw)
    except ValueError:
        sys.stderr.write(f"ywk_server: YWK_GPU_MEMORY_LIMIT_MIB={raw!r} is not an integer; no limit applied\n")
        return None
    if mib <= 0:
        return None
    return mib * 1024 * 1024


#: The fraction handed to ``torch.cuda.set_per_process_memory_fraction`` on CUDA when no limit
#: is configured (裁定 160・検分の是正 3).  torch treats **exactly 1.0 as "no cap"** and clears
#: ``allowed_memory_maximum`` -- and ``garbage_collect_cached_blocks`` is gated on that cap
#: existing -- so 1.0 silently switched the collector OFF.  0.99 arms it and leaves 1 % of the
#: card that torch will not take (WDDM oversubscription is slower than an OOM anyway).
ALLOCATOR_FRACTION_NO_LIMIT = 0.99

#: How many threads the upstream's ``run_in_executor(None, …)`` may use (裁定 160・検分の是正 2).
EXECUTOR_WORKERS_ENV = "YWK_EXECUTOR_WORKERS"
DEFAULT_EXECUTOR_WORKERS = 2


def executor_workers() -> int:
    """``YWK_EXECUTOR_WORKERS`` clamped to 1..8; unset or unreadable → 2."""
    raw = str(os.environ.get(EXECUTOR_WORKERS_ENV, "") or "").strip()
    try:
        value = int(raw) if raw else DEFAULT_EXECUTOR_WORKERS
    except ValueError:
        value = DEFAULT_EXECUTOR_WORKERS
    return max(1, min(8, value))


def bounded_executor() -> concurrent.futures.ThreadPoolExecutor:
    """The executor the server loop hands to the upstream's synthesis (裁定 160・検分の是正 2).

    The upstream runs every synthesis through ``loop.run_in_executor(None, …)``
    (app.py:471), i.e. asyncio's *default* ``ThreadPoolExecutor`` whose pool grows
    to ``min(32, cpu_count + 4)`` threads.  torch keeps **one BLAS handle per
    thread**, and each handle owns a workspace taken from the caching allocator
    and never returned: **76 MiB on ROCm (hipBLASLt)**, about **8 MiB on CUDA
    (cuBLAS)**.  Every new pool thread that touches the GPU therefore adds one
    workspace to ``memory_allocated`` for the life of the process.  Measured
    2026-09-24: on this machine ``allocated`` climbed 1,930 → 2,158 MiB in +76 MiB
    steps and sat exactly 76 MiB above the bytes visible from Python; on the RTX
    3090 seat a 240-shot soak crept +193 MiB in +8/+9 MiB steps with the output
    lengths repeating (so it was not a per-length cache).  Worst case with the
    default pool on a 32-thread Radeon machine is 32 × 76 MiB ≈ 2.4 GiB.

    Two workers are enough: the upstream serialises synthesis on its own
    semaphore (``max_concurrent_synthesis`` = 1), and the warmup / precompute /
    loader threads are the wrapper's own, not pool threads.  ``YWK_EXECUTOR_WORKERS``
    (1..8) is the escape hatch; there is no launcher setting for it.
    """
    return concurrent.futures.ThreadPoolExecutor(
        max_workers=executor_workers(), thread_name_prefix="ywk-executor"
    )


def apply_allocator_defaults(effective: dict[str, str]) -> dict[str, Any]:
    """Stop torch from emptying its own cache behind our back, and apply the
    optional GPU memory limit (decisions.md 160).

    ⑴ PyTorch's MIOpen convolution path calls ``emptyCache()`` after every
    *first-seen* convolution shape (``aten/src/ATen/native/miopen/Conv_miopen.cpp``,
    ``findAlgorithm``; gated only by ``_cudnn_get_conv_benchmark_empty_cache()``,
    which defaults to True and is **not** tied to ``cudnn.benchmark``).  Every
    new output length is a new shape for the decoder and for the watermark, so a
    serving process drops its whole idle pool many times an hour.  On Windows
    ROCm the runtime then keeps those freed blocks in a per-process cache that
    only serves a request of exactly the same size, and the OS-side footprint
    (the launcher's meter) climbs to 13-15 GiB -- the growth ``docs/radeon.md``
    §7-7 and decisions.md 110 recorded without a cause.  Measured 2026-09-24 on
    gfx1151 through ``torch.cuda.memory_stats``: ``num_device_free`` rises only
    on shots with a new length, ``num_alloc_retries`` stays 0.

    On CUDA the same call sits behind ``cudnn.benchmark=True`` (``Conv_v8.cpp``),
    which the upstream never turns on, so the flag is a no-op there.  It is set
    on both so the rule is one sentence: *the wrapper never lets torch empty its
    cache implicitly*.  Explicit releases stay where they were,
    ``IRODORI_EMPTY_CACHE_INTERVAL`` (設定 › 詳細).

    With this flag off plus the launcher's ``GPU_RESOURCE_CACHE_SIZE=0`` and
    ``expandable_segments`` (``ServerEnvironment.Build``), the OS-side footprint
    on this machine sits at 4.25-4.69 GiB over 24 shots including a 23.5 s
    output, and per-shot latency is unchanged (0.85 / 1.76 / 3.96 s for 3.6 /
    11.5 / 23.5 s of audio against 0.83 / 1.77 / 4.0 s shipped in v2.0.6).

    ⑵ ``YWK_GPU_MEMORY_LIMIT_MIB`` (the launcher's 設定「GPU メモリの上限」・0 or
    unset = no limit) becomes ``torch.cuda.set_per_process_memory_fraction`` on
    every cuda device in ``effective`` -- the fraction is limit / that device's
    ``total_memory``, capped at 1.0.  The launcher pairs it with
    ``garbage_collection_threshold:0.8`` in the allocator config, which torch
    honours only once a fraction is set: above 80 % of the limit the allocator
    frees idle cached blocks before it would fail.  A shot that genuinely needs
    more than the limit fails with the upstream's OOM error (contract ⑶ 3-3),
    which is what the settings note warns about.  The limit is echoed as
    ``/ywk/status.memory.limit`` (bytes) for clients and diagnostics (the
    launcher's meter does not draw it).

    ⑶ 検分の是正 (2026-09-24): the RTX build pins torch 2.10, whose Windows
    build refuses ``expandable_segments`` (``PYTORCH_C10_DRIVER_API_SUPPORTED`` is
    defined only off Windows; torch 2.13 added a ROCm>=7 branch, which is why the
    Radeon build can use it).  The launcher therefore gives CUDA
    ``garbage_collection_threshold:0.6`` instead, and this function sets
    ``set_per_process_memory_fraction(0.99)`` on CUDA when no limit is configured
    so that the collector is active at all (torch runs it only with a cap set, and
    exactly 1.0 means *no cap* -- the release review caught 1.0 disabling it).
    Unmeasured on an RTX machine as of v2.0.7.

    Runs after ``resolve_devices_and_precision`` (torch is imported by then) and
    before the upstream import (nothing has touched the allocator yet).  CPU-only
    runs skip everything.  The private setter is looked up with ``getattr``: a
    torch without it keeps the old behaviour and says so in the banner.
    """
    if not any(str(device).startswith("cuda") for device in effective.values()):
        return {}
    import torch  # noqa: PLC0415 -- already imported by resolve_devices_and_precision

    flags: dict[str, Any] = {}
    setter = getattr(getattr(torch, "_C", None), "_cudnn_set_conv_benchmark_empty_cache", None)
    if setter is None:
        flags["conv_empty_cache"] = "unavailable"
    else:
        try:
            setter(False)
            flags["conv_empty_cache"] = "off"
        except Exception as exc:  # noqa: BLE001 -- a tuning flag must never stop the server
            sys.stderr.write(f"ywk_server: could not turn off conv_benchmark_empty_cache: {exc}\n")
            flags["conv_empty_cache"] = "error"

    limit = _gpu_memory_limit_bytes()
    if not torch.cuda.is_available():
        if limit is not None:
            flags["gpu_memory_limit"] = "unavailable"
        return flags
    indices: list[int] = []
    for device in effective.values():
        name = str(device)
        if not name.startswith("cuda"):
            continue
        index = int(name.split(":", 1)[1]) if ":" in name else torch.cuda.current_device()
        if index not in indices:
            indices.append(index)
    try:
        if limit is None:
            # 検分の是正 (裁定 160): the CUDA build (torch 2.10 on Windows) cannot use
            # expandable_segments, so the launcher hands it garbage_collection_threshold
            # instead -- which torch honours only once a cap is set.  NOT 1.0: torch
            # reads exactly 1.0 as "no cap" and the collector stays off (検分の是正 3);
            # 0.99 arms it.  ROCm keeps expandable segments and needs nothing here.
            if getattr(torch.version, "cuda", None):
                for index in indices:
                    torch.cuda.set_per_process_memory_fraction(ALLOCATOR_FRACTION_NO_LIMIT, index)
                flags["allocator_gc"] = "on"
                flags["allocator_fraction"] = ALLOCATOR_FRACTION_NO_LIMIT
            return flags
        for index in indices:
            total = int(torch.cuda.get_device_properties(index).total_memory)
            # never exactly 1.0 (see ALLOCATOR_FRACTION_NO_LIMIT): a limit at or above the card
            # still arms the cap and the collector instead of silently clearing both.
            fraction = min(ALLOCATOR_FRACTION_NO_LIMIT, limit / total) if total > 0 else ALLOCATOR_FRACTION_NO_LIMIT
            torch.cuda.set_per_process_memory_fraction(fraction, index)
        flags["gpu_memory_limit"] = "on"
        flags["gpu_memory_limit_bytes"] = int(limit)
        flags["allocator_fraction"] = fraction
        if getattr(torch.version, "cuda", None):
            flags["allocator_gc"] = "on"  # the 0.8 threshold is active once the fraction is set (RTX 席の指摘)
    except Exception as exc:  # noqa: BLE001 -- report, do not stop
        sys.stderr.write(f"ywk_server: could not apply the allocator settings: {exc}\n")
        flags["gpu_memory_limit" if limit is not None else "allocator_gc"] = "error"
    return flags

apply_env_defaults()
VARIANT_ENV = apply_variant_defaults()


def install_cpu_backend() -> Any:
    """The v5 family runs in a child process and without torch (docs/design/cpu-fast.md §2).

    Chosen here and nowhere later: everything below this line imports torch,
    the upstream package included.  A missing executable or model file ends in
    exit code 2 and one line, like a bad device setting.  Returns ``None`` for
    every other variant.
    """
    from ywk_params import FAMILY_V5 as _FAMILY_V5  # noqa: PLC0415

    if current_model_family() != _FAMILY_V5:
        return None
    import ywk_cpu_backend  # noqa: PLC0415

    try:
        backend = ywk_cpu_backend.install(os.environ)
    except ywk_cpu_backend.ConfigError as exc:
        _die(str(exc))
    # Not ``setdefault``: "auto" is already in there, and only one answer is true.
    os.environ.update(backend.environment())
    return backend


CPU_BACKEND = install_cpu_backend()
if CPU_BACKEND is None:
    EFFECTIVE_DEVICES = resolve_devices_and_precision()
    ALLOCATOR_FLAGS = apply_allocator_defaults(EFFECTIVE_DEVICES)
else:
    EFFECTIVE_DEVICES = {"model": "cpu", "codec": "cpu"}
    ALLOCATOR_FLAGS = {}

# --------------------------------------------------------------------------
# 2. upstream import (settings freeze here)
# --------------------------------------------------------------------------

from fastapi import HTTPException, Request  # noqa: E402
from fastapi.exceptions import RequestValidationError  # noqa: E402
from fastapi.responses import JSONResponse, Response, StreamingResponse  # noqa: E402
from fastapi.routing import APIRoute  # noqa: E402
from pydantic import ValidationError  # noqa: E402

from irodori_openai_tts import app as upstream  # noqa: E402

#: The extensions the upstream's own ``voices_dir`` scan accepts (voices.py:11-20).
#: Read, never written: the recovery road in ``_recovered_wav_sources`` has to
#: look for exactly the files that scan would have turned into a speaker.
from irodori_openai_tts.voices import VOICE_EXTENSIONS  # noqa: E402

#: The upstream's own text normalizer (``irodori_tts/text_normalization.py``),
#: used for one question only: "would this chunk be empty by the time the
#: runtime sees it?" (decisions.md 165 Q2).  Read, never changed.
from irodori_tts.text_normalization import normalize_text as _upstream_normalize_text  # noqa: E402

import ywk_dictionary  # noqa: E402
import ywk_emoji  # noqa: E402
import ywk_emoji_tags  # noqa: E402
import ywk_gpu_pressure  # noqa: E402
import ywk_params  # noqa: E402
from ywk_params import (  # noqa: E402
    CAPTION_PAIR,
    DEFAULT_VOICE_ID,
    EMPTY_STRING_MEANS_UNSET,
    EXPLICIT_NULL_WINS,
    FAMILY_V5,
    IRODORI_KEYS,
    LITERAL_NESTED_ONLY,
    NO_REF_VOICE_IDS,
    REFERENCE_KEYS,
    RESPONSE_FORMATS,
    TOP_LEVEL_KEYS,
    UNSUPPORTED_ON_V5,
)

if CPU_BACKEND is not None:
    CPU_BACKEND.bind_upstream(upstream)

app = upstream.app
settings = upstream.settings

#: Set when the wrapper itself saw the runtime fail to load.  The upstream
#: ``RuntimeManager`` keeps no error field.
#:
#: Two writers, one meaning (decisions.md 105 ⑴): the background loader
#: (``_load_runtime_body``) and the lazy path a speech request takes **while the
#: runtime is still not loaded**.  Under ``preload=false`` a failed load no
#: longer aborts the lifespan -- **the process stays alive** so that the 本体 and
#: the launcher can read the reason out of ``/ywk/status.runtime.error`` while
#: ``/health`` still answers 200.
#:
#: 是正・便 G: the meaning is **exactly** "the model did not load".  Since 裁定
#: 105 ⑷ the launcher turns a non-null ``runtime.error`` into the terminal
#: ``Failed``, so a synthesis 5xx on a loaded individual must never write here
#: (see ``_create_speech``), and ``ywk_status`` only exports it when the runtime
#: is neither loaded nor loading -- the two triples the contract names.
_runtime_error: str | None = None


# --------------------------------------------------------------------------
# 3. error shaping
# --------------------------------------------------------------------------

#: ``research/lab/notes/37-handoff-contract.md`` §2-5 item 4 asks for error
#: bodies of at most 512 bytes.  Cap the message in *bytes*, not characters:
#: 400 Japanese characters would be 1,200 bytes.
_MESSAGE_LIMIT_BYTES = 300

# ``C:\dir\file`` / ``C:/dir/file`` / ``C:\\dir\\file`` and the usual POSIX
# roots.  Three things this has to survive, all of them observed:
#
# * the upstream raises ``KeyError`` and the server stringifies it, so the
#   message reaches us as the *repr* of the argument -- every backslash
#   doubled.  Hence ``\\{1,2}`` and the doubled forms in ``_known_prefixes``.
# * a user directory can contain spaces (``C:\Users\Taro Yamada\...``), so a
#   path segment may not stop at whitespace: a ``[^\s]`` class leaks
#   ``Yamada`` while still passing a ``:\``/``:/`` grep.
# * ``_WIN_ABS`` must run *before* ``_UNC_ABS``: on ``C:\\Users\\x`` the UNC
#   pattern matches from the doubled separator onwards and leaves ``C:`` behind.
_WIN_SEG = r"[^\\/\n\"',]"
_WIN_ABS = re.compile(
    r"[A-Za-z]:(?:\\{1,2}|/)(?:" + _WIN_SEG + r"+(?:\\{1,2}|/))*" + _WIN_SEG + r"*"
)
_NIX_ABS = re.compile(r"(?<![\w.])/(?:home|Users|usr|opt|var|tmp|mnt|etc)(?:/[^\s\"']*)?")
_UNC_ABS = re.compile(r"\\{2,4}[^\s\"']+")


def _known_prefixes() -> list[str]:
    """Every directory we know the name of, in each spelling it can arrive in.

    A prefix reaches an error body three ways: as itself, with its separators
    doubled (``str()`` of an exception whose argument was repr'd), and with them
    turned into forward slashes.  All three are replaced, longest first, so that
    a nested prefix cannot leave a fragment of its parent behind.
    """
    roots: list[str] = []
    try:
        roots.append(str(upstream.settings.voices_dir.expanduser()))
    except Exception:  # noqa: BLE001 -- diagnostics must never raise
        pass
    roots.append(str(Path(__file__).resolve().parent))
    roots.append(sys.prefix)
    hf_home = os.environ.get("HF_HOME")
    if hf_home:
        roots.append(hf_home)

    out: list[str] = []
    for root in roots:
        if not root:
            continue
        for spelling in (root, root.replace("\\", "\\\\"), root.replace("\\", "/")):
            if spelling not in out:
                out.append(spelling)
    out.sort(key=len, reverse=True)
    return out


def replace_paths(text: str) -> str:
    """Replace every absolute path in ``text`` with ``<path>``.  No truncation."""
    for prefix in _known_prefixes():
        if prefix and prefix in text:
            text = text.replace(prefix, "<path>")
    text = _WIN_ABS.sub("<path>", text)
    text = _UNC_ABS.sub("<path>", text)
    text = _NIX_ABS.sub("<path>", text)
    return text


def scrub_text(text: str) -> str:
    """``replace_paths`` plus the 300-byte cap used for error messages."""
    text = replace_paths(text)
    encoded = text.encode("utf-8")
    if len(encoded) > _MESSAGE_LIMIT_BYTES:
        text = encoded[:_MESSAGE_LIMIT_BYTES].decode("utf-8", "ignore") + "…"
    return text


def _scrub(value: Any, *, cap: bool = True) -> Any:
    """Walk a JSON value and scrub every string in it.

    ``cap`` is the 300-byte message cap: right for an error body, wrong for a
    ``GET /health`` that is scrubbed only to hide the paths in it.
    """
    if isinstance(value, str):
        return scrub_text(value) if cap else replace_paths(value)
    if isinstance(value, list):
        return [_scrub(item, cap=cap) for item in value]
    if isinstance(value, dict):
        return {key: _scrub(item, cap=cap) for key, item in value.items()}
    return value


def ywk_error(
    message: str,
    *,
    status_code: int = 400,
    code: str,
    param: str | None = None,
    error_type: str = "invalid_request_error",
    headers: dict[str, str] | None = None,
) -> JSONResponse:
    return JSONResponse(
        status_code=status_code,
        headers=headers,
        content={
            "error": {
                "message": scrub_text(message),
                "type": error_type,
                "param": param,
                "code": code,
            }
        },
    )


class YwkRequestError(Exception):
    def __init__(self, message: str, *, code: str, param: str | None = None) -> None:
        super().__init__(message)
        self.message = message
        self.code = code
        self.param = param


#: Paths whose **successful** body is scrubbed too.  ``GET /health`` is the
#: upstream's own route (contract ⑵ says the 本体 must not interpret its body),
#: and it hands out ``settings.voices_dir`` and the resolved Hugging Face
#: snapshot directory verbatim -- i.e. the operating-system user name -- from an
#: unauthenticated port.  The keys stay exactly as upstream wrote them; only the
#: absolute paths inside become ``<path>``.
_SCRUB_OK_PATHS = frozenset({"/health"})

#: ``message`` fragment -> machine-readable ``code``, for the errors the
#: upstream raises itself.  ``openai_error_response`` (``app.py:1156-1167``)
#: hard-codes ``"code": None``, but contract ⑶ 3-3 promises the 本体 a code on
#: *every* shape -- it is what lets ``IsMissingVoiceFailure`` stop matching on
#: prose (contract ⑼ D-5).
_UPSTREAM_CODES: tuple[tuple[str, str], ...] = (
    ("Unknown voice=", "ywk_unknown_voice"),
    ("No voice was provided", "ywk_missing_voice"),
    ("Unsupported model", "ywk_unknown_model"),
    ("input must contain", "ywk_empty_input"),
    ("voice_id must contain only", "ywk_invalid_voice_id"),
    # Ours, from ``ywk_cpu_backend``: a speaker that has only a v4 latent.
    ("is not supported by the running model", "ywk_unsupported_on_model"),
)

#: status code -> fallback ``code`` when the message says nothing we know.
_STATUS_CODES: dict[int, str] = {
    404: "ywk_not_found",
    405: "ywk_method_not_allowed",
    422: "ywk_validation_error",
    503: "ywk_runtime_unavailable",
}


def classify_error(status_code: int, message: str) -> str:
    """The ``code`` to put on an upstream error that carries none."""
    for needle, code in _UPSTREAM_CODES:
        if needle in message:
            return code
    known = _STATUS_CODES.get(int(status_code))
    if known is not None:
        return known
    if int(status_code) >= 500:
        return "ywk_server_error"
    return "ywk_upstream_error"


def _ensure_error_code(payload: Any, status_code: int) -> Any:
    """Give every error body the contract's shape, ``code`` included.

    Two sources need it.  The upstream's own handler writes the OpenAI shape but
    hard-codes ``"code": None``.  Starlette's router raises
    ``starlette.exceptions.HTTPException`` for 404/405, which the upstream's
    handler -- registered for the *FastAPI* subclass -- never sees, so those come
    out as a bare ``{"detail": "Not Found"}``.
    """
    if not isinstance(payload, dict):
        return payload
    if "error" not in payload and "detail" in payload:
        detail = payload["detail"]
        payload = {
            "error": {
                "message": detail if isinstance(detail, str) else json.dumps(detail, ensure_ascii=False),
                "type": "invalid_request_error" if int(status_code) < 500 else "server_error",
                "param": None,
                "code": None,
            }
        }
    error = payload.get("error")
    if not isinstance(error, dict):
        return payload
    if not error.get("code"):
        error["code"] = classify_error(status_code, str(error.get("message", "")))
    error.setdefault("param", None)
    return payload


@app.middleware("http")
async def ywk_scrub_errors(request: Request, call_next):  # noqa: ANN001, ANN201
    """Design §4-7: no error body may carry an absolute path (contract ⑶ 3-3).

    The same pass fills in ``error.code`` for the upstream's own 400/404/503,
    and scrubs the paths out of ``GET /health`` -- the one 200 that leaks them.
    """
    response = await call_next(request)
    is_error = response.status_code >= 400
    if not is_error and request.url.path not in _SCRUB_OK_PATHS:
        return response
    content_type = response.headers.get("content-type", "")
    if "json" not in content_type.lower():
        return response

    body = b"".join([chunk async for chunk in response.body_iterator])
    try:
        payload = json.loads(body.decode("utf-8"))
    except (UnicodeDecodeError, json.JSONDecodeError):
        return Response(
            content=body,
            status_code=response.status_code,
            headers=_carry_headers(response.headers),
            media_type=content_type,
        )
    payload = _scrub(payload, cap=is_error)
    if is_error:
        payload = _ensure_error_code(payload, response.status_code)
    scrubbed = json.dumps(payload, ensure_ascii=False).encode("utf-8")
    return Response(
        content=scrubbed,
        status_code=response.status_code,
        headers=_carry_headers(response.headers),
        media_type=content_type,
    )


def _carry_headers(headers: Any) -> dict[str, str]:
    return {
        key: value
        for key, value in headers.items()
        if key.lower() not in {"content-length", "content-type"}
    }


@app.exception_handler(RequestValidationError)
async def ywk_validation_handler(  # noqa: ANN201
    _request: Request, exc: RequestValidationError
):
    """Design §4-5 ⑹: replace the upstream 422 that echoes the whole body.

    Upstream returns ``str(exc)`` -- for an over-long ``input`` that is the
    entire 5,000-character request plus the absolute path of ``app.py``
    (``research/lab/notes/37-handoff-contract.md`` §2-1).  We return field
    names and reasons only.
    """
    return ywk_error(
        _summarize_validation(exc.errors()),
        status_code=422,
        code="ywk_validation_error",
    )


@app.exception_handler(Exception)
async def ywk_unhandled_handler(_request: Request, exc: Exception):  # noqa: ANN201
    """Starlette installs the ``Exception`` handler *outside* the user
    middleware stack, so ``ywk_scrub_errors`` never sees its body.  Scrub here
    instead (design §4-7 -- "エラー body 全件").
    """
    return ywk_error(
        f"{type(exc).__name__}: {exc}",
        status_code=500,
        code="ywk_server_error",
        error_type="server_error",
    )


def _summarize_validation(errors: Any) -> str:
    parts: list[str] = []
    for error in list(errors)[:8]:
        location = ".".join(str(item) for item in error.get("loc", ()) if item != "body")
        parts.append(f"{location or '<body>'}: {error.get('type', 'invalid')}")
    if not parts:
        return "request body is invalid"
    return "invalid fields -- " + "; ".join(parts)


# --------------------------------------------------------------------------
# 4. whitelist / range / exclusivity checks (design §4-5)
# --------------------------------------------------------------------------


def _is_int(value: Any) -> bool:
    return isinstance(value, int) and not isinstance(value, bool)


def _is_number(value: Any) -> bool:
    return isinstance(value, (int, float)) and not isinstance(value, bool)


def check_field(key: str, value: Any, *, nested: bool) -> None:
    """Type/enum/range check for one field.  ``None`` means "not given"."""
    spec = ywk_params.spec_for(key, nested=nested)
    if spec is None:  # pragma: no cover -- callers check membership first
        raise YwkRequestError(f"unknown field: {key}", code="ywk_unknown_field", param=key)
    if value is None:
        return

    param = f"irodori.{key}" if nested else key
    kind = spec["type"]

    if kind == "boolean":
        if not isinstance(value, bool):
            raise YwkRequestError(
                f"{param} must be a boolean", code="ywk_type_error", param=param
            )
        return

    if kind == "enum":
        allowed = list(spec["enum"])
        if not isinstance(value, str) or value not in allowed:
            raise YwkRequestError(
                f"{param} must be one of: {', '.join(allowed)}",
                code="ywk_invalid_enum",
                param=param,
            )
        return

    if kind == "string":
        if not isinstance(value, str):
            raise YwkRequestError(
                f"{param} must be a string", code="ywk_type_error", param=param
            )
        min_length = spec.get("min_length")
        if min_length is not None and len(value) < min_length:
            raise YwkRequestError(
                f"{param} must be at least {min_length} characters",
                code="ywk_out_of_range",
                param=param,
            )
        max_length = spec.get("max_length")
        if max_length is not None and len(value) > max_length:
            raise YwkRequestError(
                f"{param} must be at most {max_length} characters (got {len(value)})",
                code="ywk_out_of_range",
                param=param,
            )
        return

    if kind == "array":
        if not isinstance(value, list) or not value:
            raise YwkRequestError(
                f"{param} must be a non-empty array of strings",
                code="ywk_type_error",
                param=param,
            )
        for item in value:
            if not isinstance(item, str) or not item.strip():
                raise YwkRequestError(
                    f"{param} entries must be non-empty strings",
                    code="ywk_type_error",
                    param=param,
                )
        return

    if kind == "integer":
        if not _is_int(value):
            raise YwkRequestError(
                f"{param} must be an integer", code="ywk_type_error", param=param
            )
    elif kind == "number":
        if not _is_number(value):
            raise YwkRequestError(
                f"{param} must be a number", code="ywk_type_error", param=param
            )
    else:  # pragma: no cover -- the table only uses the kinds above
        return

    low = spec.get("min")
    high = spec.get("max")
    if low is not None and value < low:
        raise YwkRequestError(
            f"{param} must be >= {low} (got {value})", code="ywk_out_of_range", param=param
        )
    if high is not None and value > high:
        raise YwkRequestError(
            f"{param} must be <= {high} (got {value})", code="ywk_out_of_range", param=param
        )


def normalize_speech_body(body: Any) -> Any:
    """Fold the three things "unset" is spelled as, before anything is checked.

    ⑴ **Upstream's own no-reference spellings.**  ``voice`` in
    :data:`~ywk_params.NO_REF_VOICE_IDS` (``none`` / ``no_ref`` / ``no-ref`` /
    ``null`` / ``text-only``, case-insensitive) becomes 「デフォルト」.  The
    upstream only honours those when ``allow_no_ref_voice`` is true
    (``voices.py:80``) and the distribution bakes it false, so without this the
    本体's current adapter -- which sends ``voice:"none"`` (contract ⑼ D-4) --
    would 400 on every request.  Design §4-4 requires this path not to 400.

    ⑵ **Explicit ``null`` on the three ``_explicit_option`` fields.**
    ``app.py:1089-1095`` consults ``model_fields_set``, so ``{"ref_normalize_db":
    null}`` reads as "the caller asked for None" and beats the env default --
    silently turning off the reference loudness normalisation, i.e. changing the
    audio.  The other 41 fields go through ``_coalesce`` where ``null`` loses.
    Deleting the key is what makes ``/params.rules.null_means_unset`` true.

    ⑶ **The ``""`` defaults.**  ``/params`` reports ``caption`` and ``seed`` with
    ``default: ""`` (design §4-2 ⑵ forbids a ``null`` default on an exposed
    field), so ``""`` must mean the same as "omitted" -- upstream 400s an empty
    caption and would never accept an empty seed.  ``voice_caption`` and
    ``instructions`` follow ``caption``.

    Returns the same object, mutated; a non-dict body is handed straight back
    for :func:`validate_speech_body` to reject.
    """
    if not isinstance(body, dict):
        return body

    voice = body.get("voice")
    if isinstance(voice, str) and voice.strip().lower() in NO_REF_VOICE_IDS:
        body["voice"] = DEFAULT_VOICE_ID

    options = body.get("irodori")
    if not isinstance(options, dict):
        options = None

    for key in EXPLICIT_NULL_WINS:
        if options is not None and key in options and options[key] is None:
            del options[key]
        if key in body and body[key] is None:
            del body[key]

    for key in EMPTY_STRING_MEANS_UNSET:
        for holder in (options, body):
            if holder is None:
                continue
            value = holder.get(key)
            if isinstance(value, str) and value.strip() == "":
                del holder[key]
    return body


def _given(body: dict[str, Any], key: str) -> tuple[Any, str] | None:
    """An ``irodori`` field as sent, and where: ``(value, param)`` or ``None``.

    ``null`` is "not sent", and ``irodori.X`` beats a top-level ``X`` -- the
    upstream's own priority (contract ⑶ 3-1).
    """
    options = body.get("irodori")
    if isinstance(options, dict) and options.get(key) is not None:
        return options[key], f"irodori.{key}"
    if body.get(key) is not None:
        return body[key], key
    return None


def _both_caption_forms(body: dict[str, Any]) -> bool:
    """``caption`` *and* at least one of the pair were really given."""
    return _given(body, "caption") is not None and any(
        _given(body, key) is not None for key in CAPTION_PAIR
    )


def _forget(body: dict[str, Any], *keys: str) -> None:
    for holder in (body, body.get("irodori")):
        if isinstance(holder, dict):
            for key in keys:
                holder.pop(key, None)


def bind_captions(body: dict[str, Any], family: str) -> dict[str, Any]:
    """Leave the one caption form the running model uses.

    A caller may send ``caption`` and the v5-style pair together without knowing
    which model runs (裁定 10): v4 then takes ``caption`` alone, v5 the pair
    alone, and :func:`ignored_fields` has already named the other.  A pair on its
    own is folded into ``caption`` for v4.

    Runs on a checked body, before the upstream request is built: the upstream
    models are ``extra="allow"``, so a pair left in place would be dropped
    without a word.  On v5 the pair stays in the body for ``ywk_cpu_backend`` --
    which slot gets which text depends on the voice there, and that is not
    resolved yet.

    Each half was checked against 2048 characters, so the joined text can be up
    to 4097.  That is let through on purpose: the limit is ours, not the
    model's.  v4 cuts the caption at its own *token* limit whatever the length
    (``irodori_tts/tokenizer.py``), and it cuts from the end -- an overlong
    voice part costs the way-of-speaking part, never the other way round.
    """
    both = _both_caption_forms(body)
    if family == FAMILY_V5:
        if both:
            _forget(body, "caption")
        return body
    given = [_given(body, key) for key in CAPTION_PAIR]
    _forget(body, *CAPTION_PAIR)
    if both or not any(given):
        return body
    options = body.get("irodori")
    if not isinstance(options, dict):
        options = {}
        body["irodori"] = options
    options["caption"] = ywk_params.join_captions(
        *(None if item is None else item[0] for item in given)
    )
    return body


def ignored_fields(body: dict[str, Any], family: str) -> list[str]:
    """The fields the caller sent that the running model has no use for.

    Table order, each name once.  Goes out as ``X-Ywk-Ignored`` so that "it had
    no effect" is never silent (``docs/design/cpu-fast.md`` §4-3).  Asked before
    :func:`bind_captions` rewrites the body.
    """
    losing: tuple[str, ...] = ()
    if _both_caption_forms(body):
        losing = ("caption",) if family == FAMILY_V5 else CAPTION_PAIR
    return [
        spec["key"]
        for spec in ywk_params.IRODORI_PARAMS
        if (spec["key"] in losing or not ywk_params.is_effective(spec["key"], family))
        and _given(body, spec["key"]) is not None
    ]


def validate_speech_body(body: Any) -> None:
    """Everything the upstream does not check.  Raises :class:`YwkRequestError`."""
    if not isinstance(body, dict):
        raise YwkRequestError("request body must be a JSON object", code="ywk_invalid_body")

    # (1) unknown top-level fields
    for key in body:
        if key not in TOP_LEVEL_KEYS:
            if key in LITERAL_NESTED_ONLY:
                # (3) Literal fields sent flat are passed through unchecked by
                # the upstream (survey S-2); say so instead of "unknown".
                raise YwkRequestError(
                    f"{key} must be sent inside the irodori object",
                    code="ywk_literal_top_level",
                    param=key,
                )
            raise YwkRequestError(f"unknown field: {key}", code="ywk_unknown_field", param=key)

    options = body.get("irodori")
    if options is None:
        options = {}
    if not isinstance(options, dict):
        raise YwkRequestError("irodori must be a JSON object", code="ywk_type_error", param="irodori")

    # (1) unknown nested fields
    for key in options:
        if key not in IRODORI_KEYS:
            raise YwkRequestError(
                f"unknown field: irodori.{key}", code="ywk_unknown_field", param=f"irodori.{key}"
            )

    # (5) wav only -- the distribution ships no ffmpeg
    response_format = body.get("response_format")
    if response_format is not None and response_format not in RESPONSE_FORMATS:
        raise YwkRequestError(
            f"response_format must be one of: {', '.join(RESPONSE_FORMATS)}",
            code="ywk_unsupported_response_format",
            param="response_format",
        )

    # (6) what the v5 model cannot do and must not pretend to have done.  Ahead
    # of (4): "send voice or the reference" is no help where only one can work.
    if current_model_family() == FAMILY_V5:
        for key in UNSUPPORTED_ON_V5:
            if _given(body, key) is not None:
                raise YwkRequestError(
                    f"irodori.{key} is not supported by the running model (v5); "
                    "choose the speaker with voice",
                    code="ywk_unsupported_on_model",
                    param=f"irodori.{key}",
                )

    # (4) voice is exclusive with every reference field.
    #
    # ``_resolve_voice`` (app.py:437-454) never even looks at ``voice`` once any
    # one of ref_wav / ref_wavs / ref_latent / ref_latents / ref_embed / no_ref
    # is present: the caller gets a 200 spoken by somebody else.  ``no_ref``
    # keeps its own code because the 本体's adapter branches on it (contract
    # ⑼ D-4); the five path fields share ``ywk_voice_and_reference``.
    voice = body.get("voice")
    has_voice = voice is not None and not (isinstance(voice, str) and voice.strip() == "")
    no_ref = options.get("no_ref")
    if no_ref is None:
        no_ref = body.get("no_ref")
    if has_voice and no_ref is not None:
        raise YwkRequestError(
            "voice and irodori.no_ref cannot be combined; "
            f"use voice=\"{DEFAULT_VOICE_ID}\" for reference-free synthesis",
            code="ywk_voice_and_no_ref",
            param="voice",
        )
    if has_voice:
        for key in REFERENCE_KEYS:
            given = options.get(key)
            where = f"irodori.{key}"
            if given is None:
                given = body.get(key)
                where = key
            if given is None:
                continue
            raise YwkRequestError(
                f"voice and {where} cannot be combined; the upstream would drop "
                "the voice silently. Send one or the other.",
                code="ywk_voice_and_reference",
                param=where,
            )

    # (2) types and ranges, both paths
    for key, value in body.items():
        if key == "irodori":
            continue
        check_field(key, value, nested=False)
    for key, value in options.items():
        check_field(key, value, nested=True)


# --------------------------------------------------------------------------
# 5. route replacement
# --------------------------------------------------------------------------


def _take_route(path: str, method: str):  # noqa: ANN202
    """Detach an upstream route and hand back its endpoint function."""
    for route in list(app.router.routes):
        if isinstance(route, APIRoute) and route.path == path and method in route.methods:
            app.router.routes.remove(route)
            return route.endpoint
    raise RuntimeError(f"upstream route {method} {path} was not found")


# The upstream GET is dropped outright: every element of its response carries
# the absolute path of the reference file (design §4-4).  The upstream POST is
# kept and called from ``ywk_create_speech`` once the body has been checked.
_take_route("/v1/audio/voices", "GET")
_upstream_create_speech = _take_route("/v1/audio/speech", "POST")

# The three write ports go too.  ``voices/`` and ``voices.json`` are owned by the
# distribution (contract ⑷ 4-3, ⑼ D-3) and the 本体 never calls them, but the
# server carries no api_key (decisions.md 31) -- so leaving POST/PUT/DELETE
# registered means any page the user has open can write a file into the speaker
# directory (multipart/form-data is a CORS "simple request": a no-cors POST
# arrives without a preflight).  Dropping them costs the distribution nothing
# and closes the only writable surface on the port.
for _method, _path in (
    ("POST", "/v1/audio/voices"),
    ("PUT", "/v1/audio/voices/{voice_id}"),
    ("DELETE", "/v1/audio/voices/{voice_id}"),
):
    _take_route(_path, _method)


def _voice_meta() -> dict[str, dict[str, Any]]:
    """``voices/voices.ywk.json`` -- the distribution's own speaker ledger.

    Owned by the launcher (便 D); ``build/assemble-app.ps1`` lays down the empty
    template.  Two shapes are accepted, because the file is written by another
    seat and the wrapper only ever reads it:

    * ``{"schema": 1, "voices": {"<id>": {...}}}`` -- what
      ``build/assemble-app.ps1`` writes today (it also carries a ``note``).
    * ``{"<id>": {...}}`` -- the flat form.

    Missing, unreadable or malformed is not an error: every field it supplies
    has a fallback (``display_name`` -> the id, ``preset`` -> false).
    """
    try:
        path = upstream.settings.voices_dir.expanduser() / "voices.ywk.json"
        if not path.is_file():
            return {}
        with path.open("r", encoding="utf-8") as handle:
            payload = json.load(handle)
    except (OSError, ValueError):
        return {}
    if not isinstance(payload, dict):
        return {}
    nested = payload.get("voices")
    if isinstance(nested, dict):
        payload = nested
    return {str(key): value for key, value in payload.items() if isinstance(value, dict)}


def _default_voice_entry() -> dict[str, Any]:
    return {
        "id": DEFAULT_VOICE_ID,
        "object": "voice",
        "display_name": DEFAULT_VOICE_ID,
        "preset": False,
        "no_ref": True,
        # The reserved speaker has no reference to precompute (§8).
        "latent": False,
        "latent_stale": False,
    }


def _voice_list_with_reason() -> tuple[list[dict[str, Any]], str | None]:
    """The speaker list, plus why it is short when the ledger cannot be read.

    Two promises live here that the upstream does not make (contract ⑷, ⑵):

    * **「デフォルト」 is always present and first.**  The upstream only knows it
      because ``voices.json`` says so, and that file is written by the launcher
      (便 D) -- it does not exist on a first run.  The wrapper injects it rather
      than depending on another seat's file.
    * **A broken ``voices.json`` is not a 500.**  ``_load_aliases``
      (``voices.py:196-201``) raises ``ValueError`` with the absolute path in it,
      and the 本体's discovery step would see a 500 with no way forward.
      Contract ⑼ says D-8 disappears in the distribution: 0 件＋理由.
    """
    meta = _voice_meta()
    error: str | None = None
    try:
        specs = list(upstream.voice_registry.list())
    except (OSError, ValueError):
        specs = []
        error = "voices.json を読めなかった（一覧は「デフォルト」だけ・檔を直すか消すと戻る）"

    items: list[dict[str, Any]] = []
    for voice in specs:
        entry = meta.get(voice.voice_id, {})
        # 裁定 65: two booleans, not the path -- "is this speaker served from a
        # precomputed latent" and "has the wav it was made from changed since".
        # The path itself stays out for the same reason the five reference
        # fields do (design §4-4).
        has_latent, stale = latent_status(voice)
        items.append(
            {
                "id": voice.voice_id,
                "object": "voice",
                # No ref_wav / ref_wavs / ref_latent / ref_latents / ref_embed:
                # the upstream returns absolute paths there (design §4-4).
                "display_name": str(entry.get("display_name") or voice.voice_id),
                "preset": bool(entry.get("preset", False)),
                "no_ref": bool(voice.no_ref),
                "latent": has_latent,
                "latent_stale": stale,
            }
        )
    if not any(item["id"] == DEFAULT_VOICE_ID for item in items):
        items.append(_default_voice_entry())
    items.sort(key=lambda item: (item["id"] != DEFAULT_VOICE_ID,))
    return items, error


def _voice_list() -> list[dict[str, Any]]:
    return _voice_list_with_reason()[0]


def _registry_knows(voice_id: str) -> bool:
    """Can the upstream registry resolve this id on its own?"""
    try:
        upstream.voice_registry.resolve(voice_id)
    except Exception:  # noqa: BLE001 -- KeyError, ValueError, OSError all mean "no"
        return False
    return True


@app.get("/v1/audio/voices")
def ywk_list_voices() -> dict[str, Any]:
    """Upstream-shaped list with the absolute paths removed (design §4-4)."""
    return {"object": "list", "data": _voice_list()}


@app.get("/ywk/voices")
def ywk_voices() -> dict[str, Any]:
    data, error = _voice_list_with_reason()
    return {
        "object": "list",
        "data": data,
        "default_voice": upstream.settings.default_voice,
        "no_ref_voice": DEFAULT_VOICE_ID,
        "count": len(data),
        "error": error,
    }


def _carries_a_reference(body: dict[str, Any]) -> bool:
    """True when the body already names a reference (or asks for ``no_ref``).

    ``_resolve_voice`` (app.py:439-446) short-circuits on any of the six, so a
    body that carries one must be left exactly as it is -- **but the six are not
    tested alike**.  The five path fields short-circuit when they are *not None*;
    ``no_ref`` is the last term of the same ``or`` chain and is read for its
    **truth value** (``or explicit_no_ref``).  ``no_ref: false`` therefore does
    *not* short-circuit upstream: it falls through to
    ``voice_registry.resolve(None)`` -> ``settings.default_voice``.  Reading it
    as "a reference is present" (便 A's first cut) made the wrapper hand such a
    body on untouched, so on a first run -- ``voices.json`` not yet written by
    the launcher -- 「デフォルト」 could not be resolved and the caller got a 400
    where an omitted ``no_ref`` got a 200.  Same body, same meaning, two answers.
    """
    options = body.get("irodori")
    if not isinstance(options, dict):
        options = {}
    for key in REFERENCE_KEYS:
        if options.get(key) is not None or body.get(key) is not None:
            return True
    return bool(options.get("no_ref")) or bool(body.get("no_ref"))


def resolve_default_voice(body: dict[str, Any]) -> dict[str, Any]:
    """Make 「デフォルト」 work even when ``voices.json`` does not.

    ``voice: "デフォルト"`` is the contract's one guaranteed speaker (⑷ 4-2), but
    the upstream can only resolve it through ``voices.json``, which the launcher
    writes -- so on a first run, or with that file broken, the guaranteed
    speaker would 400.  When the registry cannot resolve it, the field is
    rewritten into the reference-free request the alias stands for.  Runs after
    the exclusivity check, so ``voice`` + ``no_ref`` is still a 400.

    An **omitted** ``voice`` takes the same road (decisions.md 45).  Upstream
    falls back to ``settings.default_voice`` (voices.py:75-79) and the wrapper
    bakes that to 「デフォルト」, so the omission has to end in the same 200 the
    explicit spelling gets -- otherwise ``/params.request.voice.default`` would
    be advertising a value that 400s.  A body that already carries a reference
    is handed on untouched: upstream ignores ``voice`` entirely in that case.
    """
    voice = body.get("voice")
    if voice is None or (isinstance(voice, str) and voice.strip() == ""):
        if _carries_a_reference(body):
            return body
        baked = str(getattr(upstream.settings, "default_voice", None) or "").strip()
        if baked != DEFAULT_VOICE_ID:
            # No baked default (the launcher emptied it), or one that names a
            # real voice file: let the upstream resolve it and report its own
            # 400 as ``ywk_missing_voice`` / ``ywk_unknown_voice``.
            return body
        voice = DEFAULT_VOICE_ID
        body["voice"] = DEFAULT_VOICE_ID
    if voice != DEFAULT_VOICE_ID or _registry_knows(DEFAULT_VOICE_ID):
        return body
    body.pop("voice", None)
    options = body.get("irodori")
    if not isinstance(options, dict):
        options = {}
        body["irodori"] = options
    options["no_ref"] = True
    return body


@app.post("/v1/audio/speech")
async def ywk_create_speech(request: Request):  # noqa: ANN201
    """Check the body, then hand it to the upstream handler unchanged (§4-5).

    The whole handler runs inside ``_real_request_in_flight``: that counter is
    what the warmup thread waits on, so a real request never queues behind more
    than the one warmup shot already running (便 C 設計書 §2-3, C-5).

    **The SSE path has to hold the counter past the handler.**  Returning a
    ``StreamingResponse`` is not the end of the request: the upstream generator
    takes ``_acquire_synthesis_slot`` again *per chunk* (``app.py:711``), so a
    count that drops when the handler returns leaves every gap between chunks
    open -- the 是正席 measured one real SSE request being overtaken by all
    three warmup shots, not by one.  The counter is therefore released by the
    body iterator's ``finally`` instead (client disconnect closes the generator,
    so that path releases too).  Non-SSE still releases at the handler's exit.
    """
    if is_quiesced():
        # Not counted as in flight and not a synthesis failure: nothing ran.
        return ywk_error(
            QUIESCED_MESSAGE,
            status_code=503,
            code="ywk_runtime_unavailable",
            error_type="server_error",
            headers=QUIESCED_HEADERS,
        )

    tracker = _real_request_in_flight()
    tracker.__enter__()
    try:
        response = await _create_speech(request)
    except BaseException as exc:
        tracker.release()
        # Counted here, at the outermost point, so that nothing between the
        # body and the wav can fail uncounted (5c): a ``voices.json`` that no
        # longer parses raises before the upstream handler is ever reached.
        if isinstance(exc, Exception) and _is_synthesis_failure(
            int(getattr(exc, "status_code", 500))
        ):
            note_synthesis_failure(_one_line_reason(exc))
        raise
    if isinstance(response, StreamingResponse):
        response.body_iterator = _hold_until_drained(response.body_iterator, tracker)
        return response
    tracker.release()
    return response


async def _hold_until_drained(inner: Any, tracker: Any) -> Any:
    """Pass the stream through, and drop the in-flight count when it ends."""
    try:
        async for chunk in inner:
            yield chunk
    finally:
        tracker.release()


# --------------------------------------------------------------------------
# 5b. Emoji in the input (decisions.md 165・survey research/report/emoji-survey-2026-10-12.md)
# --------------------------------------------------------------------------

#: Length of the silence returned for an input with nothing left to say.
#: One sample would satisfy the 本体 (PCM16 with ``data`` > 0 is all its volume
#: multiplier asks for -- ``IrodoriYwkVolumeScaler.cs``); a tenth of a second
#: keeps NAudio and the launcher's 試し撃ち comfortably inside "a wav".
SILENT_SECONDS = 0.1

#: What the shipped codec produces -- every real answer in the launcher log is
#: ``(bytes - 44) / 2 / seconds == 48000`` -- used while the runtime is not
#: loaded (the silence never triggers a load, 裁定 165 Q16).
SILENT_SAMPLE_RATE = 48000


def _dictionary_file() -> Path:
    """``<data>/dictionary.json`` -- the launcher writes it (decisions.md 166)."""
    return _data_dir() / ywk_dictionary.FILE_NAME


@dataclass
class PreparedInput:
    """The outcome of :func:`prepare_speech_input` for one request."""

    payload: Any
    filtered: ywk_emoji.FilterResult | None
    chars_before: int
    chars_after: int
    dropped_chunks: int = 0
    silent: bool = False
    stream_as_sse: bool = False
    seed: int | None = None
    #: decisions.md 166: matches the app's own dictionary replaced, and the
    #: length the text had after that step (the emoji step counts from there).
    dictionary_hits: int = 0
    chars_worded: int = 0
    #: The speaker has a recording behind it (v5 then has no use for a voice caption).
    has_reference: bool = False
    #: v5: supported emoji that no tag stands for in the end (§4-5).
    untagged: int = 0

    @property
    def changed(self) -> bool:
        return bool(
            (self.filtered is not None and self.filtered.changed)
            or self.dropped_chunks
            or self.silent
        )

    @property
    def removed_count(self) -> int:
        """Emoji without any effect; on v5 one that became a tag is not among them."""
        return self.untagged + (0 if self.filtered is None else len(self.filtered.removed))

    def describe(self) -> str:
        return ywk_emoji.describe(
            self.filtered,
            chars_before=self.chars_worded if self.dictionary_hits else self.chars_before,
            chars_after=self.chars_after,
            dropped_chunks=self.dropped_chunks,
            silent=self.silent,
        )

    def describe_dictionary(self) -> str:
        return f"hits={self.dictionary_hits} chars={self.chars_before}->{self.chars_worded}"


def prepare_speech_input(payload: Any) -> PreparedInput:
    """Rewrite ``payload.input`` per decisions.md 165 and say what to do next.

    ⑴ The 45 supported emoji pass (spelled canonically); every other emoji and
    every orphaned emoji part is removed; the few the upstream would turn into
    text anyway are turned into text here (``ywk_emoji``).
    ⑵ The checks the upstream runs *before* it reads the text are run here, in
    its order and with its messages -- model, ``stream_format``, voice, option
    values, chunking options -- so an emoji-only request still gets the 400 it
    always got (``ywk_unknown_voice`` for a vanished speaker, …) and the
    silence below never hides one.
    ⑶ Then the question the 本体 cannot be asked: is there anything left to
    pronounce?  Chunk by chunk, exactly as the upstream will split it, each
    piece is passed through the upstream's own ``normalize_text``; a piece with
    no letter or digit is dropped (``「🎉」`` → ``「」`` → nothing; ``！`` alone
    still synthesises seconds of *something* on this checkpoint).  Nothing
    left means **silence, 200** (``silent``) -- never the upstream's 400, which
    the 本体 would show as 「本体側の不具合」 (contract 3-3).

    The one input that still reaches the upstream's 400 ``ywk_empty_input`` is
    whitespace as .NET defines it (the 本体 never sends it; Q18).

    On v5 two things differ (docs/design/cpu-fast.md §4-5).  Brackets the viewer
    typed are made harmless right after the clip, because ``[…]`` and ``<…>`` are
    directions to that model.  And an emoji counts as nothing to pronounce: it
    only becomes a direction there, chunk by chunk, in ``ywk_cpu_backend`` --
    after this function has cut the text and asked its question, both of which a
    tag in the text would spoil (a tag is made of letters and commas).

    Raises the upstream's own ``HTTPException`` for the 400s in ⑵.
    """
    text = payload.input
    if not isinstance(text, str) or ywk_emoji.is_dotnet_whitespace_only(text):
        length = len(text) if isinstance(text, str) else 0
        return PreparedInput(payload=payload, filtered=None, chars_before=length, chars_after=length)

    # decisions.md 166: the app's own dictionary first (a reading the user
    # gave an unsupported emoji survives the removal below).
    worded, hits = ywk_dictionary.apply(text, ywk_dictionary.load_table(_dictionary_file()))
    filtered = ywk_emoji.filter_text(worded)
    new_text = ywk_emoji.clip_graphemes(filtered.text, ywk_emoji.INPUT_MAX_CHARS)
    v5 = current_model_family() == FAMILY_V5
    if v5:
        new_text = ywk_emoji_tags.neutralise_brackets(new_text)
    has_text = bool(new_text.strip())

    # ``input`` is ``min_length=1`` upstream and ``_validate_speech_payload``
    # rejects whitespace; the probe carries a placeholder when the rewrite
    # emptied the text so that the *other* checks still run on the real body.
    probe = payload.model_copy(update={"input": new_text if has_text else "x"})
    upstream._validate_speech_payload(probe)
    stream_as_sse = upstream._stream_format_is_sse(payload.stream_format)
    voice = upstream._resolve_voice(payload)
    try:
        sampling_request = upstream._build_sampling_request(probe, voice)
        upstream._validate_sampling_request(sampling_request)
        chunks = upstream._speech_chunks(probe, sampling_request) if has_text else []
    except (ValueError, TypeError) as exc:  # the upstream's own wrap (app.py:339-342)
        raise HTTPException(status_code=400, detail=str(exc)) from exc

    def speaks(chunk: str) -> bool:
        if v5:
            if ywk_emoji_tags.TAG_ONLY_SPEAKS and ywk_emoji_tags.alone_tag(chunk):
                return True
            chunk = ywk_emoji_tags.strip_for_speech_check(chunk)
        return ywk_emoji.is_pronounceable(_upstream_normalize_text(chunk).strip())

    has_reference = not voice.no_ref
    kept = [chunk for chunk in chunks if speaks(chunk)]
    dropped = len(chunks) - len(kept)
    # The same call on the same pieces as ``ywk_cpu_backend`` makes later; in a
    # piece that is not spoken every emoji counts.
    untagged = 0
    if v5:
        for chunk in chunks:
            tags = ywk_emoji_tags.emit_tags(chunk)
            untagged += tags.dropped.total() + (0 if chunk in kept else tags.mapped.total())
    if not kept:
        return PreparedInput(
            payload=payload,
            filtered=filtered,
            chars_before=len(text),
            chars_after=0,
            dropped_chunks=dropped,
            silent=True,
            stream_as_sse=stream_as_sse,
            seed=sampling_request.seed,
            dictionary_hits=hits,
            chars_worded=len(worded),
            has_reference=has_reference,
            untagged=untagged,
        )

    out_text = "".join(kept) if dropped else new_text
    out_payload = payload if out_text == text else payload.model_copy(update={"input": out_text})
    return PreparedInput(
        payload=out_payload,
        filtered=filtered,
        chars_before=len(text),
        chars_after=len(out_text),
        dropped_chunks=dropped,
        stream_as_sse=stream_as_sse,
        seed=sampling_request.seed,
        dictionary_hits=hits,
        chars_worded=len(worded),
        has_reference=has_reference,
        untagged=untagged,
    )


def _silent_sample_rate() -> int:
    """The codec's rate when the runtime is loaded, else the shipped 48000."""
    codec = getattr(_live_runtime(), "codec", None)
    rate = getattr(codec, "sample_rate", None)
    try:
        return int(rate) if rate else SILENT_SAMPLE_RATE
    except (TypeError, ValueError):
        return SILENT_SAMPLE_RATE


def _silent_speech_response(prepared: PreparedInput) -> Any:
    """200 with nothing in it: the shape the 本体 plays without a word.

    Non-SSE: a PCM16 mono wav with the upstream's three headers
    (``app.py:381-387``).  SSE: one ``audio_chunk`` frame carrying that wav and
    an empty ``text``, then ``done`` -- the frames of contract 3-5, so a client
    that waits for ``done`` is not left hanging.
    """
    audio = ywk_emoji.silent_wav(_silent_sample_rate(), SILENT_SECONDS)
    seed = 0 if prepared.seed is None else int(prepared.seed)
    media_type = upstream.CONTENT_TYPES["wav"]
    if prepared.stream_as_sse:
        frames = [
            upstream._sse_event(
                "audio_chunk",
                {
                    "index": 0,
                    "text": "",
                    "format": "wav",
                    "media_type": media_type,
                    "audio_base64": base64.b64encode(audio).decode("ascii"),
                    "seed": seed,
                    "total_to_decode": 0.0,
                },
            ),
            upstream._sse_event("done", {"chunks": 1}),
        ]

        async def events() -> Any:
            for frame in frames:
                yield frame

        return StreamingResponse(
            events(),
            media_type="text/event-stream",
            headers={"Cache-Control": "no-cache", "X-Accel-Buffering": "no", "X-Ywk-Silent": "1"},
        )
    headers = {
        "Content-Disposition": 'attachment; filename="speech.wav"',
        "X-Irodori-Seed": str(seed),
        "X-Irodori-Total-To-Decode": "0.000000",
        "X-Ywk-Silent": "1",
    }
    if prepared.removed_count:
        headers["X-Ywk-Emoji-Removed"] = str(prepared.removed_count)
    return Response(content=audio, media_type=media_type, headers=headers)


async def _create_speech(request: Request):  # noqa: ANN202
    global _runtime_error

    raw = await request.body()
    try:
        body = json.loads(raw.decode("utf-8"))
    except (UnicodeDecodeError, json.JSONDecodeError) as exc:
        return ywk_error(f"request body is not valid JSON: {exc}", code="ywk_invalid_body")

    body = normalize_speech_body(body)
    try:
        validate_speech_body(body)
    except YwkRequestError as exc:
        return ywk_error(exc.message, code=exc.code, param=exc.param)
    family = current_model_family()
    ignored = ignored_fields(body, family)
    body = bind_captions(resolve_default_voice(body), family)

    try:
        payload = upstream.SpeechRequest(**body)
    except ValidationError as exc:
        return ywk_error(
            _summarize_validation(exc.errors()), code="ywk_validation_error"
        )
    except TypeError as exc:
        return ywk_error(f"request body is invalid: {exc}", code="ywk_invalid_body")

    # decisions.md 165: emoji.  The 45 the checkpoint was trained on pass
    # (canonically spelled), every other emoji is removed, and an input left
    # with nothing to pronounce is answered with silence, not a 400.  The one
    # log line never carries body text (emoji, counts and code points only).
    prepared = prepare_speech_input(payload)
    if prepared.dictionary_hits:
        logger.info("dictionary applied: %s", prepared.describe_dictionary())
    if prepared.changed:
        logger.info("emoji filtered: %s", prepared.describe())
    if family == FAMILY_V5 and prepared.has_reference and _given(body, "voice_caption") is not None:
        # The recording is the voice; the model refuses a description beside it
        # (§4-2).  Last in the table but for ``instructions``, which is never here.
        ignored.append("voice_caption")
    if prepared.silent:
        return _mark_ignored(_silent_speech_response(prepared), ignored)
    payload = prepared.payload

    timings: list[_SynthesisTiming] = []
    _synthesis_timings.set(timings)
    notes = {} if CPU_BACKEND is None else CPU_BACKEND.note_request()
    try:
        response = await _upstream_create_speech(payload)
    except Exception as exc:  # noqa: BLE001 -- record, then re-raise
        # **``_runtime_error`` means "the model did not load", nothing else**
        # (是正・便 G＝裁定 105 ⑷ で此の欄は launcher の終端状態 Failed の材料に
        # なった).  Two narrowings, both load-bearing:
        #
        # ⑴ ``not is_loaded`` -- the lazy road through ``runtime_manager.get()``
        #    is the only 5xx that is a load failure.  A synthesis 500 on a
        #    *loaded* individual (CUDA OOM out of ``_synthesize_chunks``, the
        #    upstream's queue-full 503) used to land here too, and because the
        #    exception is re-raised the reset below was skipped -- one transient
        #    failure pinned a healthy server to 「モデルの読込に失敗＝…」 for good.
        # ⑵ ``_one_line_reason`` -- the same scrub the loader uses.  The raw
        #    ``str(exc)`` carries ``C:\\Users\\...`` (upstream runtime.py:84) and
        #    ``/ywk/status`` is a 200, so ``ywk_scrub_errors`` never sees it:
        #    without this the launcher's state band would print a user path
        #    (contract ⑶ 3-3・⑹).
        if (
            int(getattr(exc, "status_code", 500)) >= 500
            and not getattr(upstream.runtime_manager, "is_loaded", False)
        ):
            _runtime_error = _one_line_reason(exc)
        raise
    if upstream.runtime_manager.is_loaded:
        _runtime_error = None
        note_device_once()
    if prepared.removed_count:
        # Optional, nobody has to read it: the launcher's 試し撃ち and the
        # contract tests can see that something was dropped without the log.
        response.headers["X-Ywk-Emoji-Removed"] = str(prepared.removed_count)
    if not isinstance(response, StreamingResponse):
        # A stream is judged frame by frame in ``_scrub_sse``; this is the wav.
        status = int(getattr(response, "status_code", 200))
        if _is_synthesis_failure(status):
            note_synthesis_failure(f"HTTP {status}")
        elif status < 400:
            note_synthesis_ok()
            await _mark_gpu_pressure(response, timings)
    elif (
        CPU_BACKEND is not None
        and CPU_BACKEND.fixed is not None
        and prepared.seed is not None
        and not prepared.has_reference
    ):
        # The headers of a stream leave before its first piece is spoken, and
        # only that piece settles whether the voice could be fixed.
        await _speak_first_piece(response)
    if notes.get("voice") is not None:
        response.headers["X-Ywk-Voice-Fixed"] = "1"
    return _scrub_sse(_mark_ignored(response, ignored))


async def _speak_first_piece(response: Any) -> None:
    """Run a stream up to its first frame, which then goes out as the first one.

    A failure is kept and raised where it would have been: in the stream, where
    ``_scrub_sse`` counts it.
    """
    inner = response.body_iterator
    first: list[Any] = []
    failure: Exception | None = None
    try:
        first.append(await anext(inner))
    except StopAsyncIteration:
        pass
    except Exception as exc:  # noqa: BLE001
        failure = exc

    async def frames() -> Any:
        if failure is not None:
            raise failure
        for frame in first:
            yield frame
        async for frame in inner:
            yield frame

    response.body_iterator = frames()


def _mark_ignored(response: Any, ignored: list[str]) -> Any:
    """Name the fields that had no effect; no header when there were none."""
    if ignored:
        response.headers["X-Ywk-Ignored"] = ",".join(ignored)
    return response


# --------------------------------------------------------------------------
# 5c. "alive but cannot synthesise" (2026-12-22 の事故・裁定 2026-12-23)
#
# ``runtime.error`` means "the model did not load" and nothing else (契約 ⑹):
# one failed synthesis must not take a healthy server out of the 本体's scan.
# So the run of failures gets its own noun in ``/ywk/status``.  Counted: a real
# ``POST /v1/audio/speech`` that ended in a 5xx of the server's own making.
# Not counted: 4xx, 503 (the queue is full / the model is still loading -- busy,
# not broken), a client that hung up, the silent answer of 裁定 165 (nothing was
# synthesised), and the warmup and precompute shots (they report under their
# own nouns).  One success puts the run back to zero -- and **only** a success
# does: there is no timer.  A flag that came down by itself would say "fine"
# about a server nobody has tried since, so the reader is asked to try once
# instead (契約 ⑹: ``broken`` is a hint, the caller's own shot decides).
#
# What this cannot see: a synthesis that **hangs** (a GPU that stopped
# answering).  Nothing raises, ``requests.in_flight`` stays at 1 and every
# later request ends in the queue's 503, which is "busy" here.
# --------------------------------------------------------------------------

#: Failures in a row before ``synthesis.broken`` turns true.
SYNTHESIS_BROKEN_AFTER = 3

_synthesis_lock = threading.Lock()
_SYNTHESIS_IDLE: dict[str, Any] = {
    "consecutive_failures": 0,
    "last_ok_at": None,
    "last_error_at": None,
    "reason": None,
}
_synthesis: dict[str, Any] = dict(_SYNTHESIS_IDLE)


def _utc_stamp() -> str:
    return datetime.now(timezone.utc).isoformat(timespec="seconds").replace("+00:00", "Z")


def _is_synthesis_failure(status_code: int) -> bool:
    return status_code >= 500 and status_code != 503


def note_synthesis_ok() -> None:
    with _synthesis_lock:
        _synthesis["consecutive_failures"] = 0
        _synthesis["reason"] = None
        _synthesis["last_ok_at"] = _utc_stamp()


def note_synthesis_failure(reason: str) -> None:
    """``reason`` is one line and already scrubbed (``_one_line_reason``)."""
    with _synthesis_lock:
        _synthesis["consecutive_failures"] += 1
        _synthesis["reason"] = reason
        _synthesis["last_error_at"] = _utc_stamp()


def synthesis_snapshot() -> dict[str, Any]:
    with _synthesis_lock:
        state = dict(_synthesis)
    broken = state["consecutive_failures"] >= SYNTHESIS_BROKEN_AFTER
    return {
        "broken": broken,
        # Only while broken: a single transient failure leaves no reason behind.
        "reason": state["reason"] if broken else None,
        "consecutive_failures": state["consecutive_failures"],
        "last_ok_at": state["last_ok_at"],
        "last_error_at": state["last_error_at"],
    }


# --------------------------------------------------------------------------
# 5d. "slow because the GPU memory is contended" (decisions.md 172)
#
# The judging lives in ``ywk_gpu_pressure``; here is only the wiring.  What is
# timed is the synthesis itself: ``_synthesize_chunks`` runs inside the
# upstream's slot, so neither the queue nor a model load nor the encoding of the
# wav can pass for a slow GPU.  The upstream calls it on the wav road only -- the
# SSE road synthesises chunk by chunk on its own -- so a stream is never judged
# and never counted (契約 ⑹ ``gpu_pressure``).
# --------------------------------------------------------------------------


@dataclass(frozen=True)
class _SynthesisTiming:
    wall_s: float
    audio_s: float
    #: The number of sampling steps: it multiplies the cost, so syntheses are
    #: only compared with others of the same number.
    steps: Any
    pieces: int


#: Where the timed call leaves its numbers for the request it belongs to.
_synthesis_timings: ContextVar[list[_SynthesisTiming] | None] = ContextVar(
    "ywk_synthesis_timings", default=None
)

_upstream_synthesize_chunks = upstream._synthesize_chunks


async def _timed_synthesize_chunks(runtime: Any, sampling_request: Any, chunks: Any) -> Any:
    started = time.perf_counter()
    result = await _upstream_synthesize_chunks(runtime, sampling_request, chunks)
    wall_s = time.perf_counter() - started
    timings = _synthesis_timings.get()
    if timings is not None:
        try:
            timings.append(_synthesis_timing(wall_s, sampling_request, result, len(chunks)))
        except Exception:  # noqa: BLE001 -- a measurement must not fail a request
            logger.debug("gpu pressure: the synthesis could not be measured", exc_info=True)
    return result


# Rebound in this process only; the upstream source is not touched.
upstream._synthesize_chunks = _timed_synthesize_chunks


def _synthesis_timing(
    wall_s: float, sampling_request: Any, result: Any, pieces: int
) -> _SynthesisTiming:
    return _SynthesisTiming(
        wall_s=wall_s,
        audio_s=upstream._audio_duration_seconds(result.audio, result.sample_rate),
        steps=getattr(sampling_request, "num_steps", None),
        pieces=pieces,
    )


def _gpu_index() -> int | None:
    """The torch index of the GPU the model sits on; ``None`` on CPU or unloaded."""
    device = getattr(_live_runtime(), "model_device", None)
    if getattr(device, "type", None) != "cuda":
        return None
    if device.index is not None:
        return int(device.index)
    import torch  # noqa: PLC0415

    return int(torch.cuda.current_device())


def _probe_gpu_memory() -> ywk_gpu_pressure.GpuMemory | None:
    index = _gpu_index()
    if index is None:
        return None
    import torch  # noqa: PLC0415

    free, total = torch.cuda.mem_get_info(index)
    return ywk_gpu_pressure.GpuMemory(int(free), int(total), int(torch.cuda.memory_reserved(index)))


def _new_gpu_pressure_detector() -> ywk_gpu_pressure.GpuPressureDetector:
    return ywk_gpu_pressure.GpuPressureDetector(
        # Late-bound, so the tests can swap the probes.
        memory=lambda: _probe_gpu_memory(),
        os_memory=lambda: ywk_gpu_pressure.read_os_memory(),
        clock=_utc_stamp,
    )


_gpu_pressure = _new_gpu_pressure_detector()


def _gpu_pressure_active() -> bool:
    return ywk_gpu_pressure.enabled() and _gpu_index() is not None


def gpu_pressure_snapshot() -> dict[str, Any]:
    if not ywk_gpu_pressure.enabled():
        return ywk_gpu_pressure.neutral_snapshot()
    return _gpu_pressure.snapshot()


async def _mark_gpu_pressure(response: Any, timings: list[_SynthesisTiming]) -> None:
    """Judge the wav just synthesised; two headers when it was affected."""
    try:
        if not timings or not _gpu_pressure_active():
            return
        timing = timings[-1]
        # Off the event loop: the probes talk to the driver and to the OS.
        ratio = await upstream._run_blocking(
            _gpu_pressure.judge,
            timing.wall_s,
            timing.audio_s,
            profile=timing.steps,
            pieces=timing.pieces,
        )
        if ratio is None:
            return
        response.headers["X-Irodori-Gpu-Pressure"] = "1"
        response.headers["X-Irodori-Synth-Ratio"] = f"{ratio:.1f}"
        logger.info(
            "gpu memory pressure: wall=%.2fs audio_seconds=%.2f ratio=%.1f cause=%s",
            timing.wall_s,
            timing.audio_s,
            ratio,
            _gpu_pressure.snapshot()["cause"],
        )
    except Exception:  # noqa: BLE001 -- never into the request
        logger.debug("gpu pressure: not judged", exc_info=True)


def _sse_failure_reason(frame: str) -> str | None:
    """The reason to count an SSE error frame for, or ``None`` (not counted).

    The frame rides in a 200, so its ``type``/``code`` are all there is to tell
    a 5xx from a 4xx.  Judged the way the wav road judges the same exception:

    * ``server_error`` + ``stream_error`` -- the upstream's ``RuntimeError``
      branch (app.py:756-763): a 500, counted.
    * ``runtime_unavailable`` -- the load timeout, a 503 on the wav road: busy.
    * ``invalid_request`` -- ``FileNotFoundError``/``ValueError``.  Out of the
      synthesis that is a 400 (a bad reference).  Out of ``runtime_manager.get``
      it is the model that did not load, which the wav road answers with a 500:
      counted while nothing is loaded.

    **Read the frame as the upstream wrote it** -- ``replace_paths`` can break
    the JSON (a path inside escaped quotes), so the scrub comes afterwards.
    """
    error: Any = None
    for line in frame.splitlines():
        if line.startswith("data:"):
            try:
                error = json.loads(line[5:].strip()).get("error")
            except (json.JSONDecodeError, AttributeError):
                error = None
            break
    if not isinstance(error, dict):
        return None
    code = error.get("code")
    server_side = error.get("type") == "server_error" and code == "stream_error"
    load_failure = code == "invalid_request" and not getattr(
        upstream.runtime_manager, "is_loaded", False
    )
    if not (server_side or load_failure):
        return None
    message = " ".join(str(error.get("message") or "").split())
    return scrub_text(message) or str(code)


def _scrub_sse(response: Any) -> Any:
    """Scrub the SSE ``event: error`` frames too (design §4-7 + survey §2-5).

    An SSE stream is a **200**, so ``ywk_scrub_errors`` never looks at it, yet
    the error frames the upstream yields carry the same ``str(exc)`` -- and
    therefore the same absolute paths -- as the non-streaming 400/500.  Scrub
    per frame rather than buffering: the audio frames are left untouched, so
    streaming still streams, and no truncation is applied (an audio frame is
    base64 and must survive whole).
    """
    if not isinstance(response, StreamingResponse):
        return response
    inner = response.body_iterator

    async def scrubbed() -> Any:
        errored = False
        try:
            async for chunk in inner:
                text = chunk.decode("utf-8", "replace") if isinstance(chunk, bytes) else str(chunk)
                if text.startswith("event: error"):
                    errored = True
                    reason = _sse_failure_reason(text)
                    if reason is not None:
                        note_synthesis_failure(reason)
                    text = replace_paths(text)
                yield text.encode("utf-8")
        except Exception as exc:  # noqa: BLE001 -- record, then re-raise
            # What the upstream generator does not catch (``OSError`` is one):
            # the stream just breaks, and that is a failure of ours (5c).
            note_synthesis_failure(_one_line_reason(exc))
            raise
        # Reached only when the stream ran to its end (a client that hangs up
        # closes the generator instead, and is not counted either way).
        if not errored:
            note_synthesis_ok()

    response.body_iterator = scrubbed()
    return response


# --------------------------------------------------------------------------
# 6. /params and /ywk/status
# --------------------------------------------------------------------------


def _live_runtime() -> Any:
    """The loaded ``InferenceRuntime``, or ``None``.  Never triggers a load."""
    manager = upstream.runtime_manager
    if not getattr(manager, "is_loaded", False):
        return None
    return getattr(manager, "_runtime", None) or getattr(manager, "runtime", None)


_device_logged = False
#: Guards the check-and-set of ``_device_logged``.  Under decisions.md 105 the
#: two callers are on **different threads** -- the background loader and the
#: speech route on the event loop -- so an unguarded "once" could emit twice
#: when a first request lands inside the loader's own window.
_device_log_lock = threading.Lock()


def note_device_once() -> str | None:
    """Design §4-8: one line naming the *real* device once the model is in.

    ``runtime loaded in %.2fs`` (upstream) says a model loaded; it does not say
    where.  This line is what tells a Radeon or a two-GPU machine apart from a
    silent CPU fallback, so the launcher can show it and the log can carry it.
    """
    global _device_logged
    runtime = _live_runtime()
    if runtime is None:
        return None
    with _device_log_lock:
        if _device_logged:
            return None
        _device_logged = True
    device_obj = getattr(runtime, "model_device", None)
    model = getattr(runtime, "model", None)
    dtype = getattr(runtime, "precision", None)  # ``ywk_cpu_backend`` says "int8"
    if model is not None:
        try:
            parameter = next(model.parameters())
            device_obj = parameter.device
            dtype = str(parameter.dtype).replace("torch.", "")
        except (StopIteration, AttributeError):
            pass
    info = _cuda_device_info(device_obj)
    line = (
        f"ywk_server: device actual={device_obj} dtype={dtype} "
        f"name={info['name']} uuid={info['uuid']} pci_bus_id={info['pci_bus_id']}"
    )
    sys.stderr.write(line + "\n")
    sys.stderr.flush()
    return line


# --------------------------------------------------------------------------
# 6-0. the background loader (design §4-9 -- decisions.md 105「ポート先行」)
# --------------------------------------------------------------------------
#
# ``IRODORI_PRELOAD=false`` means the upstream ``startup()`` returns without a
# model, so the lifespan yields and **uvicorn binds within a second**.  The load
# itself moves here: one thread, started right after the upstream startup and
# before the yield, calling the very same ``runtime_manager.get()`` the upstream
# uses for preload and for the first speech request.  That matters -- the
# manager holds a ``threading.Lock`` around the load (runtime.py:31-66), so a
# speech request that arrives mid-load **joins this load** instead of starting a
# second one, and ``is_loading`` (``_runtime is None and lock.locked()``) is true
# for exactly the window this thread is inside ``get()``.

#: The loader thread, and the guards that keep there being only one of it.
_loader_thread: threading.Thread | None = None
_loader_lock = threading.Lock()
_loader_started = False
#: Set when the loader has finished, whichever way it went (tests wait on it).
#: 是正・便 G: **これは「今の走行の」事象への別名**である。合図は
#: ``start_runtime_loader`` が走行ごとに作り、糸には引数で渡す＝停止の join
#: (2 s) を超えて生き残った前の走行の糸が、次の走行の合図を触ることはない。
_loader_done = threading.Event()
#: Set at shutdown: the loader must not start precompute/warmup on the way out.
#: 同じく走行ごとの物への別名（前の走行の旗を次の走行が消してしまわない）。
_loader_stop = threading.Event()

#: How long the shutdown path waits for the loader before walking away.  A real
#: load is 20-70 s and shutdown must not hang on it; the thread is a daemon and
#: checks ``_loader_stop`` before it touches anything else.
LOADER_JOIN_TIMEOUT_S = 2.0


def _one_line_reason(exc: BaseException) -> str:
    """The failure as one scrubbed line (contract ⑹「絶対パスは出さない」).

    ``FileNotFoundError: Checkpoint not found: C:\\Users\\...`` is the shape the
    upstream raises, so the reason has to go through ``replace_paths`` before it
    reaches ``/ywk/status`` -- the same rule every other error body obeys (⑶ 3-3).
    """
    text = f"{type(exc).__name__}: {exc}".replace("\r", " ").replace("\n", " ")
    return scrub_text(" ".join(text.split()))


def _loader_note(message: str) -> None:
    """One stderr line in the wrapper's own voice (the ``ywk_server: `` prefix)."""
    sys.stderr.write(f"ywk_server: {message}\n")
    sys.stderr.flush()


def _start_on_start_jobs() -> None:
    """Precompute and warmup on start -- **only after a successful load**.

    Both used to run straight after the upstream startup, which under
    ``preload=true`` meant "the model is in".  Under decisions.md 105 ⑵ that is
    no longer true at that point, so they moved into the loader's success path:
    a failed load must not fire either of them (both would only queue behind a
    ``get()`` that raises again).
    """
    # Precompute first: its items cost 0.37..0.90 s each (research 40 §6-2)
    # against several seconds per warmup shot, so starting it ahead makes it
    # likely that the warmup's speaker shots already go down the latent path.
    # Both threads yield to real requests and both queue on the upstream
    # semaphore, so overlapping is safe -- it is only the ordering that is a
    # preference, not a guarantee.
    if precompute_on_start_enabled():
        try:
            started_pc = start_precompute(ids=None)
        except PrecomputeBusy:  # pragma: no cover -- nothing else can be running yet
            logger.warning("precompute on start: a run is already going")
        else:
            logger.info(
                "precompute on start: id=%s total=%d",
                started_pc["id"],
                started_pc["total"],
            )
    options = warmup_on_start_options()
    if options is not None:
        try:
            started = start_warmup(**options)
        except WarmupBusy:  # pragma: no cover -- nothing else can be running yet
            logger.warning("warmup on start: a run is already going")
        else:
            logger.info(
                "warmup on start: id=%s shots_total=%d",
                started["id"],
                started["shots_total"],
            )


def _loader_is_current() -> bool:
    """Am I still **this** server run's loader?

    是正・便 G: the shutdown path joins for ``LOADER_JOIN_TIMEOUT_S`` (2 s) only,
    and a real load is 20-70 s, so a loader routinely outlives its own run.  Such
    a straggler must not write ``_runtime_error``, must not start precompute or
    warmup, and must not probe the device -- all of those would land on the run
    that came *after* it.  Its own ``stop``/``done`` events are already private
    to it; this is the guard for the module-level state it would otherwise share.
    """
    return _loader_thread is threading.current_thread()


def release_load_reserve() -> str:
    """Hand the load-time GPU reserve back to the driver, once, right after the load.

    The upstream loader moves the fp32 weights to the GPU and casts them to the runtime
    dtype there, so the caching allocator ends the load holding about 3.0 GiB for 1.7 GiB of
    live tensors (measured on both backends, decisions.md 170).  Nothing asks for blocks of
    that size again, so the difference just sits in the pool and in the task manager's meter.
    One ``empty_cache()`` here costs a few milliseconds and no later request pays for it.

    ``YWK_RELEASE_LOAD_RESERVE=0`` keeps the old behaviour.  Returns what happened, for the log.
    """
    if os.environ.get("YWK_RELEASE_LOAD_RESERVE", "1").strip() == "0":
        return "off"
    torch = _torch_or_none()
    if torch is None:
        return "no-torch"
    try:
        if not torch.cuda.is_available():
            return "no-gpu"
        before = int(torch.cuda.memory_reserved())
        torch.cuda.empty_cache()
        after = int(torch.cuda.memory_reserved())
    except Exception as exc:  # noqa: BLE001 -- a courtesy; the load itself has already succeeded
        return "error: " + _one_line_reason(exc)
    return f"{before // (1024 * 1024)} -> {after // (1024 * 1024)} MiB reserved"


def trim_working_set() -> str:
    """Give the pages that only the load touched back to Windows, once.

    Loading touches about 2 GiB of host memory (imports, the CUDA / ROCm libraries, the
    weights on their way to the GPU).  Serving touches very little of it again: after one
    trim, 24 sentences brought 123 MiB back and took the same time (Radeon 8060S,
    decisions.md 170).  Without the trim the rest stays resident until Windows runs short.

    This lowers what sits in physical memory, not the commit charge.  ``YWK_TRIM_WORKING_SET=0``
    turns it off (the launcher reads the same name for itself).  Returns what happened, for the log.
    """
    if os.environ.get("YWK_TRIM_WORKING_SET", "1").strip() == "0":
        return "off"
    if os.name != "nt":
        return "not-windows"
    try:
        import ctypes

        kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
        psapi = ctypes.WinDLL("psapi", use_last_error=True)
        kernel32.GetCurrentProcess.restype = ctypes.c_void_p
        psapi.EmptyWorkingSet.argtypes = [ctypes.c_void_p]
        psapi.EmptyWorkingSet.restype = ctypes.c_int
        if not psapi.EmptyWorkingSet(kernel32.GetCurrentProcess()):
            return f"failed (winerror {ctypes.get_last_error()})"
    except Exception as exc:  # noqa: BLE001 -- a courtesy; never a reason to fail the load
        return "error: " + _one_line_reason(exc)
    return "done"


def _load_runtime_body(
    manager: Any, done: threading.Event, stop: threading.Event
) -> None:
    """The loader thread.  Three stderr lines, one of them the upstream's.

    ⑴ ``runtime load started`` -- ours, the moment the port is open.
    ⑵ ``runtime loaded in %.2fs`` -- **the upstream's own** (runtime.py:63), and
       the line the launcher's ``ServerLogParser`` keys ``RuntimeLoaded`` off.
       ``main()`` calls ``logging.basicConfig(level=INFO)`` and uvicorn's
       ``LOGGING_CONFIG`` leaves the root logger alone (``disable_existing_loggers``
       is false), so it still reaches stderr from this thread.
    ⑶ ``runtime load failed: <reason>`` -- ours, and the same one line that goes
       into ``/ywk/status.runtime.error``.  **The process stays alive** (105 ⑴).

    ``done`` and ``stop`` are **this run's** events, handed in as arguments -- see
    ``_loader_is_current``.
    """
    global _runtime_error
    try:
        _loader_note("runtime load started in the background (decisions.md 105)")
        try:
            manager.get()
        except BaseException as exc:  # noqa: BLE001 -- the reason is the product here
            reason = _one_line_reason(exc)
            if stop.is_set() or not _loader_is_current():
                return
            _runtime_error = reason
            _loader_note(f"runtime load failed: {reason}")
            return
        # **Everything after the load is guarded by the stop flag** (105 ⑵ の
        # 「成功の後にしか走らない」三つは device の 1 行も含む)：停止の後に
        # 載り終えた糸が、死にかけの process で GPU を叩いて stderr に書くのを防ぐ。
        if stop.is_set() or not _loader_is_current():
            return
        # patches/0004＝重みを 1 本ずつ GPU へ流す読み方が通ったか、今までの読み方に戻ったか（理由つき）。
        _loader_note(
            "model weights: "
            + str(getattr(sys.modules.get("irodori_tts.inference_runtime"), "LAST_MODEL_LOAD", "unknown"))
        )
        _loader_note("load reserve released: " + release_load_reserve())
        _loader_note("working set trimmed: " + trim_working_set())
        note_device_once()
        _start_on_start_jobs()
    finally:
        done.set()


def start_runtime_loader() -> threading.Thread | None:
    """Start the one loader thread.  **Idempotent** -- never two loads.

    Called from ``ywk_lifespan`` before the yield.  Returns the thread (the same
    one on every later call) so a test can join it.

    The manager is read **here**, not inside the thread: the loader loads the
    runtime of the server that started it, and nothing that happens after the
    port opens can point it at a different one.  The two events are made here for
    the same reason -- one run, one pair (是正・便 G).
    """
    global _loader_thread, _loader_started, _loader_done, _loader_stop, _runtime_error
    manager = upstream.runtime_manager
    with _loader_lock:
        if _loader_started:
            return _loader_thread
        _loader_started = True
        done = threading.Event()
        stop = threading.Event()
        _loader_done = done
        _loader_stop = stop
        # **Cleared before the thread runs**, not inside it: between ``start()``
        # and the thread's first statement a ``/ywk/status`` sample would
        # otherwise read the *previous* run's reason next to ``loading=true``
        # (契約に無い三つ組＝裁定 105 ⑵).
        _runtime_error = None
        thread = threading.Thread(
            target=_load_runtime_body,
            args=(manager, done, stop),
            name="ywk-runtime-loader",
            daemon=True,
        )
        _loader_thread = thread
    thread.start()
    return thread


def reset_runtime_loader(timeout: float = LOADER_JOIN_TIMEOUT_S) -> None:
    """Put the loader back to "never started" (one server run = one loader).

    ``ywk_lifespan`` calls this on the way in, so a second run in the same
    interpreter -- which is what every ``TestClient`` in the contract tests is --
    gets its own loader instead of inheriting the previous run's flag.

    The events are **not** cleared here: they belong to the run that is ending.
    ``done`` is set so that nothing is left waiting on a run that is over, and
    ``stop`` stays set so a straggler still reads "stop" after it wakes up.  The
    next ``start_runtime_loader`` makes a fresh pair.
    """
    global _loader_thread, _loader_started
    _loader_stop.set()
    thread = _loader_thread
    if thread is not None and thread.is_alive() and thread is not threading.current_thread():
        thread.join(timeout=timeout)
    with _loader_lock:
        _loader_thread = None
        _loader_started = False
    _loader_done.set()


_upstream_lifespan = getattr(app.router, "lifespan_context", None)

if _upstream_lifespan is not None:

    @asynccontextmanager
    async def ywk_lifespan(scoped_app: Any):  # noqa: ANN201
        global _warmup_loop
        async with _upstream_lifespan(scoped_app):
            # Runs straight after the upstream startup() -- which under
            # ``preload=false`` (decisions.md 105 ⑴) loaded nothing -- and
            # **before uvicorn binds**: the port opens as soon as this yields.
            #
            # The warmup thread queues on the upstream's asyncio semaphore, so
            # it needs the loop the server actually runs on (§7).  The
            # precompute worker (§8) borrows the same handle for the same
            # reason.  Both are started by the loader, so the handle has to be
            # in place before the loader is.
            _warmup_loop = asyncio.get_running_loop()
            # 裁定 160・検分の是正 2＝上流の run_in_executor(None, …) が使う既定の pool を 2 本に絞る
            # （スレッドごとの BLAS 作業領域＝ROCm 76 MiB／CUDA 8 MiB が積み上がるのを止める＝bounded_executor）。
            _warmup_loop.set_default_executor(bounded_executor())
            if CPU_BACKEND is not None:
                CPU_BACKEND.resume()
            reset_runtime_loader()
            start_runtime_loader()
            try:
                yield
            finally:
                # Stop first, then join briefly: the loader checks the flag
                # before it starts precompute/warmup, so a load still running at
                # shutdown cannot revive either of them behind us.
                _loader_stop.set()
                thread = _loader_thread
                if thread is not None and thread.is_alive():
                    thread.join(timeout=LOADER_JOIN_TIMEOUT_S)
                _warmup_cancel.set()
                _precompute_cancel.set()
                with _pending_cond:
                    _pending_cond.notify_all()
                if CPU_BACKEND is not None:
                    # The child would follow this process anyway (job object);
                    # this ends it without waiting for that.
                    CPU_BACKEND.shutdown()
                _warmup_loop = None

    app.router.lifespan_context = ywk_lifespan


def model_block() -> dict[str, Any]:
    """The ``model`` object of ``GET /ywk/status`` and ``GET /params``.

    ``sound_key`` changes whenever a start-up setting changes the sound of one
    and the same request; the 本体 puts it into the key of its audio cache.  Like
    ``family`` it comes from the configuration alone: a value that moved when
    the load finishes would throw that cache away on every start.
    """
    block: dict[str, Any] = ywk_params.model_info(current_variant())
    label = ywk_params.variant_label(current_variant())
    if label is not None:
        # What to call the way of running in front of the user (the app's own word).
        block["variant_label"] = label
    if block["family"] == FAMILY_V5:
        # No backend = a test that only borrows the name of the variant.
        return block if CPU_BACKEND is None else {**block, **CPU_BACKEND.describe()}
    live = upstream.settings
    render = {
        "variant": current_variant(),
        "precision": str(live.model_precision).strip().lower(),
        "codec_precision": str(live.codec_precision).strip().lower(),
    }
    return {
        **block,
        "sound_key": "/".join([block["name"].rsplit("/", 1)[-1], *render.values()]),
        "render": {**render, "caption_voice": "per_request"},
    }


@app.get("/params")
def ywk_get_params() -> dict[str, Any]:
    """Design §4-2.  200 with no model loaded; checkpoint-dependent欄 are null."""
    live = upstream.settings
    runtime = _live_runtime()
    model = model_block()
    family = model["family"]
    return {
        "schema": ywk_params.SCHEMA,
        "engine": ywk_params.ENGINE,
        "version": YWK_VERSION,
        # The same object as ``/ywk/status.model``, next to the fields it governs.
        "model": model,
        "model_loaded": bool(getattr(upstream.runtime_manager, "is_loaded", False)),
        "checkpoint": {
            # On v5 the setting still names the v4 checkpoint, on purpose: the
            # baked v4 latents are compared against it (``_params_match``) and
            # must not all turn stale.  Only what is shown differs.
            "hf": model["name"] if family == FAMILY_V5 else live.hf_checkpoint,
            "max_text_len": getattr(runtime, "default_text_max_len", None),
            "max_caption_len": getattr(runtime, "default_caption_max_len", None),
            "ref_max_seconds": getattr(runtime, "default_max_ref_seconds", None),
        },
        "request": ywk_params.build_request_params(live, runtime, family),
        "irodori": ywk_params.build_irodori_params(live, runtime, family),
        "rules": ywk_params.build_rules(family),
        "prefetch": {"available": False, "planned": "/ywk/prefetch"},
    }


def _cuda_device_info(device: Any) -> dict[str, Any]:
    """Name / uuid / pci_bus_id / hip / gcn_arch of the device the model is on.

    ROCm's torch reports device type ``cuda`` too, so the same four lines serve
    both machines; the two that tell them apart are ``hip``
    (``torch.version.hip`` -- ``null`` on a CUDA build) and ``gcn_arch``
    (``get_device_properties(i).gcnArchName``, e.g. ``gfx1151`` -- the attribute
    does not exist on a CUDA build, so ``getattr`` leaves it ``null``).
    ``research/lab/notes/29-gpu-designation-lab.md`` :317 has the live tuple.
    """
    info: dict[str, Any] = {
        "name": None,
        "uuid": None,
        "pci_bus_id": None,
        "hip": None,
        "gcn_arch": None,
    }
    if device is None or getattr(device, "type", None) != "cuda":
        return info
    try:
        import torch  # noqa: PLC0415

        index = device.index if device.index is not None else torch.cuda.current_device()
        props = torch.cuda.get_device_properties(index)
        info["name"] = getattr(props, "name", None)
        uuid_value = getattr(props, "uuid", None)
        info["uuid"] = None if uuid_value is None else str(uuid_value)
        # 裁定 87 ⑵: string|null, never a bare int.  ROCm's properties carry an
        # ``int`` here and CUDA's a ``str``; letting that difference out would
        # make the launcher's one field two types depending on the machine.
        bus_id = getattr(props, "pci_bus_id", None)
        info["pci_bus_id"] = None if bus_id is None else str(bus_id)
        info["hip"] = getattr(torch.version, "hip", None)
        info["gcn_arch"] = getattr(props, "gcnArchName", None)
    except Exception:  # noqa: BLE001 -- status must never fail
        pass
    return info


# ---- memory (裁定 87 ⑴ / 67 ⑵⑶) -----------------------------------------
#
# The launcher polls ``/ywk/status`` every two seconds and draws three things
# from this field: 使用量 = ``allocated``, 占有量 = ``reserved``, and the whole
# card = ``gpu_used``/``gpu_total``.  The first three come from torch's own
# allocator and describe *this process*; ``mem_get_info`` (the same call on
# ROCm) describes the **card**, other processes included -- which is why the
# two disagree and why 裁定 87 names them apart.  ``docs/radeon.md`` §3 has the
# in-process numbers and §7-7 the OS-side ones for the same machine.
#
# Everything here is best effort: a status route that 500s because a memory
# probe threw would take the launcher's whole status pane with it, so a failure
# lands as one line in ``memory.error`` and the numbers stay ``null``.

#: 裁定 87 ⑴ verbatim, in the state that says "nothing could be read".  Bytes.
_MEMORY_EMPTY: dict[str, Any] = {
    "device": None,
    "allocated": None,
    "reserved": None,
    "max": None,
    "gpu_total": None,
    "gpu_free": None,
    "gpu_used": None,
    "limit": None,
    "latents": {},
    "latents_total": 0,
}


def _one_line(exc: BaseException) -> str:
    """``TypeName: message`` on one line, absolute paths folded (⑶ 3-3)."""
    return scrub_text(" ".join(f"{type(exc).__name__}: {exc}".split()))


def _latent_sizes(voice_ids: Any) -> tuple[dict[str, int], int]:
    """``latents/<stem>.pt`` sizes keyed by speaker id, plus their sum.

    Keyed by *speaker id* rather than by file, so a ``.pt`` whose speaker is
    gone from the ledger does not show up as a row nobody can act on -- and a
    speaker that was never baked is simply absent (裁定 87 ⑴), which is what
    lets the launcher tell "0 バイト" from "焼いていない".
    """
    sizes: dict[str, int] = {}
    total = 0
    if not voice_ids:
        return sizes, total
    root = latents_dir()
    for voice_id in voice_ids:
        name = str(voice_id)
        path = root / f"{latent_stem(name)}.pt"
        # ``is_file`` and not ``exists``: a directory sitting on that name would
        # otherwise be reported as a 0 バイト latent, which reads as "baked and
        # empty" instead of "not baked".
        if not path.is_file():
            continue
        try:
            size = path.stat().st_size
        except OSError:
            continue  # vanished between the two calls: leave the speaker out
        sizes[name] = int(size)
        total += int(size)
    return sizes, total


def memory_snapshot(device: Any = None, voice_ids: Any = None) -> dict[str, Any]:
    """``/ywk/status.memory`` (裁定 87 ⑴).  Every number is **bytes**.

    ``device`` is the *actual* device the model sits on (``None`` when nothing
    is loaded), and ``voice_ids`` the ids of the speaker list the same response
    is already carrying -- passed in rather than re-read so this costs a few
    ``stat`` calls, not a second pass over ``voices.json``.

    On CPU or with no model in, the seven numeric fields stay ``null`` (six
    measurements, plus ``limit`` which is null whenever no limit is configured) and only
    ``latents`` is answered: the baked ``.pt`` files exist regardless of what is
    loaded, and the launcher shows their size even before the server is ready.
    """
    snapshot: dict[str, Any] = dict(_MEMORY_EMPTY)
    snapshot["latents"] = {}  # never hand out the module-level dict itself
    reasons: list[str] = []

    try:
        snapshot["latents"], snapshot["latents_total"] = _latent_sizes(voice_ids)
    except Exception as exc:  # noqa: BLE001 -- a status field must never fail
        reasons.append(_one_line(exc))

    if device is not None:
        snapshot["device"] = str(device)
    if device is not None and getattr(device, "type", None) == "cuda":
        # 裁定 160＝設定「GPU メモリの上限」（無ければ null）。allocator の実測ではなく起動時に写した上限
        # そのもの＝本体や診断の道具が読む欄（ランチャの帯には出さない）。torch を触らないので try の外
        # ＝測定の 1 つが投げても「制限なし」に化けない（検分の是正）。
        limit = ALLOCATOR_FLAGS.get("gpu_memory_limit_bytes")
        snapshot["limit"] = int(limit) if isinstance(limit, int) and limit > 0 else None
        try:
            import torch  # noqa: PLC0415

            index = device.index
            if index is None:
                index = torch.cuda.current_device()
            # This process, from torch's allocator.
            snapshot["allocated"] = int(torch.cuda.memory_allocated(index))
            snapshot["reserved"] = int(torch.cuda.memory_reserved(index))
            snapshot["max"] = int(torch.cuda.max_memory_allocated(index))
            # The whole card, other processes included.
            free, total = torch.cuda.mem_get_info(index)
            snapshot["gpu_total"] = int(total)
            snapshot["gpu_free"] = int(free)
            snapshot["gpu_used"] = int(total) - int(free)
        except Exception as exc:  # noqa: BLE001 -- ditto
            reasons.append(_one_line(exc))

    stamp = datetime.now(timezone.utc).isoformat(timespec="milliseconds")
    snapshot["sampled_at"] = stamp.replace("+00:00", "Z")
    # Only on failure, and only ever one line: 裁定 87 ⑴'s verbatim shape is the
    # healthy shape, and an absent key reads as null to the launcher either way.
    if reasons:
        snapshot["error"] = " / ".join(reasons)
    return snapshot


@app.get("/ywk/status")
def ywk_status() -> dict[str, Any]:
    """Design §4-3.  ``device.actual`` is read from the model, not echoed."""
    torch = _torch_or_none()

    live = upstream.settings
    manager = upstream.runtime_manager
    runtime = _live_runtime()
    #: Read once: the two flags have to describe the *same* instant, or a load
    #: that finishes between the reads would answer ``{loaded:false, loading:false}``.
    _runtime_loaded = bool(getattr(manager, "is_loaded", False))
    _runtime_loading = bool(getattr(manager, "is_loading", False))

    actual: str | None = None
    precision = live.model_precision
    device_obj = None
    if runtime is not None:
        device_obj = getattr(runtime, "model_device", None)
        model = getattr(runtime, "model", None)
        if model is not None:
            try:
                parameter = next(model.parameters())
                device_obj = parameter.device
                # By name, so that this line needs no torch to compare against.
                dtype = str(parameter.dtype)
                precision = {"torch.float32": "fp32", "torch.bfloat16": "bf16"}.get(dtype, dtype)
            except (StopIteration, AttributeError):
                pass
        if device_obj is not None:
            actual = str(device_obj)

    # Same list the two voice routes serve, so a broken voices.json reports the
    # same "1 件 (デフォルト) ＋ 理由" here instead of a different number.
    voices, voices_error = _voice_list_with_reason()

    return {
        "engine": ywk_params.ENGINE,
        "version": YWK_VERSION,
        "variant": current_variant(),
        "upstream": {"irodori_tts": UPSTREAM_IRODORI_TTS, "server": UPSTREAM_SERVER},
        # Which model family answers (docs/design/cpu-fast.md §4-1).  From the
        # configuration, so it is right before the load as well; an absent field
        # means v4.
        "model": model_block(),
        "host": live.host,
        "port": live.port,
        # Whose answer this is.  Under decisions.md 105 the port opens in under
        # a second, so the "someone else is holding it" window is small -- but it
        # did not close: a stranger that already owns the port answers while our
        # child is still starting, and our child then dies on bind.  Without this
        # field the launcher reads the stranger's numbers as its own child's
        # (裁定 67 ⑶ の状態帯) and promotes on someone else's readiness.  One
        # integer lets it compare against the pid it started.  Not a path and not
        # a secret: it is the same number the OS already shows in the task list.
        "pid": os.getpid(),
        # 裁定 105 ⑵ の三つ組はこの 3 行が全部＝**読込中は error が null**・
        # **載っている個体に error は無い**・失敗だけが
        # ``{loaded:false, loading:false, error:<理由 1 行>}``。
        # 是正・便 G: 上流の ``RuntimeManager.get()`` は失敗の後も要求ごとに
        # 遣り直す（runtime.py:31-66）ので、遣り直しの最中は ``is_loading`` が真の
        # まま ``_runtime_error`` に前回の理由が残る。それを其のまま出すと
        # ``{false, true, <理由>}`` という契約に無い三つ組になり、ランチャは
        # 読込中の個体を Failed へ落とす。ここで畳む。
        "runtime": {
            "loaded": _runtime_loaded,
            "loading": _runtime_loading,
            "error": None if (_runtime_loaded or _runtime_loading) else _runtime_error,
        },
        "device": dict(
            configured=live.model_device,
            codec_configured=live.codec_device,
            actual=actual,
            precision=precision,
            **_cuda_device_info(device_obj),
            # 契約 ⑽ 10-3: the same id ``GET /ywk/gpus`` lists (an echo of what
            # the launcher passed; ``None`` when it passed nothing).
            id=gpu_id_from_env(),
        ),
        # 契約 ⑽: where the launcher's control endpoint is.  Adding the field
        # keeps ``schema`` (契約 ⑻); its absence is how an older build is told.
        "control": {"port": control_port_from_env()},
        "torch": {
            # All three ``null`` where there is no torch (the v5 family).
            "version": None if torch is None else torch.__version__,
            "cuda": None if torch is None else getattr(torch.version, "cuda", None),
            "hip": None if torch is None else getattr(torch.version, "hip", None),
        },
        # Only the last path segment: design §4-3 forbids absolute paths here.
        "voices": {
            "count": len(voices),
            "dir": live.voices_dir.expanduser().name,
            "error": voices_error,
            # 裁定 160＝本体から受けてまだ登録していない参照ボイスの件数
            # （``queued``＋``registering``）。**欄を足すだけなので ``schema`` は上げない**
            # （契約 ⑧）。ランチャは 2 秒ごとの標本でここを見て、正なら受け箱を処理する。
            "inbox": inbox_pending_count(),
        },
        # decisions.md 166: the app's own reading dictionary (<data>/dictionary.json).
        # Count and one error line only; adding the field keeps ``schema`` (契約 ⑻).
        "dictionary": ywk_dictionary.status_snapshot(_dictionary_file()),
        # 裁定 87 ⑴: the speaker ids come from the list built just above, so the
        # latents table is answered from the same reading of voices.json.
        "memory": memory_snapshot(device_obj, [item["id"] for item in voices]),
        # 決裁 130 Q4（v2.0）: 本体が読み上げに使っている間、ランチャは〔しゃべらせる〕を
        # 譲る。**新しい計数は 1 つも書かない**＝暖機の優先度判定が既に持っている
        # ``pending_real_requests()`` そのもの（本物の ``POST /v1/audio/speech`` だけ・
        # 暖機と事前計算の射は数えない＝⑺ 7-2 と同じ数）。名詞の下に置くのは
        # ``warmup``／``precompute`` と揃えるため＝top-level の ``in_flight`` では
        # 読み手が「何の in flight か」を取り違える。**欄の追加は schema を上げない**
        # （契約 ⑻）。整数 1 つなので絶対パスも秘密も載らない。
        "requests": {"in_flight": pending_real_requests(), "quiesced": is_quiesced()},
        # 2026-12-23: 「生きているが合成が壊れている」の申告（5c）。**欄の追加は
        # schema を上げない**（契約 ⑻）・``runtime.error`` の意味は動かさない。
        "synthesis": synthesis_snapshot(),
        # decisions.md 172: "slow because the GPU memory is contended" (5d).
        # The launcher repeats this object at the top level of ``/ywk/control``.
        "gpu_pressure": gpu_pressure_snapshot(),
        "warmup": warmup_snapshot(),
        "precompute": precompute_snapshot(),
    }


# --------------------------------------------------------------------------
# 7. warmup (便 C 設計書 §2-3)
#
# Why it exists: on gfx1151 the first shot of an *unseen shape* pays MIOpen's
# algorithm search.  Two layers, both measured in research/lab/notes/40:
# the on-disk user db (11.2 s cold against 2.5 s warm, and it survives a restart
# -- §5-1/§5-2) and a per-process residue in ``decode_latent`` (+0.18..0.61 s,
# §5-1).  A shape is set by the output latent frame count (40 ms per frame) and,
# separately, by each reference clip's length -- the first VOICEROID2 reference
# of a session cost 14.8 s (decisions.md 40).  So the plan is: the ``seconds``
# stages first (no_ref, cheap, they warm the decoder), then one short shot per
# speaker the launcher names (natural length, the point being the reference).
#
# How it runs: one background thread calls the upstream's own synthesis path
# -- ``SpeechRequest`` -> ``_resolve_voice`` -> ``_build_sampling_request`` ->
# ``_synthesize_once`` -- rather than looping back through HTTP.  Nothing in the
# wrapper's whitelist is bypassed that matters (the bodies are ours), and going
# through ``_synthesize_once`` keeps the upstream's ``empty_cache_interval``
# accounting honest.  Serialisation is the upstream's own
# ``_acquire_synthesis_slot`` -- an **asyncio** Semaphore (app.py:523-547), not a
# threading one, so it is acquired on the server's event loop with
# ``run_coroutine_threadsafe``.  The wav is dropped on the floor.
# --------------------------------------------------------------------------

#: The stages 便 C fires by default: 4 / 8 / 12 s of output (research 40 §3 --
#: three stages cost 6.25 s together and cover the everyday range).
WARMUP_STAGES: tuple[float, ...] = (4.0, 8.0, 12.0)
WARMUP_TEXT = "暖機です。"
#: The one shot of a v5 warmup.
WARMUP_V5_SECONDS = 1.5

#: How long a shot waits for the real requests to drain before it fires anyway.
#: 設計書 §2-3: "最大 30 s・以後 1 射だけ撃って再確認".
WARMUP_QUIET_WAIT_S = 30.0

_WARMUP_MAX_STAGES = 12
_WARMUP_MAX_VOICES = 64
_WARMUP_MAX_SECONDS = 60.0
_WARMUP_MAX_TEXT_CHARS = 200
#: Attempts per shot when the upstream synthesis queue answers "full" (503).
_WARMUP_SLOT_ATTEMPTS = 3

_warmup_lock = threading.Lock()
_warmup_cancel = threading.Event()
_warmup_thread: threading.Thread | None = None

#: The server's event loop, captured in the lifespan.  ``None`` before startup
#: and after shutdown -- and in a unit test that drives the runner directly, in
#: which case the warmup simply does not queue on the upstream semaphore.
_warmup_loop: Any = None

_WARMUP_IDLE: dict[str, Any] = {
    "state": "idle",
    "id": None,
    "shots_done": 0,
    "shots_total": 0,
    "started_at": None,
    "finished_at": None,
    "last_shot": None,
    "error": None,
}
_warmup: dict[str, Any] = dict(_WARMUP_IDLE)

#: Real ``POST /v1/audio/speech`` calls in flight.  The warmup thread waits on
#: this reaching zero before each shot; the counter is the whole of the priority
#: mechanism (設計書 §2-3).
_pending_cond = threading.Condition()
_pending_real_requests = 0


class WarmupBusy(Exception):
    """A run is already going; the POST answers 409 (設計書 §2-3)."""

    def __init__(self, run_id: str | None) -> None:
        super().__init__(run_id or "")
        self.id = run_id


class _SlotBusy(Exception):
    """The upstream synthesis queue would not hand out a slot in time."""


def pending_real_requests() -> int:
    return _pending_real_requests


# --------------------------------------------------------------------------
# 7a. "no more requests" (契約 ⑽ 10-4 の draining)
#
# Before the launcher takes this process down (休止・GPU の切り替え) it waits for
# the synthesis that is already running.  Without a word from the launcher the
# app keeps sending new ones into that wait: the count never reaches zero, the
# wait runs to its limit, and whatever is running at the end is cut off.  So the
# launcher says "no more" first, and from then on a new request is refused at
# once with the same 503 the app already reads as "busy, not broken".  The flag
# is one-way in practice -- the process is about to be killed -- but ``DELETE``
# puts it back, for a launcher that changed its mind.
# --------------------------------------------------------------------------

_quiesced = False

QUIESCED_MESSAGE = "休止か GPU の切り替えの準備をしています。新しい読み上げは受け付けていません。"

#: Seconds.  The launcher waits for the running synthesis up to 5 s when its own
#: window asked and up to 15 s by default when the control port did, and then
#: takes this process down.  So 5 s is the shortest wait that is not simply the
#: same answer again after a switch made in the window, and it comes back three
#: times at most in the other case.  It is no promise: by then the port may be
#: closed, and 18089 ``/ywk/control`` is what says when to send again.
QUIESCED_RETRY_AFTER_S = 5

#: ``X-Ywk-Quiesced`` tells this 503 from the others with the same ``code``
#: (the queue is full, the model took too long to load), which do not carry it.
QUIESCED_HEADERS = {"Retry-After": str(QUIESCED_RETRY_AFTER_S), "X-Ywk-Quiesced": "1"}


def is_quiesced() -> bool:
    return _quiesced


def set_quiesced(value: bool) -> None:
    global _quiesced
    _quiesced = bool(value)


def _quiesce_answer(request: Request, value: bool):  # noqa: ANN202
    # Same guard as the intake route (⑷ 4-5): a browser page must not be able
    # to silence the reader by posting here.
    for header in ("origin", "referer"):
        if (request.headers.get(header) or "").strip():
            return ywk_error(
                "this port does not accept browser-originated writes",
                status_code=403,
                code="ywk_browser_origin",
            )
    set_quiesced(value)
    return {"quiesced": is_quiesced(), "in_flight": pending_real_requests()}


@app.post("/ywk/quiesce")
def ywk_quiesce(request: Request):  # noqa: ANN201
    """ランチャの口。本体は叩かない（契約 ⑽ 10-4）."""
    return _quiesce_answer(request, True)


@app.delete("/ywk/quiesce")
def ywk_unquiesce(request: Request):  # noqa: ANN201
    return _quiesce_answer(request, False)


class _real_request_in_flight:  # noqa: N801 -- a context manager used as a verb
    """One real request's hold on the counter.  ``release`` is idempotent.

    Idempotent because the SSE path does not release at the ``with`` block's
    end: ``ywk_create_speech`` hands the hold to the response's body iterator,
    which releases in its ``finally``.  One holder, one decrement, whichever of
    the two ends first.
    """

    def __init__(self) -> None:
        self._held = False

    def __enter__(self) -> _real_request_in_flight:
        global _pending_real_requests
        with _pending_cond:
            _pending_real_requests += 1
            self._held = True
        return self

    def release(self) -> None:
        global _pending_real_requests
        with _pending_cond:
            if not self._held:
                return
            self._held = False
            _pending_real_requests = max(0, _pending_real_requests - 1)
            if _pending_real_requests == 0:
                _pending_cond.notify_all()

    def __exit__(self, *_exc: Any) -> None:
        self.release()
        return None


def _wait_until_quiet(timeout: float, *, cancel: threading.Event | None = None) -> bool:
    """Block until no real request is in flight.  True if it went quiet.

    False means the deadline passed (or the run was cancelled): the caller fires
    one shot anyway and asks again, which is what bounds the wait a real request
    can suffer at one warmup shot rather than a whole plan.

    ``cancel`` is **the caller's own** cancel flag -- the warmup passes
    ``_warmup_cancel``, the precompute ``_precompute_cancel``.  It used to read
    ``_warmup_cancel`` unconditionally, which broke the 裁定 65 discipline in
    both directions: a precompute's ``DELETE`` could not break the wait (the
    cancel landed up to ``PRECOMPUTE_QUIET_WAIT_S``＝30 s later, and the route's
    ``notify_all`` was a no-op), and a warmup cancelled once left the flag set,
    after which the precompute stopped yielding to real requests at all
    (契約 ⑺ 7-3 の「本物が走っている間は次の 1 件の前で待つ」).  Passing ``None``
    means "no run owns this wait": it waits out the whole timeout.
    """
    deadline = time.monotonic() + max(0.0, float(timeout))
    with _pending_cond:
        while _pending_real_requests > 0:
            if cancel is not None and cancel.is_set():
                return False
            remaining = deadline - time.monotonic()
            if remaining <= 0:
                return False
            _pending_cond.wait(timeout=min(remaining, 0.2))
        return True


def warmup_plan(stages: Any, voices: Any) -> list[dict[str, Any]]:
    """The shot list: every ``seconds`` stage first, then one shot per speaker.

    One short shot on v5, whatever was asked: there are no kernels to search for
    per length or per speaker, only pages to touch for the first time.
    """
    if current_model_family() == FAMILY_V5:
        return [{"kind": "no_ref", "key": f"{WARMUP_V5_SECONDS:g}s", "seconds": WARMUP_V5_SECONDS}]
    shots: list[dict[str, Any]] = []
    for seconds in stages:
        value = float(seconds)
        shots.append({"kind": "no_ref", "key": f"{value:g}s", "seconds": value})
    for voice in voices:
        shots.append({"kind": "voice", "key": str(voice), "seconds": None})
    return shots


def warmup_snapshot() -> dict[str, Any]:
    """``/ywk/status.warmup`` (設計書 §2-3).

    ``shots`` repeats ``shots_done`` under the name 便 A's ``/ywk/status`` already
    promised (contract ⑹); the launcher may read either.
    """
    with _warmup_lock:
        state = dict(_warmup)
    started = state.pop("started_at")
    finished = state.pop("finished_at")
    if started is None:
        elapsed = 0.0
    else:
        elapsed = round((finished if finished is not None else time.monotonic()) - started, 3)
    state["elapsed_s"] = elapsed
    state["shots"] = state["shots_done"]
    return state


def start_warmup(
    *,
    stages: Any = WARMUP_STAGES,
    voices: Any = (),
    text: str = WARMUP_TEXT,
) -> dict[str, Any]:
    """Start one run in a background thread.  Raises :class:`WarmupBusy`."""
    global _warmup_thread

    shots = warmup_plan(stages, voices)
    run_id = uuid.uuid4().hex[:12]
    with _warmup_lock:
        if _warmup["state"] == "running":
            raise WarmupBusy(_warmup["id"])
        _warmup.update(
            state="running",
            id=run_id,
            shots_done=0,
            shots_total=len(shots),
            started_at=time.monotonic(),
            finished_at=None,
            last_shot=None,
            error=None,
        )
    _warmup_cancel.clear()
    thread = threading.Thread(
        target=_warmup_run,
        args=(run_id, shots, str(text)),
        name="ywk-warmup",
        daemon=True,
    )
    _warmup_thread = thread
    try:
        thread.start()
    except RuntimeError as exc:  # out of threads: do not leave the record "running"
        _finish_warmup(run_id, "failed", scrub_text(f"{type(exc).__name__}: {exc}"))
        raise
    return {"id": run_id, "shots_total": len(shots), "state": "running"}


def _finish_warmup(run_id: str, state: str, error: str | None) -> None:
    with _warmup_lock:
        if _warmup["id"] != run_id:  # a newer run owns the record
            return
        _warmup["state"] = state
        _warmup["error"] = error
        _warmup["finished_at"] = time.monotonic()


def _clear_cancel_flag(
    flag: threading.Event, lock: threading.Lock, record: dict[str, Any], run_id: str
) -> None:
    """Drop a run's cancel flag when that run ends.

    The flag is **a signal to the thread that is running**, not a property of
    the process: leaving it set after the run finished made every later
    ``_wait_until_quiet`` return "not quiet" at once, so the next background job
    stopped yielding to real requests.  The ownership check under the record's
    own lock is what keeps this from clearing a *newer* run's cancel: ``start_*``
    writes the new id under the same lock, and ``DELETE`` can only set the flag
    for a run whose id is already in the record.
    """
    with lock:
        if record["id"] == run_id:
            flag.clear()


def _warmup_run(run_id: str, shots: list[dict[str, Any]], text: str) -> None:
    try:
        _warmup_run_shots(run_id, shots, text)
    finally:
        _clear_cancel_flag(_warmup_cancel, _warmup_lock, _warmup, run_id)
        # The first shots touch their own one-time pages (kernel selection, lazy imports):
        # hand those back too, so the process settles at what serving really uses.
        trim_working_set()


def _warmup_run_shots(run_id: str, shots: list[dict[str, Any]], text: str) -> None:
    total = len(shots)
    for index, shot in enumerate(shots, start=1):
        if _warmup_cancel.is_set():
            _finish_warmup(run_id, "cancelled", None)
            return
        quiet = _wait_until_quiet(WARMUP_QUIET_WAIT_S, cancel=_warmup_cancel)
        if _warmup_cancel.is_set():
            _finish_warmup(run_id, "cancelled", None)
            return
        if not quiet:
            # 設計書 §2-3: after the 30 s ceiling fire *one* shot and ask again,
            # so a busy server still warms up instead of stalling forever.
            logger.info(
                "warmup shot %d/%d fires with %d real request(s) still in flight",
                index,
                total,
                pending_real_requests(),
            )
        started = time.perf_counter()
        try:
            _fire_warmup_shot(shot, text)
        except Exception as exc:  # noqa: BLE001 -- a warmup must not kill the server
            # The audio check's line starts with its marker, bare: the launcher
            # reads the first word, and a type name in front would hide it.
            message = scrub_text(
                str(exc) if isinstance(exc, WarmupAudioBroken) else f"{type(exc).__name__}: {exc}"
            )
            logger.warning(
                "warmup shot %d/%d failed: kind=%s key=%s error=%s",
                index,
                total,
                shot["kind"],
                shot["key"],
                message,
            )
            # A cancel that lands while a shot is retrying for a slot is a
            # cancel, not a failure.
            _finish_warmup(
                run_id,
                "cancelled" if _warmup_cancel.is_set() else "failed",
                None if _warmup_cancel.is_set() else message,
            )
            return
        elapsed_ms = (time.perf_counter() - started) * 1000.0
        last = {
            "kind": shot["kind"],
            "key": shot["key"],
            "seconds": shot["seconds"],
            "ms": round(elapsed_ms, 1),
        }
        with _warmup_lock:
            if _warmup["id"] != run_id:
                return
            _warmup["shots_done"] = index
            _warmup["last_shot"] = last
        # One line per shot (設計書 §2-3).
        logger.info(
            "warmup shot %d/%d kind=%s key=%s seconds=%s ms=%.0f",
            index,
            total,
            shot["kind"],
            shot["key"],
            "-" if shot["seconds"] is None else f"{shot['seconds']:g}",
            elapsed_ms,
        )
    _finish_warmup(run_id, "done", None)


#: Prefix of the reason line when a warmup shot ran but the audio it produced
#: cannot be speech.  The launcher keys its red band on this marker.
AUDIO_CHECK_MARKER = "ywk_audio_check"

#: Anything quieter than this at its loudest sample is silence.  Real speech
#: peaks four or five orders of magnitude above it; exact zeros are what a GPU
#: that silently computes nothing hands back.
_AUDIO_CHECK_MIN_PEAK = 1e-6


class WarmupAudioBroken(RuntimeError):
    """A shot returned without an exception, and the audio is not speech."""


def warmup_audio_check_enabled() -> bool:
    """On unless ``YWK_WARMUP_AUDIO_CHECK`` says ``0`` / ``false`` / ``off``."""
    raw = (os.environ.get("YWK_WARMUP_AUDIO_CHECK") or "").strip().lower()
    return raw not in {"0", "false", "off", "no"}


def audio_fault(audio: Any) -> str | None:
    """Why ``audio`` cannot be speech, or ``None`` when it looks like sound.

    Why this exists (司令官の裁定 2026-12-24: RX 7000／9000 を試作として載せる).
    A GPU generation nobody has run this on can fail without raising: reports
    from other people's machines describe ROCm builds that return a matrix of
    zeros, or NaN, with ``torch.cuda.is_available()`` true and no exception.
    The app only checks that a wav came back and has a length, so such a GPU
    would read every comment as silence and look healthy.  The warmup is the
    one synthesis that runs before any listener hears anything -- so it is
    where the result is looked at.  Two questions only: is every sample a
    finite number, and is there any signal at all.  Nothing about quality.

    Without torch the same two questions go to numpy: skipping them there would
    switch the check off without anybody noticing.
    """
    torch = _torch_or_none()
    try:
        if torch is None:
            if audio is None:  # numpy would read it as NaN, i.e. as a fault
                return None
            import numpy as np  # noqa: PLC0415

            samples = np.asarray(audio, dtype=np.float32)
            if samples.size == 0:
                return "出た音が空でした"
            if not bool(np.isfinite(samples).all()):
                return "出た音に、数ではない値が混じっていました"
            if float(np.abs(samples).max()) < _AUDIO_CHECK_MIN_PEAK:
                return "出た音が無音でした"
            return None
        tensor = audio if isinstance(audio, torch.Tensor) else torch.as_tensor(audio)
        if tensor.numel() == 0:
            return "出た音が空でした"
        tensor = tensor.detach().to(dtype=torch.float32, device="cpu")
        if not bool(torch.isfinite(tensor).all()):
            return "出た音に、数ではない値が混じっていました"
        if float(tensor.abs().max()) < _AUDIO_CHECK_MIN_PEAK:
            return "出た音が無音でした"
    except Exception:  # noqa: BLE001 -- a check that cannot run must not fail the warmup
        return None
    return None


def _fire_warmup_shot(shot: dict[str, Any], text: str) -> None:
    """One shot down the upstream's own path.  The audio is discarded."""
    body: dict[str, Any] = {"model": str(upstream.settings.model_name), "input": text}
    if shot["kind"] == "no_ref":
        # ``seconds`` pins the output length, which is exactly the knob that
        # picks the MIOpen shape -- and exactly why 本番の要求には送らない
        # (contract ⑶ 3-1: it also silently disables chunking).
        body["irodori"] = {"no_ref": True, "seconds": float(shot["seconds"])}
    else:
        body["voice"] = shot["key"]

    # The same two rewrites a real request gets, for the same reason.  A shot
    # that went straight to ``upstream._resolve_voice`` answered 400 for
    # 「デフォルト」 whenever ``voices.json`` could not resolve it -- a first run,
    # or a broken file -- while ``POST /v1/audio/speech`` answered 200 for the
    # very same speaker id (decisions.md 45).  Worse, 契約 ⑺ 7-2 stops a run at
    # its first failed shot, so the guaranteed speaker being first in the
    # launcher's list (設計書 §2-3's own example) killed every later shot too.
    # ``normalize_speech_body`` folds the upstream's no-reference spellings the
    # same way; the whitelist is deliberately not run (the bodies are ours).
    body = resolve_default_voice(normalize_speech_body(body))

    payload = upstream.SpeechRequest(**body)
    voice = upstream._resolve_voice(payload)
    sampling_request = upstream._build_sampling_request(payload, voice)
    upstream._validate_sampling_request(sampling_request)
    runtime = upstream.runtime_manager.get()

    last_error: Exception | None = None
    for _attempt in range(_WARMUP_SLOT_ATTEMPTS):
        try:
            semaphore = _acquire_upstream_slot()
        except _SlotBusy as exc:
            last_error = exc
            _wait_until_quiet(WARMUP_QUIET_WAIT_S, cancel=_warmup_cancel)
            continue
        started = time.perf_counter()
        try:
            result = upstream._synthesize_once(runtime, sampling_request)
            wall_s = time.perf_counter() - started
        finally:
            _release_upstream_slot(semaphore)
        _seed_gpu_pressure(wall_s, sampling_request, result)
        if warmup_audio_check_enabled():
            fault = audio_fault(getattr(result, "audio", None)) if result is not None else None
            if fault is not None:
                where = "PC" if current_model_family() == FAMILY_V5 else "GPU"
                raise WarmupAudioBroken(
                    f"{AUDIO_CHECK_MARKER}: {fault}（この {where} では、正しく計算できていない恐れがあります）"
                )
        return
    raise RuntimeError(f"synthesis slot was busy for {_WARMUP_SLOT_ATTEMPTS} attempts: {last_error}")


def _seed_gpu_pressure(wall_s: float, sampling_request: Any, result: Any) -> None:
    """Give the pressure detector (5d) something to compare the first request with."""
    try:
        if _gpu_pressure_active():
            timing = _synthesis_timing(wall_s, sampling_request, result, 1)
            _gpu_pressure.seed(timing.wall_s, timing.audio_s, profile=timing.steps)
    except Exception:  # noqa: BLE001 -- a measurement must not fail the warmup
        logger.debug("gpu pressure: not seeded", exc_info=True)


def _acquire_upstream_slot() -> Any:
    """Queue on the upstream's ``asyncio`` semaphore from this worker thread.

    ``_synthesis_semaphore`` is an ``asyncio.Semaphore`` created lazily by
    ``_get_synthesis_semaphore`` (app.py:523-530) and only ever awaited, so a
    plain thread cannot touch it: it has to be acquired on the loop the server
    runs on.  Without this a warmup shot and a real request would meet on the
    device at once -- worse than making the real request wait.  ``None`` (no
    loop, i.e. a direct unit-test call) means "no slot to release".
    """
    loop = _warmup_loop
    if loop is None or loop.is_closed():
        return None
    holder: list[Any] = []

    async def _acquire() -> None:
        holder.append(await upstream._acquire_synthesis_slot())

    future = asyncio.run_coroutine_threadsafe(_acquire(), loop)
    timeout = max(1.0, float(getattr(upstream.settings, "synthesis_wait_timeout", 60.0))) + 5.0
    try:
        future.result(timeout=timeout)
    except concurrent.futures.TimeoutError as exc:
        if not future.cancel() and holder:
            _release_upstream_slot(holder[0])
        raise _SlotBusy(f"the event loop did not answer in {timeout:.0f}s") from exc
    except Exception as exc:  # noqa: BLE001 -- upstream answers 503 when the queue is full
        raise _SlotBusy(str(getattr(exc, "detail", exc))) from exc
    return holder[0] if holder else None


def _release_upstream_slot(semaphore: Any) -> None:
    loop = _warmup_loop
    if semaphore is None or loop is None or loop.is_closed():
        return
    try:
        loop.call_soon_threadsafe(semaphore.release)
    except RuntimeError:  # the loop closed between the two lines
        pass


def _warmup_number_list(value: Any, param: str) -> list[float]:
    if not isinstance(value, list):
        raise YwkRequestError(
            f"{param} must be an array of numbers", code="ywk_type_error", param=param
        )
    if len(value) > _WARMUP_MAX_STAGES:
        raise YwkRequestError(
            f"{param} must hold at most {_WARMUP_MAX_STAGES} entries (got {len(value)})",
            code="ywk_out_of_range",
            param=param,
        )
    out: list[float] = []
    for item in value:
        if not _is_number(item):
            raise YwkRequestError(
                f"{param} entries must be numbers", code="ywk_type_error", param=param
            )
        seconds = float(item)
        if not 0 < seconds <= _WARMUP_MAX_SECONDS:
            raise YwkRequestError(
                f"{param} entries must be > 0 and <= {_WARMUP_MAX_SECONDS:g} (got {seconds:g})",
                code="ywk_out_of_range",
                param=param,
            )
        out.append(seconds)
    return out


def warmup_options(body: Any) -> dict[str, Any]:
    """Check the ``POST /ywk/warmup`` body.  Raises :class:`YwkRequestError`."""
    if body is None:
        body = {}
    if not isinstance(body, dict):
        raise YwkRequestError("request body must be a JSON object", code="ywk_invalid_body")
    for key in body:
        if key not in {"stages", "voices", "text"}:
            raise YwkRequestError(f"unknown field: {key}", code="ywk_unknown_field", param=key)

    stages_raw = body.get("stages")
    stages = list(WARMUP_STAGES) if stages_raw is None else _warmup_number_list(stages_raw, "stages")

    voices_raw = body.get("voices")
    voices: list[str] = []
    if voices_raw is not None:
        if not isinstance(voices_raw, list):
            raise YwkRequestError(
                "voices must be an array of strings", code="ywk_type_error", param="voices"
            )
        if len(voices_raw) > _WARMUP_MAX_VOICES:
            raise YwkRequestError(
                f"voices must hold at most {_WARMUP_MAX_VOICES} entries (got {len(voices_raw)})",
                code="ywk_out_of_range",
                param="voices",
            )
        for item in voices_raw:
            if not isinstance(item, str) or not item.strip():
                raise YwkRequestError(
                    "voices entries must be non-empty strings",
                    code="ywk_type_error",
                    param="voices",
                )
            voices.append(item.strip())

    text_raw = body.get("text")
    if text_raw is None:
        text = WARMUP_TEXT
    elif not isinstance(text_raw, str):
        raise YwkRequestError("text must be a string", code="ywk_type_error", param="text")
    else:
        text = text_raw.strip() or WARMUP_TEXT
    if len(text) > _WARMUP_MAX_TEXT_CHARS:
        raise YwkRequestError(
            f"text must be at most {_WARMUP_MAX_TEXT_CHARS} characters (got {len(text)})",
            code="ywk_out_of_range",
            param="text",
        )

    if not stages and not voices:
        raise YwkRequestError(
            "a warmup needs at least one stage or one voice",
            code="ywk_out_of_range",
            param="stages",
        )
    return {"stages": stages, "voices": voices, "text": text}


@app.post("/ywk/warmup")
async def ywk_start_warmup(request: Request):  # noqa: ANN201
    raw = await request.body()
    if raw.strip():
        try:
            body = json.loads(raw.decode("utf-8"))
        except (UnicodeDecodeError, json.JSONDecodeError) as exc:
            return ywk_error(f"request body is not valid JSON: {exc}", code="ywk_invalid_body")
    else:
        body = {}

    try:
        options = warmup_options(body)
    except YwkRequestError as exc:
        return ywk_error(exc.message, code=exc.code, param=exc.param)

    try:
        started = start_warmup(**options)
    except WarmupBusy as exc:
        return ywk_error(
            f"暖機が走行中（id={exc.id}）。終わりを待つか DELETE /ywk/warmup/{exc.id} で止める。",
            status_code=409,
            code="ywk_warmup_running",
        )
    return JSONResponse(status_code=202, content=started)


@app.delete("/ywk/warmup/{run_id}")
def ywk_cancel_warmup(run_id: str):  # noqa: ANN201
    """Cancel: the runner stops **before the next shot** (設計書 §2-3).

    The shot already on the device runs to the end -- the upstream offers no
    cancellation either (contract ⑶ 3-4).
    """
    with _warmup_lock:
        current = _warmup["id"]
        state = _warmup["state"]
    if current != run_id:
        return ywk_error(
            f"unknown warmup id: {run_id}", status_code=404, code="ywk_warmup_unknown_id"
        )
    if state != "running":
        return {"id": run_id, "state": state, "cancel_requested": False}
    _warmup_cancel.set()
    with _pending_cond:  # wake a thread parked in _wait_until_quiet
        _pending_cond.notify_all()
    return {"id": run_id, "state": "cancelling", "cancel_requested": True}


def _truthy(value: Any) -> bool:
    return str(value).strip().lower() in {"1", "true", "yes", "on"}


def warmup_on_start_options() -> dict[str, Any] | None:
    """``YWK_WARMUP_ON_START=1`` and friends (設計書 §2-3).

    This is the road the runtime is checked on while 便 D's launcher does not
    exist yet: ``YWK_WARMUP_VOICES`` is a comma-separated list of speaker ids and
    ``YWK_WARMUP_STAGES`` a comma-separated list of seconds.
    """
    if not _truthy(os.environ.get("YWK_WARMUP_ON_START", "")):
        return None
    stages: list[float] = []
    raw_stages = str(os.environ.get("YWK_WARMUP_STAGES", "") or "").strip()
    if raw_stages:
        for part in raw_stages.split(","):
            part = part.strip()
            if not part:
                continue
            try:
                stages.append(float(part))
            except ValueError:
                logger.warning("YWK_WARMUP_STAGES: ignoring %r", part)
    else:
        stages = list(WARMUP_STAGES)
    voices = [
        item.strip()
        for item in str(os.environ.get("YWK_WARMUP_VOICES", "") or "").split(",")
        if item.strip()
    ]
    text = str(os.environ.get("YWK_WARMUP_TEXT", "") or "").strip() or WARMUP_TEXT
    try:
        return warmup_options({"stages": stages, "voices": voices, "text": text})
    except YwkRequestError as exc:
        logger.warning("warmup on start: %s", exc.message)
        return None


# --------------------------------------------------------------------------
# 8. reference-latent precompute (decisions.md 65)
#
# Why it exists: on gfx1151 every *speaker switch* costs ``prepare_reference``
# 0.95..1.44 s the first time that reference is seen in a process, and the first
# VOICEROID2-shaped reference of a session cost 14.8 s (docs/radeon.md §7-6,
# decisions.md 40).  Encoding the reference once into a ``.pt`` and handing the
# upstream ``ref_latent`` instead of ``ref_wav`` deletes that cost outright:
# 10.4..11.5 ms on the first shot and 1.2..1.5 ms afterwards, independent of the
# reference length, with no VRAM increase (research/lab/notes/40 §6-2).
# decisions.md 11 said the distribution would not carry this; decisions.md 65
# reopened it **for the Radeon build only**.
#
# Three things the upstream forces on the design:
#
# ⑴ ``_load_reference_latent`` reads the file with
#    ``torch.load(path, map_location="cpu", weights_only=True)`` and hands the
#    result straight to ``_coerce_latent_shape``
#    (inference_runtime.py:906-909), which calls ``.ndim`` on it.  So the file
#    must hold **one bare tensor**, not a dict -- a dict survives
#    ``weights_only=True`` and then dies on ``.ndim``.  Shape is ``(T, D)`` or
#    ``(1, T, D)``; ``D`` must equal ``model_cfg.latent_dim``.  dtype is free:
#    line 912 casts with ``.to(dtype=runtime_dtype)``, which is what lets the
#    distribution store fp32 and still serve a bf16 runtime (research U-REF-6
#    leaves bf16 portability unverified, so fp32 it is).
#
# ⑵ ``VoiceRegistry._scan_voice_files`` walks ``voices_dir`` **one level deep**
#    and lets a ``.wav`` win over a ``.pt`` of the same stem (research handoff
#    §1-7 ⒝).  Writing the ``.pt`` into ``voices_dir/latents/`` therefore avoids
#    both traps at once: the scan never sees it (the speaker list stays exactly
#    as long as it was) and the stem cannot collide with the wav.  The only way
#    to reach it is the alias, and ``resolve()`` reads aliases *before* the scan
#    (voices.py:80-88), so the alias always wins.
#
# ⑶ ``VoiceSpec`` has no room for metadata (7 fields, extras dropped without a
#    warning), so the key that says "this latent still matches its wav" lives in
#    a sidecar ``<stem>.json`` next to the ``.pt``: the sha256 of every source
#    wav plus the three encode parameters.  A changed wav flips
#    ``latent_stale`` in the speaker list and the next run rebuilds.
# --------------------------------------------------------------------------

#: Subdirectory of ``voices_dir`` the ``.pt`` files live in.  Never scanned by
#: the upstream registry -- that is the whole point (see ⑵ above).
PRECOMPUTE_SUBDIR = "latents"
#: 2 = the sidecar's ``params`` carries ``checkpoint`` (and ``latent_dim`` when a
#: loaded runtime could name it).  A schema-1 sidecar names no checkpoint, so it
#: cannot be vouched for and rebakes once (``_params_match``).
PRECOMPUTE_SCHEMA = 2

_PRECOMPUTE_MAX_IDS = 256
#: Attempts per item when the upstream synthesis queue answers "full".
_PRECOMPUTE_SLOT_ATTEMPTS = 3
#: Same ceiling the warmup uses: wait this long for the real requests to drain
#: before encoding one more reference anyway (設計書 §2-3 の作法).
PRECOMPUTE_QUIET_WAIT_S = WARMUP_QUIET_WAIT_S

#: Fields of an alias entry that name a reference.  Pointing an alias at a
#: latent means clearing every one of them: the upstream 400s on
#: ``ref_wav`` + ``ref_latent`` together ("Waveform and latent references cannot
#: be combined", app.py:1062-1067), and research handoff §1-7 records that a
#: latent can only be expressed through the alias in the first place.
_ALIAS_REFERENCE_KEYS = ("ref_wav", "ref_wavs", "ref_latent", "ref_latents", "ref_embed", "no_ref")

_precompute_lock = threading.Lock()
_precompute_cancel = threading.Event()
_precompute_thread: threading.Thread | None = None

_PRECOMPUTE_IDLE: dict[str, Any] = {
    "state": "idle",
    "id": None,
    "done": 0,
    "total": 0,
    "built": 0,
    "reused": 0,
    "skipped": 0,
    "failed": 0,
    "started_at": None,
    "finished_at": None,
    "last": None,
    "error": None,
}
_precompute: dict[str, Any] = dict(_PRECOMPUTE_IDLE)

#: ``voices.json`` is rewritten in place by the worker thread and read by every
#: request; one lock keeps a read-modify-write from losing a neighbour's entry.
_alias_lock = threading.Lock()

#: ``(size, mtime_ns) -> sha256`` per path.  ``latent_stale`` is answered on
#: every ``GET /ywk/voices`` and ``GET /ywk/status``, and hashing twelve 30 s
#: references is ~34 MB of reading; after the first pass this is stat-only.
_digest_cache: dict[str, tuple[int, int, str]] = {}
_digest_lock = threading.Lock()


class PrecomputeBusy(Exception):
    """A run is already going; the POST answers 409."""

    def __init__(self, run_id: str | None) -> None:
        super().__init__(run_id or "")
        self.id = run_id


def _voices_root() -> Path:
    return upstream.settings.voices_dir.expanduser()


def latents_dir() -> Path:
    return _voices_root() / PRECOMPUTE_SUBDIR


def _alias_file() -> Path:
    path = getattr(upstream.settings, "voice_aliases_file", None)
    if path is None:
        return _voices_root() / "voices.json"
    return Path(path).expanduser()


_ASCII_UNSAFE = re.compile(r"[^A-Za-z0-9_-]+")


def latent_stem(voice_id: str) -> str:
    """An ASCII, collision-free file stem for a speaker id.

    Speaker ids are allowed to be Japanese (contract ⑷ 4-1), but the ``.pt``
    lands on a Windows filesystem next to a sidecar and inside a JSON alias
    value, so it is kept to ``[A-Za-z0-9_-]``.  The readable part is only a
    convenience for whoever opens the directory; the twelve hex digits of the
    id's sha256 are what make it unique and stable -- two speakers whose names
    differ only in characters the regex folds still get different stems.
    """
    digest = hashlib.sha256(str(voice_id).encode("utf-8")).hexdigest()[:12]
    safe = _ASCII_UNSAFE.sub("-", str(voice_id)).strip("-")[:48].strip("-")
    return f"{safe}-{digest}" if safe else f"ywk-{digest}"


def latent_paths(voice_id: str) -> tuple[Path, Path]:
    """``(<stem>.pt, <stem>.json)`` for a speaker id."""
    stem = latent_stem(voice_id)
    root = latents_dir()
    return root / f"{stem}.pt", root / f"{stem}.json"


def latent_alias_value(voice_id: str) -> str:
    """What goes into ``voices.json`` -- relative, so the app can be moved.

    ``_resolve_voice_path`` (voices.py:245-249) joins a relative alias onto
    ``voices_dir``, so this never becomes an absolute path in the file the
    launcher ships.
    """
    return f"{PRECOMPUTE_SUBDIR}/{latent_stem(voice_id)}.pt"


def file_digest(path: Path) -> str | None:
    """sha256 of a file, cached on ``(size, mtime_ns)``.  ``None`` if unreadable."""
    try:
        stat = path.stat()
    except OSError:
        return None
    key = str(path)
    with _digest_lock:
        cached = _digest_cache.get(key)
    if cached is not None and cached[0] == stat.st_size and cached[1] == stat.st_mtime_ns:
        return cached[2]
    hasher = hashlib.sha256()
    try:
        with path.open("rb") as handle:
            for block in iter(lambda: handle.read(1 << 20), b""):
                hasher.update(block)
    except OSError:
        return None
    digest = hasher.hexdigest()
    with _digest_lock:
        _digest_cache[key] = (stat.st_size, stat.st_mtime_ns, digest)
    return digest


def _relative_source(path: Path) -> str:
    """Store a source path relative to ``voices_dir`` when it lives under it."""
    try:
        return path.resolve().relative_to(_voices_root().resolve()).as_posix()
    except (OSError, ValueError):
        return str(path)


def _resolve_source(value: str) -> Path:
    raw = Path(str(value)).expanduser()
    if raw.is_absolute():
        return raw
    return _voices_root() / raw


def read_sidecar(voice_id: str) -> dict[str, Any] | None:
    """The ``<stem>.json`` beside the ``.pt``, or ``None``.  Never raises."""
    _, sidecar = latent_paths(voice_id)
    try:
        with sidecar.open("r", encoding="utf-8") as handle:
            payload = json.load(handle)
    except (OSError, ValueError):
        return None
    return payload if isinstance(payload, dict) else None


def _sidecar_sources(sidecar: dict[str, Any] | None) -> list[dict[str, Any]]:
    if not isinstance(sidecar, dict):
        return []
    sources = sidecar.get("sources")
    if not isinstance(sources, list):
        return []
    return [item for item in sources if isinstance(item, dict) and item.get("path")]


def _sources_match(sidecar: dict[str, Any] | None) -> bool:
    """Do the wavs on disk still hash to what the sidecar recorded?"""
    sources = _sidecar_sources(sidecar)
    if not sources:
        return False
    for item in sources:
        path = _resolve_source(str(item.get("path")))
        recorded = item.get("sha256")
        if not isinstance(recorded, str) or not recorded:
            return False
        if file_digest(path) != recorded:
            return False
    return True


def points_at_our_latent(voice: Any) -> bool:
    """Does this speaker's alias name the file **we** would have written?

    ``latents/<stem>.pt`` carries twelve hex digits of the speaker id's sha256
    (:func:`latent_stem`), so nobody arrives at that exact path by accident: a
    ``.pt`` sitting there is one the distribution baked.  Every other latent --
    one the owner dropped in themselves, or a hand-written alias -- stays out of
    reach of the rebuild and the ``latent_stale`` verdict below.
    """
    single = getattr(voice, "ref_latent", None)
    if not single or list(getattr(voice, "ref_latents", None) or []):
        return False
    voice_id = str(getattr(voice, "voice_id", ""))
    if not voice_id:
        return False
    try:
        return Path(str(single)).expanduser() == latent_paths(voice_id)[0]
    except (OSError, ValueError):
        return False


def latent_status(voice: Any) -> tuple[bool, bool]:
    """``(latent, latent_stale)`` for one ``VoiceSpec`` (contract ⑷ 4-1).

    ``latent`` -- this speaker is served from a precomputed ``.pt`` that is
    actually on disk.  ``latent_stale`` -- it is, but the wav it was made from
    has changed or gone (or the encode knobs did), so the voice being spoken is
    no longer the voice the file in ``voices/`` holds.

    A missing sidecar reads two different ways, and the *path* is what tells
    them apart.  A ``.pt`` at some other location is a file the distribution did
    not make: nothing is known about its provenance, and claiming staleness
    would push the launcher to overwrite something its owner put there
    deliberately -- so it stays **not stale**.  A ``.pt`` at our own
    ``latents/<stem>.pt`` with no ``<stem>.json`` beside it is *ours with the map
    lost*, and reporting that as healthy is exactly how a speaker became
    permanently unbakeable: the alias no longer names a wav, the sidecar that
    remembered it is gone, and the list said everything was fine.  That one is
    **stale**, which is the launcher's cue to rebuild it (契約 ⑷ 4-4).

    Never raises: it is called from ``GET /ywk/status``.
    """
    try:
        single = getattr(voice, "ref_latent", None)
        paths = [str(single)] if single else []
        paths += [str(item) for item in list(getattr(voice, "ref_latents", None) or []) if item]
        if not paths:
            return False, False
        if not all(Path(item).expanduser().is_file() for item in paths):
            return True, True
        sidecar = read_sidecar(str(getattr(voice, "voice_id", "")))
        if sidecar is None:
            return True, points_at_our_latent(voice)
        if not _sources_match(sidecar):
            return True, True
        return True, not _params_match(sidecar, _encode_params(_live_runtime()))
    except Exception:  # noqa: BLE001 -- a status field must never be the failure
        return False, False


# ---- alias rewriting -----------------------------------------------------


def _read_alias_payload() -> dict[str, Any]:
    """``voices.json`` as a dict.  Missing is ``{}``; broken raises.

    Broken has to raise: silently starting from ``{}`` would drop 「デフォルト」
    and every speaker the launcher wrote, which is a far worse outcome than one
    failed precompute item.
    """
    path = _alias_file()
    if not path.is_file():
        return {}
    with path.open("r", encoding="utf-8") as handle:
        payload = json.load(handle)
    if not isinstance(payload, dict):
        raise ValueError("voices.json must contain a JSON object")
    return payload


def _write_alias_payload(payload: dict[str, Any]) -> None:
    path = _alias_file()
    path.parent.mkdir(parents=True, exist_ok=True)
    temp = path.with_name(path.name + ".ywk-tmp")
    with temp.open("w", encoding="utf-8", newline="\n") as handle:
        json.dump(payload, handle, ensure_ascii=False, indent=2, sort_keys=False)
        handle.write("\n")
    _replace_atomically(temp, path)


def point_alias_at_latent(voice_id: str) -> bool:
    """Rewrite ``voices.json`` so this speaker resolves through its ``.pt``.

    The wav alias is **not** kept alongside: the upstream 400s when a spec
    carries both a waveform and a latent (app.py:1062-1067), and a
    ``VoiceSpec`` has nowhere to record which of the two it prefers.  Any other
    key on the entry (something a future launcher wrote) is left alone.

    Returns whether the file was actually written.
    """
    value = latent_alias_value(voice_id)
    with _alias_lock:
        payload = _read_alias_payload()
        current = payload.get(voice_id)
        entry = dict(current) if isinstance(current, dict) else {}
        for key in _ALIAS_REFERENCE_KEYS:
            entry.pop(key, None)
        entry["ref_latent"] = value
        if isinstance(current, dict) and current == entry:
            return False
        payload[voice_id] = entry
        _write_alias_payload(payload)
    return True


def revert_alias_from_latent(voice_id: str, sidecar: dict[str, Any] | None) -> str:
    """Undo :func:`point_alias_at_latent` -- the road back to the wav.

    Why this exists at all: the alias the wrapper writes **outlives the wav**.
    The upstream reads aliases before it scans (voices.py:80-88), so deleting
    ``voices/<話者>.wav`` does not delete the speaker -- it keeps answering from
    the ``.pt``, and the three upstream write ports are closed (⑷ 4-3), so 便 D
    had no way back except editing files by hand.

    Returns what the entry ended up as: ``"ref_wav"`` / ``"ref_wavs"`` when the
    sidecar (or the recovery road) could name the audio again, ``"removed"``
    when nothing else was left on the entry and it was dropped so the upstream
    scan can own the speaker again, and ``"unchanged"`` when there was no latent
    alias to undo.
    """
    with _alias_lock:
        payload = _read_alias_payload()
        current = payload.get(voice_id)
        if not isinstance(current, dict) or not current.get("ref_latent"):
            return "unchanged"
        entry = dict(current)
        for key in _ALIAS_REFERENCE_KEYS:
            entry.pop(key, None)

        sources = [str(_resolve_source(str(item["path"]))) for item in _sidecar_sources(sidecar)]
        if not sources:
            sources = _recovered_wav_sources(voice_id)
        shape = "removed"
        if len(sources) == 1:
            entry["ref_wav"] = _relative_source(Path(sources[0]))
            shape = "ref_wav"
        elif sources:
            entry["ref_wavs"] = [_relative_source(Path(item)) for item in sources]
            shape = "ref_wavs"

        if entry:
            payload[voice_id] = entry
        else:
            # An entry with no keys at all resolves to a ``VoiceSpec`` with no
            # reference, which is worse than no entry: dropping it hands the
            # speaker back to the scan (voices.py:165-183).
            payload.pop(voice_id, None)
        _write_alias_payload(payload)
        return shape


def drop_latent(voice_id: str) -> dict[str, Any]:
    """Point the alias back at the wav and delete the two files (⑷ 4-4).

    The order matters: the alias is rewritten **first**, so a request that lands
    mid-way resolves through the wav rather than through a ``.pt`` that is about
    to disappear.
    """
    sidecar_payload = read_sidecar(voice_id)
    pt_path, sidecar_path = latent_paths(voice_id)
    existed = pt_path.is_file() or sidecar_path.is_file()
    shape = revert_alias_from_latent(voice_id, sidecar_payload)

    removed: list[str] = []
    for path in (pt_path, sidecar_path):
        try:
            path.unlink()
        except OSError:
            continue
        removed.append(f"{PRECOMPUTE_SUBDIR}/{path.name}")
    return {
        "id": voice_id,
        "state": "reverted" if (existed or shape != "unchanged") else "absent",
        "alias": shape,
        "removed": removed,
    }


# ---- encoding ------------------------------------------------------------


def _load_reference_audio(path: str | Path) -> tuple[Any, int]:
    """The upstream's own loader, so the precompute reads what synthesis reads.

    The ``except (RuntimeError, ImportError)`` around it is the same widening
    ``patches/0001`` applies to ``_load_audio`` itself (decisions.md 30):
    torchaudio 2.10 routes ``load()`` through TorchCodec and raises
    **ImportError** when torchcodec is absent, which the upstream's own
    ``except RuntimeError`` does not catch.  The patch fixes that inside the
    *copy* under ``build/out/``; repeating the fallback here means the wrapper
    does not silently depend on the patch having been applied -- and it is the
    same soundfile road the patch takes, so the two agree.
    """
    from irodori_tts.inference_runtime import _load_audio  # noqa: PLC0415

    try:
        return _load_audio(str(path))
    except ImportError:
        import soundfile as sf  # noqa: PLC0415
        import torch  # noqa: PLC0415

        data, sample_rate = sf.read(str(path), dtype="float32")
        wav = torch.from_numpy(data)
        wav = wav.unsqueeze(0) if wav.ndim == 1 else wav.T
        return wav, sample_rate


def encode_reference_latent(
    runtime: Any,
    wav_paths: list[str],
    *,
    normalize_db: float | None,
    ensure_max: bool,
    max_ref_seconds: float | None,
) -> Any:
    """Encode reference wavs exactly the way ``_load_reference_latent`` would.

    Same order, same knobs, same trimming as the waveform branch
    (inference_runtime.py:934-974) -- ``_load_audio`` -> seconds trim on a single
    clip -> ``encode_waveform(normalize_db=…, ensure_max=…)`` -> ``.cpu()`` ->
    concatenate -> trim to ``max_ref_seconds`` in latent steps.  That is the
    recipe ``research/lab/kit-cuda/ref-bench/ref_bench_voices.py`` :296-335 used
    and research/lab/notes/40 §6-2 measured, so the latent this writes is the
    latent the wav path would have produced at request time.

    Returns a **2-D fp32 CPU tensor** ``(T, D)``: fp32 because bf16 round-trips
    are unverified (research U-REF-6) and the runtime casts on load anyway
    (inference_runtime.py:912), 2-D because ``_coerce_latent_shape`` accepts
    ``(T, D)`` and ``(1, T, D)`` and the smaller one leaves no ambiguity.
    """
    import torch  # noqa: PLC0415

    codec = getattr(runtime, "codec", None)
    if codec is None:
        raise RuntimeError("the loaded runtime has no codec to encode with")

    max_steps: int | None = None
    if max_ref_seconds is not None and float(max_ref_seconds) > 0:
        try:
            hop = float(int(codec.model.hop_length))
            rate = float(codec.sample_rate)
            if hop > 0 and rate > 0:
                max_steps = max(1, math.ceil(float(max_ref_seconds) * rate / hop))
        except (AttributeError, TypeError, ValueError):
            max_steps = None

    pieces: list[Any] = []
    for path in wav_paths:
        wav, sample_rate = _load_reference_audio(path)
        if len(wav_paths) == 1 and max_ref_seconds is not None and float(max_ref_seconds) > 0:
            max_samples = max(1, int(float(max_ref_seconds) * float(sample_rate)))
            if wav.shape[1] > max_samples:
                wav = wav[:, :max_samples]
        piece = codec.encode_waveform(
            wav.unsqueeze(0),
            sample_rate=int(sample_rate),
            normalize_db=normalize_db,
            ensure_max=bool(ensure_max),
        ).cpu()
        if piece.shape[1] == 0:
            raise ValueError("the reference waveform produced an empty latent")
        pieces.append(piece)
        if max_steps is not None and sum(int(item.shape[1]) for item in pieces) >= max_steps:
            break

    latent = torch.cat(pieces, dim=1)
    if max_steps is not None and latent.shape[1] > max_steps:
        latent = latent[:, :max_steps]
    return latent[0].to(dtype=torch.float32).contiguous()


def _encode_params(runtime: Any) -> dict[str, Any]:
    """Everything the encode depends on, read off the live settings.

    Three of these are the loudness knobs the waveform path would have used.
    The fourth is the **checkpoint**, and it is here because nothing downstream
    would ever notice it changing: a latent lives in *that model's* latent
    space, and the upstream's latent branch checks only the shape and
    ``latent_dim`` (``inference_runtime.py:906-912`` and ``_coerce_latent_shape``
    :136-147).  Two checkpoints of the same width -- 32 on this machine -- would
    swap without a word, and the launcher does expose the checkpoint
    (``/params.checkpoint.hf``), so ``IRODORI_HF_CHECKPOINT`` is a knob a user
    can turn.  ``latent_dim`` rides along when a loaded runtime can name it.
    """
    live = upstream.settings
    normalize = getattr(live, "default_ref_normalize_db", -16.0)
    checkpoint = getattr(live, "hf_checkpoint", None)
    latent_dim = getattr(getattr(runtime, "model_cfg", None), "latent_dim", None)
    return {
        "normalize_db": None if normalize is None else float(normalize),
        "ensure_max": bool(getattr(live, "default_ref_ensure_max", True)),
        "max_ref_seconds": (
            None
            if runtime is None
            else _as_optional_positive(getattr(runtime, "default_max_ref_seconds", None))
        ),
        "checkpoint": None if checkpoint is None else str(checkpoint),
        "latent_dim": None if latent_dim is None else int(latent_dim),
    }


def _as_optional_positive(value: Any) -> float | None:
    try:
        number = float(value)
    except (TypeError, ValueError):
        return None
    return number if number > 0 else None


def _params_match(sidecar: dict[str, Any] | None, params: dict[str, Any]) -> bool:
    """Were the stored parameters the ones we would use now?

    ``max_ref_seconds`` and ``latent_dim`` are only compared when the runtime
    could tell us what they are: with no model loaded the answer is unknown, and
    "unknown" must not read as "changed" or every status call would claim the
    cache is stale.  ``checkpoint`` is not like that -- it comes off the settings
    and is always known -- so a sidecar that does not name one cannot be vouched
    for and reads as a mismatch (schema 1 wrote no checkpoint; those latents are
    rebaked once, which costs 0.37..0.90 s each).
    """
    if not isinstance(sidecar, dict):
        return False
    stored = sidecar.get("params")
    if not isinstance(stored, dict):
        return False
    if bool(stored.get("ensure_max")) != bool(params["ensure_max"]):
        return False
    left, right = stored.get("normalize_db"), params["normalize_db"]
    if (left is None) != (right is None):
        return False
    if left is not None and abs(float(left) - float(right)) > 1e-6:
        return False
    checkpoint = params.get("checkpoint")
    if checkpoint is not None and str(stored.get("checkpoint") or "") != str(checkpoint):
        return False
    dim = params.get("latent_dim")
    if dim is not None:
        held = stored.get("latent_dim")
        try:
            if held is None or int(held) != int(dim):
                return False
        except (TypeError, ValueError):
            return False
    want = params["max_ref_seconds"]
    if want is None:
        return True
    have = stored.get("max_ref_seconds")
    if have is None:
        return False
    return abs(float(have) - float(want)) <= 1e-6


# ---- one speaker ---------------------------------------------------------


#: Why a speaker had no wav to encode.  The first two are "there never was one
#: and never will be"; the third is "there was one and the trail is broken",
#: which is the only one ``force:true`` turns into a failure (契約 ⑺ 7-3).
_NO_WAV_NO_REF = "no_ref"
_NO_WAV_REF_EMBED = "ref_embed"
_NO_WAV_UNTRACEABLE = "untraceable"


def _recovered_wav_sources(voice_id: str) -> list[str]:
    """Find the reference audio again when ``<stem>.json`` is gone.

    Once the alias names the ``.pt``, the live ``VoiceSpec`` no longer mentions a
    wav and the sidecar is the only map back -- so losing the sidecar used to
    make a speaker permanently unbakeable, ``force:true`` included, while the
    list still called it healthy.  Two roads back, both of them naming rules the
    distribution already owns:

    ⑴ ``voices/voices.ywk.json`` -- 便 D's own speaker ledger, which the wrapper
       reads (⑷ 4-3) -- may carry ``ref_wav`` / ``ref_wavs`` for the speaker;
    ⑵ the upstream's own scan naming, ``voices/<話者 id>.<拡張子>``: that is how a
       preset wav dropped into ``voices/`` becomes a speaker in the first place
       (``_scan_voice_files``, voices.py:165-183), and the file is still there
       after the alias took over -- the alias merely wins (voices.py:80-88).

    Only files that exist come back, in that order.  The caller asks only when
    the alias points at *our* ``latents/<stem>.pt``, so a latent someone else
    put there is never rebuilt from a same-named wav.
    """
    if not voice_id or voice_id in {".", ".."} or any(ch in voice_id for ch in "/\\"):
        # Not a plain file stem: the upstream scan could not have produced it,
        # and joining it onto ``voices_dir`` would leave the directory.
        return []
    out: list[str] = []
    entry = _voice_meta().get(voice_id) or {}
    listed: list[Any] = []
    single = entry.get("ref_wav")
    if isinstance(single, str) and single.strip():
        listed.append(single)
    many = entry.get("ref_wavs")
    if isinstance(many, list):
        listed += [item for item in many if isinstance(item, str) and item.strip()]
    for value in listed:
        path = _resolve_source(str(value))
        if path.is_file() and str(path) not in out:
            out.append(str(path))
    if out:
        return out
    for suffix in sorted(VOICE_EXTENSIONS):
        candidate = _voices_root() / f"{voice_id}{suffix}"
        if candidate.is_file():
            return [str(candidate)]
    return []


def _wav_sources_for(
    voice: Any, sidecar: dict[str, Any] | None
) -> tuple[list[str], str | None, str | None]:
    """The wavs to encode for this speaker, or a reason there are none.

    Once the alias has been rewritten the live ``VoiceSpec`` no longer names a
    wav -- it names the ``.pt``.  The sidecar is what remembers where the audio
    came from, which is also what makes a rebuild after a wav edit possible; the
    recovery above is what makes a rebuild possible after the sidecar itself is
    lost.  The third element says *which kind* of "none" this is.
    """
    if bool(getattr(voice, "no_ref", False)):
        return [], "参照なしの話者（潜在は要らない）", _NO_WAV_NO_REF
    if getattr(voice, "ref_embed", None):
        return [], "ref_embed の話者（潜在の対象外）", _NO_WAV_REF_EMBED
    paths: list[str] = []
    single = getattr(voice, "ref_wav", None)
    if single:
        paths.append(str(single))
    paths += [str(item) for item in list(getattr(voice, "ref_wavs", None) or []) if item]
    if paths:
        return paths, None, None
    recorded = [str(_resolve_source(str(item["path"]))) for item in _sidecar_sources(sidecar)]
    if recorded:
        return recorded, None, None
    if points_at_our_latent(voice):
        recovered = _recovered_wav_sources(str(getattr(voice, "voice_id", "")))
        if recovered:
            return recovered, None, None
        return (
            [],
            "sidecar（latents/<stem>.json）が無く、元の参照 wav も辿れない"
            "（wav と <stem>.json は対で扱う＝契約 ⑷ 4-4）",
            _NO_WAV_UNTRACEABLE,
        )
    return [], "参照 wav が無い（潜在の元が辿れない）", _NO_WAV_UNTRACEABLE


def precompute_one(voice_id: str, *, force: bool = False) -> dict[str, Any]:
    """Build (or reuse) one speaker's ``.pt`` and point its alias at it.

    Returns ``{"id", "state": "built"|"reused"|"skipped", "reason", …}``.
    Raises on a real failure (unknown speaker, unreadable wav, broken
    ``voices.json``); the runner turns that into a ``failed`` item.

    On v5 every speaker is ``skipped``: the ``.pt`` this writes is a v4 latent,
    and pointing the alias at one would take the wav the v5 voice file is made
    from away from that speaker.
    """
    voice = upstream.voice_registry.resolve(voice_id)
    if current_model_family() == FAMILY_V5:
        return {
            "id": voice_id,
            "state": "skipped",
            "reason": "この動かし方では、参照音声の事前計算は要らない",
        }
    sidecar = read_sidecar(voice_id)
    wav_paths, reason, why = _wav_sources_for(voice, sidecar)
    if not wav_paths:
        if force and why == _NO_WAV_UNTRACEABLE:
            # ``force`` is the launcher saying "bake it again whatever the state
            # of the cache".  Answering ``skipped`` there reports the speaker
            # healthy while nothing was rebuilt and nothing can be -- the one
            # place the operator has to be told (契約 ⑺ 7-3).
            raise RuntimeError(reason)
        return {"id": voice_id, "state": "skipped", "reason": reason}

    pt_path, sidecar_path = latent_paths(voice_id)
    stem_sources = [_relative_source(Path(item)) for item in wav_paths]
    params = _encode_params(_live_runtime())

    fresh = (
        not force
        and pt_path.is_file()
        and sidecar is not None
        and [str(item.get("path")) for item in _sidecar_sources(sidecar)] == stem_sources
        and _sources_match(sidecar)
        and _params_match(sidecar, params)
    )
    if fresh:
        rewritten = point_alias_at_latent(voice_id)
        return {
            "id": voice_id,
            "state": "reused",
            "reason": None,
            "alias_rewritten": rewritten,
            "frames": _sidecar_frames(sidecar),
        }

    runtime = upstream.runtime_manager.get()
    params = _encode_params(runtime)

    last_error: Exception | None = None
    latent = None
    for _attempt in range(_PRECOMPUTE_SLOT_ATTEMPTS):
        try:
            semaphore = _acquire_upstream_slot()
        except _SlotBusy as exc:
            last_error = exc
            _wait_until_quiet(PRECOMPUTE_QUIET_WAIT_S, cancel=_precompute_cancel)
            continue
        try:
            latent = encode_reference_latent(
                runtime,
                wav_paths,
                normalize_db=params["normalize_db"],
                ensure_max=params["ensure_max"],
                max_ref_seconds=params["max_ref_seconds"],
            )
        finally:
            _release_upstream_slot(semaphore)
        break
    if latent is None:
        raise RuntimeError(
            f"synthesis slot was busy for {_PRECOMPUTE_SLOT_ATTEMPTS} attempts: {last_error}"
        )

    latent_dim = getattr(getattr(runtime, "model_cfg", None), "latent_dim", None)
    if latent_dim is not None and int(latent.shape[-1]) != int(latent_dim):
        raise ValueError(
            f"encoded latent has width {int(latent.shape[-1])}, "
            f"but the checkpoint's latent_dim is {int(latent_dim)}"
        )

    pt_path.parent.mkdir(parents=True, exist_ok=True)
    temp = pt_path.with_name(pt_path.name + ".ywk-tmp")
    # Imported here and not at the top: a speaker that is reused or skipped
    # needs no torch.
    import torch  # noqa: PLC0415

    torch.save(latent, str(temp))
    _replace_atomically(temp, pt_path)

    payload = {
        "schema": PRECOMPUTE_SCHEMA,
        "engine": ywk_params.ENGINE,
        "version": YWK_VERSION,
        "voice_id": voice_id,
        "sources": [
            {
                "path": _relative_source(Path(item)),
                "sha256": file_digest(Path(item)),
                "bytes": _file_size(Path(item)),
            }
            for item in wav_paths
        ],
        "params": params,
        "latent": {
            "shape": [int(size) for size in latent.shape],
            "dtype": str(latent.dtype),
            "frames": int(latent.shape[0]),
            "bytes": _file_size(pt_path),
        },
    }
    temp_json = sidecar_path.with_name(sidecar_path.name + ".ywk-tmp")
    with temp_json.open("w", encoding="utf-8", newline="\n") as handle:
        json.dump(payload, handle, ensure_ascii=False, indent=2)
        handle.write("\n")
    _replace_atomically(temp_json, sidecar_path)

    rewritten = point_alias_at_latent(voice_id)
    return {
        "id": voice_id,
        "state": "built",
        "reason": None,
        "alias_rewritten": rewritten,
        "frames": int(latent.shape[0]),
    }


def _replace_atomically(temp: Path, target: Path) -> None:
    """``os.replace`` with a short retry -- Windows can refuse a busy target.

    ``torch.load`` opens the ``.pt`` with the CPython default share mode, which
    does **not** include ``FILE_SHARE_DELETE``, so a replace that lands while a
    real request is reading the old latent raises ``PermissionError``.  The read
    is milliseconds long (research 40 §6-2 measured 10.4..11.5 ms for the whole
    of ``prepare_reference``), so a few short retries close the window; if it
    still refuses, the exception stands and the item is recorded as failed
    rather than half-written.
    """
    for attempt in range(5):
        try:
            os.replace(temp, target)
            return
        except PermissionError:
            if attempt == 4:
                raise
            time.sleep(0.05 * (attempt + 1))


def _file_size(path: Path) -> int | None:
    try:
        return int(path.stat().st_size)
    except OSError:
        return None


def _sidecar_frames(sidecar: dict[str, Any] | None) -> int | None:
    if not isinstance(sidecar, dict):
        return None
    latent = sidecar.get("latent")
    if not isinstance(latent, dict):
        return None
    frames = latent.get("frames")
    return int(frames) if isinstance(frames, int) else None


# ---- the run -------------------------------------------------------------


def precompute_targets(ids: list[str] | None) -> list[str]:
    """The speaker ids a run will walk.  ``None`` means "every speaker"."""
    if ids is not None:
        return list(ids)
    try:
        specs = list(upstream.voice_registry.list())
    except (OSError, ValueError):
        return []
    out: list[str] = []
    for voice in specs:
        voice_id = str(getattr(voice, "voice_id", ""))
        if not voice_id or voice_id == DEFAULT_VOICE_ID:
            continue
        if bool(getattr(voice, "no_ref", False)) or getattr(voice, "ref_embed", None):
            continue
        out.append(voice_id)
    return out


def precompute_snapshot() -> dict[str, Any]:
    """``/ywk/status.precompute``."""
    with _precompute_lock:
        state = dict(_precompute)
    started = state.pop("started_at")
    finished = state.pop("finished_at")
    if started is None:
        elapsed = 0.0
    else:
        elapsed = round((finished if finished is not None else time.monotonic()) - started, 3)
    state["elapsed_s"] = elapsed
    return state


def start_precompute(*, ids: list[str] | None = None, force: bool = False) -> dict[str, Any]:
    """Start one run in a background thread.  Raises :class:`PrecomputeBusy`."""
    global _precompute_thread

    targets = precompute_targets(ids)
    run_id = uuid.uuid4().hex[:12]
    with _precompute_lock:
        if _precompute["state"] == "running":
            raise PrecomputeBusy(_precompute["id"])
        _precompute.update(
            state="running",
            id=run_id,
            done=0,
            total=len(targets),
            built=0,
            reused=0,
            skipped=0,
            failed=0,
            started_at=time.monotonic(),
            finished_at=None,
            last=None,
            error=None,
        )
    _precompute_cancel.clear()
    thread = threading.Thread(
        target=_precompute_run,
        args=(run_id, targets, bool(force)),
        name="ywk-precompute",
        daemon=True,
    )
    _precompute_thread = thread
    try:
        thread.start()
    except RuntimeError as exc:  # out of threads: do not leave the record "running"
        _finish_precompute(run_id, "failed", scrub_text(f"{type(exc).__name__}: {exc}"))
        raise
    return {"id": run_id, "total": len(targets), "state": "running"}


def _finish_precompute(run_id: str, state: str, error: str | None) -> None:
    with _precompute_lock:
        if _precompute["id"] != run_id:  # a newer run owns the record
            return
        _precompute["state"] = state
        if error is not None:
            _precompute["error"] = error
        _precompute["finished_at"] = time.monotonic()


def _precompute_run(run_id: str, voice_ids: list[str], force: bool) -> None:
    try:
        _precompute_run_items(run_id, voice_ids, force)
    finally:
        _clear_cancel_flag(_precompute_cancel, _precompute_lock, _precompute, run_id)


def _precompute_run_items(run_id: str, voice_ids: list[str], force: bool) -> None:
    """One item at a time, yielding to real requests before each (裁定 65).

    Unlike the warmup, a failed item does **not** stop the run: the warmup's
    "stop at the first failure" rule exists because a bad speaker id there means
    every later shot is wrong too, while here one unreadable wav among twelve
    presets must not cost the other eleven their latent.  The run still ends in
    ``failed`` -- with the first reason in ``error`` -- so nothing is swallowed.
    """
    total = len(voice_ids)
    first_error: str | None = None
    for index, voice_id in enumerate(voice_ids, start=1):
        if _precompute_cancel.is_set():
            _finish_precompute(run_id, "cancelled", None)
            return
        quiet = _wait_until_quiet(PRECOMPUTE_QUIET_WAIT_S, cancel=_precompute_cancel)
        if _precompute_cancel.is_set():
            _finish_precompute(run_id, "cancelled", None)
            return
        if not quiet:
            logger.info(
                "precompute %d/%d runs with %d real request(s) still in flight",
                index,
                total,
                pending_real_requests(),
            )
        started = time.perf_counter()
        try:
            outcome = precompute_one(voice_id, force=force)
        except Exception as exc:  # noqa: BLE001 -- one speaker must not kill the run
            message = scrub_text(f"{type(exc).__name__}: {exc}")
            outcome = {"id": voice_id, "state": "failed", "reason": message}
            if first_error is None:
                first_error = f"{voice_id}: {message}"
            logger.warning("precompute %d/%d failed: id=%s error=%s", index, total, voice_id, message)
        elapsed_ms = (time.perf_counter() - started) * 1000.0
        last = {
            "id": voice_id,
            "state": outcome["state"],
            "reason": outcome.get("reason"),
            "frames": outcome.get("frames"),
            "ms": round(elapsed_ms, 1),
        }
        with _precompute_lock:
            if _precompute["id"] != run_id:
                return
            _precompute["done"] = index
            _precompute["last"] = last
            key = outcome["state"]
            if key in {"built", "reused", "skipped", "failed"}:
                _precompute[key] = int(_precompute[key]) + 1
            if first_error is not None and _precompute["error"] is None:
                _precompute["error"] = first_error
        if outcome["state"] != "failed":
            # One line per speaker, like the warmup's one line per shot.
            logger.info(
                "precompute %d/%d id=%s state=%s frames=%s ms=%.0f",
                index,
                total,
                voice_id,
                outcome["state"],
                outcome.get("frames"),
                elapsed_ms,
            )
    _finish_precompute(run_id, "done" if first_error is None else "failed", first_error)


def precompute_options(body: Any) -> dict[str, Any]:
    """Check the ``POST /ywk/voices/precompute`` body (contract ⑶ 3-2 の規律)."""
    if body is None:
        body = {}
    if not isinstance(body, dict):
        raise YwkRequestError("request body must be a JSON object", code="ywk_invalid_body")
    for key in body:
        if key not in {"ids", "all", "force"}:
            raise YwkRequestError(f"unknown field: {key}", code="ywk_unknown_field", param=key)

    take_all = body.get("all")
    if take_all is not None and not isinstance(take_all, bool):
        raise YwkRequestError("all must be a boolean", code="ywk_type_error", param="all")
    force = body.get("force")
    if force is not None and not isinstance(force, bool):
        raise YwkRequestError("force must be a boolean", code="ywk_type_error", param="force")

    ids_raw = body.get("ids")
    ids: list[str] | None = None
    if ids_raw is not None:
        if not isinstance(ids_raw, list):
            raise YwkRequestError(
                "ids must be an array of strings", code="ywk_type_error", param="ids"
            )
        if len(ids_raw) > _PRECOMPUTE_MAX_IDS:
            raise YwkRequestError(
                f"ids must hold at most {_PRECOMPUTE_MAX_IDS} entries (got {len(ids_raw)})",
                code="ywk_out_of_range",
                param="ids",
            )
        ids = []
        for item in ids_raw:
            if not isinstance(item, str) or not item.strip():
                raise YwkRequestError(
                    "ids entries must be non-empty strings", code="ywk_type_error", param="ids"
                )
            value = item.strip()
            if value not in ids:
                ids.append(value)

    if ids is not None and take_all:
        raise YwkRequestError(
            "send ids or all:true, not both", code="ywk_invalid_body", param="ids"
        )
    if ids is None and not take_all:
        raise YwkRequestError(
            'send {"ids":[…]} or {"all":true}', code="ywk_out_of_range", param="ids"
        )
    if ids is not None and not ids:
        raise YwkRequestError(
            "ids must hold at least one speaker id", code="ywk_out_of_range", param="ids"
        )

    if ids is not None:
        unknown = [item for item in ids if not _registry_knows(item)]
        if unknown:
            raise YwkRequestError(
                f"unknown voice: {', '.join(unknown[:8])}",
                code="ywk_unknown_voice",
                param="ids",
            )
    return {"ids": ids, "force": bool(force)}


@app.post("/ywk/voices/precompute")
async def ywk_start_precompute(request: Request):  # noqa: ANN201
    raw = await request.body()
    if raw.strip():
        try:
            body = json.loads(raw.decode("utf-8"))
        except (UnicodeDecodeError, json.JSONDecodeError) as exc:
            return ywk_error(f"request body is not valid JSON: {exc}", code="ywk_invalid_body")
    else:
        body = {}

    try:
        options = precompute_options(body)
    except YwkRequestError as exc:
        return ywk_error(exc.message, code=exc.code, param=exc.param)

    try:
        started = start_precompute(**options)
    except PrecomputeBusy as exc:
        return ywk_error(
            f"事前計算が走行中（id={exc.id}）。"
            f"終わりを待つか DELETE /ywk/voices/precompute/{exc.id} で止める。",
            status_code=409,
            code="ywk_precompute_running",
        )
    return JSONResponse(status_code=202, content=started)


@app.delete("/ywk/voices/precompute/{run_id}")
def ywk_cancel_precompute(run_id: str):  # noqa: ANN201
    """Cancel: the runner stops **before the next speaker**.

    The encode already on the device runs to the end, exactly like the warmup's
    cancel (contract ⑺ 7-2) and the upstream's own lack of cancellation (⑶ 3-4).
    """
    with _precompute_lock:
        current = _precompute["id"]
        state = _precompute["state"]
    if current != run_id:
        return ywk_error(
            f"unknown precompute id: {run_id}",
            status_code=404,
            code="ywk_precompute_unknown_id",
        )
    if state != "running":
        return {"id": run_id, "state": state, "cancel_requested": False}
    _precompute_cancel.set()
    with _pending_cond:  # wake a thread parked in _wait_until_quiet
        _pending_cond.notify_all()
    return {"id": run_id, "state": "cancelling", "cancel_requested": True}


@app.delete("/ywk/voices/{voice_id}/latent")
def ywk_drop_latent(voice_id: str):  # noqa: ANN201
    """Undo the bake for one speaker: alias back to the wav, two files gone.

    Without this the alias the wrapper writes is a one-way door.  ``resolve()``
    reads aliases before it scans (voices.py:80-88) and the upstream's three
    write ports are closed (⑷ 4-3), so 便 D deleting ``voices/<話者>.wav`` would
    leave the speaker in the list, still speaking, from a ``.pt`` nothing points
    at any more.  This is the port that makes ⑷ 4-4's four-file deletion an API
    call instead of a file-by-file chore.
    """
    if not _registry_knows(voice_id):
        return ywk_error(
            f"unknown voice: {voice_id}", status_code=404, code="ywk_unknown_voice"
        )
    with _precompute_lock:
        running = _precompute["state"] == "running"
        run_id = _precompute["id"]
    if running:
        # The runner would write the alias straight back.
        return ywk_error(
            f"事前計算が走行中（id={run_id}）。"
            f"終わりを待つか DELETE /ywk/voices/precompute/{run_id} で止める。",
            status_code=409,
            code="ywk_precompute_running",
        )
    try:
        return drop_latent(voice_id)
    except (OSError, ValueError) as exc:
        return ywk_error(
            f"潜在を外せなかった: {type(exc).__name__}: {exc}",
            status_code=500,
            code="ywk_server_error",
        )


def precompute_on_start_enabled() -> bool:
    """Default **on for ``rocm-*`` only** (decisions.md 11 / 65).

    decisions.md 11 refused the latent cache for the distribution at large: on a
    CUDA GPU the saving is 40..115 ms and not worth the moving parts.  decisions
    65 granted it to the Radeon build, where the same switch costs 0.95..1.44 s.
    So the route exists on every variant and only the Radeon variants fire it by
    themselves.  ``YWK_PRECOMPUTE_ON_START`` overrides in both directions,
    except on v5, where there is nothing to precompute.
    """
    if current_model_family() == FAMILY_V5:
        return False
    raw = os.environ.get("YWK_PRECOMPUTE_ON_START")
    if raw is None or str(raw).strip() == "":
        return variant_is_rocm()
    return _truthy(raw)


# --------------------------------------------------------------------------
# 8-2. 本体から参照ボイスを受ける「受け箱」（裁定 160）
#
# 司令官の言葉（2026-09-24）＝「参照ボイスを本体から受け付ける口も新設できるかな。」
#
# **これは登録口ではない**。上流の書き込み 3 口（``POST``/``PUT``/``DELETE
# /v1/audio/voices``）を外した理由は消えていない（契約 ⑷ 4-3・⑼ D-3）＝api_key が
# 無いポートに multipart の登録口を開けると、利用者が開いているどのページからでも
# 音声ファイルを書き込める（multipart/form-data は CORS の simple request＝preflight
# 無しで届く）。だからこの口は次の 4 つで別物になっている：
#
# ⑴ **JSON だけ**（``Content-Type: application/json``）＝JSON の POST は simple
#    request にならないので、ブラウザからは必ず preflight が要る。CORS のヘッダを
#    1 つも返さないこの server では、その preflight が通らない。
# ⑵ **``Origin``／``Referer`` を持つ要求は 403**＝ブラウザは cross-origin の POST に
#    必ず ``Origin`` を付ける。本体（読み分けちゃん2）はデスクトップのアプリなので
#    どちらも付けない。⑴ の裏を掻く道（将来 CORS を開ける・拡張機能）を先に塞ぐ。
# ⑶ **受け箱に置くだけ**＝``voices.json``／``voices.ywk.json``／``refs\`` には
#    1 行も書かない。所有者はランチャのままである（契約 ⑷ 4-3）。
# ⑷ **32 MiB の上限**＝ポートを掴んだだけで利用者データを埋められないようにする。
#
# 置く物は 2 檔＝``voices\inbox\<id>.<ext>``（音声そのもの）と同名の ``.json``
# （sidecar＝素性と state）。state を進めるのは**ランチャ**で、この server は
# ``queued`` を書いて ``/ywk/status.voices.inbox`` に件数を載せるだけである。
# --------------------------------------------------------------------------

#: ``voices_dir`` の下に切る受け箱の名（``latents/``・``refs/`` の隣）。
#: **上流の走査は ``voices_dir`` 直下 1 段だけ**なので、ここに置いた音声は
#: 話者として一覧に増えない（``latents/`` と同じ理由＝契約 ⑷ 4-4）。
INBOX_SUBDIR = "inbox"

#: 復号後の音声の上限（バイト）。30 秒の wav は 3 MB 級なので 32 MiB は十分に広い。
IMPORT_MAX_BYTES = 32 * 1024 * 1024
#: The largest request body the import route will read at all: the base64 of 32 MiB plus the
#: JSON around it (検分の是正 3＝bigger bodies are refused on Content-Length before reading).
IMPORT_MAX_BODY_BYTES = IMPORT_MAX_BYTES * 4 // 3 + 256 * 1024

#: 表示名の上限＝ランチャの ``VoiceNameValidator.MaxLength`` と**同じ 64**。
#: 数え方も同じ＝**UTF-16 の符号単位**（C# の ``string.Length``）。
IMPORT_NAME_MAX = 64

#: caption の上限（字）。
IMPORT_CAPTION_MAX = 200

#: client の上限（字）。
IMPORT_CLIENT_MAX = 64

#: 受け付ける body の鍵（``/v1/audio/speech`` と同じ白名簿の規律＝契約 ⑶ 3-2）。
IMPORT_FIELDS = frozenset({"display_name", "audio_base64", "format", "caption", "client"})

#: 受け付ける形＝ランチャの ``VoiceIds.WavExtensions`` と**同じ 5 つ**
#: （配布する実行系の soundfile が実際に読める形だけ）。
IMPORT_FORMATS = ("wav", "mp3", "flac", "ogg", "opus")

#: sidecar の ``state`` の全部。進めるのはランチャで、server は ``queued`` しか書かない。
IMPORT_STATES = ("queued", "registering", "done", "failed")

#: 受け箱の id の形（``os.urandom(12).hex()``＝小文字 16 進 24 字）。
_IMPORT_ID = re.compile(r"\A[0-9a-f]{24}\Z")

#: C# の ``char.IsControl`` と同じ集合＝Unicode の一般カテゴリ ``Cc``
#: （U+0000〜U+001F と U+007F〜U+009F）。
_CONTROL = re.compile(r"[\u0000-\u001f\u007f-\u009f]")

#: 受け箱を読み書きする間の錠（件数の数え上げと書き込みが噛み合わないようにする）。
_inbox_lock = threading.Lock()


def inbox_dir() -> Path:
    """``<voices_dir>/inbox``。"""
    return _voices_root() / INBOX_SUBDIR


def utf16_length(text: str) -> int:
    """C# の ``string.Length`` と同じ数え方（**UTF-16 の符号単位**）。

    Python の ``len()`` は符号位置を数えるので、絵文字のような追加面の字で
    ランチャの検分と 1 字ずれる。名前の上限はランチャと**同じ規則**でなければ
    「受け箱は通ったのにランチャが弾く」形の失敗を作るので、ここで揃える。
    """
    return len(text.encode("utf-16-le")) // 2


def validate_voice_name(name: Any) -> str | None:
    """ランチャの ``VoiceNameValidator.Validate`` を写した**純関数**（裁定 160）。

    通れば ``None``、駄目なら理由 1 行。写した規則は 4 つで、
    ``launcher/IrodoriTtsYwk.Launcher/ViewModels/VoiceNameValidator.cs`` と
    **1 つずつ対応している**：

    ⑴ 空（前後の空白を落として 0 字）
    ⑵ 64 字超（UTF-16 の符号単位）
    ⑶ 制御文字
    ⑷ 参照なしを指す名（「デフォルト」と上流の別名 5 つ・大小無視）

    5 つめの「既にある名」はここでは見ない＝**409** の別の態だからである
    （契約 ⑷ 4-5）。ランチャ側は同じ 1 本の検分で 5 つとも見る。
    """
    if not isinstance(name, str):
        return "display_name must be a string"
    trimmed = name.strip()
    if not trimmed:
        return "display_name must not be empty"
    if utf16_length(trimmed) > IMPORT_NAME_MAX:
        return f"display_name must be at most {IMPORT_NAME_MAX} characters"
    if _CONTROL.search(trimmed):
        return "display_name must not contain control characters"
    if trimmed == DEFAULT_VOICE_ID or trimmed.casefold() in {
        alias.casefold() for alias in NO_REF_VOICE_IDS
    }:
        return f"display_name is reserved: {trimmed}"
    return None


def audio_magic_matches(data: bytes, fmt: str) -> bool:
    """先頭の数バイトが ``format`` と合っているか（**純関数**）。

    復号だけでは「base64 として正しい何か」しか判らない。受け箱は音声しか
    受けないので、容れ物の印だけは見る（中身の完全な検分は soundfile の仕事で、
    それはランチャが登録するときに走る）。
    """
    if fmt == "wav":
        return data[:4] == b"RIFF"
    if fmt == "mp3":
        # ID3 タグ付き、または生のフレーム同期（11 ビットが全部 1）。
        return data[:3] == b"ID3" or (
            len(data) >= 2 and data[0] == 0xFF and (data[1] & 0xE0) == 0xE0
        )
    if fmt == "flac":
        return data[:4] == b"fLaC"
    if fmt in ("ogg", "opus"):
        # opus は Ogg の容れ物に入っている（配布する libsndfile が読む形）。
        return data[:4] == b"OggS"
    return False


def _inbox_sidecars() -> list[dict[str, Any]]:
    """受け箱の sidecar を全部読む。**投げない**（状態の欄から呼ばれる）。"""
    out: list[dict[str, Any]] = []
    root = inbox_dir()
    try:
        names = sorted(path.name for path in root.glob("*.json"))
    except OSError:
        return out
    for name in names:
        record = _read_sidecar(root / name)
        if record is not None:
            out.append(record)
    return out


def _read_sidecar(path: Path) -> dict[str, Any] | None:
    try:
        with path.open("r", encoding="utf-8") as handle:
            payload = json.load(handle)
    except (OSError, ValueError):
        return None
    return payload if isinstance(payload, dict) else None


def inbox_pending_count() -> int:
    """``/ywk/status.voices.inbox``＝``queued``／``registering`` の件数。

    ランチャは 2 秒ごとの標本でこの数を見て、0 より大きければ受け箱を処理する
    （契約 ⑹）。**投げない**＝状態の route を道連れにしない。
    """
    try:
        return sum(
            1
            for record in _inbox_sidecars()
            if str(record.get("state") or "") in ("queued", "registering")
        )
    except Exception:  # noqa: BLE001 -- a status field must never fail
        return 0


def _queued_display_names() -> set[str]:
    """まだ登録されていない受け箱の表示名（重複の判定に使う）。"""
    names: set[str] = set()
    for record in _inbox_sidecars():
        if str(record.get("state") or "") in ("queued", "registering"):
            name = record.get("display_name")
            if isinstance(name, str) and name.strip():
                names.add(name.strip())
    return names


def _existing_voice_ids() -> set[str]:
    """いま話者として存在する名の全部（別名表＋配布版の台帳＋走査）。"""
    ids: set[str] = set()
    try:
        ids.update(str(item["id"]) for item in _voice_list())
    except Exception:  # noqa: BLE001 -- a broken ledger must not 500 this route
        pass
    try:
        ids.update(_voice_meta().keys())
    except Exception:  # noqa: BLE001 -- ditto
        pass
    return ids


class YwkImportError(Exception):
    """受け箱の 1 態（status_code を持つ＝400 以外も返すため）。"""

    def __init__(
        self, message: str, *, status_code: int, code: str, param: str | None = None
    ) -> None:
        super().__init__(message)
        self.message = message
        self.status_code = status_code
        self.code = code
        self.param = param


def _check_import_shape(body: Any) -> dict[str, Any]:
    """body の形を見る（白名簿・型・値域）。``YwkImportError`` を投げる。"""
    if not isinstance(body, dict):
        raise YwkImportError(
            "request body must be a JSON object", status_code=400, code="ywk_invalid_body"
        )
    for key in body:
        if key not in IMPORT_FIELDS:
            raise YwkImportError(
                f"unknown field: {key}", status_code=400, code="ywk_unknown_field", param=key
            )

    fmt = body.get("format")
    if not isinstance(fmt, str):
        raise YwkImportError(
            "format must be a string", status_code=400, code="ywk_type_error", param="format"
        )
    fmt = fmt.strip().lower()
    if fmt not in IMPORT_FORMATS:
        raise YwkImportError(
            f"format must be one of: {', '.join(IMPORT_FORMATS)}",
            status_code=400,
            code="ywk_invalid_enum",
            param="format",
        )

    audio = body.get("audio_base64")
    if not isinstance(audio, str) or not audio.strip():
        raise YwkImportError(
            "audio_base64 must be a non-empty string",
            status_code=400,
            code="ywk_type_error",
            param="audio_base64",
        )

    caption = body.get("caption")
    if caption is not None:
        if not isinstance(caption, str):
            raise YwkImportError(
                "caption must be a string",
                status_code=400,
                code="ywk_type_error",
                param="caption",
            )
        if len(caption) > IMPORT_CAPTION_MAX:
            raise YwkImportError(
                f"caption must be at most {IMPORT_CAPTION_MAX} characters",
                status_code=400,
                code="ywk_out_of_range",
                param="caption",
            )
        caption = caption.strip() or None

    client = body.get("client")
    if client is not None:
        if not isinstance(client, str):
            raise YwkImportError(
                "client must be a string", status_code=400, code="ywk_type_error", param="client"
            )
        if len(client) > IMPORT_CLIENT_MAX:
            raise YwkImportError(
                f"client must be at most {IMPORT_CLIENT_MAX} characters",
                status_code=400,
                code="ywk_out_of_range",
                param="client",
            )
        client = client.strip() or None

    name_error = validate_voice_name(body.get("display_name"))
    if name_error is not None:
        raise YwkImportError(
            name_error, status_code=400, code="ywk_import_bad_name", param="display_name"
        )

    return {
        "display_name": str(body["display_name"]).strip(),
        "audio_base64": audio,
        "format": fmt,
        "caption": caption,
        "client": client,
    }


def _decode_import_audio(encoded: str, fmt: str) -> bytes:
    """base64 を解いて容れ物の印を見る（大きさは**解く前に**見る）。

    ``len(base64) * 3 // 4`` が上限を超えていれば、32 MiB を超える文字列を
    そのままメモリに展開せずに 413 を返せる。
    """
    compact = "".join(encoded.split())
    if len(compact) // 4 * 3 > IMPORT_MAX_BYTES:
        raise YwkImportError(
            f"audio must be at most {IMPORT_MAX_BYTES} bytes",
            status_code=413,
            code="ywk_import_too_large",
            param="audio_base64",
        )
    try:
        data = base64.b64decode(compact, validate=True)
    except (ValueError, binascii.Error):
        raise YwkImportError(
            "audio_base64 is not valid base64",
            status_code=400,
            code="ywk_import_bad_audio",
            param="audio_base64",
        ) from None
    if len(data) > IMPORT_MAX_BYTES:
        raise YwkImportError(
            f"audio must be at most {IMPORT_MAX_BYTES} bytes",
            status_code=413,
            code="ywk_import_too_large",
            param="audio_base64",
        )
    if not audio_magic_matches(data, fmt):
        raise YwkImportError(
            f"audio does not look like {fmt}",
            status_code=400,
            code="ywk_import_bad_audio",
            param="audio_base64",
        )
    return data


def _write_atomic(path: Path, payload: bytes) -> None:
    """temp → ``os.replace``（潜在の sidecar と同じ作法＝半端な檔を残さない）。"""
    temp = path.with_name(path.name + ".tmp")
    with temp.open("wb") as handle:
        handle.write(payload)
    os.replace(temp, path)


@app.post("/ywk/voices/import")
async def ywk_import_voice(request: Request):  # noqa: ANN201
    """本体から参照ボイスを受けて**受け箱に置く**（契約 ⑷ 4-5・裁定 160）。

    202 を返した時点で在るのは受け箱の 2 檔だけで、話者はまだ増えていない。
    増やすのはランチャ（所有者＝契約 ⑷ 4-3）で、本体は
    ``GET /ywk/voices/import/{id}`` が ``done`` になるのを待ってから
    ``GET /ywk/voices`` を読み直す。
    """
    # ⑴ ブラウザ避け＝**いちばん先に見る**（何も書かずに断る）。
    for header in ("origin", "referer"):
        if (request.headers.get(header) or "").strip():
            return ywk_error(
                "this port does not accept browser-originated writes",
                status_code=403,
                code="ywk_browser_origin",
            )

    # ⑵ JSON だけ＝multipart は口ごと無い（登録口を外した理由がそのまま効く）。
    content_type = (request.headers.get("content-type") or "").split(";")[0].strip().lower()
    if content_type != "application/json":
        return ywk_error(
            'send Content-Type: application/json (multipart is not accepted)',
            status_code=415,
            code="ywk_import_json_only",
        )

    # 検分の是正 3＝申告の大きさで先に断る（32 MiB の base64＋余白より大きい本文は読まずに 413）。
    declared = (request.headers.get("content-length") or "").strip()
    if declared.isdigit() and int(declared) > IMPORT_MAX_BODY_BYTES:
        return ywk_error(
            f"request body must be at most {IMPORT_MAX_BODY_BYTES} bytes",
            status_code=413,
            code="ywk_import_too_large",
        )
    raw = await request.body()
    try:
        body = json.loads(raw.decode("utf-8"))
    except (UnicodeDecodeError, json.JSONDecodeError) as exc:
        return ywk_error(f"request body is not valid JSON: {exc}", code="ywk_invalid_body")

    try:
        fields = _check_import_shape(body)
    except YwkImportError as exc:
        return ywk_error(
            exc.message, status_code=exc.status_code, code=exc.code, param=exc.param
        )

    name = fields["display_name"]
    with _inbox_lock:
        if name in _existing_voice_ids() or name in _queued_display_names():
            return ywk_error(
                f"voice already exists: {name}",
                status_code=409,
                code="ywk_voice_exists",
                param="display_name",
            )

        try:
            data = _decode_import_audio(fields["audio_base64"], fields["format"])
        except YwkImportError as exc:
            return ywk_error(
                exc.message, status_code=exc.status_code, code=exc.code, param=exc.param
            )

        import_id = os.urandom(12).hex()
        received_at = datetime.now(timezone.utc).isoformat(timespec="seconds").replace(
            "+00:00", "Z"
        )
        record = {
            "id": import_id,
            "display_name": name,
            "caption": fields["caption"],
            "format": fields["format"],
            "client": fields["client"],
            "received_at": received_at,
            "state": "queued",
            "error": None,
            "bytes": len(data),
        }
        root = inbox_dir()
        try:
            root.mkdir(parents=True, exist_ok=True)
            # **音声を先・sidecar を後**＝sidecar が在れば音声も在る、が常に成り立つ。
            _write_atomic(root / f"{import_id}.{fields['format']}", data)
            _write_atomic(
                root / f"{import_id}.json",
                json.dumps(record, ensure_ascii=False, indent=2).encode("utf-8"),
            )
        except OSError as exc:
            # 検分の是正 3＝sidecar が書けなかった回は音声だけを残さない（Sweep は sidecar からしか辿れない）。
            try:
                (root / f"{import_id}.{fields['format']}").unlink(missing_ok=True)
            except OSError:
                pass
            return ywk_error(
                f"could not store the reference audio: {type(exc).__name__}: {exc}",
                status_code=500,
                code="ywk_server_error",
            )

    logger.info(
        "voice import queued id=%s bytes=%d format=%s client=%s",
        import_id,
        len(data),
        fields["format"],
        fields["client"] or "-",
    )
    return JSONResponse(
        status_code=202,
        content={"id": import_id, "state": "queued", "display_name": name},
    )


@app.get("/ywk/voices/import/{import_id}")
def ywk_import_status(import_id: str):  # noqa: ANN201
    """受け箱の 1 件の今（契約 ⑷ 4-5）。``state`` を進めるのはランチャである。"""
    if not _IMPORT_ID.match(import_id or ""):
        return ywk_error(
            f"unknown import id: {import_id}",
            status_code=404,
            code="ywk_import_unknown",
        )
    record = _read_sidecar(inbox_dir() / f"{import_id}.json")
    if record is None:
        return ywk_error(
            f"unknown import id: {import_id}",
            status_code=404,
            code="ywk_import_unknown",
        )
    state = str(record.get("state") or "")
    if state not in IMPORT_STATES:
        # 読めない state は「失敗」と読む＝本体を永久に待たせない。
        state = "failed"
    error = record.get("error")
    return {
        "id": import_id,
        "state": state,
        "display_name": str(record.get("display_name") or ""),
        "error": error if isinstance(error, str) and error else None,
        "received_at": record.get("received_at"),
    }


# --------------------------------------------------------------------------
# 8-3. voices for the v5 backend (docs/design/cpu-fast.md §5)
# --------------------------------------------------------------------------


def _v5_voice_sources(voice: Any) -> tuple[list[str], str | None]:
    """The recordings behind a speaker -- also behind one that ``voices.json``
    points at a baked v4 latent, which v5 cannot read (Radeon PCs have only those)."""
    paths, reason, _why = _wav_sources_for(voice, read_sidecar(str(getattr(voice, "voice_id", ""))))
    return paths, reason


def _v5_all_voices() -> list[Any] | None:
    try:
        return list(upstream.voice_registry.list())
    except (OSError, ValueError):
        return None


if CPU_BACKEND is not None:
    from ywk_cpu_backend import VoiceHooks  # noqa: E402

    CPU_BACKEND.connect(
        VoiceHooks(
            root=_voices_root,
            sources=_v5_voice_sources,
            stem=latent_stem,
            digest=file_digest,
            all=_v5_all_voices,
            wait_quiet=lambda: _wait_until_quiet(PRECOMPUTE_QUIET_WAIT_S),
        )
    )


# --------------------------------------------------------------------------
# 9. startup checks
# --------------------------------------------------------------------------

# The routes above changed the schema; drop FastAPI's cached copy.
app.openapi_schema = None

_fastapi_openapi = app.openapi


def ywk_openapi() -> dict[str, Any]:
    """Keep ``SpeechRequest``/``IrodoriOptions`` in ``/openapi.json``.

    The replacement ``POST /v1/audio/speech`` takes a raw ``Request`` so that
    the whitelist runs before pydantic does (otherwise an over-long ``input``
    would 422 with the body echoed back).  That would drop the two models out
    of the generated schema, and the 44 field names in ``IrodoriOptions`` are
    the one thing the upstream openapi *was* good for, so they are injected
    back here -- straight from the live pydantic models, not from a copy.
    The two fields only this wrapper has are added, marked as such.
    """
    if app.openapi_schema is not None:
        return app.openapi_schema
    schema = _fastapi_openapi()
    model_schema = upstream.SpeechRequest.model_json_schema(
        ref_template="#/components/schemas/{model}"
    )
    components = schema.setdefault("components", {}).setdefault("schemas", {})
    for name, definition in model_schema.pop("$defs", {}).items():
        components.setdefault(name, definition)
    components["SpeechRequest"] = model_schema
    options = components.get("IrodoriOptions", {}).get("properties")
    if options is not None:
        ywk_params.add_wrapper_fields(options)
    operation = schema.get("paths", {}).get("/v1/audio/speech", {}).get("post")
    if operation is not None:
        operation["requestBody"] = {
            "required": True,
            "content": {
                "application/json": {"schema": {"$ref": "#/components/schemas/SpeechRequest"}}
            },
        }
    app.openapi_schema = schema
    return schema


app.openapi = ywk_openapi


def check_openapi_drift() -> list[str]:
    """Compare ``ywk_params`` with the live upstream openapi (design §4-2)."""
    try:
        problems = ywk_params.openapi_mismatches(app.openapi())
    except Exception as exc:  # noqa: BLE001 -- drift detection must not stop startup
        return [f"openapi の突合に失敗: {type(exc).__name__}: {exc}"]
    for line in problems:
        sys.stderr.write(f"ywk_server: openapi drift: {line}\n")
    return problems


OPENAPI_DRIFT = check_openapi_drift()


def banner() -> str:
    line = (
        f"ywk_server {YWK_VERSION} "
        f"upstream={UPSTREAM_IRODORI_TTS}/{UPSTREAM_SERVER} "
        f"variant={current_variant()} "
        f"device={EFFECTIVE_DEVICES['model']}/{EFFECTIVE_DEVICES['codec']} "
        f"precision={os.environ.get('IRODORI_MODEL_PRECISION')}"
    )
    if "miopen_db" in VARIANT_ENV:
        # Last two segments only, like ``/ywk/status.voices.dir``: the banner
        # ends up in the launcher's log window.
        db = Path(VARIANT_ENV["miopen_db"])
        line += f" miopen={db.parent.name}/{db.name}"
    # decisions.md 160: the three allocator settings, so a log window says which
    # of them this process actually got (the env two come from the launcher).
    if "conv_empty_cache" in ALLOCATOR_FLAGS:
        line += f" conv_empty_cache={ALLOCATOR_FLAGS['conv_empty_cache']}"
    # torch reads the CUDA name first, then the HIP name (検分の是正): show what torch will read.
    alloc_conf = os.environ.get("PYTORCH_CUDA_ALLOC_CONF") or os.environ.get("PYTORCH_HIP_ALLOC_CONF")
    if alloc_conf:
        line += f" alloc_conf={alloc_conf}"
    cache_size = os.environ.get("GPU_RESOURCE_CACHE_SIZE")
    if cache_size is not None:
        line += f" gpu_resource_cache={cache_size}"
    if ALLOCATOR_FLAGS.get("allocator_gc"):
        line += f" allocator_gc={ALLOCATOR_FLAGS['allocator_gc']}"
        fraction = ALLOCATOR_FLAGS.get("allocator_fraction")
        if isinstance(fraction, float):
            line += f"@{fraction:.2f}"
    if "gpu_memory_limit" in ALLOCATOR_FLAGS:
        state = ALLOCATOR_FLAGS["gpu_memory_limit"]
        limit_bytes = ALLOCATOR_FLAGS.get("gpu_memory_limit_bytes")
        shown = f"{limit_bytes / 2**30:.1f}GiB" if isinstance(limit_bytes, int) else state
        line += f" gpu_memory_limit={shown}"
    return line


def main(argv: list[str] | None = None) -> None:
    import uvicorn  # noqa: PLC0415

    logging.basicConfig(level=logging.INFO, format="%(levelname)s:%(name)s:%(message)s")
    parser = argparse.ArgumentParser(prog="ywk_server", description="irodori-TTS for yomiwakechan")
    parser.add_argument("--host", default=settings.host)
    parser.add_argument("--port", type=int, default=settings.port)
    args = parser.parse_args(argv)

    sys.stderr.write(banner() + "\n")
    sys.stderr.flush()
    uvicorn.run(app, host=str(args.host), port=int(args.port))


if __name__ == "__main__":
    main()

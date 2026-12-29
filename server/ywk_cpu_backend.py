"""The ``cpu-fast`` backend: irodori-cpu as a child process (docs/design/cpu-fast.md §2・§3・§5).

What this module is
-------------------
The server stays one Python process with one ``ywk_server.py``.  When
``YWK_VARIANT`` is ``cpu-fast``, :func:`install` runs **before the upstream
server is imported** and puts stand-ins where that import expects torch and the
v4 runtime.  The upstream ``app.py`` / ``runtime.py`` / ``audio.py`` then load
unmodified, and everything written on top of them -- request models, option
folding, chunk splitting, SSE frames, the queue, the load lock, the log line
``runtime loaded in`` -- keeps working as it is.

What answers in place of the v4 runtime is a C++ program, kept running as a
child and spoken to in JSON Lines::

    python -m ywk_server  --stdin-->   irodori-cpu worker MODEL.gguf --add-voice N=F ...
                          <--stdout--  ready | chunk* end | error | fatal

Facts about that program that shape the code (read in its source, v0.2.1, and
measured on this PC, 2026-12-29):

* It speaks one request at a time and **cannot be cancelled**; to abort is to
  kill it.  Starting again takes 0.6 s, or 1.2 s with thirteen voices.
* Voices come from *voice files* it makes itself out of a WAVE recording
  (0.5-1.6 s each).  Our build takes a new one while it runs (``add_voice``,
  patches/irodori-cpu/0002); the original only at its start, which then means a
  new child.  Neither can drop a voice.
* It refuses instead of clamping: an unknown key, a caption over 256 tokens, a
  length outside 0.5-60 s, a voice caption next to a recording, a text that
  needs several requests in the voice ``none``.  v4 answers 200 to all of
  these, so they are absorbed here (§4-4).
* An ``error`` can follow ``chunk`` lines, so audio counts only after ``end``.

This module never imports ``ywk_server`` (which runs as ``__main__``): what it
needs from there is handed to :meth:`Backend.connect`.
"""

from __future__ import annotations

import base64
import dataclasses
import hashlib
import importlib.machinery
import importlib.util
import io
import json
import logging
import math
import os
import queue
import random
import re
import shutil
import subprocess
import sys
import threading
import time
import types
import uuid
import wave
from collections import deque
from collections.abc import Callable, Mapping
from contextvars import ContextVar
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any

import ywk_emoji
import ywk_emoji_tags

logger = logging.getLogger("ywk_cpu_backend")

EXE_ENV = "YWK_CPU_FAST_EXE"
MODEL_ENV = "YWK_CPU_FAST_MODEL"
THREADS_ENV = "YWK_CPU_FAST_THREADS"
DECODER_ENV = "YWK_CPU_FAST_DECODER"
FIX_ENV = "YWK_CPU_FAST_FIX_CAPTION_VOICE"

DECODERS = ("original", "w768-48k", "w384-48k")
#: 既定（司令官が聴いてから見直す）.  Upstream says it sounds like ``original``.
DEFAULT_DECODER = "w768-48k"

SAMPLE_RATE = 48000
PRECISION = "int8"

#: The child takes seeds up to 2^53-1; the contract allows 2^63-1.
SEED_MASK = 2**53 - 1
#: The lengths the child speaks, in seconds.
MIN_SECONDS, MAX_SECONDS = 0.5, 60.0

#: Every option key that may reach the child.  An unknown key is an error there,
#: so nothing gets through that is not named here.
OPTION_KEYS = frozenset(
    {
        "seed",
        "seconds",
        "duration_scale",
        "voice_caption",
        "instructions",
        "keep_tail",
        "tail_window_size",
        "tail_std_threshold",
        "tail_mean_threshold",
    }
)

#: Where a lone v4-style ``caption`` goes when the voice has no recording.  v4's
#: caption says voice and style in one text while v5 has a slot for each, so by
#: default (既定・聴いてから見直す) the same text goes into both.
SINGLE_CAPTION_WITHOUT_REFERENCE = ("voice_caption", "instructions")

#: Load time of a 1.76 GB file off a slow disk, with a virus scanner behind it.
READY_TIMEOUT_S = 300.0
#: One request.  The slowest CPU this is meant for makes 60 s of speech in
#: well under this; past it the child is taken for hung and replaced.
REQUEST_TIMEOUT_S = 180.0
VOICE_TIMEOUT_S = 180.0

#: Changes when a voice file made earlier must be made again.
VOICE_RECIPE = "irodori-cpu-voice/1"
VOICE_SUFFIX = ".voice.gguf"
#: The child takes at most 120 s of recording.
VOICE_MAX_SECONDS = 120.0
#: It counts each recording in whole frames of 0.04 s, so several that add up to
#: exactly 120 s are over.  This much is left free per recording.
VOICE_MARGIN_S = 0.1
#: A last piece shorter than this is left out; under one frame it is refused.
VOICE_LEAST_SECONDS = 1.0
#: What ``irodori-cpu voice`` says when the *recording* is at fault.  It ends
#: with exit code 1 for everything else as well (a full disk, no memory).
_RECORDING_REFUSED = (
    "shorter than one",
    "cannot resample",
    "a reference is at most",
    "frames of the codec together",
)
#: How long a voice file the child refused twice is not made again.
SPOILED_REST_S = 300.0
#: How often the voices folder is looked at for new and deleted speakers.
VOICE_POLL_S = 3.0
#: A round that failed over something passing is repeated after this long, then
#: after twice as long, and so on up to the second number.
VOICE_RETRY_S = (10.0, 600.0)

#: -- Fixed caption voices (docs/design/cpu-fast.md §10) ------------------------
#: Changes whenever the same description and seed would lead to another voice:
#: any number or text below.  Part of the stored key and of ``model.sound_key``.
#: capfix1 took the first candidate that passed and was never released; capfix2
#: takes the widest of all of them (see ``FixedVoices._search``).
FIX_RECIPE = "capfix2"
#: What every candidate says.  Long enough, and with enough s and sh sounds, to
#: show how high the voice reaches.
FIX_TEXT = "こんにちは、今日はいい天気ですね。少し涼しい風が吹いていて、過ごしやすい一日になりそうです。"
FIX_TRIES = 8
#: From one candidate's seed to the next one's.
FIX_SEED_STEP = 7919
#: 12-16 kHz against everything above 50 Hz.  Takes cut at 8 or 12 kHz are far below.
FIX_LEAST_HIGH_DB = -35.0

#: Windows allows 32,767 characters on a command line.
_COMMAND_LINE_ROOM = 30000

_CREATE_NO_WINDOW = 0x08000000


class ConfigError(Exception):
    """The environment is unusable; one line, no path in it."""


class StandInUsed(RuntimeError):
    """Something reached for torch in a process that has none."""


class ChildGone(Exception):
    """The child ended, or gave no answer in time."""


class VoiceUnreadable(ValueError):
    """The child started, but without the voice this request needs."""


class RecordingBusy(ValueError):
    """The recording is there but cannot be opened now (scanner, sync, editor)."""


class ChildRefused(Exception):
    """The child answered ``error``."""

    def __init__(self, code: str, option: str | None, message: str) -> None:
        super().__init__(message)
        self.code = code
        self.option = option
        self.message = message


# ---------------------------------------------------------------------------
# Configuration
# ---------------------------------------------------------------------------


@dataclass(frozen=True)
class Config:
    exe: Path
    model: Path
    threads: int
    decoder: str = DEFAULT_DECODER
    fix_caption_voice: bool = False

    @property
    def command(self) -> list[str]:
        """How to start the program.  A ``.py`` runs under this interpreter:
        that is how the tests put a stand-in for the C++ program here."""
        if self.exe.suffix.lower() == ".py":
            return [sys.executable, "-B", str(self.exe)]
        return [str(self.exe)]


def default_threads() -> int:
    return min(8, max(2, (os.cpu_count() or 2) // 2))


def read_config(env: Mapping[str, str]) -> Config:
    """§3.  The two paths are required; a typo in the two knobs is not fatal."""
    paths: list[Path] = []
    for name in (EXE_ENV, MODEL_ENV):
        raw = str(env.get(name, "") or "").strip()
        if not raw:
            raise ConfigError(f"{name} is not set (YWK_VARIANT=cpu-fast needs it)")
        path = Path(raw)
        if not path.is_file():
            raise ConfigError(f"{name} does not name a file ({path.name})")
        paths.append(path.absolute())

    threads = default_threads()
    raw = str(env.get(THREADS_ENV, "") or "").strip()
    if raw:
        try:
            if int(raw) < 1:
                raise ValueError(raw)
            threads = int(raw)
        except ValueError:
            _note(f"{THREADS_ENV}={raw!r} is not a whole number from 1; using {threads}")

    decoder = str(env.get(DECODER_ENV, "") or "").strip().lower() or DEFAULT_DECODER
    if decoder not in DECODERS:
        _note(f"{DECODER_ENV}={decoder!r} is not one of {', '.join(DECODERS)}; using {DEFAULT_DECODER}")
        decoder = DEFAULT_DECODER
    return Config(
        exe=paths[0],
        model=paths[1],
        threads=threads,
        decoder=decoder,
        fix_caption_voice=str(env.get(FIX_ENV, "") or "").strip().lower() in ("1", "true"),
    )


_OUR_MODEL = re.compile(r"Irodori-TTS-1\.3B-PDD-(\d+)step-v(\d+)-(\w+)")


def model_label(filename: str) -> tuple[str, str]:
    """``("v5-pdd4-q8_0", "q8_0")`` for the file we ship; any other file goes by
    its whole name, so that two files never share a label."""
    stem = Path(filename).stem
    known = _OUR_MODEL.fullmatch(stem)
    if known:
        steps, version, weights = known.groups()
        return f"v{version}-pdd{steps}-{weights.lower()}", weights.lower()
    name = re.sub(r"[^a-z0-9._-]+", "-", stem.lower())
    return name, name


def _note(message: str) -> None:
    sys.stderr.write(f"ywk_server: {message}\n")
    sys.stderr.flush()


def _os_reason(exc: OSError) -> str:
    """``[WinError 4551] ...`` -- the number and the system's sentence, no path.

    The launcher knows a program that スマート アプリ コントロール stopped by that
    number, so it has to survive into every message made out of the error.
    """
    if exc.strerror is None:
        return str(exc)
    winerror = getattr(exc, "winerror", None)
    return f"[WinError {winerror}] {exc.strerror}" if winerror else f"[Errno {exc.errno}] {exc.strerror}"


# ---------------------------------------------------------------------------
# Children die with this process
# ---------------------------------------------------------------------------


def _make_job() -> tuple[Any, Any] | None:
    """A Windows job that kills its members when the last handle to it closes.

    The launcher already puts this process in such a job, but a hand-started
    server has none, and the parent watch ends this process with ``os._exit``.
    The OS closes the handle on every way out, so no road leaves a child behind.
    """
    if os.name != "nt":
        return None
    import ctypes  # noqa: PLC0415
    from ctypes import wintypes  # noqa: PLC0415

    class Basic(ctypes.Structure):
        _fields_ = [
            ("PerProcessUserTimeLimit", ctypes.c_int64),
            ("PerJobUserTimeLimit", ctypes.c_int64),
            ("LimitFlags", wintypes.DWORD),
            ("MinimumWorkingSetSize", ctypes.c_size_t),
            ("MaximumWorkingSetSize", ctypes.c_size_t),
            ("ActiveProcessLimit", wintypes.DWORD),
            ("Affinity", ctypes.c_size_t),
            ("PriorityClass", wintypes.DWORD),
            ("SchedulingClass", wintypes.DWORD),
        ]

    class Extended(ctypes.Structure):
        _fields_ = [
            ("Basic", Basic),
            ("IoInfo", ctypes.c_uint64 * 6),
            ("ProcessMemoryLimit", ctypes.c_size_t),
            ("JobMemoryLimit", ctypes.c_size_t),
            ("PeakProcessMemoryUsed", ctypes.c_size_t),
            ("PeakJobMemoryUsed", ctypes.c_size_t),
        ]

    kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel32.CreateJobObjectW.restype = wintypes.HANDLE
    kernel32.CreateJobObjectW.argtypes = [ctypes.c_void_p, wintypes.LPCWSTR]
    kernel32.SetInformationJobObject.argtypes = [
        wintypes.HANDLE,
        ctypes.c_int,
        ctypes.c_void_p,
        wintypes.DWORD,
    ]
    kernel32.AssignProcessToJobObject.argtypes = [wintypes.HANDLE, wintypes.HANDLE]
    job = kernel32.CreateJobObjectW(None, None)
    if not job:
        return None
    info = Extended()
    info.Basic.LimitFlags = 0x2000  # JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
    if not kernel32.SetInformationJobObject(job, 9, ctypes.byref(info), ctypes.sizeof(info)):
        return None
    return kernel32, job  # the handle is never closed on purpose


_job: tuple[Any, Any] | None = None
_job_lock = threading.Lock()
_job_made = False


def _start_child(command: list[str], *, cwd: Path, **pipes: Any) -> subprocess.Popen[bytes]:
    """``Popen`` without a window, tied to the life of this process."""
    global _job, _job_made
    process = subprocess.Popen(  # noqa: S603 -- the command is ours
        command,
        cwd=str(cwd),
        creationflags=_CREATE_NO_WINDOW if os.name == "nt" else 0,
        **pipes,
    )
    try:
        with _job_lock:
            if not _job_made:
                _job_made = True
                _job = _make_job()
        if _job is not None:
            _job[0].AssignProcessToJobObject(_job[1], int(process._handle))  # type: ignore[attr-defined]
    except Exception:  # noqa: BLE001 -- the child also ends at the end of its stdin
        logger.debug("irodori-cpu: no job object", exc_info=True)
    return process


# ---------------------------------------------------------------------------
# The child and its client
# ---------------------------------------------------------------------------


class _Child:
    """One running worker: its pipes, two reader threads, and what it loaded."""

    def __init__(self, config: Config, cwd: Path, voices: dict[str, str]) -> None:
        self.voices = dict(voices)
        self.said: deque[str] = deque(maxlen=5)
        #: Lines of stdout; ``None`` marks its end.  A queue and not a read with
        #: a timeout, because a Windows pipe has no such read.
        self.lines: queue.Queue[bytes | None] = queue.Queue()
        self.process = _start_child(
            worker_command(config, voices),
            cwd=cwd,
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
        )
        for target in (self._read_answers, self._read_log):
            threading.Thread(target=target, name="ywk-irodori-cpu", daemon=True).start()

    def _read_answers(self) -> None:
        try:
            for raw in self.process.stdout:  # type: ignore[union-attr] -- whole lines, any length
                self.lines.put(raw)
        except (OSError, ValueError):
            pass
        finally:
            self.lines.put(None)

    def _read_log(self) -> None:
        # Always drained: a full pipe would stop the child in its next write.
        try:
            for raw in self.process.stderr:  # type: ignore[union-attr]
                line = raw.decode("utf-8", "replace").strip()
                if line:
                    self.said.append(line)
                    logger.info("irodori-cpu: %s", line)
        except (OSError, ValueError):
            pass

    @property
    def alive(self) -> bool:
        return self.process.poll() is None

    def send(self, message: dict[str, Any]) -> None:
        data = json.dumps(message, ensure_ascii=False).encode("utf-8") + b"\n"
        try:
            self.process.stdin.write(data)  # type: ignore[union-attr]
            self.process.stdin.flush()  # type: ignore[union-attr]
        except (OSError, ValueError) as exc:
            raise ChildGone(self._epitaph()) from exc

    def receive(self, deadline: float) -> dict[str, Any]:
        """The next message.  Raises :class:`ChildGone` at the end or the deadline."""
        while True:
            try:
                raw = self.lines.get(timeout=max(0.0, deadline - time.monotonic()))
            except queue.Empty:
                raise ChildGone("irodori-cpu gave no answer in time") from None
            if raw is None:
                raise ChildGone(self._epitaph())
            try:
                # "replace": an error message can quote a path in the ANSI code page.
                message = json.loads(raw.decode("utf-8", "replace"))
            except ValueError:
                message = None
            if isinstance(message, dict):
                return message
            logger.warning("irodori-cpu: a line that is not JSON (%d bytes) was skipped", len(raw))

    def _epitaph(self) -> str:
        try:
            code: Any = self.process.wait(timeout=2)
        except subprocess.TimeoutExpired:
            code = None
        last = f"; last words: {self.said[-1]}" if self.said else ""
        # Exit codes such as 3221225501 (illegal instruction) read best in hex.
        shown = f"0x{code & 0xFFFFFFFF:08X}" if isinstance(code, int) and not 0 <= code < 256 else code
        return f"irodori-cpu stopped (exit code {shown}){last}"

    def kill(self) -> None:
        try:
            self.process.kill()
            self.process.wait(timeout=5)
        except (OSError, subprocess.TimeoutExpired):
            pass
        try:
            self.process.stdin.close()  # type: ignore[union-attr]
        except (OSError, ValueError):
            pass


def worker_command(config: Config, voices: dict[str, str]) -> list[str]:
    command = [
        *config.command,
        "worker",
        str(config.model),
        "--threads",
        str(config.threads),
        "--codec-decoder",
        config.decoder,
    ]
    for name, filename in voices.items():
        command += ["--add-voice", f"{name}={filename}"]
    return command


@dataclass(frozen=True)
class Spoken:
    pcm: bytes
    seed: int
    #: Seconds the child spent, by its own account.
    worked_s: float = 0.0


class Client:
    """One child at a time, one request at a time.

    ``voices`` maps the child's ASCII voice names to file names **relative to**
    ``folder``, which is the child's working directory: a user name in Japanese
    never has to survive the child's command line that way.
    """

    def __init__(
        self,
        config: Config,
        folder: Callable[[], Path],
        *,
        ready_timeout: float = READY_TIMEOUT_S,
        request_timeout: float = REQUEST_TIMEOUT_S,
        on_bad_voice: Callable[[str], None] | None = None,
    ) -> None:
        self.config = config
        self._folder = folder
        self._ready_timeout = ready_timeout
        self._request_timeout = request_timeout
        self._on_bad_voice = on_bad_voice
        self._lock = threading.RLock()
        self._child: _Child | None = None
        #: What the next child gets.  Least recently used first.
        self._voices: dict[str, str] = {}
        self.starts = 0
        #: Until the program says that it does not know the message.
        self._takes_voices = True
        self._closed = False

    # -- life ---------------------------------------------------------------

    @property
    def pid(self) -> int | None:
        child = self._child
        return child.process.pid if child is not None and child.alive else None

    def start(self, voices: dict[str, str] | None = None) -> None:
        """Bring the child up with exactly these voices.  Raises ``RuntimeError``."""
        with self._lock:
            self._closed = False
            self._voices = dict(voices or {})
            self._restart()

    def reopen(self) -> None:
        """Undo :meth:`stop`; the child comes back with the next request."""
        self._closed = False

    def stop(self) -> None:
        """Kill the child and start no other.  Does not wait for the synthesis
        that may be running: it is what the kill interrupts."""
        self._closed = True
        child = self._child
        if child is not None:
            child.kill()

    def set_voices(self, voices: dict[str, str]) -> bool:
        """Make the running child know exactly these voices; True if it was replaced.

        Fixed caption voices stay on top of them: they belong to no speaker, so
        the caller does not list them, and dropping one would take a new child.
        """
        with self._lock:
            fixed = {n: f for n, f in self._voices.items() if f.startswith(FixedVoices.FOLDER + "/")}
            voices = {**fixed, **voices}
            child = self._child
            if child is not None and child.alive:
                missing = {n: f for n, f in voices.items() if child.voices.get(n) != f}
                # A voice that is gone takes a new child: it cannot forget one.
                if not set(child.voices) - set(voices) and all(
                    self._add_voice(child, name, filename) for name, filename in missing.items()
                ):
                    self._voices = dict(voices)
                    return False
            self._voices = dict(voices)
            self._restart()
            return True

    def _add_voice(self, child: _Child, name: str, filename: str) -> bool:
        """Give the running child one more voice; False = it takes a new child.

        Whatever goes wrong here goes wrong again in the new child, which has
        the handling for it (a damaged file, a program that does not start).
        """
        if not self._takes_voices:
            return False
        request_id = uuid.uuid4().hex
        try:
            child.send({"type": "add_voice", "id": request_id, "name": name, "path": filename})
            deadline = time.monotonic() + self._request_timeout
            while True:
                message = child.receive(deadline)
                if message.get("id") == request_id and message.get("type") in ("end", "error"):
                    break
        except ChildGone as exc:
            logger.warning("%s while taking a voice", exc)
            child.kill()
            return False
        if message["type"] == "end":
            child.voices[name] = filename
            return True
        error = message.get("error")
        error = error if isinstance(error, dict) else {}
        if error.get("code") == "unsupported":
            self._takes_voices = False
        else:
            logger.warning("irodori-cpu: voice file %s was not taken (%s)", filename, error.get("message"))
        return False

    def _restart(self) -> _Child:
        """Replace the child; a voice file that keeps it from starting is left out."""
        if self._child is not None:
            self._child.kill()
            self._child = None
        while True:
            if self._closed:
                raise RuntimeError("the server is shutting down")
            folder = self._folder()
            folder.mkdir(parents=True, exist_ok=True)
            self._voices = {
                name: filename
                for name, filename in self._voices.items()
                if (folder / filename).is_file()
            }
            while len(subprocess.list2cmdline(worker_command(self.config, self._voices))) > _COMMAND_LINE_ROOM:
                self._voices.pop(next(iter(self._voices)))
            self.starts += 1
            try:
                child = _Child(self.config, folder, self._voices)
            except OSError as exc:
                raise RuntimeError(f"irodori-cpu could not be started: {_os_reason(exc)}") from exc
            try:
                message = child.receive(time.monotonic() + self._ready_timeout)
            except ChildGone as exc:
                child.kill()
                raise RuntimeError(f"{exc} before it was ready") from exc
            if message.get("type") == "ready":
                self._child = child
                if self._closed:  # stop() came while it was loading and saw no child
                    child.kill()
                    raise RuntimeError("the server is shutting down")
                return child
            child.kill()
            error = message.get("error")
            reason = str(error.get("message")) if isinstance(error, dict) else str(message)[:200]
            if not self._leave_out_bad_voice(reason):
                raise RuntimeError(f"irodori-cpu could not load the model: {reason}")

    def _leave_out_bad_voice(self, reason: str) -> bool:
        """The child names the voice file it could not read; try without it."""
        bad = [name for name, filename in self._voices.items() if filename in reason]
        if not bad and self._voices:
            # Not named.  Start without any; each comes back when it is asked for.
            logger.warning("irodori-cpu: starting without the voice files (%s)", reason)
            self._voices = {}
            return True
        for name in bad:
            filename = self._voices.pop(name)
            logger.warning("irodori-cpu: voice file %s is left out (%s)", filename, reason)
            if self._on_bad_voice is not None:
                self._on_bad_voice(filename)
        return bool(bad)

    def _ready_child(self, voice: tuple[str, str] | None) -> _Child:
        if voice is not None:
            name, filename = voice
            self._voices.pop(name, None)
            self._voices[name] = filename  # most recently used last
        child = self._child
        if child is None or not child.alive:
            if child is not None:
                logger.warning("irodori-cpu: the child is gone; starting another")
            child = self._restart()
        elif (
            voice is not None
            and child.voices.get(voice[0]) != voice[1]
            and not self._add_voice(child, *voice)
        ):
            logger.info("irodori-cpu: starting again to add a voice")
            child = self._restart()
        if voice is not None and voice[0] not in child.voices:
            raise VoiceUnreadable("the voice file of this speaker could not be read")
        return child

    # -- speaking -----------------------------------------------------------

    def synthesize(
        self, text: str, *, voice: tuple[str, str] | None, options: dict[str, Any]
    ) -> Spoken:
        """One request.  A child that dies or hangs is replaced and asked once more.

        Raises :class:`ChildRefused`, or ``RuntimeError`` when both tries failed.
        """
        unknown = set(options) - OPTION_KEYS
        if unknown:  # a mistake in this file, not in a request
            raise RuntimeError(f"not an option of irodori-cpu: {', '.join(sorted(unknown))}")
        with self._lock:
            for attempt in (1, 2):
                child = self._ready_child(voice)
                try:
                    return self._exchange(child, text, voice, options)
                except ChildGone as exc:
                    child.kill()
                    if attempt == 2:
                        raise RuntimeError(f"{exc} (twice in a row)") from exc
                    logger.warning("%s; asking again", exc)
        raise AssertionError("unreachable")

    def _exchange(
        self, child: _Child, text: str, voice: tuple[str, str] | None, options: dict[str, Any]
    ) -> Spoken:
        request_id = uuid.uuid4().hex
        child.send(
            {
                "type": "synthesize",
                "id": request_id,
                "text": text,
                "voice": "none" if voice is None else voice[0],
                **options,
            }
        )
        deadline = time.monotonic() + self._request_timeout
        pcm = bytearray()
        expected = 0
        while True:
            message = child.receive(deadline)
            kind = message.get("type")
            answered = message.get("id")
            # An error without an id is about the line just sent (it could not
            # be parsed).  Any other id belongs to a request given up earlier.
            if answered != request_id and not (kind == "error" and answered is None):
                continue
            if kind == "chunk":
                if message.get("seq") != expected:
                    raise ChildGone("irodori-cpu skipped a piece of the audio")
                expected += 1
                pcm += base64.b64decode(message.get("pcm") or "")
            elif kind == "end":
                if int(message.get("samples") or 0) * 2 != len(pcm):
                    raise ChildGone("irodori-cpu sent less audio than it announced")
                if not pcm:
                    # Only text with words is sent here (``CpuRuntime._speak``),
                    # so this is a failure and must not pass for silence.
                    raise ChildGone("irodori-cpu sent no audio")
                worked = sum(
                    float(message.get(key) or 0.0)
                    for key in ("text_seconds", "sampling_seconds", "codec_seconds")
                )
                return Spoken(bytes(pcm), int(message.get("seed") or 0), worked)
            elif kind == "error":
                error = message.get("error")
                error = error if isinstance(error, dict) else {}
                raise ChildRefused(
                    str(error.get("code") or "internal"),
                    error.get("option"),
                    str(error.get("message") or "no reason given"),
                )


# ---------------------------------------------------------------------------
# Voices
# ---------------------------------------------------------------------------


@dataclass(frozen=True)
class VoiceHooks:
    """What :class:`VoiceStore` needs from ``ywk_server`` (which owns the files)."""

    #: ``voices/`` itself.
    root: Callable[[], Path]
    #: A ``VoiceSpec`` -> the recordings it was made from, or a reason for none.
    sources: Callable[[Any], tuple[list[str], str | None]]
    #: Speaker id -> an ASCII, collision-free file stem.
    stem: Callable[[str], str]
    #: sha256 of a file, or ``None`` when it cannot be read.
    digest: Callable[[Path], str | None]
    #: Every speaker, or ``None`` when ``voices.json`` cannot be read.
    all: Callable[[], list[Any] | None]
    #: Wait (bounded) until no real request is being spoken.
    wait_quiet: Callable[[], None] = lambda: None


class VoiceStore:
    """``voices/v5/<stem>-<fingerprint>.voice.gguf``: made once, found by content.

    The fingerprint covers the recordings, the recipe and the model file, so a
    replaced recording simply leads to another file name -- and to another voice
    name in the child, whose name is derived from it.
    """

    FOLDER = "v5"

    def __init__(self, config: Config, hooks: VoiceHooks) -> None:
        self.config = config
        self.hooks = hooks
        self._lock = threading.Lock()
        #: fingerprint -> (until when, why) its recording cannot be used.  Only
        #: verdicts about the recording itself, which the same bytes will get
        #: again; a full disk or a locked file must not stick to a speaker.
        self._unusable: dict[str, tuple[float, str]] = {}
        #: Files made here that the child then could not read.
        self._spoiled: dict[str, int] = {}

    def folder(self) -> Path:
        return self.hooks.root() / self.FOLDER

    @staticmethod
    def is_reference_free(voice: Any) -> bool:
        return voice is None or bool(getattr(voice, "no_ref", False))

    def _locate(self, voice: Any) -> tuple[str, str, str, list[Path]]:
        """``(voice name, file name, fingerprint, recordings)``.  ``ValueError`` if none."""
        paths, reason = self.hooks.sources(voice)
        if not paths:
            raise ValueError(
                "the reference of this speaker is not supported by the running model (v5): "
                + str(reason or "no recording")
            )
        recordings = [Path(item) for item in paths]
        hasher = hashlib.sha256(f"{VOICE_RECIPE}\n{self.config.model.name}\n".encode())
        for path in recordings:
            digest = self.hooks.digest(path)
            if digest is None:
                fault = RecordingBusy if path.is_file() else ValueError
                raise fault(f"the reference recording of this speaker cannot be read: {path.name}")
            hasher.update(digest.encode("ascii") + b"\n")
        fingerprint = hasher.hexdigest()[:12]
        stem = self.hooks.stem(str(getattr(voice, "voice_id", "")))
        # The id's own digest is the tail of the stem: short, ASCII, no "=".
        return f"v{stem.rsplit('-', 1)[-1]}-{fingerprint}", f"{stem}-{fingerprint}{VOICE_SUFFIX}", fingerprint, recordings

    def ready(self, voice: Any) -> tuple[str, str] | None:
        """The voice if its file is already there; never makes one."""
        try:
            name, filename, _, _ = self._locate(voice)
        except ValueError:
            return None
        return (name, filename) if (self.folder() / filename).is_file() else None

    def ensure(self, voice: Any, *, threads: int | None = None) -> tuple[str, str]:
        """The voice, its file made now if need be.

        ``ValueError`` when the recording is at fault (400, as v4 answers for a
        bad reference), ``RuntimeError`` when the program is (500).
        """
        name, filename, fingerprint, recordings = self._locate(voice)
        target = self.folder() / filename
        if target.is_file():  # outside the lock: another speaker's may be in the making
            return name, filename
        with self._lock:
            if target.is_file():
                return name, filename
            until, known = self._unusable.get(fingerprint, (0.0, ""))
            if time.monotonic() < until:
                raise ValueError(known)
            try:
                self._make(recordings, target, threads or self.config.threads)
            except ValueError as exc:
                self._unusable[fingerprint] = (float("inf"), str(exc))
                raise
            except OSError as exc:  # the folder, the disk, a scanner on the new file
                raise RuntimeError(f"the voice file could not be written: {_os_reason(exc)}") from exc
            self._drop_older(target, fingerprint)
        return name, filename

    def _make(self, recordings: list[Path], target: Path, threads: int) -> None:
        started = time.perf_counter()
        target.parent.mkdir(parents=True, exist_ok=True)
        work = target.parent / f"tmp-{uuid.uuid4().hex[:12]}"
        work.mkdir()
        try:
            room = VOICE_MAX_SECONDS
            names: list[str] = []
            for index, path in enumerate(recordings):
                if index and room < VOICE_LEAST_SECONDS:
                    break
                room -= _write_plain_wav(path, work / f"ref{index}.wav", room) + VOICE_MARGIN_S
                names.append(f"ref{index}.wav")
            made = "made" + VOICE_SUFFIX
            command = [*self.config.command, "voice", "--model", str(self.config.model)]
            command += ["--threads", str(threads), *names, made]
            try:
                process = _start_child(
                    command,
                    cwd=work,
                    stdin=subprocess.DEVNULL,
                    stdout=subprocess.DEVNULL,
                    stderr=subprocess.PIPE,
                )
            except OSError as exc:
                raise RuntimeError(f"irodori-cpu could not be started: {_os_reason(exc)}") from exc
            try:
                _, said = process.communicate(timeout=VOICE_TIMEOUT_S)
            except subprocess.TimeoutExpired:
                process.kill()
                process.communicate()
                raise RuntimeError("irodori-cpu took too long over a voice file") from None
            last = (said.decode("utf-8", "replace").strip().splitlines() or ["no reason given"])[-1]
            if process.returncode == 1 and any(words in last for words in _RECORDING_REFUSED):
                raise ValueError(f"the reference recording of this speaker cannot be used: {last}")
            if process.returncode != 0 or not (work / made).is_file():
                last = last.replace(str(self.config.model), self.config.model.name)
                raise RuntimeError(
                    f"irodori-cpu made no voice file (exit code {process.returncode}): {last}"
                )
            # Written under another name and moved: its writer is not atomic.
            _replace_patiently(work / made, target)
        finally:
            shutil.rmtree(work, ignore_errors=True)
        logger.info("voice file made: %s in %.2fs", target.name, time.perf_counter() - started)

    def make_from_pcm(self, pcm: bytes, target: Path) -> None:
        """A voice file out of 48 kHz mono samples; raises as :meth:`_make` does."""
        with self._lock:  # one making at a time, and ``clear_leftovers`` keeps away
            work = target.parent / f"tmp-{uuid.uuid4().hex[:12]}"
            work.mkdir(parents=True)
            try:
                (work / "take.wav").write_bytes(encode_wav(memoryview(pcm), SAMPLE_RATE, "wav"))
                self._make([work / "take.wav"], target, self.config.threads)
            finally:
                shutil.rmtree(work, ignore_errors=True)

    def _drop_older(self, target: Path, fingerprint: str) -> None:
        prefix = target.name[: -len(fingerprint + VOICE_SUFFIX)]
        for path in target.parent.glob("*" + VOICE_SUFFIX):
            if path != target and path.name[: -len(fingerprint + VOICE_SUFFIX)] == prefix:
                _unlink(path)

    def spoiled(self, filename: str) -> None:
        """The child could not read this file: remove it so that it is made again.

        Once.  A second failure means the making is at fault, and the speaker is
        reported for a while instead of being remade on every request.
        """
        self._spoiled[filename] = self._spoiled.get(filename, 0) + 1
        if self._spoiled[filename] > 1:
            fingerprint = filename[: -len(VOICE_SUFFIX)].rsplit("-", 1)[-1]
            self._unusable[fingerprint] = (
                time.monotonic() + SPOILED_REST_S,
                "the voice file of this speaker cannot be read by irodori-cpu",
            )
        _unlink(self.folder() / filename)

    def clear_leftovers(self) -> None:
        """Remove the work folders of a process that was ended in the middle:
        each holds a copy of somebody's recording."""
        if not self._lock.acquire(blocking=False):
            return  # one is in use; its maker removes it
        try:
            for folder in (self.folder(), self.folder() / FixedVoices.FOLDER):
                for path in folder.glob("tmp-*"):
                    shutil.rmtree(path, ignore_errors=True)
        finally:
            self._lock.release()

    def sweep(self, voices: list[Any]) -> None:
        """Remove the files of speakers that are gone: they are somebody's voice."""
        stems = {self.hooks.stem(str(getattr(voice, "voice_id", ""))) for voice in voices}
        folder = self.folder()
        if not folder.is_dir():
            return
        for path in folder.glob("*" + VOICE_SUFFIX):
            if path.name[: -len(VOICE_SUFFIX)].rsplit("-", 1)[0] not in stems:
                _unlink(path)
                logger.info("voice file of a removed speaker deleted: %s", path.name)

    def signature(self) -> tuple[Any, ...]:
        """Changes when speakers come or go.  Two ``stat`` calls and a listing."""
        root = self.hooks.root()
        out: list[Any] = []
        for path in (root / "voices.json", root, root / "refs"):
            try:
                stat = path.stat()
                out.append((stat.st_size, stat.st_mtime_ns))
            except OSError:
                out.append(None)
        return tuple(out)


# ---------------------------------------------------------------------------
# Fixed caption voices (docs/design/cpu-fast.md §10)
# ---------------------------------------------------------------------------


def measure_band(pcm: bytes, rate: int) -> dict[str, Any]:
    """How high the sound reaches.

    ``high_db`` and ``mid_db`` are the energy of 12-16 kHz and 8-12 kHz against
    everything above 50 Hz; ``top_khz`` is the highest 1 kHz band that holds more
    than a hundred thousandth of it.  Silence reaches nowhere.
    """
    import numpy as np  # noqa: PLC0415

    samples = np.frombuffer(pcm, dtype="<i2").astype(np.float64) / 32768
    if not samples.any():
        return {"top_khz": 0, "high_db": -200.0, "mid_db": -200.0}
    power = np.abs(np.fft.rfft(samples * np.hanning(len(samples)))) ** 2
    pitch = np.fft.rfftfreq(len(samples), 1 / rate)
    total = power[pitch >= 50].sum() + 1e-30

    def share(low: int, high: int) -> float:
        return float(power[(pitch >= low) & (pitch < high)].sum() / total)

    def decibels(low: int, high: int) -> float:
        return round(10 * math.log10(share(low, high) + 1e-20), 1)

    top = max((k + 1 for k in range(1, 24) if share(k * 1000, (k + 1) * 1000) > 1e-5), default=0)
    return {"top_khz": top, "high_db": decibels(12000, 16000), "mid_db": decibels(8000, 12000)}


def wide_enough(measured: Mapping[str, Any]) -> bool:
    """The one rule a candidate has to pass."""
    return measured["high_db"] >= FIX_LEAST_HIGH_DB


def candidate_seeds(seed: int) -> list[int]:
    return [(seed + k * FIX_SEED_STEP) & SEED_MASK for k in range(FIX_TRIES)]


@dataclass(frozen=True)
class FixedVoice:
    #: ``(voice name, file name)``, as :class:`Client` takes it.
    voice: tuple[str, str]
    #: What the child had to be told differently while the voice was made.
    messages: tuple[str, ...] = ()


class FixedVoices:
    """``voices/v5/fixed/cap-<key>.voice.gguf``: a described voice, made once.

    Without a recording the model draws a voice from the description and the
    seed anew for every text, and often one cut at 8 or 12 kHz.  So one good
    take is picked and used as if it were a recording from then on.  The search
    is a function of the key alone, so a lost file comes back as it was.

    A folder of its own, because :meth:`VoiceStore.sweep` removes every voice
    file in ``v5`` that belongs to no speaker.
    """

    FOLDER = "fixed"

    def __init__(self, store: VoiceStore) -> None:
        self.store = store
        #: One search at a time; whoever waited finds the result.
        self._lock = threading.Lock()
        #: Keys of which no candidate was good enough: for good.
        self._hopeless: set[str] = set()
        #: key -> (how often fixing failed, no new try before).
        self._failed: dict[str, tuple[int, float]] = {}

    def key(self, caption: str, seed: int) -> str:
        config = self.store.config
        # The decoder counts: it makes the sound that is judged and copied.
        parts = [FIX_RECIPE, config.model.name, config.decoder, caption, seed]
        return hashlib.sha256(json.dumps(parts).encode("ascii")).hexdigest()[:16]

    def ensure(
        self, caption: str, seed: int, speak: Callable[[str, int, list[str]], bytes]
    ) -> FixedVoice | None:
        """The voice for this description and seed, searched for now if need be.

        ``None`` = read as without this feature.  Never raises: a request that
        could be answered before must not fail over an improvement.
        """
        key = self.key(caption, seed)
        try:
            found = self._stored(key)
            if found is None:
                with self._lock:
                    found = self._stored(key)
                    if found is None:
                        if time.monotonic() < self._failed.get(key, (0, 0.0))[1]:
                            return None
                        found = self._search(key, caption, seed, speak)
        except Exception as exc:  # noqa: BLE001
            reason = _os_reason(exc) if isinstance(exc, OSError) else str(exc)
            logger.warning(
                "caption voice %s could not be fixed, reading without: %s", key, " ".join(reason.split())
            )
            self.note_failure(key)
            return None
        return found or None

    def note_failure(self, key: str, times: int = 1) -> None:
        """The next request tries again; after two failures only after a rest,
        or every comment would wait for a search that leads nowhere."""
        count = self._failed.get(key, (0, 0.0))[0] + times
        self._failed[key] = (count, time.monotonic() + SPOILED_REST_S if count > 1 else 0.0)

    def _paths(self, key: str) -> tuple[str, Path, Path]:
        filename = f"{self.FOLDER}/cap-{key}{VOICE_SUFFIX}"  # "/": it is matched against messages
        folder = self.store.folder()
        return filename, folder / filename, folder / self.FOLDER / f"cap-{key}.json"

    def _stored(self, key: str) -> FixedVoice | bool | None:
        """The voice, ``False`` for "it cannot be fixed", ``None`` for "not known"."""
        if key in self._hopeless:
            return False
        filename, target, sidecar = self._paths(key)
        try:
            notes = json.loads(sidecar.read_text(encoding="utf-8"))
        except (OSError, ValueError):
            notes = None
        notes = notes if isinstance(notes, dict) else {}
        if target.is_file():
            messages = notes.get("messages")
            messages = messages if isinstance(messages, list) else []
            return FixedVoice((f"cap{key}", filename), tuple(map(str, messages)))
        if notes.get("fixed") is False:
            self._hopeless.add(key)
            return False
        return None

    def _search(
        self, key: str, caption: str, seed: int, speak: Callable[[str, int, list[str]], bytes]
    ) -> FixedVoice | bool:
        started = time.perf_counter()
        filename, target, sidecar = self._paths(key)
        tried: list[dict[str, Any]] = []
        messages: list[str] = []
        chosen: int | None = None
        best = b""
        # All of them, then the widest -- not the first that passes.  Measured
        # 2026-12-30 on the eight voices the 本体 picks (12 sentences each, the
        # default decoder): with the first passing take 36 of 84 sentences kept
        # their highs, with the widest take 65 (19 without this feature).  A take
        # that barely passes hands on a voice that is cut again in other texts.
        for k, candidate in enumerate(candidate_seeds(seed)):
            messages = []  # the same for every candidate
            pcm = speak(caption, candidate, messages)
            tried.append({"k": k, "seed": candidate, **measure_band(pcm, SAMPLE_RATE)})
            if wide_enough(tried[-1]) and (chosen is None or tried[-1]["high_db"] > tried[chosen]["high_db"]):
                chosen, best = k, pcm
        if chosen is None:
            self._hopeless.add(key)
        else:
            self.store.make_from_pcm(best, target)
        notes = {
            "recipe": FIX_RECIPE,
            "fixed": chosen is not None,
            "caption": caption,
            "seed": seed,
            "chosen": chosen,
            "candidates": tried,
            "model": self.store.config.model.name,
            "decoder": self.store.config.decoder,
            "messages": messages,
        }
        try:
            sidecar.parent.mkdir(parents=True, exist_ok=True)
            work = sidecar.with_suffix(".json.tmp")
            work.write_text(json.dumps(notes, ensure_ascii=False, indent=1), encoding="utf-8")
            _replace_patiently(work, sidecar)
        except OSError as exc:  # the voice is there, or the verdict is remembered until the end
            logger.warning("caption voice %s: no note could be written: %s", key, _os_reason(exc))
        logger.info(
            "caption voice %s %s: tried=%d high_db=%s elapsed=%.2fs",
            key,
            "cannot be fixed" if chosen is None else "fixed",
            len(tried),
            "/".join(str(one["high_db"]) for one in tried),
            time.perf_counter() - started,
        )
        return False if chosen is None else FixedVoice((f"cap{key}", filename), tuple(messages))


def _unlink(path: Path) -> None:
    try:
        path.unlink()
    except OSError:
        pass


def _replace_patiently(source: Path, target: Path) -> None:
    """``os.replace``; Windows refuses it while a scanner holds the new file."""
    for attempt in range(6):
        try:
            os.replace(source, target)
            return
        except PermissionError:
            if attempt == 5:
                raise
            time.sleep(0.1 * (attempt + 1))


#: ``SF_ERR_SYSTEM``: the file could not be opened or read, whatever is in it.
_SNDFILE_SYSTEM_ERROR = 2


def _write_plain_wav(source: Path, target: Path, room: float) -> float:
    """Any recording as a plain WAVE of at most ``room`` seconds; returns its length.

    A WAVE goes through here as well: the program reads four sample formats and
    refuses the rest, and refuses anything over 120 s where v4 cuts.
    ``ValueError`` is about what the recording holds, ``RuntimeError`` about
    reading and writing files.
    """
    import soundfile as sf  # noqa: PLC0415

    def reason(exc: Exception) -> str:  # soundfile's errors quote the full path
        text = _os_reason(exc) if isinstance(exc, OSError) else str(exc)
        for path in (source, target):
            text = text.replace(repr(str(path)), path.name).replace(str(path), path.name)
        return text

    try:
        with sf.SoundFile(str(source)) as sound:
            rate = int(sound.samplerate)
            data = sound.read(frames=max(1, int(room * rate)), dtype="float32", always_2d=True)
        if len(data) == 0:
            raise ValueError("it holds no sound")
    except (RuntimeError, OSError, ValueError, TypeError) as exc:
        if isinstance(exc, OSError) or getattr(exc, "code", None) == _SNDFILE_SYSTEM_ERROR:
            raise RuntimeError(
                f"the reference recording could not be read just now: {source.name}: {reason(exc)}"
            ) from exc
        raise ValueError(
            f"the reference recording of this speaker cannot be used: {source.name}: {reason(exc)}"
        ) from exc
    try:
        sf.write(str(target), data, rate, format="WAV", subtype="PCM_24")
    except (RuntimeError, OSError, ValueError, TypeError) as exc:
        raise RuntimeError(f"the recording could not be copied: {reason(exc)}") from exc
    return len(data) / rate


# ---------------------------------------------------------------------------
# Captions (§4-2)
# ---------------------------------------------------------------------------


def route_captions(
    caption: str | None,
    voice_caption: str | None,
    instructions: str | None,
    *,
    has_reference: bool,
) -> dict[str, str]:
    """The child's caption options for what the request carried.

    The pair wins over ``caption`` as a whole (裁定 10).  With a recording the
    recording is the voice, and the child refuses a voice caption beside it.
    """
    pair = {"voice_caption": _text(voice_caption), "instructions": _text(instructions)}
    single = _text(caption)
    if not any(pair.values()) and single:
        slots = ("instructions",) if has_reference else SINGLE_CAPTION_WITHOUT_REFERENCE
        pair = {slot: single for slot in slots}
    if has_reference:
        pair.pop("voice_caption", None)
    return {key: value for key, value in pair.items() if value}


def _text(value: Any) -> str:
    return "" if value is None else str(value).strip()


_TOKENS = re.compile(r"is (\d+) tokens long .*?at most (\d+)")


def shorten_caption(caption: str, message: str) -> str:
    """The head of a caption that is over the token limit (v4 cuts there too)."""
    found = _TOKENS.search(message)
    share = int(found.group(2)) / int(found.group(1)) if found else 0.5
    # A tenth less than the proportion: tokens are not spread evenly, and the
    # child counts its own prefix as well.  There is only one more try.
    return ywk_emoji.clip_graphemes(caption, max(1, int(len(caption) * share * 0.9))).strip()


# ---------------------------------------------------------------------------
# Text (§4-5 steps 6 and 7)
# ---------------------------------------------------------------------------

_EMOJI = "|".join(sorted(map(re.escape, ywk_emoji.SUPPORTED_EMOJIS), key=len, reverse=True))
_HAS_EMOJI = re.compile(_EMOJI)
_LAUGHS = re.compile(r"[wｗ笑ー〜～]")
#: Places to cut inside a sentence, best first.  What follows the mark and
#: belongs to it stays with it; ``1,000`` is not cut.
_COMMA, _SPACE = (
    re.compile(rf"(?:{mark})[」』）)】\"'\s]*(?:(?:{_EMOJI})\s*)*")
    for mark in (r"[、､]|[，,](?![0-9０-９])|(?<![0-9０-９])[，,]", r"\s")
)


def has_words(text: str) -> bool:
    """Is there anything to pronounce, emoji not counted?"""
    return ywk_emoji.is_pronounceable(ywk_emoji_tags.strip_for_speech_check(text))


def _clauses(sentence: str) -> list[str]:
    """``sentence`` cut after its commas, every piece with words of its own.

    A laugh or a drawn vowel is not enough: in ``勝った！、ｗｗ`` it belongs to
    what came before, which ``emit_tags`` could no longer see.
    """

    def stands_alone(piece: str) -> bool:
        return has_words(_LAUGHS.sub("", piece))

    out: list[str] = []
    at = 0
    for end in [*(match.end() for match in _COMMA.finditer(sentence)), len(sentence)]:
        piece, at = sentence[at:end], end
        if out and not (stands_alone(piece) and stands_alone(out[-1])):
            out[-1] += piece
        else:
            out.append(piece)
    return out


def split_for_speech(
    text: str, *, min_chars: int, first_sentence_min_chars: int | None = None
) -> list[str]:
    """The upstream's ``_split_text_for_speech`` (app.py), with better borders.

    Same policy: a chunk ends at the first border at which it has ``min_chars``
    characters, spaces not counted, and ``first_sentence_min_chars`` holds for
    the first border only.  But the upstream cuts right after every mark, so of
    ``負けた！！😭`` the second ``！`` and the emoji open the *next* chunk and
    colour the wrong sentence.  Here the borders are those of ``emit_tags``.
    Commas count as borders, as they do upstream, except in a sentence with
    emoji: a feeling is put at the head of its sentence, so that stays whole.
    """
    chunks: list[str] = []
    current, size = "", 0
    enough = min_chars if first_sentence_min_chars is None else first_sentence_min_chars
    for sentence in ywk_emoji_tags.split_sentences(text):
        for piece in [sentence] if _HAS_EMOJI.search(sentence) else _clauses(sentence):
            current += piece
            size += sum(not ch.isspace() for ch in piece)
            if size >= enough:
                chunks.append(current)
                current, size = "", 0
            enough = min_chars
    chunks.append(current)
    return [chunk.strip() for chunk in chunks if chunk.strip()] or [text]


def split_in_two(text: str) -> tuple[str, str] | None:
    """Cut a text the child found too long, near its middle; ``None`` if it cannot be."""
    borders: list[int] = []
    # Commas and spaces: in sentences without emoji, and in all of them.
    commas, spaces, any_comma, any_space = [], [], [], []
    at = 0
    for sentence in ywk_emoji_tags.split_sentences(text):
        plain = _HAS_EMOJI.search(sentence) is None
        for pattern, own, every in ((_COMMA, commas, any_comma), (_SPACE, spaces, any_space)):
            ends = [at + match.end() for match in pattern.finditer(sentence)]
            every.extend(ends)
            own.extend(ends if plain else ())
        at += len(sentence)
        borders.append(at)
    middle = len(text) / 2
    for places in ((borders, commas, spaces), (any_comma, any_space)):
        for inner in (0.3, 0.0):  # first where neither side is a mere scrap
            for ends in places:
                usable = [end for end in ends if len(text) * inner < end < len(text) * (1 - inner)]
                for end in sorted(usable, key=lambda end: abs(end - middle)):
                    left, right = text[:end].strip(), text[end:].strip()
                    if left and right:
                        return left, right
    left = ywk_emoji.clip_graphemes(text, len(text) // 2)
    right = text[len(left) :]
    return (left, right) if left.strip() and right.strip() else None


# ---------------------------------------------------------------------------
# The stand-in for irodori_tts.inference_runtime
# ---------------------------------------------------------------------------


@dataclass
class SamplingRequest:
    """The upstream's request (inference_runtime.py), field for field, plus ours.

    A copy because the original's module imports torch;
    ``tests/contract/test_cpu_backend.py`` compares the two.
    """

    text: str
    caption: str | None = None
    ref_wav: str | None = None
    ref_wavs: list[str] | None = None
    ref_latent: str | None = None
    ref_latents: list[str] | None = None
    ref_embed: str | None = None
    no_ref: bool = False
    ref_normalize_db: float | None = -16.0
    ref_ensure_max: bool = True
    num_candidates: int = 1
    decode_mode: str = "sequential"
    seconds: float | None = None
    duration_scale: float = 1.0
    min_seconds: float = 0.5
    max_seconds: float = 30.0
    max_ref_seconds: float | None = None
    max_text_len: int | None = None
    max_caption_len: int | None = None
    num_steps: int = 40
    cfg_scale_text: float = 3.0
    cfg_scale_caption: float = 3.0
    cfg_scale_speaker: float = 5.0
    cfg_guidance_mode: str = "independent"
    cfg_scale: float | None = None
    cfg_min_t: float = 0.5
    cfg_max_t: float = 1.0
    truncation_factor: float | None = None
    rescale_k: float | None = None
    rescale_sigma: float | None = None
    context_kv_cache: bool = True
    speaker_kv_scale: float | None = None
    speaker_kv_min_t: float | None = None
    speaker_kv_max_layers: int | None = None
    speaker_uncond_mode: str = "mask"
    seed: int | None = None
    t_schedule_mode: str = "linear"
    sway_coeff: float = -1.0
    trim_tail: bool = True
    tail_window_size: int = 20
    tail_std_threshold: float = 0.05
    tail_mean_threshold: float = 0.1
    lora_adapter: str | None = None
    # -- ours (``dataclasses.replace`` carries them to every chunk) ----------
    voice: Any = None
    voice_caption: str | None = None
    instructions: str | None = None
    #: One seed for all the chunks of a request: without a recording the seed
    #: *is* the voice, so a new one per chunk would change the speaker midway.
    #: Shared by reference, drawn on first use.
    drawn: dict[str, int] = field(default_factory=dict)
    #: ``"voice"``: the :class:`FixedVoice` of this request or ``None``, once it
    #: is known.  Shared by the chunks as well, so that all have the same voice.
    fixed: dict[str, Any] = field(default_factory=dict)

    def effective_seed(self) -> int:
        if self.seed is not None:
            return int(self.seed) & SEED_MASK
        return self.drawn.setdefault("seed", random.SystemRandom().getrandbits(53))


@dataclass
class SamplingResult:
    audio: Any
    audios: list[Any]
    sample_rate: int
    stage_timings: list[tuple[str, float]]
    total_to_decode: float
    used_seed: int
    messages: list[str]


@dataclass(frozen=True)
class RuntimeKey:
    checkpoint: str
    model_device: str
    codec_repo: str = ""
    model_precision: str = PRECISION
    codec_device: str = "cpu"
    codec_precision: str = PRECISION
    codec_deterministic_encode: bool = True
    codec_deterministic_decode: bool = True
    compile_model: bool = False
    compile_dynamic: bool = False


class _CpuDevice:
    """Quacks like ``torch.device("cpu")`` as far as the wrapper looks."""

    type = "cpu"
    index = None

    def __str__(self) -> str:
        return "cpu"


class CpuRuntime:
    """What the upstream's ``RuntimeManager`` holds as the loaded runtime."""

    precision = PRECISION
    #: The model's own limits, for ``/params.checkpoint``.
    default_text_max_len = 1024
    default_caption_max_len = 256

    def __init__(self, client: Client, store: VoiceStore, fixed: FixedVoices | None = None) -> None:
        self.client = client
        self.store = store
        #: ``None`` = the feature is off.
        self.fixed = fixed
        self.model_device = self.codec_device = _CpuDevice()

    def synthesize(self, request: SamplingRequest, *, log_fn: Any = None) -> SamplingResult:
        import numpy as np  # noqa: PLC0415

        voice = None
        if not (request.no_ref or VoiceStore.is_reference_free(request.voice)):
            voice = self.store.ensure(request.voice)
        seed = request.effective_seed()
        options = request_options(request, seed, has_reference=voice is not None)
        messages: list[str] = []
        text = _clean(request.text)
        spoken = self._speak_fixed(request, text, seed, options, messages) if voice is None else None
        if spoken is None:
            try:
                spoken = self._speak(text, voice, options, messages)
            except VoiceUnreadable:
                # The damaged file is gone by now; make it again and ask once more.
                voice = self.store.ensure(request.voice)
                spoken = self._speak(text, voice, options, messages)
        pcm, worked = spoken
        if not pcm:  # no words at all; the route answers these before coming here
            pcm = bytes(SAMPLE_RATE // 10 * 2)
        for message in messages:
            if log_fn is not None:
                log_fn(message)
        audio = np.frombuffer(pcm, dtype="<i2").reshape(1, -1)
        return SamplingResult(
            audio=audio,
            audios=[audio],
            sample_rate=SAMPLE_RATE,
            stage_timings=[("total", worked)],
            total_to_decode=worked,
            used_seed=seed,
            messages=messages,
        )

    def _speak_fixed(
        self,
        request: SamplingRequest,
        text: str,
        seed: int,
        options: dict[str, Any],
        messages: list[str],
    ) -> tuple[bytes, float] | None:
        """In the fixed voice of this description and seed; ``None`` = not that way.

        Only for a request that names its seed: that is how a caller says that
        it wants *this* voice again.  ``instructions`` stay in the options.
        """
        if self.fixed is None or request.seed is None or not _speakable(text):
            return None
        caption = options.get("voice_caption", "")
        own = {key: value for key, value in options.items() if key != "voice_caption"}
        for _ in range(2):  # a damaged file is gone afterwards, and is made again once
            if "voice" not in request.fixed:
                request.fixed["voice"] = self.fixed.ensure(caption, seed, self._candidate)
            found = request.fixed["voice"]
            if found is None:
                return None
            said: list[str] = []
            try:
                spoken = self._speak(text, found.voice, own, said)
            except VoiceUnreadable:
                del request.fixed["voice"]
                continue
            messages += [*found.messages, *said]
            return spoken
        logger.warning("caption voice: the child cannot read the file made for it; reading without")
        self.fixed.note_failure(self.fixed.key(caption, seed), times=2)
        request.fixed["voice"] = None
        return None

    def _candidate(self, caption: str, seed: int, messages: list[str]) -> bytes:
        options: dict[str, Any] = {"seed": seed}
        if caption:
            options["voice_caption"] = caption
        return self._speak(FIX_TEXT, None, options, messages)[0]

    def _speak(
        self,
        text: str,
        voice: tuple[str, str] | None,
        options: dict[str, Any],
        messages: list[str],
    ) -> tuple[bytes, float]:
        """One piece of text, refusals absorbed as §4-4 lists them."""
        if _speakable(text):
            tagged = ywk_emoji_tags.emit_tags(text).text
        else:
            return b"", 0.0
        options = dict(options)
        shortened: set[str] = set()
        while True:
            try:
                spoken = self.client.synthesize(tagged, voice=voice, options=options)
                return spoken.pcm, spoken.worked_s
            except ChildRefused as refusal:
                option = refusal.option
                if refusal.code == "internal":
                    raise RuntimeError(f"irodori-cpu failed: {refusal.message}") from refusal
                if (
                    refusal.code == "out_of_range"
                    and option in ("voice_caption", "instructions")
                    and option not in shortened
                ):
                    shortened.add(option)
                    options[option] = shorten_caption(options[option], refusal.message)
                    messages.append(f"{option} was over the model's 256 tokens and was shortened")
                    continue
                # A longer text is never too short itself: the child has cut it
                # into sentences and means one of them, so it is cut here
                # instead, until only that sentence gets the fixed length.
                too_short = _too_short(refusal, options)
                if too_short and len(text) <= SHORT_TEXT:
                    options.pop("duration_scale", None)
                    options["seconds"] = MIN_SECONDS
                    continue
                halves = split_in_two(text) if too_short or _too_long(refusal) else None
                if halves is None:
                    raise ValueError(f"irodori-cpu: {refusal.message}") from refusal
                logger.info("text of %d characters cannot be said in one pass; split in two", len(text))
            parts = []
            for half in halves:
                own = dict(options)
                if "seconds" in own:  # the length asked for is that of the whole text
                    own["seconds"] = _clamp_seconds(own["seconds"] * len(half) / len(text))
                parts.append(self._speak(half, voice, own, messages))
            # Joined as they are: every piece brings 0.35-0.55 s of silence at
            # its two ends (measured), about the pause between two sentences.
            return b"".join(part[0] for part in parts), sum(part[1] for part in parts)


def _speakable(text: str) -> bool:
    return has_words(text) or bool(ywk_emoji_tags.TAG_ONLY_SPEAKS and ywk_emoji_tags.alone_tag(text))


def _clean(text: str) -> str:
    """Without lone surrogates, which JSON lets in and UTF-8 does not."""
    return str(text).encode("utf-8", "ignore").decode("utf-8")


def _clamp_seconds(value: float) -> float:
    return min(MAX_SECONDS, max(MIN_SECONDS, float(value)))


def request_options(
    request: SamplingRequest, seed: int, *, has_reference: bool
) -> dict[str, Any]:
    """The child's options for one request; every other field stays here (§4-3)."""
    options: dict[str, Any] = {"seed": seed}
    # ``speed`` is already inside both of these (upstream ``_build_sampling_request``
    # divides by it), and the child refuses the two together.
    if request.seconds is not None:
        options["seconds"] = _clamp_seconds(request.seconds)
    elif float(request.duration_scale) != 1.0:
        options["duration_scale"] = float(request.duration_scale)
    if request.trim_tail:
        options["tail_window_size"] = int(request.tail_window_size)
        # 0 is allowed by the contract and refused by the child.
        options["tail_std_threshold"] = max(1e-6, float(request.tail_std_threshold))
        options["tail_mean_threshold"] = max(1e-6, float(request.tail_mean_threshold))
    else:  # the child refuses tail values next to keep_tail
        options["keep_tail"] = True
    options.update(
        route_captions(
            request.caption, request.voice_caption, request.instructions, has_reference=has_reference
        )
    )
    return options


#: Characters.  The child cuts a text itself from 60 s of speech on (hundreds of
#: characters); what falls under 0.5 s at four times the speed is at most 2 s long.
SHORT_TEXT = 40

_RESULTING_LENGTH = re.compile(r"the speed, is ([\d.]+(?:e[+-]?\d+)?) s, outside")


def _too_short(refusal: ChildRefused, options: dict[str, Any]) -> bool:
    """A length squeezed under 0.5 s by the speed (``草`` at twice the speed)."""
    if refusal.code != "out_of_range" or refusal.option not in ("speed", "duration_scale"):
        return False
    found = _RESULTING_LENGTH.search(refusal.message)
    if found:
        return float(found.group(1)) < MIN_SECONDS
    return float(options.get("duration_scale", 1.0)) < 1.0


def _too_long(refusal: ChildRefused) -> bool:
    # ("invalid_argument", "voice") = "the text takes several requests, and in
    # the voice none each would draw a voice of its own": we pass one seed.
    return (refusal.code, refusal.option) in {
        ("out_of_range", "text"),
        ("out_of_range", "speed"),
        ("out_of_range", "duration_scale"),
        ("invalid_argument", "voice"),
    }


# ---------------------------------------------------------------------------
# Audio
# ---------------------------------------------------------------------------


def encode_wav(audio: Any, sample_rate: int, response_format: str) -> bytes:
    """``upstream.encode_audio`` for 16-bit samples: a header in front of them."""
    if response_format != "wav":  # the route lets nothing else through
        raise ValueError(f"Unsupported response_format={response_format!r}. Expected one of: wav.")
    buffer = io.BytesIO()
    with wave.open(buffer, "wb") as out:
        out.setnchannels(1)
        out.setsampwidth(2)
        out.setframerate(int(sample_rate))
        out.writeframes(audio.tobytes())
    return buffer.getvalue()


# ---------------------------------------------------------------------------
# Putting it in place
# ---------------------------------------------------------------------------


class _StandIn(types.ModuleType):
    """A module that is only there to be imported.

    Any use of it is a mistake that has to be seen, so it raises something that
    ``getattr(module, name, default)`` does **not** swallow.  Dunder names are
    the import system's and ``inspect``'s own questions; those get the usual no.
    """

    def __init__(self, name: str, *, path: list[str] | None = None) -> None:
        super().__init__(name, "stand-in (server/ywk_cpu_backend.py)")
        self.__spec__ = importlib.machinery.ModuleSpec(name, None, is_package=path is not None)
        if path is not None:
            self.__path__ = path
            self.__spec__.submodule_search_locations = path

    def __getattr__(self, name: str) -> Any:
        if name.startswith("__") and name.endswith("__"):
            raise AttributeError(name)
        raise StandInUsed(f"{self.__name__}.{name} was used, but cpu-fast runs without {self.__name__}")


#: What the route wants to know about the request it is answering: becomes
#: ``SamplingRequest.fixed``.  A context variable, because the upstream handler
#: in between takes and returns nothing of ours.
_request_notes: ContextVar[dict[str, Any] | None] = ContextVar("ywk_request_notes", default=None)


class Backend:
    """Everything of one server process; ``ywk_server`` holds the only one."""

    def __init__(self, config: Config) -> None:
        self.config = config
        self.client: Client | None = None
        self.store: VoiceStore | None = None
        self.fixed: FixedVoices | None = None
        self._stop = threading.Event()
        self._keeper: threading.Thread | None = None

    # -- before the upstream import ------------------------------------------

    def install_modules(self) -> None:
        """Fill ``sys.modules`` with what the upstream import would need torch for."""
        package = importlib.util.find_spec("irodori_tts")  # finds; does not run it
        if package is None or not package.submodule_search_locations:
            raise ConfigError("the irodori_tts package is not on the path")

        torch = _StandIn("torch")
        torch.cat = _join_audio  # app.py:675, the one thing the upstream really does with it
        sys.modules["torch"] = torch
        sys.modules["torchaudio"] = _StandIn("torchaudio")

        # The package without its ``__init__`` (which imports the v4 model): its
        # torch-free submodules, ``text_normalization`` above all, stay real.
        shell = _StandIn("irodori_tts", path=list(package.submodule_search_locations))
        runtime = _StandIn("irodori_tts.inference_runtime")
        runtime.SamplingRequest = SamplingRequest
        runtime.SamplingResult = SamplingResult
        runtime.RuntimeKey = RuntimeKey
        runtime.InferenceRuntime = types.SimpleNamespace(from_key=self._load)
        runtime.default_runtime_device = lambda: "cpu"
        runtime.download_hf_checkpoint = _no_download
        runtime.LAST_MODEL_LOAD = f"irodori-cpu worker ({PRECISION}, {self.config.decoder})"
        shell.inference_runtime = runtime
        sys.modules["irodori_tts"] = shell
        sys.modules["irodori_tts.inference_runtime"] = runtime

    def environment(self) -> dict[str, str]:
        """What the frozen upstream settings have to say in this process."""
        return {
            "IRODORI_MODEL_DEVICE": "cpu",
            "IRODORI_CODEC_DEVICE": "cpu",
            "IRODORI_MODEL_PRECISION": PRECISION,
            "IRODORI_CODEC_PRECISION": PRECISION,
            # The upstream manager then checks and logs this file, and never
            # looks for the v4 checkpoint on Hugging Face.
            "IRODORI_CHECKPOINT": str(self.config.model),
        }

    # -- after the upstream import -------------------------------------------

    def bind_upstream(self, upstream: Any) -> None:
        """Rebind three functions of the imported module (never its source)."""
        build = upstream._build_sampling_request

        def build_request(payload: Any, voice: Any) -> SamplingRequest:
            request = build(payload, voice)
            notes = _request_notes.get()
            return dataclasses.replace(
                request,
                fixed={} if notes is None else notes,
                voice=voice,
                voice_caption=_extra_of(payload, "voice_caption"),
                instructions=_extra_of(payload, "instructions"),
            )

        upstream._build_sampling_request = build_request
        # ``_speech_chunks`` calls it by name and keeps reading the options itself.
        upstream._split_text_for_speech = split_for_speech
        upstream.encode_audio = encode_wav

    def connect(self, hooks: VoiceHooks) -> None:
        """Hand over the voice files.  Before the first load."""
        self.store = VoiceStore(self.config, hooks)
        self.client = Client(self.config, self.store.folder, on_bad_voice=self.store.spoiled)
        self.fixed = FixedVoices(self.store) if self.config.fix_caption_voice else None

    def describe(self) -> dict[str, Any]:
        """What ``model`` says beyond the family: every start-up setting that
        changes the sound.  Not the threads: the samples are the same with any number."""
        label, weights = model_label(self.config.model.name)
        fixing = self.config.fix_caption_voice
        parts = [label, self.config.decoder, PRECISION, *([FIX_RECIPE] if fixing else [])]
        return {
            "sound_key": "/".join(parts),
            "render": {
                "decoder": self.config.decoder,
                "precision": PRECISION,
                "weights": weights,
                "caption_voice": "fixed" if fixing else "per_request",
            },
        }

    @staticmethod
    def note_request() -> dict[str, Any]:
        """From here on this request writes its :attr:`SamplingRequest.fixed` into
        the returned dict.  Called by the route, once per request."""
        notes: dict[str, Any] = {}
        _request_notes.set(notes)
        return notes

    # -- running -------------------------------------------------------------

    def _load(self, key: Any) -> CpuRuntime:
        """``InferenceRuntime.from_key``: the child is up when this returns.

        It starts with the voice files that exist; making the missing ones
        (a second each, on the first start) goes on behind an open door.
        """
        assert self.client is not None and self.store is not None, "connect() comes first"
        client, store = self.client, self.store
        store.clear_leftovers()
        client.start(self._existing(store.hooks.all() or []))
        self._start_keeper()
        return CpuRuntime(client, store, self.fixed)

    def _start_keeper(self) -> None:
        # A new event per thread: one that outlived shutdown() keeps its "stop".
        self._stop = threading.Event()
        self._keeper = threading.Thread(
            target=self._keep_voices, args=(self._stop,), name="ywk-v5-voices", daemon=True
        )
        self._keeper.start()

    def _existing(self, voices: list[Any]) -> dict[str, str]:
        assert self.store is not None
        found = (self.store.ready(v) for v in voices if not VoiceStore.is_reference_free(v))
        return dict(item for item in found if item is not None)

    def _keep_voices(self, stop: threading.Event) -> None:
        seen: Any = None
        again_at = float("inf")
        pause = VOICE_RETRY_S[0]
        while not stop.is_set():
            try:
                now = self.store.signature()  # type: ignore[union-attr]
            except Exception:  # noqa: BLE001
                now = seen
            if now != seen or time.monotonic() >= again_at:
                if now != seen:
                    pause = VOICE_RETRY_S[0]
                seen = now
                try:
                    complete = self.sync_voices()
                except Exception:  # noqa: BLE001 -- requests make their own voice; this is a head start
                    logger.warning("voice files: the round failed", exc_info=True)
                    complete = False
                again_at = float("inf") if complete else time.monotonic() + pause
                pause = min(pause * 2, VOICE_RETRY_S[1])
            stop.wait(VOICE_POLL_S)

    def sync_voices(self) -> bool:
        """Make missing voice files, drop orphans, and tell the child once.

        False when it is worth doing again: something failed that is not the
        fault of a recording.  One speaker's failure does not stop the others.
        """
        assert self.client is not None and self.store is not None
        voices = self.store.hooks.all()
        if voices is None:  # voices.json cannot be read: say nothing about who is gone
            return False
        complete = True
        self.store.sweep(voices)
        for voice in voices:
            if self._stop.is_set():
                return False
            if VoiceStore.is_reference_free(voice) or self.store.ready(voice) is not None:
                continue
            self.store.hooks.wait_quiet()
            try:
                # Half the threads: somebody may be playing a game meanwhile.
                self.store.ensure(voice, threads=max(1, self.config.threads // 2))
            except Exception as exc:  # noqa: BLE001
                complete = complete and isinstance(exc, ValueError) and not isinstance(exc, RecordingBusy)
                logger.warning("voice %s cannot be used: %s", getattr(voice, "voice_id", "?"), exc)
        self.store.hooks.wait_quiet()
        if not self._stop.is_set():
            self.client.set_voices(self._existing(voices))
        return complete

    def resume(self) -> None:
        """A second server run in the same process (the tests do that)."""
        if self.client is not None and self._stop.is_set():
            self.client.reopen()
            if self._keeper is not None:
                self._start_keeper()

    def shutdown(self) -> None:
        self._stop.set()
        if self.client is not None:
            self.client.stop()


def _extra_of(payload: Any, key: str) -> str | None:
    """A field the upstream models do not know: ``irodori.X`` over top-level ``X``."""
    for holder in (payload.irodori, payload):
        value = (holder.model_extra or {}).get(key)
        if value is not None:
            return str(value)
    return None


def _join_audio(pieces: list[Any], dim: int = -1) -> Any:
    """``torch.cat`` for the arrays :class:`CpuRuntime` returns."""
    import numpy as np  # noqa: PLC0415

    return np.concatenate(pieces, axis=dim)


def _no_download(repo_id: str) -> str:
    raise RuntimeError("cpu-fast loads the file YWK_CPU_FAST_MODEL names and downloads nothing")


def install(env: Mapping[str, str]) -> Backend:
    """Check the environment and prepare the import.  Raises :class:`ConfigError`."""
    backend = Backend(read_config(env))
    backend.install_modules()
    return backend

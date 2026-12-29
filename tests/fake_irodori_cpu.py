"""A stand-in for irodori-cpu that speaks its worker protocol (JSON Lines).

Run as ``python fake_irodori_cpu.py worker MODEL [--add-voice N=F]...`` or
``... voice --model MODEL REF.wav OUT.voice.gguf``.  It refuses what the real
program refuses (messages copied from v0.2.1), so that a test sees the same
traps.  Words in the text switch on the failures:

``CRASH1``  exit in the middle of the audio, the first time only
``CRASH``   the same, every time
``HANG``    never answer
``LATE``    ``internal`` error after a piece of audio
``GAP``     a missing ``seq``
``ZERO1``   ``end`` with zero samples and no audio, the first time only
``ZERO``    the same, every time

``FAKE_LOG`` names a file that gets every command line and every request.
``FAKE_ADD_VOICE=1`` makes it our own build, which takes ``add_voice``
(patches/irodori-cpu/0002); without it, it is the original, which does not.
``FAKE_VOICE_SAYS`` makes ``voice`` end with exit code 1 and that message.
``FAKE_WIDE`` = seeds, with commas: without a voice, these seeds sound up to
24 kHz (noise) and all others stop at 1 kHz (a tone).  ``FAKE_FAIR`` = seeds that
reach as high but far more quietly (the tone with a little noise on it): wide
enough to pass, not as wide as ``FAKE_WIDE``.
"""

from __future__ import annotations

import base64
import json
import math
import os
import random
import re
import sys
import time
from pathlib import Path

RATE = 48000
OPTIONS = {
    "voice", "seed", "speed", "seconds", "duration_scale", "instructions", "voice_caption",
    "keep_tail", "tail_window_size", "tail_std_threshold", "tail_mean_threshold", "codec_decoder",
}  # fmt: skip


def log(entry: dict) -> None:
    path = os.environ.get("FAKE_LOG")
    if path:
        with open(path, "a", encoding="utf-8") as out:
            out.write(json.dumps(entry, ensure_ascii=False) + "\n")


def say(message: dict) -> None:
    sys.stdout.buffer.write(json.dumps(message, ensure_ascii=False).encode("utf-8") + b"\n")
    sys.stdout.buffer.flush()


class Refused(Exception):
    def __init__(self, code: str, option: str | None, message: str) -> None:
        super().__init__(message)
        self.code, self.option = code, option


def seconds_of(request: dict) -> float:
    """0.1 s for each character outside tags; the real rules about lengths."""
    text, plain, depth = request["text"], 0, 0
    for ch in text:
        depth += ch in "[<"
        plain += depth == 0
        depth -= ch in "]>"
    natural = plain * 0.1
    if "seconds" in request:
        if not 0.5 <= request["seconds"] <= 60:
            raise Refused("out_of_range", "seconds", "the length is outside")
        if request.get("duration_scale", 1) != 1:
            raise Refused("invalid_argument", "seconds", "not both")
        return request["seconds"]
    scale = request.get("duration_scale", 1)
    if natural > 60 and natural * scale > 60:
        if request["voice"] == "none":
            raise Refused("invalid_argument", "voice", "the text takes several requests")
        raise Refused("out_of_range", "text", "is too long for one request")
    length = natural * scale
    if scale == 1:
        return max(0.5, length)
    if not 0.5 <= length <= 60:
        raise Refused(
            "out_of_range",
            "duration_scale",
            f"the predicted length of {natural:g} s, times the duration scale and over the speed, "
            f"is {length:g} s, outside the 0.5 to 60 s that Irodori-TTS speaks",
        )
    return length


def lengths(request: dict):
    """The length of each request the text takes: one, or one per sentence
    (speaking.cpp ``speak_text``), a refusal coming when its sentence does."""
    try:
        yield seconds_of(request)
        return
    except Refused as exc:
        cut = re.findall(r"[^。｡！？．]+[。｡！？．]*", request["text"])
        if (exc.code, exc.option) != ("out_of_range", "text") or len(cut) < 2:
            raise
    for sentence in cut:
        yield seconds_of({**request, "text": sentence})


def piece(request: dict, level: int, size: int) -> bytes:
    wide = os.environ.get("FAKE_WIDE")
    if wide is None or request["voice"] != "none":
        return level.to_bytes(2, "little") * size
    if str(request.get("seed")) in wide.split(","):
        return random.Random(size).randbytes(size * 2)
    hiss = random.Random(size) if str(request.get("seed")) in os.environ.get("FAKE_FAIR", "").split(",") else None
    return b"".join(
        (round(9000 * math.sin(2 * math.pi * i / 48)) + (hiss.randint(-2000, 2000) if hiss else 0)).to_bytes(
            2, "little", signed=True
        )
        for i in range(size)
    )


def answer(request: dict, voices: dict[str, str]) -> None:
    for key in request:
        if key not in OPTIONS | {"type", "id", "text"}:
            raise Refused("unsupported", key, f"no option {key}")
    if request["voice"] != "none" and request["voice"] not in voices:
        raise Refused("invalid_argument", "voice", f"no voice named {request['voice']} was added")
    if request.get("voice_caption") and request["voice"] != "none":
        raise Refused("invalid_argument", "voice_caption", "a voice caption describes the voice")
    for key in ("voice_caption", "instructions"):
        size = len(request.get(key, "")) + 4
        if size > 256:
            raise Refused(
                "out_of_range", key, f"the caption is {size} tokens long and Irodori-TTS takes at most 256"
            )
    if request.get("keep_tail") and any(key.startswith("tail_") for key in request):
        raise Refused("invalid_argument", "tail_window_size", "keep_tail leaves the tail uncut")
    if not 0 <= request.get("seed", 0) < 2**53:
        raise Refused("out_of_range", "seed", "the seed is outside")
    for key in ("tail_std_threshold", "tail_mean_threshold"):
        if request.get(key, 1) <= 0:
            raise Refused("out_of_range", key, "above 0")

    text = request["text"]
    sent = seq = 0
    # A sample value that tells the requests apart when they are joined.
    level = 1000 + sum(text.encode("utf-8")) % 1000
    marker = Path("zero-once")
    zero = "ZERO" in text and not ("ZERO1" in text and marker.exists())
    if zero:
        marker.touch()
    for size in (
        min(RATE, total - at)
        for total in (int(length * RATE) for length in ([] if zero else lengths(request)))
        for at in range(0, total, RATE)
    ):
        pcm = piece(request, level, size)
        say({"type": "chunk", "id": request["id"], "seq": seq, "pcm": base64.b64encode(pcm).decode()})
        sent += size
        seq += 2 if "GAP" in text else 1
        marker = Path("crashed-once")
        if "CRASH" in text and not ("CRASH1" in text and marker.exists()):
            marker.touch()
            os._exit(7)
        if "LATE" in text:
            raise Refused("internal", None, "something broke inside")
    say(
        {
            "type": "end", "id": request["id"], "seed": request.get("seed", 12345), "samples": sent,
            "stop": "complete", "text_seconds": 0.01, "sampling_seconds": 0.02, "codec_seconds": 0.03,
        }  # fmt: skip
    )


def worker(argv: list[str]) -> int:
    model, voices, rest = argv[0], {}, argv[1:]
    for flag, value in zip(rest[::2], rest[1::2]):
        if flag == "--add-voice":
            name, path = value.split("=", 1)
            voices[name] = path
    log({"worker": rest, "cwd": os.getcwd()})
    print("kernels: fake", file=sys.stderr, flush=True)

    def fatal(message: str) -> int:
        say({"type": "fatal", "error": {"code": "model_file", "option": None, "message": message}})
        return 1

    if Path(model).read_bytes()[:4] != b"GGUF":
        return fatal(f"{model} is not a GGUF file")
    for path in voices.values():
        if not Path(path).is_file():
            return fatal(f"cannot open {path}")
        if Path(path).read_bytes()[:4] != b"GGUF":
            return fatal(f"{path} is not a GGUF file")
    say({"type": "ready", "protocol": 4, "model": {"name": "fake", "voices": ["none", *voices]}})
    for raw in sys.stdin.buffer:
        request = json.loads(raw)
        log(request)
        if request["type"] == "add_voice" and os.environ.get("FAKE_ADD_VOICE"):
            path = Path(request["path"])
            if path.is_file() and path.read_bytes()[:4] == b"GGUF":
                voices[request["name"]] = request["path"]
                say({"type": "end", "id": request["id"]})
            else:
                error = {"code": "invalid_argument", "option": "path", "message": f"cannot open {path}"}
                say({"type": "error", "id": request["id"], "error": error})
            continue
        if request["type"] != "synthesize":
            error = {"code": "unsupported", "option": "type", "message": "this worker answers chunk, synthesize"}
            say({"type": "error", "id": request["id"], "error": error})
            continue
        if "HANG" in request["text"]:
            time.sleep(60)
        try:
            answer(request, voices)
        except Refused as exc:
            error = {"code": exc.code, "option": exc.option, "message": str(exc)}
            say({"type": "error", "id": request["id"], "error": error})
    return 0


def voice(argv: list[str]) -> int:
    files = []
    while argv:
        if argv[0].startswith("--"):
            argv = argv[2:]
        else:
            files.append(argv.pop(0))
    *recordings, out = files
    log({"voice": recordings, "out": out})
    if os.environ.get("FAKE_VOICE_SAYS"):
        print("error: " + os.environ["FAKE_VOICE_SAYS"], file=sys.stderr)
        return 1
    for path in recordings:
        if Path(path).read_bytes()[:4] != b"RIFF":
            print(f"error: {path} is not a WAVE file", file=sys.stderr)
            return 1
    Path(out).write_bytes(b"GGUF" + b"".join(Path(p).read_bytes()[:64] for p in recordings))
    return 0


if __name__ == "__main__":
    sys.exit({"worker": worker, "voice": voice}[sys.argv[1]](sys.argv[2:]))

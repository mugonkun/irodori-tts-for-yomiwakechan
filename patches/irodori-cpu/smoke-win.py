"""Runs the built Windows irodori-cpu.exe through what the app needs of it.

    python -I smoke-win.py --exe irodori-cpu.exe --kernels-check kernels-check.exe --work DIR
                           [--poisoned-avx512 EXE --poisoned-isa EXE] [--model PDD4.gguf --wav REF.wav] [--json OUT.json]

Without --model only the checks that need none run. The poisoned programs come from isa-audit-win.py --poison: with the
AVX-512 code (or all code above the baseline) overwritten with INT3, a run with IRODORI_KERNELS=avx2, avx-vnni or plain
that still speaks has reached none of it. A run that has to reach it must die, which shows the poison works.

A set this CPU lacks is skipped, and the output says so. --work is emptied of what this script wrote there before.
"""
import argparse
import base64
import ctypes
import json
import math
import os
import queue
import shutil
import struct
import subprocess
import sys
import threading
import time

sys.stdout.reconfigure(encoding="utf-8", errors="replace")

SENTENCES = ["こんにちは。", "明日の東京は晴れで、最高気温は十五度の見込みです。", "GGでした！次は3対3でやりましょう。"]
# The first letter is only in Microsoft's extension of Shift_JIS; the last two are not in CP932 at all.
UNICODE_DIR = "髙橋 テスト é 한"
BREAKPOINT = 0x80000003
NO_WINDOW = 0x08000000


class Failure(Exception):
    pass


def environment(**more):
    env = {k: v for k, v in os.environ.items() if k.upper() not in ("SPEECH_MODEL_DIR", "IRODORI_KERNELS", "IRODORI_PRECISION", "HOME")}
    env.update(more)
    return env


def run(args, timeout=300, **env):
    r = subprocess.run(args, stdin=subprocess.DEVNULL, capture_output=True, timeout=timeout, env=environment(**env), creationflags=NO_WINDOW)
    return r.returncode & 0xFFFFFFFF, r.stdout.decode("utf-8", "replace"), r.stderr.decode("utf-8", "replace")


class Worker:
    """A client of the worker's JSON Lines: one request at a time, every read with a limit."""

    def __init__(self, exe, model, *args, **env):
        self.started = time.perf_counter()
        self.p = subprocess.Popen([exe, "worker", model, "--threads", "4", "--codec-decoder", "w768-48k", *args], stdin=subprocess.PIPE,
                                  stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=environment(**env), creationflags=NO_WINDOW)
        self.lines, self.log, self.count = queue.Queue(), [], 0
        threading.Thread(target=self._pump, args=(self.p.stdout, self.lines.put), daemon=True).start()
        self.errors = threading.Thread(target=self._pump, args=(self.p.stderr, self.log.append), daemon=True)
        self.errors.start()
        self.ready = self.read()
        self.load_seconds = time.perf_counter() - self.started
        if self.ready.get("type") != "ready":
            raise Failure(f"no ready line but {self.ready}")

    @staticmethod
    def _pump(stream, take):
        for line in stream:
            take(line)
        take(None)

    def read(self, timeout=180):
        try:
            line = self.lines.get(timeout=timeout)
        except queue.Empty:
            raise Failure(f"the worker said nothing for {timeout} s") from None
        if line is None:
            raise Failure(f"the worker ended with {self.p.wait(30) & 0xFFFFFFFF:#x}")
        return json.loads(line.decode("utf-8"))

    def ask(self, **message):
        """Sends a message and gives its end or error, with the audio before it and the seconds it took."""
        self.count += 1
        message["id"] = f"r{self.count}"
        t = time.perf_counter()
        try:
            self.p.stdin.write((json.dumps(message, ensure_ascii=False) + "\n").encode("utf-8"))
            self.p.stdin.flush()
        except OSError:
            pass  # it has ended, which read() tells
        pcm, seq = bytearray(), 0
        while True:
            m = self.read()
            if m.get("id") != message["id"]:
                raise Failure(f"an answer to another request: {str(m)[:200]}")
            if m["type"] != "chunk":
                return m, bytes(pcm), time.perf_counter() - t
            if m["seq"] != seq:
                raise Failure(f"chunk {m['seq']} where {seq} comes next")
            seq += 1
            pcm += base64.b64decode(m["pcm"], validate=True)

    def speak(self, text, voice="none", **options):
        m, pcm, seconds = self.ask(type="synthesize", text=text, voice=voice, seed=7, **options)
        if m["type"] != "end":
            raise Failure(f"{text}: {m}")
        n = len(pcm) // 2
        if m["samples"] != n or n < 48000 // 4:
            raise Failure(f"{text}: {n} samples came, {m['samples']} were told")
        rms = math.sqrt(sum(s * s for s in struct.unpack(f"<{n}h", pcm)) / n)
        if not 100 < rms < 20000:
            raise Failure(f"{text}: the sound's RMS is {rms:.0f}, which is no speech")
        return pcm, n / 48000, seconds

    def close(self):
        try:
            self.p.stdin.close()
            return self.p.wait(30)
        except (OSError, subprocess.TimeoutExpired):
            self.p.kill()
            return None
        finally:
            self.errors.join(5)

    def __enter__(self):
        return self

    def __exit__(self, *_):
        if self.p.poll() is None:
            self.p.kill()
            self.p.wait()


def expect(condition, what):
    if not condition:
        raise Failure(what)


def cpu_lacks(text):
    return "the CPU lacks" in text


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--exe", required=True)
    p.add_argument("--kernels-check", required=True)
    p.add_argument("--work", required=True)
    p.add_argument("--version", help="what --version has to print")
    p.add_argument("--poisoned-avx512")
    p.add_argument("--poisoned-isa")
    p.add_argument("--model")
    p.add_argument("--wav")
    p.add_argument("--json")
    a = p.parse_args()
    if a.model and not a.wav:
        p.error("--model needs --wav")
    for name in ("exe", "kernels_check", "work", "poisoned_avx512", "poisoned_isa", "model", "wav"):
        if getattr(a, name):
            setattr(a, name, os.path.abspath(getattr(a, name)))
    results = []

    def check(name, f):
        t = time.perf_counter()
        try:
            note, state = f() or "", "ok"
        except Exception as e:  # one failed check must not hide the others
            note, state = f"{type(e).__name__}: {e}", "FAILED"
        if note.startswith("SKIPPED"):
            state, note = "SKIPPED", note[8:].strip()
        results.append({"check": name, "result": state, "note": note, "seconds": round(time.perf_counter() - t, 2)})
        print(f"{state:8}{name}{': ' + note if note else ''}", flush=True)

    def version():
        code, out, _ = run([a.exe, "--version"])
        expect(code == 0 and out.startswith("irodori-cpu ") and (not a.version or out.strip() == a.version), f"{code}: {out!r}")
        return out.strip()

    def refusals():
        for command in ("serve", "pull", "update"):
            code, out, err = run([a.exe, command, "irodori-tts-v5-pdd4"])
            expect(code == 2 and not out and "has no " + command in err, f"{command}: {code} {out!r} {err!r}")
        code, _, err = run([a.exe, "options", "irodori-tts-v5-pdd2"], SPEECH_MODEL_DIR=os.path.join(a.work, "no-models"))
        expect(code == 1 and "fetches no models" in err, f"a model's name: {code} {err!r}")
        expect(not os.path.exists(os.path.join(a.work, "no-models")), "a model's name made a folder")

    def acp():
        # What the comparison below is worth: with a UTF-8 system code page the manifest is not put to the test.
        return f"the system's code page is {ctypes.windll.kernel32.GetACP()}"

    def kernels():
        code, out, err = run([a.kernels_check], timeout=900)
        expect(code == 0 and "FAILED" not in out and " ok" in out, f"{code:#x}: {(out + err)[-800:]}")
        return "every set this CPU has gives plain's values"

    shutil.rmtree(a.work, ignore_errors=True)
    os.makedirs(a.work)
    check("version", version)
    check("serve, pull and update are refused", refusals)
    check("code page", acp)
    check("kernels-check", kernels)

    if a.model:
        voice_a = os.path.join(a.work, "a.voice.gguf")
        kept = {}

        def options():
            code, out, err = run([a.exe, "options", a.model, "--json"])
            expect(code == 0, f"{code:#x} {err}")
            names = {o["name"] for o in json.loads(out)["options"]}
            expect({"voice", "seed", "speed", "seconds", "instructions", "voice_caption", "codec_decoder"} <= names, str(names))
            return f"{json.loads(out)['model']}, {len(names)} options"

        def make_voice():
            t = time.perf_counter()
            code, _, err = run([a.exe, "voice", "--model", a.model, "--threads", "4", a.wav, voice_a])
            expect(code == 0 and os.path.getsize(voice_a) > 1000, f"{code:#x} {err}")
            return f"{os.path.getsize(voice_a)} bytes in {time.perf_counter() - t:.2f} s"

        def worker():
            with Worker(a.exe, a.model) as w:
                audio = took = 0
                for text in SENTENCES:
                    pcm, seconds, t = w.speak(text)
                    kept.setdefault("none", pcm)
                    audio, took = audio + seconds, took + t
                expect(w.close() == 0, "no clean end")
                return f"ready in {w.load_seconds:.2f} s, {audio:.1f} s of speech in {took:.2f} s; {w.log[0].decode('utf-8', 'replace').strip()}"

        def voices():
            with Worker(a.exe, a.model, "--add-voice", "v1=" + voice_a) as w:
                first = w.speak(SENTENCES[0], "v1")[0]
                expect(first != kept.get("none"), "the voice changes nothing")
                bad, _, _ = w.ask(type="synthesize", text="あ", voice="v2")
                expect(bad["type"] == "error" and bad["error"]["code"] == "invalid_argument", str(bad))
                end, _, took = w.ask(type="add_voice", name="v2", path=voice_a)
                expect(end["type"] == "end", str(end))
                expect(w.speak(SENTENCES[0], "v2")[0] == first, "add_voice gives another sound than --add-voice")
                info, _, _ = w.ask(type="info")
                expect(info["model"]["voices"] == ["none", "v1", "v2"], str(info["model"]["voices"]))
                for wrong, option in (({"name": "v3", "path": voice_a + ".missing"}, "path"), ({"name": "v3", "path": a.wav}, "path"),
                                      ({"name": "none", "path": voice_a}, "name"), ({"name": "v3"}, "path")):
                    e, _, _ = w.ask(type="add_voice", **wrong)
                    expect(e["type"] == "error" and e["error"]["code"] == "invalid_argument" and e["error"]["option"] == option, str(e))
                expect(w.speak(SENTENCES[0], "v1")[0] == first, "the worker is changed by the refused voices")
                expect(w.close() == 0, "no clean end")
                return f"add_voice took {took:.2f} s"

        def unicode_paths():
            folder = os.path.join(a.work, UNICODE_DIR)
            os.makedirs(folder)
            exe, model, wav, out = (os.path.join(folder, n) for n in ("irodori-cpu.exe", "モデル.gguf", "声 é.wav", "声 é.voice.gguf"))
            shutil.copyfile(a.exe, exe)
            shutil.copyfile(a.wav, wav)
            try:
                os.link(a.model, model)
                how = "hard link"
            except OSError:
                shutil.copyfile(a.model, model)
                how = "copy"
            try:
                code, _, err = run([exe, "voice", "--model", model, "--threads", "4", wav, out])
                expect(code == 0 and "声 é.voice.gguf" in err, f"voice: {code:#x} {err!r}")
                with open(out, "rb") as f, open(voice_a, "rb") as g:
                    expect(f.read() == g.read(), "another voice file than from the plain path")
                with Worker(exe, model, "--add-voice", "v1=" + out) as w:
                    first = w.speak(SENTENCES[0], "v1")[0]
                    expect(w.ask(type="add_voice", name="v2", path=out)[0]["type"] == "end", "add_voice")
                    expect(w.speak(SENTENCES[0], "v2")[0] == first, "another sound")
                    missing = os.path.join(folder, "無い é.gguf")
                    e, _, _ = w.ask(type="add_voice", name="v3", path=missing)
                    expect(missing in e["error"]["message"], f"the path is garbled in {e}")
                spoken = os.path.join(folder, "話す é.wav")
                code, _, err = run([exe, "say", model, "--text", "髙橋さん、こんにちは。", "-o", spoken, "--threads", "4"])
                expect(code == 0 and os.path.getsize(spoken) > 20000, f"say: {code:#x} {err!r}")
                return f"the model as a {how}"
            finally:
                os.unlink(model)

        def forced(exe, kernels, texts):
            def f():
                try:
                    with Worker(exe, a.model, IRODORI_KERNELS=kernels) as w:
                        audio = took = 0
                        for text in texts:
                            _, seconds, t = w.speak(text)
                            audio, took = audio + seconds, took + t
                        expect(f"kernels: {kernels} (".encode() in b"".join(x for x in w.log if x), "other kernels ran")
                        return f"{audio:.1f} s of speech in {took:.2f} s"
                except Failure as e:
                    return "SKIPPED this CPU lacks the set" if cpu_lacks(str(e)) else (_ for _ in ()).throw(e)
            return f

        def dies():
            with_set = run([a.exe, "say", a.model, "--text", "あ", "-o", os.path.join(a.work, "x.wav")], IRODORI_KERNELS="avx512")
            if cpu_lacks(with_set[2]):
                return "SKIPPED this CPU lacks the set"
            code, _, _ = run([a.poisoned_avx512, "say", a.model, "--text", "あ", "-o", os.path.join(a.work, "x.wav")], IRODORI_KERNELS="avx512")
            expect(code == BREAKPOINT, f"it ended with {code:#x}")
            return "ended with 0x80000003, as it should"

        check("options --json", options)
        check("voice", make_voice)
        check("worker", worker)
        check("voices of the worker", voices)
        check("paths outside the code page", unicode_paths)
        for kernels_name in ("avx-vnni", "avx2"):
            check(f"{kernels_name} kernels", forced(a.exe, kernels_name, SENTENCES))
        if a.poisoned_avx512:
            check("no AVX-512 code runs with the avx-vnni kernels", forced(a.poisoned_avx512, "avx-vnni", SENTENCES))
            check("no AVX-512 code runs with the avx2 kernels", forced(a.poisoned_avx512, "avx2", SENTENCES))
            check("the poison ends a run with the avx512 kernels", dies)
        if a.poisoned_isa:
            check("only baseline code runs with the plain kernels", forced(a.poisoned_isa, "plain", SENTENCES[:1]))

    failed = [r for r in results if r["result"] == "FAILED"]
    print(f"{len(results)} checks, {len(failed)} failed, {sum(r['result'] == 'SKIPPED' for r in results)} skipped")
    if a.json:
        with open(a.json, "w", encoding="utf-8", newline="\n") as f:
            json.dump(results, f, ensure_ascii=False, indent=1)
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())

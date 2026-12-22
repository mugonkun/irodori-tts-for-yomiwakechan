"""2026-12-22 の事故: "alive but cannot synthesise" has to be visible.

The launcher died, the server lost the reader of its stdout/stderr pipes, and a
bare ``print()`` inside ``silentcipher`` turned every synthesis into a 500 --
while ``/health`` and ``/ywk/status`` kept saying ``loaded:true, error:null``.

Two things are nailed here:

* ``/ywk/status.synthesis`` -- the run of failed syntheses, as its own noun.
  ``runtime.error`` keeps meaning "the model did not load" (契約 ⑹): one failed
  synthesis must not take a healthy server out of the 本体's scan, so ``broken``
  only turns true after ``SYNTHESIS_BROKEN_AFTER`` failures in a row.
* the stdio guard -- a line that cannot be written is dropped, never raised.
"""

from __future__ import annotations

import os
import subprocess
import sys

import pytest
from fastapi import HTTPException

from conftest import ROOT, SERVER, UPSTREAM_CORE, UPSTREAM_SERVER, VOICES, speech_body

IDLE = {
    "broken": False,
    "reason": None,
    "consecutive_failures": 0,
    "last_ok_at": None,
    "last_error_at": None,
}


def _synthesis(client) -> dict:
    return client.get("/ywk/status").json()["synthesis"]


def _explode(req, *, log_fn=None):
    # The very error of the incident (Windows, write to a pipe with no reader).
    raise OSError(22, "Invalid argument")


# ---- /ywk/status.synthesis ------------------------------------------------


def test_synthesis_starts_idle(client):
    assert _synthesis(client) == IDLE


def test_a_success_is_recorded(client):
    assert client.post("/v1/audio/speech", json=speech_body()).status_code == 200
    snapshot = _synthesis(client)
    assert snapshot["broken"] is False
    assert snapshot["consecutive_failures"] == 0
    assert snapshot["last_ok_at"].endswith("Z")
    assert snapshot["last_error_at"] is None


def test_one_failure_is_counted_but_is_not_broken(client, baseline):
    baseline.synthesize = _explode
    assert client.post("/v1/audio/speech", json=speech_body()).status_code == 500
    snapshot = _synthesis(client)
    assert snapshot["consecutive_failures"] == 1
    assert snapshot["broken"] is False
    # No reason until it is broken: one transient failure leaves nothing behind.
    assert snapshot["reason"] is None
    assert snapshot["last_error_at"].endswith("Z")


def test_three_failures_in_a_row_are_broken_with_a_reason(client, baseline, ywk):
    baseline.synthesize = _explode
    for _ in range(ywk.SYNTHESIS_BROKEN_AFTER):
        assert client.post("/v1/audio/speech", json=speech_body()).status_code == 500
    snapshot = _synthesis(client)
    assert snapshot["broken"] is True
    assert snapshot["consecutive_failures"] == ywk.SYNTHESIS_BROKEN_AFTER
    assert snapshot["reason"] == "OSError: [Errno 22] Invalid argument"


def test_runtime_error_is_left_alone(client, baseline, ywk):
    """契約 ⑹: a loaded individual carries no ``runtime.error``, broken or not."""
    baseline.synthesize = _explode
    for _ in range(ywk.SYNTHESIS_BROKEN_AFTER):
        client.post("/v1/audio/speech", json=speech_body())
    payload = client.get("/ywk/status").json()
    assert payload["synthesis"]["broken"] is True
    assert payload["runtime"] == {"loaded": True, "loading": False, "error": None}


def test_one_success_ends_the_run(client, baseline, ywk):
    healthy = baseline.synthesize
    baseline.synthesize = _explode
    for _ in range(ywk.SYNTHESIS_BROKEN_AFTER):
        client.post("/v1/audio/speech", json=speech_body())
    assert _synthesis(client)["broken"] is True

    baseline.synthesize = healthy
    assert client.post("/v1/audio/speech", json=speech_body()).status_code == 200
    snapshot = _synthesis(client)
    assert snapshot["broken"] is False
    assert snapshot["reason"] is None
    assert snapshot["consecutive_failures"] == 0
    assert snapshot["last_error_at"] is not None  # history stays


def test_the_reason_carries_no_absolute_path(client, baseline, ywk):
    leak = str(VOICES / "alice.wav")

    def boom(req, *, log_fn=None):
        raise RuntimeError(f"exploded while reading {leak}")

    baseline.synthesize = boom
    for _ in range(ywk.SYNTHESIS_BROKEN_AFTER):
        client.post("/v1/audio/speech", json=speech_body())
    response = client.get("/ywk/status")
    assert str(VOICES) not in response.text
    assert ":\\" not in response.text
    assert "<path>" in response.json()["synthesis"]["reason"]


def test_a_400_is_not_counted(client, ywk):
    for _ in range(ywk.SYNTHESIS_BROKEN_AFTER + 1):
        response = client.post("/v1/audio/speech", json=speech_body(no_such_field=1))
        assert response.status_code == 400
    assert _synthesis(client) == IDLE


def test_a_503_is_busy_not_broken(client, baseline, ywk):
    def busy(req, *, log_fn=None):
        raise HTTPException(status_code=503, detail="Synthesis queue is full.")

    baseline.synthesize = busy
    for _ in range(ywk.SYNTHESIS_BROKEN_AFTER + 1):
        assert client.post("/v1/audio/speech", json=speech_body()).status_code == 503
    assert _synthesis(client) == IDLE


def test_the_silent_answer_is_not_counted(client):
    """裁定 165: an input with nothing to pronounce never reaches the model."""
    response = client.post("/v1/audio/speech", json=speech_body(input="🦖"))
    assert response.status_code == 200
    assert _synthesis(client) == IDLE


# ---- the SSE road ----------------------------------------------------------


def test_sse_success_is_recorded(client):
    response = client.post("/v1/audio/speech", json=speech_body(stream_format="sse"))
    assert response.status_code == 200
    snapshot = _synthesis(client)
    assert snapshot["consecutive_failures"] == 0
    assert snapshot["last_ok_at"] is not None


def test_sse_server_error_frame_is_counted(client, baseline):
    def boom(req, *, log_fn=None):
        raise RuntimeError("the decoder fell over")

    baseline.synthesize = boom
    client.post("/v1/audio/speech", json=speech_body(stream_format="sse"))
    snapshot = _synthesis(client)
    assert snapshot["consecutive_failures"] == 1
    assert snapshot["last_ok_at"] is None


def test_sse_invalid_request_frame_is_not_counted(client, baseline):
    """A ``ValueError`` is a 400 on the wav road; the stream is judged the same."""

    def boom(req, *, log_fn=None):
        raise ValueError("nope")

    baseline.synthesize = boom
    client.post("/v1/audio/speech", json=speech_body(stream_format="sse"))
    assert _synthesis(client) == IDLE


def test_sse_stream_that_breaks_is_counted(client, baseline):
    """``OSError`` is not in the upstream generator's ``except`` list."""
    baseline.synthesize = _explode
    try:
        client.post("/v1/audio/speech", json=speech_body(stream_format="sse"))
    except Exception:  # noqa: BLE001 -- the broken stream may surface in the client
        pass
    assert _synthesis(client)["consecutive_failures"] == 1


# ---- the stdio guard -------------------------------------------------------


class _DeadPipe:
    """What a pipe with no reader looks like to Python on Windows."""

    encoding = "utf-8"

    def write(self, text: str) -> int:
        raise OSError(22, "Invalid argument")

    def flush(self) -> None:
        raise OSError(22, "Invalid argument")


def test_a_dead_stream_raises_without_the_guard():
    with pytest.raises(OSError):
        print("Using the default SDR of 47 dB", file=_DeadPipe())


def test_the_guard_drops_the_line_instead_of_raising(ywk):
    before = ywk._stdio_dropped
    stream = ywk._TolerantStream(_DeadPipe())
    print("Using the default SDR of 47 dB", file=stream)
    stream.write("ywk_server: x\n")
    stream.flush()
    stream.writelines(["a\n", "b\n"])
    assert ywk._stdio_dropped > before
    assert stream.encoding == "utf-8"  # everything else is the stream's own


def test_a_closed_stream_is_tolerated_too(ywk, tmp_path):
    handle = open(tmp_path / "out.txt", "w", encoding="utf-8")  # noqa: SIM115
    handle.close()
    stream = ywk._TolerantStream(handle)
    print("after close", file=stream)  # ValueError: I/O operation on closed file
    stream.flush()


def test_install_wraps_once_and_leaves_none_alone(ywk, monkeypatch):
    import io

    out = io.StringIO()
    monkeypatch.setattr(sys, "stdout", out)
    monkeypatch.setattr(sys, "stderr", None)
    ywk.install_stdio_guard()
    wrapped = sys.stdout
    assert isinstance(wrapped, ywk._TolerantStream)
    assert sys.stderr is None
    ywk.install_stdio_guard()
    assert sys.stdout is wrapped  # not wrapped twice
    print("through", file=sys.stdout)
    assert out.getvalue() == "through\n"


def test_importing_the_module_leaves_stdio_alone(ywk):
    """Only the ``python -m ywk_server`` road installs the guard."""
    assert not isinstance(sys.stdout, ywk._TolerantStream)
    assert not isinstance(sys.stderr, ywk._TolerantStream)


@pytest.mark.skipif(sys.platform != "win32", reason="the broken-pipe errno is Windows' own")
def test_the_module_road_survives_a_reader_that_went_away():
    """``python -m ywk_server --help`` with both pipes already dead exits 0.

    The help text is the first thing the process writes to stdout; without the
    guard that write raises and the interpreter exits non-zero.
    """
    env = dict(os.environ)
    env["PYTHONPATH"] = os.pathsep.join(
        str(path) for path in (SERVER, UPSTREAM_SERVER, UPSTREAM_CORE)
    )
    env["PYTHONDONTWRITEBYTECODE"] = "1"
    process = subprocess.Popen(
        [sys.executable, "-m", "ywk_server", "--help"],
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        stdin=subprocess.DEVNULL,
        env=env,
        cwd=str(ROOT),
        creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
    )
    # The reader goes away before the child has written anything.
    process.stdout.close()
    process.stderr.close()
    assert process.wait(timeout=180) == 0


# ---- the parent watch (裁定 2026-12-23「親の見張りを足す」) ------------------


def test_parent_pid_is_read_from_the_env(ywk, monkeypatch):
    monkeypatch.setenv("YWK_PARENT_PID", "38908")
    assert ywk.parent_pid_from_env() == 38908
    for junk in ("", "0", "-1", "abc", "12 34"):
        monkeypatch.setenv("YWK_PARENT_PID", junk)
        assert ywk.parent_pid_from_env() is None
    monkeypatch.delenv("YWK_PARENT_PID")
    assert ywk.parent_pid_from_env() is None


def test_no_env_means_no_watch(ywk, monkeypatch):
    """A server started by hand lives as long as its console does."""
    monkeypatch.delenv("YWK_PARENT_PID", raising=False)
    assert ywk.start_parent_watch(on_gone=lambda pid: None) is None


@pytest.mark.skipif(sys.platform != "win32", reason="the watch is Windows' process handle")
def test_the_watch_fires_when_the_parent_goes_away(ywk):
    import threading

    parent = subprocess.Popen(
        [sys.executable, "-c", "import time; time.sleep(60)"],
        stdin=subprocess.DEVNULL,
        creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
    )
    gone = threading.Event()
    seen: list[int] = []

    def on_gone(pid: int) -> None:
        seen.append(pid)
        gone.set()

    try:
        thread = ywk.start_parent_watch(parent.pid, on_gone)
        assert thread is not None and thread.daemon
        assert not gone.wait(0.5)  # alive: nothing happens
        parent.kill()
        assert gone.wait(10)
        assert seen == [parent.pid]
    finally:
        parent.kill()
        parent.wait(10)


@pytest.mark.skipif(sys.platform != "win32", reason="the watch is Windows' process handle")
def test_a_parent_that_is_already_gone_fires_at_once(ywk):
    import threading

    parent = subprocess.Popen(
        [sys.executable, "-c", "pass"],
        stdin=subprocess.DEVNULL,
        creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0),
    )
    parent.wait(30)
    gone = threading.Event()
    thread = ywk.start_parent_watch(parent.pid, lambda pid: gone.set())
    assert thread is not None
    assert gone.wait(10)


def test_the_default_action_is_a_hard_exit(ywk, monkeypatch):
    """``sys.exit`` in a thread would leave uvicorn serving; this must not."""
    codes: list[int] = []
    monkeypatch.setattr(ywk.os, "_exit", codes.append)
    ywk._exit_because_parent_is_gone(38908)
    assert codes == [ywk.PARENT_GONE_EXIT] == [4]

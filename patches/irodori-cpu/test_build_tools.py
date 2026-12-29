"""Tests of the scripts around the cpu-fast build: isa-audit-win.py, build-irodori-cpu.ps1, make-ledger.ps1, verify-runtime.ps1.

    .venv-dev\\Scripts\\python.exe -m pytest patches\\irodori-cpu -p no:cacheprovider -q

Nothing is downloaded or built, and no ledger is written. Windows only. The test of verify-runtime.ps1 starts a small
stand-in for the server on 127.0.0.1:18199.
"""
import hashlib
import importlib.util
import json
import os
import re
import shutil
import subprocess
import sys
import time
from pathlib import Path

import pytest

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[1]
LEDGER = REPO / "ledger"
TRIAL = Path(os.environ.get("LOCALAPPDATA", "")) / "speech-cpp-trial"

pytestmark = pytest.mark.skipif(sys.platform != "win32", reason="Windows scripts")


def load_audit():
    spec = importlib.util.spec_from_file_location("isa_audit_win", HERE / "isa-audit-win.py")
    module = importlib.util.module_from_spec(spec)
    before, sys.dont_write_bytecode = sys.dont_write_bytecode, True
    try:
        spec.loader.exec_module(module)
    finally:
        sys.dont_write_bytecode = before
    return module


audit = load_audit()


def powershell(*args, **more):
    return subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", *map(str, args)], stdin=subprocess.DEVNULL,
                          capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=180, **more)


# --------------------------------------------------------------------------- isa-audit-win.py


@pytest.mark.parametrize("code, name", [
    ("0fc7f0", "rdrand eax"), ("480fc7f0", "rdrand rax"), ("0fc7f8", "rdseed eax"), ("f30fc7f8", "rdpid rax"),
    ("480fc70f", "cmpxchg16b [rdi]"), ("f0480fc70f", "lock cmpxchg16b [rdi]"), ("f0490fc708", "lock cmpxchg16b [r8]"),
    ("f30faec0", "rdfsbase eax"), ("f3480faec8", "rdgsbase rax"), ("f30faed0", "wrfsbase eax"), ("f3480faed8", "wrgsbase rax"),
    ("660fae38", "clflushopt [rax]"), ("660fae30", "clwb [rax]"), ("0fae20", "xsave [rax]"), ("0fae30", "xsaveopt [rax]"),
])
def test_later_legacy_instructions_are_beyond_the_baseline(code, name):
    assert audit.beyond_baseline(bytes.fromhex(code)), name


@pytest.mark.parametrize("code, name", [
    ("0fc70f", "cmpxchg8b [rdi]"), ("f00fc70f", "lock cmpxchg8b [rdi]"), ("0fae00", "fxsave [rax]"), ("0fae10", "ldmxcsr [rax]"),
    ("0fae18", "stmxcsr [rax]"), ("0fae38", "clflush [rax]"), ("0faee8", "lfence"), ("0faef0", "mfence"), ("0faef8", "sfence"),
    ("0fa2", "cpuid"), ("0f01d0", "xgetbv"), ("480fafc1", "imul rax, rcx"),
])
def test_baseline_instructions_pass(code, name):
    assert audit.beyond_baseline(bytes.fromhex(code)) is None, name


@pytest.mark.parametrize("mnemonic", ["vpermb", "vpermi2b", "vpopcntd", "vpopcntb", "vpmadd52luq", "vpconflictd", "vpmullq",
                                      "vandps", "vaddph", "vgf2p8mulb", "vaesenc", "vpdpbssd"])
def test_evex_instructions_dispatch_does_not_ask_for_fail(mnemonic):
    for s in ("avx512", "avx512-vnni", "avx512-bf16"):
        assert audit.fault_of(s, "evex", mnemonic), s


@pytest.mark.parametrize("mnemonic", ["vpdpbssd", "vpdpwuud", "vgf2p8mulb", "vaesenc", "vpclmulqdq", "vpmadd52luq", "pext", "kaddb"])
def test_vex_instructions_dispatch_does_not_ask_for_fail(mnemonic):
    for s in audit.SETS:
        assert audit.fault_of(s, "vex", mnemonic), s


def test_the_same_name_in_the_other_encoding_needs_another_feature():
    assert audit.fault_of("avx-vnni", "vex", "vpdpbusd") is None
    assert audit.fault_of("avx512-vnni", "evex", "vpdpbusd") is None
    assert audit.fault_of("avx512-vnni", "vex", "vpdpbusd")  # AVX_VNNI, which a CPU with AVX512_VNNI may lack
    assert audit.fault_of("avx512", "evex", "vpdpbusd")
    assert audit.fault_of("avx2", "vex", "vpdpbusd")


def test_the_encoding_objdump_writes_first_does_not_hide_the_name():
    assert audit.mnemonic_of("{vex}\tvpdpbusd\t%ymm2, %ymm1, %ymm0") == "vpdpbusd"
    assert audit.mnemonic_of("vaddps\t%zmm2, %zmm1, %zmm0 {%k1}") == "vaddps"
    assert audit.mnemonic_of("") == "?"


def test_legacy_instructions_beyond_the_baseline_fail_in_every_set():
    for s in audit.SETS:
        assert audit.fault_of(s, "popcnt", "popcntq")
        assert audit.fault_of(s, None, "addps") is None


# --------------------------------------------------------------------------- make-ledger.ps1


def ledger_state():
    return {p.name: hashlib.sha256(p.read_bytes()).hexdigest() for p in LEDGER.iterdir() if p.is_file()}


def plan(command):
    before = ledger_state()
    r = powershell("-Command", f"& '{REPO / 'build' / 'make-ledger.ps1'}' {command} -PlanOnly; exit $LASTEXITCODE")
    assert ledger_state() == before
    assert r.returncode == 0, r.stdout + r.stderr
    return r.stdout.split()


@pytest.mark.parametrize("command, files", [
    ("-Variant cpu-fast", ["runtime-cpu-fast"]),
    ("-ModelSet v5", ["models-v5"]),
    ("-ModelSet v4", ["models"]),
    ("-Variant cpu-fast -ModelSet v5 -SkipPythonEmbed -SkipVcRedist", ["runtime-cpu-fast", "models-v5"]),
    ("-Variant rocm-gfx1151 -SkipPythonEmbed -SkipModels -SkipVcRedist", ["runtime-rocm-gfx1151"]),
    ("-Variant cpu-fast,cpu", ["runtime-cpu", "runtime-cpu-fast"]),
    ("-Variant cpu-fast,cu126,rocm-gfx1151,cpu,cu130",
     ["runtime-cpu", "runtime-cu130", "runtime-cu126", "runtime-rocm-gfx1151", "runtime-cpu-fast"]),
    ("-All", ["runtime-cpu", "runtime-cu130", "runtime-cu126", "runtime-cpu-fast", "python-embed", "models", "models-v5", "vc_redist"]),
    ("-All -SkipRuntime -SkipModels -SkipPythonEmbed", ["vc_redist"]),
])
def test_make_ledger_writes_only_what_is_named_and_cpu_fast_last(command, files):
    assert plan(command) == [f"ledger/{f}.json" for f in files]


@pytest.mark.parametrize("args", [(), ("-PlanOnly",), ("-SkipModels",), ("-SkipRuntime",)])
def test_make_ledger_without_a_selector_stops(args):
    before = ledger_state()
    r = powershell("-File", REPO / "build" / "make-ledger.ps1", *args)
    assert r.returncode == 2
    assert "nothing was written" in r.stderr and "-Variant cpu-fast" in r.stderr
    assert ledger_state() == before


@pytest.mark.parametrize("ledger", ["models.json", "models-v5.json"])
def test_make_ledger_pins_the_revisions_that_ship(ledger):
    script = (REPO / "build" / "make-ledger.ps1").read_text(encoding="utf-8")
    pins = dict(re.findall(r"repo = '([^']+)';?\s+revision = '([^']*)'", script))
    for repo in json.loads((LEDGER / ledger).read_text(encoding="utf-8-sig"))["repos"]:
        assert pins[repo["repo"]] == repo["revision"]


# --------------------------------------------------------------------------- build-irodori-cpu.ps1


def test_build_refuses_a_toolchain_with_another_library(tmp_path):
    name = "llvm-mingw-20261215-ucrt-x86_64"
    real = TRIAL / "toolchain" / name
    if not real.is_dir() or not (TRIAL / "irodori-cpu" / "dl" / "src-v0.2.1.tar.gz").is_file():
        pytest.skip("no toolchain or source on this PC")
    fake, out = tmp_path / name, tmp_path / "out"
    lib = fake / "x86_64-w64-mingw32" / "lib"
    lib.mkdir(parents=True)
    bin_link = fake / "bin"
    subprocess.run(["cmd", "/c", "mklink", "/J", str(bin_link), str(real / "bin")], check=True, capture_output=True)
    try:
        for f in ("crt2.o", "crtbegin.o", "crtend.o", "libc++.a"):
            shutil.copyfile(real / "x86_64-w64-mingw32" / "lib" / f, lib / f)
        with open(lib / "libc++.a", "ab") as f:
            f.write(b"\n")
        r = powershell("-File", REPO / "build" / "build-irodori-cpu.ps1", "-ToolchainDir", fake, "-OutDir", out, "-SkipModelChecks")
    finally:
        os.rmdir(bin_link)  # the junction alone, before anything clears tmp_path
    assert r.returncode == 1
    said = r.stdout + r.stderr
    assert "the toolchain is not " + name in said and "libc++.a has sha256" in said
    assert not (out / "irodori-cpu.exe").exists()
    assert (real / "bin").is_dir()


# --------------------------------------------------------------------------- verify-runtime.ps1

SERVER = '''
import http.server, os, sys
with open(os.environ["YWK_TEST_PID_FILE"], "w") as f:
    f.write(str(os.getpid()))
class H(http.server.BaseHTTPRequestHandler):
    def do_GET(self):
        self.send_response(200)
        self.send_header("Content-Length", "2")
        self.end_headers()
        self.wfile.write(b"{}")
http.server.HTTPServer(("127.0.0.1", int(sys.argv[sys.argv.index("--port") + 1])), H).serve_forever()
'''

CALLER = """
$ErrorActionPreference = 'Stop'
{stub}
$env:YWK_VARIANT = 'kept'
& '{script}' -Variant cpu-fast -HealthOnly -Port 18199 -OutRoot '{root}' -CpuFastExe '{exe}' -CpuFastModel '{exe}'
Write-Output ('VARIANT=' + $env:YWK_VARIANT)
Write-Output ('EXE=[' + $env:YWK_CPU_FAST_EXE + ']')
"""


def is_running(pid):
    out = subprocess.run(["tasklist", "/FI", f"PID eq {pid}", "/FO", "CSV", "/NH"], capture_output=True, text=True, errors="replace").stdout
    return f'"{pid}"' in out


@pytest.mark.parametrize("wmi_fails", [True, False])
def test_verify_runtime_cleans_up_whatever_wmi_says(tmp_path, wmi_fails):
    root = tmp_path / "out"
    runtime, server = root / "runtime-cpu-fast", root / "app" / "server"
    runtime.mkdir(parents=True)
    server.mkdir(parents=True)
    # A virtual environment's python.exe beside a pyvenv.cfg runs the interpreter that file names.
    shutil.copyfile(Path(sys.prefix) / "Scripts" / "python.exe", runtime / "python.exe")
    shutil.copyfile(Path(sys.prefix) / "pyvenv.cfg", runtime / "pyvenv.cfg")
    (server / "ywk_server.py").write_text(SERVER, encoding="utf-8")
    exe = tmp_path / "irodori-cpu.exe"
    exe.write_bytes(b"not started by the stand-in")
    caller = tmp_path / "caller.ps1"
    caller.write_text(CALLER.replace("{script}", str(REPO / "build" / "verify-runtime.ps1")).replace("{root}", str(root))
                      .replace("{exe}", str(exe)).replace("{stub}", "function Get-CimInstance { throw 'WMI is down' }" if wmi_fails else ""),
                      encoding="utf-8-sig")
    pid_file = tmp_path / "pid"
    env = {**os.environ, "PYTHONPATH": str(server), "YWK_TEST_PID_FILE": str(pid_file)}
    env.pop("YWK_CPU_FAST_EXE", None)
    # Into a file: a server left running would hold a pipe open, and reading it would never end.
    log = tmp_path / "log.txt"
    with open(log, "wb") as f:
        subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(caller)], stdin=subprocess.DEVNULL,
                       stdout=f, stderr=subprocess.STDOUT, env=env, timeout=180)
    said = log.read_text(encoding="utf-8", errors="replace")
    pid = int(pid_file.read_text())
    try:
        assert "GET /health  200" in said, said
        assert ("could not be looked up: WMI is down" in said) == wmi_fails, said
        for _ in range(50):
            if not is_running(pid):
                break
            time.sleep(0.1)
        assert not is_running(pid)
        assert "VARIANT=kept" in said and "EXE=[]" in said, said
    finally:
        if is_running(pid):
            subprocess.run(["taskkill", "/F", "/PID", str(pid)], capture_output=True)

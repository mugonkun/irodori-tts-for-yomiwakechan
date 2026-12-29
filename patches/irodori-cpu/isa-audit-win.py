"""Proves that the Windows irodori-cpu.exe runs no instruction its CPU may lack, from the linked program itself.

    python -I isa-audit-win.py --exe UNSTRIPPED.exe --map LINK.map --build-dir DIR --tools TOOLCHAIN/bin
                               [--shipped STRIPPED.exe] [--json OUT.json]
    python -I isa-audit-win.py ... --poison avx512 --poison-out OUT.exe

Why. Each kernel file is built for its own instruction set, and also holds copies of the inline functions and template
instances it uses, std::vector<float>::assign for one. The linker keeps one copy of each for the whole program. A copy
kept from an AVX-512 file stands in for every caller, and the program dies with an illegal instruction on a CPU without
AVX-512, even with other kernels chosen. (irodori-cpu 0.1.8 did so on Linux.) A PC with AVX-512 cannot show it: the
program simply runs. upstream's tests/isa-audit.py relies on ELF's local symbols, which COFF has no equivalent of here,
so this one works from the link map, which says what object every byte of code came from.

The rules. "Sets" are base (any x86-64 CPU), avx2, avx-vnni, avx512, avx512-vnni and avx512-bf16; an object's set is
that of the CMake target and file it was built in, and everything else, the toolchain's libraries included, is base.

1. Code from a base object has no instruction beyond x86-64's baseline (SSE2). This is decided from the bytes, not from
   a list of mnemonics: in 64-bit mode C4, C5 and 62 only ever start a VEX, VEX and EVEX instruction (all of AVX, AVX2,
   FMA, F16C, BMI, AVX-512 and the mask registers), and the opcode maps 0F38 and 0F3A and a few opcodes of 0F hold
   all of SSE3 to SSE4.2, AES, SHA, MOVBE, CRC32, POPCNT and LZCNT. TZCNT is let through: it is REP BSF, which an older
   CPU runs as BSF, and compilers use it only where the two agree.
2. Code from an avx2 or avx-vnni object has no EVEX, and VNNI and BF16 instructions are only in the sets named for them.
3. A function kept from a set's object that some other object of the program also defines or calls is only allowed when
   that object's set includes the first one's instructions. This is the leak above, caught at its cause, also where the
   copy happens to hold no such instruction today.
4. Base code names a set's symbols in one place alone: dispatch.cpp takes the sets' *_kernels(), after asking the CPU.
   Sets call each other's plain (not shared) functions only where REVIEWED_CALLS says so.
5. No set's object has a static initializer or a TLS callback, which would run at start on any CPU.
6. The audit saw what it should: every instruction lies in a known object's code, and every set has instructions of its
   own. A tool whose output changed fails here instead of passing with nothing read.
7. With --shipped: the stripped program's code is the audited code to the byte, it imports only KERNEL32 and the
   Universal C Runtime, it has the UTF-8 manifest, and no debug sections.

--poison writes a copy of the program with the code of the named sets (avx512 for the three avx512 ones, isa for all)
overwritten with INT3. Run with IRODORI_KERNELS=avx2 or plain, it is this PC playing a CPU without them: reaching any of
that code ends the process with 0x80000003. By rules 1 and 2 no such instruction exists outside the overwritten code.
What neither shows is the CPU detection itself; only another CPU does.
"""
import argparse
import bisect
import collections
import glob
import json
import os
import re
import struct
import subprocess
import sys

SETS = {
    "base": frozenset(),
    "avx2": frozenset({"avx2"}),
    "avx-vnni": frozenset({"avx2", "avxvnni"}),
    # clang's -mavx512f includes AVX2, FMA and F16C, and every CPU with AVX-512F has them.
    "avx512": frozenset({"avx2", "avx512"}),
    "avx512-vnni": frozenset({"avx2", "avx512", "avx512vnni"}),
    "avx512-bf16": frozenset({"avx2", "avx512", "avx512bf16"}),
}

# The entries dispatch.cpp hands out once the CPU has been asked.
ENTRIES = {
    "_ZN7irodori12avx2_kernelsEv",
    "_ZN7irodori16avx_vnni_kernelsEv",
    "_ZN7irodori14avx512_kernelsEv",
    "_ZN7irodori18avx512_skx_kernelsEv",
    "_ZN7irodori19avx512_vnni_kernelsEv",
}

# Functions of a base object that may hold instructions beyond the baseline: symbol -> why it is safe. Empty: none does.
REVIEWED_CODE = {}

# (calling object, function) where the function's set needs more than the caller's: upstream's own design, the same on
# Linux. Read in v0.2.1; a new one has to be read and added.
_PACKED = "called where offset_input() is true, of weights packed by pack_vnni, which only avx_vnni_kernels() has"
_TABLE = "a table's entry, reached through avx512_kernels() or avx512_vnni_kernels(), taken on a CPU that has AVX512_VNNI"
_BF16 = "reached through avx512_kernels(); its BF16 instructions run for bf16 alone, for which the CPU is asked"
REVIEWED_CALLS = {
    ("avx2-products.cpp.obj", "_ZN7irodori4avx218run_int8_tile_vnniERKNS0_7ProductExxxPKvPKf"): _PACKED,
    ("avx2-codec.cpp.obj", "_ZN7irodori4avx218run_out1_int8_vnniERKNS0_7ProductExxPKvPKf"): _PACKED,
    ("avx512.cpp.obj", "_ZN7irodori6avx5128run_vnniERKNS0_7ProductExxxxPKvPKf"): _TABLE,
    ("avx512.cpp.obj", "_ZN7irodori6avx5128run_bf16ERKNS0_7ProductExxxxPKvPKf"): _BF16,
    ("avx512.cpp.obj", "_ZN7irodori6avx51216native_attentionEPKfxPKNS_9KvSegmentEixxfPf"): _BF16,
}

IMPORTS = re.compile(r"^(kernel32\.dll|api-ms-win-crt-[a-z]+-l1-1-0\.dll)$", re.I)

NOTHING_BUT_PREFIX = {0x26, 0x2E, 0x36, 0x3E, 0x64, 0x65, 0x67}
VNNI = re.compile(r"^vpdp(bus|wss)ds?$")
BF16 = re.compile(r"^(vdpbf16ps|vcvtne2?ps2bf16[xy]?)$")


def beyond_baseline(b):
    """What puts the instruction of bytes `b` beyond x86-64's baseline: "evex", "vex", another name, or None."""
    i = 0
    while i < len(b) and b[i] in NOTHING_BUT_PREFIX:
        i += 1
    if i < len(b) and b[i] == 0x62:
        return "evex"
    if i < len(b) and b[i] in (0xC4, 0xC5):
        return "vex"
    if i < len(b) and b[i] == 0xD5 or i + 1 < len(b) and b[i] == 0x8F and b[i + 1] & 0x1F >= 8:
        return "rex2 or xop"
    legacy = set()
    while i < len(b) and (b[i] in NOTHING_BUT_PREFIX or b[i] in (0x66, 0xF2, 0xF3, 0xF0)):
        legacy.add(b[i])
        i += 1
    if i < len(b) and b[i] & 0xF0 == 0x40:  # REX
        i += 1
    if i + 1 >= len(b) or b[i] != 0x0F:
        return None
    op = b[i + 1]
    if op in (0x38, 0x3A):
        return "ssse3, sse4 or later"
    if op == 0xB8 and 0xF3 in legacy:
        return "popcnt"
    if op == 0xBD and 0xF3 in legacy:
        return "lzcnt"
    if op in (0x7C, 0x7D, 0xD0) and legacy & {0x66, 0xF2} or op == 0xF0 and 0xF2 in legacy:
        return "sse3"
    if op == 0x12 and legacy & {0xF2, 0xF3} or op == 0x16 and 0xF3 in legacy:
        return "sse3"
    if op in (0x78, 0x79) and legacy & {0x66, 0xF2} or op == 0x2B and legacy & {0xF2, 0xF3}:
        return "sse4a"
    if op == 0x0F:
        return "3dnow"
    return None


class Pe:
    """What the audit needs of a PE32+ file."""

    def __init__(self, path):
        with open(path, "rb") as f:
            self.data = f.read()
        d = self.data
        pe = struct.unpack_from("<I", d, 0x3C)[0]
        if d[pe:pe + 4] != b"PE\0\0":
            raise SystemExit(f"{path} is not a PE file")
        count, _, symbols, _, optional = struct.unpack_from("<HIIIH", d, pe + 6)
        opt = pe + 24
        if struct.unpack_from("<H", d, opt)[0] != 0x20B:
            raise SystemExit(f"{path} is not a 64-bit PE file")
        self.base = struct.unpack_from("<Q", d, opt + 24)[0]
        self.import_rva = struct.unpack_from("<I", d, opt + 112 + 8)[0]
        self.delay_import_rva = struct.unpack_from("<I", d, opt + 112 + 13 * 8)[0]
        self.sections = {}
        strings = symbols + 18 * struct.unpack_from("<I", d, pe + 16)[0]
        for i in range(count):
            at = opt + optional + 40 * i
            name = d[at:at + 8].rstrip(b"\0").decode("ascii", "replace")
            if name.startswith("/") and symbols:  # a long name, in the string table
                start = strings + int(name[1:])
                name = d[start:d.index(b"\0", start)].decode("ascii", "replace")
            size, rva, raw_size, raw = struct.unpack_from("<IIII", d, at + 8)
            self.sections[name] = (rva, size, raw, raw_size)

    def offset(self, rva):
        for start, size, raw, raw_size in self.sections.values():
            if start <= rva < start + max(size, raw_size):
                return raw + rva - start
        raise SystemExit(f"no section holds the address {rva:#x}")

    def section(self, name):
        rva, size, raw, raw_size = self.sections[name]
        return self.data[raw:raw + min(size, raw_size)]

    def imports(self):
        names = []
        if not self.import_rva:
            return names
        at = self.offset(self.import_rva)
        while True:
            name = struct.unpack_from("<I", self.data, at + 12)[0]
            if not name:
                return names
            start = self.offset(name)
            names.append(self.data[start:self.data.index(b"\0", start)].decode("ascii"))
            at += 20


def set_of(obj):
    m = re.search(r"CMakeFiles/kernels-([^/]+)\.dir/(.*)$", obj)
    if not m:
        return "base"
    target, file = m.group(1), os.path.basename(m.group(2))
    if target == "avx512":
        for special in ("avx512-vnni", "avx512-bf16"):
            if file.startswith(special + "."):
                return special
    if target not in SETS:
        raise SystemExit(f"{obj} is of no set this audit knows; add it to SETS")
    return target


CHUNK = re.compile(r"^([0-9a-f]{8,}) ([0-9a-f]{8,}) +\d+ {9}(?! )(.+):\(([^()]*)\)$")


def read_map(path):
    """The input sections of the link as (rva, size, object, section), in the order of their addresses."""
    chunks = []
    with open(path, encoding="utf-8", errors="replace") as f:
        for line in f:
            m = CHUNK.match(line.rstrip("\n"))
            if m and int(m.group(2), 16):
                chunks.append((int(m.group(1), 16), int(m.group(2), 16), m.group(3).replace("\\", "/"), m.group(4)))
    return sorted(chunks)


def output(tool, *args):
    r = subprocess.run([tool, *args], capture_output=True)
    if r.returncode:
        raise SystemExit(f"{tool} failed: {r.stderr.decode('utf-8', 'replace')}")
    return r.stdout.decode("utf-8", "replace")


def toolchain_archives(tools):
    """The static libraries clang++ -static links, whose members the map names without the library."""
    root = os.path.dirname(os.path.abspath(tools))
    lib = os.path.join(root, "x86_64-w64-mingw32", "lib")
    names = ("c++", "unwind", "mingw32", "mingwex", "msvcrt", "pthread", "moldname")
    found = [os.path.join(lib, f"lib{n}.a") for n in names]
    found += glob.glob(os.path.join(glob.escape(root), "lib", "clang", "*", "lib", "windows", "libclang_rt.builtins-x86_64.a"))
    return [f for f in found if os.path.isfile(f)]


def symbols_of(nm, objects, build_dir, archives):
    """The external symbols each object of the link defines and needs: {object: (defined, needed)}."""
    out = {o: (set(), set()) for o in objects}

    def add(o, line):
        parts = line.split()
        if len(parts) < 2:
            return
        kind, name = parts[-2], parts[-1]
        if kind == "U":
            out[o][1].add(name)
        elif kind.isupper():
            out[o][0].add(name)

    members = set()
    for o in objects:
        path = os.path.join(build_dir, o)
        if os.path.isfile(path):
            for line in output(nm, path).splitlines():
                add(o, line)
        else:
            members.add(o)
    # Two libraries with members of one name give the union of their symbols, which can only make the audit stricter.
    for archive in archives:
        for line in output(nm, "-A", archive).splitlines():
            m = re.match(r"^.*?\.a:([^:]+): ?(.*)$", line)
            if m and m.group(1) in members:
                add(m.group(1), m.group(2))
    return out


INSTRUCTION = re.compile(r"^\s*([0-9a-f]+): ((?:[0-9a-f]{2} )+)\s*(.*)$")
FUNCTION = re.compile(r"^([0-9a-f]+) <(.+)>:$")


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--exe", required=True)
    p.add_argument("--map", required=True)
    p.add_argument("--build-dir", required=True, help="what the map's relative object paths are relative to")
    p.add_argument("--tools", required=True, help="the toolchain's bin folder, for llvm-objdump and llvm-nm")
    p.add_argument("--shipped")
    p.add_argument("--json")
    p.add_argument("--poison", choices=["avx512", "isa"])
    p.add_argument("--poison-out")
    a = p.parse_args()

    exe = Pe(a.exe)
    text_rva, text_size = exe.sections[".text"][:2]
    chunks = read_map(a.map)
    code = [c for c in chunks if text_rva <= c[0] < text_rva + text_size]
    if not code:
        raise SystemExit("no code found in the map")

    if a.poison:
        data, bytes_over = bytearray(exe.data), 0
        for rva, size, obj, _ in code:
            s = set_of(obj)
            if s != "base" if a.poison == "isa" else "avx512" in SETS[s]:
                at = exe.offset(rva)
                data[at:at + size] = b"\xCC" * size
                bytes_over += size
        with open(a.poison_out, "wb") as f:
            f.write(data)
        print(f"wrote {a.poison_out} with {bytes_over} bytes of code overwritten")
        return 0 if bytes_over else 1

    wrong = []
    objects = sorted({c[2] for c in chunks})

    # Rules 1, 2 and 6: every instruction.
    starts = [c[0] for c in code]
    counts = {s: collections.Counter() for s in SETS}
    beyond, reviewed = collections.OrderedDict(), collections.Counter()
    strays, total, function = 0, 0, "?"
    nm_tool, objdump = (os.path.join(a.tools, t + ".exe") for t in ("llvm-nm", "llvm-objdump"))
    for line in output(objdump, "-d", "--section=.text", a.exe).splitlines():
        m = FUNCTION.match(line)
        if m:
            function = m.group(2)
            continue
        m = INSTRUCTION.match(line)
        if not m:
            continue
        total += 1
        rva, raw = int(m.group(1), 16) - exe.base, bytes.fromhex(m.group(2))
        mnemonic = (m.group(3).split() or ["?"])[0]
        i = bisect.bisect_right(starts, rva) - 1
        inside = i >= 0 and rva < code[i][0] + code[i][1]
        kind = beyond_baseline(raw)
        if not inside:
            # The linker pads between functions with INT3 and adds the jumps to the imports' addresses (FF 25).
            if raw != b"\xCC" and raw[:2] != b"\xFF\x25":
                strays += 1
            s, obj = "base", "(between the objects' code)"
        else:
            obj = code[i][2]
            s = set_of(obj)
        if "<unknown>" in line or "(bad)" in line:
            wrong.append(f"rule 6: undecodable code at {rva:#x} in {function} of {obj}")
        counts[s]["instructions"] += 1
        if kind:
            counts[s][kind] += 1
        fault = None
        if s == "base" and kind:
            if function in REVIEWED_CODE:
                reviewed[function] += 1
            else:
                fault = f"rule 1: {kind} ({mnemonic})"
        elif s in ("avx2", "avx-vnni") and kind == "evex":
            fault = f"rule 2: EVEX ({mnemonic})"
        elif VNNI.match(mnemonic) and s not in ("avx-vnni", "avx512-vnni") or BF16.match(mnemonic) and s != "avx512-bf16":
            fault = f"rule 2: {mnemonic}"
        if fault:
            beyond.setdefault((s, obj, function, fault.split(" (")[0]), fault)
    wrong += [f"{fault} in {function}, kept from {obj} ({s})" for (s, obj, function, _), fault in beyond.items()]
    if total < 10000 or strays:
        wrong.append(f"rule 6: of {total} instructions, {strays} other than padding and import jumps are in no object of the map")
    for s in SETS:
        if s != "base" and not (counts[s]["evex"] if "avx512" in s else counts[s]["vex"]):
            wrong.append(f"rule 6: the set {s} has no instructions of its own, so it is missing or was misread")

    # Rules 3 and 4: who shares what.
    symbols = symbols_of(nm_tool, objects, a.build_dir, toolchain_archives(a.tools))
    for o in objects:
        if not symbols[o][0] and not symbols[o][1] and not o.endswith(".rc.res"):
            wrong.append(f"rule 6: llvm-nm shows no symbols of {o}")
    users, definers = collections.defaultdict(set), collections.defaultdict(set)
    for o, (defined, needed) in symbols.items():
        for name in defined:
            definers[name].add(o)
        for name in needed:
            users[name].add(o)
    kept = {}  # shared function -> the object whose copy the program holds
    for _, _, obj, section in code:
        if "$" in section:
            kept[section.split("$", 1)[1]] = obj
    shared = collections.Counter()
    for name, obj in sorted(kept.items()):
        mine = SETS[set_of(obj)]
        if not mine:
            continue
        shared[set_of(obj)] += 1
        for other in sorted((definers[name] | users[name]) - {obj}):
            if not mine <= SETS[set_of(other)]:
                wrong.append(f"rule 3: {name} is kept from {obj} ({set_of(obj)}) and {other} ({set_of(other)}) uses it too")
    calls = set()
    for name, who in sorted(users.items()):
        for obj in definers[name]:
            mine = SETS[set_of(obj)]
            if not mine or name in kept:
                continue
            for other in sorted(who):
                if mine <= SETS[set_of(other)]:
                    continue
                if name in ENTRIES and os.path.basename(other) == "dispatch.cpp.obj":
                    continue
                pair = (os.path.basename(other), name)
                if set_of(other) != "base" and pair in REVIEWED_CALLS:
                    calls.add(pair)
                    continue
                wrong.append(f"rule 4: {other} ({set_of(other)}) calls {name} of {obj} ({set_of(obj)})")

    # Rule 5.
    for _, _, obj, section in chunks:
        if set_of(obj) != "base" and re.match(r"^\.(ctors|dtors|init_array|CRT\$X)", section):
            wrong.append(f"rule 5: {obj} runs code at start or exit ({section})")

    # Rule 7.
    imports = []
    if a.shipped:
        shipped = Pe(a.shipped)
        if shipped.section(".text") != exe.section(".text"):
            wrong.append("rule 7: the shipped program's code is not the audited code")
        imports = shipped.imports()
        wrong += [f"rule 7: imports {n}" for n in imports if not IMPORTS.match(n)]
        if not imports or shipped.delay_import_rva:
            wrong.append("rule 7: no imports read, or delayed ones")
        wrong += [f"rule 7: still has {n}" for n in shipped.sections if n.startswith(".debug")]
        if ".rsrc" not in shipped.sections or b">UTF-8</activeCodePage>" not in shipped.section(".rsrc"):
            wrong.append("rule 7: no UTF-8 activeCodePage manifest")

    for s in SETS:
        c = counts[s]
        others = ", ".join(f"{n} {k}" for k, n in sorted(c.items()) if k != "instructions") or "none beyond the baseline"
        print(f"{s}: {c['instructions']} instructions, {others}; {shared[s]} shared functions kept from it")
    for name, n in reviewed.items():
        print(f"allowed: {n} instructions in {name}: {REVIEWED_CODE[name]}")
    for pair in sorted(calls):
        print(f"allowed: {pair[0]} calls {pair[1]}: {REVIEWED_CALLS[pair]}")
    if imports:
        print("imports: " + ", ".join(imports))
    print(f"{len(wrong)} violations")
    for w in wrong[:200]:
        print("  " + w)
    if a.json:
        with open(a.json, "w", encoding="utf-8", newline="\n") as f:
            json.dump({"violations": wrong, "sets": {s: dict(c) for s, c in counts.items()}, "imports": imports}, f, indent=1)
    return 1 if wrong else 0


if __name__ == "__main__":
    sys.exit(main())

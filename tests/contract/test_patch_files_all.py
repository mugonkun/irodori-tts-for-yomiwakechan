"""``patches/*.patch`` すべてに掛ける形の検分（git を使わない）.

``test_patch_file.py`` は 0001 の中身まで見る。こちらは、後から足した差分（0002・0003 …）にも同じ最低限を掛ける：
LF だけであること（``patches/README.md`` の表＝LF の写しに CRLF の差分は当たらない）と、pin した base を名乗ること。
"""

from __future__ import annotations

from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[2]
PATCHES = sorted((ROOT / "patches").glob("*.patch"))
BASE = "8224dafb46d0aba89209a8f905f1cb7e3299d9c1"


def test_there_are_patches():
    assert PATCHES, "patches/ に *.patch が 1 つも無い"


@pytest.mark.parametrize("path", PATCHES, ids=lambda p: p.name)
def test_patch_is_lf_only(path: Path):
    assert b"\r" not in path.read_bytes(), f"{path.name} に CR が在る（.gitattributes の *.patch -text を確かめる）"


@pytest.mark.parametrize("path", PATCHES, ids=lambda p: p.name)
def test_patch_names_the_pinned_base(path: Path):
    assert ("Base: " + BASE) in path.read_text(encoding="utf-8")


@pytest.mark.parametrize("path", PATCHES, ids=lambda p: p.name)
def test_patch_touches_only_the_runtime_package(path: Path):
    targets = [line[6:].strip() for line in path.read_text(encoding="utf-8").splitlines() if line.startswith("+++ b/")]
    assert targets, f"{path.name} に +++ の見出しが無い"
    assert all(t.startswith("irodori_tts/") and t.endswith(".py") for t in targets), targets


def test_patch_names_sort_in_apply_order():
    # build/assemble-app.ps1 は檔名の順に当てる。0003 は 0001 を当てた後の文面から起こしてある。
    names = [p.name for p in PATCHES]
    assert names == sorted(names)
    assert [n[:4] for n in names] == [f"{i:04d}" for i in range(1, len(names) + 1)]

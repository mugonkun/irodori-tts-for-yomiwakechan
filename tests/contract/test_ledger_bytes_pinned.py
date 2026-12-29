"""The ledgers are shipped byte for byte (decisions.md 174-2, 2026-12-29).

``RuntimeStamp`` (launcher) compares the **sha256 of the ledger file's bytes** with the
value it stored when the runtime was installed.  If a checkout turned LF into CRLF (or
back) the content would be the same but every user would be told the runtime changed.
So ``ledger/*.json`` is ``-text`` in ``.gitattributes``: git stores and writes the bytes
as they have been shipped (some files are LF, some CRLF, by history).
"""

from __future__ import annotations

import subprocess
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]


def _git(*args: str) -> str:
    return subprocess.run(
        ["git", *args], cwd=REPO, check=True, capture_output=True, text=True, encoding="utf-8"
    ).stdout


def test_every_ledger_json_is_stored_without_newline_conversion() -> None:
    ledgers = sorted(p.relative_to(REPO).as_posix() for p in (REPO / "ledger").glob("*.json"))
    assert ledgers, "no ledger found"
    out = _git("check-attr", "text", "--", *ledgers)
    wrong = [line for line in out.splitlines() if not line.rstrip().endswith("text: unset")]
    assert wrong == [], "these ledgers would have their newlines converted on checkout: " + repr(wrong)


def test_the_index_holds_the_same_newlines_as_the_files() -> None:
    out = _git("ls-files", "--eol", "--", "ledger/*.json")
    drift = []
    for line in out.splitlines():
        parts = line.split()
        index_eol, worktree_eol, path = parts[0], parts[1], parts[-1]
        if index_eol.split("/")[1] != worktree_eol.split("/")[1]:
            drift.append(path)
    assert drift == [], "index and working tree disagree about newlines: " + repr(drift)

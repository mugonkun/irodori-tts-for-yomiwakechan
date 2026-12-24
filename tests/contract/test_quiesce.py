"""契約 ⑽ 10-4: "no more requests" before the launcher takes the process down."""

from __future__ import annotations

import pytest


@pytest.fixture(autouse=True)
def _reset(ywk):
    ywk.set_quiesced(False)
    yield
    ywk.set_quiesced(False)


def test_status_says_not_quiesced_by_default(client):
    assert client.get("/ywk/status").json()["requests"] == {"in_flight": 0, "quiesced": False}


def test_quiesce_refuses_new_speech_at_once_with_503(client, ywk):
    """題目＝`もう受けないと伝えた後の合成は待たせずに503`."""
    answer = client.post("/ywk/quiesce")
    assert answer.status_code == 200
    assert answer.json() == {"quiesced": True, "in_flight": 0}

    refused = client.post(
        "/v1/audio/speech", json={"model": "irodori-tts", "input": "こんにちは", "voice": "デフォルト"}
    )
    assert refused.status_code == 503
    error = refused.json()["error"]
    assert error["code"] == "ywk_runtime_unavailable"
    assert error["type"] == "server_error"
    # Nothing ran: not in flight, and not a synthesis failure.
    status = client.get("/ywk/status").json()
    assert status["requests"] == {"in_flight": 0, "quiesced": True}
    assert status["synthesis"]["consecutive_failures"] == 0


def test_quiesce_leaves_the_reading_routes_alone(client):
    client.post("/ywk/quiesce")
    assert client.get("/health").status_code == 200
    assert client.get("/ywk/status").status_code == 200
    assert client.get("/params").status_code == 200
    assert client.get("/ywk/voices").status_code == 200


def test_delete_puts_it_back(client):
    client.post("/ywk/quiesce")
    answer = client.delete("/ywk/quiesce")
    assert answer.status_code == 200
    assert answer.json()["quiesced"] is False
    assert client.get("/ywk/status").json()["requests"]["quiesced"] is False


@pytest.mark.parametrize("header", ["Origin", "Referer"])
def test_quiesce_refuses_a_browser(client, ywk, header):
    answer = client.post("/ywk/quiesce", headers={header: "http://example.invalid"})
    assert answer.status_code == 403
    assert answer.json()["error"]["code"] == "ywk_browser_origin"
    assert ywk.is_quiesced() is False

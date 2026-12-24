"""The older Radeon generations: fp32 is allowed for the model only, and only with the codec on the CPU."""

import pytest

import ywk_server


def _env(monkeypatch, **values):
    for name in ("IRODORI_MODEL_DEVICE", "IRODORI_CODEC_DEVICE", "IRODORI_MODEL_PRECISION",
                 "IRODORI_CODEC_PRECISION", "YWK_ROCM_FP32_MODEL"):
        monkeypatch.delenv(name, raising=False)
    monkeypatch.setenv("YWK_VARIANT", "rocm-gfx1031")
    for name, value in values.items():
        monkeypatch.setenv(name, value)


def test_fp32_model_passes_with_the_flag_and_the_codec_on_cpu(monkeypatch, tmp_path):
    monkeypatch.setenv("YWK_DATA_DIR", str(tmp_path))
    _env(monkeypatch, IRODORI_MODEL_DEVICE="cuda:0", IRODORI_CODEC_DEVICE="cpu",
         IRODORI_MODEL_PRECISION="fp32", YWK_ROCM_FP32_MODEL="1")
    assert ywk_server.apply_variant_defaults()["variant"] == "rocm-gfx1031"


@pytest.mark.parametrize(
    "extra",
    [
        {"IRODORI_CODEC_DEVICE": "cpu"},                                 # no flag
        {"IRODORI_CODEC_DEVICE": "cuda:0", "YWK_ROCM_FP32_MODEL": "1"},  # the codec on the GPU
    ],
)
def test_fp32_model_still_dies_otherwise(monkeypatch, tmp_path, extra):
    monkeypatch.setenv("YWK_DATA_DIR", str(tmp_path))
    _env(monkeypatch, IRODORI_MODEL_DEVICE="cuda:0", IRODORI_MODEL_PRECISION="fp32", **extra)
    with pytest.raises(SystemExit):
        ywk_server.apply_variant_defaults()


def test_fp32_codec_on_the_gpu_dies_even_with_the_flag(monkeypatch, tmp_path):
    monkeypatch.setenv("YWK_DATA_DIR", str(tmp_path))
    _env(monkeypatch, IRODORI_MODEL_DEVICE="cuda:0", IRODORI_CODEC_DEVICE="cuda:0",
         IRODORI_CODEC_PRECISION="fp32", YWK_ROCM_FP32_MODEL="1")
    with pytest.raises(SystemExit):
        ywk_server.apply_variant_defaults()

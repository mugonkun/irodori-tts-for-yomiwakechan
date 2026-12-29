# first-run-notices.md — はじめの準備でこのパソコンに入る、ほかの方が作った物の一覧と、各ライセンスの所在

> **この檔は配布物に入れる**（`decisions.md` 46）。アプリは、はじめの準備のダウンロードを
> **始める前に**この内容を表示して同意を取る＝**表示する檔が、ダウンロードの前に手元に無ければならない**。
> wheel・モデルの重みなど、ほかの方が作った物の大部分は、このアプリには入っていない（`decisions.md` 8）。
> **入っている物は次の 4 つ**＝⑴ Irodori-TTS と Irodori-TTS-Server のプログラムの写し（MIT・一部を変更・
> `licenses/irodori-tts/`・`licenses/irodori-tts-server/`）、⑵ .NET の実行時の部品（MIT・`licenses/dotnet/`）、
> ⑶ 音を鳴らす部品 NAudio 2.2.1（MIT の宣言・© Mark Heath 2023。許諾の全文は、まだ添えていない＝
> `licenses/dotnet/README.md` §3）、⑷ 動かし方「CPU（高速）」が使う `irodori-cpu.exe`（§E-1）。
> ⑴⑵⑷ の許諾文は `licenses/` に添えている。
>
> **この一覧は、選べる動かし方の全部を並べている**。実際に入るのは、選んだ動かし方の分だけである
> （§A＝共通の物と RTX（CUDA）・CPU、§B＝Radeon（ROCm）、§E＝CPU（高速）。量は §D）。
>
> **出典**＝`research/lab/notes/22-runtime-license.md`（A1〜A15 の一覧と逐語）・
> `research/lab/notes/09-license-chain.md` §3（周辺ライブラリのライセンス名）。
> 取得日時＝日付を添えていない項目は **2026-09-04 03:08〜03:15 JST**。後から足した項目は、それぞれに日付を書いた。
> **注記**＝A1〜A15 の逐語は、上のノートの本文からの引用である。**原文そのものは各 URL から取り直すこと**。
>
> **法解釈は断定しない**（`decisions.md` 22）。読みが割れる点は §C に並べた。

---

## A. はじめの準備で入る物（共通の物と、RTX（CUDA）・CPU）

| # | 何が入るか | ライセンス | 許諾文の所在 | 種別 | 備考 |
|---|---|---|---|---|---|
| A1 | **埋め込み Python 3.12.10**（`python-3.12.10-embed-amd64.zip`・11,133,606 B・35 エントリ・展開後 22,501,299 B・sha256 `4acbed6dd1c744b0376e3b1cf57ce906f9dc9e95e68824584c8099a63025a3c3`） | **PSF License Agreement** | **zip の中に `LICENSE.txt`（36,874 B・702 行）が入っている**＝展開先にそのまま残す | zip 内 | 改変したら差分の要約を添える（PSF §3）。この zip は `vcruntime140.dll`（120,400 B）と `vcruntime140_1.dll`（49,776 B）を同梱するが **`msvcp140.dll` は無い**（A7 の根拠） |
| A2 | **torch**（cu130／cu126 の wheel） | **BSD-3-Clause 本文＋多数の著作権表示**（実体＝wheel 内 `dist-info/licenses/LICENSE` 3,548 B）。`METADATA` の宣言は `License-Expression: Apache-2.0 AND Apache-2.0 WITH LLVM-exception AND BSD-2-Clause AND BSD-3-Clause AND BSL-1.0 AND MIT` | **wheel の中**＝展開先の `torch-*.dist-info/licenses/` をそのまま残す | wheel 内 | 逐語（BSD-3 の再頒布条項）＝「Redistributions in binary form must reproduce the above copyright notice, this list of conditions and the following disclaimer in the documentation and/or other materials provided with the distribution.」 |
| A3 | torch の `third_party/` **93 檔** | 各種（`METADATA` の `License-File:` 94 件と 1 対 1） | **wheel の中**（`dist-info/licenses/third_party/`） | wheel 内 | ディレクトリ構造ごと残す。`llvm-openmp/LICENSE.txt`（17,315 B）＝`torch/lib/libiomp5md.dll` の分もここに含まれる |
| A4 | **NVIDIA CUDA の再頒布 DLL**（torch が同梱＝`cudart64_13.dll`・`cublas64_13.dll`・`cublasLt64_13.dll`・`cufft64_12.dll`・`cufftw64_12.dll`・`cusparse64_12.dll`・`cusolver64_12.dll`・`cusolverMg64_12.dll`・`curand64_10.dll`・`nvrtc64_130_0.dll`・`nvrtc64_130_0.alt.dll`・`nvrtc-builtins64_130.dll`・`nvJitLink_130_0.dll`・`cupti64_2025.3.0.dll`・`nvToolsExt64_1.dll`） | **NVIDIA CUDA Toolkit EULA**（独自 EULA・`LicenseRef-NVIDIA-Proprietary`） | **wheel に入っていない＝外部取得**＝`https://docs.nvidia.com/cuda/eula/index.html` | **外部取得** | **重要**＝PyTorch はライセンス面を肩代わりしていない。wheel の `License-Expression` にも 94 件の `License-File:` にも **NVIDIA 系は 1 件も無い**（NVIDIA 由来は `cudnn_frontend`（MIT・ヘッダのみ）と `NVTX`（Apache-2.0 WITH LLVM-exception）の 2 件だけ）。§2.6 Attachment A に上記 DLL が明記されている |
| A5 | **cuDNN の DLL**（`cudnn64_9.dll`・`cudnn_adv64_9.dll`・`cudnn_cnn64_9.dll`・`cudnn_engines_precompiled64_9.dll`・`cudnn_engines_runtime_compiled64_9.dll`・`cudnn_engines_tensor_ir64_9.dll`・`cudnn_ext64_9.dll`・`cudnn_graph64_9.dll`・`cudnn_heuristic64_9.dll`・`cudnn_ops64_9.dll` の 10 個） | **NVIDIA SDK SLA ＋ cuDNN Supplement**（v. February 22, 2022） | **外部取得**＝`https://docs.nvidia.com/deeplearning/cudnn/latest/reference/eula.html` | **外部取得** | **CUDA EULA 全文に `cudnn` の語は 0 件**＝CUDA EULA 1 枚では cuDNN を配れない。cuDNN SLA §2 の逐語＝「The following portions of the SDK are distributable under the Agreement: the runtime files .so and .dll.」 |
| A6 | **MSVC 再頒布**（`vc_redist.x64.exe` ≈25 MB・`msvcp140.dll` を入れるため） | **Microsoft Software License Terms（Visual Studio）の "Distributable Code" 節＋REDIST リスト** | **外部取得**＝`https://learn.microsoft.com/en-us/cpp/windows/redistributing-visual-cpp-files`／`https://learn.microsoft.com/en-us/visualstudio/releases/2022/redistribution` | **外部取得** | **必要な理由（実測）**＝`torch/lib/c10.dll` の PE インポートテーブルに `MSVCP140.dll`・`VCRUNTIME140.dll`・`VCRUNTIME140_1.dll`。埋め込み Python は後ろ 2 つしか持たない。**改変しない**こと。逐語＝「Distribution of the Visual C++ Runtime Redistributable package, merge modules, and individual binaries is limited to licensed Visual Studio users and is subject to Microsoft Software License Terms.」 |
| A7 | **libsndfile**（`soundfile` wheel が同梱する `_soundfile_data/libsndfile_x64.dll` 2,364,416 B） | **LGPL-2.1** | **wheel の中**＝`_soundfile_data/COPYING`（26,518 B・LGPL-2.1 全文）と `licensing/license_notes.md`（2,631 B）。**ソースの所在**＝`https://github.com/libsndfile/libsndfile`（リリース tarball＝`https://github.com/libsndfile/libsndfile/releases`） | wheel 内 | **「本ソフトウェアは libsndfile（LGPL-2.1）を使用しています」の目立つ通知が要る**（LGPL §6）＝本檔と `README.md` §4 に書いた。`license_notes.md` が同梱メディアライブラリ（libFLAC BSD-3／**libmp3lame LGPL-2+**／**libmpg123 LGPL-2.1**／libogg・libopus・libvorbis BSD-3）の著作権とソース URL を既に列挙している |
| A8 | **libsndfile のソース入手手段**（LGPL-2.1 §6 の a〜e のいずれか 1 つ） | — | **ソースの所在**＝`https://github.com/libsndfile/libsndfile`（公式リポジトリ）・リリース tarball の頁＝`https://github.com/libsndfile/libsndfile/releases` | **所在は記載済み・手段は未定** | 所在 URL の記載は `decisions.md` 28 が求めたもの。c)「3 年間有効な書面の申し出」か d)「配布ページに libsndfile のソースを並べる」が現実的。**a〜e のどれで満たすかはここでは断定しない**（`research/lab/notes/22` 未確認 5・§C 2） |
| A9 | **soundfile 本体** | **BSD-3-Clause**（`Copyright (c) 2013, Bastian Bechtold`） | **wheel の中**＝`dist-info/LICENSE`（1,512 B） | wheel 内 | `soundfile` は Irodori-TTS の 4 箇所で import＝**落とせない**（`codec.py:273`・`inference_runtime.py:1519,1537`・`irodori_openai_tts/audio.py:9`） |
| A10 | **transformers・sentencepiece・tokenizers・huggingface-hub・safetensors** | **Apache-2.0** | **外部取得**＝`https://www.apache.org/licenses/LICENSE-2.0.txt`（11,358 B）を 1 部。各 wheel 内の LICENSE でも可 | wheel 内／外部取得 | §4(a)「a copy of this License」で足りる。**§4(d)（NOTICE）が発動するのは onnx だけ**で、transformers／sentencepiece／tokenizers は repo 直下に NOTICE が無い（実測） |
| A11 | **その他の純 Python 依存**（fastapi MIT・uvicorn BSD-3・pydantic 等） | 各 wheel の宣言どおり | **wheel の中**（`dist-info/`） | wheel 内 | 取得の一覧（`ledger/runtime-*.json`）の各項目に `license`・`license_url` 欄を持つ＝そこが正本 |
| A12 | **`silentcipher` パッケージ**（pin `d46d7d0893a583d8968ab3a6626e2289faec9152`） | **MIT**（`Copyright (c) 2024 Sony Research Inc.`） | **本リポジトリに同梱済み**＝`licenses/silentcipher/LICENSE` | 同梱 | このパッケージはこのアプリには入っておらず、はじめの準備で入る。2026-12-25（v2.1.2）から読み上げに透かしを掛けていないので、**透かしのモデルの重み（`sony/silentcipher`）はダウンロードしない** |
| A13 | **`dacvae` パッケージ**（`facebookresearch/dacvae`・commit 固定 zip） | **Apache-2.0** | **本リポジトリに同梱済み**＝`licenses/dacvae/LICENSE` | 同梱 | **wheel／sdist には LICENSE が入らない**（`setup.py:28` の `license_files=("LICENSE.txt",)` が実体の檔名 `LICENSE` と食い違う＝`research/lab/notes/16` (g) で実証）＝**GitHub から取って添えるしかない** |
| A14 | **`torch/lib/zlibwapi.dll`**（0.1 MiB） | **未特定** | **無し** | **未特定** | torch の `third_party/` に zlib 単体の LICENSE が無い。NVIDIA が cuDNN 用に配っていた zlibwapi と同名だが**裏が取れていない**（`research/lab/notes/22` 未確認 2）。**解消するか、対象 DLL を外せるか検分する**＝`docs/acceptance.md` §3 の 1 |
| A15 | **`torch/lib/nvperf_host.dll`**（26.5 MiB）・**`nvrtc64_130_0.alt.dll`**（86.8 MiB） | **未確認** | — | **未確認** | CUDA EULA 全文を `nvperf` で検索して **0 件**。`.alt` が Attachment A の "certain variations of these files that have version number or architecture specific information embedded in the file name" に当たるかは読めない（同 未確認 1・3）。**削れるかは未検証** |
| A16 | **モデルの重み 2 件**（`Aratako/Irodori-TTS-v4.1-Small` 3,071,026,631 B・`Aratako/Semantic-DACVAE-Japanese-32dim` 429,626,712 B＝合計 約 3.5 GB）。「CPU（高速）」ではこの 2 件は使わず、§E-2 の 1 件を使う | **2 件とも MIT 宣言**（モデルのカードの記載） | **本リポジトリに同梱済み**＝`licenses/irodori-tts-v4.1-small/LICENSE.md`・`licenses/semantic-dacvae-japanese-32dim/LICENSE.md` | 同梱（自作 2） | Irodori-TTS のカードには、許諾のほかに **使い方の制限（Ethical Restrictions）4 条**が書かれている＝全文は `licenses/irodori-tts-v4.1-small/LICENSE.md` §3（§E-2 に要点） |

| A17 | **soxr / libsoxr**（`soxr` wheel・`soxr-1.1.0-cp312-abi3-win_amd64.whl` 174,357 B。ネイティブ実体は**独立 DLL ではなく** `site-packages/soxr/soxr_ext.pyd` 354,304 B に組み込まれている） | **LGPL-2.1-or-later**（wheel 自身の宣言＝`soxr-1.1.0.dist-info/METADATA`:6 `License-Expression: LGPL-2.1-or-later`） | **wheel の中**＝`soxr-1.1.0.dist-info/licenses/` の `COPYING.LGPL`・`LICENSE-libsoxr.txt`・`LICENSE-PFFFT.txt`・`LICENSE.txt`。**ソースの所在**＝`https://github.com/dofuuz/python-soxr`（libsoxr 本体＝`https://sourceforge.net/projects/soxr/`） | wheel 内 | **copyleft の 2 件目**。`librosa` が引く再標本化ライブラリで、取得の一覧（`ledger/runtime-*.json`）の、「CPU（高速）」以外のすべての動かし方に載る。§C 2 は **libsndfile と soxr の両方**に掛かる。※ 実体が別 DLL でなく `.pyd` に入っている点だけが libsndfile と形が違う（**これは観測事実であり、義務の読みではない**） |
| A18 | **MPL-2.0 の純 Python 2 件**＝`certifi`（`METADATA` `License: MPL-2.0`・`dist-info/licenses/LICENSE`）・`tqdm`（`License: MPL-2.0 AND MIT`・`dist-info/licenses/LICENCE`） | **MPL-2.0**（tqdm は MPL-2.0 AND MIT） | **wheel の中**（`dist-info/licenses/`）。ソースの所在＝`https://github.com/certifi/python-certifi`・`https://github.com/tqdm/tqdm` | wheel 内 | 改変せずそのまま入れる（MPL §3.2 の「改変した檔」に当たる物が無い）。**どう読むかは書かない**＝観測した宣言と所在だけを記す |
| A19 | **動かし方「CPU」の torch／torchaudio wheel が同梱するネイティブ物**（`torch-2.10.0+cpu-cp312-cp312-win_amd64.whl` 113,671,330 B・`torchaudio-2.10.0+cpu-cp312-cp312-win_amd64.whl` 473,210 B） | **torch＝BSD-3-Clause 宣言**（`METADATA` の `License:` 欄）／**同梱物の一部は未特定**（下記） | **wheel の中**＝`torch-2.10.0+cpu.dist-info/LICENSE`（544,779 B）と `.../NOTICE`（24,088 B）。`METADATA` の `License-File:` は **`LICENSE` と `NOTICE` の 2 件だけ**（cu 版の 94 件のような一覧は無い）。torchaudio は `torchaudio-2.10.0+cpu.dist-info/licenses/LICENSE`（1,363 B・`License-File: LICENSE` 1 件） | wheel 内 | **観測日 2026-09-05・wheel を開いて読んだ事実のみ**。⑴ `dist-info/LICENSE` は `third_party/` 33 件を連結しており、その中に **`ideep/mkl-dnn`＝oneDNN（Apache-2.0・`Copyright 2016-2023 Intel Corporation`）**がある。**Intel MKL の許諾文は入っていない**。⑵ `torch/lib/libiomp5md.dll`（1,614,192 B）と `torch/lib/libiompstubs5md.dll`（43,888 B）が wheel に入っているが、**同梱の LICENSE は OpenMP 系の項目を 1 つも名乗っていない＝この 2 つの DLL のライセンスは未特定**（A3 が cu 版について記す `llvm-openmp/LICENSE.txt` に当たる檔が CPU 用の wheel には無い）。⑶ CPU 用の wheel に **NVIDIA 系の DLL は無い**。⑷ torchaudio は `torchaudio/lib/_torchaudio.pyd`・`libtorchaudio.pyd` だけで**独立した DLL を持たない**（cu130 の torchaudio も同じ＝`.pyd` 4 件のみで CUDA DLL は torch 側にある・2026-09-05 実測）。**未特定は未特定のまま書く**（`decisions.md` 22） |

**この表に無いもの**＝`onnx` の NOTICE（A13 相当）は **ONNX を配らないので非該当**。
DirectML は **⒝案（ONNX Runtime＋DirectML EP）を採らないので非該当**。

---

## B. Radeon（ROCm）で追加で入る物

> 出典＝`ledger/runtime-rocm-gfx1151.json`（2026-09-05 に生成）と、**その一覧が指す
> wheel／sdist を実際に開いて読んだ事実**（2026-09-05）。ほかの Radeon の世代の分は、下の B9〜B17 に並べた（2026-12-24）。
> **AMD の索引 `https://stable.repo.amd.com/rocm/whl-next/` は hash を公開していない**
> （href に `#sha256=` 断片が無く、PEP 691 の JSON を要求しても `text/html` が返る）。
> だから取得の一覧の sha256 は **落とした檔から `build/make-ledger.ps1` が計算した値**であり、
> `size` は HEAD の `Content-Length` と突合済み（手打ちは 0 件）。
> gfx1151 の AMD 由来 8 件の合計＝**1,367,591,795 B（約 1.37 GB）**。他の 99 件は CPU 用と**同じ item
> （sha256 一致）**で、生成器が `ledger/runtime-cpu.json` と 1 件ずつ突合している（不一致なら
> 一覧を書かずに止まる）＝だから下表は **§A の上に積まれる差分だけ**を書く。

| # | 何が入るか（取得先はすべて AMD の索引） | ライセンス | 許諾文の所在 | 備考（すべて 2026-09-05 に wheel／sdist を開いて読んだ観測） |
|---|---|---|---|---|
| B1 | **`rocm-sdk-core` 10.0.0**（`rocm_sdk_core-10.0.0-py3-none-win_amd64.whl`・**758,050,981 B**・627 エントリ・展開後 ≈ 2.1 GB） | **wheel からは特定できない** | **未特定** | `dist-info/METADATA` は **59 B・4 行**（`Metadata-Version` / `Name` / `Version` と空行）で **`License` 欄も `License-Expression` 欄も `License-File` 欄も `Classifier: License ::` も 1 つも無い**。wheel 内の license 檔は `_rocm_sdk_core/share/doc/amd_comgr/LICENSE.txt`（15,289 B・Apache License v2.0 with LLVM Exceptions）と `_rocm_sdk_core/share/doc/hipcc/LICENSE.txt`（1,098 B）の **2 件だけ**。参考＝GitHub `ROCm/ROCm` は MIT（`spdx_id`）だが、**それが wheel のバイナリにも及ぶかは未確認**（`research/lab/notes/22` 表 7・未確認 6） |
| B2 | **`rocm-sdk-libraries` 10.0.0**（`rocm_sdk_libraries-10.0.0-py3-none-win_amd64.whl`・**116,831,755 B**・57 エントリ・展開後 ≈ 1.1 GB） | **未特定** | **無し** | `METADATA` は **64 B・4 行**。**wheel の中に LICENSE／COPYING／NOTICE に当たる檔が 1 件も無い**（B1 と違い `amd_comgr` の分すら無い） |
| B3 | **`rocm-sdk-device-gfx1151` 10.0.0**（`rocm_sdk_device_gfx1151-10.0.0-py3-none-win_amd64.whl`・**139,346,623 B**・260 エントリ） | **未特定** | **無し** | `METADATA` は **134 B・6 行**（`Requires-Dist: rocm-sdk-libraries==10.0.0` を含む）。license 檔 0 件。gfx1151 専用のカーネル像 |
| B4 | **`amd-torch-device-gfx1151` 2.13.0+rocm10.0.0**（**50,010,016 B**・**5 エントリ**） | **未特定** | **無し** | `METADATA` は **220 B・7 行**。中身は実質 1 檔＝`torch/.kpack/torch_gfx1151.kpack`（50,247,134 B）。license 檔 0 件 |
| B5 | **`amd-torch-device-gfx115x` 2.13.0+rocm10.0.0**（**187,800,925 B**・12 エントリ） | **未特定** | **無し** | `METADATA` は **171 B・6 行**。中身は `torch/lib/aotriton.images/amd-gfx115x/...`（flash attention のカーネル像）。**`torch[device-gfx1151]` は 1151 と 115x の両方を引く**（torch の `METADATA` の `Provides-Extra: device-gfx1151` に `Requires-Dist` が 2 行並ぶ）ので片方だけでは成立しない。license 檔 0 件 |
| B6 | **`rocm` 10.0.0**（**sdist** `rocm-10.0.0.tar.gz`・**24,780 B**） | **未特定**（宣言無し） | **無し**（下記は観測だけ） | `PKG-INFO` に `License` 欄は無い。ただし `src/rocm_sdk/__init__.py` の 2 行目が `# SPDX-License-Identifier: MIT`（1 行目は `# Copyright Advanced Micro Devices, Inc.`）。**これはソースのヘッダの観測であって、B1〜B5 のバイナリに及ぶ読みではない**。純 Python（`src/rocm_sdk` の 1 パッケージ）で、**実行時に必須**＝`torch/__init__.py` が `torch._rocm_init` を import し、それが `rocm_sdk.initialize_process(preload_shortnames=[amd_comgr, amdhip64, hiprtc, hipblas, ...], check_version='10.0.0')` を呼ぶ |
| B7 | **`torch` 2.13.0+rocm10.0.0**（**113,440,240 B**・12,256 エントリ） | **`License-Expression: Apache-2.0 AND Apache-2.0 WITH LLVM-exception AND BSD-2-Clause AND BSD-3-Clause AND BSL-1.0 AND MIT`**（`METADATA` 44,299 B・841 行） | **wheel の中**＝`torch-2.13.0+rocm10.0.0.dist-info/licenses/` に **107 檔**（`License-File:` も 107 件で 1 対 1）。展開先にそのまま残す | `torch/lib` の DLL は **14 件**（`c10_hip.dll`・`torch_hip.dll`・`aotriton_v2.dll`・`libomp140.x86_64.dll`・`liblzma.dll`・`uv.dll` 他）。⑴ **CPU 用の wheel（§A の A19 ⑵）と違い OpenMP の分は名乗っている**＝107 件に `third_party/llvm-openmp/LICENSE.txt` がある。⑵ 一方 **`liblzma.dll`（xz）と `aotriton_v2.dll` に当たる `License-File` は 107 件中 0 件＝未特定**。⑶ **`miopen`・`rocm` を名に含む `License-File` も 0 件**＝ROCm ランタイムの許諾は torch 側では名乗られておらず、実体は B1〜B3 に入っている（未特定）。⑷ **NVIDIA 系の DLL は 0 件** |
| B8 | **`torchaudio` 2.11.0.2+rocm10.0.0**（**2,086,475 B**・86 エントリ） | **`Classifier: License :: OSI Approved :: BSD License`**（`License-Expression` 欄も `License` 欄も無し） | **wheel の中**＝`torchaudio-2.11.0.2+rocm10.0.0.dist-info/licenses/LICENSE`（1,363 B・`License-File:` 1 件） | ネイティブは `torchaudio/lib/*.pyd` だけで、**ROCm の DLL を同梱しない**（CPU 用・CUDA 用と同じ形） |

**ほかの Radeon の世代で入る物**（試作・2026-12-24 に取得）。B1・B2・B6・B7・B8 は gfx1151 と同じ檔で、
B3〜B5 の代わりに、GPU の世代に合った下の wheel が入る。取得先は同じ AMD の索引である。
**下の wheel はどれも `METADATA` に `License` 欄も `License-Expression` 欄も license の Classifier も無い＝ライセンスは未特定**
（B3〜B5 と同じ）。バージョンは `rocm-sdk-device-*` が 10.0.0、`amd-torch-device-*` が 2.13.0+rocm10.0.0。

| # | 世代 | 入る物（バイト） |
|---|---|---|
| B9 | gfx1100（RX 7000 系） | `rocm-sdk-device-gfx1100` 189,830,160・`amd-torch-device-gfx1100` 50,516,560・`amd-torch-device-gfx110x` 243,089,283 |
| B10 | gfx1101（RX 7000 系） | `rocm-sdk-device-gfx1101` 185,030,273・`amd-torch-device-gfx1101` 50,457,380・`amd-torch-device-gfx110x`（B9 と同じ檔） |
| B11 | gfx1102（RX 7000 系） | `rocm-sdk-device-gfx1102` 183,114,327・`amd-torch-device-gfx1102` 50,636,095・`amd-torch-device-gfx110x`（B9 と同じ檔） |
| B12 | gfx1200（RX 9000 系） | `rocm-sdk-device-gfx1200` 377,648,520・`amd-torch-device-gfx1200` 51,105,374・`amd-torch-device-gfx12-0` 157,950,130 |
| B13 | gfx1201（RX 9000 系） | `rocm-sdk-device-gfx1201` 312,303,802・`amd-torch-device-gfx1201` 51,122,789・`amd-torch-device-gfx12-0`（B12 と同じ檔） |
| B14 | gfx1030（RX 6000 系） | `rocm-sdk-device-gfx1030` 52,153,384・`amd-torch-device-gfx1030` 44,713,113 |
| B15 | gfx1031（RX 6000 系） | `rocm-sdk-device-gfx1031` 52,179,193・`amd-torch-device-gfx1031` 44,814,139 |
| B16 | gfx1032（RX 6000 系） | `rocm-sdk-device-gfx1032` 52,182,885・`amd-torch-device-gfx1032` 44,814,505 |
| B17 | gfx1010（RX 5700 系） | `rocm-sdk-device-gfx1010` 47,525,108・`amd-torch-device-gfx1010` 44,673,978 |

**取らない物**＝`rocm-bootstrap`。torch の `METADATA` は `Requires-Dist: rocm-bootstrap` を（extra の
条件無しで）名乗るので uv は解いてしまうが、**合成の経路に import が 0 件**（torch の `.py` に
`rocm_bootstrap` の参照は無い）で、実体は AMD の gfx 自動判定（`clinfo` の包み）である。
**このアプリは自動判定をこの部品に頼らない**（どれで動かすかはアプリが決めて渡す）ので、取得の一覧に入れていない
＝`ledger/README.md` § 4-6。落とさなくても torch が読み込めることは
`build/assemble-runtime.ps1 -ExpectGpu` の import の検査で確かめた。

**B1〜B6 と B9〜B17 が未特定であることを、ダウンロードの前に明示する**。
この未特定は推測ではなく、**wheel を開いて見た結果、そこに名乗りが無かったという事実**である
（`decisions.md` 22）。

---

## C. 読みを断定していない 2 点

1. **「licensed Visual Studio users」に Visual Studio Community 2022 の利用者が含まれるか**（A6）。
   Microsoft Software License Terms 本文（`https://visualstudio.microsoft.com/license-terms/`）の
   "Distributable Code" 節と Community 版の利用資格条項の読み。**本文は取得していない**
   （`research/lab/notes/22` 未確認 4）。
2. **LGPL-2.1 §6 の a〜e のどれで libsndfile と soxr／libsoxr の義務を満たすか**（A8・A17）。
   §6 b) の「(1) uses at run time a copy of the library already present on the user's computer system」は、
   DLL を一緒に取得させる本方式には当たらない読みが自然＝c) か d) が安全、という材料までが調査の範囲。
   **どれを採るかは法解釈**（同 未確認 5）。**ソースの所在 URL は A7・A8・A17 に載せた**
   （`decisions.md` 28 が求めたのはこの記載であり、手段の選択ではない）。
   なお **soxr は実体が独立 DLL でなく `soxr/soxr_ext.pyd` に組み込まれている**＝libsndfile と形が違う
   （**観測事実**。§6 の当てはめが変わるかどうかは断定しない）。

---

## D. まとめ（はじめの準備で入る物と、その量）

このアプリは、はじめの準備のときに次の物をインターネットからダウンロードして、このパソコンに入れる。
量は動かし方で変わる（取得の一覧 `ledger/*.json` の大きさの合計・2026-12-29）。

| 動かし方 | ダウンロードの合計 | 内訳 |
|---|---|---|
| RTX（CUDA） | **約 5.6 GB**（古いドライバー用の一式では 約 6.3 GB） | 動かすための一式＋声のデータ 約 3.5 GB |
| Radeon（ROCm） | **約 4.8〜5.3 GB**（GPU の世代で変わる） | 同上 |
| CPU | **約 3.8 GB** | 同上 |
| CPU（高速） | **約 1.8 GB**（1,788,256,872 B） | 動かすための一式 約 0.03 GB＋声のデータ 約 1.76 GB |

- Python 3.12.10（Python Software Foundation・PSF License）
- PyTorch（BSD-3-Clause ほか）と、RTX（CUDA）ではそれが同梱する NVIDIA CUDA／cuDNN のライブラリ
  （NVIDIA CUDA Toolkit EULA・cuDNN SLA）、Radeon（ROCm）では AMD の ROCm の部品（§B・多くは未特定）
- Microsoft Visual C++ 再頒布可能パッケージ（Microsoft Software License Terms）
- libsndfile と libsoxr（いずれも **LGPL 系**）ほかの音声ライブラリ
- Irodori-TTS のモデルの重み（MIT 宣言）・コーデックの重み（MIT 宣言）
- その他の Python ライブラリ（Apache-2.0・MIT・BSD 系ほか）

「CPU（高速）」では、このうち PyTorch・Microsoft Visual C++ 再頒布可能パッケージ・libsoxr は入らない。
入る物は §E に並べた。

ダウンロード元は、それぞれの提供元が公開している場所（python.org・PyPI・PyTorch・GitHub・AMD・Microsoft・
Hugging Face）である。ダウンロードした檔は、あらかじめ控えてある照合値（sha256。Hugging Face の小さい檔は
git のハッシュ）で確かめる。

**この檔そのものは配布物に入る**（冒頭の宣言・`licenses/README.md` §1 の該当行・`decisions.md` 46）。
許諾文の一覧は `licenses/README.md` に在る。

---

## E. CPU（高速）で使う物（2026-12-29 に追加）

GPU を使わずに読み上げる動かし方。プログラムはこのアプリに入っていて（E-1）、声のデータ（E-2）と
小さい Python の一式（E-3）を、はじめの準備でダウンロードする。

### E-1. このアプリに入っている実行ファイル `irodori-cpu.exe`

| 何 | ライセンス | 許諾文の所在 | 備考 |
|---|---|---|---|
| **irodori-cpu** v0.2.1（`https://github.com/nyosegawa/irodori-cpu`・`Copyright 2026 Sakasegawa`） | **Apache-2.0** | `licenses/irodori-cpu/LICENSE`（原文） | **元のソースを変更して**、このアプリのために Windows 用に組んだ物。元の作者が配っている物ではない。変更した檔の一覧＝`licenses/irodori-cpu/CHANGES.md`。元のソースに NOTICE は無い |
| 組み立てに使った **llvm-mingw**（20261215）の実行時の部品＝libc++・libunwind・compiler-rt | **Apache-2.0 WITH LLVM-exception** ほか（原文のとおり） | `licenses/llvm-mingw/LICENSE.TXT`（原文） | exe の中に入っている |
| 同じく **mingw-w64** の実行時の部品 | 原文のとおり（複数の許諾文の集まり） | `licenses/llvm-mingw/COPYING.MinGW-w64-runtime.txt`（原文） | exe の中に入っている。`licenses/llvm-mingw/COPYING.winpthreads.txt` は、同じ道具に含まれる winpthreads の許諾文 |

### E-2. 声のデータ（モデルの重み 1 件）

`sakasegawa/Irodori-TTS-v5-Small-PDD-4step-GGUF` の `Irodori-TTS-1.3B-PDD-4step-v5-Q8_0.gguf`
（1,759,757,216 B・Hugging Face から直接ダウンロードする）。この 1 檔に、次の物が入っている。

| 中身 | 公開元 | ライセンス（カードの記載） |
|---|---|---|
| 変換した檔そのもの | `sakasegawa/Irodori-TTS-v5-Small-PDD-4step-GGUF` | MIT（`LICENSE-MIT` と `LICENSE-APACHE-2.0` を添えている） |
| 4 ステップに蒸留したモデル | `dena-ai/Irodori-TTS-v5-Small-PDD-4step` | MIT |
| その元のモデル | `Aratako/Irodori-TTS-v5-Small` | MIT |
| コーデック | `Aratako/Semantic-DACVAE-Japanese-32dim` | MIT |
| 蒸留した復号器 | `dena-ai/Semantic-DACVAE-Japanese-32dim-Distilled-Decoder` | MIT。LICENSE に、`facebook/dacvae-watermarked`（Apache-2.0）に由来する旨と **Apache License 2.0 の全文**を含む |

許諾文と、各カードの逐語・取得元・日付＝`licenses/irodori-tts-v5-small-pdd/`
（`LICENSE`・`LICENSE.distilled-decoder.txt`・`LICENSE.md`）。

**使い方の制限**＝元のモデルのカードは、許諾のほかに次の 4 条を書いている（見出しと要点。英語の全文は
`licenses/irodori-tts-v5-small-pdd/LICENSE.md` §2。A16 の Irodori-TTS v4.1 のカードの 4 条と同じ文である）。

1. **No Impersonation**＝本人の明示の同意なしに、個人（声優・著名人など）の声をまねたり複製したりするために使わない。
2. **No Misinformation**＝人を欺く、または誤った情報を広めるための偽の音声を作らない。
3. **Voice Generation Disclaimer**＝参照する音声を使わずに作った声が、偶然に実在の人の声に似ることがある。
4. **Liability Disclaimer**＝開発者は誤用の責任を負わない。作った物の使い方が法令に従うことは、使う人の責任である。

DeNA の 2 つのカードも「Prohibited uses」として、法令や他人の権利を侵す使い方をしないこと、
元のモデルの制限も当てはまることを書いている（同 §3・§4）。

### E-3. Python の一式

- 埋め込み Python 3.12.10（A1）と、Python の wheel 21 件（合計 17,366,050 B）。
  一覧と、それぞれの `license`・`license_url`＝`ledger/runtime-cpu-fast.json`。許諾文は wheel の中に在る。
- 21 件はどれも、動かし方「CPU」に入る物と**同じ檔**である（PyTorch・CUDA・ROCm の部品は入らない）。
- `soundfile` が **libsndfile（LGPL-2.1）** を同梱する＝A7・A8・A9 がそのまま当てはまる。
  soxr（A17）・certifi と tqdm（A18）は入らない。

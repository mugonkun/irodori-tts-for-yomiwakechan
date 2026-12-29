# Irodori-TTS v5-Small PDD 4 ステップ（「CPU（高速）」の声のデータ）— MIT ほか

動かし方「CPU（高速）」が使う**モデルの檔 1 つ**と、その中に入っている物の、公開元が書いているとおりの記録。
**事実と逐語だけを記す**（許諾の結論を推測で断定しない＝`decisions.md` 22）。取得日はすべて **2026-12-29**。

対象＝`https://huggingface.co/sakasegawa/Irodori-TTS-v5-Small-PDD-4step-GGUF`
（revision `555e378bc9b97d75ea17888bfc2c03dcd256d479`・`Irodori-TTS-1.3B-PDD-4step-v5-Q8_0.gguf` 1,759,757,216 B・
sha256 `33b87bec3b9bcc7d777b7ecdaebd2b987584883098e119949f9aaf40cb3ad25d`＝`ledger/models-v5.json`）。
配布物には**同梱しない**（はじめの準備で Hugging Face から直接取る＝`decisions.md` 8）。

この場所の檔：

| 檔 | 何 | 入手元 | sha256 / バイト |
|---|---|---|---|
| `LICENSE` | モデルの MIT 全文（**原文**・`Copyright (c) 2026 Aratako`） | `https://huggingface.co/dena-ai/Irodori-TTS-v5-Small-PDD-4step/raw/a18e2a2f21398e3b870af86110804d551a6d216c/LICENSE` | `dfd47cc99fd79cced8e0cab04ed81f70b3d4f2f475a75746b341671bd3991c00` / 1,064 B |
| `LICENSE.distilled-decoder.txt` | 復号器の LICENSE 全文（**原文**・MIT ＋ `facebook/dacvae-watermarked` 由来の旨の一文 ＋ Apache-2.0 全文） | `https://huggingface.co/dena-ai/Semantic-DACVAE-Japanese-32dim-Distilled-Decoder/raw/6f0939ff6f9b87319d0d813390e1b08f8cdf64b1/LICENSE` | `33e2d2f3688dda4065c6fc025713b854d228d9ca0d3d6030a60d426d48458b39` / 12,728 B |
| `LICENSE.md` | この記録 | 自作（引用は逐語） | — |

---

## 1. 檔の中に何が入っているか（GGUF のカードの記載）

| 中身 | 元のリポ（revision） | カードの `license` | LICENSE 檔 |
|---|---|---|---|
| 変換した檔そのもの（speech.cpp の形式・Q8_0） | `sakasegawa/Irodori-TTS-v5-Small-PDD-4step-GGUF`（`555e378b…`） | `mit` | `LICENSE-MIT` 1,064 B（この場所の `LICENSE` と**バイト同一**）・`LICENSE-APACHE-2.0` 11,358 B（`licenses/dacvae/LICENSE` と**バイト同一**＝sha256 `cfc7749b…`）。`LICENSE` という名の檔は無い（HTTP 404） |
| モデル（4 ステップに蒸留した物） | `dena-ai/Irodori-TTS-v5-Small-PDD-4step`（`a18e2a2f21398e3b870af86110804d551a6d216c`） | `mit` | 在る（この場所の `LICENSE`） |
| 蒸留の元のモデル | `Aratako/Irodori-TTS-v5-Small`（取得時の head `041d283300abd513046421c706165700e0b2c1dd`） | `mit` | **無し**（HTTP 404） |
| コーデック | `Aratako/Semantic-DACVAE-Japanese-32dim`（`47376ee24834d7a05a48ebabfe3cde29b3c5e214`） | `mit` | **無し**（HTTP 404） |
| 蒸留した復号器 2 つ（`w768-48k`・`w384-48k`） | `dena-ai/Semantic-DACVAE-Japanese-32dim-Distilled-Decoder`（`6f0939ff6f9b87319d0d813390e1b08f8cdf64b1`） | `mit` | 在る（この場所の `LICENSE.distilled-decoder.txt`） |

- コーデックの revision は、v4.1 の動かし方が使う `ledger/models.json` の pin と**同じ**。
- 著作権表示として公開元が書いているのは、上の LICENSE 檔 2 つとも `Copyright (c) 2026 Aratako` の 1 行だけである
  （DeNA・sakasegawa を名乗る著作権表示の行は、どの LICENSE 檔にも無い）。
- 文章とキャプションの符号器の元＝`sbintuitions/modernbert-ja-310m`。DeNA のカードの表は MIT と書く。
  同リポの `LICENSE`（1,070 B・sha256 `284353c80e0d52c06e97af62fd40e4dd1d253fa28f5d1e756121ea1d5d441509`）の
  表示は `Copyright (c) 2025 SB Intuitions`。

---

## 2. 元のモデルのカード（逐語）

`Aratako/Irodori-TTS-v5-Small` の `README.md`:211-225
（`https://huggingface.co/Aratako/Irodori-TTS-v5-Small/raw/041d283300abd513046421c706165700e0b2c1dd/README.md`・24,314 B・
sha256 `f1eda1c73812d5116e28f0fc3d8ef7a52a64c9d6d931cb8a3919e8b74dbd69d4`）。訳は添えない。

> ## 📜 License & Ethical Restrictions
>
> ### License
>
> This model is released under **[MIT](https://choosealicense.com/licenses/mit/)**.
>
> ### Ethical Restrictions
>
> In addition to the license terms, the following ethical restrictions apply:
>
> 1.  **No Impersonation:** Do not use this model to clone or impersonate the voice of any individual (e.g., voice actors, celebrities, public figures) without their explicit consent.
> 2.  **No Misinformation:** Do not use this model to generate deepfakes or synthetic speech intended to mislead others or spread misinformation.
> 3.  **Voice Generation Disclaimer:** When generating speech purely from text or captions without using reference audio, it is possible that the generated voice may coincidentally resemble that of a real person. This is strictly a probabilistic artifact within the latent space. The model was not trained with the intent of reproducing specific individuals.
> 4.  **Liability Disclaimer:** The developers assume no liability for any misuse of this model. Users are solely responsible for ensuring their use of the generated content complies with applicable laws and regulations in their jurisdiction.

観測した事実＝この 4 条は、v4.1-Small のカードの 4 条（`licenses/irodori-tts-v4.1-small/LICENSE.md` §3）と 1 字も違わない。

---

## 3. 4 ステップに蒸留したモデルのカード（逐語）

`dena-ai/Irodori-TTS-v5-Small-PDD-4step` の `README.md`:135-145
（`https://huggingface.co/dena-ai/Irodori-TTS-v5-Small-PDD-4step/raw/a18e2a2f21398e3b870af86110804d551a6d216c/README.md`・7,760 B・
sha256 `704aba19c23b9d799de8ddaf8fb3c171c114373c07c385c375a22a8b013bfa22`）。

> ## Prohibited uses
>
> Do not use this model in ways that violate laws or the rights of others. The ethical restrictions of the original model also apply:
>
> - Do not clone or impersonate the voice of any individual without their explicit consent
> - Do not generate deepfakes or synthetic speech intended to mislead others or spread misinformation
>
> ## License
>
> [MIT License](https://opensource.org/license/mit), the same as the original model. The full text is available in the LICENSE file in this repository. This model is a modified version of [Aratako/Irodori-TTS-v5-Small](https://huggingface.co/Aratako/Irodori-TTS-v5-Small) by Aratako: its DiT was distilled from the original weights, and the other weights are included unchanged.

---

## 4. 蒸留した復号器のカード（逐語）

`dena-ai/Semantic-DACVAE-Japanese-32dim-Distilled-Decoder` の `README.md`:185-195
（`https://huggingface.co/dena-ai/Semantic-DACVAE-Japanese-32dim-Distilled-Decoder/raw/6f0939ff6f9b87319d0d813390e1b08f8cdf64b1/README.md`・8,719 B・
sha256 `0280369e862bfe86ca48f5b84e875177900a8d6e2b60b97bd919d12932169288`）。

> ## Prohibited uses
>
> Do not use these decoders in ways that violate laws or the rights of others. When used with Irodori-TTS, its ethical restrictions also apply:
>
> - Do not clone or impersonate the voice of any individual without their explicit consent
> - Do not generate deepfakes or synthetic speech intended to mislead others or spread misinformation
>
> ## License
>
> [MIT License](https://opensource.org/license/mit), the same as the original codec. The full text is in LICENSE in this repository. These decoders are modified versions of the decoder from [Aratako/Semantic-DACVAE-Japanese-32dim](https://huggingface.co/Aratako/Semantic-DACVAE-Japanese-32dim) by Aratako: they were initialized from its weights with channels removed and then distilled from it. The original codec is in turn derived from [facebook/dacvae-watermarked](https://huggingface.co/facebook/dacvae-watermarked), which is licensed under [Apache-2.0](https://www.apache.org/licenses/LICENSE-2.0), so LICENSE also contains the full text of the Apache License 2.0.

---

## 5. コーデックのカード（逐語）

`Aratako/Semantic-DACVAE-Japanese-32dim` の `README.md`:24-29
（`https://huggingface.co/Aratako/Semantic-DACVAE-Japanese-32dim/raw/47376ee24834d7a05a48ebabfe3cde29b3c5e214/README.md`・5,128 B・
sha256 `105a6541b90e1c7817f2c5012f431ad107fed066aaa35d5b501c6d09d31f99ec`）。

> * **Base Model:** Derived from [Semantic-DACVAE-Japanese](https://huggingface.co/Aratako/Semantic-DACVAE-Japanese) (originally [facebook/dacvae-watermarked](https://huggingface.co/facebook/dacvae-watermarked)).
> * **Enhancements:**
>   * Integrated WavLM semantic distillation.
>   * Latent dimension reduced to 32 (down from 128).
> * **Training Data:** Fine-tuned explicitly on Japanese speech datasets.
> * **License:** MIT

元をたどった `facebook/dacvae-watermarked` の許諾の書かれ方は `licenses/README.md` §4 に記録がある。

---

## 6. 変換した檔のカード（逐語）

`sakasegawa/Irodori-TTS-v5-Small-PDD-4step-GGUF` の `README.md`:156-177
（`https://huggingface.co/sakasegawa/Irodori-TTS-v5-Small-PDD-4step-GGUF/raw/555e378bc9b97d75ea17888bfc2c03dcd256d479/README.md`・12,483 B・
sha256 `ab2e2f355504344f2c480b1d48c13ab94d7f9e2959ed939f7572a4d7152bfa27`）。

> ## License and ethical restrictions
>
> Irodori-TTS-v5-Small-PDD-4step is DeNA's distillation of Aratako's Irodori-TTS v5-Small, and the distilled decoders
> are DeNA's distillation of Aratako's codec decoder, all released under the MIT License ([LICENSE-MIT](LICENSE-MIT)).
> DeNA's cards ask not to use them in ways that violate laws or the rights of others, and carry on the ethical
> restrictions of the original model's card:
>
> 1. **No Impersonation:** Do not use this model to clone or impersonate the voice of any individual (e.g., voice actors,
>    celebrities, public figures) without their explicit consent.
> 2. **No Misinformation:** Do not use this model to generate deepfakes or synthetic speech intended to mislead others or
>    spread misinformation.
> 3. **Voice Generation Disclaimer:** When generating speech without using reference audio, it is possible that the
>    generated voice may coincidentally resemble that of a real person. This is strictly a probabilistic artifact within
>    the latent space. The model was not trained with the intent of reproducing specific individuals.
> 4. **Liability Disclaimer:** The developers assume no liability for any misuse of this model. Users are solely
>    responsible for ensuring their use of the generated content complies with applicable laws and regulations in their
>    jurisdiction.
>
> Semantic-DACVAE-Japanese-32dim is Aratako's, MIT on its model card. It is fine-tuned from Meta's
> [facebook/dacvae-watermarked](https://huggingface.co/facebook/dacvae-watermarked), which is under the Apache
> License 2.0 ([LICENSE-APACHE-2.0](LICENSE-APACHE-2.0)). The SAM License that a sentence of that card's text names was
> corrected to Apache-2.0 in [facebookresearch/dacvae](https://github.com/facebookresearch/dacvae) on 2025-12-19.

---

## 7. 観測された事実（解釈ではない）

- 5 つのカードとも、メタデータの `license` は `mit`。`commercial`／`redistribut` の語は、どのカードにも 1 語も無い。
- `prohibit` の語は DeNA の 2 つのカードの見出し `Prohibited uses` にだけ在る。
- `LICENSE.distilled-decoder.txt` には Apache License 2.0 の全文が含まれ、変換した檔のリポにも `LICENSE-APACHE-2.0` が在る。
- 行番号・バイト数・sha256 は、2026-12-29 に `curl -sSL` で取った raw 檔を数えた値。

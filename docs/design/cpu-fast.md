# CPU（高速）の設計 — irodori-cpu（Irodori-TTS v5 PDD 4 ステップ）を動かし方に足す

2026-12-29。枝 `feat/cpu-fast`。v2 の追加（v3 ではない）。この文書は実装の拠り所で、司令官の裁定と、
司令塔（irodori-tts 席）が選んだ既定を分けて書く。**「既定」と書いた所は司令官の確認がまだの物**である。

## 0. なぜ

- GPU の無い人・GPU で問題が出た人が、配信で使える速さで読み上げられるようにする。
- この PC（Ryzen AI Max+ 395）の実測（2026-12-29）＝CPU だけ・PDD 4 ステップ・int8・最速の復号器で、
  16 スレッド 41 倍／8 スレッド 43 倍／4 スレッド 21〜33 倍／2 スレッド 19 倍。短い文 0.07 秒・長い文 0.25 秒・
  メインメモリ 0.8 GB・読み込み 0.4 秒。AVX2 だけに絞ると 4 スレッド 9.7 倍（長い文 1.2 秒）。
  いまのアプリ（Radeon 8060S・ROCm）は同じ文で 1.2 秒／2.4 秒。

## 1. 司令官の裁定（2026-12-29・逐語）

1. 「本体から見て、今まで通りAPIで動けばよい。」
2. 「絵文字をタグに置き換える。」
3. 「キャプションは従来型の1本と v5型の新2本立てで受け付け。」
4. 「v4モデルで動作中にv5型で要求が来た場合はバインドする」
5. 「本体へモデル系統を返すパスを用意。v4 or v5」
6. 「GPUの無い人向け、GPUで問題があった人向け。」

同日・設計を見たあとの追加の裁定（逐語）：

7. 「実行ファイルを配布物に入れてよい」＝自分たちでビルドした irodori-cpu（Apache-2.0）をセットアップに同梱する
   （裁定 8「第三者バイナリ不同梱」の例外。前例＝裁定 51 の .NET ランタイム）。
8. 「GPU のある PC でも、設定の一覧に「CPU（高速）」を出してよい」＝憲章 §7（GPU が在れば CPU を出さない）を、
   `cpu-fast` について改める。従来の `cpu` の扱いは今のまま。
9. 「v2.n.0 nを上げる」＝この追加の版は **v2.2.0**。
10. 「従来のキャプションと新しい 2 本を同時に送られたとき。v4系統の時は従来を　v5系統の時は新しい型を」
    ＝`caption` と 2 本立てが同時に来たら、**v4 では `caption` を使い 2 本立ては使わない／v5 では 2 本立てを使い
    `caption` は使わない**。エラーにはしない（本体は系統を知らなくても両方を送っておける）。
11. 「CPUを選べる版ではないのね」（v2.2.0 をこの PC に入れて見たあと）→ 席が「使う GPU」の一覧に行を足す案を出し →
    「足してください」＝「使う GPU」の一覧の末尾に「CPU（高速）」を 1 行足す（作りは §7・`decisions.md` 173-4）。

## 2. 全体の形

```
ランチャ ──起こす──▶ python.exe -m ywk_server（torch 無しの小さい一式）
                         │  YWK_VARIANT=cpu-fast のとき、上流を読む前に ywk_cpu_backend.install() を呼ぶ
                         ▼
                   irodori-cpu.exe worker <gguf> …（子・JSON Lines・1 本ずつ）
```

- **読み上げ側は 1 プロセス・1 つの `ywk_server.py` のまま**。動かし方が `cpu-fast` のときだけ、上流（torch）の
  代わりを差し込む。検査・既定の声・辞書・絵文字の前処理・SSE・エラーの形は、いまのコードをそのまま通る。
- 子（irodori-cpu）は「偽の runtime」として見せる（`tests/conftest.py` の `FakeRuntimeManager` と同じ形）。
- 動かし方の名＝**`cpu-fast`**（`YWK_VARIANT` と `/ywk/status.variant` にそのまま出る）。

## 3. ランチャ → 読み上げ側の環境変数（`cpu-fast` のときだけ）

| 名 | 意味 | 無いとき |
|---|---|---|
| `YWK_CPU_FAST_EXE` | irodori-cpu の実行ファイルの絶対パス | 終了コード 2・1 行 |
| `YWK_CPU_FAST_MODEL` | `.gguf` の絶対パス | 終了コード 2・1 行 |
| `YWK_CPU_FAST_THREADS` | 使うスレッド数（1 以上） | `min(8, max(2, os.cpu_count() // 2))` |
| `YWK_CPU_FAST_DECODER` | `original`／`w768-48k`／`w384-48k` | `w768-48k`（既定・聴いてから見直す） |

`IRODORI_MODEL_DEVICE`／`IRODORI_CODEC_DEVICE` は `cpu`。精度の環境変数は載せない（子は int8 固定）。

## 4. 本体との契約に足す物（`schema: 1` のまま・足すだけ）

### 4-1 モデルの系統（裁定 5）

- `GET /ywk/status` と `GET /params` の両方に `"model": {"family": "v4" | "v5", "name": "<配布元の名>"}`。
- **設定から決める**（読み込み前でも正しい）。欄が無い＝v4（v2.1.4 以前）。知らない値＝v4 として扱う、と契約に書く。
- v4＝`Aratako/Irodori-TTS-v4.1-Small`、v5＝`dena-ai/Irodori-TTS-v5-Small-PDD-4step`。

### 4-2 キャプション（裁定 3・4）

- 欄を 2 つ足す：`irodori.voice_caption`（声の指定）・`irodori.instructions`（話し方）。文字列・2048 字まで・
  `""`／空白／`null` は未設定。上の階層に書いても通る（既存の仕組み）。`exposed_to_ywk: false`。
- `/params.rules.captions = {"single":"caption","pair":["voice_caption","instructions"],"when_both":{"v4":"single","v5":"pair"}}`。
  この欄が在る＝2 本立てを受け付ける版、という合図にもなる。
- **`caption` と 2 本立てを同時に送った**（裁定 10）→ 200。v4 は `caption` だけを使う（束ねない）。v5 は 2 本立てだけを使う。
  使わなかった側の欄の名は `X-Ywk-Ignored` に出す。**`ywk_caption_and_pair` というエラーは作らない。**
  「同時」の判定は、未設定の形（`""`・空白・`null`）を落とした後で行う。下の表は、片方の型だけが来たときの扱い。

| 来た物 | v4 で動作中 | v5・声「デフォルト」（参照なし） | v5・参照音声の声 |
|---|---|---|---|
| `caption` だけ | 今までどおり | **両方の枠に同じ文**（既定・聴いてから見直す） | `instructions` へ |
| `voice_caption` だけ | → `caption` | → `voice_caption` | 捨てて 200・`X-Ywk-Ignored` に名を出す（既定） |
| `instructions` だけ | → `caption` | → `instructions` | → `instructions` |
| 2 本とも | **つないで `caption`**（声→話し方の順・前が句点類で終わらなければ「。」を挟む） | 2 本とも | `instructions` だけ |

- v5 のキャプションは 1 本 256 トークンまで。子が `out_of_range` を返したら、短くして 1 回だけ撃ち直す。

### 4-3 v5 で効かない欄

- 上流の 44 欄は**全部受け取り、型と範囲は今までどおり検査し、子へは送らない**（400 にしない）。
- `/params.irodori` の各行に `"effective": true|false`（無い＝true）。v5 で効かない行は false。行は消さない。
  `exposed_to_ywk` の 10 個はそのまま。`num_steps.default` は 40 のまま（4 と名乗らない）。
- `ref_wav`・`ref_latent`・`ref_embed`・`ref_wavs`・`ref_latents`・`lora_adapter` を v5 で送られたら
  400 `ywk_unsupported_on_model`（違う声で読むより断る。本体は送らない）。
- 応答ヘッダ `X-Ywk-Ignored: <名>,<名>`＝受け取ったが効かなかった欄（送られた物だけ）。

### 4-4 v4 は 200 なのに子が断る入力の吸収

| 入力 | 手当て |
|---|---|
| seed が 2^53 以上 | `seed & (2^53-1)` にたたみ、たたんだ値を `X-Irodori-Seed` に返す |
| キャプションが 256 トークン超 | 短くして 1 回撃ち直す |
| 速さ≠1 で 0.5 秒未満／60 秒超 | 短すぎ→`seconds: 0.5` で速さ無しに撃ち直す。長すぎ→文を分ける |
| `seconds` | 速さで割ってから 0.5〜60 に丸める。`seconds` が在れば `duration_scale` は送らない |
| `trim_tail: false`（＝`keep_tail`）と `tail_*` | `keep_tail` のときは `tail_*` を送らない。しきい値 0 は極小の正の値へ |
| 「デフォルト」の声で長い文 | 読み上げ側で分けてつなぐ。**seed を 1 つに決めて全部の切れ端に同じ値**を渡す（声を揃える） |
| 子のエラー | `invalid_argument`・`out_of_range`・`unsupported` → 400、`internal`・子の死 → 500（数える） |

### 4-5 絵文字（裁定 2）と括弧

順序（v5 のときだけ 5 と 7 が入る）：
1. 空白だけの検査 → 2. 辞書 → 3. `ywk_emoji.filter_text`（今のまま）→ 4. 4096 字に切る →
5. **括弧の無害化** → 6. 「読む物が在るか」の判定と文の切り分け（**タグを足す前の文で**）→
7. **切れ端ごとに** `emit_tags`（絵文字 45 種 → 英語のタグ）→ 子へ。

- タグは**英語・小文字**（日本語のタグは効かない）。気持ちの絵文字は**その文の頭**へ移す。音と間は絵文字の位置に置く。
- 対応表と文の区切りの規則は `server/ywk_emoji_tags.py` の表が正（初版は下調べの案どおり）。
- **絵文字だけのコメント**＝v5 では無音 200（既定。タグだけの文がどう鳴るかを誰も聴いていないため。
  定数 `TAG_ONLY_SPEAKS` で切り替えられるようにする）。
- **気持ちの持ち越しを切る**＝前の文に気持ちのタグが付き、次の文に付かないときは `[casual, conversational]` を置く
  （定数 `RESET_TAG`。聴いてから見直す）。
- **視聴者が打った括弧は無害化する**（v5 だけ）：全角・小字形を半角へ → 7 種の範囲タグの綴りは消す →
  `[`→`（`・`]`→`）` → 残った `<` `>` は消す。辞書の読みにタグは書けない（既定）。
- `X-Ywk-Emoji-Removed` は「消した数」のまま（タグに置き換えた分は数えない）。v5 では、対応 45 種のうち
  **タグにならずに消えた物**（📢・1 文に入り切らなかった分・無音になった文の絵文字）も数える。
- `/params.rules.emoji` に、v5 では `passthrough: []`・`mapped_to_tags: [タグになる 44 種]`・`removed: [消すだけの物＝📢]` を出す。
- **長い文の切り分け**＝v5 では、絵文字の持ち主を決めるのと同じ文の境で読み上げ側が切る（絵文字が隣の文へ行かない。
  絵文字の付いた文は読点では切らない。絵文字の無い文は上流と同じく読点でも切る）。

## 5. 読み上げ側の実装の割り付け

| 檔 | 中身 |
|---|---|
| `server/ywk_params.py` | 2 欄・`effective`・`rules.captions`・`rules.emoji`・`model`・系統の決め方 |
| `server/ywk_server.py` | 上流を読む前の切り替え・キャプションの束ね・`/ywk/status` と `/params` の `model`・torch 無しでも落ちない |
| `server/ywk_cpu_backend.py`（新） | torch と上流 runtime の代わり・子の起動と見張り・要求の写し替え・声ファイルの控え・PCM→wav |
| `server/ywk_emoji_tags.py`（新） | 括弧の無害化・絵文字→タグ（純関数・入出力なし） |

- 子は 1 本ずつ（`--parallel 1`）。stderr は別スレッドで読み捨てずにログへ。子が死んだら起こし直して 1 回だけ撃ち直す。
  `runtime.loaded` は true のまま保ち、失敗は合成の失敗として数える（`runtime.error` に載せるとランチャが「起動失敗」と読む）。
- **声**＝参照音声（wav 以外は wav に直す）から `irodori-cpu voice --model <gguf>` で声ファイルを作り、
  `<data>\voices\v5\<ASCII の語幹>-<指紋>.voice.gguf` に控える。子には ASCII の名で `--add-voice` し、id との対応は読み上げ側が持つ。
  声が増えたら、子に `add_voice` で足す（自前ビルドの直し。受け付けない子なら起こし直す＝0.4 秒）。声が消えた・変わったら
  子を起こし直す。壊れた声ファイル 1 つで子が起きないときは、それを外して起こす。
- `/ywk/status`＝`device.actual: "cpu"`・`precision: "int8"`・`torch.*` は null・`pid` は python の pid。
- ランチャが読むログの行（`runtime loaded in`・`ywk_server: device actual=`）は今までどおり出す。
- 事前計算（参照潜在）は `cpu-fast` では「要らない」と答える。暖機は短い 1 文を捨て撃ち。

## 6. irodori-cpu の Windows 用ビルド

- 元＝nyosegawa/irodori-cpu v0.2.1（Apache-2.0）。公式は Windows 非対応なので、移植は自分たちで持つ。
- 直し＝`patches/irodori-cpu/`（**`patches/` 直下には置かない**）。コンパイラ＝llvm-mingw 20261215（ucrt・x86_64）。
- 配る前に要る手当て：
  1. UTF-8 のマニフェスト（`activeCodePage`）＝日本語などのパスと引数。
  2. **AVX-512 の無い CPU で落ちない組み方**＝基準の部品を先に、命令セット別の部品を後に、明示の順でリンクする。
     検査＝命令セット別の命令が基準側の関数に紛れていないことを逆アセンブルで確かめる台本。
  3. デバッグ情報を外す。変えた檔に「変更した」旨を書く（Apache-2.0 §4）。
- 出力＝`build/out/cpu-fast/irodori-cpu.exe`（git には入れない）。台本＝`build/build-irodori-cpu.ps1`。

## 7. ランチャ

- 動かし方 `cpu-fast` を足す。**`IsCpu` は「CPU で動く」**（`cpu` と `cpu-fast`）に広げ、`IsCpuFast`・`UsesTorch`・
  `ModelFamily` を足す。表示＝短い名「CPU（高速）」・長い名「CPU（高速・GPU を使いません）」（既定）。
- 従来の `cpu`（とても遅い）は残す。一覧では `cpu-fast` を `cpu` の前に置く。
- **選べる条件**＝`ledger/runtime-cpu-fast.json` と `ledger/models-v5.json` が在り、実行ファイルが在ること。
  実行ファイルの場所＝`<アプリ>\cpu-fast\irodori-cpu.exe`（開発用の上書き＝環境変数 `YWK_LAUNCHER_CPU_FAST_EXE`）。
- GPU の無い PC へのおすすめ＝`cpu-fast` が選べて、CPU が AVX2 を持つなら `cpu-fast`、でなければ従来どおり。
- 声のデータ＝動かし方ごとの台帳（`models.json`＝v4／`models-v5.json`＝v5）。v5 は C# の取得器で 1 檔だけ落とす。
- **「使う GPU」の欄は、窓の本体のメモリのゲージのすぐ上に在る**（裁定 174・v2.2.1 から。v2.2.0 では「設定」のタブのいちばん上）。どのタブでも見える。
- **CPU で動いている間（`cpu-fast` と `cpu`）は、GPU メモリのゲージの場所にメインメモリのゲージを出す**（裁定 174）＝全体・使用中・
  このアプリの読み上げ側（python とその子の irodori-cpu の合計）。GPU のことは尋ねない。
- **「使う GPU」の一覧の末尾に「CPU（高速）」を 1 行出す**（裁定 11・`cpu-fast` が選べるときだけ＝`AppPaths.CanOfferCpuFast()`）。
  - 選んで〔切り替える〕を押すと、GPU の切り替えと同じ流れで `cpu-fast` へ移る（止める → 設定を保存 → 起こす）。
    一式か v5 の声のデータが無ければ、一式の無い GPU を選んだときと同じく「はじめの準備」を `cpu-fast` で開く。
  - `cpu-fast` で動いている間は、この行が「いま使っている物」。GPU の行を選べば戻る。
  - 従来の `cpu` は一覧に出さない（「設定 › 詳細 › 動かし方」にだけ在る）。
  - 制御の口は変えない＝`GET /ywk/gpus` に CPU の行は出ず、`POST /ywk/gpu/select` も受けない。CPU で動いている間の
    `/ywk/control` の `gpu.current` は `null` のまま。この行は画面だけの物。

## 8. 配る形

- python の一式＝`ledger/runtime-cpu-fast.json`（torch 無し・約 30 MB）。声のデータ＝`ledger/models-v5.json`（1.76 GB・Hugging Face）。
- **実行ファイルはセットアップに同梱する**（裁定 7）。置き場＝`{app}\cpu-fast\irodori-cpu.exe`。アプリの樹
  （`build/out/app`）の外で組み、インストーラの台本に名指しで 1 行足す。門を 1 つ足す（在る・版・sha256・
  読み込む DLL・命令セットの検査）。署名はしない（裁定 146／150 のまま）。
- はじめの準備のお知らせ文（`licenses/first-run-notices.md`）は、全文の sha256 が同意の記録。文面を変えたので、
  **次に「はじめの準備」を開いた人**（新しく入れた人・動かし方を替えて準備し直す人）に、もう一度表示される。
  アプリの更新だけでは開かない（準備が済んでいれば突き合わせない）。

## 9. 司令官に確かめる点

1. ~~実行ファイルを配布物に入れてよいか~~ → 裁定 7 で可。
2. `caption` 1 本を v5・参照なしで両方の枠に入れる既定でよいか（聴いて決める）。
3. 絵文字だけのコメントを v5 で無音にする既定でよいか。
4. 復号器の既定（`w768-48k`）。
5. 視聴者の括弧の無害化と、辞書にタグを書けない既定でよいか。
6. ~~GPU の在る PC でも設定の一覧に「CPU（高速）」を出してよいか~~ → 裁定 8 で可。
7. ~~版の番号~~ → 裁定 9 で v2.2.0。

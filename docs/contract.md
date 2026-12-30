# contract.md — 配布版 irodori-TTS が本体（読み分けちゃん2）に約束する HTTP 契約

> **本檔は「本体が写す一枚」**＝本体リポの `docs/engine-adapters-overview-map.md` §9 と同じ書式で書き、
> 本体のアダプタ便（便 F）はここから写す。**正典は `decisions.md`**（配布版側）と本体の `decisions.md`
> （本体側）であり、両者が食い違ったらそれぞれの正典が正で本書が誤り＝直すべきは本書である。
> **書式の規律**（本体 `docs/operations.md` §3 に倣う）＝上流の檔:行は書く（腐りの検知点）が、配布版の
> 実装の行番号は書かない。記述には**契約テストの題目**を添える（契約が変わればテストごと書き換わる）。
>
> 依拠＝設計書 `docs/design/ben-a-skeleton-and-build.md`（便 A）／上流 pin＝`Irodori-TTS` `8224daf`・
> `Irodori-TTS-Server` `841fb7c`／事実の出典＝`research/`（調査便の写し）。
> **`schema: 1`**。この番号が上がるときは⑻の手順を踏む。

---

## ⑴ 接続

**`http://127.0.0.1:18088` の 1 本だけ。`localhost` の名前指定は禁止・api_key は無い。**

- **ポート 18088**（`decisions.md` 2）。既存の Irodori-TTS-Server 直結経路（8088）とは**別個体**で、
  同時に動かしてよい。本体の 9 番目のアダプタ（`irodori`・8088 固定＝`IrodoriConstants.cs:35`）は
  そのままで、配布版は**10 番目のエンジン**として別に建つ。
- **`localhost` を使わない**＝サーバは IPv4 でのみ待ち受け、`localhost` 名指定は IPv6 を先に試すため
  **毎要求 +1.2〜2.0 秒**の実測がある（本体 §9 の既知事実）。**必ず `127.0.0.1`**。
- **bind は `127.0.0.1` 固定**（ループバック限定）。外から触れないので **api_key を持たない**
  （`decisions.md` 2）。本体は `Authorization` ヘッダを付けない。**付けても無視される**。
- サーバを起こすのも後始末も**配布版のランチャ**（`decisions.md` 6→**124 で常駐はやめた**＝ランチャの窓を閉じるとアプリが終わり、子のサーバもツリー kill される）。**本体の一括起動は引数なしで `IrodoriTtsYwk.Launcher.exe` を起こしてよい**（`decisions.md` 103＝従来型 TTS と同じ扱い・`LaunchKind.ExePath`＝起こせば窓が出たまま残り、閉じるのは利用者である）。本体はサーバのプロセスを持たない。見つからなければ理由つき失敗で、
  他エンジンの読み上げは無傷（本体 §0-3 の掟 1・掟 2）。

題目＝`接続先は127_0_0_1の18088でありlocalhost名は使わない`／`Authorizationヘッダを付けない`。

---

## ⑵ 発見

**`GET /health` 200 → `GET /ywk/status` → `GET /params` → `GET /v1/audio/voices`（表示名と理由が要るなら `GET /ywk/voices`）の 4 段。
タイムアウト 5 秒・ready 待ち 120 秒・合成の可否は `runtime.loaded` で判る。**

> **ポート先行（裁定 105）＝`/health` 200 は「起きている」であって「使える」ではない。**
> 配布版は `preload=false` を焼き、**bind してから裏でモデルを載せる**（`ywk_lifespan` が
> 読込の糸を 1 本起こす）。⇒ **`/health` 200 は wrapper の起動から 3〜4 秒で返り**（torch の import の後に bind＝実測 3.3〜3.6 s。ランチャの exe から数えると**約 9 s**＝起こす前の門〔torch の検査・GPU の列挙〕が 5〜6 s・実測 8.9 s＝`decisions.md` 106）、
> `runtime.loaded=true` はその 20〜70 秒後に来る（Radeon 実測 34.5 s・3090 20〜28 s）。
> 4 段の発見は `/health` 200 の直後から全部通るが、**合成を撃ってよいのは
> `runtime.loaded=true` を見てから**である（撃っても待たされるだけで 200 は返る＝下の註）。

| 段 | 口 | 何を得るか | 失敗時 |
|---|---|---|---|
| 1 | `GET /health` | 生きているか。**モデル未読込でも 200**（裁定 105 のポート先行では**これが正常形**＝wrapper の起動から 3〜4 秒で 200・exe からは約 9 s・`runtime.loaded=false`） | 到達不能＝エンジン未起動として理由つき失敗 |
| 2 | `GET /ywk/status` | 配布版か否か・版・上流 pin・**実 device**・話者件数・**モデルの系統**（`model.family`＝⑹ 6-2・v2.2.0）（⑹） | 404 なら**上流の素の Server**（＝8088 経路の個体）＝配布版として扱わない |
| 3 | `GET /params` | パラメータ一覧（⑸）。**モデル未読込でも 200・≤ 100 ms**。`model` は段 2 と同じ物が載る（v2.2.0） | 404 なら同上 |
| 4 | `GET /v1/audio/voices`（表示名と理由が要るなら **`GET /ywk/voices` でもよい**＝本体はこちらを叩く・裁定 104） | 話者一覧（⑷） | 500 は「台帳が壊れている」＝配布版では**返さない**（⑷ の約束） |

- **`/health` の body は上流のままで、解釈しない**（欄は上流のまま）。ただし配布版は
  **`/health` の絶対パスも `<path>` に畳む**＝上流はここに `settings.voices_dir` と
  HF スナップショットの実パス（＝OS の利用者名）をそのまま載せる（`app.py:167-193`）ので、
  200 でも本体・ランチャのログに実パスが乗らないようにしてある。`model.model_device` は
  `settings.model_device` の**素の echo**（`app.py:173`）＝`auto` は `auto` のまま返り、
  **実際に載った device は `/health` からは分からない**（`research/lab/notes/14` §7）。
  実 device を知りたいときは **`/ywk/status`**（⑹）を見る。
- **`/health.voices.files` は話者数ではなく音声拡張子の檔数**（`app.py:191-195`）＝
  ここから話者数を数えると外れる。話者数は `/v1/audio/voices` か `/ywk/status.voices.count`。
- **ready 判定＝`runtime.loaded`**（`research/lab/notes/14` T-9）。**`preload=false` を焼き、
  bind の後に裏の糸が載せる**（裁定 105＝裁定 7 の `preload=true` を覆した）ので、
  **bind 直後（wrapper の起動から 3〜4 秒）から `loaded=false`・`loading=true`・`error=null` がずっと返る**のが
  正常形である（1 巡目は「preload=true なのでこの窓はほぼ観測されない」と書いていた＝逆になった）。
  **待ちは 120 秒**（CPU の埋め込み Python で読込 28 秒の実測・30 秒では足りない＝本体の
  `LaunchCompletionTimeout=120 s` は妥当）。
- **動かし方「CPU（高速）」（`variant:"cpu-fast"`・v2.2.0）では、載るまでがずっと短い**＝モデルの読込は実測 0.4〜0.5 秒
  （Ryzen AI Max+ 395 の 1 台だけ）。**判定（`runtime.loaded`）も待ちの上限 120 秒も同じ**でよい。
  はじめて起こした回は、載った後に裏で話者ごとの声ファイルを作る（⑷ 4-4 の末尾・13 名で 15〜20 秒）＝その間も合成は撃てる
  （まだ声ファイルの無い話者の 1 射目だけ、作るぶん 2 秒ほど延びる）。
- **読込に失敗した個体は死なずに理由を答える**（裁定 105 ⑴）＝`runtime` は
  `{loaded:false, loading:false, error:"<理由 1 行>"}` になり、**プロセスは生き続け・`/health` も
  `/ywk/status` も 200 のまま**である。`error` の 1 行に絶対パスは出ない（⑹ と同じ規則で `<path>` に畳む）
  ＝**裏読込の路も遅延読込の路も同じ整形を通る**。
  **ただしこれは wrapper の側の約束で、ランチャは読込に失敗した個体を落として 18088 を閉じる**（起動の途中の失敗も含めて v2.2.1 から＝
  ⑽ 10-4）＝この `error` が読めるのは短い間だけである。**理由は 18089 の `state=failed`・`preparation.failure` で読む**。
- **`error` は「載らなかった」以外を意味しない**（裁定 105 ⑵・便 G の是正）。出る三つ組は次の 3 つだけ：
  読込中 `{loaded:false, loading:true, error:null}`・成功 `{loaded:true, loading:false, error:null}`・
  失敗 `{loaded:false, loading:false, error:"<理由 1 行>"}`。
  **載っている個体の合成が 5xx で落ちても `error` には出ない**（CUDA OOM・上流の「待ち行列が一杯」503）＝
  それを載せると、受け取る側は 1 回の合成の失敗で健全な個体を永久に除外してしまう。
  失敗の後に上流が読込を遣り直している最中は `loading=true`＝そのときも `error` は `null` に畳む。
  ⇒ **本体の扱い**＝スキャンは `runtime.loaded` を 2 秒間隔で最大 120 秒見て、
  **`error` が立つか時間切れになったら理由つきで除外**する（元栓＝一括起動の完了検知は
  `/health` 200 の疎通だけで済ませてよい＝裁定 105 ⑸）。
  ⇒ **ランチャの扱い**＝`loaded=false` かつ `error` が非 null の標本で状態帯を「失敗」に落とし、
  同じ理由 1 行を出す（`docs/design/ben-d-launcher.md` §25）。
- **`loaded=false` の間の合成は上流の遅延読込に合流して待つ**（裁定 105 ⑶）＝裏の糸と
  同じ `runtime_manager.get()` を、同じ鍵の下で待つので**二重に載ることはない**。
- **`loaded=false` の間に `POST /v1/audio/speech` を撃つと、エラーにならず待たされて 200 が返る**
  （本体 §9 の既知事実）。合成期限の設計はこれを飲み込む値にすること。
- `/openapi.json`・`/docs`・`/redoc` は上流のまま 200 で出るが、**本体は使わない**。
  `/docs` は jsdelivr の CDN を引くのでオフライン機では白紙になる（`research/lab/notes/37` §1-1）。

題目＝`発見はhealthからywkstatusとparamsとvoicesの4段`／`ywkstatusが404の個体は配布版として扱わない`／
`readyはruntimeloadedで判定し待ちは120秒`。

---

## ⑶ 合成

**`POST /v1/audio/speech` の 1 発で wav が返る（OpenAI 互換）。上流と違い、配布版は
未知欄・範囲外・排他違反を 400 で弾く。**

### 3-1 body の形

```json
{"model": "irodori-tts",
 "input": "本文（1〜4096 字）",
 "voice": "話者名（/v1/audio/voices の id）",
 "response_format": "wav",
 "speed": 1.0,
 "irodori": {"caption": "演技指示", "num_steps": 40, "seed": 1234}}
```

- `model` は `"irodori-tts"` 固定（他は 400）。
- **`voice` は明示送信を推奨**するが、**省略しても 400 にならない**（`decisions.md` 45）。
  配布版は `IRODORI_DEFAULT_VOICE` に **`"デフォルト"`** を焼く（wrapper の `setdefault`）ので、
  欄を出さなければ**参照なし合成**になる＝`/params` の `request.voice.default` が名乗る値と一致する。
  上流の素の挙動（`IRODORI_DEFAULT_VOICE` 未設定で 400＝`No voice was provided and
  IRODORI_DEFAULT_VOICE is not set.`）が出るのは、**ランチャがこの env を空にしたときだけ**
  （そのときの `code` は `ywk_missing_voice`＝3-3）。参照なしは **`"デフォルト"`**（⑷）。
  上流の別名（`none`・`no_ref`・`no-ref`・`null`・`text-only`・大小無視）を送っても
  **配布版は「デフォルト」に正規化して 200 を返す**（現行アダプタの `voice:"none"` 互換＝⑼ D-4）。
- **上流の 44 欄（と配布版が足した 2 欄＝下）は `irodori` ネストに入れて送る**。優先順は **`irodori.X`（非 null）→ トップレベル
  `X` → env**（`research/lab/notes/14` T-2）＝env に焼いた既定は本体の指定に必ず負ける。
  「既定に戻す」は**欄を出さない**ことで表す（`null` を送ると負けるだけで、意味は同じ）。
- **Literal 3 欄（`t_schedule_mode`・`decode_mode`・`cfg_guidance_mode`）はネスト必須**。
  上流はトップレベル経路でこの 3 欄を**誰も検査せず素通しする**（`"zigzag"` が 200 で届く実射＝
  `research/lab/notes/37` S-2）。配布版はトップレベルにあれば 400 にする。
- `speed`（0.25〜4.0）と `irodori.duration_scale` は**別欄で、両方送ると除算で合成される**
  （`app.py:843-844`・`research/lab/notes/14` T-7）＝本体は**どちらか一方**にする。
- `irodori.seconds` を明示すると**チャンク分割が黙って無効**になり、**出力長が指定秒ちょうどになる**
  （14 字を 12 秒に間延びさせる・警告なし＝`research/lab/notes/40` §4）。本体は原則送らない。
- `caption` は**上流では空文字・空白のみが 400**。**配布版は空文字・空白のみを「未指定」として
  欄ごと畳む**（＝200・既定に戻る）。`/params` が `caption` の既定を `""` と名乗る以上、
  その値を送り返して 400 になってはならないからである（設計書 §4-2 ⑵）。`seed: ""` も同じ扱い
  （＝毎回の乱数）。現行アダプタが踏んで避けている型＝`research/lab/notes/37` §4-4。
- **キャプションは 2 つの型で受ける（v2.2.0・`docs/design/cpu-fast.md` §4-2）**＝従来の 1 本 `irodori.caption` と、
  新しい 2 本立て **`irodori.voice_caption`**（どんな声か）・**`irodori.instructions`**（どう話すか）。2 欄とも文字列・
  2048 字まで・`""`／空白のみ／`null` は「未指定」（400 にしない）＝`caption` と同じ決まり。トップレベルに書いても通る
  （優先順は他の欄と同じ）が、**ネストが正**。**どちらの系統でも、どの型でも受ける**＝行き先は 3-6 の表。
  - **両方の型を同時に送ってよい**（400 にしない）＝**v4 は `caption` を、v5 は 2 本立てを使う**。使わなかった側の欄の名は
    応答ヘッダ `X-Ywk-Ignored` に出る（3-4）。⇒ **本体は系統を知らないまま、いつも両方を送っておける**。
    「同時」は、未指定の形（`""`・空白・`null`）を落とした後で判じる。
  - **この 2 欄を受けるのは v2.2.0 から**＝それより前の個体は 400 `ywk_unknown_field` で断る。
    **受けるかどうかは `/params.rules.captions` が在るかで見る**（⑸ 5-4）＝在ると見てから送る。
- **`null` は「未指定」として扱ってよい**。上流は 44 欄のうち 3 欄
  （`ref_normalize_db`・`max_ref_seconds`・`first_sentence_chunk_min_chars`）だけを
  `_explicit_option`（`app.py:1089-1095`＝`model_fields_set` を見る）で読むので、
  **明示 `null` が env 既定に勝って `None` を運ぶ**（＝参照のラウドネス正規化が黙って切れて音が変わる）。
  配布版はこの 3 欄の明示 `null` を**欄ごと削って**から上流に渡す＝`/params.rules.null_means_unset`
  が 44 欄すべてで真になる（削る欄は `rules.null_normalized_by_wrapper` に載る）。
- **`input` の絵文字は配布版が扱う（v2.0.10・`decisions.md` 165）**＝モデル同梱の
  `EMOJI_ANNOTATIONS.md`（rev `2b28324d`）にある**対応絵文字 45 種はそのまま通す**（綴りの揺れ＝VS16 の有無・
  肌色修飾子・VS15・tag 文字は正本の綴りへ寄せる。`😮💨` のような ZWJ 欠けは補わない＝`😮` だけ残る）。
  **それ以外の絵文字列**（基底＋修飾子・ZWJ 連結・旗・tag 旗を 1 単位）と**孤立した部品**（肌色・ZWJ・
  VS15／VS16・囲み U+20E3・tag）は**取り除き、字数はそのぶん詰まる**。文字扱いもされる絵文字（© ▶ ⚠ ❤ ☺ …）も
  取り除く。上流の `normalize_text` が字に直す 22 点（‼ ⁉ ™ ℹ Ⓜ ㊗ ㊙ 🈁 🈂 🈚 🈯 🈲〜🈺 🉐 🉑）と `♥`→`♡` は
  配布版が先に字へ畳む（＝読みは今までどおり）。`❗❕`→`!`・`❓❔`→`?`・キーキャップ `1️⃣`→`1`。
  **取り除いて読む字（文字・数字・対応絵文字）が残らなければ、上流を呼ばず 200 の無音 wav を返す**（3-3）＝
  `「🎉」` のように上流の正規化で空になる形や、`！` `。` だけが残る形も同じ（上流が 80 字ごとに切る塊の
  単位でも同じ扱い＝空になる塊だけ落とす）。`caption` は対象外。要求 JSON の形・`error.code` の表・期限・
  本体の分岐は変わらない（本体の改修は不要）。任意の応答ヘッダ＝`X-Ywk-Emoji-Removed`（取り除いた数）・
  `X-Ywk-Silent: 1`（無音を返した印）＝本体は読まなくてよい。取り除いた物はランチャのログに 1 行
  （`emoji filtered: removed=🎉x3 … chars=12->8`＝本文は書かない）。調査＝`research/report/emoji-survey-2026-10-12.md`。
  - **v5 で動いているとき（v2.2.0）は、最後の一手が違う**＝v5 は絵文字を学んでいないので、残った 45 種を**英語の指示
    （タグ）に置き換えて**から読ませる（表と規則は 3-6）。ここまでの扱い（綴り寄せ・取り除き・字への畳み・4096 の切り）は同じ。
    **違う答えになるのは 1 つ**＝**絵文字だけの本文は、v4 では音が出て、v5 では 200 の無音**（仮の既定＝3-6）。
- **配布版の辞書（v2.0.11・`decisions.md` 166）**＝`<データ樹>\dictionary.json`（ランチャの「辞書」タブが書く・
  `{"schema":1,"entries":[{"from":"🎉","to":"ぱちぱち"}]}`）の対応表を、**絵文字の扱いより前に** `input` へ掛ける
  （上から順・Ordinal・部分一致・すべての一致・`from` が空の行は無視・`to` が空なら読まない＝本体の辞書と同じ作法。
  正規表現・繰り返し圧縮・アクセントは無い）。順序＝**本体の辞書 → 配布版の辞書 → 絵文字**。`caption` には掛けない。
  檔が無ければ空・壊れていれば空（`/ywk/status.dictionary.error` に 1 行）＝読み上げは止めない。要求ごとに檔の
  大きさと更新時刻を見るので、書き換えは次の要求から効く。ログ＝置き換えた要求にだけ 1 行
  `dictionary applied: hits=N chars=A->B`（From・To・本文は書かない）。本体はこの辞書を叩かない（HTTP の口は無い）。
  **辞書の `to` に v5 のタグは書けない**（v2.2.0・仮の既定）＝辞書は括弧の無害化（3-6）より前に掛かるので、`[pause]` と
  書いても `（pause）` という字になって読まれる。

### 3-2 検査（配布版が足す＝上流には無い）

| # | 検査 | 結果 |
|---|---|---|
| 1 | 未知欄（トップレベル・`irodori` ネストの両方） | **400** `ywk_unknown_field` |
| 2 | 範囲外（`/params` の min/max と同じ表を使う） | **400** `ywk_out_of_range` |
| 3 | Literal 3 欄がトップレベルにある | **400**（ネストで送れ） |
| 4 | `voice` と `irodori.no_ref` の同時指定 | **400** `ywk_voice_and_no_ref`（⑷ の排他） |
| 4b | `voice` と参照 5 欄（`ref_wav`・`ref_wavs`・`ref_latent`・`ref_latents`・`ref_embed`）の同時指定 | **400** `ywk_voice_and_reference`（⑷ の排他・上流は voice を黙って捨てる） |
| 5 | `response_format` が `wav` 以外 | **400** `ywk_unsupported_response_format`（mp3 などへ直す ffmpeg を同梱していない） |
| 6 | **v5 で動いているときだけ**＝参照を直に指す 5 欄（`ref_wav`・`ref_wavs`・`ref_latent`・`ref_latents`・`ref_embed`）と `lora_adapter`（v2.2.0） | **400** `ywk_unsupported_on_model`（使えないまま読むと**違う声**になるため。4b より先に見る） |

**上流は⑴〜⑶を黙って通す**（`extra="allow"`・範囲検査ゼロ・`num_steps:-5` も `cfg_scale_text:999`
も 200＝`research/lab/notes/37` S-1／S-5／S-6）。**綴り違いが「無音の別の音」になる沈黙**は、
この 5 検査で塞がる。

**受けるが効かない欄は 400 にしない（v5・v2.2.0）**＝`num_steps`・`cfg_scale_*` など、v5 に無い仕組みの欄は、
**型と範囲は上の表のとおり検査した上で**使わずに捨て、名前を `X-Ywk-Ignored` に出す（3-4・一覧は 3-6）。
だから今の本体が送る body は v5 でもそのまま 200 になる。**範囲外は v5 でも 400**。

**書き換え（400 にしない・v2.0.10）**＝上の検査を通った後、`input` の絵文字を 3-1 の規則で書き換える
（対応 45 種は正本の綴りへ・それ以外の絵文字と孤立部品は取り除く・上流が字にする物は字へ）。書き換えで
字数が 4096 を超える縁（`⏸`×4096 → VS16 を補って 8192）は書記素の境で 4096 に切る。読む字が残らなければ
上流を呼ばず 200 の無音（3-3）。**上流が本文より前に掛ける検査（`model`・`stream_format`・話者・欄の値・
分割の欄）は無音の前にも同じ順で通す**＝消えた話者＋絵文字だけの要求は従来どおり 400 `ywk_unknown_voice`。

### 3-3 エラー 5 態と body の形

態＝**400／422／500／503／SSE の `event: error`**（`research/lab/notes/14` T-8）。
配布版はどの態でも次の形で返し、**機械可読な `code` を必ず入れる**（上流は `param`・`code` とも
常に `null`＝`app.py:1156-1167`）。

```json
{"error": {"message": "unknown field: num_step",
           "type": "invalid_request_error",
           "param": "num_step",
           "code": "ywk_unknown_field"}}
```

- **`code` は上流由来のエラーにも被せる**。上流の `openai_error_response`（`app.py:1156-1167`）は
  `"code": None` を固定で書き、Starlette の 404/405 は `{"detail": …}` のまま出るので、配布版の
  応答 middleware が形と `code` を揃える。本体が見る主な値＝

  | 態 | `code` |
  |---|---|
  | 未知の話者（`Unknown voice=`） | `ywk_unknown_voice` ← **D-5 はこれで文言依存を捨てられる** |
  | `voice` 省略（`No voice was provided`）＝**ランチャが `IRODORI_DEFAULT_VOICE` を空にした場合のみ**（3-1） | `ywk_missing_voice` |
  | `model` 違い | `ywk_unknown_model` |
  | `input` が空白のみ（.NET の `IsNullOrWhiteSpace` が真の形＝本体は送らない） | `ywk_empty_input` |
  | `input` の絵文字を取り除いて読む字が残らない・上流の正規化で空になる（`「🎉」`・`▼🎉`・`！` だけ）＝3-1 | **400 ではない＝200 の無音 wav**（PCM16・mono・48 kHz・`X-Ywk-Silent: 1`・`code` 無し。v2.0.9 までは `ywk_empty_input`／`ywk_upstream_error` の 400 だった） |
  | 話者 id に許されない文字（上流の登録 API の検査に被せる札＝配布版は登録の 3 口を外しているので本体には届かないはず。網羅表に載せるのは `default` 分岐に落とさないため・裁定 104） | `ywk_invalid_voice_id` |
  | 読込の待ち切れ（503。読込の失敗そのものは 500 `ywk_server_error`） | `ywk_runtime_unavailable` |
  | 配布版の前段検査（3-2） | `ywk_unknown_field`・`ywk_out_of_range`・`ywk_type_error`・`ywk_invalid_enum`・`ywk_literal_top_level`・`ywk_voice_and_no_ref`・`ywk_voice_and_reference`・`ywk_unsupported_response_format`・`ywk_invalid_body`・`ywk_validation_error` |
  | v5 で使えない欄（3-2 の 6）・**v5 で読めない話者**（v4 用に焼いた潜在だけが在って、元の録音が見つからない）＝v2.2.0・400 | `ywk_unsupported_on_model`（`param` は欄の名＝`irodori.ref_wav` の形。話者の側の回は `null`） |
  | 暖機の口（⑺ 7-2・**本体は叩かない**） | `ywk_warmup_running`（409）・`ywk_warmup_unknown_id`（404） |
  | 事前計算の口（⑺ 7-3・**本体は叩かない**） | `ywk_precompute_running`（409・`DELETE /ywk/voices/{id}/latent` も走行中は同じ）・`ywk_precompute_unknown_id`（404）・`ywk_unknown_voice`（400・`ids` に知らない名／**404**・`DELETE /ywk/voices/{id}/latent` の知らない話者） |
  | 本体から参照ボイスを渡す口（⑷ 4-5・**本体はここだけ新しい**） | `ywk_import_json_only`（415）・`ywk_browser_origin`（403）・`ywk_import_too_large`（413）・`ywk_import_bad_audio`（400）・`ywk_import_bad_name`（400）・`ywk_voice_exists`（409）・`ywk_import_unknown`（404） |
  | 上記以外の 4xx／5xx | `ywk_upstream_error`／`ywk_server_error`（404 は `ywk_not_found`・405 は `ywk_method_not_allowed`） |

  〔v2.2.0・v5〕**参照の録音が壊れている話者**は 400 `ywk_upstream_error`（その話者だけ。ほかの話者は無傷）。録音やディスクが**一時的に**読めない・
  書けない回も 400 か 500 になるが、覚え込まずに次の要求でやり直す。
  **合成する側のプログラムが落ちた回**は、配布版が起こし直して 1 度だけ撃ち直し、それでも駄目なら 500 `ywk_server_error`
  （`/ywk/status.synthesis` が数える。`runtime.loaded` は `true` のまま・`runtime.error` には出ない＝⑵ の決まりのまま）。
  〔v2.2.1・v5〕**読む字の在る本文に、そのプログラムが音を 1 つも返さなかった回も同じ扱い**＝1 度だけ撃ち直し、それでも無ければ
  500 `ywk_server_error`。**200 の無音にはしない**（v2.2.0 では、`X-Ywk-Silent` の付かない 0.1 秒の無音の 200 になり得た）。
  SSE では 200 を返した後なので `event: error` で届く。200 の無音は、読む字の無い本文のための物である（上の表・3-6）。

- **休止か切り替えの待ちに入った 503 だけ、応答ヘッダが 2 つ増える**（v2.2.1）＝**`Retry-After: 5`** と **`X-Ywk-Quiesced: 1`**。
  態・body・`code`（`ywk_runtime_unavailable`）は変わらない。**ほかの 503（待ち行列が一杯・読込の時間切れ）には、どちらも付かない**
  ＝`X-Ywk-Quiesced` が在れば「壊れたのでも混んだのでもなく、わざと止めている」。5 秒は約束ではない（その頃 18088 は閉じていることがある）
  ＝**いつ送り直すかは 18089 で決める**（3-4）。

- **エラー body に絶対パスを 1 件も出さない**。上流は⒜未知 voice の 400 で `voices` ディレクトリの
  絶対パスを漏らし（`app.py:457-459`）、⒝ 422 で**サーバの絶対パスと行番号**を漏らし、さらに
  **本文 5,000 字を丸ごと echo する**（実射＝`research/lab/notes/37` §2-1）。配布版は応答 middleware で
  絶対パスを `<path>` に置換し、`RequestValidationError` を欄名と理由だけに畳む。
- **本体は `message` を生のまま利用者に出さない**。理由 1 行への畳み込みは `code` で行う
  （文言依存の判定＝本体の `IsMissingVoiceFailure` を `code` に移せる＝⑼ の D-5）。
- **422 の本文をログに流さない**（1 発 5 KB）。

### 3-4 動きの性質（本体の期限・並列設計に効く）

- **同時要求は Lock で直列**（`max_concurrent_synthesis` 既定 1・`inference_runtime.py:620`）
  ＝1 プロセス 1 合成。配信中に UI で試し撃ちすると読み上げが待たされる。
- **キャンセルは効かない**（`asyncio.shield` は SSE だけ＝`app.py:781`）。中止の粒度は**チャンク**が上限
  ＝「止める」は次のチャンクを投げないこと。
- **参照ありは毎要求・毎チャンク再符号化**（v4。v5 は声ファイルを 1 度だけ作って使い回す＝⑷ 4-4。実射で 4 チャンクとも同じ `ref_wav` が届く＝
  `research/lab/notes/37` §5-1）。
- **`seed` を明示しないと `X-Irodori-Seed` は 1 本目のチャンクの値しか返らない**
  （`research/lab/notes/14` T-4）＝先読みキャッシュを効かせるなら
  `irodori.chunking_enabled:false` か `irodori.seed` の明示が前提。
  **v5 では 1 つの要求の全部の切れ端が同じ seed を使う**（v2.2.0）＝`X-Irodori-Seed` の値を送り返せば、長い本文でも同じ音になる。
- **`X-Ywk-Ignored: <名>,<名>`**（v2.2.0・**読まなくてよい**）＝**送られたが、いまのモデルでは使わなかった欄**の名前
  （`irodori.` は付けない・カンマ区切り・空白なし）。無ければヘッダごと無い。出るのは⑴ v5 で効かない欄（3-6）
  ⑵ 両方の型のキャプションが来たときの、使わなかった側（**v4 でも出る**＝`voice_caption,instructions`）⑶ v5・参照音声のある話者での
  `voice_caption`。wav・無音の 200・SSE のどれにも載る。400 の応答には載らない。
- **`X-Ywk-Voice-Fixed: 1`**（v2.2.1・**読まなくてよい**）＝**キャプションの声を固定して読んだ**回だけに載る（v5・3-6 ⑸）。
  ほかの回にはヘッダごと無い（`0` は出ない）。wav と SSE に載る。
- **GPU メモリの奪い合いで遅くなった回だけ、応答ヘッダが 2 つ増える**（v2.1.4・`decisions.md` 172・**読まなくてよい**）＝
  `X-Irodori-Gpu-Pressure: 1` と `X-Irodori-Synth-Ratio: 3.8`（いつもの何倍かかったか・小数 1 桁）。
  **非ストリームだけ**＝SSE（3-5）には載らない。ふつうの回には 2 つとも**無い**（`0` は出ない）。判じ方は ⑹ の `gpu_pressure`。
- **切り替え・休止のそばで断られた合成の送り直し方**（v2.2.1 で決まりとして書いた・読む欄は前から在る）＝
  1. **503 か、つながらない・途中で切れた**ら、`GET http://127.0.0.1:18089/ywk/control` を読む。
  2. `state` が **`switching`／`suspending`／`loading`** なら、**コメントを捨てずに取っておく**（1〜2 秒おきに読み直す・上限の目安は 10-6 の 180 秒）。
  3. **18088 の `/ywk/status` で `runtime.loaded` が `true`、かつ `requests.quiesced` が `true` でない**なら送り直す。`state` が `ready` に
     なるのを待たなくてよい。**`quiesced` も見る訳**＝切り替えの待ちの間は、これから落ちる前の個体がまだ `loaded: true` と答える。
  4. `state` が `sleeping`／`stopped`／`failed` に着いた・18089 もつながらない・上限を過ぎた、なら待つのをやめて代わりの声へ。
  5. `state` が `ready`／`warming` なのに 503 で `X-Ywk-Quiesced` が無ければ、ただ混んでいる。
- **参照を当てると予測尺が変わる**（94.3→82.4 フレームの実測）＝同じ本文でも出力長が変わる。

### 3-5 SSE（`stream_format:"sse"`）＝**受けるが本体は使わない**

**上流の機能は殺さない**（`decisions.md` 47）＝配布版は枠をそのまま通す。**本体は使わない**
（1 発で wav を受け取る 3-1 の経路が正）。以下は上流 `app.py` の実装から写した**枠の形**であり、
欄名は推測ではなく実名である。

- **入り口**＝`stream_format` は `"sse"` だけ。他の値は **400**（`stream_format must be 'sse' when
  specified.`＝`app.py:396-405`）。欄を出さない／`null` は非ストリーム（1 本の wav）。
- **応答**＝**200**・`Content-Type: text/event-stream`・`Cache-Control: no-cache`・
  `X-Accel-Buffering: no`（`app.py:770-774`）。非ストリームで載る `X-Irodori-Seed`・
  `X-Irodori-Total-To-Decode`・`X-Irodori-Messages` は**載らない**（seed はチャンクの枠に入る）。
- **1 枠の形**＝`event: <名>\n` `data: <JSON 1 行>\n` の 2 行のあとに空行（\n\n で終わる）（`_sse_event`＝`app.py:787-789`・
  `json.dumps(ensure_ascii=False, separators=(",", ":"))`）。枠は 3 種：

  | `event:` | `data:` の欄（**上流の実名**） |
  |---|---|
  | `audio_chunk` | `index`（0 起点）・`text`（そのチャンクの本文＝**絵文字を書き換えた後の本文**〔3-1〕・v5 でもタグは見せない〔絵文字のまま・括弧は無害化した後〕・無音のときは `""`）・`format`（`wav`）・`media_type`（`audio/wav`）・`audio_base64`・`seed`・`total_to_decode`（`app.py:734-744`） |
  | `done` | `chunks`（送り終えたチャンク数・`app.py:769`） |
  | `error` | `error.message`・`error.type`・`error.param`・`error.code`（`_sse_error_event`＝`app.py:792-810`＝非ストリームの 3-3 と同じ 4 欄） |

- **`audio_chunk` はチャンクごとに完結した wav**（`encode_audio` をチャンク単位で呼ぶ＝
  `app.py:719-724`）＝`audio_base64` を復号して**そのまま鳴らせる**が、**連結しても 1 本の wav には
  ならない**（RIFF ヘッダが各チャンクに付く）。
- **`error` 枠は 200 の中に乗る**＝HTTP の状態番号では失敗を判別できない。判別は `data.error.code`
  で行う。上流が出す値＝`runtime_unavailable`（読込待ちの時間切れ）・`invalid_request`
  （`FileNotFoundError`／`ValueError`）・`stream_error`（`RuntimeError`）・`synthesis_queue_timeout`
  （503 相当）＝`app.py:745-762`・`812-815`。**この枠の `code` だけは `ywk_` 接頭辞にならない**
  （3-3 の middleware は 4xx/5xx の body を書き換えるもので、200 の中身には触らない）。
- **`error` 枠が出たらそこで終わり**＝上流は `return` する（`done` は来ない）。
- **読む字が残らない本文（3-1）は SSE でも 200**＝無音の wav を載せた `audio_chunk` 1 枠（`index` 0・`text` `""`・
  `seed` は指定値か 0・`total_to_decode` 0）のあと `done`（`chunks` 1）＝`done` を待つ客が止まらない。
  応答ヘッダに `X-Ywk-Silent: 1`。
- **`error` 枠にも絶対パスを出さない**＝配布版は SSE の本体を 1 枠ずつ見て、`event: error` の枠だけ
  絶対パスを `<path>` に置換する（`audio_base64` を含む枠には触らない＝base64 を壊さない）。
  上流の枠は非ストリームと同じ `str(exc)` を載せるので、これが無いと 3-3 の「絶対パス 0 件」が
  ストリーム経路だけ破れる。
- **取消は効かない**＝`_run_stream_blocking` が `asyncio.shield` で包む（`app.py:776-784`）。
  接続を切っても**走っているチャンクの合成は最後まで走る**。止まる粒度は「次のチャンクを投げない」
  ところまで（3-4 と同じ）。

### 3-6 v5 で動いているとき（動かし方「CPU（高速）」・v2.2.0）

**口も body も応答の形も同じ。変わるのは「どの欄が効くか」と「絵文字と括弧の読み方」だけ。**
系統は `/ywk/status.model.family`／`/params.model.family` で判る（⑹ 6-2）。設計＝`docs/design/cpu-fast.md`・裁定＝`decisions.md` 173-2。

> **「仮の既定」と書いた所は、司令官が聴いて決めるまでの仮の値**である（`docs/design/cpu-fast.md` §9 の 2〜5）＝
> 後の版で変わりうる。変わっても欄の名前と形は動かない（`schema` は上がらない）。本体は当てにした作りをしないこと。

**⑴ キャプションの行き先**（片方の型だけが来たとき）：

| 来た物 | v4 | v5・「デフォルト」（参照なし） | v5・参照音声のある話者 |
|---|---|---|---|
| `caption` だけ | 今までどおり | 声と話し方の**両方の枠に同じ文**〔仮の既定〕 | 話し方（`instructions`）へ |
| `voice_caption` だけ | `caption` として使う | 声の枠へ | **使わない**＝200・`X-Ywk-Ignored: voice_caption`〔仮の既定〕 |
| `instructions` だけ | `caption` として使う | 話し方の枠へ | 話し方の枠へ |
| 2 本とも | **つないで `caption` にする** | 2 本とも | `instructions` だけ（`voice_caption` は上と同じ） |
| `caption` と 2 本立ての**両方** | **`caption` だけ** | **2 本立てだけ** | 2 本立てだけ（`voice_caption` は上と同じ） |

- **v4 でのつなぎ方**＝「声 → 話し方」の順。前の文が句点類（`。` `！` `？` `…` など。閉じ括弧の手前でもよい）で終わっていなければ
  `。` を挟む（`低い声の男性` ＋ `ゆっくり話す` → `低い声の男性。ゆっくり話す`）。つないだ後が 2048 字を超えても断らない。
- **参照音声のある話者では、声は録音が決める**＝v5 は録音と「声の指定」を同時に受けない。だから使わずに名乗る。
- **両方の型を送って、2 本立ての側に `voice_caption` しか無く、話者が参照音声つき**の回は、v5 では**指示なしで読む**
  （`X-Ywk-Ignored: caption,voice_caption`）。両方を送る本体は、**話し方を `instructions` に必ず入れる**こと。
- v5 のキャプションは 1 本 256 トークンまで。超えたら配布版が**後ろを切って**読む（200・`X-Irodori-Messages` に 1 行）。

**⑵ 欄の効き方**（`/params.irodori[].effective`＝⑸ 5-4 が正。固定表を写さない）：

- **効く**＝`caption`・`voice_caption`・`instructions`・`seed`・`no_ref`・`seconds`・`duration_scale`・`trim_tail`・`tail_*` 3 欄・
  分割の 3 欄、とトップレベルの `input`・`voice`・`speed`。
- **受けるが効かない**（200・`X-Ywk-Ignored`）＝`num_steps`・`cfg_*`・`t_schedule_mode`・`sway_coeff` ほか（v5 は 4 ステップ固定で、
  誘導の強さという仕組みを持たない）。**本体に見せる 8 欄のうち効くのは `caption` と `seed` の 2 つ**。
- **断る**（400 `ywk_unsupported_on_model`）＝3-2 の 6。

**⑶ 絵文字と括弧**（順＝空白だけの検査 → 辞書 → 絵文字の扱い〔3-1〕→ 4096 字に切る → **括弧の無害化** → 読む字が在るか・切り分け →
切れ端ごとに**絵文字をタグへ**）：

- **対応絵文字 45 種を、英語のタグに置き換える**（`😭` → `[tearful, trembling]` のような物）。**気持ちはその文の頭へ移し**、音と間は
  絵文字の位置に置く。対応表と文の区切りの正は `server/ywk_emoji_tags.py`（言い回しは聴いてから直す＝仮）。1 つの文に置くのは気持ち・
  囁きなどの範囲・音を 1 つずつまで＝あふれた分と、当てはまるタグの無い絵文字（`📢`）は、音にならずに消える。
- **絵文字だけの本文は 200 の無音**（`X-Ywk-Silent: 1`・3-3）〔仮の既定〕。v4 では音が出る。
- **視聴者が打った括弧は無害にする**〔仮の既定〕＝v5 は `[…]` と `<…>` を指示として読むため。`[お知らせ]` → `（お知らせ）`（中身は読む）・
  `<whisper>` などの 7 種の範囲タグの綴りと、残った `<` `>` は消える。全角・小字形も同じ。**v4 では今までどおり触らない**。
- **`X-Ywk-Emoji-Removed` は v5 では「何の効き目も無く消えた絵文字の数」**＝3-1 で取り除いた数に、対応絵文字のうちタグにならなかった分
  （`📢`・あふれた分・無音にした本文の分）を足した数。タグに置き換わった絵文字は数えない（無ければヘッダごと無い）。

**⑷ v4 なら 200 になる入力は、v5 でも 200 にする**（合成する側のプログラムが断る値を、配布版が直してから渡す）：

- **`seed` が 2^53 以上**＝下 53 ビットにたたむ（`seed & (2^53-1)`）。**応答の `X-Irodori-Seed` はたたんだ後の値**で、それを送り返せば
  同じ音になる。`/params` の上限は下げていない（保存してある値が 400 にならない）。
- **「デフォルト」の声の長い本文**＝配布版が分けて読み、1 本の wav につなぐ。全部の切れ端に同じ seed を渡して声を揃える
  （つなぎ目で声が変わらないかは、まだ耳で確かめていない）。
- **速さを変えて 0.5 秒未満・60 秒超になる回**＝短い方は 0.5 秒で読み直し、長い方は文を分ける。`seconds` は 0.5〜60 に収める。
- **速くしすぎると、文末が落ちることがある**（エラーにはならない）＝元のプログラムの文書は、`speed` 1.2 より速くするなら
  一度聴くよう勧めている。

**⑸ キャプションの声の固定**（v2.2.1・**既定は切**・env `YWK_CPU_FAST_FIX_CAPTION_VOICE`＝`1`／`true` で入・設計＝`docs/design/cpu-fast.md` §10）：

- **v2.2.3 から、アプリの設定では入れられない**＝欄を外し、ランチャは設定の値からこの env を渡さない（`cpuFastFixCaptionVoice` が真のまま残っていても切）。
  親の環境に同じ名が在る回だけ、そのまま通る（開発の確かめ用）。下の決まりは、env で入にした回の物。

- **何のため**＝v5 で参照なし（「デフォルト」）の声は、同じ `seed` でも文ごとに高い音の幅が変わり、8 kHz や 12 kHz で切れてこもる回が在る。
  良く録れた 1 本を声ファイルにして、以後の文をその声で読む。幅のばらつきは小さくなるが、**どの文も必ず広くなるわけではない**（実測は設計 §10-4）。
- **効く要求**＝参照なし、かつ **`seed` を明示した**要求。`voice_caption` は空でもよい。`caption` 1 本だけの要求は、今までどおり両方の枠に入れた
  （⑴）うえで、その文を声の説明として使う。`seed` の無い要求と、参照音声のある話者は、入でも今までどおり。
- **声は「声の説明の文＋`seed`」で決まる**。`instructions` は鍵に入らない＝同じ声のまま、話し方だけを文ごとに変えられる。
- **はじめて来た組は、その回だけ遅い**（候補を 8 本作って、いちばん広い 1 本を選ぶ）＝この PC の 8 スレッドで約 3〜4 秒、2 スレッドで約 7〜10 秒。
  遅い CPU ではもっと掛かる。2 回目からと、起こし直した後は、探さずに読む。
- **固定できない組は、切のときと同じ音で読む**（8 本とも幅が足りない声＝とても低い男性の声など）。ヘッダは載らない。途中で失敗した回も同じ
  （エラーにしない）。
- **`voice_caption` は `X-Ywk-Ignored` に出ない**（声に使っているため）。`X-Irodori-Seed` は送った `seed` のまま。
- **入にすると、同じキャプション・同じ `seed` でも v2.2.0（と切のとき）とは違う音になる**。控えてある音声と混ざらないように、
  `model.sound_key`（⑹ 6-2）が変わる。

題目＝`未知欄は400で拒む`／`Literal3欄はトップレベルにあれば400`／`範囲外は400`／
`voiceとno_refの同時指定は400`／`voiceと参照5欄の同時指定は400`／`エラーbodyに絶対パスが0件`／
`上流由来の400にもcodeが載る`／`response_formatはwavのみ`／`3欄の明示nullは未指定として畳まれる`／`SSEのerror枠に絶対パスが0件`／`stream_formatはsse以外400`／
`対応絵文字45種はそのまま届く`／`非対応絵文字は取り除かれて字数が詰まる`／`綴りの揺れは正本へ寄る`／`辞書が残した部品は掃除される`／
`読む字が残らなければ200の無音で上流を呼ばない`／`無音の前にも上流の400は同じ順で出る`／`未読込でも無音は即答`／`SSEの無音は無音1枠とdone`／
`ログ1行に本文は入らない`／`/paramsが45種を名乗る`（`tests/contract/test_emoji.py`・元表 `emoji-cases.json`）／
3-6 と 2 本立てのキャプションの釘＝`tests/contract/test_model_family.py`（系統・行き先・効かない欄・断る欄・ヘッダ）・
`tests/contract/test_cpu_backend.py`（⑷ の直しと、丸ごと起こした回）・`tests/contract/test_emoji_tags.py`（タグと括弧）。

---

## ⑷ 話者

**一覧の形は上流互換。「デフォルト」が先頭に常在し、上流由来の `none` は出ない。
話者 id は日本語でよい。`voices/` の所有者は配布版で、本体は名前で選ぶだけ。**

### 4-1 `GET /v1/audio/voices`（配布版が覆う）

```json
{"object": "list",
 "data": [{"id": "デフォルト", "object": "voice", "display_name": "デフォルト",
           "preset": false, "no_ref": true, "latent": false, "latent_stale": false},
          {"id": "シャンパンコール（ホスクラ）", "object": "voice", "display_name": "シャンパンコール（ホスクラ）",
           "preset": true, "no_ref": false, "latent": true, "latent_stale": false}]}
```

- 形は上流互換（`{"object":"list","data":[…]}`）だが、**パス欄（`ref_wav`・`ref_wavs`・`ref_latent`・
  `ref_latents`・`ref_embed`）を落とし**、`display_name`・`preset`・`no_ref`・
  `latent`・`latent_stale`（4-4）を足す。
  上流は `ref_wav` に**利用者の絶対パスをそのまま返す**（実射＝`research/lab/notes/37` §3-1）ので、
  配布版はこの route を差し替える。
- **「デフォルト」が必ず 1 件・先頭**。上流の並びは `sorted()`＝コードポイント順で日本語は
  五十音にならない（`voices.py:70`）ので、配布版が並べ替える。
  **`voices.json` が無くても・壊れていても 1 件は必ず出る**＝配布版が注入する
  （`voices.json` を書くのはランチャ＝便 D で、初回起動の時点ではまだ無い）。
- **`voices.json` が壊れていても 500 を返さない**＝「デフォルト」1 件だけの 200 を返し、
  理由を `GET /ywk/voices` の `error` と `GET /ywk/status` の `voices.error` に載せる
  （上流は `ValueError` を絶対パスつきで投げる＝`voices.py:196-201`）。**D-8 はこれで消える**（⑼）。
- **上流由来の `none` は出ない**＝`IRODORI_ALLOW_NO_REF_VOICE=false` を焼く
  （`research/lab/notes/38` 実射 13b）。同じ意味の話者が 2 つ見える状態を作らない。
  ただし**送るぶんには通る**＝上流の別名 5 つは「デフォルト」に正規化される（⑶ 3-1・⑼ D-4）。
- **プリセットの表示名（＝話者 id）は配布版の版で変わりうる**（裁定 108）。ランチャは起動時に
  利用者の台帳の旧い id を新しい id へ改めるので、**旧い id は一覧から消える**。本体が保存して
  おいた旧い id を送ると `ywk_unknown_voice`（⑶ 3-3 の 1 行目）で返る＝**版をまたいで id を固定せず、
  一覧を読み直す**こと。最初の 1 件＝「もち子さん」→「もち子さん（セクシー／あん子）」（2026-09-07）。
- **話者 id に日本語・空白・記号が使える**（走査と合成は voice_id を一切検査しない＝`voices.py:168-186`）。
  上流の登録 API は `^[A-Za-z0-9_-]+$`（`voices.py:24,151-155`）で日本語を 400 にするが、
  **本体はこれを使わない**（⑼ の D-3）＝配布版は**書き込みの 3 口
  （`POST /v1/audio/voices`・`PUT`／`DELETE /v1/audio/voices/{id}`）を外している**（4-3）。

### 4-2 「デフォルト」＝参照なし

- `voice: "デフォルト"` を**そのまま送って 200**。配布版が `voices.json` に
  `{"デフォルト":{"no_ref":true}}` を持つ（`decisions.md` 16）。
  上流の素の Server に `"デフォルト"` を送ると **404 ではなく 400**（`app.py:457-459`）＝
  配布版でだけ通る。
- **`voice` と参照 6 欄を同時に送ってはいけない**。上流は
  `ref_wav`／`ref_wavs`／`ref_latent`／`ref_latents`／`ref_embed`／`no_ref` のどれか 1 つでも明示されて
  いれば話者解決に入らず（`app.py:437-454`）、**参照が黙って落ちる**（実射＝`voice:"zunda"` +
  `no_ref:true` が 200 で `ref_wav=null`）。配布版はこの同時指定を **400** で弾く
  （`no_ref` は `ywk_voice_and_no_ref`・残り 5 欄は `ywk_voice_and_reference`）。
  **`null` を入れた欄は「明示」ではない**＝上流も読まないので 400 にしない。
- **`no_ref: false` は「参照あり」ではない**＝上流の 6 欄の短絡は**揃っていない**。パス 5 欄は
  「`None` でなければ」短絡するが、`no_ref` は同じ `or` 連鎖の最後の項で**真値として**読まれる
  （`app.py:439-446` の `or explicit_no_ref`）＝`no_ref: false` は話者解決に進む。配布版も同じに読む
  ＝`voice` を省いた `{"irodori":{"no_ref":false}}` は**欄ごと出さないときと同じ 200**（参照なし合成）で、
  `voices.json` がまだ無い初回起動でも 400 にならない。**`voice` との同時指定は 400 のまま**
  （3-2 の 4＝どちらの意味か body から決められない）。
- 参照なしの声は **Irodori 自身の素の声**（caption のみで作る）。
  **v5 でも同じ約束を守る**（v2.2.0）＝`caption` 1 本でも声が動くように、声と話し方の両方の枠へ入れる〔仮の既定＝⑶ 3-6 ⑴〕。
  声だけを決めたいなら `voice_caption`。**同じ `seed`・同じ `caption` でも、v4 と v5 の声は別人である**（モデルが違う）。

### 4-3 所有者

- **`voices/` と `voices.json` を書くのは配布版だけ**。本体は書かない・消さない・
  wav のパスを持たない。本体がやるのは「一覧から名前で選ぶ」ことだけ。
- **配布版の中では、`voices.json` を書くのはランチャ（便 D）と wrapper の 2 つ**である。
  wrapper が書くのは⑺ 7-3 の事前計算が走ったときだけで、**触るのは焼いた話者の欄 1 個**
  （`ref_latent` に差し替え・他の鍵は残す・檔全体は temp→`os.replace` で置換）。
  ⇒ **ランチャは `voices.json` を握りっぱなしにせず、書くときに読み直す**こと。
  `voices/voices.ywk.json`（表示名・preset）は wrapper が**読むだけ**で、こちらは触らない。
- **上流の書き込み 3 口は口ごと外してある**＝`POST /v1/audio/voices`・
  `PUT /v1/audio/voices/{id}`・`DELETE /v1/audio/voices/{id}` は 404／405 を返す。
  理由＝本体も配布版 UI も使わない口であり（D-3）、api_key を持たない設計
  （`decisions.md` 31）では**登録口が開いていること自体が利用者機に残る唯一の書き込み面**
  だから（multipart/form-data は CORS の simple request＝preflight なしで届く）。
  読みの `GET /v1/audio/voices/{id}`（檔名・大きさ・更新時刻だけ）は残す。
- **v2.0.7 で建てた `POST /ywk/voices/import`（4-5）はこの穴を開け直さない**（裁定 160）。外した 3 口との違いは 4 つ＝⑴ **JSON だけ**（multipart は 415）＝JSON の POST はsimple request にならず preflight が要り、この server は CORS のヘッダを 1 つも返さない（multipart は preflight 無しで届くから危なかった）⑵ **`Origin`／`Referer` を持つ要求は 403**＝ブラウザは cross-origin の POST に必ず `Origin` を付け、デスクトップのアプリはどちらも付けない（⑴ の裏を掻く道を先に塞ぐ）⑶ **復号後 32 MiB の上限**＝ポートを掴んだだけで利用者データを埋められない ⑷ **登録ではなく受け箱**＝wrapper は `voices/inbox/` に 2 檔置くだけで、`voices.json`・`voices.ywk.json`・`refs/` には 1 行も書かない。**話者を増やすのはランチャ**で、名前の検分もランチャがもう 1 度やる＝**この節の所有者は 1 つも動いていない**。
- **話者を消すときは 4 つを消す**（Radeon 版で潜在を焼いた後・裁定 65）。wrapper が書いた alias 欄は
  **wav より長生きする**＝`resolve()` は別名を走査より先に読む（`voices.py:80-88`）ので、
  `voices/` の wav を消しても `voices.json` の `{"ref_latent":"latents/…"}` が残る限り
  **話者は一覧に残り `.pt` から鳴り続ける**。上流の書き込み 3 口は外してある（上記）ので、
  便 D は次の 4 つを消す＝⒜ `voices.json` の当該話者の欄 ⒝ `voices/latents/<stem>.pt`
  ⒞ `voices/latents/<stem>.json` ⒟ 元の参照 wav。
  **⒜〜⒞ は口 1 本で済む**＝`DELETE /ywk/voices/{id}/latent`（⑺ 7-3）が alias を wav へ戻し
  2 檔を消すので、便 D が檔を直接いじる必要があるのは ⒟ だけである。
- 話者メタ（表示名・caption 既定・既定パラメータ）は**上流に置き場が無い**
  （`VoiceSpec` はパス 5 欄＋`no_ref` の 7 欄だけ・余分な鍵は無警告で捨てられる実射＝
  `research/lab/notes/37` §3-4）＝配布版の独自台帳（`voices/voices.ywk.json`）が持つ。
- **プリセット話者 13 名**が台帳（`voices/presets.json`）に載り、**同梱するのは「シャンパンコール（ホスクラ）」の 1 名だけ**
  （裁定 118＝司令官が録音を直に渡した `engine: "external"` の行・`status: done`）。便 P の生成 11 名は**裁定 160** で同梱から外し
  （`withdrawn`）、弦巻マキ 英 1 名は提供待ち（同 27・`skipped`）。一覧では `preset: true` で区別できる。
  ⇒ **入れたばかりの PC の一覧は「デフォルト」と「シャンパンコール（ホスクラ）」の 2 件**。利用者は後の方を消せる＝必ず在るのは「デフォルト」だけ。

### 4-4 参照潜在（`latent`・`latent_stale`）＝**Radeon 版では話者登録時に潜在を焼く**

**`decisions.md` 65**（裁定 11 を Radeon 版に限って覆した）。Radeon（gfx1151）では
**話者を切り替えるたびに `prepare_reference` が 0.95〜1.44 s** かかる（`docs/radeon.md` §7-6 の実測）。
参照 wav を**一度だけ**潜在に焼いて `.pt` で渡すと、ここが **1 発目 10.4〜11.5 ms・以後 1.2〜1.5 ms**
になり、**参照長にまったく依らなくなる**（VRAM も増えない＝`research/lab/notes/40-rocm-warmup.md` §6-2）。

- **一覧の 2 欄**（どちらも **bool**・パスは出さない）：
  - `latent`＝この話者が**焼かれた `.pt` から鳴る**（`.pt` が実在する）。
  - `latent_stale`＝焼いてはあるが、**元の wav が変わった／消えた**＝いま鳴る声は
    `voices/` の檔と違う。ランチャはここに印を出し、焼き直しを促す。
    **`<stem>.json` が無いときの読みは檔の在り処で分かれる**＝
    ⒜ **配布版の置き場ではない `.pt`**（alias が `latents/<stem>.pt` 以外を指す）は
    `latent: true`・`latent_stale: false`＝素性が判らない檔を「古い」と名乗って上書きさせない。
    ⒝ **配布版の置き場そのもの**（`latents/<stem>.pt`＝`<stem>` は話者 id の sha256 を含むので
    偶然その名になることはない）は `latent_stale: true`＝**配布版が焼いた物の地図を失った**状態で、
    健全と名乗らせない（名乗らせると、alias はもう wav を指さず sidecar も無いので
    **その話者は二度と焼き直せないまま「異常なし」に見える**）。
- **置き場は `voices/latents/<ascii-stem>.pt`**（`<stem>.json` が隣）。**`voices_dir` 直下には置かない**。
  理由 2 つ＝⑴ 上流の走査は `voices_dir` **直下 1 段だけ**なので、`.pt` が**話者として一覧に増えない**
  ⑵ 上流の走査では**同 stem の `.wav` が `.pt` に勝つ**（`research/report/irodori-native-handoff-2026-09-04.md`
  §1-7 ⒝＝無警告）。別ディレクトリなら stem が衝突しない。
  `<stem>` は話者 id の sha256 先頭 12 桁を必ず含む ASCII（話者名は日本語でよい＝4-1）。
- **経路は alias 1 本**＝`voices.json` の当該話者を
  `{"<話者名>": {"ref_latent": "latents/<stem>.pt"}}` に**書き換える**（相対パス＝アプリを移せる）。
  **`ref_wav` は残さない**＝上流は波形と潜在の同時指定を 400 にする（`app.py:1062-1067`）し、
  `VoiceSpec` にはどちらを優先するかを書く欄が無い。`resolve()` は**別名を走査より先に読む**
  （`voices.py:80-88`）ので、`voices/` に wav 檔が残っていても潜在が勝つ。
- **元の wav は消さない**。`<stem>.json` が wav の **sha256** と符号化の 3 条件
  （`normalize_db`・`ensure_max`・`max_ref_seconds`）**＋チェックポイント**
  （`checkpoint`＝`IRODORI_HF_CHECKPOINT` の実効値・判れば `latent_dim` も）を持ち、
  これが**焼き直しの地図**になる（alias が `.pt` を指した後、`VoiceSpec` はもう wav を知らない）。
  **`<stem>.json` は wav と対の檔である**＝消すと地図を失う。sidecar の `schema` は **2**
  （1 はチェックポイント欄が無い＝素性を保証できないので 1 度だけ焼き直す）。
  - **チェックポイントが鍵に要る理由**＝上流の潜在経路は**形と `latent_dim` しか見ない**
    （`inference_runtime.py:906-912`・`_coerce_latent_shape` 同 :136-147）。この機体の
    `latent_dim` は **32**＝**次元が同じ別モデルで焼いた `.pt` は無警告で通る**。
    `GET /params` は `checkpoint.hf` を外に出しており、ランチャが差し替えられる面である。
    チェックポイントが変われば `latent_stale: true`。
- **地図を失っても諦めない**＝`<stem>.json` が無く alias が配布版の置き場を指しているときは、
  wrapper が元 wav を 2 つの経路で引き直す＝⑴ `voices/voices.ywk.json` の
  `ref_wav`／`ref_wavs`（便 D の台帳・wrapper は読むだけ）⑵ 上流と同じ走査の命名
  `voices/<話者 id>.<拡張子>`（`voices.py:165-183`＝プリセット wav を `voices/` に置く形）。
  **どちらでも辿れないときだけ**焼けない＝`force:true` の要求は `skipped` ではなく
  **`failed`（理由つき）**で終える（⑺ 7-3）。
- **焼いた後は要求時の `ref_normalize_db` が効かない**＝正規化は**焼くときに済んでいる**。
  上流の潜在経路は `ref_normalize_db`／`ref_ensure_max` を読まない（`inference_runtime.py:903-924`）。
  配布版は焼くときに `IRODORI_DEFAULT_REF_NORMALIZE_DB`（既定 −16.0）と
  `IRODORI_DEFAULT_REF_ENSURE_MAX`（既定 true）＝**要求時の既定と同じ値**を使うので、
  既定のまま使う限り音は変わらない。この 3 条件（＋チェックポイント）が変わると `latent_stale` が立つ。
- **CUDA 版は既定で焼かない**（`decisions.md` 11＝GPU では節約が 40〜115 ms しかない）。
  口は変種に依らず在る（⑺ 7-3）。

- **v5 で動いているとき（v2.2.0）は、この潜在を使わない**＝v5 は参照音声から**自分用の声ファイル**を作る
  （`voices/v5/<ASCII の語幹>-<指紋>.voice.gguf`・話者ごとに 1 度だけ・配布版が作り、話者が消えれば配布版が消す＝本体も
  ランチャも触らない）。元の録音は、潜在を焼いた話者でも上の「地図」から辿る。**辿れない話者**（潜在の `.pt` しか無い）は
  400 `ywk_unsupported_on_model`。一覧の `latent`／`latent_stale` は **v4 用の `.pt` の有無のまま**で、いま鳴っている声の
  説明ではない。`ref_normalize_db` などの 3 条件は v5 では効かない（⑶ 3-6 ⑵）。

題目（4-4 の追補）＝`sidecarを失うと配布版の潜在はstaleになる`／`他人のptはsidecarが無くてもstaleにしない`／
`sidecarを失っても走査のwavから焼き直せる`／`sidecarを失っても台帳のwavから焼き直せる`／
`チェックポイントも鍵のうち`／`schema1のsidecarは1度だけ焼き直す`／
`潜在を外すとaliasがwavへ戻る`／`潜在を外してもランチャの欄は残る`。

### 4-5 本体から参照ボイスを渡す口（v2.0.7・裁定 160）

**司令官の言葉（2026-09-24）＝「あと、参照ボイスを本体から受け付ける口も新設できるかな。」**
実体を渡すか路を渡すかの問いには「参照ボイスは、実体を受け取るかどうしようかね、本体とは別の PC で
稼働する事も考えてはいる」＝**バイト列を受ける**に確定した（路を渡す形は同じ機の上でしか効かない）。

4-4 までの本体は**一覧から名前で選ぶ**ことしかできない（4-3）。この口はそこに 1 手だけ足す＝
本体が参照音声そのものを渡すと、**配布版が話者を 1 名増やす**。**登録口ではなく受け箱である**
（安全である理由の 4 つは 4-3 の末尾の項）。

#### 渡す（`POST /ywk/voices/import`）

```http
POST /ywk/voices/import
Content-Type: application/json
```

```json
{"display_name":"<話者 id・日本語可・64 字まで>",
 "audio_base64":"<参照音声のバイト列を base64 にしたもの>",
 "format":"wav|mp3|flac|ogg|opus",
 "caption":"<省略可・200 字まで＝キャプション既定>",
 "client":"<省略可・64 字まで＝渡した側の名乗り>"}
```

**受けたら 202**（`200` でも `201` でもない＝**まだ話者は増えていない**）：

```json
{"id":"<小文字 16 進 24 字>","state":"queued","display_name":"<前後の空白を落とした名>"}
```

- **白名簿**＝上の 5 鍵だけ（3-2 と同じ規律）。外の鍵は `ywk_unknown_field` の 400。
- **`display_name` がそのまま話者 id になる**（4-1＝id と表示名は同じ物）。名付けの規則は
  **ランチャの `VoiceNameValidator` と同じ 1 枚の逐語**（`tests/contract/voice-name-cases.json`）から
  Python と C# の両席が引く＝空・**64 字超**・制御文字・参照なしの予約名（「デフォルト」と上流の別名 5 つ）が
  落ちる。**数え方は UTF-16 の符号単位**（C# の `string.Length` と揃える＝追加面の字で 1 字ずれない）。
- **`format` は中身と突合する**＝先頭のバイトが名乗りと合わなければ 400。中身の完全な検分は
  ランチャが登録するときに走る（soundfile）。
- **`caption`／`client` は素性の控え**で、ランチャがキャプションの前置き（`［<client> から］`）として
  台帳に残す。`VoiceEntry` に「どのアプリから来たか」の欄を足すと台帳の形が変わるので、そうはしない。

#### 追う（`GET /ywk/voices/import/{id}`）

```json
{"id":"…","state":"queued|registering|done|failed",
 "display_name":"…","error":"<理由 1 行>|null","received_at":"<ISO 8601・UTC・末尾 Z>"}
```

- **`state` を進めるのはランチャ**である。wrapper は `queued` を書くだけで、以後この口は
  受け箱の sidecar を読んで答える。**読めない `state` は `failed` と読む**＝本体を永久に待たせない。
- **`error` は理由 1 行**＝絶対パスは入らない（3-3 と同じ規則）。

#### 順（本体アダプタの 3 手）

1. `POST /ywk/voices/import` → **202**。この時点で在るのは受け箱の 2 檔
   （`voices/inbox/<id>.<拡張子>` と同名 `.json`）だけである。
2. `GET /ywk/voices/import/{id}` を **1〜2 秒おき**に読む → `done`（または `failed`＋理由 1 行）。
3. `done` を見てから **`GET /ywk/voices`（または `/v1/audio/voices`）を読み直す**
   ＝そこに `display_name` の話者が居る。

- **`done` までの見込み＝数秒**。ランチャが 2 秒ごとの標本（下の `voices.inbox`）で受け箱を見つけ、
  画面の〔声を追加する〕と**同じ路**（`refs/` へ写す→`voices.ywk.json`→`voices.json`）で足す。
  **Radeon 版は続けて潜在を焼く**（4-4）ので**もう数秒〜十数秒**伸びる。CPU（高速）は焼かない（声ファイルは裏で作る・1 名 1〜2 秒）。
- **ランチャが動いていなければ `queued` のまま**である（wrapper だけでは話者にならない）。
  本体は**自分の側でも期限を持ち**、切れたら `failed` と同じ扱いに落としてよい。
- **失敗した受け箱の音声は消える**（sidecar は記録として残る）＝**同じ名で撃ち直せる**。
  済んだ sidecar はランチャが起動時に 7 日で掃除する。
- **削除の口は建てない**＝消すのは画面からだけ（4-3 の所有者はそのまま）。

#### 態（3-3 の表の該当分）

| 態 | `code` | いつ |
|---|---|---|
| **415** | `ywk_import_json_only` | `Content-Type` が `application/json` でない（multipart・form も同じ） |
| **403** | `ywk_browser_origin` | `Origin` か `Referer` が付いている＝**いちばん先に見て、何も書かずに断る** |
| **413** | `ywk_import_too_large` | 音声が 32 MiB 超（**base64 の長さで解く前にも見る**＝大きな文字列を展開しない） |
| **400** | `ywk_import_bad_audio` | base64 が解けない／先頭のバイトが `format` と合わない |
| **400** | `ywk_import_bad_name` | 名付けの規則に外れる（空・64 字超・制御文字・予約名） |
| **400** | `ywk_unknown_field`・`ywk_type_error`・`ywk_invalid_enum`・`ywk_out_of_range`・`ywk_invalid_body` | 白名簿の外の鍵・型違い・知らない `format`・`caption`／`client` の長さ・JSON が壊れている |
| **409** | `ywk_voice_exists` | 同じ名の話者が**既に居る**／**受け箱で待っている**（`queued`／`registering`） |
| **404** | `ywk_import_unknown` | `GET /ywk/voices/import/{id}` の id が受け箱に無い（**形が違う id も同じ**＝路を組み立てさせない） |

題目（4-5）＝`受け取ると202で2檔が置かれる`／`受け取っても話者台帳には1行も書かない`／
`状態の口に件数が載る`／`受け取った直後の状態はqueued`／`受ける形は5つ`／
`ブラウザ由来の要求は403で何も書かない`／`multipartは415`／`未知の欄は400`／
`解けないbase64は400`／`形と中身が合わなければ400`／`大きすぎれば413`／`解く前に大きさを見る`／
`名付けの規則はランチャと同じ`／`通らない名は400`／`既にいる話者と同じ名は409`／
`受け箱で待っている名と同じなら409`／`決着のついた受け箱は重複にしない`／
`ランチャが進めた状態がそのまま見える`／`読めない状態は失敗と読む`／`知らないidは404`／
`路を遡るidは口に届かない`／`エラーの本文に絶対パスが0件`。

題目＝`norefのfalseは参照ではない`／`一覧の先頭にデフォルトが常在する`／`voicesjsonが無くてもデフォルトで合成200`／
`voicesjsonが壊れても500ではなく1件と理由`／`一覧にnoneが0件`／`noneの別名は正規化されて200`／
`一覧の応答に絶対パスが0件`／`日本語話者名で合成200`／`上流の書き込み3口が外れている`／
`一覧にlatentとlatentstaleが載る`／`焼いた話者はrefwavではなくreflatentで鳴る`／
`潜在は一覧に話者として増えない`。

---

## ⑸ パラメータ（`GET /params`）

**上流の `/openapi.json` は既定 0 欄・範囲 0 欄・説明 0 欄で使えない。配布版が `/params` を建て、
本体はこれ 1 本を読んで `ParamDescriptor` を組む。**

- 上流の openapi には `IrodoriOptions` 44 欄が載るが、**`default` 0・`minimum`/`maximum` 0・
  `description` 0**（実射・機械集計＝`research/lab/notes/37` §1-2）。範囲があるのは
  `SpeechRequest.speed`（0.25〜4.0）と `input`（1〜4096）だけ。
- **既定値は 3 層**（dataclass 43 欄／`IRODORI_DEFAULT_*` 22 欄／要求本文）で、**env で動く**
  （`config.py:47-72`）。だから「本体に固定表を持つ」は運用で嘘になる。
  **`/params` が返す `default` は、起動中のプロセスの実効値**（env 反映後）である。
- **モデル未読込でも 200・≤ 100 ms**。checkpoint 依存の値（`max_text_len`・`max_caption_len`・
  `ref_max_seconds`）は**読込前は `null`** で、`model_loaded: false` が立つ。

### 5-1 応答の形

> **抜粋である**（設計書 §4-2 の逐語に、v2.2.0 で足した `model`・`effective`・`rules.captions`・`rules.emoji` を書き入れた）。
> 値は v4 で動いているときの物（v5 での違いは 5-4）。`…` は省略の印であって、実際の応答には現れない。
> 末尾の `planned` の `（§6）` は設計書の節番号を指す＝**本書では⑺**である。

```json
{"schema": 1, "engine": "irodori-ywk", "model": {"family":"v4","name":"Aratako/Irodori-TTS-v4.1-Small"}, "model_loaded": false,
 "checkpoint": {"hf": "Aratako/Irodori-TTS-v4.1-Small", "max_text_len": null, "max_caption_len": null, "ref_max_seconds": null},
 "request": {"input": {"type":"string","max_length":4096}, "speed": {"type":"number","default":1.0,"min":0.25,"max":4.0,"step":0.05,"description":"読む速さです。大きいほど速く、小さいほどゆっくりになります（1.0 がふつう）。","note":"duration_scale を speed で割って尺に効かせる…"},
             "voice": {"type":"string","default":"デフォルト","default_source":"ywk","required":false,"nullable":false,"description":"読み上げる声を選びます。「デフォルト」は、音声ファイルを使わない Irodori-TTS 自身の声です。","note":"話者名（GET /v1/audio/voices の id）。…voice を省くと IRODORI_DEFAULT_VOICE が使われる…（decisions.md 45）"},
             "response_format": {"type":"enum","default":"wav","enum":["wav"]}},
 "irodori": [
   {"key":"caption","type":"string","default":"","nullable":true,"exposed_to_ywk":true,"group":"emotion","label":"演技指示（キャプション）","description":"…","max_length":2048,"note":"空文字・空白のみ＝未指定（wrapper が欄ごと畳む）"},
   {"key":"num_steps","type":"integer","default":40,"min":1,"max":120,"step":1,"nullable":false,"exposed_to_ywk":true,"effective":true,"presets":[10,40],"group":"quality","label":"声の作り込みの回数","range_source":"上流 gradio_app.py のスライダ（UI の範囲であって検査ではない）（:481・minimum=1 maximum=120 step=1）"},
   {"key":"cfg_scale_text","type":"number","default":3.0,"min":0.0,"max":10.0,"step":0.1,"nullable":false,"exposed_to_ywk":true,"group":"emotion","label":"感情表現の強さ","description":"大きいほど本文どおりに読み、絵文字の表情も強く出ます。上げすぎると不自然に、1 より下げると本文どおりに読みにくくなります。","note":"本文条件（本文の文字列そのもの＝挿した絵文字を含む）への追従の強さ。発音・滑舌が弱いときに少し上げる。0 は本文条件の誘導を切る（実用下限は 1.0 付近）。本体はこの欄を「感情表現の強さ」の表示名で出し、IsEmotion を立てて「感情」の帯に置く（decisions.md 100・表示名は AivisSpeech の intonationScale と同じだが帯は違う＝Aivis は基本帯・目盛りは互換でない＝Aivis 0〜2 中立 1.0／Irodori 0〜10 中立 3.0）。0 は本文 CFG の枝そのものを外す（上流 rf.py:264 has_text_cfg = cfg_scale_text > 0）＝表情が薄くなるのではなく本文への追従が弱る。caption／cfg_scale_caption は演技指示の欄（caption を使うときだけ意味がある）。decisions.md 99","range_source":"上流 gradio_app.py のスライダ（UI の範囲であって検査ではない）（:520-526）"},
   {"key":"t_schedule_mode","type":"enum","default":"…","enum":["linear","sway"], …},
   …（`IrodoriOptions` 44 欄を全部載せ、末尾に配布版の 2 欄 `voice_caption`・`instructions` を足す＝46 行。既定は **env 反映後の実効値**＝`settings.default_*` があればそれ、無ければ `SamplingRequest` の dataclass 既定。`cfg_scale_caption` は Server 実効値 3.0 を採り、gradio 4.0 は `note` に残す。`speaker_kv_min_t` は「`speaker_kv_scale` 指定時のみ 0.9 に解決」を `note` に書く）
 ],
 "rules": {"priority": "irodori.X > top-level X > env", "literal_must_be_nested": ["t_schedule_mode","decode_mode","cfg_guidance_mode"],
           "voice_and_no_ref_exclusive": true, "voice_and_reference_exclusive": ["ref_wav","ref_wavs","ref_latent","ref_latents","ref_embed"],
           "unknown_field": "400", "out_of_range": "400", "null_means_unset": true,
           "null_normalized_by_wrapper": ["ref_normalize_db","max_ref_seconds","first_sentence_chunk_min_chars"],
           "empty_string_means_unset": ["caption","seed","voice_caption","instructions"],
           "no_ref_voice_aliases": ["no-ref","no_ref","none","null","text-only"], "default_voice": "デフォルト",
           "exposed_to_ywk": ["caption","cfg_scale_caption","cfg_scale_speaker","cfg_scale_text","num_steps","seed","speed","sway_coeff","t_schedule_mode","voice"],
           "captions": {"single":"caption","pair":["voice_caption","instructions"],"when_both":{"v4":"single","v5":"pair"}},
           "emoji": {"passthrough":[…45 種…],"others":"removed","nothing_to_pronounce":"silent_wav_200"}},
 "prefetch": {"available": false, "planned": "/ywk/prefetch（§6）"}}
```

### 5-2 本体の `ParamDescriptor` への写像

| `/params` の `type` | 本体の `ParamKind` | 使う欄 |
|---|---|---|
| `number` | **Number** | `min`・`max`・`step`・`default`（`Core/Models/Capabilities.cs:47-62` の Number 用任意欄がそのまま埋まる） |
| `integer` | **Number** | 同上（`step: 1`） |
| `enum` | **Choice** | `enum`（選択肢）・`default` |
| `boolean` | **Flag** | `default` |
| `string` | **Text** | `caption`・`seed` など。`max_length` があれば入力長の上限に |

- **本体が写すのは `exposed_to_ywk: true` の欄だけ**（8 欄＋`voice`・`speed`）。
  46 行を全部 UI に出すのではない＝`ref_wav`・`ref_latent`・`ref_embed`・`lora_adapter` のような
  パス欄や `duration_scale`（`speed` と除算合成される）は `exposed_to_ywk: false` で、
  配布版の UI（上級者向け `advanced` 群）だけが扱う。
- **`cfg_scale_text` は本体の「感情表現の強さ」**（`decisions.md` 99）＝本体はこの欄を表示名「感情表現の強さ」で出す
  （表示名は `/params` の `label` をそのまま `DisplayName` に・Number・0.0〜10.0・step 0.1・**既定は `/params` の `default`**＝
  現在 3.0・`IRODORI_DEFAULT_CFG_SCALE_TEXT` で動くので焼かない）。**`IsEmotion` を立てる＝本体の「感情」見出しの帯に出す**（`decisions.md` 100・司令官の裁定）。
  表示名だけ AivisSpeech の `intonationScale` と同じで、帯は違う（Aivis は基本帯）。
  **表示名だけが同じで目盛りは互換でない**（Aivis 0〜2 中立 1.0／Irodori 0〜10 中立 3.0）・本体にマスター感情の写像は無く、値はエンジンごとに独立。
  意味＝本文条件（挿した絵文字を含む本文そのもの）への追従の強さ（上流 `docs/parameters.md:129`・README「Emoji-based Style Control」）＝
  **0 は本文 CFG を切る**（表情が薄くなるのではなく本文への追従が弱る＝上流 `rf.py:264`・実用下限 1.0 付近）。
  `caption`（演技指示）と `cfg_scale_caption` は演技指示の欄＝caption を使うときだけ意味がある。
  **この欄を「CFG 強度」の名では出さない**（`cfg_scale_caption`・`cfg_scale_speaker` の `label` は「CFG 強度（…）」のまま）。
  `group` は配布版自身の UI 用＝本体は帯の判断に使わない（`caption`・`cfg_scale_text`・`cfg_scale_caption` の 3 欄が `group:"emotion"`・
  `max_caption_len` も同じ群に居る＝群は本体の帯ではない）。
  **`description` は `NoteToolTip` に写してよい・`note` は写さない**（実装席向けの注記＝裁定番号や上流の行番号を含む）。
  **`exposed_to_ywk: true` の欄（`request` の `voice`・`speed` も）の `description` は、利用者がそのまま読む文**＝
  何が変わるか・どちらに動かすとどうなるかを 1〜2 文で書く。ほかの設定は `label` の名で呼び、欄名・檔名・行番号・状態コードは
  `note` に置く（v2.2.1 から。それより前の版の `description` には実装の説明が混じる）。`exposed_to_ywk: false` の行の
  `description` は開発者向けのまま。
  **`label` も、何が変わるかが名前から分かる日本語にする**（v2.2.1・本体の初見の検分で「何の歩数か分からない」「予約の設定に見える」と出た為）＝
  `num_steps`「声の作り込みの回数」・`t_schedule_mode`「作り込みの進め方」・`sway_coeff`「sway の配分の強さ」・`cfg_scale_caption`「演技指示の効きの強さ」・
  `cfg_scale_speaker`「声の似せ方の強さ」・`seed`「読み方を決める番号（シード）」。**鍵（`key`）は変えていない。**
  v5 で効かない欄（`effective: false`）の `description` は、「GPU で動かすときの、…です。」と何の設定かを先に言い、続けて
  「「CPU（高速）」では使わない設定です。動かしても声は変わりません。」と書く。
  ただし本体の Number の帯は現状 `Note`／`NoteToolTip` を出さない（出るのは Text だけ＝`TextParamViewModel.cs:82-83`）＝出したいなら本体側の 1 手が要る。
- **`exposed_to_ywk: true` の欄に `default: null` は 0 件**（「既定が決まっていない」を返さない）。
  `caption`・`seed` のように「未指定」が意味を持つ欄は `default: ""`＋`nullable: true` で表す
  （`""` を送り返しても 400 にならない＝⑶ 3-1）。
- **`nullable` は全行（46）に載る**＝`true` なら「欄を出さない・`null` を送る＝上流の既定」。
- **範囲の出所を明示する**＝`range_source` に「上流に範囲検査は無い／gradio スライダ由来／配布版の推奨」の
  別を書く。上流が保証していない数字を、出所を伏せたまま本体の UI に名乗らせない。
- 型・enum は上流 openapi と起動時に突合し、差があれば stderr に 1 行出す（上流追随の腐り検知）。

### 5-3 既知の落とし穴（本体の表示に効く）

- **`cfg_scale_caption` は env を持たず、`default_cfg_scale_text`（3.0）を流用する**
  （`app.py:932-938`）＝`IRODORI_DEFAULT_CFG_SCALE_TEXT` を動かすと caption 側の既定も一緒に動く。
  gradio の初期値は 4.0（`gradio_app_voicedesign.py:538-544`）＝**UI と API で既定が違う**。
  `/params` は Server の実効値 3.0 を採り、gradio の 4.0 は `note` に残す。
- **`speaker_kv_min_t`** は `speaker_kv_scale` を指定したときだけ 0.9 に解決される＝`note` に書く。
- **`speaker_uncond_mode`** は HTTP から触れない（`ref_embed` のときだけ効く）。
- `max_text_len`・`max_caption_len` は checkpoint のメタデータ由来（`docs/parameters.md:49-50`）＝
  **モデルを読まないと分からない**。固定表に書くと必ず嘘になる。

### 5-4 モデルの系統で変わる所（v2.2.0・`docs/design/cpu-fast.md` §4）

**行も、本体に見せる 10 個（`rules.exposed_to_ywk`）も、`default` も、系統で変わらない。変わるのは次の 6 つだけ。**

| 欄 | v4 | v5 |
|---|---|---|
| `model`（`sound_key`・`render` は⑹ 6-2） | `{"family":"v4","name":"Aratako/Irodori-TTS-v4.1-Small", …}` | `{"family":"v5","name":"dena-ai/Irodori-TTS-v5-Small-PDD-4step", …}` |
| `irodori[].effective` | 全行 `true` | 使わない行と断る行は `false`（⑶ 3-6 ⑵） |
| `rules.emoji` | `passthrough` に 45 種 | `passthrough: []`・**`mapped_to_tags`** に 45 種（タグへ置き換える絵文字） |
| `checkpoint.hf`・長さの上限 | 実効のチェックポイント | v5 の配布元の名・読込後は `max_text_len` 1024／`max_caption_len` 256 |
| `input`・`caption`・`speed` の `description` | v4 での効き方の文 | v5 での効き方の文 |
| 本体に見せる欄のうち `effective: false` の 6 欄の `description` | v4 での効き方の文 | 6 欄とも「「CPU（高速）」では使わない設定です。動かしても声は変わりません。」（v2.2.1 から） |

- **`effective`**（`bool`・`irodori` の全行）＝**いまのモデルでその欄が効くか**。**欄が無い（v2.1.4 以前）＝`true`**。`false` の行も受けて
  検査する（⑶ 3-2）。`description` は系統で変わるので、**系統が変わったら読み直す**。**本体は、効かない欄のつまみを灰色にしてもよいし、今までどおり出したままでもよい**。
- **`num_steps` の `default` は v5 でも 40 のまま**＝実際は 4 ステップで動くが、4 とは名乗らない（本体が 4 を覚えて送り返し、
  v4 に戻ったときに 4 ステップで読んでしまうため）。「`default` は実効値」（⑸ の冒頭）の**ただ 1 つの例外**は、この
  「`effective: false` の行」である。
- **`rules.captions`**＝`single`（従来の 1 本の欄名）・`pair`（2 本立ての欄名・この順でつなぐ）・`when_both`（両方来たときに
  系統ごとにどちらを使うか）。**この欄が在る＝2 本立てを受ける版**（在り処は系統に依らない）。
- **`voice_caption`・`instructions` の行は `exposed_to_ywk: false`**＝`exposed_to_ywk` の欄から入力欄を自動で組む今の本体に、
  知らない入力が 2 つ生えないようにするため。2 本立ての画面を出したい本体は、`rules.captions` を見て自分で足す。
- `/openapi.json` に、この 2 欄は載らない（上流の写しのまま）＝正は `/params`。

題目＝`paramsはモデル未読込でも200`／`exposedtoywkの欄にdefaultnullが0件`／
`nullableが全44欄に載る`／`caption と seed の空文字既定が往復する`／`paramsは44欄を全部載せる`（いまは上流の 44＋配布版の 2＝46）／
5-4 の釘＝`tests/contract/test_model_family.py`・`tests/contract/test_params.py`。

---

## ⑹ 実 device の可視化（`GET /ywk/status`）

**「いま何で動いているか」は上流からは取れない。配布版が実 device を実測して返す。**

> **設計書 §4-3 の逐語**。`"cuda:0"|null` の縦棒は**その欄が null を取りうる**ことを示す型の記法で
> あって、応答本文にこの文字が入るわけではない。`…` は省略の印である。

```json
{"engine":"irodori-ywk","version":"<配布版の版>","upstream":{"irodori_tts":"8224daf","server":"841fb7c"},"model":{"family":"v4|v5","name":"<配布元の名>"},"host":"127.0.0.1","port":18088,"runtime":{"loaded":bool,"loading":bool,"error":str|null},"device":{"configured":"cuda:0","actual":"cuda:0"|null,"name":"NVIDIA GeForce RTX 3090"|null,"uuid":"…"|null,"pci_bus_id":"…"|null,"precision":"bf16"},"torch":{"version":"2.10.0+cu130","cuda":"13.0","hip":null},"voices":{"count":13,"dir":"<絶対パスは出さない・末尾 1 段のみ>"},"dictionary":{"file":"dictionary.json","entries":2,"error":null},"warmup":{"state":"idle|running|done","shots":0}}
```

- **`dictionary`（v2.0.11・`decisions.md` 166）**＝配布版の辞書（⑶ 3-1）の件数と、檔が読めないときの理由 1 行
  （`error`・絶対パスは出さない）。**欄を足すだけなので `schema` は上げない**（⑻）。本体は読まなくてよい。
- **`model`（v2.2.0）**＝いまのモデルの系統＝**6-2**。

- **`device.actual` はモデル読込後に実測した値**（`next(model.parameters()).device`・
  `torch.cuda.get_device_properties(idx).uuid`）＝**設定値の echo ではない**。**未読込なら `null`**。
  上流の `/health.model.model_device` は素の echo で、`auto` は `auto` のまま返る
  （`app.py:173`・`research/lab/notes/14` §7）。
- **GPU の同定は UUID（と PCI bus id）で行う**。index は再起動で変わりうる
  （`CUDA_DEVICE_ORDER` の既定は `FASTEST_FIRST`・nvidia-smi 自身が再起動間の一貫性を保証しないと明記）。
  torch は CUDA でも AMD でも `uuid` と `pci_bus_id` を持つ。
- **`device.pci_bus_id` は `string|null`**（`decisions.md` 87 ⑵）。**torch は CUDA でも ROCm でも
  `int` を返す**（gfx1151 の実射で `197`・RTX 3090 の実射で `1`＝`decisions.md` 75 ⑷）＝
  両者は同じ C++ binding 1 つで、torch 自身も整数として扱い（`torch/numa/binding.py` の
  `f"{bus:02x}"`）、型 stub（`torch/_C/__init__.pyi` の `_CudaDeviceProperties`）はこの属性を
  宣言してすらいない。そのまま出すと本体・ランチャの同じ 1 欄が**数**のまま流れるので、
  **wrapper が `str()` を掛けて必ず文字列にする**（属性が無い・未読込なら `null` のまま）。
  〔便 D（2）の是正＝1 巡目の「CUDA 側は文字列」は席が足した推測で、裁定 87 ⑵ 自身は
  「ROCm は int を返す」としか言っていない。実測は上のとおり両方 int。〕
- **精度は device と連動**＝GPU→`bf16`・CPU→`fp32`（`decisions.md` 7）。**CPU（高速）だけは `int8`**（v2.2.0・固定・下の `variant`）。
  上流は **CPU×bf16 を起動時に `ValueError` で弾き**（`inference_runtime.py:306-310`）、
  **fp32×GPU 不在は黙って CPU に落ちて 200 を返す**（2 文字・10 steps で 267 秒＝340 倍の実測）。
  配布版は `cuda` 指定で `torch.cuda.is_available()` が偽なら**起動前に理由 1 行で exit 2** にする。
- **絶対パスは出さない**（`voices.dir` は末尾 1 段だけ）。
- 上の逐語に**足した欄**（**欄を足すのは `schema` を上げない**＝⑻）：
  - **`pid`**（`int`）＝**この応答を返した個体の pid**（便 D（2）の是正で追加）。
    要る理由＝**既にそのポートを握っている個体が居れば、同じ形で答えてくる**。
    〔**裁定 105（ポート先行）で窓は縮んだが閉じていない**＝1 巡目の理由は「`preload=true`
    （裁定 7）はモデルを載せてから bind するので、起動の 20〜28 秒（gfx1151 の実測）の間は
    別の個体が同じポートを握って同じ形で答えられる」だった。`preload=false` の今は自分の子が
    1 秒以内に bind を試みるが、**先客が居れば子は bind に失敗して落ちる**＝その間ずっと
    先客の応答が返る。〕ランチャは
    自分が起こした子の pid と突合し、違えばその標本を採らない（状態帯＝裁定 67 ⑶ に他人の
    GPU メモリを出さず、`Ready` にも上げない）。**欄が無ければ突合しない**＝古い個体・上流の
    素の Server を「別人」と読まない。パスでも秘密でもない（OS のタスク一覧と同じ数）。
  - `voices.error`（`string|null`）＝`voices.json` が読めないときの理由 1 行（⑷ の「0 件＋理由」の相方）。
  - **`voices.inbox`**（`int`）＝**ほかのアプリから受け取って、まだ話者にしていない参照ボイスの件数**
    （`queued`＋`registering`＝⑷ 4-5・裁定 160）。配布版のランチャは 2 秒ごとの標本でこの数を見て、
    正なら受け箱を片付ける（**口は増やさない**＝新しい問い合わせを 1 本も足さない）。
    **本体は読まなくてよい**＝渡した 1 件の今は `GET /ywk/voices/import/{id}` で読む。
    **欄が無い個体（v2.0.6 以前）は 0 と読む**＝欄の無い個体を「待っている物がある」と読まない。
    `count` の後ろではなく **`error` の後ろに足す**＝既存の並びを動かさない。
    **欄を足すだけなので `schema` は上げない**（⑻）。
  - **`memory.limit`**（`int|null`）＝設定「GPU メモリの上限」を wrapper が写した値（バイト・6-1・裁定 160・v2.0.7）。
    **無ければ `null`（0 ではない）**＝欄が無い個体（v2.0.6 以前）も「上限なし」と読む。**本体は読まなくてよい**
    （診断と道具のための欄）。`memory` の中の `gpu_used` の後ろ。`schema` は上げない（⑻）。
  - **`variant`**（`string`）＝ランチャが起こしたビルドの名前。既定 **`"cuda"`**（`decisions.md` 4）・
    CPU 版は `"cpu"`・Radeon 版は `"rocm-gfx1151"`（`decisions.md` 5＝**arch を名乗る**。
    確認済みは gfx1151 だけで、他 gfx は未検証）・**CPU（高速）は `"cpu-fast"`**（v2.2.0）。env `YWK_VARIANT` の値をそのまま返す。
    **これは「何で組んだか」の名前であって能力ではない**＝実際に載った device は `device.actual`・モデルの系統は `model.family`
    （`variant` の綴りから系統を当てない）。
    **`"cpu-fast"` のときの値**＝`device.actual` `"cpu"`・`device.precision` `"int8"`・`device` の `name`／`uuid`／`pci_bus_id`／`hip`／
    `gcn_arch` は `null`・**`torch` は object のまま中の 3 つ（`version`・`cuda`・`hip`）が `null`**（torch を使わない）・`memory` の数値 6 欄は
    `null`（6-1）・`gpu_pressure` は動かない（`ok`・0・`null`）。`pid` は今までどおり、この口を開いているプロセスの番号。
  - **`device.hip`**（`string|null`）＝`torch.version.hip`。**`device.gcn_arch`**（`string|null`）＝
    `torch.cuda.get_device_properties(i).gcnArchName`（例 `"gfx1151"`）。**ROCm の torch は device type を
    `cuda` と名乗る**ので、CUDA 機と Radeon 機を分けるのはこの 2 欄である（CUDA ビルドでは
    `gcnArchName` 属性が無い＝両方 `null`・CPU に載っているときも `null`）。
    実測の形＝`research/lab/notes/29-gpu-designation-lab.md` :317。
  - **`precompute`**（`object`）＝⑺ 7-3 の参照潜在の事前計算の記録。`warmup` と同じ形の
    走行記録で、**欄は `state`／`id`／`done`／`total`／`last`／`error`**
    （＋`elapsed_s`・内訳 `built`／`reused`／`skipped`／`failed`）。
    **`state` は `idle|running|done|failed|cancelled`**。走ったことが無ければ
    `{"state":"idle","id":null,"done":0,"total":0,…}`。**変種に依らず必ず在る欄**で、
    CUDA 版では既定で `idle` のまま（⑷ 4-4）。
  - **`memory`**（`object`）＝GPU メモリと潜在の大きさ（`decisions.md` 87 ⑴・67 ⑵⑶）＝**6-1**。
  - **`requests.in_flight`**（`int`）＝いま走っている本物の `POST /v1/audio/speech` の数。
    暖機・事前計算は数えない（⑺ 7-2 の優先度判定と同じ計数）。欄が無い個体（v1.1.0 以前）は
    **0 と読む**（`decisions.md` 130 Q4 で追加＝配布版のランチャは、本体が読み上げに使っている間
    〔しゃべらせる〕を押せなくする。**本体はこの欄を読まなくてよい**）。
    **誰の射でも数える**＝ランチャ自身の〔しゃべらせる〕も同じ `POST /v1/audio/speech` を撃つので
    同じ数に乗る（wrapper は発信元を区別しない）＝**読む側が自分の射を引く**
    （配布版のランチャは自分が走っている間の標本を「本体が使っている」と読まない）。
    **累計（`total`）は足さない**＝ランチャ自身の射・第三のクライアント・落ちた射／SSE の中断が
    区別できず、引き算がずれて嘘の 1 行になる（`docs/design/v2-spec.md` §8 Q4）。
  - **`synthesis`**（`object`）＝**「生きているが合成が壊れている」の申告**（v2.0.12・2026-12-22 の事故と
    2026-12-23 の裁定）。形＝
    `{"broken":bool,"reason":"…|null","consecutive_failures":int,"last_ok_at":"…|null","last_error_at":"…|null"}`。
    - **`consecutive_failures`**＝最後の成功の後に続いた失敗の数（**成功 1 回で 0 に戻る**）。
    - **`broken`**＝`consecutive_failures` が **3 以上**で `true`。**1 回の失敗では `true` にならない**
      ＝健全な個体を 1 回の失敗で外させない、という `runtime.error` の作り（下）と同じ向き。
      **これは手掛かりであって、判定ではない**＝GPU メモリの一時的な不足や、1 人の話者の素材の壊れでも
      3 回続けば立つ（健全な個体でも立ち得る）。**利用側は、自分で 1 回確かめてから決める**
      （例＝既定の話者で短い合成を 1 回。通れば使える）。
    - **下りるのは成功が 1 回来たときだけ**（時間では下りない）＝だから `broken` を見て要求を
      止めてしまうと、**二度と下りない**。上の「自分で 1 回確かめる」はこのためにも要る。
      時間で下ろさない理由＝誰も試していない個体について「直った」と言うことになるから。
    - **`reason`**＝`broken` の間だけ、直近の失敗の理由 1 行（`型名: 文`・絶対パスは `<path>` に畳む）。
      `broken` でなければ `null`。
    - **`last_ok_at`／`last_error_at`**＝UTC の ISO 8601（秒まで・末尾 `Z`）。無ければ `null`。
    - **数える物**＝本物の `POST /v1/audio/speech` が **サーバー側の理由の 5xx** で終わった回
      （SSE は `type:"server_error"`・`code:"stream_error"` の error フレームと、流れそのものが折れた回）。
    - **数えない物**＝4xx・**503**（混雑と読込待ち＝忙しいだけ）・相手が切った回・無音の応答
      （絵文字だけの入力＝合成していない）・暖機と事前計算の射（それぞれの欄が持つ）。
    - **見えない物**＝**固まった合成**（GPU が応答せず 1 射が終わらない）。例外にならないので数に
      入らず、後続は 503（混雑）になる＝`synthesis` は動かない。手掛かりは `requests.in_flight` が
      1 のまま戻らない事と、利用側の期限切れである。
    - **`runtime.error` の意味は動かさない**＝あちらは「モデルが載らなかった」だけを言う欄のまま
      （載っている個体の合成が 5xx で落ちても `runtime.error` は `null`）。
    - **本体は読まなくてよい**。読むなら「欄が無ければ今までどおり・`broken == true` は**手掛かり**＝
      試しの合成 1 回で決める」。自前の閾値を使うなら `consecutive_failures` を読む。**欄が無い個体（v2.0.11 以前）は
      「壊れていない」と読む**。`requests` の後ろ・`warmup` の前。`schema` は上げない（⑻）。
  - **`gpu_pressure`**（`object`）＝**「GPU メモリが足りず、読み上げが遅くなっている」の申告**（v2.1.4・
    `decisions.md` 172）。ほかのプログラムが GPU メモリを取ると、合成は**失敗せずに**数倍〜十数倍遅くなる
    （RTX 3090 で実測＝空き約 1.7 GiB で 0.78 秒 → 9.4〜11.6 秒・満杯を越えて Windows がこのプロセスの
    メモリを追い出した回は 3.2〜3.6 秒）。その間も `runtime` は載ったまま・`synthesis` は無傷なので、この欄で名乗る。

    ```json
    {"state":"ok|slow","cause":"vram_full|evicted"|null,"affected_total":int,"affected_consecutive":int,
     "slow_count":int,"slow_since":"…Z"|null,
     "last_affected_at":"…Z"|null,"last_checked_at":"…Z"|null,"last_ratio":3.8|null}
    ```

    - **当たりと数えるのは、次の 2 つが両方そろった合成だけ**＝⑴ **遅い**（同じくらいの長さの音にいつも
      かかる時間の 3 倍を超えた。比べる相手がまだ無い個体では、音の長さの 1.5 倍を超えて、かつ 2 秒以上）
      ⑵ **GPU メモリの空きが全体の 10 % 未満**。遅いだけ・満杯なだけの回は数えない。
      空きは `torch.cuda.mem_get_info` と、Windows の計数（`GPU Adapter Memory\Dedicated Usage`＝その板の
      全プロセス分）の**少ない方**で見る＝Windows では前者がほかのプロセスの分を含まない（RTX 3090・cu130 で
      実測＝別のプロセスが 3 GiB 取っても動かない）。だから 6-1 の `gpu_free` が空いて見える回でも立つ。
      計っているのは合成そのもの＝順番待ち・モデルの読込・音の符号化は入らない。
    - **`state`**＝当たりが **2 回続くと `slow`**、当たらない合成が **2 回続くと `ok`** に戻る。
      **時間では戻らない**＝読み上げが途絶えると `slow` のまま残る。古いかどうかは `last_checked_at` で見る。
    - **`cause`**＝直近の当たりの原因の**符号**（文ではない）。`vram_full`＝GPU メモリが満杯に近い／
      `evicted`＝Windows がこのプロセスの分を GPU メモリの外へ追い出している。まだ 1 度も無ければ `null`。
      `ok` に戻っても消えない。**値は後の版で増えうる**＝知らない値は「原因は不明」と読む。
    - **`affected_total`**＝**この読み上げのプロセスが起きてから**の当たりの数。**`affected_consecutive`**＝
      いま続いている当たりの数（当たらない合成 1 回で 0）。
    - **`slow_count`**＝`state` が `ok` から `slow` へ移った回数。**ときどきしか読まない側も、2 回の読みの間に
      始まって終わった短い `slow` を、この数の増えで知れる**。**`slow_since`**＝いまの `slow` に入った時刻
      （`ok` の間は `null`）。
    - **この口（18088）の数と記録は、どれも「この読み上げのプロセスが起きてから」**＝休止・GPU の切り替え・
      開き直しで全部まっさらに戻る。制御の口（⑽ 10-2）も同じ＝**通しの数が要る側は、自分で足す**
      （数が前に読んだ値より減っていたら、プロセスが起き直した＝その値を丸ごと足す）。
    - **`last_affected_at`**＝直近の当たりの時刻。**`last_checked_at`**＝当たり外れを判じた直近の合成の時刻。
      どちらも UTC の ISO 8601（秒まで・末尾 `Z`）。**`last_ratio`**＝直近の当たりが、いつもの何倍かかったか
      （小数 1 桁。比べる相手が無かった回は音の長さとの比）。
    - **判じる物**＝音が返った非ストリームの `POST /v1/audio/speech` だけ。SSE・失敗した回・無音の応答・
      暖機と事前計算は判じない（暖機は比べる相手の種にだけ使う）。
    - **動かない個体**＝CPU で動いている個体と、env `YWK_GPU_PRESSURE=0` で切った個体。
      **欄は在り、`ok`・0・`null` のまま**。
    - **立たないことがある個体**＝Windows の計数が読めない機体と、GPU メモリがメインメモリと共有の Radeon
      （torch の言う全体が「専用」の枠より大きいので、専用の枠が埋まっても 10 % 未満にならない）。
      `ok` は「奪い合いが無い」の証ではない。
    - **利用者に見せる文は、読む側（クライアント）が自分で作る**＝ここには符号と数しか載せない。
    - **読まなくてよい欄**＝足しただけで、ほかの欄の意味は 1 つも動かない。欄が無い個体（v2.1.3 以前）は
      「申告が無い」と読む。`synthesis` の後ろ・`warmup` の前。`schema` は上げない（⑻）。
      制御の口（⑽ 10-2）の最上段にも**同じ物の写し**が載る。
- **`warmup` は⑺ 7-2 の暖機の記録**に育った（便 C）。便 A が約束した `state`・`shots` の 2 欄は
  そのままの意味で残っている。
- **Radeon 版は精度が bf16 に固定**（`decisions.md` 5・36）＝`IRODORI_MODEL_PRECISION=fp32` を
  載せて `rocm-*` を起動すると、**上流を import する前に理由 1 行で exit 2** する
  （`IRODORI_MODEL_DEVICE=cpu` のときだけ fp32 を許す）。根拠＝同一形状 1 発目が
  fp32 32.1 s 対 bf16 2.84 s（`research/lab/notes/40-rocm-warmup.md` §8）＝MIOpen が
  workspace 0 の遅い solver に落ちるため、fp32 の decode は CPU より遅い。
- **Radeon 版は MIOpen の db を利用者データ配下に置く**＝`MIOPEN_USER_DB_PATH`＝
  `<YWK_DATA_DIR>/miopen/db`・`MIOPEN_CUSTOM_CACHE_DIR`＝`<YWK_DATA_DIR>/miopen/cache`（`setdefault`）。
  この db は**プロセスを跨いで効く**（空 db の 1 発目 11.2 s → 既存 db 2.5 s＝`40` §5）。
  本体には見えない（`/ywk/status` はパスを載せない）が、暖機の効きが再起動後も残る根拠はここ。
- **本体は device を要求 JSON に載せない**。device は Server プロセスの env
  （`IRODORI_MODEL_DEVICE`／`IRODORI_CODEC_DEVICE`）だけで決まる＝1 プロセス 1 デバイス。
  ランチャで選んだ GPU が**暗黙に**使われる（`decisions.md` 15・⑼ の D-7）。
  `/ywk/status` は**表示と記録のため**の口であって、切り替えの口ではない。
  **切り替え・休止・復帰の口は ⑽（制御の口・18089）**に在る（v2.1.0 から）。
- **v2.1.0 で `/ywk/status` に足した 2 欄（⑽・`schema` は上げない）**：
  - **`control`**（`object`）＝`{"port":18089|null}`。**ランチャが実際に開いた制御の口の番号**
    （ランチャが env `YWK_CONTROL_PORT` で wrapper に渡した値）。開けなかった・渡されていない
    ときは `null`。**欄そのものが無い個体（v2.0.12 以前）は「制御の口が無い版」**である。
  - **`device.id`**（`string|null`）＝⑽ 10-3 の一覧と同じ GPU の id（ランチャが env `YWK_GPU_ID` で
    渡した値の写し）。渡されていなければ `null`。

### 6-1 `memory`＝GPU メモリと潜在の大きさ（`decisions.md` 87 ⑴）

**ランチャが常時（2 秒ごと）読む欄**（`decisions.md` 67 ⑶）。**単位はすべてバイト。**

```json
{"device":"cuda:0"|"cpu"|null,"allocated":int|null,"reserved":int|null,"max":int|null,
 "gpu_total":int|null,"gpu_free":int|null,"gpu_used":int|null,"limit":int|null,
 "latents":{"<話者 id>":int,…},"latents_total":int,"sampled_at":"<ISO 8601・UTC・末尾 Z>"}
```

| 欄 | 何を測っているか | 出所 |
|---|---|---|
| `device` | いま測っている device＝`device.actual` と同じ値。未読込は `null` | 実測（⑹） |
| `allocated` | **このプロセスが今つかんでいる量**（ランチャの表示＝**使用量**） | `torch.cuda.memory_allocated` |
| `reserved` | **このプロセスが OS から取り上げてある量**（同＝**占有量**）。`allocated` **以上**（等しくもなる＝読込前はどちらも 0） | `torch.cuda.memory_reserved` |
| `max` | このプロセスの `allocated` の**累積ピーク**（プロセス起動以来） | `torch.cuda.max_memory_allocated` |
| `gpu_total` | **wrapper の torch／HIP から見た値**（裁定 110＝下の註） | `torch.cuda.mem_get_info`（**ROCm も同じ口**） |
| `gpu_free` | 同上（空き） | 同上 |
| `gpu_used` | `gpu_total − gpu_free`。〔**裁定 110（2026-09-08）で読み替え**＝**「カード全体（他プロセス込み）」ではない**。Windows の ROCm では**自プロセス相当**で、他プロセスを含まない〕 | 同上 |
| `limit` | **このプロセスに許した GPU メモリの上限**（ランチャの設定「GPU メモリの上限」・裁定 160・v2.0.7）。制限していなければ **`null`**（0 ではない）。allocator の実測ではなく起動時に写した上限そのもの。本体や診断の道具が読むための欄（ランチャの帯には出さない） | `YWK_GPU_MEMORY_LIMIT_MIB` → `torch.cuda.set_per_process_memory_fraction` |
| `latents` | 焼いてある話者の `latents/<stem>.pt` の**実サイズ**を**話者 id で引いた表** | `stat` |
| `latents_total` | `latents` の合計 | 同上 |
| `sampled_at` | 測った時刻（ISO 8601・UTC・`…Z`） | — |

- **`gpu_used` と `allocated`／`reserved` は測っている物が違う**。前 3 つは torch の allocator が見た
  **このプロセス**、`gpu_*` は HIP／CUDA のドライバが見た値である。
  Radeon 機では両者が大きく食い違うことがある（`docs/radeon.md` §3 と §7-7＝in-process 対 OS 側）。
  **片方の数字でもう片方を否定しない。**
- 〔**裁定 110（2026-09-08）＝`gpu_*` を「カード全体」と読むのをやめた**。JSON の形は**据え置き**
  （欄も出所も変えない）。読み替えるのは**意味**だけである＝`gpu_used` は **wrapper の torch／HIP から
  見た値**で、Windows の ROCm では**自プロセス相当・他プロセスを含まない**。実測（Radeon 8060S
  gfx1151・2026-09-08・wrapper pid 31556）＝同じ瞬間に `gpu_used` **3.66 GiB** に対し、Windows の
  計数は `GPU Process Memory\Dedicated Usage`（同じ pid）**10.84 GiB**・
  `GPU Adapter Memory\Dedicated Usage`（カード全体）**29.79 GiB**（タスク マネージャーの「専用」
  29.8 GB と一致）。**ランチャは Windows の計数（専用メモリ）を別に読んで出す**（設計は
  `docs/design/ben-d-launcher.md` §27）ので、状態帯に `gpu_used`／`gpu_total` は出さなくなった。
  **wrapper 側は何も変えない**＝この 3 欄は互換のためそのまま出し続ける。〕
- **`max` はピーク・`reserved` は現在**＝`allocated ≤ reserved ≤ max` は**不変条件ではない**
  （gfx1151 の実射で `max` 4,002,721,792 ＞ `reserved` 2,212,495,360）。
- **`gpu_total` が何の全体かは機体で違う**＝離散 GPU なら VRAM だが、**gfx1151 は共有メモリ**なので
  実射で **107,090,132,992 B（99.7 GiB）**＝「カードの残り」ではなく**共有プールの残り**である。
  Radeon 機かどうかは `device.gcn_arch` が非 `null` かで分かる。
- **device が `cpu` か未読込のときは数値 6 欄が `null`**（`0` ではない＝「測っていない」の意）。
  そのときも **`latents` は出る**＝焼いた `.pt` は何が載っているかに依らず檔として在る。
  〔**裁定 105（ポート先行）で成り立つようになった**＝1 巡目は「**ランチャは ready の前から
  大きさを出せる**」と書き、便 D（2）の是正が「`preload=true`（裁定 7）だと uvicorn は lifespan
  （＝モデル読込）を終えてから bind するので、その間はこの口ごと答えが無い」と打ち消していた。
  **配布する構成が `preload=false`＋裏読込に変わった**ので、`/ywk/status` は**bind 直後（wrapper の起動から 3〜4 秒・exe からは約 9 s）から
  答える**＝この欄（と ⑵ の「`loaded=false`・`loading=true` が返る窓」）は、いまや**配布版の
  正常形として 20〜70 秒ずっと観測できる**。読込前は数値 6 欄が `null` で `latents` だけが出る、
  という上の規則はそのままである。〕
- **`latents` に載るのは焼いてある話者だけ**＝焼いていない話者は**行ごと出ない**
  （`0` と「まだ焼いていない」を混ぜない）。`latents/<stem>.pt` の `<stem>` は⑷ 4-4 と同じ。
  **話者 id で引ける表**なので、台帳から消えた話者の残骸 `.pt` はここに現れない。
- **絶対パスは出さない**（⑹ の全体規則と同じ＝檔名も `<stem>` も外に出ない）。
- **取得に失敗しても `/ywk/status` は 200 のまま**＝`memory` の中に **`error` が 1 行**増えるだけで、
  読めた欄は読めたまま残る（allocator は取れたが `mem_get_info` が落ちた、など）。
  `error` は**失敗したときだけ現れる**欄で、絶対パスは `<path>` に畳む（⑶ 3-3 と同じ規則）。
- **所要は数 ms**（`stat` が話者の数だけ＋ドライバ問い合わせ 1 回）＝2 秒間隔の polling に耐える。
- **`schema` は上がらない**（欄を足しただけ＝⑻）。

### 6-2 `model`＝モデルの系統（v2.2.0・`docs/design/cpu-fast.md` §4-1）

```json
"model": {"family": "v4", "name": "Aratako/Irodori-TTS-v4.1-Small",
          "sound_key": "Irodori-TTS-v4.1-Small/rocm-gfx1151/bf16/bf16",
          "render": {"variant": "rocm-gfx1151", "precision": "bf16", "codec_precision": "bf16", "caption_voice": "per_request"}}
"model": {"family": "v5", "name": "dena-ai/Irodori-TTS-v5-Small-PDD-4step",
          "sound_key": "v5-pdd4-q8_0/w768-48k/int8/capfix2",
          "render": {"decoder": "w768-48k", "precision": "int8", "weights": "q8_0", "caption_voice": "fixed"}}
```

- **同じ物が `/ywk/status.model` と `/params.model` の 2 か所に載る**。どちらを読んでもよい。
- **`family`** は `"v4"` か `"v5"`。**読み方の決まり 4 つ**：
  1. **欄が無い＝v4**（v2.1.4 以前の個体）。
  2. **知らない値＝v4 として扱う**（系統は足されうる）＝従来の `caption` を送る。落とさない・外さない。
  3. **設定から決まる**＝`runtime.loaded` が `false` の間も正しい値が載る（`null` にならない）。読込を待たずに読んでよい。
  4. **プロセスが替われば変わりうる**＝利用者が動かし方を替える・GPU を切り替える（⑽ 10-4）と、起き直した後の値が変わる。
     **繋ぎ直したら読み直す**（`pid` が変わった回も同じ）。覚えた値を保存しない。
- **`name`** は配布元の名前（表示と記録のため）。**綴りから系統を当てない**＝版が上がれば変わりうる。
- **`sound_key`**（文字列・v2.2.1）＝**同じ要求でも音が変わる「起こすときの設定」が変わると、必ず変わる 1 つの印**。音声を控えておく本体は、
  これを控えの鍵に混ぜる。**中身を読み解かない**（同じか違うかだけを見る。綴りは版が上がれば変わりうる）。
  - **変わるとき**＝v5：モデルの檔・復号器・精度・キャプションの声の固定の入切とその決め方の版（⑶ 3-6 ⑸）。v4：モデル・`variant`・
    モデルの精度・コーデックの精度。
  - **変わらないとき**＝スレッド数（音のバイト列は同じ）。読込の前と後。`runtime.loaded` が `false` の間も正しい値が載る。
  - **入っていない物**＝配布版の版（`version`）・話者の録音・辞書・使う GPU の個体。
  - **欄が無い＝古い版**（v2.2.0 以前）。
  - **読み上げ側が起き直したら読み直す**（切り替え・休止からの復帰の後。`family` の決まり 4 と同じ）。
- **`variant_label`**（文字列・v2.2.1）＝**いまの動かし方の、利用者に見せる名**＝`"CPU（高速）"`・`"RTX（CUDA）"`・`"Radeon（ROCm）"`・`"CPU"`。
  配布版の画面と同じ語なので、本体は「いまは『…』で動いているので、この設定は使われません。」のような文にそのまま差せる。
  **判定には使わない**（効くかは `effective`・系統は `family`）。知らない動かし方では欄ごと無い。欄が無い版は、名を言わない。
- **`render`**（v2.2.1）＝同じことを人が読むための欄。**鍵には使わない**。v5＝`decoder`・`precision`・`weights`・`caption_voice`／
  v4＝`variant`・`precision`・`codec_precision`・`caption_voice`。**`caption_voice`** は `"fixed"`（固定が入）か `"per_request"`（文ごと）。
  `"fixed"` は設定の話で、その回が固定した声だったかは `X-Ywk-Voice-Fixed` で判る。
- いま v5 になるのは動かし方「CPU（高速）」（`variant:"cpu-fast"`）だけで、ほかは全部 v4。**この対応も当てにしない**（正は `family`）。
- **本体は読まなくてもよい**＝読まずに今までどおり送っても、両方の型のキャプションを送っても、どちらの系統でも 200 になる（⑶ 3-6）。

題目＝`ywkstatusのdeviceactualは実測値でモデル未読込ならnull`／`ywkstatusに絶対パスが0件`／
`ywkstatusが変種を名乗る`／`ywkstatusのdeviceにhipとgcnarchが載る`／`rocm変種はfp32指定でexit2`／
`rocm変種はMIOpenのdbを利用者データ配下に置く`／`ywkstatusにprecomputeの欄が在る`／
`memoryは裁定87の10欄を名乗る`／`cpuではmemoryの数値6欄がnull`／`未読込でもmemoryの数値6欄がnull`／
`GPUではmemoryに数値が載る`／`gpuusedはカード全体`〔**題目は台帳の履歴**＝この読みは
**裁定 110（2026-09-08）で撤回**した（上の註）。釘そのものは
`gpu_used == gpu_total − gpu_free` の**算術だけ**で、いまも同じことを検めている＝
`tests/contract/test_memory.py::test_gpu_used_is_the_whole_card`〕／`latentsは話者idで引ける`／
`焼いていない話者はlatentsに載らない`／`latentsはcpuでも読める`／`pcibusidは文字列`／
`memoryの取得に失敗しても200でerrorが1行`／`memoryのerrorに絶対パスが0件`／
6-2 の釘＝`tests/contract/test_model_family.py`（系統は名前から決まる・読込前でも 2 つの口が同じ物を名乗る）。

---

## ⑺ 先読み（7-1・**予約**）・暖機（7-2）・参照潜在の事前計算（7-3）

### 7-1 先読み（`POST /ywk/prefetch`）＝**予約**＝便 A では `available: false`

**契約の形だけ先に決めておく。実装は後続便で、本体スケジューラの対応も後続。**
（`decisions.md` 14＝「深い先読み機構は余力があれば・使いやすい形で契約に準備する」）

| 口 | 形 | 応答 |
|---|---|---|
| `POST /ywk/prefetch` | **合成と同じ body**＋`client_key`（本体の先読みキー＝要求 JSON そのもの） | `{"id":"…","state":"queued"}` |
| `GET /ywk/prefetch/{id}` | — | `{"id":"…","state":"queued\|running\|done\|failed","audio_url":"…"}`（`done` のときだけ `audio_url`） |
| `DELETE /ywk/prefetch/{id}` | — | 取消 |

- **キー＝本体が渡す `client_key`**（本体の先読みキーは要求 JSON そのもの＝本体 §9 ④）。
  音量は要求に構造的に不在なので鍵の変数にならない。
- **優先度は生の合成要求より下**。合成は 1 プロセス 1 本の直列なので、先読みは待ち行列を作るだけ。
- **TTL 10 分**。
- **`seed` 未固定の先読みは「先に引いた 1 抽選をそのまま再生する」意味**になる
  （`X-Irodori-Seed` は 1 本目のチャンクしか返さない＝`research/lab/notes/14` T-4）。
- **便 A の時点では `/params.prefetch.available` が `false`**＝本体はこの口を叩かない。
  `true` に変わるのは⑻の手順を踏んだときだけ。

題目＝`paramsのprefetchavailableは便Aではfalse`。

### 7-2 暖機（`POST /ywk/warmup`）＝**ランチャの口。本体は叩かない**

**「初めての形」は 1 発目だけ数秒〜十数秒かかる。それを利用者の読み上げの前に済ませておく口。**
叩くのは**ランチャ（便 D）**であって本体ではない（本体は⑶の 1 本道だけを使う）。

- **なぜ要るか**（事実＝`research/lab/notes/40-rocm-warmup.md`・`decisions.md` 40）＝Radeon（gfx1151）では
  **出力の潜在フレーム数（40 ms 刻み）と参照ボイスの長さが「形」**で、**形ごとに MIOpen の探索が走る**。
  罰は二層＝**ディスクの user db**（空 db の 1 発目 11.2 s 対 既存 db 2.5 s・**再起動を跨いで残る**＝§5）と
  **プロセス内の残差**（`decode_latent` に +0.18〜0.61 s＝§5-1）。
  **未見の参照ボイスに当たるたびに跳ねる**（VOICEVOX/COEIROINK 参照で 0.6〜1.0 s → 最初の
  VOICEROID2 参照で 14.8 s＝`decisions.md` 40）。**CUDA 側で同じ罰があるかは便 B の実射待ち**
  ＝口は変種に依らず在るが、既定で撃つかはランチャが決める。

| 口 | body | 応答 |
|---|---|---|
| `POST /ywk/warmup` | `{"stages":[4,8,12],"voices":["デフォルト","琴葉茜"],"text":"暖機です。"}`（3 欄とも任意） | **202** `{"id","shots_total","state":"running"}` ／ 走行中は **409** `ywk_warmup_running` |
| `DELETE /ywk/warmup/{id}` | — | **200** `{"id","state","cancel_requested"}`／別の id は **404** `ywk_warmup_unknown_id` |
| `GET /ywk/status` | — | `warmup` 欄（下） |

- **射の順**＝`stages` の秒（**`no_ref`・`seconds` 指定**＝出力尺を秒ちょうどにして「形」を焼く）を並び順に、
  そのあと `voices` の各話者に**短文 1 射**（`seconds` は指定しない＝自然尺・**参照の形**を焼くのが目的）。
  **`shots_total` ＝ `len(stages)+len(voices)`**。`stages` の既定は **`[4,8,12]`**（3 段で 6.25 s＝`40` §3）、
  `text` の既定は **`"暖機です。"`**。**`seconds` を使うのは暖機の射だけ**（本番の要求に送ってはいけない＝⑶ 3-1）。
  **v5 では、何を頼まれても短い 1 射だけ**（`shots_total` 1・v2.2.0）＝形ごとの探索が無く、初めて触るメモリを温めるだけで足りる。
- **優先度＝本物の要求が必ず勝つ**。wrapper は `POST /v1/audio/speech` の入口と出口で「走行中の本物」を数え、
  暖機は**次の射の前に 0 になるまで待つ**（最大 **30 s**・以後は 1 射だけ撃って再確認）。
  射そのものは**上流の合成セマフォ**（`max_concurrent_synthesis` 既定 1＝⑶ 3-4）に並ぶので、
  **本物が待たされるのは最大で暖機 1 射分**（C-5）。
  **`stream_format:"sse"` の要求も同じ扱い**＝上流はチャンクごとに合成枠を取り直す
  （`app.py:711`）ので、数えるのは応答を返すまでではなく**最後のチャンクを流し終えるまで**。
  ここを handler の出口で下ろすと、1 本の SSE 要求がチャンクの合間に**射の数だけ**
  追い越される（敵対検分で実測）。切断で本文が閉じられたときも下ろす。
- **暖機の射も本番と同じ話者解決を通る**＝「デフォルト」は `voices.json` が無くても・壊れていても
  参照無しの射に書き換わる（⑷ 4-2・`decisions.md` 45）。通らないと、同じ話者 id が
  本番 200・暖機 400 になり、**「失敗は 1 射目で止める」規定と重なって run 全体が死ぬ**。
- **取消は「次の射を撃たない」ところまで**＝走っている射は最後まで走る（⑶ 3-4 と同じ粒度）。
- **暖機の wav は捨てる**（`/v1/audio/speech` は通らない＝本体の音は 1 度も鳴らない）。
  ログは **1 射 1 行**（`kind`・`key`・`seconds`・`ms`）。
- **失敗は 1 射目で止める**＝どれか 1 射が例外を出したらその時点で `state:"failed"`・`error` に理由
  （絶対パスは畳む＝⑶ 3-3 と同じ規則）。**知らない話者名は 1 射目で判る**という意味でもある。
- **`/ywk/status.warmup` の形**：

```json
{"state":"idle|running|done|failed|cancelled","id":"…|null","shots_done":0,"shots_total":0,
 "elapsed_s":0.0,"last_shot":{"kind":"no_ref|voice","key":"4s|琴葉茜","seconds":4.0,"ms":2518.4},
 "error":null,"shots":0}
```

  - `elapsed_s`＝走行中は現在まで・終わっていれば総計。`last_shot`＝直前に**成功した**射（未着手は `null`）。
  - **`shots` は `shots_done` の別名**＝⑹の逐語（便 A）が名乗った欄をそのまま残してある。
  - **`cancelled` は便 C が足した state**（設計書 §2-3 は 4 つを挙げるが、取消と完走は区別できねばならない）。
- **起動時暖機**＝env `YWK_WARMUP_ON_START=1`・`YWK_WARMUP_STAGES`（カンマ区切りの秒）・
  `YWK_WARMUP_VOICES`（カンマ区切りの話者 id）・`YWK_WARMUP_TEXT` で、**ready 直後に自動で 1 回**走る。
  ランチャが無い間の検分用であり、便 D は明示的に `POST /ywk/warmup` を叩く形にしてよい。
- **body の検査は⑶ 3-2 と同じ規律**＝未知欄は `ywk_unknown_field`・型違いは `ywk_type_error`・
  範囲外（`stages` の秒は 0 < s ≤ 60・最大 12 段・`voices` 最大 64 件・`text` 最大 200 字・
  **射が 0 本になる指定**）は `ywk_out_of_range`。

題目＝`暖機は段のあとに話者を撃つ`／`走行中の暖機に重ねると409`／`暖機の取消は次の射の前で止まる`／
`暖機の失敗はstatefailedと理由`／`本物の要求が来たら暖機は次の射の前で待つ`／
`暖機は上流のセマフォに並ぶ`／`暖機のbodyの検査`／`起動時暖機はenvで走る`／
`SSEの間もカウンタを握る`／`SSEが失敗してもカウンタは下りる`／
`暖機の射も保証された話者を解決する`／`暖機のrunは保証された話者で止まらない`。

### 7-3 参照潜在の事前計算（`POST /ywk/voices/precompute`）＝**ランチャの口。本体は叩かない**

**話者の参照 wav を 1 回だけ潜在（`.pt`）に焼いて、以後の話者切替を 1 秒級から ms 級にする口。**
形の詳細（置き場・alias・`latent`／`latent_stale`）は⑷ 4-4。ここは**口と走行記録**だけ。
`decisions.md` 65（裁定 11 を Radeon 版に限って覆した）。

| 口 | body | 応答 |
|---|---|---|
| `POST /ywk/voices/precompute` | `{"ids":["琴葉茜","月読アイ"]}` **または** `{"all":true}`（＋任意 `force`） | **202** `{"id","total","state":"running"}` ／ 走行中は **409** `ywk_precompute_running` |
| `DELETE /ywk/voices/precompute/{id}` | — | **200** `{"id","state","cancel_requested"}`／別の id は **404** `ywk_precompute_unknown_id` |
| `DELETE /ywk/voices/{話者 id}/latent` | — | **200** `{"id","state":"reverted\|absent","alias":"ref_wav\|ref_wavs\|removed\|unchanged","removed":[…]}`／知らない話者は **404** `ywk_unknown_voice`／走行中は **409** `ywk_precompute_running` |
| `GET /ywk/status` | — | `precompute` 欄（下） |

- **`ids` と `all` はどちらか一方**（両方＝400 `ywk_invalid_body`・どちらも無し＝400 `ywk_out_of_range`）。
  `all:true` の対象は**「デフォルト」と `no_ref`／`ref_embed` を除く全話者**＝`total` はその数。
  `ids` に**知らない話者名があれば 1 件も走らずに 400** `ywk_unknown_voice`（暖機と違い、走る前に判る）。
  `force:true` は**変わっていなくても焼き直す**＝だから **`force` で焼けなかったものは `skipped` にしない**
  ＝元 wav を辿れない話者（sidecar を失い ⑷ 4-4 の 2 経路でも引き直せない）は **`failed`＋理由**で終える。
  「参照なし」「`ref_embed`」は `force` でも `skipped`（焼く物が元から無い）。
- **潜在を外す口**＝`DELETE /ywk/voices/{話者 id}/latent`。alias を**元の wav へ戻し**
  （`<stem>.json` の `sources`・無ければ ⑷ 4-4 の引き直し 2 経路）、`latents/<stem>.pt` と
  `<stem>.json` を消す。alias 欄の**他の鍵は残す**（残る鍵が無ければ欄ごと落として上流の走査に返す）。
  **書き換えの順は「alias が先・檔の削除が後」**＝途中に届いた要求が消える寸前の `.pt` を掴まない。
  焼いてなければ `state:"absent"`（200・冪等）。`removed` は **`voices_dir` からの相対**（絶対パスを出さない）。
  **配布版の置き場ではない `.pt`**（利用者が自分で置いた物）は **alias から外すだけで檔は消さない**
  ＝`removed` は空配列（人の檔を消さない・⑷ 4-4 の「素性が判らない檔」と同じ扱い）。
  **事前計算の走行中は 409**（走者が alias を書き戻すため）。これが ⑷ 4-3 の「話者を消す 4 つ」の ⒜〜⒞ を担う。
- **既定 ON は `rocm-*` だけ**＝env `YWK_PRECOMPUTE_ON_START`（**未設定なら変種で決まる＝`rocm-*` は 1・
  `cuda`／`cpu` は 0**・明示すれば両方向に上書き）。ON なら **ready 直後に `all` を 1 回**走らせる。
  **v5 では焼かない**（v2.2.0）＝明示しても自動では走らず、口を叩けば 202 のあと全員 `skipped`（理由つき）で `done` になる。
  口そのものは**変種に依らず在る**（CUDA 機で試したい利用者は叩ける）。
- **優先度は暖機と同じ作法**＝本物の `POST /v1/audio/speech` が走っている間は**次の 1 件の前で待つ**
  （最大 **30 s**・以後は 1 件だけ焼いて再確認）。焼く処理そのものも**上流の合成セマフォ**に並ぶので、
  本物が待たされるのは**最大で 1 件ぶん**（1 件 0.37〜0.90 s＝`40` §6-2）。
  **取消旗は run ごとに別**（暖機は暖機の・事前計算は事前計算の旗を見る）で、**run が終われば下ろす**
  ＝旗は「走っている run への合図」であって処理系の状態ではない。1 本にすると
  ⑴ 暖機を 1 度取り消した後は事前計算が本物にまったく譲らなくなり
  ⑵ 事前計算の `DELETE` が待ちを破れず取消が最大 30 s 遅れる。
- **取消は「次の 1 件を焼かない」ところまで**＝走っている 1 件は最後まで走る（7-2・⑶ 3-4 と同じ粒度）。
  **本物が走っている最中でも `DELETE` は即座に効く**（待ちを破る）。
- **失敗は run を止めない**（**暖機とはここが違う**）。暖機が 1 射目で止まるのは、話者名を間違えれば
  後続の射も全部間違いだから。事前計算の 12 件は**互いに独立**で、1 本の壊れた wav のせいで
  残り 11 名が 1 秒級を払い続ける方が悪い。**最初の理由を `error` に残し、`state` は `failed`** で終える。
- **1 件 1 行のログ**（`id`・`state`・`frames`・`ms`）。焼いた wav は残す（⑷ 4-4）。
- **`/ywk/status.precompute` の形**：

```json
{"state":"idle|running|done|failed|cancelled","id":"…|null","done":0,"total":0,
 "built":0,"reused":0,"skipped":0,"failed":0,"elapsed_s":0.0,
 "last":{"id":"琴葉茜","state":"built|reused|skipped|failed","reason":null,"frames":750,"ms":612.4},
 "error":null}
```

  - `built`＝焼いた／`reused`＝**wav も条件も変わっていないので焼かなかった**（alias だけ確かめる）／
    `skipped`＝**焼く物が無い**（「デフォルト」等の参照なし・`ref_embed`・元の wav を辿れない。
    ただし `force:true` で辿れないものは `failed`＝上記）／
    `failed`＝例外。`done` は**着手した件数**＝4 つの合計。
  - `error` は**絶対パスを畳んだ 1 行**（⑶ 3-3 と同じ規則）。
- **body の検査は⑶ 3-2 と同じ規律**＝未知欄は `ywk_unknown_field`・型違いは `ywk_type_error`・
  `ids` は最大 256 件・空配列や「どちらも無し」は `ywk_out_of_range`。

題目＝`事前計算は202でidとtotalを返す`／`走行中に重ねると409`／`取消は次の1件の前で止まる`／
`本物の要求が来たら次の1件の前で待つ`／`本物が飛んでいても取消は即座に効く`／
`取消旗はrunを跨がない`／`暖機を取り消した後でも事前計算は本物に譲る`／`焼き直しは元wavのsha256で決まる`／
`aliasがreflatentに書き換わりrefwavは残らない`／`一覧のlatent欄`／`cuda変種では既定OFF`／
`1件の失敗が他を巻き込まない`／`知らない話者名は走る前に400`／`bodyの検査`／
`forceで辿れない話者はfailed`／`参照なしはforceでもskipped`／`潜在を外す口`。

---

## ⑻ 版と互換

- **`schema` 番号**＝`/params` の応答に載る（`/ywk/status` には載らない＝本体は `/params` から読む・裁定 104）。**欄を消す・意味を変えるときだけ**上げる。
  欄を足すのは上げない（本体は知らない欄を無視する）。
  **v2.0 で足した `/ywk/status.requests`（⑹）もこの規則で `schema` を上げない**＝
  本体は読まなくてよく、読む側（配布版のランチャ）は**欄が無ければ 0 と読む**＝
  新旧どちらの組み合わせでも壊れない（`decisions.md` 130 Q4）。
- **配布版のランチャが `settings.json` に焼く 2 つの表（HTTP の口ではない・本体は読まない・裁定 91・95・97）**＝`runtimeLedgers`（鍵＝変種名・値＝展開に使った台帳 `ledger/runtime-<変種>.json` の sha256・小文字 hex 64 字）と `installedAppVersions`（鍵＝変種名・値＝`v2.0.7` の形）。組んだ変種の欄だけが焼かれる（組んでいない変種の欄は無い）。起動時にいまの変種の欄が配布樹の台帳と食い違えば状態帯に「実行系を組み直す」1 手が出る。`schema` は動かない。
- **同・v2.0.1 で足した 1 欄（HTTP の口ではない・本体は読まない・決裁 135 ⑵）**＝`variantChosenByUser`（真＝いまの `variant` は**利用者が選んだ**物・偽＝アプリが勧めて決めた物・**欄が無い**＝古い `settings.json`＝判らない）。ウィザードが勧めで上書きしてよいかを決めるのに使う（`launcher/README.md` §7-7）。**欄を足すだけなので `schema` は動かない**。
- **v2.0.10 の絵文字の扱い（⑶ 3-1）も `schema` を上げない**（`decisions.md` 165）＝欄も JSON の形も `error.code` の表も
  本体の分岐も不変。増えるのは任意の応答ヘッダ 2 つ（`X-Ywk-Emoji-Removed`・`X-Ywk-Silent`）と `/params.rules.emoji`
  （足すだけ）。変わるのは**答えの中身**＝非対応絵文字が音にならない・読む字の無い本文が 400 でなく 200 の無音になる。
- **v2.0.11 の配布版の辞書（⑶ 3-1・⑹ `dictionary`）も `schema` を上げない**（`decisions.md` 166）＝HTTP の口は増えない・
  `/ywk/status` に欄が 1 つ増えるだけ。変わるのは答えの中身（辞書で置き換えた本文が読まれる）。
- **上流の pin**＝`/ywk/status.upstream` に `irodori_tts`・`server` の短い commit を載せる。
  上流を上げるときは、`/params` と上流 openapi の突合ログ（⑸）に差分が出るので、それを見て本書を直す。
- **v2.1.0 の制御の口（⑽）も `/params` の `schema` を上げない**（司令官の号令 2026-12-24）＝18088 の口は
  1 つも消えず、意味も変わらない。増えるのは `/ywk/status` の 2 欄（`control`・`device.id`＝⑹）と、
  **ランチャが持つ別のポート（18089）の口**である。制御の口は自分の `schema`（`GET /ywk/control` の
  `schema: 1`）を持ち、上げる規則はここと同じ（欄を消す・意味を変えるときだけ）。
- **v2.1.4 の `gpu_pressure`（⑹・⑽ 10-2）も `schema` を上げない**（`decisions.md` 172）＝`/ywk/status` と
  `/ywk/control` に欄が 1 つずつ・任意の応答ヘッダが 2 つ（⑶ 3-4）増えるだけ。
- **v2.2.0 の「CPU（高速）」と v5 のモデルも `schema` を上げない**（`decisions.md` 173-2）＝消えた欄も、v4 で意味の変わった欄も無い。
  増えるのは `/ywk/status` と `/params` の `model`・`/params.irodori` の 2 行と `effective`・`/params.rules` の `captions` と
  `emoji.mapped_to_tags`・要求の 2 欄（⑶ 3-1）・`code` 1 つ（`ywk_unsupported_on_model`）・任意の応答ヘッダ 1 つ（`X-Ywk-Ignored`）。
  **応答の側は「知らない欄は無視」で足りるが、要求の側は違う**＝古い個体は知らない欄を 400 にするので、新しい 2 欄は
  `rules.captions` が在ると見てから送る。
- **v2.2.1 の `model.sound_key`・`model.render`（⑹ 6-2）と `X-Ywk-Voice-Fixed`（⑶ 3-4）も `schema` を上げない**＝足しただけ。
- **配布版の版**＝`/ywk/status.version`。
- **変更時の告知**＝本書を直し、契約テストの題目を書き換え、本体側（便 F）に知らせる。
  **本書と実装が食い違ったら実装が正で本書が誤り**ではなく、**契約テストが正**である
  （テストが緑でない変更は入れない）。

---

## ⑼ 本体アダプタ側の差分 D-1〜D-11

> `research/report/irodori-native-handoff-2026-09-04.md` §5 の表から**原文で写した**（原文＝調査便の
> 断定であり、本書の推奨ではない）。**18088 にする以上、D-9 は必ず要る。**

| # | 現行 | 事実 | 効き |
|---|---|---|---|
| D-1 | 擬似キャラ 1 件固定（裁定 4／10） | ⑦で話者が N 件に | `CharacterCapability` の複数件は他 8 エンジンの器がある。Core 不触で済むかは未確定＝変わるのは Irodori の発見段（doc `IrodoriCapabilityBuilder.cs:5-18` は反証される） |
| D-2 | 発見は `/health` 1 段 | ④で `GET /params`（配布版）が加わる | `EngineCapability` は非永続＝保存の形は増えない |
| D-3 | 話者登録は `POST /v1/audio/voices`＋`ywk-<sha12>` | 日本語の名付けは同じ経路で 400 | 配布版が登録口の所有者になる根拠。**配布版は書き込み 3 口を外した**＝本体が叩けば 404／405（⑷ 4-3） |
| D-4 | 参照なし＝`voice:"none"` | `allow_no_ref_voice=false` で全滅（実射） | `no_ref:true` か alias「デフォルト」なら落ちない（推奨）。事実＝`voice` と `no_ref` の同時送信は参照が黙って落ちる。**配布版では `voice:"none"` も 200**＝別名 5 つを「デフォルト」に正規化する（⑶ 3-1・⑷ 4-1）＝本体は改修前でも合成できる |
| D-5 | `IsMissingVoiceFailure` は文言依存 | 日本語話者名の 400（`voice_id must contain only ASCII…`）を誤検知して 1 回無駄に再登録 | 経路を変えれば消える。**配布版は `error.code` を必ず載せる**（⑶ 3-3）＝未知話者は `ywk_unknown_voice` で判定できる。**`ywk_missing_voice`（`voice` 省略）が出るのは、ランチャが `IRODORI_DEFAULT_VOICE` を空にしたときだけ**（3-1・`decisions.md` 45＝既定では省略しても 200 になる）＝**この code を待つ分岐は常時は走らない** |
| D-6 | 話者メタ（wav パス）は本体プロファイル側 | 持ち主が配布版へ移る | 話者の所有者の裁定次第で `VoiceParamId` の Text 欄が Choice の話者選択に変わる |
| D-7 | GPU 欄なし・精度 2 env のみ | 配布版が GPU を管掌すれば差分ゼロ（元栓の env 注入も不要） | 報告 §4-2・§10-2 と整合 |
| D-8 | `/health` 200 だけで発見 | `voices.json` 破損（一覧だけ 500）を検知できない | 発見段のエラー処理に 1 態増える |
| D-9 | 接続先は `IrodoriConstants.cs:35` の固定値（8088）で `App.xaml.cs:131` は baseUrl を渡していない | 決定 16 で 8088 以外にするなら本体 1 件の改修（`36` C-4 は 8088 既定を互換の下限に置く） | G-2「本体無改造」が成り立つのは 8088 のときだけ |
| D-10 | 参照ボイスは配布版の画面でしか足せない（本体は一覧から名前で選ぶだけ＝D-3・D-6） | **v2.0.7 で本体から渡せる口が建った**＝`POST /ywk/voices/import`（⑷ 4-5・裁定 160）に参照音声のバイト列を base64 で渡すと、配布版が話者を 1 名増やす。**登録口ではなく受け箱**（JSON だけ・`Origin`／`Referer` は 403・32 MiB の上限）で、所有者は配布版のまま（4-3） | 本体アダプタに**新しい 1 手**＝渡して 202 を受け、`GET /ywk/voices/import/{id}` が `done` になってから一覧を読み直す。**実体（バイト列）を渡す**ので本体と別の PC で動いていてもよい（今の配布物は 127.0.0.1 にしか待ち受けないので、同じ PC の中からだけ届く）。**渡さないなら改修は要らない**＝既存の口は 1 つも変わっていない |
| D-11 | キャプションは 1 本（`irodori.caption`）・モデルは 1 系統 | **v2.2.0 で v5 の系統と 2 本立てのキャプションが加わった**＝`model.family`（⑹ 6-2）・`voice_caption`／`instructions`（⑶ 3-1・3-6） | **任意**＝⒜ 何もしない（今の body がどちらの系統でも 200）⒝ `rules.captions` が在れば両方の型をいつも送る（系統を見ない）⒞ `model.family` を読んで画面を替える、のどれでもよい |

**本書の読み替え**（原文の記号 ④⑦・決定 16 は調査便のもの）：④＝`/params`（⑸）、⑦＝話者 N 件（⑷）、
決定 16＝`decisions.md` 2（**18088 に確定**）。**D-10 は調査便の表に無い**＝v2.0.7 で新しく建った口（⑷ 4-5）なので、配布版の側から足した行である（D-11 も同じ・v2.2.0）。**D-8 は配布版で消える**＝配布版の
`GET /v1/audio/voices` は台帳が壊れても 500 を返さず「0 件＋理由」を返す（⑷）。

---

## ⑽ GPU の選択・休止・復帰（制御の口・`127.0.0.1:18089`）＝**v2.1.0 から**

> **どの版から在るか**＝**v2.1.0**＝制御の口そのもの（10-1〜10-6 の `GET /ywk/control`・`GET /ywk/gpus`・`POST /ywk/gpu/select`・
> `POST /ywk/sleep`・`POST /ywk/wake`）と、混載の切り替え。／**v2.1.4**＝`gpu_pressure`（10-2）。／**v2.2.0**＝CPU（高速）で動いている間の
> 答え方（`gpu.current` が `null` など）。／**v2.2.1**＝`preparation`（10-2 の「準備の段階」）・409 `ywk_preparing`（10-4・10-5）・
> 断る 503 の 2 つのヘッダ（⑶ 3-3）・起動の途中で読込に失敗した個体を落とす事（10-4）。
> 下の段の「2 つの版を 1 つのアプリにまとめる作業の後に効く（いまの版は…）」は、v2.1.0 より前に書いた記載である。

> **この節は、作る前に本体の席と形を合わせた約束である**（司令官の号令 2026-12-24・本体の席との往復）。
> **口の実装は入った**（ランチャの `Services/Control/`・釘は `ControlEndpointTests`）。
> **実機＝Radeon 8060S（gfx1151）の 1 台で、休止・再開・くり返し・落ちた回・18089 の塞がりを確かめた**
> （2026-12-24・開発ビルド・数字は 10-6）。同じ日の夜、**混載の実機で RTX ⇔ Radeon の切り替えも確かめた**
> ＝**確認した組み合わせは Radeon 8060S（内蔵）＋GeForce RTX 3090（OCuLink の外付け） の 1 つだけ。ほかの組み合わせは未確認**
> （内蔵どうし・PCIe のスロットに挿した 2 枚・RTX が主で Radeon が外付け・RX 7000／9000 との混載 など）。
> **RTX ⇔ Radeon をまたぐ切り替えは、2 つの版を 1 つのアプリにまとめる作業の後**に効く（いまの版は
> 片方の実行系しか持たない＝もう一方の板は `runtime_not_installed` で「使えない」と出る）。
> 形が動いたら、本書を直して本体の席へ知らせる（⑻ の告知と同じ手順）。
>
> **実際の応答の写し＝`tests/contract/control-samples.json`**（control を状態ごと・gpus・頼み事の答え・
> エラーを code ごと）。ランチャの釘 `応答の写しは実物と同じ` が毎回つき合わせるので、形が動けばそこで落ちる。
> 本体の席はこの 1 枚を自分の試験の元にしてよい。
>
> **司令官の言葉（2026-12-24・逐語）**＝「ROCmとCUDAの両対応版の作成を指示せよ。／次のリリースで統合する。／
> 複数のRTXとRADEONが存在しても、同時に使用するのは1枚のみ。／ユーザーがUI上で選択可能。／
> 本体との通信で現在使用中のGPUを返す口を設ける。／本体との通信で使用可能なGPUの一覧を返す。／
> 本体の指定で使用GPUを切り替える／本体の指定でメモリを解放し休止状態、および復帰。」

**制御の口はランチャが持つ。合成の口（18088・⑴〜⑼）は 1 つも変えない。
同時に使う GPU は 1 枚・wrapper は常に 1 本。切り替えは「止めてから起こす」。**

### 10-1 なぜ別のポートか・接続

- **切り替えと休止は wrapper のプロセスを落として行う**。理由 2 つ＝⑴ torch は CUDA 用と ROCm 用が
  別の実行系で、1 プロセスに両方は入らない（⑹＝1 プロセス 1 デバイス）⑵ VRAM を確実に返す実測が
  在るのはプロセスの終了だけ（RTX 3090 で 1.35 s・4.15 GiB 返却。Radeon は解放したブロックを
  溜め込む記録が在る）。⇒ **その間 18088 は閉じる**ので、状態を読む口・復帰を頼む口は wrapper の中に置けない。
- **`http://127.0.0.1:18089` の 1 本だけ**。`localhost` 名は使わない・api_key は無い・bind は
  `127.0.0.1` 固定（⑴ と同じ規律）。
- **ランチャが生きている限り、18089 は開いている**＝起動から終了まで、**どの状態でも
  （休止中・停止中・失敗の後も）`GET /ywk/control` は 200 を返す**。
  ⇒ **「18089 が 200 で `state=sleeping`」＝休止中**／**「18089 も繋がらない」＝ランチャが居ない**、と
  本体は分けて読める。
- **exe を起こしてから 18089 が開くまでに、少し間が在る**＝窓が見える前には開くが、その前に置き場の用意・設定の読み・同梱の声の写しが済む
  （古い版からの移し替えが走る回は、もっと延びうる。**何秒かは測っていない**）。⇒ **起こした直後の「つながらない」は「まだ」と読む**。
  開いた後は、はじめの準備の画面が出ている間も、ダウンロードの間も答える。もう動いているランチャの exe を起こした回は、
  いまの窓が前に出るだけで、2 つ目は終わる。
- **本体が起こす時は、引数 `--from-host` を付ける**（v2.2.1 から・古い版は引数を読まないので付けても害は無い）＝アプリの窓は、
  **利用者の手が要る時（`needs_user` が立った時）と失敗した時（`failure`）まで、いま前に在る窓の後ろに居る**。準備が自分で最後まで進む回は、
  1 度も前に出ない。もう動いている回は、いまの窓を前に出さずに 2 つ目が終わる。利用者が自分でアプリの窓に触った後は、ふだんどおり。
  引数が無ければ、今までどおり前に出る。
- **18089 を掴めなかったとき、ランチャは別の番号へ逃げない**（裁定 52 と同じ流儀）＝ランチャの画面に
  理由を出し、制御の口は無しで動く（合成は今までどおり）。そのとき `/ywk/status.control.port` は
  **`null`**（⑹）。本体の見方＝固定の 18089 を先に見て、駄目なら `/ywk/status.control` を見る。
- **POST の守りは ⑷ 4-5 と同じ**＝`Content-Type` は `application/json` だけ（他は **415**
  `ywk_control_json_only`）・**`Origin` か `Referer` が付いていたら 403** `ywk_browser_origin`
  （GET も同じ）・CORS のヘッダは 1 つも返さない。body の白名簿の外の鍵は 400 `ywk_unknown_field`。
  **空の本文は `{}` と読む**（`Content-Type` は要る）。本文は 64 KiB まで（超えたら 413 `ywk_request_too_large`）。
- **`Host` ヘッダが `127.0.0.1`（番号つきでもよい）でなければ 403** `ywk_bad_host`＝`localhost` 名で
  繋いだ要求も断る（⑴ と同じ「名前では繋がない」を、こちらは口の側でも守る）。
- 知らない口は 404 `ywk_not_found`・呼び方違いは 405 `ywk_method_not_allowed`。
- **エラーの body は ⑶ 3-3 と同じ形**（`{"error":{"message","type","param","code"}}`・絶対パス 0 件）。

| 司令官の言葉 | 口 |
|---|---|
| 現在使用中の GPU を返す | `GET /ywk/control`（10-2） |
| 使用可能な GPU の一覧を返す | `GET /ywk/gpus`（10-3） |
| 本体の指定で使用 GPU を切り替える | `POST /ywk/gpu/select`（10-4） |
| 本体の指定でメモリを解放し休止・復帰 | `POST /ywk/sleep`・`POST /ywk/wake`（10-5） |

### 10-2 `GET /ywk/control`＝状態の口（即答・頼んだ後はここを読む）

```json
{"schema":1,"engine":"irodori-ywk","version":"<配布版の版>",
 "state":"stopped|loading|warming|ready|switching|suspending|sleeping|failed",
 "reason":"<理由 1 行>|null","reason_code":"<機械用の名>|null",
 "since":"<この state に入った時刻・ISO 8601・UTC・末尾 Z>",
 "changed_by":"launcher_ui|api|startup|crash",
 "operation":{"id":"<小文字 16 進>","kind":"switch|sleep|wake","target":"<GPU の id>|null",
              "phase":"draining|stopping|starting|loading|warming","started_at":"…Z"}|null,
 "last_operation":{"id":"…","kind":"switch|sleep|wake","target":"<GPU の id>|null",
                   "result":"done|failed","finished_at":"…Z","error":"<理由 1 行>|null"}|null,
 "gpu":{"current":"<GPU の id>|null","selected":"<GPU の id>|null","previous":"<GPU の id>|null"},
 "memory":{"dedicated":int|null,"sampled_at":"…Z"|null},
 "gpu_pressure":{"state":"ok|slow","cause":"vram_full|evicted"|null,
                 "affected_total":int,"affected_consecutive":int,"slow_count":int,"slow_since":"…Z"|null,
                 "last_affected_at":"…Z"|null,"last_checked_at":"…Z"|null,"last_ratio":3.8|null},
 "server":{"port":18088,"pid":int|null},
 "preparation":{…準備の段階（v2.2.1・下の節）…}}
```

- **所要は 100 ms 以内・どの状態でも待たせない**（ランチャが手元に持っている値を返すだけ）。
  本体は **1〜2 秒おき**に読んでよい。
- **`reason`／`last_operation.error` は、利用者に見せるための文ではない**＝記録と見分けのための 1 行で、内輪の言葉
  （動かし方の名・torch の答え・この配布版の記録の番号）が混ざる回が在る。**画面に出すなら、`reason_code` から
  自分の字を作る**（このアプリの画面も、帯の字は別に組んでいる）。必ず 1 行（改行は空白に畳む）・300 字まで・
  絶対パスは `<path>` に畳む（利用者のフォルダーは、名前に空白が在っても名前ごと畳む＝v2.1.1 から。
  v2.1.0 は空白の在る利用者名の後ろ半分が残り、途中の改行も残った）。
- **`gpu.current`**＝いまモデルが載っている（または載せている最中の）GPU。wrapper が居なければ `null`。
  **`state` が `ready` なのに `gpu.current` が `null` の回が在り得る**（実機・2026-12-24）＝起こす時に GPU を
  数える処理が期限（12 秒・v2.0.12 までは 5 秒）に間に合わなかった回は、ランチャは番号 0 の GPU で起こし、
  どの板かを知らないまま `ready` になる。**その起動の間は `null` のままで、後から埋まらない**（次に起こした回
  ＝再開・切り替え・開き直しで数え直して埋まる）。読み上げはふつうに出来る。呼ぶ側は「GPU が分からない」を
  壊れた扱いにせず、要るなら `/ywk/status` の `device.name` を読む（wrapper が実際に載せた板の名前）。
  入れ替えた直後やパソコンを起こした直後の 1 回目（torch の読み込みが冷えている回）に起きた。
  **CPU で動いている間（「CPU（高速）」と従来の CPU）も `null`**（v2.2.0）＝この場合は「分からない」ではなく「GPU を使っていない」。
  見分けは `/ywk/status.device.actual`（`"cpu"`）。
  **`gpu.selected`**＝次に起こすときに使う GPU（利用者がランチャの画面で選んだ物・本体が select した物＝
  **同じ 1 か所**＝ランチャの `settings.json`）。CPU で動いている間も、前に選んだ GPU がここに残っていることがある。
  **`gpu.previous`**＝**直前に動いていた GPU**（切り替えの前に `current` だった物）。切り替えが
  失敗したとき、`selected` は**失敗した方のまま**で、`previous` に元の GPU が残る＝本体は
  ［元の GPU に戻す］を `previous` への select で出せる。1 度も切り替えていなければ `null`。
- **GPU の正はここ**＝10-3 の一覧の `current`／`selected` は**同じ値の写し**である。
- **`changed_by`**＝**直前の状態の変化を起こした出所**。
  `launcher_ui`＝利用者がランチャの画面で押した／`api`＝この節の口で頼まれた／
  `startup`＝ランチャの起動（自動起動）／`crash`＝頼まれていないのに wrapper が居なくなった。
  **頼み事に続く自動の進み（`loading`→`warming`→`ready`）では書き換えない**＝復帰を `api` で頼めば、
  `ready` に着いても `api` のまま。
  ⇒ 本体が頼んでいない休止（`state=sleeping`・`changed_by=launcher_ui`）は**壊れではない**。
- **wrapper が落ちたら `failed`**（`reason_code=server_crashed`・`changed_by=crash`）＝
  **`sleeping`／`stopped` と混ぜない**。`sleeping` と `stopped` は、頼まれて止めた回にしか入らない。
- **`operation`** は頼み事が進んでいる間だけ非 `null`。終わると `null` に戻り、結末は
  **`last_operation`** に残る（`result`＝`done`／`failed`）。`phase` には将来 `downloading`
  （足りない実行系の取得）が加わりうる＝**知らない `phase` は「進行中」と読む**。
- **`memory.dedicated`**＝**いま wrapper のプロセスが掴んでいる GPU の専用メモリ**（バイト・Windows の
  計数＝`GPU Process Memory\Dedicated Usage`・ランチャが 2 秒ごとに採っている値）。取れない・
  wrapper が居ないときは `null`（`0` ではない）。**統合メモリの機体では「専用」の読みが離散 GPU と
  違う**（⑹ 6-1 の註と同じ）＝目安であって保証ではない。
- **`gpu_pressure`**（v2.1.4・`decisions.md` 172・**読まなくてよい**）＝「GPU メモリが足りず、読み上げが
  遅くなっている」の申告。**いまの読み上げのプロセスの `/ywk/status.gpu_pressure`（⑹）の写し**で、
  形も欄の意味も同じ（⑹ を見る）。
  **最上段に在る**（`memory` の中ではない）。足しただけなので `schema` は 1 のまま・`state` 8 つの意味も
  動かない＝**遅い間も `state` は `ready`**。
  - **数も記録も「いまの読み上げのプロセスが起きてから」**（18088 と同じ）＝再開・GPU の切り替え・開き直し・
    落ちた後の起こし直しで、`state` は `ok`・数は 0・ほかは `null` から始まる。
  - **読み上げのプロセスが居ない間（`stopped`・`sleeping`・`failed`・起きる途中）と `switching` の間**は、
    欄は在って同じ「何も判じていない形」（写しの `control.gpu_pressure_sleeping_resets`）。
    欄を持たない古い wrapper の間も同じ。
  - **`POST /ywk/sleep` を頼むと数は消える**＝要る値は頼む前に読んでおく。**通しの数はクライアントが自分で持つ**。
  - ランチャが **2 秒ごと**に採っている標本の写し＝wrapper の値より最大で 2 秒ほど遅れる
    （この欄のための問い合わせは足していない）。
  - **同じプロセスの間なら、読みと読みの間の短い `slow` も `slow_count` の増えで分かる**
    （`state` は `ok` に戻っていてもよい）。
  - **`cause` は符号であって文ではなく、値は増えうる**。利用者に見せる文はクライアントが作る。
  - **`slow` は時間では消えない**＝読み上げが途絶えると残る。`last_checked_at` が古ければ
    「いま遅い」とは読まない（写しの `control.gpu_pressure_slow_stale`）。
- **`server.pid`** は wrapper が居ない間 `null`（`failed`／`stopped`／`sleeping` では必ず `null`）。
  `/ywk/status.pid`（⑹）と同じ数。
- **`reason` に絶対パスは出ない**＝ドライブ名や `\\` で始まる路は `<path>` に畳み、300 字で切る
  （落ちた回の理由には、子が最後に吐いた 1 行が続くことがある）。

#### 状態 8 つ

| `state` | 意味 | 18088 | 合成 |
|---|---|---|---|
| `stopped` | 止まっている（利用者がランチャで止めた・まだ起こしていない） | 閉 | 投げない |
| `loading` | 起動〜モデルの読込中 | 途中で開く | 開いた後は ⑵ のとおり待たされて 200 |
| `warming` | 載った・暖機や事前計算が走っている | 開 | 撃てる（遅いことがある） |
| `ready` | **使える**＝暖機が済んだ（暖機をしない設定なら読込の直後） | 開 | 撃てる |
| `switching` | 切り替え中（頼んだ時から、新しい GPU で `ready` になるか `failed` になるまで） | 途中で閉じて開く | 投げない |
| `suspending` | 休止へ向かっている（数秒＋ drain） | 途中で閉じる | 投げない |
| `sleeping` | **休止中**＝wrapper は居ない・VRAM もメインメモリも返っている・ランチャは生きている | 閉 | 投げない |
| `failed` | 失敗（`reason` に 1 行・`reason_code` に名） | 不定 | 投げない |

- **遷移**＝起動 `stopped → loading → warming → ready`／切り替え `ready｜warming｜loading → switching
  （draining → stopping → starting → loading → warming）→ ready｜failed`／休止 `ready｜warming｜loading →
  suspending（draining → stopping）→ sleeping`／復帰 `sleeping → loading → warming → ready｜failed`。
- **切り替えは「止めてから起こす」**＝メインメモリは 2 本分にならない。
- **切り替えに失敗しても、前の GPU へ自動では戻さない**（黙って戻ると、空けたつもりの GPU をまた掴む）
  ＝`failed` のまま理由を出し、`gpu.previous` を残す。
- **自動では復帰しない**＝休止中に合成が来ても起きない（18088 は閉じている）。
- **`failed` の `reason_code`**＝`server_crashed`・`load_failed`・`port_in_use`・`gpu_not_found`・
  **`start_failed`**（起動の途中の失敗で、上のどれとも言えない回＝いまの実装が返す既定）。
  `start_timeout`・`driver_too_old`・`runtime_not_installed`・`runtime_fetch_failed` は**名だけ先に約束**
  （いまは `start_failed` に畳まれている）。**知らない名は「失敗」とだけ読む**（名は足されうる）。
- **知らない `state` が来たら「使えない」と読む**＝合成も頼み事も投げず、次の標本を待つ
  （状態は足されうる。`phase`・`reason_code` と同じ向きの決まり）。
- **`/ywk/status.control.port` が 18089 と名乗るのに 18089 が答えない回は在り得る**＝ランチャが固まっている・
  終わりかけている短い間（wrapper はランチャが居なくなれば数秒で自分も終わる＝裁定 2026-12-23 の親の見張り）。
  読み方＝**「いまは制御の口が使えない」**（古い版とは別）。合成は 18088 の `runtime.loaded` のとおりに続けてよく、
  頼み事は出さずに数秒おいて読み直す。
- **18088 の `runtime` と食い違って見える瞬間は在る**（ランチャは wrapper を 2 秒おきに見ている）＝
  **合成してよいかの最後の判断は今までどおり 18088 の `runtime.loaded`**・切り替えと休止の進みは 18089。

#### 準備の段階（`preparation`・v2.2.1）

はじめの準備（ダウンロード・使えるようにする・起動・読み込み）が**いまどこに居て、何を待っているか**を、本体が利用者に見せるための欄。
**最上段に必ず在る**（`schema` は 1 のまま）。**欄が無ければ v2.2.0 以前**＝今までどおり `state` だけで見る。
設計＝`docs/design/preparation-status.md`・裁定＝`decisions.md` 175。段階ごとの実物の写し＝`control-samples.json` の `control.prep_*`。

```json
"preparation":{"active":true,"stage":"downloading_model","label":"声のデータをダウンロードしています",
  "started_at":"…Z","stage_since":"…Z","overall":0.569,
  "download":{"label":"声のデータ","done_bytes":1100000000,"total_bytes":1759757216,
              "bytes_per_second":11000000,"eta_seconds":60},
  "items":null,"progress_seq":111,"last_progress_at":"…Z","stall_after_seconds":90,
  "failure":null,"needs_user":null}
```

| 欄 | 型 | 意味 |
|---|---|---|
| `active` | bool | 進んでいる・利用者を待っている・止まっている間 `true`。`idle` と `ready` だけ `false` |
| `stage` | string | 下の表。**知らない値は「進行中」と読む** |
| `label` | string | 利用者にそのまま見せられる短い文（秒・件数は入らない）。同じ `stage` でも字が違うことが在る。**v2.2.3 から `downloading_runtime` の字には、短くした板の名が入る**（例＝`「Radeon RX 7600」用の ROCm をダウンロードしています`。40 字に収まらない回と、板の名が決まらない回は、板の名なし。Microsoft の部品を落としている間は `Microsoft の部品をダウンロードしています`） |
| `started_at` | 時刻\|null | この準備が始まった時刻（1 度も無ければ `null`） |
| `stage_since` | 時刻 | いまの段階に入った時刻 |
| `overall` | 0〜1\|null | 全体の進み（アプリの画面の棒と同じ重みつき＝時間の割合ではない）。**この回にする仕事だけの中での割合**＝もう在って飛ばす段は数えない（声のデータだけの回も 0 の近くから始まる）。始めの確かめている間は `null`。**戻らない**（利用者が前の画面へ戻って〔準備を始める〕を押し直した回だけ、`started_at` ごと数え直す）。**はじめの準備を通らない回（ふだんの起動・一式の入れ直し）は `null`**（その起動は `started_at` も新しくなる） |
| `download` | object\|null | ダウンロードの 2 段階だけ。バイト数は**その段階で、この回に本当に落とす分の合計**（ファイル 1 つぶんではない・もう在るファイルは入らない）。`label`＝**人が読む字**＝動かすための部品の名（v2.2.3 から板の名が入ることが在る・例＝`「AMD Radeon RX 7600」用の ROCm（この GPU を動かすための部品）`・版で変わりうる）か、`声のデータ`か、`Microsoft の部品`。**決まった 3 つではないので、この字で分岐しない**（見分けるのは `stage`）。`total_bytes` は分からなければ `null`。**段階が替わる前に `done_bytes` は `total_bytes` に届く**。`bytes_per_second` と `eta_seconds` は、**測りが落ち着くまで（落ち始めから 5 秒以上）と、3 秒より長く止まっている間は `null`**（`0` とは言わない）＝`null` の間は残りの時間を見せない。**v4 の声のデータはまとめて届くので、最後まで `null` のことが在る**。〔もう一度〕の後は `done_bytes` が数え直しになる |
| `items` | object\|null | バイトの無い段階の件数 `{"done":int,"total":int,"label":string}`（`installing`・`checking_files`・`preparing_voices`。分からない間は `null`）。`label`＝何を数えているかの短い名（`部品`／`ファイル`／`声`／`試し読み`） |
| `progress_seq` | int | **本当に進んだ時だけ**増える（バイト・件数・段階・利用者待ちや失敗の変化）。時計では増えない。ランチャを開き直すと最初から数える＝**大小ではなく「前と違うか」で見る** |
| `last_progress_at` | 時刻\|null | 最後に `progress_seq` が増えた時刻 |
| `stall_after_seconds` | int\|null | この段階で、これだけ進みが無ければ「止まっているかもしれない」と見てよい秒数。`null`＝時間では判断しない |
| `failure` | object\|null | `{"code","message","retryable"}`。`message` は**本体の窓にそのまま 1 行で出す文**（下の決まり）・`retryable`＝もう一度で直りうるか |
| `needs_user` | object\|null | `{"kind","message","action_label"}`。利用者の手が要る時。`message` は同じく**そのまま出す文**。`action_label`＝押す物の字（無ければ `null`） |

| `stage` | いつ | `stall_after_seconds` |
|---|---|---|
| `idle` | 準備は要らない・何も走っていない（止めてある・休止中・載った後に落ちた回も、ここ） | `null` |
| `waiting_user` | 利用者の操作を待っている（`needs_user` が必ず在る） | `null` |
| `downloading_runtime` | 動かすための一式と、要る機体では Microsoft の部品を落としている | 90 |
| `installing` | 落とした物を使えるようにしている | 180 |
| `downloading_model` | 声のデータを落としている | 90（v4 は 150＝落とした後の確かめで、数が止まって見える） |
| `checking_files` | 始めに、何が要るかを確かめている（`label`＝「必要な物を確かめています」）／落とした後に、新しいファイルを確認している | 60（もう在る v4 の声のデータを確かめている間は 150） |
| `starting_server` | 読み上げ側を起こしている | 60 |
| `loading_model` | 声を読み込んでいる | 180 |
| `preparing_voices` | 声の準備（`state` の `warming`）＝**もう合成できる** | 120 |
| `ready` | 使える | `null` |
| `failed` | 失敗して止まった（`failure` が必ず在る） | `null` |
| `cancelled` | 利用者が〔中断する〕を押した（`active` は `true`・`needs_user` は `retry`） | `null` |

| `failure.code` | いつ | `retryable` |
|---|---|---|
| `download_failed` | 動かすための一式を落とせない（回線・HTTP・無通信） | true |
| `disk_full` | 空きが足りない（落とす前の検分と、途中で書けなくなった回） | true |
| `hash_mismatch` | 落とした物が、配布元の物と合わない（長さか中身） | true |
| `install_failed` | 使えるようにする所で失敗 | true |
| `model_download_failed` | 声のデータを落とせない（**v4 では、回線と空き切れを分けられずここに入る**） | true |
| `windows_parts_failed` | Microsoft の部品を入れられない（Windows の確認で「いいえ」を含む） | true |
| `ledger_unreadable`・`notices_missing` | アプリのファイルが欠けている・壊れている＝入れ直しが要る | **false** |
| `start_failed`・`load_failed`・`port_in_use`・`gpu_not_found` | 起こせなかった（`reason_code` と同じ名） | true（アプリのファイルや CPU の側が足りない回は false） |
| `unexpected` | どれでもない | true |

**知らない `code` は「失敗」とだけ読み、`message` を見せる。**

| `needs_user.kind` | いつ | `action_label` |
|---|---|---|
| `consent` | お知らせへの同意の画面 | `次へ`（先に✓を入れないと押せない＝`message` もそう言う） |
| `confirm_start` | 「これからすること」の画面 | `準備を始める` |
| `choose_other_runtime` | 選んである動かし方が、この PC で使えない（ドライバが古い） | `null` |
| `retry` | 失敗の後（`retryable: true`）・中断の後 | `もう一度`（準備の画面の外では `もう一度動かす`・`動かすための一式を入れ直す` など、その場の釦の字） |
| `open_preparation` | 準備の画面を閉じたが、まだ要る | `はじめの準備をする` |
| `start_manually` | 自動で起こさない設定・試作の Radeon で前回起こせなかった | `もう一度動かす`／`もう一度試す` |
| `windows_permission` | Windows の確認の窓が「はい」を待っている（押した時点で終わる） | `はい` |
| `answer_dialog` | Microsoft の部品が要るか調べられず、アプリが確認の箱を出している | `null` |

実物の `message`（`control-samples.json` から）：

```json
"needs_user":{"kind":"consent","message":"irodori-TTS の画面で、お知らせを読んで✓を入れ、〔次へ〕を押してください。","action_label":"次へ"}
"needs_user":{"kind":"windows_permission","message":"irodori-TTS の準備のため、Windows の確認で「はい」を押してください。","action_label":"はい"}
"failure":{"code":"model_download_failed","message":"irodori-TTS の声のデータをダウンロードできませんでした。","retryable":true},
"needs_user":{"kind":"retry","message":"irodori-TTS の画面で、〔もう一度〕を押してください。","action_label":"もう一度"}
```

**決まり**：

- **`needs_user.message` と `failure.message` は、本体がそのまま見せるための文**＝どれも「irodori-TTS …」で始まる 1 行で、45 字まで
  （多くは 40 字まで）・絶対パスは入らない。アプリの画面に出る長い説明とは別の文である。**字は後の版で直しうる**＝判定は `kind`・`code`・`stage` で。
- **「合成してよいか」は今までどおり `state` と 18088 の `runtime.loaded` が正**。`preparation` は利用者に見せるための欄である。
  準備の画面を使える間に開き直した回は、`state=ready` のまま `stage=waiting_user` になりうる。そこから準備をやり直すと、
  起動の段でいまの読み上げ側を止めて起こし直す＝読み上げている途中の分は切れる。
- **`state` の 8 値は動かない**＝準備中は `stopped` のまま、失敗の後のやり直し中は `failed` のままが在りうる。
  ⇒ **`preparation.active` が `true` の間は、`state` より `preparation` を先に見せる**。
- **準備が要ると決まった回は、準備の画面を出す前から `waiting_user`**＝本体の最初の 1 回の GET から分かる
  （押さずに始まるかもしれない回だけは、決まるまで `checking_files`・`needs_user` は `null`）。自動で起こす回は、最初から `starting_server`。
- **最後の画面（「使えます。」）は利用者待ちにならない**＝読み上げ側はもう使える（`preparing_voices` か `ready`）。
- **走っている物を時間で見切らない**。**待ち方**＝
  1. `active` が `false` になる・`preparing_voices` に着く・18088 の `runtime.loaded` が `true` になる、のどれかまで待つ。
  2. **`needs_user` が在る間は、時計を止める**（どれだけ待つかは利用者次第）。`message` と `action_label` を見せる。
  3. `failure` が在れば `message` を見せる。`needs_user` が無い失敗（`retryable: false`）は、待っても進まない。
  4. それ以外は、`last_progress_at` から `stall_after_seconds` を過ぎて初めて「止まっているかもしれない」と見せる。**これは失敗ではない**
     （アプリの側はまだ取り直していて、また進み出すことがある。取り直しを使い切れば `failed` になる）。`progress_seq` が変われば数え直す。
     **全体の秒数で打ち切らない**＝声のデータだけで 1.8〜3.5 GB ある。
- **準備のために走っている・待っている間の `POST /ywk/gpu/select`・`/ywk/sleep`・`/ywk/wake` は 409 `ywk_preparing`**
  （`message` は、走っている間と利用者を待っている間で違う）。当たるのは、**準備の画面が開いている間
  （これから開く時を含む。その中の失敗・中断も）と、準備か一式の入れ直しが走っている間だけ**。
  画面を閉じた後（`open_preparation`）と、画面の外の入れ直しが失敗・中断した後は、`preparation` に `waiting_user`・`failed`・`cancelled` が
  見えていても断らず、**今までどおり `state` で答える**（休止中なら wake は 202・1 度も起きていなければ `ywk_stopped_by_user`）。
  **ふだんの起動（`starting_server`・`loading_model`・`preparing_voices`）と `start_manually` は当たらない**＝今までどおり答える。
  アプリの画面からの操作は止めない。
- **お知らせへの同意は、必ず利用者の手で行う**＝同意を代わりに済ませる口は無い。同意は文面ごとで、文面が変わればもう一度要る。
- **声のデータだけが足りない回は、〔準備を始める〕を待たずに始まる**（`settings.json` の `autoContinuePreparation`・**既定は入**・画面には出さない・
  `decisions.md` 175）。条件は全部＝同じ文面に同意済み・保存してある動かし方が選ばれている物と同じで、この PC で使える・一式が揃っている。
  **一式が無い・壊れている・古い回は、押されるのを待つ。まったく新しい PC では、同意も〔準備を始める〕も要る。**
  **自動で始まる回に `confirm_start` は出ない**＝始めるかを決めるまでは `checking_files`（「必要な物を確かめています」）で、押してもらう必要が
  在ると決まった時に初めて `confirm_start` になる。本体は設定を当てにせず、`needs_user` が在るかで見る。
  押さずに始めて最後まで通った回は、準備の窓も自分で閉じる（途中で止まった回は開いたまま＝理由が読める）。

### 10-3 `GET /ywk/gpus`＝一覧（使えない GPU も理由つき）

```json
{"scanned_at":"…Z",
 "gpus":[{"id":"<変わらない識別子>","name":"NVIDIA GeForce RTX 3090","vendor":"nvidia|amd|intel|other",
          "runtime":"cuda|rocm"|null,"vram_total":int|null,"shared_memory":bool,
          "usable":bool,"verified":bool,"reason":"<理由 1 行>|null","reason_code":"<名>|null",
          "current":bool,"selected":bool,"driver_version":"616.92"|null,"arch":"gfx1151"|null}]}
```

- **`id` は不透明な文字列**＝本体は中身を解釈せず、そのまま select に返す。**同じ板を同じ場所に
  挿している限り、再起動をまたいで変わらない**。**ただし板を足す・外すと、Radeon の id は変わる**
  （実機で確認・2026-12-24＝Radeon の実行系が返す「UUID」は PCI のバス番号から作られた綴りで、RTX 3090 を
  足したら 8060S のバスが 197 → 198 に動いて綴りが変わった）。⇒ **本体は id を覚えない**・
  **覚えた id が 400 `ywk_gpu_unknown` になったら一覧を読み直す**。ランチャの側は、覚えた綴りが見つからない回、
  同じ名前の板がちょうど 1 枚ならその板を採る（2 枚以上なら `failed`／`gpu_not_found`）。index は使わない（再起動で変わりうる＝⑹）。
  使える GPU と使えない GPU とで id の作りが違ってよい（使えない GPU は torch から UUID が取れない）。
- **`runtime`**＝どちらの実行系で動くか（`cuda`＝RTX／`rocm`＝Radeon）。動かせる実行系が無ければ `null`。
- **`vram_total`** はバイト。**`shared_memory: true`**（統合メモリの機体）では共有の割り当て分であって、
  板の VRAM ではない。
- **`usable: false` の GPU は select できない**（409）。`reason`／`reason_code` が必ず付く。
  `reason_code`＝`unsupported_generation`・`unsupported_vendor`・`driver_too_old`・`vram_too_small`・
  `probe_failed`。**`runtime_not_installed` は `usable: true` のまま付きうる**＝選べば取得してから起こす
  （取得の段の形は実行系の入れ方の裁定の後で確定）。
- **`verified`**＝配布版が実機で確かめた世代か。**`usable: true`・`verified: false`＝「試せます
  （動作は未確認）」**＝**選べる**（司令官の裁定 2026-12-24 夜＝未検証の世代の Radeon〔RX 7000／9000〕は
  選べるようにして「動作は未確認」と添える）。`verified: true` は確かめた世代（gfx1151 と CUDA）だけ。
- **並び**＝**使える物が先**・その中は**変わらない順**（PCI のバス番号の昇順・読めなければ名前順）。
- **`current`／`selected` は 10-2 の `gpu.current`／`gpu.selected` の写し**（正は control）。
- **即答**＝ランチャが起動時に調べた物を返す。**調べ直しは `GET /ywk/gpus?refresh=true`**（数秒かかる＝
  Radeon の列挙は torch を起こすので 1.2〜4 s の実測）。頼み事の進行中の `refresh` は 409 `ywk_control_busy`。
- **CPU は一覧に出さない**＝ここは **GPU の**一覧だからである。「CPU（高速）」（v2.2.0）は配信に使える速さで動くが、GPU ではないので
  並ばない＝**CPU へ移す頼み事の口は無く、利用者がアプリの設定で選ぶ**。いま CPU で動いているかは `/ywk/status` で判る。
  （従来の `cpu` は今も配信に使える速さではない。）

### 10-4 `POST /ywk/gpu/select`＝切り替え

body＝`{"id":"<GPU の id>","drain_seconds":15}`（`drain_seconds` は任意・**0〜60**・省けば 15）。

| 応答 | いつ |
|---|---|
| **202** `{"operation":{…},"state":"switching"}` | 受け付けた＝以後は `GET /ywk/control` を読む |
| **200** `{"state":"…","changed":false}` | もうその GPU で動いている・同じ物が選んである |
| **200** `{"state":"sleeping｜stopped","changed":true}` | 休止中・停止中＝**選択だけ書き換える**（起こさない）。次の復帰・起動でその GPU を使う |
| **202**（`failed` の間） | その GPU で起こし直す |
| **400** `ywk_gpu_unknown` | 知らない id |
| **409** `ywk_gpu_unusable` | `usable: false` の GPU（`message` に理由） |
| **409** `ywk_control_busy` | 別の頼み事が進行中（body の `error` に加えて `operation` を返す） |
| **409** `ywk_preparing` | 準備が走っている・準備のために利用者を待っている（v2.2.1・10-2 の「準備の段階」） |

- **CPU で動いている間の select**（v2.2.0）＝**ふつうの切り替えとして受ける**（202）。その GPU を動かす一式が入っていれば、
  動かし方ごと GPU 用に替えて起こし直す＝**CPU（高速）から移ると系統も v5 → v4 に変わる**（⑹ 6-2 の 4）。前に選んだ GPU と同じ id でも
  「もうその GPU で動いている」の 200 にはならない（`gpu.current` が `null` だから）。`gpu.previous` に CPU は入らない＝
  **CPU へ戻す手は、この口には無い**。〔コードと単体の釘の範囲・実機では未確認〕
- **`drain_seconds` の外れ**＝0〜60 の外は 400 `ywk_out_of_range`・整数でなければ 400 `ywk_type_error`
  （どちらも `param` は `drain_seconds`）。`null` は省いたのと同じ。
- **draining の間に来た新しい合成は、待たせずに 503 で断る**（`ywk_runtime_unavailable`＝本体が
  「混んでいるだけ」と読む code）。ランチャは待ちに入る前に、子へ「もう受けない」と伝える
  （**ランチャの口＝`POST /ywk/quiesce`・18088・本体は叩かない**。`DELETE` で戻る・`Origin`／`Referer`
  つきは 403）。伝えた後は `/ywk/status.requests.quiesced` が `true` になる（欄を足しただけ＝`schema` は
  上げない）。**なぜ要るか**＝制御の口を知らない本体は、待ちの間も合成を送り続ける＝数が 0 にならず、
  待ちが上限まで延び、最後に走っていた 1 件が切れる。**503 の間のコメントは、今の本体では読まれず
  代わりの声にも回らない**（本体の席が確かめた事＝503 は「壊れた」に数えない）ので、待ちは短いほど良い
  ＝**ランチャの画面から押す休止と切り替えは、待ちの上限を 5 秒にする**。
  **v2.2.1 から、この 503 は `Retry-After: 5` と `X-Ywk-Quiesced: 1` を持つ**（⑶ 3-3）。コメントを捨てない送り直し方は ⑶ 3-4。
- **`failed` の個体は口を開けたまま残さない**＝読込に失敗した・切り替えに失敗した子は、ランチャが落として
  18088 を閉じる（載った後の見張りで届いた回は v2.1.0 から・**起動の待ちの最中に読込が失敗した回は v2.2.1 から**＝v2.2.0 までは
  この回だけ子が生き残って 18088 が開いたままで、〔もう一度〕も「既に起きています」で通らなかった。本書の前の記載「起動の待ちの最中は
  前から」は誤り。それでも子が残っていた回は、次に起こす前に落とす）。生きたまま 503 を
  返し続けると、今の本体はその間ずっと担当のコメントを読まない。閉じれば「つながらない」になり、
  本体の「代わりの声」の路に乗る。理由 1 行は `GET /ywk/control` の `reason` に残る。
- **`drain_seconds`**＝走っている合成が終わるのを待つ上限（合成は途中で取り消せない＝⑶ 3-4）。
  過ぎても終わらなければ止める＝その 1 件は接続が切れる。**0 は待たずに止める**。
  数えるのは `/ywk/status.requests.in_flight`（⑹）。本体は頼む前に新しい合成を自分で止める想定。

### 10-5 `POST /ywk/sleep`・`POST /ywk/wake`＝休止と復帰

body＝sleep は `{"drain_seconds":15}`（任意・同上）／wake は `{}`。

| 口 | 応答 | いつ |
|---|---|---|
| sleep | **202** `{"operation":{…},"state":"suspending"}` | 受け付けた |
| sleep | **200** `{"state":"sleeping","changed":false}` | もう休止中（`stopped` のときも 200・`changed:false`・`state` は `stopped` のまま） |
| sleep | **202**（`failed` の間） | **残っている子を確実に落として `sleeping` にする**＝`failed` で wrapper が半端に残っていても VRAM が返る |
| wake | **202** `{"operation":{…},"state":"loading"}` | `sleeping` から・**`failed` から（起こし直し）** |
| wake | **200** `{"state":"…","changed":false}` | 休止していない（`loading`／`warming`／`ready`） |
| wake | **409** `ywk_stopped_by_user` | `stopped`＝利用者がランチャで止めた物を、本体からは起こさない |
| 両方 | **409** `ywk_control_busy` | 別の頼み事が進行中 |
| 両方 | **409** `ywk_preparing` | 準備が走っている・準備のために利用者を待っている（v2.2.1。それまで wake は、準備中でも `ywk_stopped_by_user` と答えていた） |

- **休止＝wrapper のプロセスを終える**＝VRAM もメインメモリも OS に返る。ランチャと 18089 は残る。
  CPU（高速）でも同じ口で休止・復帰する（返るのはメインメモリだけ・復帰は選んである動かし方のまま）〔コードの範囲・実機では未確認〕。
- **休止へ向かう間に断る合成の 503 にも、`Retry-After: 5` と `X-Ywk-Quiesced: 1` が付く**（v2.2.1・⑶ 3-3）。**休止は切り替えと違って、
  待っていても戻らない**＝`suspending` が `sleeping` に着いたら、取っておいたコメントは代わりの声へ回す（⑶ 3-4 の 4）。
- **休止は次の起動へ持ち越さない**（ランチャを起こし直せば普通に起動する）。**選んだ GPU は持ち越す**
  （司令官の裁定 2026-12-24 夜＝「休止のまま起こす」起動引数は作らない）。
- **利用者が休止と再開を押せる所は、当面ランチャの画面だけ**（同じ裁定＝本体はまだ休止と再開の画面を
  作らない）。口は本体が後で使うために在る。言葉は「休止」「再開」。

### 10-6 時間の目安と期限

- 止める＝1〜8 s（＋ drain）。起こす＝ランチャが起こしてから 18088 が開くまで約 9 s・モデルが載るまで
  さらに 20〜70 s（⑵）。Radeon はその後に暖機と事前計算が続く。
  **これは 1 本ずつの実測からの見積もりで、切り替えとしては未実測**。
- **実測（2026-12-24・Radeon 8060S gfx1151・開発ビルド・この 1 台だけ）**＝
  休止＝走っている合成が無ければ **0.2〜2 秒**で `sleeping`（子は居なくなり、18088 は閉じる。閉じた口への
  接続は **約 2.0 秒**で拒否が返る）。走っている長い合成（約 11 秒）が在る回は、それが 200 で終わるのを待って
  **9.7 秒**（`drain_seconds` 30）。その待ちの間の新しい合成は **0.02 秒**で 503。
  再開＝18088 が開くまで **6〜8 秒**・`ready` まで **31〜34 秒**（暖機と事前計算を含む）。開いた直後に投げた
  合成は **約 21 秒**待たされて 200。休止の前に掴んでいた専用メモリは **約 4.45 GB**（`memory.dedicated`）。
  休止 → 再開を **10 回**くり返して、毎回 `ready`・毎回 1 射 200・子の残り 0・ランチャの使用メモリは
  257 → 261 MB。子を外から落とした回は 0.4 秒で `failed`／`changed_by=crash`／`server_crashed`、
  そこからの休止（2.0 秒）→ 再開（34 秒）も通った。18089 を別のソフトが掴んでいる回は、
  `/ywk/status.control` が `{"port":null}`・ランチャの記録に理由 1 行・合成は今までどおり。
- **混載の実測（2026-12-24 夜・確認した組み合わせ＝Radeon 8060S（内蔵）＋GeForce RTX 3090（OCuLink の外付け）・ドライバ NVIDIA 610.88・
  開発ビルド・CUDA 13.0 用と Radeon 用の実行系を両方置いた形。ほかの組み合わせは未確認）**＝
  一覧は 2 枚（8060S＝`rocm`・統合メモリ／RTX 3090＝`cuda`・23.8 GB・`driver_version` 610.88）。
  CUDA 用の実行系が無い間は、RTX は `usable:false`／`runtime_not_installed` で、select は 409。
  Radeon 用で起こした個体は 8060S に載り、その間 RTX の使用メモリは 0 MiB（別の板を掴まない）。
  **切り替え**＝Radeon → RTX **27.2 秒**／RTX → Radeon **32.5 秒**で `ready`（どちらも止めてから起こす＝
  間は子が 0 本）。切り替えた後の `/ywk/status` は板・実行系・`device.id` とも行き先のとおり。
  RTX に載っている間＝RTX の使用メモリ **4,574 MiB**・子のメインメモリ **4.21 GB**（Radeon に載っている間は
  専用メモリ 4.45 GB・子のメインメモリ 2.28 GB）。RTX での休止は 0.2 秒で `sleeping`・1.5 秒後に RTX の
  使用メモリ 0 MiB・再開は **23.4 秒**。切り替えに失敗した回（CUDA 用の実行系を壊しておいた回）は
  4.7 秒で `failed`・`selected` は RTX のまま・`previous` に 8060S が残り、そこへの select（33 秒）で戻った。
- **本体の側の期限は 180 秒**を勧める。

### 10-7 新旧の組み合わせ

| 組み合わせ | 振る舞い |
|---|---|
| 古い本体 × 新しい配布版 | 18088 は何も変わらない＝今までどおり動く。利用者がランチャで GPU を替えた・休止させた間は「エンジンが起動していない」と見える（他のエンジンは無傷・戻れば次のスキャンで戻る） |
| 新しい本体 × 古い配布版（v2.0.12 以前） | 18089 に繋がらず、`/ywk/status` に `control` の欄が無い＝**制御の口が無い版**。合成は今までどおり |
| 新しい本体 × v2.1.0〜v2.2.0 の配布版 | 18089 は答えるが **`preparation` の欄が無い**＝準備中も `state=stopped`・`changed_by=startup` のまま動かない。準備の進みは分からない |
| どちらも繋がらない | ランチャが動いていない（起こした直後なら「まだ」＝10-1） |

- **判定の順**＝`GET http://127.0.0.1:18089/ywk/control` が 200 で `engine=irodori-ywk` → 新しい版／
  繋がらず `/ywk/status` が 200 で `control` 無し → 古い版／`control.port` が `null` → 新しい版だが
  制御の口を開けなかった回。

題目＝`状態は8つ`／`起動前はstoppedで出所はstartup`／`自動起動でreadyまで進むと今のGPUとpidが載る`／
`wrapperが落ちたらfailedでsleepingと混ぜない`／`起動の途中の失敗は頼んだ者の出所のまま`／
`画面で止めた回はstoppedで出所はlauncher_ui`／`休止は202で止めてsleepingになる`／`休止中の休止は200で何もしない`／
`復帰は202でloadingからreadyへ進み出所はapiのまま`／`stoppedからのwakeは409`／`failedからのsleepは落としてsleepingにする`／
`failedからのwakeは起こし直す`／`drainは走っている合成を待ち期限で打ち切る`／`drainが0なら待たずに止める`／
`drainは0から60で既定15`／`切り替えは止めてから起こす`／`切り替えの間はswitchingのままで段が進む`／
`失敗しても前のGPUへ戻さずpreviousを残す`／`もうそのGPUなら200で何もしない`／`休止中のselectは選択だけ書き換える`／
`使えないGPUのselectは409`／`知らないidは400`／`進行中に重ねると409でoperationが載る`／
`一覧は使える物が先で順は変わらない`／`一覧のcurrentとselectedはcontrolの写し`／`ブラウザ由来の要求は403`／
`Hostが127_0_0_1でなければ403`／`JSON以外は415`／`休止中も停止中もcontrolは200`／`掴めなければ逃げずに偽を返す`／
`大きすぎる本文は413`／`gpu_pressureは最上段に在りwrapperの申告が載る`／
`何も判じていない間のgpu_pressureはokと0とnull`／
`休止中のgpu_pressureは何も判じていない形で新しい子は0から始まる`／
`切り替えの間と後のgpu_pressureは前の子の数を持ち越さない`／
`前の子の遅れて届いた標本は新しい子の物として出さない`／`応答の写しは実物と同じ`（`ControlEndpointTests`）・
準備の段階＝`何も無ければidleで_欄は全部在る`／`働く段階は止まったと見てよい秒を持つ`／`進んだ数は本当に進んだ時だけ増え_時計では増えない`／
`開いた時の決まりは_窓を出す前から見える`／`読み上げ側の段階は子の状態から導き_口の頼み事は断らない` ほか（`PreparationTests`）と、はじめの準備の
通し（`PreparationEndToEndTests`）・`読込に失敗した個体は理由つきで失敗になり_口を開けたまま残らない`／
`読込に失敗した後のもう一度は_止める手なしで通る`（`RoundTwoCorrectionTests`）・503 のヘッダ＝`tests/contract/test_quiesce.py`・
音の無い答え＝`tests/contract/test_cpu_backend.py`・wrapper の側＝
`test_status_repeats_the_control_port_and_the_gpu_id` ほか 3 本（`tests/contract/test_status.py`）・
`gpu_pressure` の判じ方とヘッダ＝`tests/contract/test_gpu_pressure.py`。

設計の段での題目（上に吸われた）＝`制御の口は18089でlocalhost名は使わない`／`休止中も停止中もcontrolは200`／
`controlは100ms以内に答える`／`状態は8つ`／`wrapperが落ちたらfailedでsleepingと混ぜない`／
`changedbyは頼み事の出所を保つ`／`切り替えは止めてから起こす`／`失敗しても前のGPUへ戻さずpreviousを残す`／
`一覧は使える物が先で順は変わらない`／`一覧のcurrentとselectedはcontrolの写し`／
`使えないGPUのselectは409`／`知らないidは400`／`進行中に重ねると409でoperationが載る`／
`休止中のselectは選択だけ書き換える`／`stoppedからのwakeは409`／`drainは0から60で既定15`／
`ブラウザ由来の要求は403`／`JSON以外は415`／`18089を掴めなければcontrolportはnull`／
`ywkstatusにcontrolとdeviceidが載る`。

---

## 付録 出典

- 設計＝`docs/design/ben-a-skeleton-and-build.md` §4・§6。
- 引き継ぎ＝`research/report/irodori-native-handoff-2026-09-04.md`（§1-4・§1-6〜§1-8・§4・§5）。
- 実射＝`research/lab/notes/14-server-contract.md`（T-1〜T-12）・`37-handoff-contract.md`（§1〜§5）・
  `38-handoff-decisions.md`（話者名 17 ケース）・`30-embed-and-gpu-control-facts.md`（env と `._pth`）・
  `40-rocm-warmup.md`（Radeon の暖機）。台本＝`research/lab/bin/37_contract.py`・`38_naming.py`・
  `server_contract.py`。
- 上流の檔:行は pin（`8224daf`／`841fb7c`）における実測。上流を上げたら**行番号ごと確認し直す**。

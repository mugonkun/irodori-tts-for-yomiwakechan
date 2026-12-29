# 準備の段階と進み具合を制御の口で返す（`preparation`）

2026-12-29 夜。枝 `feat/cpu-meter-picker-try`（v2.2.1 の候補）。本体席（yomiwakechan2）の要求 R1・R2・R5 と問い Q3 への手当て。
司令官の指示（逐語・irodori-tts 席へ）＝「本体リポジトリからの要求に従って直しと機能追加、インストールを実施。」
司令官の言葉（逐語・本体席へ）＝「irodori-ttsは初回起動時にモデルのダウンロードとメモリへのロードまで入るから、ステータスも表示しないとあかんかもね。」
「…モデルのダウンロードに300秒かかるケースも想定。／理想の動きとしては、本体wizardが進捗を待つ。ユーザーに何を待ってるか明示。」
「irodori-ttsに必要直しや追加を要求して。／すべて受け入れるように言っておく。」

## 0. いまの姿（直す前）

- 制御の口（18089）は、はじめの準備の窓が開いている間も、ダウンロード中も答える。しかし中身が動かない：同意待ち・ダウンロード中・
  展開中・声のデータの取得中・中断・ダウンロードの失敗のどれでも `{"state":"stopped","changed_by":"startup","reason":null}`。
- その間の `POST /ywk/wake` は 409 `ywk_stopped_by_user`（準備中には合わない答え）。
- 本体は時間（90〜120 秒）で見切るしかなく、声のデータの取得が長い人は、見本の声が irodori にならないまま固定される。

## 1. 足す形（`GET /ywk/control` の最上位・`schema` は 1 のまま・**必ず在る**＝欄が無ければ v2.2.0 以前）

```json
"preparation": {
  "active": true,
  "stage": "downloading_model",
  "label": "声のデータをダウンロードしています",
  "started_at": "2026-12-29T12:00:00Z",
  "stage_since": "2026-12-29T12:00:40Z",
  "overall": 0.63,
  "download": {"label": "声のデータ", "done_bytes": 1100000000, "total_bytes": 1759757216,
               "bytes_per_second": 5800000, "eta_seconds": 114},
  "items": null,
  "progress_seq": 118,
  "last_progress_at": "2026-12-29T12:03:10Z",
  "stall_after_seconds": 90,
  "failure": null,
  "needs_user": null
}
```

| 欄 | 型 | 意味 |
|---|---|---|
| `active` | bool | 準備が進んでいる・利用者を待っている・失敗して止まっている間 true。`idle` と `ready` は false |
| `stage` | string | 下の表。**知らない値は「進行中」と読む** |
| `label` | string | 利用者にそのまま見せられる短い文（秒数・件数は入れない） |
| `started_at` | 時刻\|null | この準備が始まった時刻（準備が 1 度も無ければ null） |
| `stage_since` | 時刻 | いまの段階に入った時刻 |
| `overall` | 0〜1\|null | 全体の進み（画面の棒と同じ重みつき。**戻らない**＝前の画面へ戻って押し直した回だけ `started_at` ごと数え直す。はじめの準備を通らない回は null） |
| `download` | object\|null | ダウンロードの段階だけ。`label`＝落としている物の短い名（部品の内部名は出さない）。バイト数は**その段階の合計**（檔ごとではない）。`total_bytes`・`bytes_per_second`・`eta_seconds` は分からなければ null |
| `items` | object\|null | バイトの無い段階の件数 `{done,total}`（使えるようにする・確認・声の準備） |
| `progress_seq` | int | **本当に進んだ時だけ**増える（バイト・件数・段階の変化）。時計では増えない |
| `last_progress_at` | 時刻\|null | 最後に進んだ時刻 |
| `stall_after_seconds` | int\|null | この段階で、これだけ進みが無ければ「止まっているかもしれない」と見てよい秒数。null＝時間では判断しない（利用者待ち など） |
| `failure` | object\|null | `{code, message, retryable}`。`message` は利用者に見せられる文。`retryable`＝もう一度で直りうるか |
| `needs_user` | object\|null | `{kind, message, action_label}`。利用者の手が要る時。`action_label`＝押す物の名（無ければ null） |

時刻は UTC・秒まで・末尾 `Z`（制御の口のほかの時刻と同じ）。

### 段階

| `stage` | いつ | `stall_after_seconds` |
|---|---|---|
| `idle` | 準備は要らない・何も走っていない | null |
| `waiting_user` | 利用者の操作を待っている（`needs_user` が必ず在る） | null |
| `downloading_runtime` | 動かすための一式（と Windows の部品）を落としている | 90 |
| `installing` | 落とした物を使えるようにしている | 180 |
| `downloading_model` | 声のデータを落としている | 90（v4 は 150＝取得の後の検査で止まって見える） |
| `checking_files` | 新しいファイルを確認している | 60 |
| `starting_server` | 読み上げ側を起こしている | 60 |
| `loading_model` | 声を読み込んでいる | 180 |
| `preparing_voices` | 声の準備（**もう合成できる**） | 120 |
| `ready` | 使える | null |
| `failed` | 失敗して止まった（`failure` が必ず在る） | null |
| `cancelled` | 利用者が中断した（`active` は true・`needs_user` は `retry`） | null |

### `failure.code`

`download_failed`（回線・HTTP）／`disk_full`／`hash_mismatch`／`install_failed`／`model_download_failed`／`windows_parts_failed`／
`ledger_unreadable`（retryable=false）／`notices_missing`（retryable=false）／`start_failed`（＋今までの `reason_code` が分かれば、それ）／`unexpected`。
回線と空き容量を分けられない場面（v4 の声のデータの取得の一部）は `model_download_failed` にまとめる。

### `needs_user.kind`

| kind | いつ | `action_label` |
|---|---|---|
| `consent` | お知らせへの同意の頁 | 「同意して次へ」に当たる今の字 |
| `confirm_start` | これからすることの頁 | 〔準備を始める〕 |
| `choose_other_runtime` | 選んだ動かし方がこの PC で使えない | null |
| `retry` | 失敗の後（`stage` は `failed`・`retryable` が true の回だけ）・中断の後（`cancelled`） | 〔もう一度〕（準備の窓の外では、その場の釦の字） |
| `open_preparation` | 準備の窓を閉じた・まだ要る | 帯の〔はじめの準備をする〕 |
| `start_manually` | 自動で起こさない設定・試作の Radeon で前回失敗 | 帯の釦の字 |
| `windows_permission` | Windows の確認の窓（「はい」待ち） | 「はい」 |
| `answer_dialog` | 部品を調べられず、ランチャが確認の箱を出している | null |

### 決まり

- **「合成してよいか」は今までどおり `state` と 18088 の `runtime.loaded` が正**。`preparation` は利用者に見せるための物。
- `state` は今の 8 値のまま動かさない（準備中は `stopped` のまま・失敗の後のやり直し中は `failed` のまま、が在りうる）。
  本体は **`preparation.active` が true の間は `preparation` を先に見せる**。
- 準備が要ると決まった時は、窓を出す**前**に `waiting_user` を立てる（本体の最初の 1 回の GET から分かる）。
- 準備の窓を閉じた＝`waiting_user`／`open_preparation`（`cancelled` は、走っている途中で〔中断する〕を押した時）。
- 最後の頁（「使えます。」）は利用者待ちにしない＝読み上げ側はもう使える。`stage` は `preparing_voices` か `ready`。
- 準備が走っている・待っている間の `POST /ywk/wake`・`/ywk/gpu/select`・`/ywk/sleep` は 409 **`ywk_preparing`**（新しい符号）。
  当たるのは、**準備の窓が開いている間（これから開く時を含む）と、準備や入れ直しが走っている間だけ**。
  窓を閉じた後（`open_preparation`）と、窓の外の入れ直しが失敗・中断した後は、`preparation` にそう見えていても断らず、今までどおり答える（本体が休止から起こせなくなるのを避ける・2026-12-29 の決め＝`decisions.md` 175 ⑼）。
  ふだんの起動と `start_manually` も当たらない（今までどおり答える）。
- `retryable` が false の失敗は `needs_user` が null（押しても直らない）。載った後に落ちた回は `idle`（`state` が言う）。

## 2. 利用者の手なしで進むか（R2）

- すべて済んでいる PC＝今も手は要らない。
- 一式は揃っていて、声のデータだけ無い＝**同意済み（同じ文面）で、保存してある動かし方が選ばれている物と同じで、その動かし方が
  この PC で使える時は、〔準備を始める〕を押さなくても自動で始める**（設定 `autoContinuePreparation`・**既定は入**。〔中断する〕は残す）。
  前に準備を最後まで通したかは問わない＝声のデータの途中で途切れた初回も、自分で続ける。
  窓が開いてから動かし方を見終えるまでの短い間は、自動で始まる回も `confirm_start` が見える。
  **押さずに始めて最後まで通った回は、準備の窓も自分で閉じる**（〔読み上げてみる〕を押したのと同じ道・途中で止まった回は理由を見せたまま残す）。
  準備の窓は主窓の上に重なって主窓を使えなくするので、開いたままだと、誰も押していないのに主窓を閉じられない
  （本体席が実機で気づいた・2026-12-30＝ランチャを閉じる手が効かなかった）。自分で押して始めた回は、今までどおり最後の画面で待つ。
- **一式が無い・組みかけ・古い回は、押されるのを待つ**＝数 GB の取り直しと Windows の確認の窓を、押さずに始めない。
  司令官の裁定（2026-12-29 夜・本体席の選択式の問い「irodori の初回の『同意と開始』は、誰がどこで押しますか？」への答え・本体席の伝言）＝
  「同意済みなら押さずに始める」。
- まったく新しい PC＝お知らせへの同意と〔準備を始める〕は利用者の手のまま（同意を自動で進めない）。`needs_user` で本体に伝える。

## 2-2. 本体がそのまま見せる文の決まり（本体席の注文）

`label`・`needs_user.message`・`failure.message` は、本体のウィザードが**そのまま 1 行で**出す。
- `label`＝短い名（40 字くらいまで）。
- `message`＝1 行で読める文（40 字くらいまでを目安）。**どの窓の話かが分かる主語を入れる**（例「irodori-TTS の画面で、お知らせに同意して
  〔次へ〕を押してください。」）。本体の窓に出る文なので、「この画面」「下の釦」のような、ランチャの窓の中でしか通じない言い方をしない。

## 3. 試し用の絞り（R5）

環境変数 `YWK_LAUNCHER_TEST_MAX_BYTES_PER_SEC`（正の整数＝毎秒のバイト数）をランチャのプロセスに渡すと、ランチャ自身の取得
（動かすための一式・Windows の部品・v5 の声のデータ）をその速さに絞る。v4 の声のデータ（python の取得）には効かない。
設定の欄にも画面にも出さない（試し用）。値が読めない・0 以下なら絞らない。ログに 1 行出す。

## 4. あわせて直す物

- 準備の窓の〔もう一度〕が、読み込みに失敗して生き残った読み上げ側のせいで通らない件（止めてから起こす）。
- v4 の声のデータの取得のバイト数を、画面と `preparation` に渡す。
- 切り替え・休止中の 503 に `Retry-After` と `X-Ywk-Quiesced: 1` を足す（status と `code` はそのまま）。
- v5 で子が 0 サンプルを返した時は、200 の無音にせず、やり直して駄目なら 500。

## 5. 作った物とこの設計の突き合わせ（2026-12-29 夜・コードを読んで確かめた）

前にここに挙げていた 2 つの食い違いは、どちらも**コードの方を直して解けた**。

- **§2 の `autoContinuePreparation`**＝コードの既定も**入**（`LauncherSettings.cs`。欄の無い設定ファイルも入と読む）。
- **§2-2 の文の決まり**＝口の文を画面の文と分けた（`UiStrings.cs` の `PreparationNeeds*`・`PreparationFailed*`）。どれも「irodori-TTS …」で
  始まる 1 行で、45 字まで（多くは 40 字まで）。画面に出る長い文は、画面にだけ残る。実物の字＝`tests/contract/control-samples.json`。

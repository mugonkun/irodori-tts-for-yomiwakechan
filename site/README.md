# site/ — 公式ページ（landing page）

利用者に「落として入れる」だけをさせるための 1 枚の頁です。開発者向けの言葉は置きません。
出先＝<https://mugonkun.github.io/irodori-tts-for-yomiwakechan/>（`gh-pages` 枝の根）。

## 中身

| 檔 | 何 |
|---|---|
| `index.html` | 頁の全部（CSS も JS も中に書いてある・**外部資産ゼロ**＝外のサイトの画像・font・CDN を 1 つも読まない。画像は `img/` の自前の 4 枚） |
| `developers.html` | 開発者向けのページ（API の呼び方・作法・利用条件）。`index.html` から案内している |
| `favicon.ico` | タブの絵（2 つのページが読む） |
| `app.json` | **アプリ内更新の配布 manifest**（裁定 160・下の §app.json）。人が手で書かない＝`build/make-app-manifest.ps1` が書く |
| `README.md` | この檔（公開の仕方の記帳・**頁には出ない**） |
| `img/` | 画面写真 4 枚の置き場＝使い方の 3 枚と `voices-add.png`（下の §画像） |

- 組み立て（build）はありません。`index.html` をそのまま置けば動きます。
- 明／暗は `prefers-color-scheme` で切り替わります。折り返しと押下域は 400 px 幅（携帯）で確かめる寸法にしてあります。
- 配布物（setup）には入りません。`.iss` の `docs` は明示列挙で、`site\` を含めていません。

## 文の正本と、書く物・書かない物

**文の正本＝`docs/design/v2-copy.md` §5**（憲章 `docs/design/charter.md` の出る物）。
この頁の文字を替えるときは、先に `v2-copy.md` §5 を直してからこちらへ写します。**この頁で文案を先に作らない。**
**いまの `v2-copy.md` §5 は v2.0 の頁の文のまま**です（釦 2 つ・約 5.3 GB）。そのまま写すと、頁が古い内容に戻ります。
下の決まりは、いまの `index.html`（v2.2.1）に合わせてあります。

- **書く物**（`decisions.md` 125）＝⑴ はじめて開いたときにダウンロードが要ることを**釦より先に**書く
  ⑵ その理由（ほかの方が作ったプログラムやモデルを同梱しない方針＝`decisions.md` 8）を添える
  ⑶ 落とす釦は **1 つ**（`dl-cuda`＝`-cuda.exe`・GeForce RTX／Radeon／CPU（高速）共通）。
  `-radeon.exe` は、前の版の Radeon（ROCm）を使っている方のアプリ内更新のために同じ中身で置く物で、頁からは渡さない
  （125 の「版の 2 択を大きく」は、v2.1.0 で 1 つのアプリになって変わった＝`decisions.md` 168-2・168-5）。
- **版の名は 2 つだけ**（`decisions.md` 128-4）＝**`RTX（CUDA）`／`Radeon（ROCm）`**。
  旧い「CUDA 版」「ROCm 版」「gfx1151」の綴りをこの頁に戻さない。
- **報告の送り先は X の `@yomiwakechan`**（`decisions.md` 131）＝脚の 1 行。
  **GitHub のリポジトリ（Issues）へは案内しない。**
- **消し方は `decisions.md` 132／133 のとおりに書く**＝アプリが自分の置き場に持っている物は全部消え、何も聞かれない。
  利用者が声を追加するときに選んだ**元の音声ファイルには触れない**。この 2 文を削らない。
- **1 つのアプリが RTX も Radeon も動かす**（v2.1.0 から・`decisions.md` 168-2）。使うのは、いつも 1 つだけ。
  別々なのは、前の版（v2.0）で 2 つ入れた方だけ（`decisions.md` 133 ⑶ の「別アプリ」は、この方たちの置き場の話として残る）。
  その方への案内＝「前の版を使っている方へ」と、「消えるのは消した方だけ」（よくある質問）の 2 か所は削らない。
- **書かない物**＝sha256・署名・バイト数・`SHA256SUMS.txt`（Release に置くだけ）・`gfx1151`・`cu130`／`cu126`・
  `install.md` への案内。憲章 §6-1 の隠す語（変種・実行系・台帳・サーバ ほか）も 1 語も出さない。
  つなぎ口の番号（`127.0.0.1:18088`／`18089`）は、「アプリ開発者の方へ」の節にだけ書く。
- **はじめの準備の量**＝ダウンロードは GPU で **約 5〜6 GB**・「CPU（高速）」で **約 1.8 GB**・あとから別の GPU を足すとき **約 1〜3 GB**／
  残る量 **約 8 GB**／作業に要る空き **12 GB**（「CPU（高速）」だけなら **2 GB**）
  （憲章 §4 の「数字の 1 枚表」の約 5.3 GB は、v2.0 の時の数）。

## 落とす釦の宛先の決まり方

1. 頁を開いた時に JS が
   `https://api.github.com/repos/mugonkun/irodori-tts-for-yomiwakechan/releases/latest` を 1 回だけ読みます。
2. `assets[]` の中から**檔名の末尾**で選びます＝`-cuda.exe` → 釦（`dl-cuda`）。`-radeon.exe` は頁からは渡しません。
   選べたら `browser_download_url` を釦の宛先にし、釦の下の `version-line` に `tag_name`（例＝`最新版 v2.0.0`）を出します。
3. 取れなかったとき（API が落ちている・回数制限・JS が無効）は
   **HTML に最初から書いてある宛先**＝`https://github.com/mugonkun/irodori-tts-for-yomiwakechan/releases/latest`
   のままにします。釦は必ず押せて、必ずリリースの頁には着きます。

つまり**版を上げても、この檔を直す必要はありません**（檔名の型 `…-cuda.exe` を変えない限り）。
**HTML に版の番号を直書きしない**＝`id="version-line"` の字は `最新版` の 3 文字だけで、
JS が `tag_name` を拾えた回にだけ「最新版 v…」へ書き換わります。拾えなかった回（API が落ちている・
回数制限・JS が無効）は番号を出さないまま、釦がリリースの頁へ送ります。
**まだ落とせない版の番号を見せない**ためで、版を上げても手で合わせる行はありません。

**確かめたこと**（2026-09-11・v2 の書き直しの席。**釦が 2 つだった v2.0 の頁の記録**＝いまの頁は釦 1 つで `dl-rocm` は無く、
`id` は頁の中の行き先にも使っています）

- `html.parser` で通し、閉じ忘れ・食い違い **0**、`id` の重複 **0**（`dl-cuda`／`dl-rocm`／`version-line` の 3 つだけ）。
- 外から読む資産 **0**（`src`／`href` の外部は、釦の 2 本のリリース宛先と脚の `https://x.com/yomiwakechan` だけ）。
- 隠す語の当て込み＝上の「書かない物」と憲章 §6-1 の表を全語で当てて、**見える文にも註にも 0 件**。
- **Chrome の headless で実際に描かせました**＝
  ①幅 400 CSS px（`--force-device-scale-factor=2 --window-size=800,3800`。headless の窓は 500 px 未満に縮まないので、
  倍率で 400 を作る）で横あふれ無し・釦は全幅で押下域 ≥ 56 px、
  ②暗（`--blink-settings=preferredColorScheme=0`）で明暗どちらも読める、
  ③どちらの射でも釦の下に**そのとき公開されている版**が出た＝API を読んで宛先を差し替える道が実際に通っています
  （`file://` から読めた＝別ドメインでも読めます）。
- `api.github.com` は `Access-Control-Allow-Origin: *` を返します。無認証の回数制限は **60 回／時・IP** で、
  超えると 403＝上の 3 の道に落ちます。

## app.json（アプリ内更新の配布 manifest・裁定 160・2026-09-24）

アプリの〔このアプリについて〕の版の行の下に〔新しい版を確認〕が在り、押すと
`https://mugonkun.github.io/irodori-tts-for-yomiwakechan/app.json` を 1 回だけ読みます。
**この頁と同じ枝（`gh-pages` の根）に置く 1 檔**で、`index.html` と同じ手で写します。
設計＝`docs/design/app-update.md`。読み手の実装＝
`launcher/IrodoriTtsYwk.Launcher/Services/Update/AppDistributionContract.cs`。

```json
{ "v": 1, "name": "irodori-tts-ywk", "version": "v2.0.7",
  "builtAt": "…Z", "pageUrl": "https://mugonkun.github.io/irodori-tts-for-yomiwakechan/", "note": null,
  "installers": {
    "cuda":   { "url": "…/releases/download/v2.0.7/irodori-tts-ywk-setup-v2.0.7-cuda.exe",   "sha256": "…", "sizeBytes": 0 },
    "radeon": { "url": "…/releases/download/v2.0.7/irodori-tts-ywk-setup-v2.0.7-radeon.exe", "sha256": "…", "sizeBytes": 0 } } }
```

- 必須＝`v`（1 以外は不成立）・`name`・`version`（**v 前置の表示形**）・
  `installers.<cuda|radeon>.url`（https）・`.sha256`（64 桁の小文字 hex）。
- 任意＝`builtAt`・`pageUrl`・`note`・`sizeBytes`（**表示のみ**＝値で枝を分けない）。未知の欄は無視。
- **手で書かない。** `pwsh -NoProfile -File build/make-app-manifest.ps1` が
  `build/out/installer/` の実物から sha256 と長さを計り、`launcher/Directory.Build.props` の
  `AppDisplayVersion` を版として書きます（`SHA256SUMS.txt` と食い違えば止まる＝嘘の manifest を作らない）。
- リポに置いてある `site/app.json` は**まだ公開していない版の置き札**でも構いません
  （sha256 が 0 が 64 個の初期値）。**公開のスイッチは下の順序の 3 番**です。

## 公開の順序（**資産が先・manifest が後**）

**この順を逆にしない。** 逆にすると、アプリが「新しい版がある」と言ってから取りにいく先が 404 になります。

1. **GitHub Release の資産を先に上げる**（タグ `v<版>`・`…-cuda.exe` と `…-radeon.exe` と `SHA256SUMS.txt`）。
   この時点で着地頁の釦は新しい版を指し始めます（釦は Releases API を読む＝§落とす釦）。
2. `pwsh -NoProfile -ExecutionPolicy Bypass -File build/make-app-manifest.ps1` で
   `site/app.json` を書き直し、`main` に commit します。
3. **`site/` を `gh-pages` の根へ写して push**（下の §公開の仕方）。
   **この push が「アプリ内更新に降ろす」スイッチ**です＝ここまでは、どの利用者のアプリも
   古い `app.json` を読み、「最新です」と答えます。
4. 公開した `app.json` を 1 度ブラウザで開いて、`version` と 2 本の `url` が実物を指していることを見る。

## 画像（4 枚）

撮影済み。画面が変わった版で撮り直す（v2.2.1 で撮り直した）。
古い版の画面を載せない（`v2-copy.md` §9-3 の 5）。

| 場所 | 置く檔 | 写す画面 |
|---|---|---|
| 使い方 1 | `site/img/step1-setup.png` | インストーラーの最初の画面 |
| 使い方 2 | `site/img/step2-setup.png` | はじめの準備の「お知らせ」の画面 |
| 使い方 3 | `site/img/step3-talk.png` | 「発話テスト」のタブで〔読み上げ〕を押した直後 |
| 声を増やす | `site/img/voices-add.png` | 「話者と参照ファイル」のタブ（`docs/guide.md` §5 も同じ檔を読む） |

- 差し替え方＝同じ檔名で置き換え、`index.html` の `<img>` の `width`／`height` を撮った画像の実寸に合わせてください。
  写す画面が変わったら `alt` も直します。
- 宛先は `img/…` の**相対**にしてあります＝`main` の `site/img/` と `gh-pages` の根の `img/` の両方で当たります。
  画像を替えた回は、下の公開の手で `img/` も一緒に写してください。

## 公開の仕方（主席の仕事）

GitHub Pages・`gh-pages` 枝の**根**から出します。**`main` は触りません。**
`main` の作業樹を汚さないよう、`gh-pages` は **worktree を scratchpad に出して**触ります（`ben-e-installer.md` §21）。

```sh
# 初回だけ（枝がまだ無いとき）
git worktree add --orphan -b gh-pages "$SCRATCH/gh-pages"

# 2 度目から
git worktree add "$SCRATCH/gh-pages" gh-pages
cd "$SCRATCH/gh-pages" && git pull --ff-only origin gh-pages
```

```sh
# 写して commit（site\ という階を gh-pages に作らない＝index.html は根に置く）
cp <repo>/site/index.html <repo>/site/developers.html <repo>/site/favicon.ico "$SCRATCH/gh-pages/"
cp <repo>/site/app.json "$SCRATCH/gh-pages/"           # 版を上げた回だけ（＝公開のスイッチ・裁定 160）
# img は中身を写す（`cp -r site/img …/gh-pages/img` は、もう在る img の中に img/img/ を作り、画像が替わらない）
mkdir -p "$SCRATCH/gh-pages/img" && cp <repo>/site/img/* "$SCRATCH/gh-pages/img/"
touch "$SCRATCH/gh-pages/.nojekyll"                    # 初回だけ（Jekyll に触らせない）
cd "$SCRATCH/gh-pages"
git add index.html developers.html favicon.ico app.json .nojekyll img
git commit -m "landing page v2.0.0"
git push origin gh-pages
```

```sh
# 片付け（worktree を残さない）
cd <repo> && git worktree remove "$SCRATCH/gh-pages"
```

- Pages の設定は **Settings → Pages → Source = Deploy from a branch → `gh-pages` / `/ (root)`**。
  API なら `source.branch=gh-pages, source.path=/`。**一度入れたら以後は触りません**（v1.1.0 の回に有効化済み）。
- リポジトリは 2026-09-10 から public なので Pages も出ます。「private だから出ない」という旧い註は**古い**。
- 出るまでに 1 分ほどかかります。押してから **釦（1 つ）の宛先が実物の資産（`-cuda.exe`）に変わるか**を、公開した頁で 1 度確かめてください。
- 版を切る手順の中の位置＝`ben-e-installer.md` §18 の段 6（Release 公開）の**あと**。
  `site/index.html` が変わった回だけ走らせます。

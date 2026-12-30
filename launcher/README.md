# launcher/ — ランチャ UI（**便 D**・便 A では本 README のみ）

> **便 A の時点で、このディレクトリには実装が無い。**便 D が入る前の申し送りだけを置く。
> 正典＝`decisions.md`。契約＝`docs/contract.md`。受け入れ条件＝`docs/acceptance.md`。

## 1. 何を作るか

**WPF（.NET）のランチャ**。この機体に .NET SDK 10.0.400 がある（`decisions.md` 25）。

ランチャは 3 つの役目を持つ。

1. **初回取得**＝台帳（`ledger/*.json`）を読み、実行系（埋め込み Python＋wheel）とモデルと
   `vc_redist.x64.exe` を取得し、sha256 で検証して `%LOCALAPPDATA%\irodori-tts-ywk\` に展開する。
   進捗は `server/ywk_fetch_models.py` の**進捗 JSON 行**を読んで出す。
2. **サーバの親**＝env を組んで
   `runtime\<variant>\python.exe -m ywk_server --host 127.0.0.1 --port 18088` を子プロセスで起こし、
   stderr を取り込んで状態を判定する。**bat は使わない**（文字コード事故の反面教師＝
   `research/local-additions/`）。**窓を閉じればアプリが終わり、子もツリー kill される**
   （裁定 124＝トレイには常駐しない・§13）。
3. **単体 TTS の UI**＝利用者が自環境で GPU・CUDA 版・パラメータ・参照ボイスを試す
   （配信外の読み上げテスト＝`decisions.md` 15）。**本体からの読み上げ司令は、ここで指定した
   GPU・CUDA 版を暗黙に使う**（device は Server プロセスの env でしか決まらない＝1 プロセス 1 デバイス）。

**上流の `gradio_app.py` は使わない**＝device の choices が型名だけ（`cuda:1` を選べない）・env を
1 欄も読まない・CLI に device 引数が無い（`research/lab/notes/36` P-4）。
gradio を依存から外すと配布サイズも 43〜82 MB 減る。

## 2. 決まっていること

| # | 事項 | 出典 |
|---|---|---|
| 1 | 起動主体は**配布版**＝本体は `/health` で見つけるだけ | `decisions.md` 6 |
| 2 | ポート **18088**・bind `127.0.0.1`・**api_key なし** | `decisions.md` 2 |
| 3 | GPU は **UUID（と PCI bus id）で保存**し、起動時に index へ解決する（列挙 ≤ 5 s）。index は再起動で変わりうる | `docs/acceptance.md`「GPU」行 |
| 4 | 精度は **device 連動**（GPU→bf16・CPU→fp32）。上級者設定で上書き可（Radeon 版を除く） | `decisions.md` 7・`docs/radeon.md` |
| 5 | 焼く既定＝**`preload=false`**（裁定 105＝bind してから裏でモデルを載せる。裁定 7 の `preload=true` を覆した）・`empty_cache_interval=0`・`allow_no_ref_voice=false`＋alias「デフォルト」・v4.1-Small 決め打ち・`voices_dir` は絶対パス・ready 待ち 120 s（**声を読み込んでいる最中だけ 600 s まで伸びる**＝決裁 135 ⑴・§7-6） | `decisions.md` 7・105・135 |
| 6 | **`voices/` と `voices.json` の所有者はランチャ**（上流の登録 API 4 口は使わない＝日本語名が 400 になる） | `docs/contract.md` ⑷ |
| 7 | 話者メタ（表示名・caption 既定・既定パラメータ）は**配布版の台帳** `voices/voices.ywk.json`（上流に置き場が無い） | 同 |
| 8 | 既定 steps は **40**（上流既定）。UI のプリセットで 10 を選べる。**本体の指定が来たら必ず勝つ** | `decisions.md` 10 |
| 9 | CPU 合成は**UI にだけ**露出し、配信用途では非推奨と明記する | `decisions.md` 13 |
| 10 | ~~透かしは**既定 ON**・切る経路を持たない~~ → **透かしは掛けない**（v2.1.2 から。「このアプリについて」の「音に埋め込まれる印」の段と `AboutWatermarkText` も無くした） | `decisions.md` 9 → 169 |
| 11 | 状態判定は stderr の **3 行**＝`ywk_server <版> upstream=…`／`Uvicorn running on`／`runtime loaded in`（裁定 105 で 3 行目は**bind の後**に出る＝順序が変わっただけで行は同じ。wrapper は手前に `runtime load started` も出す） | 設計書 §4-1・§25・`docs/acceptance.md`「ログ」行 |
| 12 | **422 の本文 echo をログに流さない**（1 発 5 KB＋絶対パス） | `docs/acceptance.md`「ログ」行 |
| 13 | 参照ボイス欄には **Ethical Restrictions 1（No Impersonation）の但し書き**を出す | `README.md` §4 |
| 14 | Radeon 版は **bf16 固定＋起動時暖機**（段の 3 射＋自然尺 1 射）・`/ywk/status.warmup` で進捗 | `docs/radeon.md` |

## 3. 決まっていないこと（便 D で決める）

1. 画面の構成・話者台帳（`voices.ywk.json`）の書式。
2. 「デフォルト」を削除・改名できるようにするか（`research/lab/notes/37` §4-6 の ξ）。
3. CUDA 版の切替の実装＝**V-1** site-packages 2 本を `._pth` の 1 行で切替（+3,937 MB・切替 0 s）／
   **V-2** 都度 DL（1,781／2,470 MiB）／**V-3** cu130 のみ＋手順書。
   **`._pth` 書換での切替は未実射**（`research/lab/notes/36` W-7）。
4. 終了時の扱い（本体の元栓は「自分が起こした個体だけ落とす」流儀＝本体 §9 ⑤。配布版が常駐主体に
   なるとこの前提が変わる）。
5. 話者 100 件級の一覧の所要（上流は毎要求 `iterdir()`＝キャッシュ無し・**未実測**）。

## 4. 落とし穴（実射で分かっているもの）

| # | 事実 | 効き |
|---|---|---|
| 1 | **`._pth` があると `PYTHONPATH` は無視される**（`PYTHON*`／`IRODORI_*`／`HF_*` の env は効く） | **パスは `._pth` の専管・設定は env**。混ぜない |
| 2 | `IRODORI_VOICES_DIR` は**絶対パス必須**（既定は CWD 相対で起動時に `mkdir`） | 読取専用の導入先だと起動で落ちる |
| 3 | **CPU×bf16 は起動時 `ValueError`**／**fp32×GPU 不在は黙って CPU に落ちて 200**（340 倍遅い） | 精度の device 連動は安全装置。黙った転落を塞ぐ |
| 4 | 上流は device 文字列を検査せず、モデルを載せてから **6〜11 s 後に落ちる** | ランチャ（と wrapper）が起動前に 0 s で弾く |
| 5 | `voices.json` が壊れると **一覧だけ 500・`/health` は 200** | 配布版は 500 を返さず「0 件＋理由」を返す |
| 6 | 同一 stem の `.wav` は `.pt`／`.speaker.safetensors` に**黙って勝つ** | 事前計算潜在は別 stem か `voices.json` 別名で置く |
| 7 | `voice` と `irodori.no_ref` を同時に送ると**参照が黙って落ちる** | 契約で同時指定を 400 にした（`docs/contract.md` ⑷） |
| 8 | 合成は 1 プロセス 1 本の直列（`max_concurrent_synthesis` 既定 1） | 配信中に UI で試し撃ちすると読み上げが待たされる。UI に警告を出す |

## 5. 停止域

- `upstream/` は読むだけ（`__pycache__` を作らない＝`PYTHONDONTWRITEBYTECODE=1`）。
- `C:/IrodoriTTS/`・`C:/irodori-TTS-server/`・`yomiwakechan2` に書かない。
- 第三者バイナリをリポ内（`build/out/` と `.venv-dev/` 以外）に置かない。

---

## 6. 骨組みが入った（2026-09-05・便 D・骨組み席）

**§3「決まっていないこと」のうち 3 件が決まった**（設計書 `docs/design/ben-d-launcher.md` §9 に逐語）。
残り 2 件（「デフォルト」の削除可否・話者 100 件級の所要）は実装席へ持ち越し。

### 6-1 いま在る物

| 物 | 中身 |
|---|---|
| `IrodoriTtsYwk.sln` | 2 プロジェクト（本体＋テスト） |
| `Directory.Build.props` | net10.0-windows・nullable・**ImplicitUsings=disable**・版の一元定義（`AppDisplayVersion`） |
| `IrodoriTtsYwk.Launcher/App.xaml(.cs)` | 単一起動（Mutex）・2 個目の起動で窓を前に出す合図・終了時にツリー kill（裁定 124 でトレイは消えた＝§13） |
| `IrodoriTtsYwk.Launcher/AppServices.cs` | **組み立ての 1 箇所**。実装席はここへ自分の実装を差す |
| `IrodoriTtsYwk.Launcher/Views/MainWindow.xaml(.cs)` | **空の枠**（`MainTabs` に TabItem を足す） |
| `IrodoriTtsYwk.Launcher/Contracts/` | 共有の型 9 群（下） |
| `IrodoriTtsYwk.Launcher.Tests/` | 純ロジック 46 本（実機・GPU・HTTP に触れない） |

### 6-2 共有の契約（`IrodoriTtsYwk.Launcher.Contracts`）

| # | 型 | 何を約束するか |
|---|---|---|
| ⑴ | `LedgerFile`・`LedgerItem`・`ModelsLedger`・`VcRedistLedger` | `ledger/*.json` と 1 対 1。`Urls` が url→fallback_url の順を持つ |
| ⑵ | `IDownloader`（`DownloadRequest`／`DownloadProgress`／`DownloadResult`） | Range 再開・sha256・`.part`→Rename・進捗（bytes／ETA） |
| ⑶ | `IRuntimeInstaller`・`IPthWriter`・`PthTemplate` | wheel／sdist／archive／python-embed の展開と `._pth`（`PthTemplate.Render` は純関数） |
| ⑷ | `IServerProcess`・`ServerState`・`ServerLogParser`・`ServerExitCodes`・`ServerEnvironment` | 状態機械・stderr の行読み・exit 2／3 の理由 1 行・env の組み立て |
| ⑸ | `IWrapperClient`・`WrapperResult<T>`・応答の型一式 | `/health`・`/params`・`/ywk/status`・`/ywk/voices`・`/v1/audio/speech`・`/ywk/warmup`・`/ywk/voices/precompute`（**口が無ければ `Available=false`**） |
| ⑹ | `IGpuEnumerator`・`GpuInfo`・`GpuResolver`・`IDriverCheck`・`DriverRequirement` | UUID 保存→index 解決・ドライバの下限（cu130 ≥ 580／cu126 ≥ 560.76） |
| ⑺ | `IVoiceStore`・`IVoicesJsonWriter`・`VoiceIds` | `voices.ywk.json` と上流の `voices.json`・「デフォルト」の常在と並び |
| ⑻ | `LauncherSettings`・`ISettingsStore`・`JsonSettingsStore` | `settings.json`（原子的保存・壊れていても既定で立ち上がる） |
| ⑼ | `AppPaths`・`RuntimeVariants`・`AppVersion` | 導入先と利用者データの分割・変種の 2 系統の名前・版と上流 pin |

### 6-3 実装席への申し送り

1. **`AppServices` に差す**。`Server`・`Wrapper`・`Downloader`・`RuntimeInstaller`・`GpuEnumerator`・
   `VoiceStore`・`VoicesJsonWriter` が空いている。差し替えは起動の 1 度だけ。
2. **純関数はもう在る**＝`ServerEnvironment.Build`・`ServerLogParser.Classify`／`NextState`・
   `PthTemplate.Render`・`GpuResolver.ResolveIndex`・`DriverRequirement.Check`・`VoiceIds.Order`。
   同じ判断を 3 席で 3 回書かない。
3. **テストは純ロジックだけ**（継ぎ目は public コンストラクタ・`InternalsVisibleTo` は使わない）。
4. **煙試験は私設ポート**（18094 以降）で、終わったら必ずツリー kill。8088・7861 は起こさない。

```powershell
dotnet build launcher\IrodoriTtsYwk.sln --nologo     # 警告 0
dotnet test  launcher\IrodoriTtsYwk.sln --nologo     # 46 本
```

---

## 7. 画面が入った（2026-09-05・便 D・L3 席＝Views／ViewModels）

**§3「決まっていないこと」の 1（画面の構成）が決まった。**残る 2 件（「デフォルト」の削除可否・
話者 100 件級の所要）は据え置き＝前者は**削除できない**方に倒した（契約 ⑷ 4-2 の常在に合わせた・
`VoiceRow.CanRemove` が偽）。

### 7-1 樹

```
launcher/IrodoriTtsYwk.Launcher/
  Mvvm/          ObservableObject.cs・RelayCommand.cs（自前・依存追加なし）
  ViewModels/    MainViewModel（束ねる）・StatusViewModel・VoicesViewModel・TryViewModel・
                 SettingsViewModel・AboutViewModel・FirstRunViewModel
                 ＋純関数の道具＝UiText・MemoryEstimate・ReleaseFlavor・LogTail・
                   SpeechRequestBuilder・VoiceRow(Builder)・VoiceNameValidator・
                   WarmupStagesText・NumericInput
  Audio/         IAudioPlayer・NAudioPlayer（NAudio・MIT）・WavInfo・WavGain（どちらも純関数）
  Views/         MainWindow（5 タブ）・StatusView・VoicesView・TryView・SettingsView・
                 AboutView・FirstRunWizard（窓）
```

### 7-2 決めた 4 つ（後続が前提にしてよい）

1. **ViewModel は WPF の型に触れない**。`Dispatcher` も持たない＝**スレッド跨ぎの marshal は View の
   仕事**（`MainWindow` が `Dispatcher.BeginInvoke` で ViewModel を呼ぶ）。おかげで ViewModel は
   xUnit から素で作れる（継ぎ目は public コンストラクタ・`InternalsVisibleTo` は使わない）。
   `CommandManager.RequerySuggested` も使わない（可否は `RaiseCanExecuteChanged` を明示で叩く）。
2. **選択肢は配布樹が決める**（`ReleaseFlavors`）＝`ledger/runtime-rocm-*.json` を持つ配布物は
   Radeon 版で、CUDA の選択肢を出さない（裁定 5）。さらに**台帳が実在する変種だけ**に絞る＝
   取得の始まらない選択肢を見せない。版の種類を exe に焼かないので、同じ exe が両リリースで動く。
3. **「既定に戻す」は欄を空にすることで表す**（`NumericInput`・`SpeechRequestBuilder`）＝
   空欄は `null`（載せない）・`0` は `0`（載せる）。上流は範囲検査を持たないので、
   歩数・読み速さ・seed は**撃つ前に 0 s で弾く**（`SpeechRequestBuilder.Build`）。
4. **試聴・再生は wav だけ**＝`NAudio.WinMM` と `NAudio.Core` に `Mp3FileReader`／`AudioFileReader`
   が入っていない（2026-09-05 に nupkg の型一覧を機械で確認）。依存を増やさないので、参照として
   受ける 8 拡張子のうち **wav 以外の試聴が「未対応」**になる（登録・合成には影響しない）。
   再生の音量は裁定 52 のとおり **−16 dBFS 相当へ揃える**が、**檔は 1 バイトも書き換えない**
   （`WavGain.ComputeGain` は純関数・持ち上げは山が 1.0 を超えない上限で頭打ち）。

### 7-3 UIA の名前（受け入れ条件 D-7・`probe/d-launch-probe.ps1` が使う）

主要コントロールに `AutomationProperties.AutomationId` を振ってある。実測（この機体・2026-09-05・
私設データディレクトリ・**サーバも GPU も起こさずに**窓だけ立てて `UIAutomationClient` で読んだ）＝

| 画面 | 拾える id（抜粋） |
|---|---|
| 窓 | `MainWindow`・`MainTabs`・`MainStateText`・`MainEndpointText`（**本文は空**）・`MainVersionText`・`MainHeaderText`（開発ビルドだけ本文が入る）　＋ **v2.0 段 A の新設 10**＝`MainBandStateText`・`MainBandReasonText`・`MainBandActionButton`・`MainBandHostText`・`MainOpenLogButton`・`MainGearButton`・`MainDetailOverlay`・`MainDetailTabs`・`MainDetailCloseButton`・`SettingsAdvancedExpander`。**`MainStartButton`・`MainStopButton`・`MainFirstRunButton` は 設定 › 詳細 へ要素ごと移した**（id は 1 字も替えていない）。**帯の中の「使う GPU」の欄**（v2.2.1 で設定のタブから要素ごと移した＝id は `Settings…` のまま・メモリのメーターのすぐ上）＝`SettingsGpuPickerPanel`・`SettingsGpuPickerCurrentText`・`SettingsGpuPickerCombo`・`SettingsGpuPickerSwitchButton`・`SettingsGpuPickerMessageText`・`SettingsGpuPickerNoteText`・`SettingsGpuReportButton`・**`SettingsGpuPickerCpuFastItem`**（v2.2.0 で新設＝一覧の終わりの「CPU（高速）」の行・出せる機体だけ・一覧を開いている間だけ見える・制御の口の一覧には出ない）。**メモリのメーター**＝GPU で動かす回は `MainGpuMeter`／`MainGpuMeterBar`／`MainGpuMeterText`・CPU で動かす回は入れ替わりに `MainMemoryMeter`／`MainMemoryMeterBar`／`MainMemoryMeterText`（v2.2.1 で新設＝メインメモリ・このアプリの分は python とその子の合計）　＋ **v2.2.2 で新設**＝`MainBandDisplayDriverText`／`MainBandDisplayDriverReasonText`（画面のドライバが止まった記録の黄色い知らせ） |
| タブ | `TabTry`（**先頭＝既定**）・`TabVoices`・`TabSettings`　＋ 歯車の層の中に `TabStatus`・`TabAbout`（`MainGearButton` を押してから探すこと） |
| 詳しい状態 | 畳みの外＝`StatusStateText`・`StatusReasonText`・`StatusGpuMismatchText`・`StatusSettingsPendingText`。**`StatusAdvancedExpander`（新設・既定は閉）の中**＝`StatusGpuText`・`StatusDeviceText`・`StatusVariantText`・`StatusWarmupText`・`StatusPrecomputeText`・`StatusMemoryPanel`／`StatusMemoryText`・`StatusLatentCacheText`・`StatusVoiceMemoryText`・`StatusUpstreamMismatchText`・`StatusNoticesText`・`StatusLogBox`・`StatusEndpointText`（**要素と id は残すが本文を常時は出さない**＝18088 を出す面は帯 1 つだけ） |
| 声 | `VoicesGrid`（列は 5→**4**＝1 名あたりのメモリの列を消した）・`VoicesBrowseButton`・`VoicesSourcePathBox`・`VoicesNewNameBox`・`VoicesNewCaptionBox`・`VoicesAddButton`・`VoicesPreviewButton`・`VoicesStopPreviewButton`・`VoicesRemoveButton`・`VoicesRefreshButton`・`VoicesPreviewBlockedText`・`VoicesRemoveBlockedText`・`VoicesMessageText`・**`VoicesCountText`**（新設・一覧の下の薄字＝数は出さない）。**`VoicesAdvancedExpander`（新設）の中**＝**`VoicesSelectedMemoryText`**（是正・段 C の検分で**要素ごと**ここへ移した＝この 1 行は `MiB`／`GiB` を綴るので、置き場は 詳細 に限る＝`v2-copy.md` §1-8 の `UiText` の行）・`VoicesPrecomputeButton`・`VoicesRestorePresetsButton` |
| 辞書（v2.0.11・新設＝`decisions.md` 166） | `TabDictionary`・`DictionaryView`・`DictionaryNoteText`・`DictionaryExampleText`・`DictionaryGrid`（列は 文字／読み）・`DictionaryCountText`・`DictionaryFromBox`・`DictionaryToBox`・`DictionaryAddButton`・`DictionaryRemoveButton`・`DictionaryUpButton`・`DictionaryDownButton`・`DictionaryMessageText`。登録・削除・並べ替えは即 `<データ樹>\dictionary.json` へ書く（保存の釦は無い） |
| 発話テスト | ふだん＝`TryInputBox`・`TryInputLengthText`・`TryVoiceCombo`・`TryStepsPreset10`／`TryStepsPreset40`（札は「はやい」「きれい」）・`TryCaptionBox`（**人物像**＝`voice_caption`。v2.2.1 で前の 1 欄の id を引き継いだ）・`TryInstructionsBox`（v2.2.1 で新設＝**演技指示**＝`instructions`）・`TryIgnoredText`（同＝人物像が使われなかった回だけ出る 1 行）・`TrySpeedBox`・`TrySynthesizeButton`・`TryReplayButton`・`TryStopButton`・`TrySaveButton`・`TryResultText`・`TryMessageText`・`TryConcurrencyText`・`TryQualityNoteText`（v5 の声のデータの回だけ＝品質の 2 択と `TryStepsBox` は押せない）。**`TryAdvancedExpander`（新設）の中**＝`TryStepsBox`・`TryCfgTextBox`・`TryCfgCaptionBox`・`TryCfgSpeakerBox`・`TrySeedBox`・**`TryDetailText`**（新設＝所要 ms・RTF・seed の内訳） |
| 設定 | ふだんの 4 つ＝`SettingsAutoStartCheck`・`SettingsWarmupCheck`・`SettingsVoicesDirText`＋**`SettingsOpenVoicesDirButton`**・**`SettingsOpenLogButton`**（3 つとも新設）。**`SettingsAdvancedExpander` の中**＝`SettingsGpuCombo`／`SettingsRefreshGpuButton`／`SettingsGpuMessageText`／`SettingsDriverText`・`SettingsVariantCombo`／`SettingsVariantNameText`／`SettingsVariantBlockText`・`SettingsPrecisionCombo`／`SettingsPrecisionNoteText`・`SettingsPrecomputeCheck`／`SettingsPrecomputeNoteText`・`MainStopButton`／`MainStartButton`／`MainFirstRunButton`・**`SettingsDifferentialUpdateCheck`**（段 F で新設＝更新のとき、新しくなった分だけ取り直す）・**`SettingsGpuMemoryLimitBox`／`SettingsGpuMemoryLimitNoteText`**（v2.0.7・裁定 160 で新設＝GPU メモリの上限・詳細 7 行目＝6 行目の直後）・**`SettingsCpuFastQualityCombo`／`SettingsCpuFastThreadsCombo`／`SettingsGpuNotUsedText`**（動かし方が CPU（高速）の間だけ出る＝その間は GPU・音質と速さ（精度）・声の下ごしらえ・GPU メモリの上限の欄を畳む・`docs/design/cpu-fast.md` §7）・`SettingsDataDirText`＋**`SettingsOpenDataDirButton`**（新設）／`SettingsAppDirText`（`SettingsModelDirText`・`SettingsRuntimeRootText` は「データ」に畳んで伏せた・id は据え置き）・`SettingsClearCacheButton`／`SettingsCacheMessageText`・`SettingsPortBox`／`SettingsPortNoteText`（**伏せてある**）・**`SettingsSmartAppControlText`**（v2.0.2 で新設＝**スマート アプリ コントロール**が有効／評価中の機体だけ出る状態 1 行＝`decisions.md` 140。札は v2.0.3 で「スマート アプリ コントロール: 有効」／「…: 評価中」に直した＝`decisions.md` 147）。畳みの外の下端＝`SettingsApplyButton`／`SettingsRevertButton`／`SettingsMessageText`。**退役 7**＝`SettingsShowMemoryCheck`・`SettingsWarmupStagesBox`・`SettingsWarmupVoicesBox`・`SettingsEmptyCacheBox`・`SettingsEmptyCacheNoteText`・`SettingsReadyTimeoutBox`・`SettingsReadyTimeoutNoteText`。**v2.2.2 で新設**＝`SettingsRadeonSafeModeCheck`・`SettingsRadeonSafeModeNoteText`（gfx1151 以外の Radeon を選んでいる間だけ見える）。**v2.2.3 で退役**＝`SettingsCpuFastFixCaptionVoiceCheck`（人物像の声の固定・設定の項目 `cpuFastFixCaptionVoice` は残るが効かない） |
| このアプリについて | 畳みの外＝`AboutTitleText`・`AboutDisclaimerText`・`AboutVersionText`・`AboutEthicsText`・`AboutLicensesDirText`・**`AboutGuideButton`**／**`AboutSaveLogButton`**（新設）＋**`AboutSavedLogText`**／**`AboutOpenReportFolderButton`**（是正・段 C の検分で新設＝〔報告用のログを保存〕を押した後だけ出る 1 行と、その檔を開く釦）。**`AboutAdvancedExpander`（新設）の中**＝`AboutUpstreamText`・`AboutNoticesPathText`・`AboutLicenseList` |
| 初回取得（v2.0＝はじめの準備） | `FirstRunWizard`・`FirstRunStepTitle`・`FirstRunStepNumber`・`FirstRunNoticesBox`・`FirstRunAcceptCheck`・`FirstRunVariantCombo`・`FirstRunVariantNoteText`・`FirstRunDriverText`・`FirstRunSizeText`・`FirstRunProgressBar`／`FirstRunProgressText`・`FirstRunTrailList`・`FirstRunBackButton`／`FirstRunNextButton`／`FirstRunCancelButton`・`FirstRunMessageText`　＋ **v2.0 段 B の新設 12**＝`FirstRunNoticesSummaryText`・`FirstRunNoticesFullButton`・`FirstRunNoticesExpander`・`FirstRunDecisionText`・`FirstRunPlanText`・`FirstRunPhaseText`・`FirstRunProgressDetailText`・`FirstRunUacNoticeText`・`FirstRunDoneText`・`FirstRunAdvancedExpander`・`FirstRunNoticesUnreadableText`（お知らせの全文が読めない回だけ出る 1 行）・`FirstRunWhyText`（段 2 の「なぜ落ちるのか」）　＋ **v2.0.2 の新設 1**＝`FirstRunSmartAppControlText`（**スマート アプリ コントロール**が有効な機体だけ・段 2 に出る告知＝`decisions.md` 140。文は v2.0.3 で「読み込めないことがあります」に直した＝`decisions.md` 145／146／147）　＋ **v2.2.3 の新設 1**＝`FirstRunModelsReusedText`（働いている間、声のデータが もう在る回だけ出る 1 行）。`FirstRunStepTitle` は、落としている間だけ、落としている物を名乗る |

**タブの中身は選ぶまで作られない**（WPF の `TabControl` は遅延生成）＝台本は `SelectionItemPattern`
でタブを選んでから、そのタブの id を探すこと。**畳み（`Expander`）の中も同じ**＝開くまで実体が無いので
UIA からは見えない。はじめの準備で動かし方を自分で選ぶ（`FirstRunVariantCombo`）には、
先に `Open-YwkFold -Root <wizard> -Id 'FirstRunAdvancedExpander'` を撃つこと（v2.0 段 B＝
選ぶ段そのものは廃した＝アプリがドライバから決める。**id は 1 つも消していない・移しただけ**）。

**釦は出せる段にだけ出す**（v2.0 段 B の是正）＝`FirstRunBackButton` は戻れる段（＝`BackVisible`）、
`FirstRunCancelButton` は走っている間（＝`IsBusy`）だけ**見える**。要素と id はどの段でも在るが、
`Visibility` が畳まれている間は UIA から拾えない＝台本は「その段で出るはずの釦」だけを探すこと。
同じく `FirstRunNoticesSummaryText`・`FirstRunNoticesFullButton`・`FirstRunNoticesExpander`・
`FirstRunAcceptCheck` は**お知らせの全文が読めた回だけ**見え、読めない回は代わりに
`FirstRunNoticesUnreadableText` が出る。

**「発話テスト」のタブは裁定 116（2026-09-09）まで「試し撃ち」と名乗っていた**＝変えたのは利用者の目に入る札
（タブの Header・ウィザードの完了文と「しゃべらせてみる」の札・声の一覧のツールチップ）だけで、id（`TabTry`・`Try*`）と
内部名（`TryView`・`TryViewModel`・設定の `lastTest*`）は据え置き。台本は名前ではなく id で掴むこと。
**v2.0 段 C で札がもう 1 度動いた**（下の §14）＝タブ「話者」→「**声**」・「状態」→「**詳しい状態**」・
釦「合成して再生」→「**しゃべらせる**」・「wav に保存…」→「**音声ファイルに保存…**」ほか。
**id と内部名は 1 つも動いていない。**

### 7-4 ライセンスの索引（裁定 51 の記帳先）

exe に焼かれる第三者物の許諾文は **`licenses/dotnet/`**（`licenses/README.md` §1 の索引表にも
1 対 1 で載っている＝`build/check-licenses.ps1` が突合する）。

| 檔 | 中身 |
|---|---|
| `licenses/dotnet/README.md` | 何が焼かれ、どの版で、どこから写したかの逐語（＋欠落の記帳） |
| `licenses/dotnet/dotnet-runtime-LICENSE.txt` | .NET ランタイム（`Microsoft.NETCore.App.Runtime.win-x64`）の MIT |
| `licenses/dotnet/windowsdesktop-runtime-LICENSE.txt` | WPF／WinForms ランタイムの MIT |
| `licenses/dotnet/dotnet-runtime-THIRD-PARTY-NOTICES.txt` | .NET ランタイムが同梱する第三者物の通知 |

**NAudio 2.2.1（MIT）の全文は未取得**＝nupkg が SPDX の名乗りと `licenseUrl` しか持たない
（`licenses/dotnet/README.md` §3 に欠落として記帳済み・卓の裁定待ち）。**L3 席は NAudio の版も
参照の仕方も変えていない**（`NAudio.WinMM` 2.2.1 のまま・`WaveOutEvent`／`WaveFileReader`／
`VolumeSampleProvider` の 3 型だけを使う）。

### 7-5 検分（この機体・2026-09-05）

```powershell
dotnet build launcher\IrodoriTtsYwk.sln --nologo   # 警告 0・エラー 0
dotnet test  launcher\IrodoriTtsYwk.sln --nologo   # 356 本（うち L3 が 130 本）
```

窓の煙試験は**私設のデータディレクトリ**（`YWK_LAUNCHER_DATA_DIR`）に
`autoStartServer:false`・`port:18094` の `settings.json` を置き、`YWK_LAUNCHER_RUNTIME_DIR` を
**渡さずに**（＝`python.exe` が見つからず子プロセスが起きない形で）立てた。**8088・18088・7861 を
含めどのポートも開いていないこと**を `Get-NetTCPConnection` で確認し、終わったらツリー kill した。

### 7-6 ready 待ちの期限（決裁 135 ⑴・v2.0.1）

**期限は 2 段である。**

| 段 | 何秒 | いつ働くか | 綴っている所 |
|---|---|---|---|
| 契約 ⑵ の期限 | **120 s**（CPU 変種だけ 300 s） | 起こしてから **`/health` が返る**までの期待。ここは 1 秒も伸ばさない | `RuntimeVariants.ReadyTimeoutDefault`・`LauncherSettings.EffectiveReadyTimeout` |
| 読み込みの硬い上限 | **600 s** | 上の期限を過ぎたとき、⑴ 子プロセスが生きている ⑵ 口が開いている ⑶ `runtime.loaded=false` かつ `runtime.error` が無い、の **3 つが揃った回だけ 1 度**伸ばす | `ServerProcess.LoadingHardCap`・`ServerProcess.IsLoadingInProgress` |

**どちらの期限もこの待ちの頭（子を起こし終えた所）から数える**＝ポート検め・変種の門
（`python -c import torch`・最長 15 s）・spawn（3 s）のぶんは含めない。含めると、
`import torch` がいちばん遅い機体＝まさに伸ばしたい機体で、約束した 600 秒が 18 秒ほど短くなる。

**期限に立った 1 標本だけでは決めない**（`ServerProcess.CanExtendForLoading`）＝`/ywk/status` の
1 標本は `WrapperClient.DefaultTimeout`（5 s）で切れ、切れた標本は「届かない」扱いになる。
決裁 136 が名指しする状態（Defender が 3.3 GB を初回スキャンする最中に torch が 3.06 GB を mmap する）は、
まさにその 1 標本が遅れ得る状態である。そこで**一度でも「読み込み中」を見ていれば、届かない標本が
`ServerStateMachine.UnreachableSamplesToDowngrade`（3 標本）続くまでは伸ばせる**＝見張りが `Ready` を
降ろす基準と同じ値で、ready 待ちだけが見張りより短気になることはない。

`settings.json` の **`readyTimeoutSeconds`** の意味は変えていない＝**0 以下なら変種の既定**（120／300 s）、
正なら**その秒数が契約 ⑵ の期限になる**。600 s より長い値を書いた機体では**そちらが勝つ**
（硬い上限は「下限としての上限」＝`max(readyTimeoutSeconds, 600)`）。そのとき 2 段目は**伸びしろが無い**ので
**そもそも入らない**（「900 秒では終わりませんでした。…900 秒まで待ちます。」という自家撞着の 1 行を残さない）＝
その機体は自分で書いた期限どおりに断る。欄そのものは設定画面から退役してあり
（`SettingsReadyTimeoutBox`／`SettingsReadyTimeoutNoteText`）、手で書けば従来どおり効く。

**なぜ 2 段にしたか**＝RTX 機の段 H 射 2（清浄な機体・ドライバ 616.92）で、取得の直後の 1 回目が
120 秒に届かず、ウィザードが「止まりました。準備に時間がかかりすぎました。…」で終わって
`firstRunCompleted` が偽のまま残った（〔もう一度〕では 36.62 秒・以後の起動は 12 秒）。
**子は生きていて口も開いていた**＝壊れていない個体を断っていたのであって、期限が事実と合っていなかった。

**遅さの原因はここでは直っていない**（決裁 136）＝当初の「ディスクキャッシュが冷えていた」説は
**撤回**され（その NVMe の実効読みでは 3.06 GB は 1〜2 秒）、GPU の JIT も実測で除外された。
残る本命は **Windows Defender のオンアクセス初回スキャン**（そのとき初めて書かれた実行系 25,300 檔・
3.3 GB とモデル 3.06 GB を、import／LoadLibrary／mmap の瞬間に同期スキャンする）である。
**600 s は「壊れない」ための緩和であって原因には届かない**＝⒜ 展開の最後に檔を一度読んで温める段と
⒝ 待ちの 1 行の言い換え（安全機能の確認である旨）・⒞ 経過秒を毎秒動かすこと（決裁 137）は
**別の工事**で入れる。この §7-6 はその前段である。

**伸ばしている間に出る物**（**v2.0.1（2）で書き直した**＝決裁 136 ⒝・137 ⒝⒞）

- 状態帯＝`Listening` のまま「**準備しています…（12 秒）**」（`BandText.PreparingWith`）＋
  理由の 1 行「**声を読み込んでいます。初めてのときは、パソコンの安全機能が新しいファイルを
  確認するので数分かかります。**」（`BandText.PreparingVoicesWhy`）。**赤にもならず、1 手も出さない。**
  **記帳しておいた食い違いはここで消えた**＝v2.0.1（1）までの括弧「初回は 1〜2 分かかります」と
  ウィザードの「数分かかることがあります」は、決裁 136 が原因を**安全機能の初回確認**と名指した
  のを受けて、**2 行とも同じ事実を言う形へ一緒に**書き直した（片方だけ動かしていない）。
- はじめの準備のウィザード＝「起動の確認」は**段の頭から**「**起動しています（12 秒）…**」
  （`FirstRunViewModel.StartingLine`）で始まり、**口が開いた瞬間に文言だけ**が
  「**声を読み込んでいます（12 秒）… 初めてのときは、パソコンの安全機能が新しいファイルを
  確認するので数分かかります。**」（`FirstRunViewModel.LoadingVoicesLine`＝純関数・綴りは
  `UiStrings.WizardLoadingVoicesHead`／`Tail`）へ替わる。
  差し替えを起こすのは `MainViewModel.ApplyServerState` が `Listening` を見た回だけで、
  ほかの段の文言は 1 字も動かない（`FirstRunViewModel.ReportLoadingVoices`）。
  **刻みはそこで止めない**（是正・検分）＝`Start()` は冪等なので秒は 0 へ戻らずに続く。
  頭から刻むのは、起こしてから口が開くまで（python.exe の起動と読み込みの始まり＝実測 12 秒以上）
  が「動くか確かめています。」のまま**1 行も数も動かない窓**だったからである。
- **秒は 1 秒ごとに動く**（`ElapsedTicker`＝決裁 137 ⒞）＝
  `Task.Delay` を `ConfigureAwait(true)` で待つ非同期の輪で、**UI の綱を 1 度も塞がない**
  （`Thread.Sleep` も `DispatcherTimer` も使わない＝窓の無い試験でも刻める）。
  刻むのは⑴ ウィザードの**待たせる 3 段**＝モデルの取得・新しいファイルの確認・起動の確認
  （`FirstRunViewModel.LoadingTicker`＝3 段が 1 つの刻みを使い回す。同時には走らない）
  ⑵ 主窓の帯（`StatusViewModel.PreparingTicker`＝`Starting`／`Listening` の間だけ）の 2 箇所で、
  **文を組むのは純関数のまま**である（帯は `BandContext.ElapsedSeconds` に数を受け取るだけ）。
  帯は**応答が消えて降格した枝でも秒を添える**（是正・検分）＝秒の無い文を返していたころは、
  毎秒組み直しても同じ 1 行になり、束縛が動かず「準備しています…」のまま止まって見えた。
- 記録（ログ）＝`ServerProcess.LoadingStillRunningLine` の 1 行（画面には出ない）。

### 7-6a 新しいファイルの確認の段（決裁 136 ⒜・137 ⒜・v2.0.1（2））

**600 s の緩和は「壊れない」ための物で、原因には届いていなかった**（§7-6 の末尾）。
その原因＝**Windows Defender のオンアクセス初回スキャン**の代金は、**誰かが最初に触ったときに
必ず払う**。選べるのは**どこで払うか**だけである＝「起動の確認」で 1 行が止まったまま払うか、
**数が動くバーの下で**払うか。v2.0.1（2）は後者にした。

| 事 | 値 |
|---|---|
| 段 | `FirstRunStep.Warmup`（**展開とモデルの取得のあと・起動の確認の前**） |
| 実装 | `Services/Ledger/NewFileScan.cs`（`RunAsync`・`ShouldReport`・`Enumerate`・`ReadOnce`） |
| 読む所 | `AppPaths.ResolveRuntimeDir(変種)`（無ければ `RuntimeRoot\<変種>`）と `AppPaths.HfHomeDir`。**モデルの窖は `blobs` を数えず `snapshots` の繋ぎを辿る**（是正・検分＝繋ぎを作れない機体では `snapshots` が複製になり、両方読むと同じ 3.5 GB を 2 度読む） |
| 読み方 | 頭から 1 度ずつ・`FileOptions.SequentialScan`・同時 2 本（`FirstRunViewModel.WarmupParallelism`・上限 4）・**檔は 1 つも書き換えない**・**塊（1 MiB）ごとに〔やめる〕の合図を見る** |
| 画面 | 「新しいファイルを確認しています（1,234 / 25,300・63 秒）」（数え上げの最中は「新しいファイルを数えています（12,345・7 秒）」）＝**檔の数と経過秒の 2 つが動く**（是正・検分＝3 GB の 1 檔を読む間は檔の数が動かないので、秒が無いと数十秒止まって見えた） |
| 通知 | **毎秒 2 回まで**（`NewFileScan.ReportInterval` 500 ms＝25,300 回の束縛更新を投げない。最後の 1 通だけは間隔にかかわらず必ず配る） |
| バー | 取り分 **.10**（取得 .50・展開 .10・モデル .25・確認 .10・起動 .05＝総和 1・**逆行しない**） |
| 中断 | 〔やめる〕で止まる＝**冪等**なので、次に開いた回はもう 1 度読むだけ（2 度目は安い） |
| 失敗 | **しない**＝開けない檔は数えて飛ばす（`Skipped`）。開けない 1 檔で準備を断らない |
| 設定 | **1 つも足さない**（決裁 137 の「設定の要らない規則」） |
| 記録 | 「新しいファイルを確認しました（25,300 件・61.5 秒）。」（`FirstRunViewModel.WarmupDoneLine`） |

**UI の綱では 1 バイトも読まない**（決裁 137 ⒞）＝数え上げも読みも `Task.Run` の中で、
戻りだけが `ConfigureAwait(true)` で綱へ帰る。同じ見直しで**取得と展開の段の同期の檔読み**も
綱の外へ出した（`RuntimeLooksSound`／`TryPlan`／`FreeBytes`／`ReadLedgerFile`）＝
円盤がスキャンで詰まっている最中に、判定だけで窓が固まっていた。

**モデルの段も動く**（是正・検分）＝取得系が 0.5 秒ごとに配る `overall_downloaded` は、
窓へ渡る途中で 1 行の文字列へ畳まれて**数が落ちていた**（`ModelFetchEvent.Fraction` に呼び手が無かった）。
継ぎ目を `IProgress<ModelFetchProgress>`（文＋割合）に広げ、**バーはその割合で動く**。
名乗りにも秒を添える（「声のデータをダウンロードしています（63 秒）」）＝遅い回線で 1 % に
5 秒以上かかる回の保険である。

**測り方**＝`probe/freeze-meter.ps1`（新設・読むだけ）。1 秒ごとに
`FirstRunProgressText`／`FirstRunPhaseText`／`FirstRunStepTitle`／`MainBandStateText` と
`IsHungAppWindow`（user32）を CSV へ落とし、**どれも変わらなかった最長の間**と
**固まった標本の数**を終いの 1 行で告げる（`-StopWhenWizardCloses`／`d-launch-probe.ps1 -FreezeMeter`／
`wizard-probe.ps1 -Meter`）。**判定は「ウィザードの 3 つの行」だけ**で、
**働いている段の間だけ**を数える（是正・検分）＝⑴ 帯は**自前の秒**を刻むので、同じ束に混ぜると
「必ず毎秒変わる」ことになり判定が成り立たない（帯の静止は別の数として印字する）
⑵ 同意の頁・完了の頁・失敗で止めた段は**設計どおり静止する**ので、判定に入れると
何も固まっていない回が不合格になる（こちらも別の数として印字する）。
CSV は**1 行ずつ**書き出す（途中で殺されても標本が残る＝長い静止の回こそ要る記録である）。

**それでも止まる 3 つ**＝⑴ 子プロセスが消えた（終了コードの理由 1 行）⑵ `runtime.error` が載った
（「モデルの読込に失敗＝…」＝裁定 105 ⑷ の路・伸ばさない）⑶ 硬い上限まで伸ばしても載らなかった
（「起動が 600 秒で終わりませんでした。…」＝帯は 3 部品に言い直す）。

### 7-7 `settings.json` に足した 1 欄＝`variantChosenByUser`（決裁 135 ⑵・契約 ⑻・v2.0.1）

```json
{ "variant": "cu126", "variantChosenByUser": true }
```

**`true`**＝設定 › 詳細 の一覧か、ウィザードの畳みの一覧で**利用者が動かした**。
**`false`**＝アプリが勧めて決めた（`VariantRecommendation.Recommend`）。
**欄が無い**（v2.0.0 までの `settings.json`）＝**判らない**＝従来どおりの推測に落ちる
（「まだ 1 度も通しておらず、綴りが配られたままの既定」でなければ選ばれた物とみなす）。
**推測は書き戻さない**ので、次の保存から本当の真偽が入る。

**なぜ要るか**（是正・検分）＝`variant` は**前の回にアプリ自身が書いた値**でもあるので、
それだけを見て「設定で選んだ」と読むと ⑴ 一度も選んでいない利用者に
「設定で選んだ ROCm で動かします。」と名乗り（Radeon 版では GPU の選択肢が 1 つしか無い）
⑵ 〔はじめの準備をやり直す〕を押してもアプリが決め直さない＝ドライバを上げても古い変種のまま、
という 2 つの壊れ方をする。

**真を書くのは 2 箇所だけ**＝`SettingsViewModel.Variant` の setter と
`FirstRunViewModel.Variant` の setter（どちらも利用者の 1 手）。読むのは
`FirstRunViewModel.IsExplicitChoice` 1 箇所である。
**〔はじめの準備をやり直す〕から開いた回は、真でも明示として扱わない**
（`MainWindow.ShowFirstRun(decideAgain: true)` → `CreateFirstRun(openedForAcquisition: false)`）＝
その 1 押しは「この機体に合わせてもう一度決めてほしい」という意味だからである。

**契約 ⑻＝欄を足すのは schema を上げない**（古いランチャは黙って読み飛ばす）。
同じ回に `SettingsDefaults.ApplyVariant` を**実際に呼ぶ**ようにした（是正・検分）＝
それまでどこからも呼ばれておらず、裁定 65・設計書 §5 が約束した
「Radeon 版は暖機が既定 ON」「cpu へ替えたら GPU の UUID／名を落とす」が 1 度も効いていなかった。

## 9. 画面の 2 巡目（2026-09-05・便 D（2）・画面席 LB）

> §8 は起動席（LB は §9 を使う）。**この節も実装の逐語**であって §1〜§7 の設計を覆さない。

### 9-1 GPU メモリの帯（裁定 87 ⑴・67 ⑵⑶）

`/ywk/status.memory` の欄が確定したので `Contracts/WrapperResponses.MemoryStatus` を
**11 欄**（`device`・`allocated`・`reserved`・`max`・`gpu_total`・`gpu_free`・`gpu_used`・
`latents`・`latents_total`・`sampled_at`・`error`）に合わせた。画面の読み替えは

| 画面の語 | 欄 | 出所 |
|---|---|---|
| **使用量** | `allocated` | torch の allocator（**このプロセス**） |
| **占有量** | `reserved` | 同上 |
| **GPU 全体** | ~~`gpu_used` / `gpu_total`~~ | ~~`mem_get_info`（**カード全体・他プロセス込み**）~~ |

〔**裁定 110（2026-09-08）で撤回**＝⑴ 状態帯は `gpu_used`／`gpu_total` を**出さなくなった**・
⑵「カード全体（他プロセス込み）」という読み自体が撤回された（Windows の ROCm では
**自プロセス相当**で、他プロセスを含まない）。いまの帯は
**使用量／占有量＝torch の allocator の中**（頭に `torch ` と名乗る）＋
**このプロセス／GPU 全体＝Windows の GPU 計数（PDH）と DXGI の専用メモリ**（共有メモリは含まない・
TTS が使っている GPU ごとに 1 組）である。設計は `docs/design/ben-d-launcher.md` §27、
JSON の欄そのものは互換のため据え置き（`docs/contract.md` ⑹ 6-1）。〕

`null` は `—`（0 と混ぜない）・`device` が `cpu` なら「CPU（GPU メモリなし）」・欄ごと無ければ
「未対応」。`sampled_at` は**文字列のまま**持つ（地域設定で揺らさない）。

### 9-2 概算は「1 名あたり」が主役（low 13）

状態帯は `1 名あたり「<話者>」＝…（全員分＝全部を同時に載せたときの上限 …）`。
**焼いてある話者は `memory.latents[<id>]` の実サイズ**（「実測」と書く）で、焼いていなければ
係数 0.70 GB に「実測前の概算」を添える。話者一覧の「メモリ（1 名あたり）」列も同じ 1 行である。

### 9-3 潜在キャッシュ（裁定 67 ⑴）

設定の `SettingsPrecomputeCheck`（三値＝中間は変種の既定）を状態帯が
`潜在キャッシュ ON／OFF（焼いた話者 n 名・合計 m MB）`（`StatusLatentCacheText`）で受ける。
件数と合計は `memory.latents` が正本で、口が無ければ一覧の `latent` の数だけを名乗る（合計は `—`）。

### 9-4 窓は `/ywk/status` を叩かない（low 3）

`MainWindow` の `DispatcherTimer` を落とし、`IServerProcess.LatestStatus`／`StatusSampled` を
読むだけにした。**状態の書き手は状態機械 1 本**＝`Warming` の出入りも窓は書かない
（`MainViewModel.ApplyStatusSample` は描くだけ）。

### 9-5 試聴は wav だけ・削除は Command（low 11・14）

`VoiceRow.CanPreview` は `.wav` のときだけ真。押せない理由（`PreviewBlockedReason`）は
ボタンの `AutomationProperties.HelpText`・`ToolTip`・1 行の表示（`VoicesPreviewBlockedText`）の
3 箇所に同じ文言で出る。削除も `RemoveCommand` に寄せ（確認窓は View が
`VoicesViewModel.ConfirmRemove` に差す）、理由は `VoicesRemoveBlockedText` から読める。
一覧の見出しは **「表示名（＝話者 id）」と「参照 wav の檔名」**（`HeaderTemplate` の `ToolTip` 付き）。

### 9-6 実測（この機体・rocm-gfx1151・私設ポート 18098・**8088／7861／18088 は無傷**）

```
[ready] ok=True text=待機 seconds=26.53
[band] StatusDeviceText      = cuda:0／AMD Radeon(TM) 8060S Graphics（gfx1151）／bf16
[band] StatusMemoryText      = 使用量 1.73 GB／占有量 2.07 GB／GPU 全体 2.33 GB / 99.74 GB（最大 3.01 GB）
[band] StatusLatentCacheText = ON（焼いた話者 0 名・合計 0 B）
[band] StatusVoiceMemoryText = 1 名あたり「デフォルト」＝参照なし（増えません）（全員分＝全部を同時に載せたときの上限 7.70 GB）
[stop] private port listening = False / python 残骸 0
```

## 10. 統合の 2 巡目（2026-09-05・便 D（2）・統合席）

> §8 は起動席・§9 は画面席。**この節も実装の逐語**であって §1〜§7 の設計を覆さない。
> 詳細と実射の逐語は `docs/design/ben-d-launcher.md` §19。

### 10-1 席と席の間に落ちていた 3 つ

1. **窓が変種の門に入力を渡していなかった**＝`MainViewModel.StartServerAsync` は
   `ServerLaunchPlan.Build` を通すようになり、`Variant`（台帳の綴り）・`DriverVersion`
   （`GpuEnumerator.DriverVersionOf`）・`InstalledVariants`（`VariantGate.DetectInstalled`）を載せる。
   載せる前は門が env の `YWK_VARIANT`（cu130 と cu126 が `cuda` に畳まれた名）で代用していたので、
   **断れても勧める先が `cpu` に落ちた**。実射＝`cu130 はこの機体で GPU を見られません
   （is_available=False・device_count=0）。rocm-gfx1151 か cpu の変種に切り替えてください。`
2. **写したプリセットが上流の別名表に入っていなかった**＝`LauncherComposition.PrepareVoices`
   （新設・**テストの継ぎ目は public**）が、移送→初回展開→**`voices.json` の書き出し**まで通す。
   `PresetVoices` が書くのはランチャの台帳（`voices.ywk.json`）だけなので、これが無いと
   **11 名は画面に見えるのに合成できない**（`GET /v1/audio/voices` にも試し撃ちの候補にも出ない）。
3. **走行中で断られた焼きを出し直していなかった**＝`VoicesViewModel` が
   **409 `ywk_precompute_running`**（機械可読な code で判定・文言では見ない）で断られた話者を覚え、
   `MainViewModel.ApplyStatusSample` が配る `/ywk/status.precompute` が走行中でなくなった標本で
   **1 度だけ**出し直す。`rocm-*` は ready の直後にプリセット 11 名を焼くので、その最中に足した
   話者はここを通らないと永久に「未」のままだった。

### 10-2 無人検分は 57 段（`probe/d-launch-probe.ps1`）

1 巡目の 31 段に、裁定 87・88 の 26 段を足した＝**変種の門**（別個体・私設ポート 18099・
子プロセス 0）・**プリセット話者の 4 箇所突合**（数は台帳の `status: done` を数える＝
いまは **12 名**〔裁定 118〕。台本に数は焼いていない）・**削除の押せない理由（`HelpText` と表示が同文言）**・
**GPU メモリの 4 数**・**潜在キャッシュの ON/OFF と件数**・**概算 → 実測の切り替わり**・
**死活 2 種**（待機中の kill／合成中の kill）。`-GateOnly` で門だけ 6 秒で撃てる。

```
pwsh -File probe/d-launch-probe.ps1 -Port 18094 -GatePort 18099          # 0 failure(s) of 57
pwsh -File probe/d-launch-probe.ps1 -Exe build/out/launcher/win-x64/IrodoriTtsYwk.Launcher.exe `
     -Port 18095 -GatePort 18099 -DataDir $env:TEMP\ywk-d-launch-probe-exe   # 0 failure(s) of 57
```

### 10-3 検分（この機体・2026-09-05）

```powershell
dotnet build launcher\IrodoriTtsYwk.sln --nologo   # 警告 0・エラー 0
dotnet test  launcher\IrodoriTtsYwk.sln --nologo   # 476 本（統合席の新規 9 本を含む）
pwsh -File build\release-build.ps1                 # exe 69,608,415 B（66.4 MiB）・EXIT=0
```

実射の逐語＝起動 → 待機 **27.6 s**（2 度目以降 23.2 s）・門の拒否 **2.95 s**・
待機中の kill から「失敗」まで **0.31 s**・合成中の kill から「サーバが落ちました」まで **0.39 s**・
`使用量 1.74 GB／占有量 2.06 GB／GPU 全体 2.36 GB / 99.74 GB（最大 3.64 GB）`・
`ON（焼いた話者 12 名・合計 1.2 MB）`・`1 名あたり＝潜在参照（実測 113.4 KB）`。
**8088・7861・18088 は一度も起こしていない**（私設ポートは 18094／18095／18099 だけ）。

## 11. ランチャの 3 巡目（2026-09-05・便 D（3）・ランチャ席）

> **この節も実装の逐語**であって §1〜§7 の設計を覆さない。触ったのは `launcher/**` だけ
> （`server/`・`build/`・`probe/`・`ledger/`・`docs/`（設計書 §21 を除く）には 1 行も触っていない）。

### 11-1 入った物（裁定番号つき）

| # | 裁定 | 何が変わったか |
|---|---|---|
| ⑴ | 94 ⑴ | **初回取得ウィザードの自動進行**＝取得→展開→モデル→起動は成功したら自動で次へ。押下は **5**（同意チェック・同意して次へ・変種・取得を始める・発話テストへ）。失敗した段だけで止まり、文言は「もう一度」＋理由 1 行。段の出入りは `Trail` に `― <段の名>` として残る。「中断」は各段で効く（`FirstRunViewModel.AdvanceAsync`） |
| ⑵ | 90 Q-E2 ⑶ | **取得キャッシュの削除**＝⒜ 初回取得を通した後、「発話テスト」で 1 射 200 が返ったら `<data>\cache` の中身を残らず消す（置き場自身は残す・消したバイトをログと Trail に）⒝ 設定に手動の「取得キャッシュを消す（n GiB）」⒞ **消す前の関門**＝`python.exe` の在否と `settings.runtimeLedgers[<変種>]` と配布樹の台帳の一致（どちらか欠ければ 1 バイトも消さない）。**名前で選ばない**のは、前の台帳の原檔・打ち切った `.part`・名前が変わった檔が残って「展開後（cache 削除後）」の実測が合わなくなるからである。ただし**関門を通していない変種だけが名指す原檔は残す**（是正・便 D（3）の 3 巡目＝実機の cache 4.14 GB のうち 2.41 GiB が cu126 専用で、rocm の関門を通しただけの掃除がそれを消していた。`CacheCleaner.ProtectedFileNames`）（`Services/Ledger/CacheCleaner.cs`） |
| ⑶ | 91 | **`settings.json` に `runtimeLedgers` と `installedAppVersions`（変種ごとの表）**（展開が通った直後にその変種の欄だけ焼く）。起動時に配布樹の台帳と突き合わせ、食い違えば状態帯に 1 行と「実行系を組み直す」1 手（cache から再展開・cache が無ければ足りない檔だけ取得から。**押す前に取り直す量を 1 行で名乗り**、走っている間は帯と「やめる」を出す）。**版だけが動いたときは 1 手を出さず焼き直して黙る**。**焼き印を押すのは `site-packages\*.dist-info` の件数が台帳と合う樹だけ**（組みかけの樹に押すと、掃除の関門が自分で作った値と突き合わせて通ってしまう）（`Services/Ledger/RuntimeStamp.cs`・`MainViewModel.RebuildRuntimeAsync`） |
| ⑷ | 94 ⑶ | **展開係数を変種ごとの実測に**＝cu126 **1.69**・rocm-* **2.98**・cpu **3.60**・cu130 は未実測で **3.3**。見積りの 1 行は「（展開は実測 2.98 倍）」「（展開は推定 3.3 倍）」と出し分ける（`FetchPlanner.ExpansionFactorFor`） |
| ⑸ | 92 の low 6 | ⒜ `UiText.Bytes` の綴りを **GiB／MiB／KiB** に（1024 進なのに GB と綴っていた）⒝ 「（最大 …）」を**使用量の隣**へ・`memory.error` は「（一部の欄が読めませんでした：…）」⒞ 「未対応」と **「—（サーバが動いていません）」** の出し分け ⒟ `MemoryStatus.Latents` が JSON の `null` でも落ちない（`EffectiveLatents`）⒠ `MainViewModel` の Failed 2 箇所を `IServerProcess.ReportPreflightFailure` 経由に ⒡ 「GPU メモリの欄」は「適用」した瞬間に効く（`StatusViewModel.MemoryPanelVisible` へ束縛）⒢ 409 の待ち行列は**受け取られるまで落とさない**（3 回落ちたら諦めて理由を残す） |
| ⑹ | §20-5 ⑴ | **窓が 60 秒黙る**の手当て＝`AsyncRelayCommand` の受け口を**全例外**に（型の数え上げをやめた）・`ProcessRunner` と `ServerProcess` に**「起こす」段そのものの期限 3 s**（`Process.Start` を別スレッドへ逃がして待ち、見限った個体は後から起きたら殺す。1 度の「サーバ起動」で同じ `python.exe` を 3 回起こす＝窓の列挙・門の検分・子なので、3 つとも止まって 9 s＝無人検分の budget 10 s の内側）・`MainViewModel` は列挙が落ちても理由 1 行を残して先へ進む・`Status`／`Voices`／`Try`／`Settings`／`FirstRun` の各手の `Faulted` を画面へ繋いだ |

### 11-2 UIA の名前（§7-3 への追加）

| 画面 | 足した id |
|---|---|
| 状態 | `StatusRebuildRuntimeText`・`StatusRebuildRuntimeButton`（裁定 91 の 1 行と 1 手＝食い違っていないときは**木に出ない**。焼き印の無い樹は起動時にいまの台帳で焼き直して黙る）・`StatusRebuildProgressText`・`StatusRebuildProgressBar`・`StatusRebuildCancelButton`（組み直しが走っている間だけ木に出る＝是正・便 D（3）の 3 巡目） |
| 設定 | `SettingsClearCacheButton`（文言は `取得キャッシュを消す（n GiB）`／空なら `（空です）`）・`SettingsCacheMessageText` |

`StatusMemoryPanel` は `Visibility` を `StatusViewModel.MemoryPanelVisible` に束縛したので、
設定で外して「適用」を押すと**その場で木から消える**（以前は次の起動まで残った）。

### 11-3 `settings.json` に足した 2 欄（契約 ⑻）

```json
{ "runtimeLedgers":       { "rocm-gfx1151": "<ledger/runtime-rocm-gfx1151.json の sha256（小文字 hex 64 字）>",
                            "cu126":        "<ledger/runtime-cu126.json の sha256>" },
  "installedAppVersions": { "rocm-gfx1151": "v2.0.9", "cu126": "v2.0.9" } }
```

**鍵は変種**（是正・便 D（3）の 3 巡目）。1 巡目は `runtimeLedgerSha256`／`installedAppVersion` の
**1 組しか無かった**が、実行系は変種ごとに在るので、両方組んである機体で設定の変種を切り替えただけで
「実行系を組み直してください」の偽警告が出て 1 手が押せるようになり、押せば健全な実行系を消して
数 GiB を取り直した（裁定 88 ⑴ が勧める「cu126 → cpu へ切り替える」導線がそのまま落ちる）。
取得キャッシュの関門（`CacheCleaner.Blocked`）も同じ値を見るので、切り替えた瞬間に掃除まで止まった。

- どの変種の欄も**無くてよい**（古い `settings.json`・台本で組んだ樹は「いつ組んだか判らない」＝黙る）。
- **1 巡目の 2 欄は読まない**（変種の名を持たないので、いまの変種の欄へ畳むと同じ穴を作り直す）。
  焼き印を失った樹は次の起動でいまの台帳から焼き直されるので、誰も 4 GB をやり直さない。
- 焼くのは**その変種の欄だけ**（`LauncherSettings.SetRuntimeStamp`）。
- `docs/contract.md` ⑻ の欄の表は本席の担当パス外なので**卓が 2 行足すこと**
  （裁定 95 の票は 1 巡目の綴りで書かれているので、**この形で**足すこと）。

### 11-4 検分（この機体・2026-09-05）

```powershell
dotnet build launcher\IrodoriTtsYwk.sln --nologo --no-incremental   # 0 個の警告・0 エラー
dotnet test  launcher\IrodoriTtsYwk.sln --nologo                    # 554 本（499 → +55）
```

新規の釘は `IrodoriTtsYwk.Launcher.Tests/RoundThreeTests.cs` の 1 檔にまとめてある。
既存檔で直したのは**綴りと文言が動いた 5 本**と、`IServerProcess` に口が増えた偽物 1 つだけ。
**実 GPU・実ポート・子プロセス・外への取得には 1 つも触れていない**
（起こすのは「起こせない実行檔」1 本で、それも起きない）。

## 12. 増えたプリセットと取得への導線（2026-09-10・裁定 121）

司令官の報告（逐語）＝「**話者一覧にシャンパンコールがないね。**」「**初回起動から、モデルダウンロードへの
導線を追加してほしい。単に、サーバー起動失敗となるから。**」設計＝`docs/design/ben-d-launcher.md` §29。

### 12-1 同梱の話者は「増えた分だけ」起動で入る

- 台帳 `voices.ywk.json` に **`presets_installed_ids`**（この台帳へ 1 度でも差し出したプリセット id）が増えた。
  `presets_installed` の印は据え置き（意味も変わらない）。
- 起動は `PresetVoices.InstallIfFirstRun`（初回展開）に続けて **`PresetVoices.InstallNew`**（増分）を通す。
  足すのは「配布樹の `voices/presets.json`（`status: done`）に居て、`presets_installed_ids` にも台帳にも
  居ない id」だけ＝**利用者が消した 1 名は起動では戻らない**（戻す口は話者画面の
  「同梱のプリセットを入れ直す」＝`PresetVoices.Restore` のまま）。
- 足した回は状態帯のログに `同梱の話者を N 名足しました：名1・名2` が 1 行出る
  （窓より前に走るので `LauncherComposition.Note` の控えに積み、主窓の構築が流す）。
- **`presets_installed_ids` の無い台帳**（≦ v1.0.1）は、いま台帳に居るプリセットで種を蒔く＝
  そこで消してあったプリセットは**1 度だけ**戻る（次の起動からは戻らない）。v1.0.1 は public 化
  （裁定 120）以後 Latest なので、該当するのは開発機だけではない＝**利用者に見せる文にも書く**
  （`docs/release-notes/v1.0.2.md`・`docs/install.md`）。
- **改名（裁定 108）は記録も一緒に改める**＝`MigrateRenamed` は `presets_installed_ids` の旧い id を
  新しい id へ移す。移さないと新しい名が「まだ差し出していない」と読まれ、利用者がその 1 名を消した
  次の起動で戻ってしまう。同じ理由で `InstallNew` は**足した話者が 0 名でも記録が増えた回は台帳を書く**。

### 12-2 実行系／モデルが無ければ取得へ導く

- **`Services/Models/AcquisitionCheck.cs`**（新設）＝`Check(paths, settings)` が
  `RuntimeReady`（変種の `python.exe`）・`ModelsReady`（`HF_HOME/hub` の snapshot と `refs/main`）・
  `MissingModelFiles`・`Summary` を返す。**檔の在否と長さだけ**（通信も python も無し・sha256 も取らない）で、
  在否の規則は `server/ywk_fetch_models.py` の `_resolve_cached`／`refs_main_path` と同じ物を使い、
  台帳が長さを名乗る檔は `FileInfo.Length` も突き合わせる（途中で切れた檔を「揃っている」と読まない）。
  `ledger/models.json` が読めない配布樹では「揃っている」と答える（材料が無いのに急かさない）。
- **見るのは、いまの動かし方の系統だけ**（v4＝`models.json`・v5＝`models-v5.json`＝`LedgerFileNames.ModelsFor`）＝
  GPU の人に v5 を、CPU（高速）の人に v4 を取らせない。v5 は `<data>\models\v5\` の 1 檔で、取るのは
  `Services/Models/CpuFastModelFetcher.cs`（python を使わず `HttpDownloader` で直に取る）。
- **v5 の路には revision が入らない**ので、長さが同じまま中身が新しくなった回を長さでは見分けられない。
  取った時に台帳の写し（`models\v5\.ledger.json`・v4 は今までどおり `models\.ledger.json`）を置き、
  写しの sha256 が今の台帳と違えば「足りない」と読む。「入れ直す」の 1 押しでも一緒に取る。
- **CPU（高速）は `vc_redist` を通らない**（`RuntimeVariants.NeedsVcRedist`＝torch の無い一式に要らない）。
- **AVX2 の無い CPU では CPU（高速）を一覧に出さない**（`AppPaths.HasAvx2`）。設定に残っていた回は、起こす前に断る。
- CPU（高速）の実行ファイル（`<アプリ>\cpu-fast\irodori-cpu.exe`）が無い回は、はじめの準備では戻せないので、
  起こす前に断って入れ直しを案内する（`BandText.CpuFastExeMissingReason`）。
- 主窓は `firstRunCompleted` が真でも `MainViewModel.NeedsAcquisition` が真なら**自動起動をやめて**
  ウィザードを出し、Trail とログに `実行系／モデルが揃っていないため、取得からやり直します（不足＝…）` を残す。
- 「サーバ起動」の事前検査は、実行系が無い断りにもモデルが無い断りにも
  `上の「初回取得をやり直す」から取得してください。` を付ける。
- 状態帯は、取得が未了だと読める失敗のときだけ `取得が未了です。` と「取得へ進む」を出す
  （`StatusViewModel.IsAcquisitionFailure`＝事前検査の 1 文か、`モデルの読込に失敗＝` の理由に
  `OSError`／`does not appear to have a file`／`offline`／`not found`／`No such file`／`LocalEntryNotFound`）。
  押下は窓が繋ぐ（`StatusView.AcquireRequested` → `MainWindow.ShowFirstRun`）＝ViewModel は WPF に触れない。
  **檔を見た結果は事前検査の断りに勝つ**＝取得を済ませてウィザードを閉じれば、`Failed` の理由が残っていても
  帯は下がる（個体がモデルを読めずに落ちた回は残す）。判断は設定の「適用」でも引き直す（変種が動くため）。
- **ウィザードは揃っている実行系を落とし直さない**＝`FirstRunViewModel.RuntimeLooksSound()`（`python.exe` が在る・
  展開の件数が台帳と合う・展開に使った台帳が配布樹と同じ）が真なら取得と展開の段を飛ばしてモデルの段へ行く。
  取得キャッシュは 1 射目で空にする（裁定 90 Q-E2 ⑶）ので、飛ばさないと数 GiB の再取得と健全な樹の
  作り直しになる。

### 12-3 UIA の名前（§7-3 への追加）

| 画面 | 足した id |
|---|---|
| 状態 | `StatusAcquisitionText`・`StatusAcquireButton`（取得が未了だと読める失敗のときだけ木に出る） |

### 12-4 検分（この機体・2026-09-10）

```powershell
dotnet test launcher -c Release --nologo    # 674 合格・1 skip（総数 675・新設 25 本）
```

**窓は立てていない**（UIA 実射なし＝走っている個体は止めない）。`installer-build.ps1` も走らせていない。

## 13. ただの TTS エンジンにする（2026-09-10・裁定 124・126＝v1.1.0）

司令官の評価（逐語・RTX 3090・ドライバ 537.58・v1.1.0 の前の版を清潔導入した後）＝
「**このアプリは開発者向けではない。ただのTTSエンジンとしてvoiceroid2のような動作を期待している。
アプリ終了でサーバーを落とし、VRAMを開放せよ。**」設計＝`docs/design/ben-d-launcher.md` §30。

### 13-1 窓を閉じたらアプリが終わる（裁定 6 の反転）

- `App.xaml` の `ShutdownMode` を **`OnLastWindowClose`** にし、`MainWindow.OnClosing` は
  **取り消さない**（隠さない）＝鳴っている音を止め、見張りの購読を外して閉じる。
- 終了の後始末は **`Services/Server/ShutdownSequence`**（WPF に触れない＝xUnit から撃てる）＝
  `StopServerTree(server, 15 秒)` が **どの状態からでも** `StopAsync`（ツリー kill）を待ち切り、
  `DisposeAsync` まで通してから返る。期限切れは理由 1 行を返して諦める（終われないアプリを作らない）。
- **トレイは無くなった**＝`NotifyIcon`・トレイのメニュー（開く／サーバ起動／停止／終了）・
  `ReleaseFlavors.TrayText`／`App.StateLabel` は消えた。`.csproj` の `UseWindowsForms` も落としてある
  （WinForms を 1 行も使わない＝発行の 1 exe がその分小さくなる。**配布樹の外**なので A-1 は動かない）。
  最小化は**タスクバー**へ。単一起動の錠と「2 個目の起動で 1 個目の窓を前に出す」合図はそのまま。
- 本体（読み分けちゃん2）の一括起動は従来どおり引数なしでこの exe を起こしてよい（裁定 103）＝
  窓が出たまま残り、閉じるのは利用者である。
  **v2.2.1 からは引数 `--from-host`** を付けてもらう＝利用者の手が要る時と失敗した時まで、窓を本体の後ろに置く
  （`Services/QuietLaunch.cs`・`docs/design/preparation-status.md` §6）。引数なしは今までどおり。

### 13-2 ドライバに合わない変種は選べない

- **`Services/Gpu/VariantRecommendation`**（新設・純関数）＝`Recommend`（ドライバの帯から勧める変種）・
  `IsBelowMinimum`（下限に届かない GPU 変種か）・`BlockReason`（断る 1 行）。下限の定義は
  `DriverRequirement`（cu130 ≥ 580.00・cu126 ≥ 528.33）1 箇所のまま＝門（`VariantGate`）と同じ数字。
- 初回取得ウィザードは窓が開いたところで **`RefreshDriverAsync`** を 1 度撃ち（`nvidia-smi` 経路）、
  **まだ利用者が選んでいなければ**勧める変種へ選び直す。下限に届かない変種を選んでいる間は
  「この構成で取得を始める」が**押せない**（`CanGoNext`）＝理由 1 行が変種の段に出る。
- 設定頁の「適用」も同じ規則で断る（`SettingsViewModel.VariantBlockReason`）。
  **`cpu` はいつでも選べる**・**ドライバの版が読めない機体では止めない**（読めなかったと名乗るだけ）。
- **もう保存されている変種がドライバに合わないときは、断って終わらせず取得へ連れて行く**（裁定 126 ⑽）。
  前の版（v1.0.2）で `cu130` のまま取得を通した機体には `settings.json` の `variant` と
  その実行系が残るので、選ばせない規則だけでは直らない＝起動のたびに断られ続ける。
  そこで `MainViewModel.StartServerAsync` は、GPU の列挙で読めたドライバの版が
  保存された変種の下限に届かないとき（`VariantRecommendation.IsBelowMinimum`）、
  **起こす前に**次の 4 つを出す。
  1. サーバを起こさない。
  2. 理由 1 行を状態帯とログ檔へ（`VariantRecommendation.StartRefusalReason`＝
     「このドライバ（537.58）では CUDA 13.0 は動きません（下限 580.00）。CUDA 12.6 に切り替えて取得します。」）。
  3. 状態帯に `取得が未了です。` と「取得へ進む」（§12-2 と同じ仕掛け＝`StatusViewModel.ApplyAcquisition`）。
  4. **初回取得ウィザードをこの走行で 1 度だけ自動で開く**（`MainViewModel.WizardRequested` →
     `MainWindow` が開く＝ViewModel は WPF に触れない）。開いたウィザードには理由が Trail に入り、
     勧める変種が初期値に入る（`FirstRunViewModel.Preselect`）。**選び直す口は開いたまま**＝
     利用者が自分で選べばそちらが正本になる（裁定 4）。取得が終われば普通の路
     （実行系を取り寄せ、モデルは在るので飛ばし、「起動の確認」）へ続く。
  - **この扱いは下限未満の 1 つだけ**＝GPU が見つからない・検分が読めないといった門の断りは
    今まで通り理由 1 行で終わり、ウィザードは開かない。**ドライバの版が読めない機体も今まで通り**。
  - **取得を始めずにウィザードを閉じても「取得へ進む」は消えない**＝閉じた後の見直しが見るのは
    檔（`AcquisitionCheck`）だけで、そこにはドライバが写らない（この機体では実行系もモデルも
    「揃っている」）。断ったドライバの版を覚えておき、変種が下限未満のままの間は状態帯の 1 手を
    出し続ける。変種を替えて取得を通せば自分で消える。
  - **ウィザードは渡されたドライバの版を捨てない**＝ウィザード自身の検分は `nvidia-smi` の 1 本
    だけなので、落ちた回・期限切れの回に版を失うと勧める変種が断られた方へ戻ってしまう。
    自分が読めなかった回だけ主窓の版を使う（読めた回はそちらが新しい）。

### 13-3 ログ檔・`voices.json`・GPU の焼き付け

- **ログ檔**＝状態帯に出た 1 行**と初回取得ウィザードの 1 行**は `<データ樹>\logs\launcher-<yyyyMMdd>.log`（UTF-8・日ごとに 1 檔・
  `HH:mm:ss 本文`）にも落ちる（`Services/Logging/LauncherLogFile`＝1 行ごとに開いて足して閉じる・
  **IO の失敗は投げない**）。継ぎ目は `StatusViewModel.LogSink` と `FirstRunViewModel.LogSink` の 2 つで、
  差さっていなければ檔には残らない（ウィザード側は清潔導入で詰まる回＝状態帯を 1 度も通らない回のために在る）。
- **`voices.json` は起動のたびに書く**（`LauncherComposition.PrepareVoices`）＝サーバを止めている間に
  台帳を直した回も別名表に届く。書き手は既に在る檔を読み直して `ref_latent` を残す（契約 ⑷ 4-3）。
- **GPU の焼き付け**＝GPU 変種の起動が通った回に、設定に `gpuUuid` が無ければ解決した個体を
  `SettingsDefaults.ApplyGpu` で焼いて保存する（既に選んである設定は上書きしない）。

### 13-4 検分（この機体・2026-09-10）

```powershell
dotnet test launcher -c Release --nologo    # 743 合格・1 skip（総数 744。裁定 126＝新設 45 本＋是正 14 本＋⑽ の 12 本）
```

**窓は立てていない**（UIA 実射なし）。`installer-build.ps1` も走らせていない＝
VRAM が実際に返ることは**プロセスを殺す意味**でしか確かめていない（実機の実射は未了）。

---

## 14. 文言を 1 箇所に集めた（2026-09-11・v2.0 段 C＋段 A の A-4／A-5）

**裁可された正本**＝`docs/design/charter.md`（憲章）・`docs/design/v2-copy.md`（文字）・
`docs/design/v2-spec.md`（画面）・`docs/design/v2-plan.md`（入れる順）。この節はその当て込みの記帳である。

### 14-1 `ViewModels/UiStrings.cs`＝利用者に見える文字列の唯一の出所

- **`UiStrings` は文・`UiText` は数**。`UiText`（`GiB`・`ms`・桁区切り・`Bytes`）は**1 字も触っていない**＝
  同じ値が記録と画面で違って見えない、という決め事はそのまま。
- `Views/*.xaml` の `Text=`／`Content=`／`Header=`／`ToolTip=`／`AutomationProperties.Name=`／
  `…HelpText=` は**すべて `{x:Static vm:UiStrings.…}`**。**画面に日本語を直に書かない。**
- **寄せない物**＝ログへ落とす文・例外の文・JSON の鍵・契約の欄名（`v2-plan.md` §3 の表）。
  工学側の語彙は資産なので触らない。

### 14-2 `WordLintTests.cs`＝語の検分が試験として毎度回る

舐めるのは **3 つ**（是正・段 C の検分で ⑶ を足した）＝⑴ `UiStrings` の public な文字列（リフレクション）
⑵ 試験の出力へ写した `Views/*.xaml` の可視属性**と要素の本文**（XML の註は除く）
⑶ 同じく写した `ViewModels/*.cs` の文字列リテラル（`//`・`///` の行は読まない）。
⑶ が無かった 1 巡目は「ViewModel が組み立てて束縛に載せる 1 行」が 1 つも見えず、
`VariantGate`／`VoicesViewModel`／`FirstRunViewModel`／`SettingsViewModel` の隠す語 6 本が
「0 件」の報告の裏を素通りしていた。**免除は `LogOnly` の名指し 1 枚だけ**（見分けの標識・
記録へ落とす 1 行・`UiText` の数の書式）＝新しい直書きは必ずここで落ちる。
この 2 つに憲章 §6-1 の隠す語（変種・実行系・台帳・潜在・焼き・暖機・サーバ・ポート・接続先・裁定・
配布版／配布物・逐語・試し撃ち・`sha256`・`GiB`・`RTF`・`18088` ほか）が 1 つでも現れたら落ちる。
**技術語は弾かない**（CUDA・ROCm・GPU・NVIDIA・AMD・Radeon・bf16・FP32・Windows・wav・Python）。
`Services/` と `Contracts/` は**舐めない**＝舐めると内部の識別子（`Ledger.cs` の `"sha256"` の鍵名ほか）を巻き込む。

### 14-3 状態の語は 6 → 3（内部の `ServerState` は据え置き）

`StatusViewModel.StateLabel` が `BandText` の語を返すようになった＝
**準備しています…／使えます／止まっています／止まりました**（丸は灰・緑・赤の 3 色）。
`enum ServerState` の 6 値・状態機械・契約は 1 つも動いていない＝**畳んだのは表示だけ**である。
台本（`probe/d-launch-probe.ps1`）の `$T` も同じ回に直した＝`Ready`／`Warming` は同語に畳み、
`Stopped` は「止まっています」、`Failed` は「止まりました」。
**`state starts at stopped` の 1 本は期待値ごと書き直した**＝起動釦が無くなった機体は開いた瞬間に
準備が走るので「止まっています」を通らない（いまは「赤で開かないこと」を見る）。
`$T.Rebuild`／`$T.ClearCache` は**鍵ごと廃した**（段 A-0 が id 引きへ移した）。

### 14-4 畳み 4 枚と、消した 7 件

| 画面 | 畳み | ふだん出す物 | 畳みの中 |
|---|---|---|---|
| 詳しい状態 | `StatusAdvancedExpander` | 大きな 1 行・止まった理由・準備が要る／一式を入れ直す・食い違いの告知 | **11 行**（上限 12＝憲章 原則 7） |
| 発話テスト | `TryAdvancedExpander` | 声・話し方の指示・速さ・品質の 2 択 | 歩数・3 つの効き・乱数の種・所要 ms と RTF |
| 声 | `VoicesAdvancedExpander` | 一覧（列 4）・一覧の下の薄字・追加の 3 欄・試聴／停止／削除／更新 | 1 人あたりの量・下ごしらえ・最初から入っている声を入れ直す |
| 設定 | `SettingsAdvancedExpander` | 4 つ（自動で読み上げ・よく使う声を先に準備・声のファイルの場所・ログを開く）＋**畳みの外の下端**に〔適用〕〔取り消し〕 | **8 行**（上限 12・段 F で 6 行目が入った） |

**設定の 詳細 が 8 行であること**（段 C で 7 行・段 F で 6 行目が入った）＝グラフィックス／
動かし方／音質と速さ／声の下ごしらえ／読み上げの動作／**更新のとき、新しくなった分だけ取り直す**／
ファイルの場所／一時ファイル。`v2-copy.md` §4 の 10 行との差は 2 つ＝
⒜ 9 行目「記録」は ふだんの設定 の `SettingsOpenLogButton` 1 つに寄せた ⒝ 10 行目「変えた設定は…」＋
〔適用〕〔取り消し〕は**畳みの外**に置いた（ふだんの 4 つを保存するのに「詳細」を開かせないため）。

**入らなかったので消した 7 件**（移さずに消す＝原則 7 の検分文）＝
`SettingsShowMemoryCheck`・`SettingsWarmupStagesBox`・`SettingsWarmupVoicesBox`・
`SettingsEmptyCacheBox`／`SettingsEmptyCacheNoteText`・`SettingsReadyTimeoutBox`／`SettingsReadyTimeoutNoteText`。
**`settings.json` の鍵は 1 つも減らしていない**＝手で書けば従来どおり効く（`WarmupStagesText` の
検分もそのまま生きている）。台本はこの 7 つを 1 度も押さず 1 度も読んでいないので、台本の書き替えは要らなかった。
錠は `AutomationIdsTests`（生存 132・重複 0・段 A／B／C の新設・**退役 7 が本当に消えている**・
**畳みの中の id を台本が開けるか**）。最後の 1 本は是正・段 C の検分で足した＝
畳んだ `Expander` の中は **UI Automation から見えない**ので、id が在るだけでは台本は触れない。
台本の `-Id '…'` を全部拾い、その id が `IsExpanded="False"` の畳みの中に居るなら、
台本が同じ畳みを `Open-YwkFold` で開いているかを見る。

### 14-5 検分（この機体・2026-09-11・窓は 1 度も立てていない）

```powershell
dotnet build launcher -c Release --no-incremental   # 0 警告 0 エラー
dotnet test  launcher -c Release --nologo           # 818 合格・1 skip（工事前 809＋1）
powershell -File build\run-tests.ps1                 # 契約テスト 372 passed・upstream/ clean
powershell -File probe\d-launch-probe.ps1 -DryRun    # 構文 0 エラー・「nothing was touched.」で終わる
```

**`installer-build.ps1` は走らせていない**（この席の持ち場ではない）。**アプリは 1 度も起こしていない**（実射は段 H）。

### 14-6 是正（同日・検分 22 件の当て込み）

**画面に出る文と記録に落とす文を割った**＝門（`VariantGate`）の告知は
`GateDecision.Notices`（画面・利用者の言葉）と `GateDecision.Trail`（記録・検分の観測）に分かれ、
`ServerStartResult.NoticeTrail` で窓まで届く。`StatusReasonText` の束縛先は内部の `Reason` から
**帯の言い直し** `BandReasonText` に替えた（`v2-spec.md` §2-2＝§2-1a の 3 部品を帯と共用する）＝
「実行系を起こす段が …」「…（裁定 83）」が画面に載る道を塞いだ。
`StatusViewModel.ComposeStartOutcome` も内部の理由を告知へ混ぜなくなった。

**「いま動いている場所」は製品名だけ**＝`cuda:0` と `gfx1151` の綴りを落とした
（`v2-copy.md` §1-2 の 40 行目・憲章 附録 5）。名が読めない回は `GPU`／`CPU（GPU を使いません）`。

**〔適用〕が退役した欄で止まらなくなった**＝準備運転の段・使う声が読めない `settings.json` でも
元の値を持ち越して先へ進み、理由は記録へ落ちる（`SettingsViewModel.Log`）。
`WarmupStagesText` の文言も鍵の名（`warmupStages`／`warmupVoices`）で綴り直した＝記録専用だから。

**〔報告用のログを保存〕が〔ログを開く〕と別の仕事になった**＝`AppPaths.LogDir` の記録を
新しい順に 5 日ぶん 1 檔（`report-<日時>.log`）へまとめ、「記録をまとめました。〈路〉」を
`AboutSavedLogText` に出し、脇の `AboutOpenReportFolderButton` でその檔を開く（`v2-copy.md` §8）。

**帯の 1 手の札を 1 つに寄せた**＝`BandText` の ⑶ が `UiStrings.StatusRebuildButton`
（「動かすための一式を**入れ直す**」）を引く。`v2-spec.md` §2-2 の「新しくする」は copy に揃える。

**声の名付けの 5 行と、下ごしらえを外せなかった 2 行を `UiStrings` へ**＝
`VoiceNameValidator` は `VoicesMessageText` に直に出るのに `v2-copy.md` §1-8 に行が無く、
行ごとの当て込みで拾えていなかった（話者・参照・檔が残っていた）。

**台本の穴を 2 つ塞いだ**（`probe/d-launch-probe.ps1`）＝
⑴ 節 2（設定と GPU）が `SettingsAdvancedExpander` を開かずに `SettingsRefreshGpuButton` を押していた＝
`Invoke-ButtonById` が投げ、本体に `catch` が無いので**そこで走行ごと終わる**形だった。
⑵ 詳しい状態の 13 個が `StatusAdvancedExpander` の中へ移ったのに、台本は 1 度も開いていなかった＝
新しい助手 `Open-YwkStatusDetails`（タブ＋畳み）を足し、`TabStatus` を選ぶ 15 箇所を全部これに替えた。
併せて門の段の期待値も直した＝画面はもう台帳の綴り（`cu130`）を出さないので、
`Get-YwkVariantName` で「CUDA 13.0」に読み替え、「見られません」→「**見つけられません**」に。

## 15. 名札・文書・インストーラ（2026-09-11・v2.0 段 F）

**裁可された正本**＝`docs/design/charter.md` 附録 4（版の名札）・`docs/design/v2-copy.md` §1-8／§4／§8・
`docs/design/v2-spec.md` §9-1／§11-3・`docs/design/v2-plan.md` 段 F。この節はその当て込みの記帳である。

### 15-1 版の名札は 1 箇所だけが綴る

`ViewModels/ReleaseFlavor.cs` の `FlavorLabel` が **`RTX（CUDA）`／`Radeon（ROCm）`**、
`Decorate` が `幹 － 名札`（全角ダッシュ・前後に半角空白 1 つ＝新設の `Separator`）。
`AppTitle`（主窓と〔このアプリについて〕の見出し）・`WizardTitle`（**`はじめの準備 － …`**）・
`AboutViewModel.VersionText(flavor)`（**`v2.0.3 － RTX（CUDA）`**）はここを読むので自動で揃う。
**主窓の隅は番号だけ**（`v2-copy.md` §1-1 の 33 行目）＝`MainWindow.xaml.cs` は `AppVersion.Display` を直に読む。

- 併記が正である（所有者の指示 2026-09-10）＝「CUDA 版」だけ・「ROCm 版」だけ・「NVIDIA 版」だけは使わない。
  利用者は箱に書いてある語（RTX／Radeon）で選ぶのであって、CUDA／ROCm はどの箱にも書いていない。
- **`RuntimeVariants.ShortDisplayName` と `VariantGate.Label` の「CUDA」は動かし方の短い名**であって
  版の名札ではない。同じ文に「動かし方」と「版」の名を混ぜないので、ここには名札を入れない。
- インストーラ側の逐語は `installer/irodori-tts-ywk.iss` の `MyAppName`＝**同じ 2 語**。
  釘は `ViewModelsTests`（名札 2 語・旧い綴りが 1 つも残っていない・窓題・はじめの準備の窓題・バージョン行）と
  `probe/e-install-probe.ps1` の `Get-ExpectedAppName`（HKCU の `DisplayName` の頭と `.lnk` の名）。
- **旧名の近道は 2 世代とも消す**（是正・2026-09-11）＝`.iss` に `OldAppName`（v1.1.0 世代）と
  `OlderAppName`（v1.0 世代）を置き、`[InstallDelete]` に 2 行書いた。
  「枠は 1 つ」という前の記帳は**誤り**だった＝`[InstallDelete]` は行をいくつ書いてもよい。
  v1.0.x は v1.1.0 と同じ `AppId` で公開済みなので、v1.0.x → v2.0.0 と直に上げた機体が実在する。
  釘は `probe/e-install-probe.ps1` の段 6＝2 つの名の `.lnk` を植えてから上書き導入し、
  **どちらも消えている**ことを見る（`Get-OldAppName`／新設 `Get-OlderAppName` に呼び手が付いた）。

### 15-2 設定 › 詳細 の 6 行目と、更新の道

`SettingsDifferentialUpdateCheck`（**更新のとき、新しくなった分だけ取り直す**・既定 ON・
`settings.json` の鍵は `differentialUpdate`）が入って 詳細 は **8 行**になった。
段 E は道具（`RuntimeDiff`・`ModelDiff`・`PresetSync`）を入れたが**呼ぶ者が居なかった**＝
段 F が `MainViewModel.TryDifferentialAsync` で更新の道に結んだ。選ぶ条件は 4 つとも揃った回だけ＝
⑴ 設定が ON ⑵ いま動く一式が在る ⑶ 展開に使った台帳の写し（`.ledger.json`）が在る
⑷ 計画が丸ごとへ落ちていない。1 つでも欠ければ**いままでどおり丸ごと入れ直す**。
締め（`RuntimeDiff.VerifyAfterApply`）が通らなければ**その場で丸ごとへ落とす**＝
新旧が混ざった樹を黙って残さない。`.ledger.json` は締めが通ってから置く。

**是正（同日・検分 20 件）＝配線しただけでは 1 度も通らなかった。** 差分の回は
`WheelInstaller` の門を 3 つ外さなければ**必ず**失敗する（3 つとも実射で確かめた）。
`RuntimeDiff.NewInstaller(differential: true)` がまとめて外す。

| 外す門 | なぜ | 外さないと |
|---|---|---|
| `VerifyDistInfoCount` | 差分の回に渡る台帳は「変わった item だけ」の切れ端なのに、樹には全 N 件が居る | `展開の件数が台帳と合わない（*.dist-info 4 件・台帳は 1 件）。`＝6 割の歯止めがある限り**絶対に**一致しない |
| `SkipPythonEmbed` | 差分の取得計画は `python-embed` を 1 件も積まない。相手の樹には `python.exe` が既に在る | `python の原檔が cache に無い`＝裁定 90 で空の取得キャッシュに当たり、wheel を 1 本も触らずに落ちる |
| `ReplaceSupersededDistInfo`（新設） | 被せるだけでは `torch-1.dist-info` と `torch-2.dist-info` が並ぶ | **版が上がった回**（一番ありふれた回）が締めで必ず落ちる |

締めは消えていない＝`VerifyAfterApply` が**配布樹の台帳（全件）**で数え直す。
古い畳みを落とすのは `*.dist-info` だけで、古い版だけが持っていた `.py` は残りうる
（`RECORD` を辿って本体まで抜く手は採らない＝他の item と共有する路を巻き添えにしうる）＝**判っている欠落**。

**同じ回に塞いだ 3 つ**＝⑴ **落とす物も入れ替える物も無い回**（`diff.UpToDate`＝持ち物の一覧の檔だけが
別物になった）は 0 件の当て込みをせず、焼き印と写しを置いて終わる ⑵ **当て込みを始めたあとで落ちた回**は
写し（`.ledger.json`）を**落とす**＝混ざる前の姿を名乗ったまま残ると、次の回の差分がその嘘を信じて
混ざりを温存する ⑶ 状態帯の「押すと ◯ GiB を取り直します」は、差分で済む回は**差分の代金**で綴る
（丸ごとの計画で値を付けると、300 MB の更新に「4.2 GiB」と書くことになる）。

**裁定 91 の受け入れは写しを置かない**（`MainViewModel.CheckRuntimeStamp`）＝あそこが見ているのは
`*.dist-info` の件数だけで、その樹を**何で組んだかは判っていない**。焼き印だけなら「催促を止める」で済むが、
写しを置くのは「中身は全部この内容である」と名乗る行為で、それは嘘になりうる。
**版の欄だけは、台帳も一緒に動いた回でも先に焼き直す**＝同梱の声の突き合わせ（`LauncherComposition` の
`PresetSync`・12 檔 35 MB 級）が「版が変わった回だけ」の門を毎起動くぐり抜けるのを止めるため。
内容の側（sha256）は古いままなので、状態帯の 1 行と 1 手は消えない。

### 15-3 文言の残り 6 本を `UiStrings` へ（段 C の申し送り ⑵⑶）

`Services/Ledger/RuntimeStamp.cs` の 3 本（台帳が変わった／途中までしか入っていない／版だけ動いた回の記録）と
`Services/Ledger/CacheCleaner.cs` の 3 本（一時ファイルを消さない理由）は、段 C の当時
**段 E の席が触っている檔**に在ったので据え置かれていた。段 F で `UiStrings` へ寄せた＝
画面に出る文はもう `Services/` の中で綴られていない。台帳の檔名（`runtime-cu130.json`）と
版の綴りは**記録の側にだけ**残る。

### 15-4 〔使い方を見る〕は 1 檔を開く

`AboutGuideButton` は `{app}\docs` の**置き場**ではなく `{app}\docs\guide.md` の**その 1 檔**を選んで開く
（`explorer.exe /select,`＝`.md` の開き手が入っていない機体でも失敗しない）。
`v2-spec.md` §2-6 と `.iss` の註が「開くのは `guide.md`」と書いているのに、置き場を開いていた（是正・同日）。
置き場には作る側の帳面（`README.md`）も並ぶので、押した人がどれを読むのか判らなかった。
檔が無い機体（古い配布）は、これまでどおり置き場 → 記録の順に落ちる。

**配布物の `docs\` は 2 檔になった**＝`README.md` と `guide.md`。`install.md` に続いて
`radeon.md`（548 行の調べの帳面）も外し、利用者に要る 2 文は `guide.md` §1 に畳んだ。
両版で同じ構えである（Radeon 版だけ 3 檔、ではなくなった）。

### 15-5 検分（この機体・2026-09-11・窓は 1 度も立てていない）

```powershell
dotnet build launcher -c Release --no-incremental   # 0 警告 0 エラー
dotnet test  launcher -c Release --nologo           # 903 合格・1 skip（工事前 886＋1・是正で +6）
powershell -File build\run-tests.ps1                 # 契約テスト 372 passed
powershell -File build\installer-build.ps1 -All      # 20 門 0 失敗 WARN 0
```

**門 A-1 の記録値を据え直した**＝`34,087,580` → **`34,088,381`**（+801 B）。出所は段 F ではなく
**段 D**＝`/ywk/status` に `requests.in_flight` を足した回に `server/ywk_server.py` が伸びており、
その回に測り直していなかった。`docs\` は `build\out\app` を通らないので、
`install.md` → `guide.md` の入れ替えはこの値を動かさない（動くのは B-2＝帯の中）。
**`server\*.py` はこの樹では LF** である（`server\upstream\` は CRLF）＝CRLF へ書き戻す道具を
通すと 1 行 1 バイト増えて、配布物と関係のない理由で A-1 が WARN を出す（実際に 1 度出した）。
**`.ps1` と `.iss` は逆に CRLF が正**（`.gitattributes` の `*.ps1 text eol=crlf`／`*.iss text eol=crlf`）＝
これらを LF で書き戻すと `git diff` が檔ぜんぶを差分に出す。`.cs` と `.md` はこの樹では LF である。

**是正の回の門**（同日・検分 20 件の当て込み後）＝
`dotnet test` **903 合格・1 skip**（追加 6・削除 0＝差分が通った回・何も動いていない回・
途中で切れている樹には当てない回・写しを置かない回・版だけ焼き直す回・畳みの名の突合）／契約テスト **372 passed**／
`installer-build -All` **20 門 0 失敗 WARN 0**（`docs\radeon.md` を外したので radeon 側の
`Compressing:` 行は 111 → **110**・B-2 は 75,505,876 B＝72.01 MiB で帯の中）。

**アプリは 1 度も起こしていない**（実射は段 H）。

## 16. GPU メモリのメーター・ログのタブ・語句の差し替え（2026-09-13・司令官の指示）

司令官の指示（2026-09-13）＝⑴ RTX（CUDA）・Radeon（ROCm）の両版で **GPU メモリの使用状況をメーターで**
（帯の「発話待機中」の下・1 行占有・左右に伸びる・全体／使用中／このアプリの占有が読める）
⑵ 檔に加えて **ログのタブ**（発話テスト・話者と参照ファイル・設定の並び）でその場で流れを追える
⑶ 語句＝「しゃべらせる」→**読み上げ**・「はやい／きれい」→**低品質（高速）／高品質**・
「話し方の指示」→**キャプション（演技指示）**・タブ「声」→**話者と参照ファイル**・「使えます」→**発話待機中**。
ワークフローは使わず、Fable が直に直した（司令官の指定）。

### 16-1 メーター（`ViewModels/GpuMeter.cs`・純関数）

- 元の数は **OS の計数**（裁定 110＝`OsGpuMemoryRow`＝PDH の `GPU Process Memory`／`GPU Adapter Memory` と
  DXGI の `DedicatedVideoMemory`）＝torch の口に依らないので **両版で同じ道**。共有メモリは入らない。
- 棒は左から **このアプリ（濃い青）／ほかのプログラム（淡い青）／空き（灰）** の 3 区画＝3 列の星幅が割合そのもの
  （`Views/StarLengthConverter.cs`）。脇の 1 行＝`このアプリ x／使用中 y（p%）／全体 z`。
- 止まっている・計数が読めない回は棒が空で文は「—」（推測の数を出さない）。総量だけ読めない回は数だけ出す。
- GPU が 2 枚以上なら **このアプリがいちばん載っている 1 枚** を選び、名前を頭に立てる。
- 見張りの標本（2 秒ごと）と同じ回の計数を使うので、新しい問い合わせは 1 本も足していない。

### 16-2 ログのタブ（`Views/LogView.xaml`・束縛先は `StatusViewModel`）

- 檔（`logs\launcher-<日>.log`）に落とすのと同じ **時刻つきの 1 行** を `FullLogCapacity`（2000 行）の環に持つ
  （`FullLogLines`／`FullLogText`）。帯の末尾 20 行（`LogTail`）とは別の箱。
- **2 秒ごとの見張りの行だけは省く**（檔には残る）＝入れると 2000 行が 1 時間ちょっとで埋まる。
- 窓は `LineLogged` を聞いて末尾に足すだけ（2000 行の塊を毎行組み直さない）。上限を超えたら VM の環で置き直す。
- 〔画面を空にする〕は画面の写しだけを空にする（檔は消さない）。〔ログを開く〕は主窓の 1 本に繋ぐ。

### 16-3 UIA の名前（§7-3 への追加）

| 画面 | 足した id |
|---|---|
| 帯 | `MainGpuMeter`・`MainGpuMeterBar`・`MainGpuMeterText` |
| 主窓 | `TabLog` |
| ログ | `LogView`・`LogTabBox`・`LogClearButton`・`LogOpenLogButton` |

既存の id は 1 つも改名・削除していない。無人検分の錨（`probe/d-launch-probe.ps1` の `$T.Ready`／`$T.Warming`）は
「使えます」→「発話待機中」に差し替えた。

### 16-4 検分（この機体＝Radeon（ROCm）機・2026-09-13）

```powershell
dotnet test launcher -c Debug --nologo    # 1029 合格・1 skip・1 失敗（総数 1031・新設 12 本）
```

残る 1 失敗＝`LegacyDataMigrationTests.実際に移すと声と設定が版の樹へ移る`（Rename を期待して Copy）は
**この機体に Radeon 版が入っている**ことによる（`OtherFlavorInstalled` が登録簿を読む＝環境依存・今回の差分と無関係）。
`docs\guide.md` の語句も揃えた。`site\index.html` と `README.md`（着地頁）は **公開中の v2.0.3 の画面のまま**＝
次の版を公開する回に揃える。**窓は立てていない**（走っている個体を止めない＝実射は次の回）。
## 17. アプリ内更新（2026-09-24・裁定 160）

〔このアプリについて〕の版の行の下に **〔新しい版を確認〕** が入った（二段確認＝一押し目は照合だけ・
二押し目でインストーラの取得と検分と起動、そのあと既存の終了の入口 1 本を通ってアプリが畳む）。
**設計と manifest の型と公開の順序は `docs/design/app-update.md` が正本**である（写しをここに作らない）。
置き場＝`Services/Update/`（`AppUpdateService`・`AppDistributionContract`）・画面＝`ViewModels/AboutViewModel.cs`
＋`Views/AboutView.xaml`・配線は `Views/MainWindow.xaml.cs` の 1 箇所・文言は `ViewModels/UiStrings.cs`。

## 18. 発話テストの 2 欄を覚える（2026-12-29・司令官の指示・v2.2.1）

`settings.json` に 2 欄足した（契約 ⑻＝**schema は 1 のまま**）。

```json
{ "lastTestVoiceCaption": "若い女性", "lastTestInstructions": "ハキハキしゃべる" }
```

- **無い・`null`**＝まだ保存していない＝画面は初期の文（上の 2 つ・`UiStrings.TryVoiceCaptionDefault`／
  `TryInstructionsDefault`）を出す。**`""`**＝空にして保存した＝次の起動も空のまま。
- 書くのは ⑴〔しゃべらせる〕を押した ⑵ 発話テストのタブから離れた ⑶ 窓を閉じた、の 3 つで、
  **文が変わった回だけ**（`TryViewModel.SaveCaptionsAsync`）。檔は別の糸で書く（`ISettingsStore.SaveAsync`）。
  書けなくても読み上げと終了は止めない（理由は記録の檔へ）。終了は書き終わりを最長 2 秒待つ。
- 2048 字を超えた文は切って残す。文字列でない値は「保存していない」と読む（ほかの欄は生きる）。
- 設定の〔適用〕はこの 2 欄に触らない（`SettingsViewModel.CopyInto`）。
- このアプリの発話テストだけの覚えである＝読み上げ側にも読み分けちゃん2 にも渡らない。
- **前の版に戻すと**、前の版は 2 欄を読み飛ばして普通に動くが、**次に設定を保存した時に 2 欄は檔から消える**
  （知らない欄を持ち越さない）。また上げると初期の文に戻る。

namespace IrodoriTtsYwk.Launcher.ViewModels;

/// <summary>
/// <b>利用者の目に入る文字列の唯一の出所</b>（v2.0 段 C・<c>v2-plan.md</c> C-1・<c>v2-copy.md</c> §1）。
/// <para>
/// <see cref="UiText"/> とは<b>別の檔</b>である＝<b><see cref="UiStrings"/> は文・<see cref="UiText"/> は数</b>。
/// 数の書式（<c>GiB</c>・<c>ms</c>・桁区切り）はログと画面で食い違わせない決め事なので
/// <see cref="UiText"/> のまま 1 字も動かさない。ここに集めるのは<b>人間が読む文</b>だけである。
/// </para>
/// <para>
/// <b>ここに無い文字列を画面へ直に書かない。</b><c>Views/*.xaml</c> の
/// <c>Text=</c>／<c>Content=</c>／<c>Header=</c>／<c>ToolTip=</c> は
/// <c>{x:Static vm:UiStrings.…}</c> でここを引く。<c>WordLintTests</c> が
/// ⑴ この class の public な文字列 ⑵ XAML の可視属性 の 2 つだけを舐め、
/// 憲章 §6-1 の隠す語が 1 つでも現れたら落ちる。
/// </para>
/// <para>
/// <b>寄せない物</b>＝ログへ落とす文・例外の文・JSON の鍵・契約の欄名（`v2-plan.md` §3 の表）。
/// それらは工学側の語彙であり、<b>綴りが資産</b>なので触らない。
/// </para>
/// </summary>
public static class UiStrings
{
    // ===================== 主窓（MainWindow.xaml）=====================

    /// <summary>タブ「発話テスト」（<c>decisions.md</c> 116 が名指しで決めた札＝<b>据え置き</b>）。</summary>
    public const string TabTry = "発話テスト";

    /// <summary>タブ「話者と参照ファイル」（旧「声」←旧「話者」・司令官の指示 2026-09-13）。</summary>
    public const string TabVoices = "話者と参照ファイル";

    /// <summary>タブ「設定」。</summary>
    public const string TabSettings = "設定";

    /// <summary>歯車の中のタブ「詳しい状態」（旧「状態」）。</summary>
    public const string TabStatus = "詳しい状態";

    /// <summary>歯車の中のタブ「このアプリについて」。</summary>
    public const string TabAbout = "このアプリについて";

    /// <summary>歯車の釦を読み上げるときの名（UIA から読める札）。</summary>
    public const string GearName = "詳しい状態とこのアプリについて";

    /// <summary>歯車の層を閉じる。</summary>
    public const string CloseButton = "閉じる";

    /// <summary>記録を在り処ごと開く（帯・設定 › 詳細・詳しい状態の 3 面で同じ札）。</summary>
    public const string OpenLogButton = "ログを開く";

    /// <summary>タブ「ログ」（新設・司令官の指示 2026-09-13＝檔に加えて画面でも流れを追える）。</summary>
    public const string TabLog = "ログ";

    /// <summary>
    /// ログのタブの頭の 1 行＝檔と同じ行がそのまま流れる（2 秒ごとの見張りの行だけは省く）。
    /// </summary>
    public const string LogTabNote =
        "ここには、記録のファイルと同じ行がそのまま流れます（2 秒ごとの見張りの行は省きます）。";

    /// <summary>ログのタブ＝画面の写しを空にする（檔は消さない）。</summary>
    public const string LogClearButton = "画面を空にする";

    // ===================== GPU メモリのメーター（帯の下・MainWindow.xaml）=====================

    /// <summary>
    /// GPU メモリの奪い合いで読み上げが遅い間だけ、帯の説明の欄に出す 1 行（契約 ⑹ の <c>gpu_pressure</c>）。
    /// </summary>
    public const string GpuPressureSlow = "グラフィックスのメモリが足りず、読み上げが遅くなっています。";

    /// <summary>メーターの札（詳しい状態の欄と同じ語）。</summary>
    public const string GpuMeterLabel = "GPU メモリ";

    /// <summary>棒の左の区画＝このアプリ（TTS のプロセス）の占有。</summary>
    public const string GpuMeterApp = "このアプリ";

    /// <summary>棒の左 2 区画の合計＝その GPU の使用中（ほかのプログラム込み）。</summary>
    public const string GpuMeterUsed = "使用中";

    /// <summary>棒の全長＝その GPU の専用メモリの総量。</summary>
    public const string GpuMeterTotal = "全体";

    /// <summary>
    /// CPU で動かす回のメーターの札（司令官の指示 2026-12-29）。区画の語（このアプリ／使用中／全体）は
    /// GPU メモリと同じ物を使う。
    /// </summary>
    public const string MainMemoryMeterLabel = "メインメモリ";

    /// <summary>報告の受け皿（<c>decisions.md</c> 131）＝画面に出るときは必ずこの 1 行。</summary>
    public const string ReportHint =
        "うまくいかないときは、ログファイルを添えて X の @yomiwakechan までお知らせください。";

    // ===================== 詳しい状態（StatusView.xaml）=====================

    /// <summary>大きな 1 行の札（旧「状態」）。</summary>
    public const string StatusStateLabel = "いまの様子";

    /// <summary>準備へ進む 1 手（旧「取得へ進む」）。</summary>
    public const string StatusAcquireButton = "はじめの準備をする";

    // ---- 使う GPU（両対応版・司令官の号令 2026-12-24＝「ユーザーがUI上で選択可能」） ----
    // 板は名前で言う（CUDA／ROCm は出さない）。選んだだけでは切り替えず、別に〔切り替える〕を押す。

    /// <summary>見出し（主窓の帯の中・メモリのメーターのすぐ上＝v2.2.1 で設定のタブから移した）。</summary>
    public const string GpuPickerLabel = "使う GPU（すぐに切り替え）";

    /// <summary>切り替えの途中の 1 行（{0}＝元の板・{1}＝行き先の板）。途中の板を「いま使っている」と言わない。</summary>
    public const string GpuPickerSwitchingFromToFormat = "切り替え中　{0} → {1}";

    /// <summary>切り替えられなかった回の 1 行（{0}＝元の板・{1}＝行き先の板）。</summary>
    public const string GpuPickerFailedFromToFormat =
        "{0} → {1} に切り替えられませんでした。いまは、どの GPU でも動いていません。";

    /// <summary>元の板の名前が判らない回に入れる語。</summary>
    public const string GpuPickerNoBoard = "（なし）";

    /// <summary>押す前の知らせ＝大きい取得が始まる。</summary>
    public const string GpuPickerAcquireNote = "必要なファイルをダウンロードします（約 1〜3 GB・数分かかります）。";

    /// <summary>試作の板を選んでいる間の 2 行。</summary>
    public const string GpuPickerExperimentalNote =
        "開発者の手元に実機がなく、動作を確認できていません。\n"
        + "動いた場合も、動かなかった場合も、結果をお知らせいただけると助かります。";

    /// <summary>試作の板の添え書き（選ぶ欄の 1 行）。</summary>
    public const string GpuPickerExperimentalSuffix = "（試作・動作未確認）";

    /// <summary>選んである板が居ない回に、選ぶ欄の下へ出す 1 行。</summary>
    public const string GpuPickerMissingNote =
        "選んであった GPU が見つかりません。使う GPU を選んで〔切り替える〕を押してください。";

    /// <summary>
    /// 確かめた世代（gfx1102）の、確かめていない板（RX 7600 XT など）の断り＝はじめの準備の 1 行の続きと、
    /// 「使う GPU」で選んでいる間の註（司令官の指示 2026-12-30）。
    /// </summary>
    public const string UnverifiedBoardNote =
        "この GPU では、まだ動作を確認できていません（同じ世代の Radeon RX 7600 では確認済みです）。"
        + "動いた場合も、動かなかった場合も、結果をお知らせいただけると助かります。";

    /// <summary>旧世代の試作の板の添え書き（RX 6000／RX 5700）。</summary>
    public const string GpuPickerLegacySuffix = "（試作・動作未確認・旧世代）";

    /// <summary>旧世代の試作の板を選んでいる間に足す 1 行。</summary>
    public const string GpuPickerLegacyNote =
        "旧い世代の Radeon です。動いても、読み上げには遅すぎるかもしれません。声が出るまでの秒数も知らせていただけると助かります。";

    /// <summary>結果を知らせるための中身をコピーする釦。</summary>
    public const string GpuReportButton = "結果の知らせ方";

    /// <summary>コピーした後の 1 行。</summary>
    public const string GpuReportCopied =
        "短いまとめ（GPU の名前・ドライバ・動かし方・結果・不具合の数・かかった秒数）をコピーしました。"
        + "X の @yomiwakechan 宛てに、貼り付けて送ってください（このアプリが自動で送ることはありません）。"
        + "くわしい記録が要るときは、〔このアプリについて〕の〔報告用のログを保存〕でできるファイルを DM で送ってください。";

    /// <summary>いま使っている板の 1 行（{0}＝板の名前）。</summary>
    public const string GpuPickerCurrentFormat = "いま使っている GPU：{0}";

    /// <summary>板がまだ判らない回。</summary>
    public const string GpuPickerUnknown = "いま使っている GPU：（まだ調べていません）";

    /// <summary>一覧は読めているが、どの板も使っていない回（止まっている・起こせなかった）。</summary>
    public const string GpuPickerNone = "いま使っている GPU：（なし）";

    /// <summary>CPU で動かしている回（どの板も使っていない）。</summary>
    public const string GpuPickerOnCpu = "いま使っている GPU：（なし・CPU で動かしています）";

    public const string GpuPickerSwitchButton = "切り替える";

    /// <summary>部品の取得が要る板を選んでいる回の釦。</summary>
    public const string GpuPickerAcquireButton = "準備して切り替える";

    public const string GpuPickerRefreshButton = "調べなおす";

    /// <summary>押す前の目安（残りの秒数や割合は約束しない）。</summary>
    public const string GpuPickerNote =
        "切り替えには 30 秒〜1 分かかります。その間、この声での読み上げは止まります。\n"
        + "ゲームとは別の GPU を選ぶと、ゲームに使えるメモリを残せます。";

    /// <summary>確かめていない世代の板の添え書き。</summary>
    public const string GpuPickerUnverifiedSuffix = "　— 動作は未確認";

    /// <summary>部品を取得すれば使える板の添え書き。</summary>
    public const string GpuPickerNeedsAcquisitionSuffix = "　— はじめに、動かすための一式の取得が要ります";

    /// <summary>終わりの行「CPU（高速）」の添え書き（司令官の裁定 2026-12-29）。</summary>
    public const string GpuPickerCpuSuffix = "　— GPU は使いません";

    /// <summary>その行を選んでいる間の 1 行（押す前に言う）。</summary>
    public const string GpuPickerCpuNote =
        "GPU を使わずに、CPU で読み上げます。切り替えの間、この声での読み上げは止まります。";

    /// <summary>もう CPU（高速）で動かしていた回。</summary>
    public const string GpuPickerCpuAlready = "もう、CPU（高速）で動かしています。";

    /// <summary>一覧を出した後で、アプリに入っているはずのファイルが無くなっていた回。</summary>
    public const string GpuPickerCpuUnavailable =
        "CPU（高速）は、いまは使えません。このアプリを入れ直してから、お試しください。";

    /// <summary>CPU（高速）から GPU へ切り替えられなかった回（戻り先は GPU ではない）。</summary>
    public const string GpuPickerSwitchFailedFromCpu =
        "切り替えられませんでした。理由は上の帯に出ています。「CPU（高速）」を選んで「切り替える」を押すと戻せます。";

    public const string GpuPickerDriverTooOldFormat =
        "グラフィックスドライバが古いため、この GPU には切り替えられません"
        + "（いまの版 {0}・{1} 以上が必要です）。ドライバを更新してからお試しください。";

    public const string GpuPickerUnusable = "この GPU は使えません。";

    public const string GpuPickerListFailed = "GPU を調べられませんでした。";

    /// <summary>切り替えを始めた回（{0}＝板の名前）。</summary>
    public const string GpuPickerSwitchingFormat = "「{0}」へ切り替えています。";

    /// <summary>切り替えが済んだ回。</summary>
    public const string GpuPickerSwitched = "切り替えました。";

    /// <summary>切り替えられなかった回（理由は上の帯に出る。前の GPU を選んで〔切り替える〕で戻せる）。</summary>
    public const string GpuPickerSwitchFailed =
        "切り替えられませんでした。理由は上の帯に出ています。前の GPU を選んで「切り替える」を押すと戻せます。";

    /// <summary>ほかの操作が進んでいて始められなかった回。</summary>
    public const string GpuPickerBusy = "別の操作が進んでいます。終わってから、もう一度押してください。";

    /// <summary>もうその板だった回。</summary>
    public const string GpuPickerAlready = "もう、その GPU を使っています。";

    /// <summary>休止中・停止中に選んだ回＝次に動かす時から使う。</summary>
    public const string GpuPickerSavedFormat = "次に動かす時から「{0}」を使います。";

    /// <summary>部品の取得へ進む回（{0}＝板の名前）。</summary>
    public const string GpuPickerAcquiringFormat = "「{0}」を動かすための一式を取得します。";

    /// <summary>はじめの準備で、試作の世代の Radeon を動かす回に続ける 2 文。</summary>
    public const string WizardExperimentalNote =
        "この世代の Radeon は試作です。開発者の手元に実機がなく、動作を確認できていません。"
        + "動いた場合も、動かなかった場合も、結果をお知らせいただけると助かります（画面の上の「使う GPU」に〔結果の知らせ方〕が在ります）。";

    /// <summary>はじめの準備で、初めに選んである板の理由（{0}＝板の名前）。</summary>
    public const string WizardDefaultGpuFormat =
        "最初に使う GPU に「{0}」を選びました（必要なメモリを備えた GPU の中から、容量の小さいもの）。"
        + "画面の上の「使う GPU」で、あとから変えられます。";

    /// <summary>
    /// はじめの準備の 2 枚目＝グラフィックスをまだ見終えていない間の 1 行。見る前から「確かめられませんでした」と
    /// 言わない・決まっていない量も言わない。
    /// </summary>
    public const string WizardCheckingRuntime = "このパソコンに合う動かし方を確かめています…";

    /// <summary>はじめの準備の 2 枚目＝最初に使う GPU の見出し（{0}＝板の名前）。</summary>
    public const string WizardFirstGpuFormat = "最初に使う GPU　{0}";

    /// <summary>
    /// 同・自動で決めた理由（GPU が 2 枚以上在る機体でだけ出す）。「ゲームと取り合いにくい」とは言わない＝
    /// ゲームが使う GPU を実際には判定していない。
    /// </summary>
    public const string WizardFirstGpuWhy =
        "ほかの作業に大容量の GPU を残せるよう、必要なメモリを備えた GPU の中から、容量の小さいものを選びました。";

    /// <summary>同・あとで替えられる事。</summary>
    public const string WizardFirstGpuLater = "準備が終わった後も、画面の上の［使う GPU］で変更できます。";

    // ---- 休止と再開（両対応版・司令官の裁定 2026-12-24＝言葉は「休止」「再開」） ----

    /// <summary>帯の右の 1 手＝休止（押すと、その場で 1 段ひらいて確かめる）。</summary>
    public const string SleepButton = "休止（VRAM を解放）";

    /// <summary>休止中の帯の 1 手＝再開（1 押し）。</summary>
    public const string WakeButton = "再開（VRAM を確保）";

    /// <summary>帯の右の 1 手＝休止（CPU で動いている回＝空くのは GPU ではなくパソコンのメモリ）。</summary>
    public const string SleepButtonCpu = "休止（メモリを解放）";

    /// <summary>休止中の帯の 1 手＝再開（CPU で動かす回）。</summary>
    public const string WakeButtonCpu = "再開（メモリを確保）";

    /// <summary>確かめの段の〔休止する〕。</summary>
    public const string SleepConfirmButton = "休止する";

    /// <summary>確かめの段の〔やめる〕。</summary>
    public const string SleepCancelButton = "やめる";

    /// <summary>確かめの 1 行目（空く量が判らない回）＝何が空いて、戻すのにどれだけ掛かるか。</summary>
    public const string SleepConfirmLine = "GPU のメモリを空けます。再開には 30 秒〜1 分かかります。";

    /// <summary>確かめの 1 行目（空く量が判る回＝{0} は「4.5 GB」の形）。</summary>
    public const string SleepConfirmLineWithAmountFormat =
        "GPU のメモリを約 {0} 空けます。再開には 30 秒〜1 分かかります。";

    /// <summary>確かめの 1 行目（CPU で動いている回）。秒の数は言わない＝機体ごとの差を測っていない。</summary>
    public const string SleepConfirmLineCpu =
        "読み上げに使っているパソコンのメモリを空けます。再開には少し時間がかかります。";

    /// <summary>
    /// 確かめの 2 行目＝読み上げがどうなるか（<b>全部読まれなくなる</b>とも<b>すぐ代読される</b>とも思わせない）。
    /// 読み分けちゃん2 を使っていない人にも当てはまるよう「使っているときは」を前に置く。
    /// </summary>
    public const string SleepConfirmEstimate =
        "読み分けちゃん2 で使っているときは、この声のコメントは十数秒ほど読まれず、その後は別の声で読みます。";

    /// <summary>
    /// 再開が済んだ案内（緑の名乗りの下に、閉じられる形で残す）。読み分けちゃん2 の側の操作の名は、
    /// あちらの画面の字のまま。このアプリの「使えます」は、読み分けちゃん2 が読み始める時までは約束しない。
    /// </summary>
    public const string WakeHostHintFirst =
        "再開しました。読み分けちゃん2 で使っているときは、元の声に戻るまで 1 分ほどかかることがあります。";

    /// <summary>その 2 行目＝戻らないときの 1 手。</summary>
    public const string WakeHostHintSecond =
        "戻らないときは、読み分けちゃん2 の「ステータス」で［ソフト再検出 ↻］を押してください。";

    /// <summary>記録の欄に残す 1 行（上の 2 行を続けた物）。</summary>
    public const string WakeHostHint = WakeHostHintFirst + WakeHostHintSecond;

    /// <summary>その案内を閉じる釦の読み上げ名。</summary>
    public const string WakeHintCloseName = "この案内を閉じる";

    /// <summary>動かすための一式を入れ直す 1 手（旧「実行系を組み直す」）。</summary>
    public const string StatusRebuildButton = "動かすための一式を入れ直す";

    /// <summary>走っている入れ直しをやめる。</summary>
    public const string StatusRebuildCancelButton = "やめる";

    /// <summary>
    /// <b>入れ直しの代金の 1 行</b>（<c>StatusRebuildRuntimeText</c> の括弧の中）＝
    /// 落としたものが揃っていて取り直しが要らない回（是正・段 G・medium 19）。
    /// <para>
    /// <b>綴りの直しどころ</b>＝「取得キャッシュ」は 設定 › 詳細 では
    /// <see cref="SettingsCacheLabel"/>＝「一時ファイル」と呼んでおり、同じ物に 2 つの名が出ていた。
    /// 「原檔」は `v2-copy.md` §9-1 が「ファイル」に替えた語、<c>GiB</c> は憲章 §6-1 が
    /// 詳細の中だけに限った綴りで、この行は<b>畳みの外</b>に在る。
    /// </para>
    /// </summary>
    public const string RefetchNothingToDo =
        "一時ファイルが揃っているので、ダウンロードのやり直しはありません";

    /// <summary>同・足りない回の頭（後ろに件数を継ぐ）。</summary>
    public const string RefetchMissingHead = "一時ファイルが ";

    /// <summary>同・件数の後ろ（後ろに丸めた量を継ぐ）。</summary>
    public const string RefetchMissingMiddle = " 件足りないので、押すと ";

    /// <summary>同・締め。</summary>
    public const string RefetchMissingTail = " をダウンロードし直します";

    /// <summary>
    /// <b>配信中に × を押したときの 1 行</b>（憲章 §4-21 の後半の<b>逐語</b>）。
    /// 出るのは本体の読み上げが走っている間だけで、走っていない回は今までどおり黙って閉じる。
    /// </summary>
    public const string ExitWhileHostBusy =
        "いま読み分けちゃん2 の読み上げに使われています。終了しますか。";

    /// <summary>畳みの見出し（設定・発話テスト・声・このアプリについて とも同じ 1 語）。</summary>
    public const string AdvancedHeader = "詳細（上級者向け）";

    /// <summary>畳みの冒頭 1 行（設定と詳しい状態で同文）。</summary>
    public const string AdvancedIntro =
        "ここは、うまく動かないときに中を見るための欄です。ふだんは見なくてかまいません。";

    /// <summary>詳細 1 行目＝使っているグラフィックス（旧「GPU」）。</summary>
    public const string StatusGpuLabel = "使うグラフィックス";

    /// <summary>詳細 2 行目＝いま動いている場所（旧「デバイス」）。</summary>
    public const string StatusDeviceLabel = "いま動いている場所";

    /// <summary>詳細 3 行目＝動かし方（旧「変種」）。</summary>
    public const string StatusVariantLabel = "動かし方";

    /// <summary>詳細＝読み込む声のデータの系統（v4／v5）。</summary>
    public const string StatusModelLabel = "声のデータ";

    /// <summary>詳細 4 行目＝準備運転（旧「暖機」）。</summary>
    public const string StatusWarmupLabel = "準備運転";

    /// <summary>詳細 5 行目＝声の下ごしらえ（旧「参照潜在」）。</summary>
    public const string StatusPrecomputeLabel = "声の下ごしらえ";

    /// <summary>詳細 6 行目＝GPU メモリ（札は据え置き・既定 OFF のまま）。</summary>
    public const string StatusMemoryLabel = "GPU メモリ";

    /// <summary>詳細 6 行目の 2 段目＝下ごしらえ済みの声（旧「潜在キャッシュ」）。</summary>
    public const string StatusLatentCacheLabel = "下ごしらえ済みの声";

    /// <summary>詳細 6 行目の 3 段目＝元の音声から読む声（旧「参照ボイス」）。</summary>
    public const string StatusVoiceMemoryLabel = "元の音声から読む声";

    /// <summary>
    /// GPU メモリの註（旧い長い註＝<c>torch の allocator …</c> は<b>消した</b>・
    /// 差し替えは 1 行だけ＝<c>v2-copy.md</c> §1-2 の 166 行目）。
    /// </summary>
    public const string StatusMemoryNote = "数字は、いま GPU にどれだけ載っているかの目安です。";

    /// <summary>詳細の最後＝記録（旧「ログ（末尾 20 行）」）。</summary>
    public const string StatusLogLabel = "記録（末尾）";

    // ===================== 発話テスト（TryView.xaml）=====================

    /// <summary>左の欄の札（旧「しゃべらせる文」←旧「本文」）。</summary>
    public const string TryInputLabel = "読み上げる文";

    /// <summary>声の選択（旧「話者」）。</summary>
    public const string TryVoiceLabel = "声";

    /// <summary>品質の 2 択（旧「サンプリング歩数」）。</summary>
    public const string TryQualityLabel = "品質";

    /// <summary>品質＝低品質（高速）（旧「はやい」←旧 釦「10」）。</summary>
    public const string TryQualityFast = "低品質（高速）";

    /// <summary>品質＝高品質（旧「きれい」←旧 釦「40」）。</summary>
    public const string TryQualityFine = "高品質";

    /// <summary>品質の 2 択が効かない回（v5 の声のデータ）の註。</summary>
    public const string TryQualityNotUsed =
        "いまの声のデータでは、品質の切り替えは効きません（いつも同じ品質で読みます）。"
        + "音質と速さは「設定」の「詳細」で変えられます。";

    /// <summary>どんな声か（<c>irodori.voice_caption</c>・司令官の指示 2026-12-29＝キャプションを v5 の形の 2 欄に）。</summary>
    public const string TryVoiceCaptionLabel = "人物像（任意・例：落ち着いた低い男性の声）";

    /// <summary>どう話すか（<c>irodori.instructions</c>）。</summary>
    public const string TryInstructionsLabel = "演技指示（任意・例：明るく／ゆっくりと）";

    /// <summary>人物像の欄に、まだ何も保存していない回に入れておく文（司令官の指示 2026-12-29 の逐語）。</summary>
    public const string TryVoiceCaptionDefault = "若い女性";

    /// <summary>演技指示の欄に、まだ何も保存していない回に入れておく文（同上）。</summary>
    public const string TryInstructionsDefault = "ハキハキしゃべる";

    /// <summary>人物像を送ったのに使われなかった回の 1 行（応答ヘッダ <c>X-Ywk-Ignored</c> に名が在る回だけ）。</summary>
    public const string TryVoiceCaptionIgnored =
        "「人物像」は使われませんでした（いまの動かし方では、音声ファイルから作った声には効きません）。";

    /// <summary>速さ（旧「読み速さ（0.25〜4.0・空＝既定）」）。</summary>
    public const string TrySpeedLabel = "速さ（1.0 がふつう）";

    /// <summary>詳細の中＝歩数の数値欄（札は据え置き）。</summary>
    public const string TryStepsLabel = "サンプリング歩数";

    /// <summary>詳細の中＝文への効き。</summary>
    public const string TryCfgTextLabel = "文への効き（cfg_scale_text）";

    /// <summary>詳細の中＝演技の効き。</summary>
    public const string TryCfgCaptionLabel = "演技の効き（cfg_scale_caption）";

    /// <summary>詳細の中＝声への効き。</summary>
    public const string TryCfgSpeakerLabel = "声への効き（cfg_scale_speaker）";

    /// <summary>詳細の中＝乱数の種（札は据え置き）。</summary>
    public const string TrySeedLabel = "乱数の種（空＝毎回変わる）";

    /// <summary>撃つ釦（<c>decisions.md</c> 130 Q4・旧「しゃべらせる」→「読み上げ」＝司令官の指示 2026-09-13）。</summary>
    public const string TrySynthesizeButton = "読み上げ";

    /// <summary>直前の音をもう一度（旧「もう一度再生」）。</summary>
    public const string TryReplayButton = "もう一度";

    /// <summary>止める。</summary>
    public const string TryStopButton = "停止";

    /// <summary>檔に書く（旧「wav に保存…」）。</summary>
    public const string TrySaveButton = "音声ファイルに保存…";

    // ===================== 声（VoicesView.xaml）=====================

    /// <summary>一覧の列＝名前（旧「表示名（＝話者 id）」）。</summary>
    public const string VoicesNameColumn = "名前";

    /// <summary>その列の吹き出し。</summary>
    public const string VoicesNameColumnTip =
        "読み分けちゃん2 と「発話テスト」で選ぶ名前です。日本語で構いません。";

    /// <summary>一覧の列＝元の音声ファイル（旧「参照 wav の檔名」）。</summary>
    public const string VoicesFileColumn = "元の音声ファイル";

    /// <summary>その列の吹き出し。</summary>
    public const string VoicesFileColumnTip =
        "アプリが写しておいた音声ファイルの名前です（声の名前ではありません）。";

    /// <summary>一覧の列＝種別（札は据え置き・値は <see cref="VoiceRow.KindText"/>）。</summary>
    public const string VoicesKindColumn = "種別";

    /// <summary>一覧の列＝下ごしらえ（旧「参照潜在」）。</summary>
    public const string VoicesLatentColumn = "下ごしらえ";

    /// <summary>右の欄の見出し（旧「話者を追加する」）。</summary>
    public const string VoicesAddHeader = "声を追加する";

    /// <summary>① の札（旧「① 参照する音声」）。</summary>
    public const string VoicesSourceLabel = "① 元にする音声ファイル（wav）";

    /// <summary>檔を選ぶ窓を出す。</summary>
    public const string VoicesBrowseButton = "選ぶ…";

    /// <summary>① の吹き出し。</summary>
    public const string VoicesSourceTip = "「選ぶ…」で選ぶか、ファイルの場所を貼り付けてください。";

    /// <summary>② の札（旧「② 話者の名前（日本語可）」）。</summary>
    public const string VoicesNameLabel = "② 名前（日本語で構いません）";

    /// <summary>③ の札（旧「演技指示の既定（任意）」）。</summary>
    public const string VoicesCaptionLabel = "キャプション（演技指示・任意・例：明るく元気に）";

    /// <summary>追加の釦（旧「この内容で追加する」）。</summary>
    public const string VoicesAddButton = "この声を追加する";

    /// <summary>選んでいる 1 名の見出し（旧「選んでいる話者」）。</summary>
    public const string VoicesSelectedHeader = "選んでいる声";

    /// <summary>試聴。</summary>
    public const string VoicesPreviewButton = "試聴";

    /// <summary>試聴を止める。</summary>
    public const string VoicesStopPreviewButton = "停止";

    /// <summary>消す。</summary>
    public const string VoicesRemoveButton = "削除";

    /// <summary>一覧を読み直す。</summary>
    public const string VoicesRefreshButton = "一覧を更新";

    /// <summary>詳細の中＝下ごしらえを撃つ（旧「参照潜在を焼く」）。</summary>
    public const string VoicesPrecomputeButton = "この声を下ごしらえしておく（次から少し速くなります）";

    /// <summary>詳細の中＝同梱を戻す（旧「同梱のプリセットを入れ直す」）。</summary>
    public const string VoicesRestorePresetsButton = "最初から入っている声を入れ直す";

    // ===================== 辞書（DictionaryView.xaml・decisions.md 166）=====================

    /// <summary>タブの札。</summary>
    public const string TabDictionary = "辞書";

    public const string DictionaryNote =
        "ここに登録した文字は、読み上げる前にその読みへ置き換わります。上から順に効きます。"
        + "読み分けちゃん2 の辞書で置き換えた後の文に掛かります。";

    public const string DictionaryExample =
        "例：「🎉」→「ぱちぱち」、「www」→「わら」、「GPU」→「じーぴーゆー」。"
        + "Irodori-TTS が対応している絵文字（😆 😭 ⏸️ など）は、登録しなくてもそのまま効きます。";

    public const string DictionaryFromColumn = "文字";

    public const string DictionaryToColumn = "読み";

    public const string DictionaryAddHeader = "登録する";

    public const string DictionaryFromLabel = "① 置き換える文字（絵文字や単語）";

    public const string DictionaryToLabel = "② 読み（空のままだと、その文字は読まれません）";

    public const string DictionaryAddButton = "登録する";

    public const string DictionarySelectedHeader = "選んでいる行";

    public const string DictionaryRemoveButton = "削除";

    public const string DictionaryUpButton = "上へ";

    public const string DictionaryDownButton = "下へ";

    public const string DictionaryCountNone = "まだ登録はありません。";

    /// <summary>{0}＝件数。</summary>
    public const string DictionaryCountFormat = "登録 {0} 件（上から順に効きます）";

    public const string DictionarySaved = "保存しました。次の読み上げから効きます。";

    public const string DictionarySaveFailed = "保存できませんでした：";

    public const string DictionaryLoadFailed = "辞書のファイルが読めなかったので、空の状態から始めます：";

    // ===================== 設定（SettingsView.xaml）=====================

    /// <summary>ふだんの設定 ⑴（旧「ランチャの起動と同時にサーバを起こす」）。</summary>
    public const string SettingsAutoStart = "アプリを開いたら、自動で読み上げできるようにする";

    /// <summary>ふだんの設定 ⑵（旧「サーバが待機になったら暖機を撃つ」）。</summary>
    public const string SettingsWarmup = "開いたときに、よく使う声を先に準備しておく";

    /// <summary>⑵ の註（旧「暖機の最中でも合成はできます（…）」）。</summary>
    public const string SettingsWarmupNote = "準備中でも、読み上げできます。";

    /// <summary>ふだんの設定 ⑶＝声のファイルの場所。</summary>
    public const string SettingsVoicesDirLabel = "声のファイルの場所";

    /// <summary>その場所を開く。</summary>
    public const string SettingsOpenFolderButton = "フォルダを開く";

    /// <summary>詳細 1 行目＝使うグラフィックス（旧「GPU」）。</summary>
    public const string SettingsGpuLabel = "使うグラフィックス";

    /// <summary>詳細 1 行目の釦（旧「数え直す」）。</summary>
    public const string SettingsRefreshGpuButton = "見つけ直す";

    /// <summary>詳細 2 行目＝動かし方（旧「実行系の種類（変種）」）。</summary>
    public const string SettingsVariantLabel = "動かし方";

    /// <summary>詳細 2 行目の註（押す前に代金を告げる）。</summary>
    public const string SettingsVariantNote =
        "変えると、動かすための一式を 5 GB 前後ダウンロードし直します（10 分ほど）。";

    /// <summary>詳細 2 行目の註（CPU（高速）を選んでいる回＝落とす量がちがう）。</summary>
    public const string SettingsVariantNoteCpuFast =
        "はじめて選んだときは、動かすための一式と声のデータを 2 GB 前後ダウンロードします。";

    /// <summary>使うグラフィックスの欄の代わりに出す 1 行（CPU（高速）を選んでいる回）。</summary>
    public const string SettingsGpuNotUsed = "この動かし方は GPU を使いません。";

    /// <summary>CPU（高速）だけ＝使うスレッドの数。</summary>
    public const string SettingsCpuFastThreadsLabel = "CPU をどれだけ使うか（スレッドの数）";

    /// <summary>その一覧の先頭。</summary>
    public const string SettingsCpuFastThreadsAuto = "自動";

    /// <summary>その註。</summary>
    public const string SettingsCpuFastThreadsNote =
        "ふつうは自動のままでかまいません（CPU の半分まで・多くても 8）。"
        + "ゲームや配信が重くなるときは、小さい数にしてください。";

    /// <summary>CPU（高速）だけ＝音質と速さの 3 択。</summary>
    public const string SettingsCpuFastQualityLabel = "音質と速さ";

    /// <summary>その 1 つ目。</summary>
    public const string SettingsCpuFastQualityFast = "はやさ優先";

    /// <summary>その 2 つ目（既定）。</summary>
    public const string SettingsCpuFastQualityStandard = "標準";

    /// <summary>その 3 つ目。</summary>
    public const string SettingsCpuFastQualityBest = "音質優先";

    /// <summary>その註。</summary>
    public const string SettingsCpuFastQualityNote =
        "音質優先にすると、読み始めるまでの時間がのびます。";

    /// <summary>CPU（高速）だけ＝人物像（言葉）で作る声を固定するか。</summary>
    public const string SettingsCpuFastFixCaptionVoiceCheck = "人物像の声を固定する";

    /// <summary>その註（代金＝初回の数秒と、声が今までと変わる事を、押す前に告げる）。</summary>
    public const string SettingsCpuFastFixCaptionVoiceNote =
        "「人物像」の言葉だけで作る声を、はじめに 1 度作って使い続けます。文ごとに別の人の声になったり、"
        + "こもったりしにくくなります。声ごとに、最初の 1 回だけ、数秒から十数秒長くかかります。"
        + "入れると、今までとは別の声になります。音声ファイルから作った声は変わりません。";

    /// <summary>gfx1151 以外の Radeon だけ＝v2.2.1 までの遅い形に戻す（司令官の指示 2026-12-30）。</summary>
    public const string SettingsRadeonSafeModeCheck = "安全な動かし方にする（遅くなります）";

    /// <summary>その註。〔適用〕だけでは起こし直さないので、いつ効くかを末尾で言う。</summary>
    public const string SettingsRadeonSafeModeNote =
        "Radeon RX 9000／7000／6000 シリーズと RX 5700／5600 XT は、速い動かし方が既定です（v2.2.2 から）。"
        + "画面が暗くなる・読み上げが失敗する・起動できないなどの不具合が出たときに✓を入れて、〔適用〕を押してください。"
        + "読み上げは数倍遅くなります。（アプリを開き直すと効きます）";

    /// <summary>詳細 3 行目＝音質と速さ（旧「精度（上級者）」）。</summary>
    public const string SettingsPrecisionLabel = "音質と速さ";

    /// <summary>詳細 4 行目＝声の下ごしらえ（旧「参照潜在キャッシュ」）。</summary>
    public const string SettingsPrecomputeLabel = "声の下ごしらえ";

    /// <summary>詳細 4 行目のチェック（旧「話者の登録時に参照潜在（.pt）を焼く」）。</summary>
    public const string SettingsPrecomputeCheck =
        "声を追加したときに、下ごしらえしておく（次から少し速くなります）";

    /// <summary>詳細 4 行目の註（旧「中間（■）＝変種の既定に任せる…」）。</summary>
    public const string SettingsPrecomputeNote = "中間（■）＝おまかせ・チェック＝必ずする・空＝しない。";

    /// <summary>詳細 5 行目＝読み上げの動作（旧「起動」）。</summary>
    public const string SettingsRunLabel = "読み上げの動作";

    /// <summary>詳細 5 行目の 1 つ目（旧「サーバ停止」）。</summary>
    public const string SettingsStopButton = "いったん止める";

    /// <summary>詳細 5 行目の 2 つ目（旧「サーバ起動」）。</summary>
    public const string SettingsStartButton = "もう一度動かす";

    /// <summary>試作の板で前回起こせなかった回の、帯の 1 手。</summary>
    public const string BandTryAgainButton = "もう一度試す";

    /// <summary>詳細 5 行目の 3 つ目（旧「初回取得をやり直す」）。</summary>
    public const string SettingsFirstRunButton = "はじめの準備をやり直す";

    /// <summary>
    /// 詳細 6 行目＝更新のときの差分取り直し（`v2-copy.md` §4 の 6 行目・既定 ON）。
    /// 段 C は 7 行で置いた＝この 1 行が段 E の持ち物だったため。段 F で入って <b>8 行</b>になる。
    /// </summary>
    public const string SettingsDifferentialUpdate = "更新のとき、新しくなった分だけ取り直す";

    /// <summary>詳細 7 行目＝GPU メモリの上限（裁定 160・2026-09-24）。</summary>
    public const string SettingsGpuMemoryLimitLabel = "GPU メモリの上限";

    /// <summary>詳細 7 行目の単位（欄の右）。</summary>
    public const string SettingsGpuMemoryLimitUnit = "GB（0＝制限しない）";

    /// <summary>詳細 7 行目の註（0 のとき）。</summary>
    public const string SettingsGpuMemoryLimitNoteOff =
        "0＝制限しません（既定）。GPU メモリが 8 GB で、配信ソフトやゲームと同時に使うときだけ数字を入れます（目安は 5・最小は 5）。";

    /// <summary>詳細 7 行目の註（上限ありのとき・{0}＝GB＝設定の GiB をそのまま出す）。</summary>
    public const string SettingsGpuMemoryLimitNoteOnFormat =
        "このアプリは GPU メモリを {0} GB までしか取りません。長い文（20 秒を超える読み上げ）はこの量を超えて失敗することがあります。次に読み上げの準備をしたときから効きます。";

    /// <summary>詳細 7 行目の範囲外（〔適用〕が断る 1 行）。</summary>
    public const string SettingsGpuMemoryLimitRange = "GPU メモリの上限は 0（制限しない）か、5〜1024 の整数（GB）で入れてください。4 以下では長い文の読み上げが失敗します。";

    /// <summary>
    /// 詳細 7 行目のおすすめ（裁定 160＝司令官の指示 2026-09-24「再スキャンで最適な占有メモリを提示」）。
    /// <c>{0}</c>＝選んでいる GPU の専用メモリ（GB）・<c>{1}</c>＝おすすめの上限（GB）。
    /// </summary>
    public const string SettingsGpuMemoryLimitAdviceFormat = "この GPU（{0} GB）のおすすめは {1} GB です。";

    /// <summary>同・いまの値が既におすすめと同じとき（釦は押せない）。</summary>
    public const string SettingsGpuMemoryLimitAdviceSameFormat =
        "この GPU（{0} GB）のおすすめは {1} GB です。いまはその値になっています。";

    /// <summary>同・上限が要らない GPU のとき（<c>{0}</c>＝専用メモリ GB）。</summary>
    public const string SettingsGpuMemoryLimitAdviceNoneFormat = "この GPU（{0} GB）では上限は要りません（0 のまま）。";

    /// <summary>おすすめが 0 なのに写しの値が 0 でないとき（〔おすすめの値にする〕で 0 に戻せる・検分の是正 3）。</summary>
    public const string SettingsGpuMemoryLimitAdviceNoneResetFormat = "この GPU（{0} GB）では上限は要りません（0 に戻せます）。";

    /// <summary>同・おすすめの値を写しに入れる釦（押しても〔適用〕までは本物に届かない）。</summary>
    public const string SettingsGpuMemoryLimitAdviceButton = "おすすめの値にする";

    /// <summary>その註（切ると何が起きるかを 1 行で言う）。</summary>
    public const string SettingsDifferentialUpdateNote =
        "切ると、新しい版に上げるたびに一式を丸ごとダウンロードし直します。";

    /// <summary>詳細 7 行目＝ファイルの場所（旧「データの置き場」）。</summary>
    public const string SettingsPathsLabel = "ファイルの場所";

    /// <summary>その 1 行目（旧「データ」＝据え置き）。</summary>
    public const string SettingsDataDirLabel = "データ";

    /// <summary>その 2 行目（旧「配布樹」）。</summary>
    public const string SettingsAppDirLabel = "アプリ";

    /// <summary>その註（旧「置き場の移動はまだ対応していません（…）」）。</summary>
    public const string SettingsPathsNote = "場所は変えられません。";

    /// <summary>詳細 8 行目＝一時ファイル（旧「取得キャッシュ」）。</summary>
    public const string SettingsCacheLabel = "一時ファイル";

    /// <summary>その註（旧「消すのはこの変種の取得台帳に載っている原檔だけです。…」）。</summary>
    public const string SettingsCacheNote =
        "ダウンロードのときに使った一時ファイルだけを消します。"
        + "消しても、もう一度ダウンロードすることにはなりません。";

    /// <summary>詳細 7 行目＝記録。</summary>
    public const string SettingsLogLabel = "記録";

    /// <summary>詳細 10 行目＝適用の前の 1 行。</summary>
    /// <remarks>「使う GPU」だけは〔切り替える〕でその場で効く＝ここで役目を分けて言う（Astra の 3 回目の検分 1）。</remarks>
    public const string SettingsApplyNote =
        "ここの設定は、次にアプリを開いたときから効きます（画面の上の「使う GPU」だけは、すぐに切り替わります）。";

    /// <summary>詳細の「使うグラフィックス」「動かし方」の役目（上の「使う GPU」と分ける 1 行）。</summary>
    public const string SettingsGpuAdvancedNote =
        "ふつうは、画面の上の「使う GPU」だけで足ります。ここは、CPU で動かす・動かし方を手で選ぶときの欄です。"
        + "ここで選んで適用すると、次にアプリを開いたときから、ここで選んだ方で動きます"
        + "（そのあと「使う GPU」で切り替えると、切り替えた方が勝ちます＝あとから選んだ方が効きます）。";

    /// <summary>適用。</summary>
    public const string SettingsApplyButton = "適用";

    /// <summary>取り消し。</summary>
    public const string SettingsRevertButton = "取り消し";

    // ===================== はじめの準備（FirstRunWizard.xaml）=====================

    /// <summary>前の段へ戻る。</summary>
    public const string WizardBackButton = "戻る";

    /// <summary>お知らせの段の次の 1 手。</summary>
    public const string WizardNextButton = "次へ";

    /// <summary>「これからすること」の段の 1 手＝ここからダウンロードが始まる。</summary>
    public const string WizardStartButton = "準備を始める";

    /// <summary>失敗した段・中断した段の 1 手。</summary>
    public const string WizardRetryButton = "もう一度";

    /// <summary>やめて閉じる。</summary>
    /// <remarks>続きから再開できるので「やめる」ではなく「中断する」（Astra の 4 回目の検分）。</remarks>
    public const string WizardCancelButton = "中断する";

    /// <summary>同意のチェック（決裁 130 Q3＝<b>チェックは残す</b>・初回に 1 度だけ）。</summary>
    public const string WizardAcceptCheck =
        "上の内容を読みました。はじめの準備で、これらをこのパソコンにダウンロードすることに同意します。";

    /// <summary>お知らせの全文を開く。</summary>
    public const string WizardNoticesFullButton = "全文を見る";

    /// <summary>その畳みの見出し。</summary>
    public const string WizardNoticesHeader = "お知らせの全文";

    /// <summary>段 2 の詳細＝自分で選ぶ口（<b>初回の道の上には出さない</b>）。</summary>
    public const string WizardPickVariant = "動かし方を自分で選ぶ";

    /// <summary>段 2 の詳細＝落とす量の内訳。</summary>
    public const string WizardSizeHeader = "落とす量の内訳";

    /// <summary>段 2 の詳細の註（1 檔ずつ確かめる＝<c>sha256</c> の語は出さない）。</summary>
    public const string WizardVerifyNote = "ダウンロードした物は 1 つずつ、壊れていないか確かめます。";

    /// <summary>Windows の許可の窓の予告（本文）。</summary>
    public const string WizardUacBody =
        "Microsoft の部品を 1 つ入れます。"
        + "Windows の許可の窓が 1 度出るので「はい」を押してください。\n"
        + "入れないと、読み上げできないことがあります。";

    /// <summary>その窓の題。</summary>
    public const string WizardUacCaption = "Windows の許可について";

    /// <summary>準備の途中で閉じようとしたとき（本文）。</summary>
    public const string WizardCloseBody =
        "準備の途中です。やめて閉じますか。次に開いたときは、続きから始めます。";

    /// <summary>その窓の題。</summary>
    public const string WizardCloseCaption = "はじめの準備";

    /// <summary>
    /// 完了の本文に 1 文だけ足すおすすめの報せ（裁定 160＝司令官の指示 2026-09-24
    /// 「vram は初期設定と再スキャンで最適な占有メモリを提示していいかもね。」）。
    /// <c>{0}</c>＝入れた上限（GB）。<b>上限を入れなかった回は 1 文字も足さない。</b>
    /// </summary>
    public const string WizardGpuMemoryLimitAppliedFormat =
        "GPU メモリの上限はおすすめの {0} GB にしました（設定 › "
        + AdvancedHeader + "で変えられます）。";

    // ===================== 準備の段階（制御の口で読み分けちゃん2 へ渡す字）=====================
    // **読み分けちゃん2 の画面にそのまま出てよい短い文**＝数（秒・件数・割合）は入れない（欄が別に在る）。

    public const string PreparationIdle = "準備することはありません";

    public const string PreparationWaitingUser = "操作を待っています";

    public const string PreparationDownloadingRuntime = "必要な部品をダウンロードしています";

    public const string PreparationInstalling = "ダウンロードしたファイルを使えるようにしています";

    public const string PreparationDownloadingModel = "声のデータをダウンロードしています";

    public const string PreparationCheckingFiles = "新しいファイルを確認しています";

    /// <summary>
    /// 新しいファイルの確認の後に来る段＝「起動しています」では、始めに戻ったように読めた（本体の席の要求・2026-12-30）。
    /// </summary>
    public const string PreparationStartingServer = "読み上げの準備をしています";

    /// <summary>何が要るか・自分で始めてよいかを確かめている間（段階の名は <c>checking_files</c> のまま）。</summary>
    public const string PreparationCheckingNeeds = "必要な物を確かめています";

    public const string PreparationLoadingModel = "声を読み込んでいます";

    public const string PreparationPreparingVoices = "声の準備をしています";

    public const string PreparationReady = "使えます";

    public const string PreparationFailed = "準備が止まりました";

    public const string PreparationCancelled = "準備を中断しました";

    /// <summary>落としている物の短い名。</summary>
    public const string PreparationItemRuntime = "動かすための一式";

    public const string PreparationItemModels = "声のデータ";

    public const string PreparationItemWindowsParts = "Microsoft の部品";

    /// <summary>件数（<c>items</c>）が何を数えているかの短い名。</summary>
    public const string PreparationCountParts = "部品";

    public const string PreparationCountFiles = "ファイル";

    public const string PreparationCountVoices = "声";

    public const string PreparationCountTrials = "試し読み";

    // **読み分けちゃん2 の窓に、そのまま 1 行で出る文**（docs/design/preparation-status.md §2-2）＝
    // どの窓の話かの主語を必ず入れ、40 字くらいまで。このアプリの窓に出す長い文とは分ける。

    public const string PreparationNeedsConsent =
        "irodori-TTS の画面で、お知らせを読んで✓を入れ、〔" + WizardNextButton + "〕を押してください。";

    /// <summary>「この釦を押してください」（<c>{0}</c>＝irodori-TTS の画面の釦の字）。</summary>
    public const string PreparationNeedsPressFormat = "irodori-TTS の画面で、〔{0}〕を押してください。";

    public const string PreparationNeedsWindows =
        "irodori-TTS の準備のため、Windows の確認で「" + WindowsYesButton + "」を押してください。";

    public const string PreparationNeedsAnswer =
        "irodori-TTS の確認の窓で、部品を入れるかどうかを選んでください。";

    public const string PreparationNeedsOtherRuntime =
        "irodori-TTS の画面で、別の動かし方を選んでください（ドライバが古いため）。";

    /// <summary>試作の板で前回起こせなかった回。</summary>
    public const string PreparationNeedsTryAgain =
        "irodori-TTS の画面で、〔" + BandTryAgainButton + "〕か、別の GPU を選んでください。";

    /// <summary>Windows の確認の窓の釦。</summary>
    public const string WindowsYesButton = "はい";

    /// <summary>起こせなかった事だけが分かっている回の 1 文。</summary>
    public const string PreparationStartFailed = "irodori-TTS の読み上げを始められませんでした。";

    public const string PreparationFailedDownload = "irodori-TTS の部品をダウンロードできませんでした。";

    public const string PreparationFailedDisk = "irodori-TTS の準備に必要な空き容量が足りません。";

    public const string PreparationFailedHash = "irodori-TTS のダウンロードしたファイルが壊れていました。";

    public const string PreparationFailedInstall = "irodori-TTS の部品を使えるようにできませんでした。";

    public const string PreparationFailedModels = "irodori-TTS の声のデータをダウンロードできませんでした。";

    public const string PreparationFailedWindowsParts = "irodori-TTS に必要な Microsoft の部品を入れられませんでした。";

    public const string PreparationFailedAppFiles = "irodori-TTS のファイルが壊れています。アプリを入れ直してください。";

    public const string PreparationFailedNotices = "irodori-TTS のお知らせが読めません。アプリを入れ直してください。";

    public const string PreparationFailedUnexpected = "irodori-TTS の準備が、予期しない失敗で止まりました。";

    public const string PreparationFailedLoad = "irodori-TTS の声を読み込めませんでした。";

    public const string PreparationFailedPort = "irodori-TTS のつなぎ口を、ほかのアプリが使っています。";

    public const string PreparationFailedGpu = "irodori-TTS で使う GPU が見つかりません。";

    public const string PreparationFailedNotAcquired = "irodori-TTS のはじめの準備が、まだ終わっていません。";

    public const string PreparationFailedMissingExe = "irodori-TTS のファイルが足りません。アプリを入れ直してください。";

    public const string PreparationFailedCpu = "irodori-TTS のいまの動かし方は、この PC では使えません。";

    /// <summary>準備の間に、口から復帰・切り替え・休止を頼まれた回の答え。</summary>
    public const string PreparationRefusedRunning =
        "いま準備を進めています。準備が終わってから、もう一度お試しください。";

    public const string PreparationRefusedWaiting =
        "準備がまだ終わっていません。アプリの画面で操作を待っています。";

    // ===================== このアプリについて（AboutView.xaml）=====================

    /// <summary>版の見出し（旧「版」）。</summary>
    public const string AboutVersionLabel = "バージョン";

    /// <summary>但し書きの見出し（旧「参照ボイスの扱い」）。</summary>
    public const string AboutEthicsLabel = "声の元にする音声について";

    /// <summary>ライセンスの見出し（旧「ライセンスの所在」）。</summary>
    public const string AboutLicensesLabel = "ライセンス";

    /// <summary>末尾の註（旧「実行系・モデル・vc_redist は配布物に入っていません。…」）。</summary>
    public const string AboutLicensesNote =
        "動かすための一式の大部分と声のデータは、このアプリには入っていません。"
        + "はじめの準備のときに、公式の配布元からこのパソコンへダウンロードします。"
        + "それぞれのライセンス文も一緒に入ります。";

    /// <summary>使い方（<c>docs\</c> を開く）。</summary>
    public const string AboutGuideButton = "使い方を見る";

    /// <summary>報告用のログを保存（在り処を出すだけ）。</summary>
    public const string AboutSaveLogButton = "報告用のログを保存";

    // ---- 更新（裁定 160・2026-09-24＝本体の更新シーケンスを写した二段確認）----
    // 一行に組み立てるのは AboutViewModel.DescribeUpdateResult（純関数）である。
    // **ここに無い字を VM で直に書かない**＝語の検分（WordLintTests）が ViewModels の
    // リテラルも舐めるので、文はすべてこの並びから引く。

    /// <summary>釦の初期の札（一押し目＝確認するだけ）。</summary>
    public const string AboutUpdateCheckButton = "新しい版を確認";

    /// <summary>釦の二押し目の札の後半（前に版が付く＝<c>v2.0.8 に更新する</c>）。</summary>
    public const string AboutUpdateApplySuffix = " に更新する";

    /// <summary>更新の釦の下の薄字（自動では見にいかないことを先に言う）。</summary>
    public const string AboutUpdateNote =
        "この釦を押したときだけ、新しい版があるかを見にいきます。ふだんは何も通信しません。";

    /// <summary>一押し目の最中。</summary>
    public const string AboutUpdateChecking = "新しい版があるかを見ています…";

    /// <summary>二押し目の最中の後半（前に版が付く）。</summary>
    public const string AboutUpdateDownloadingSuffix =
        " をダウンロードしています…（数分かかることがあります）";

    /// <summary>最新だった（括弧の中に版が入る）。</summary>
    public const string AboutUpdateUpToDatePrefix = "お使いの版は最新です（";

    /// <summary>同上・閉じ。</summary>
    public const string AboutUpdateUpToDateSuffix = "）。";

    /// <summary>新しい版がある（前半・このあとに版が入る）。</summary>
    public const string AboutUpdateAvailablePrefix = "新しい版 ";

    /// <summary>新しい版がある（後半＝次の一押しが何をするかを言い切る）。</summary>
    public const string AboutUpdateAvailableSuffix =
        " があります。もう一度押すと、ダウンロードして新しい版に入れ替えます"
        + "（このアプリはいったん閉じ、入れ替えが終わると自動でもう一度開きます）。";

    /// <summary>配布元が添えた一行（表示のみ）の前。</summary>
    public const string AboutUpdateNotePrefix = "（お知らせ: ";

    /// <summary>同上・閉じ。</summary>
    public const string AboutUpdateNoteSuffix = "）";

    /// <summary>確認できなかった（括弧の中に理由が入る）。</summary>
    public const string AboutUpdateFailedPrefix = "新しい版を確認できませんでした（";

    /// <summary>同上・閉じ（道順を添える）。</summary>
    public const string AboutUpdateFailedSuffix = "。しばらくおいてからもう一度お試しください）。";

    /// <summary>検分に通らなかった（括弧の中に理由が入る）。</summary>
    public const string AboutUpdateVerifyFailedPrefix = "更新をやめました（";

    /// <summary>同上・閉じ。</summary>
    public const string AboutUpdateVerifyFailedSuffix = "）。";

    /// <summary>インストーラーを起こした＝このアプリは閉じる。</summary>
    public const string AboutUpdateLaunched =
        "このアプリをいったん閉じて、新しい版に入れ替えます。"
        + "進み具合の小さな窓が出て、終わると自動でもう一度開きます。";

    /// <summary>更新の失敗の中身（裁定 160・検分の是正＝Services/Update の文をここへ寄せた＝隠す語の網に入れる）。</summary>
    public const string AboutUpdateDetailNotHttps = "取得先が https ではありません";
    public const string AboutUpdateDetailWrongFlavor = "取得先がこの版（RTX（CUDA）／Radeon（ROCm））の物ではありません";
    public const string AboutUpdateDetailManifestFetchFailed = "更新の情報を取りにいけませんでした";
    public const string AboutUpdateDetailManifestUnreadable = "更新の情報を読めませんでした";
    public const string AboutUpdateDetailOtherApp = "更新の情報が別のアプリのものです";
    public const string AboutUpdateDetailNoFolder = "置き場を用意できませんでした";
    public const string AboutUpdateDetailHashMismatch = "ダウンロードしたファイルの中身が配布元のものと違います";
    public const string AboutUpdateDetailInstallerFetchFailed = "更新ファイルを取りにいけませんでした";
    public const string AboutUpdateDetailTooLarge = "更新ファイルが大きすぎます";
    public const string AboutUpdateDetailUnexpected = "更新の手が落ちました";

    /// <summary>インストーラーを起こせなかった（在り処を出して手動の道を残す）。</summary>
    public const string AboutUpdateLaunchFailedPrefix =
        "インストーラーを開けませんでした。ダウンロードしたファイルは ";

    /// <summary>同上・閉じ。</summary>
    public const string AboutUpdateLaunchFailedSuffix = " にあります（手で開いても同じです）。";

    /// <summary>読み上げ中の柵（司令官の指示 2026-09-24＝終わってから押してもらう）。</summary>
    public const string AboutUpdateBusy =
        "読み上げ中は更新できません。終わってからもう一度押してください。";

    // ===================== 文（ViewModel から出る 1 行）=====================

    // ---- 発話テスト ----

    /// <summary>開いたときに入っている見本の文。</summary>
    public const string TrySampleInput = "こんにちは。文字を打つと、この声でしゃべります。";

    /// <summary>
    /// <b>詳しい字は檔へ</b>（憲章 原則 6・§3-2 の書き方の規則）＝生の記録・番号つきの状態・
    /// 例外の文は画面に出さず、この 1 行で〔ログを開く〕へ送る。
    /// </summary>
    public const string SeeLog = " 詳しくは〔ログを開く〕から記録をご覧ください。";

    /// <summary>撃てないときの既定の 1 行。</summary>
    public const string TryCannotSpeak = "読み上げできません。";

    /// <summary>まだ準備が終わっていない（<b>釦の名を文の中で呼ばない</b>＝待てば済む）。</summary>
    public const string TryNotReady = "まだ準備ができていません。準備が終わるまでお待ちください。";

    /// <summary>撃っている間。</summary>
    public const string TryWorking = "作っています…";

    /// <summary>期限切れ。</summary>
    public const string TryTimedOut = "時間がかかりすぎたので、やめました。文を短くしてお試しください。";

    /// <summary>手が落ちた（詳しい字は檔へ）。</summary>
    public const string TryFailed = "うまく作れませんでした。";

    /// <summary>鳴っている。</summary>
    public const string TryPlaying = "再生しています。";

    /// <summary>鳴らせなかった。</summary>
    public const string TryPlayFailed = "再生できませんでした。";

    /// <summary>読み上げの用意が止まった（＋帯の〔もう一度動かす〕）。</summary>
    public const string TryServerDown = "読み上げの用意が止まりました。";

    /// <summary>保存する音がまだ無い。</summary>
    public const string TryNothingToSave = "保存する音がありません。先に〔読み上げ〕を押してください。";

    /// <summary>保存した。</summary>
    public const string TrySaved = "保存しました。";

    /// <summary>保存できなかった（詳しい字は檔へ）。</summary>
    public const string TrySaveFailed = "保存できませんでした。";

    /// <summary>檔を選ぶ窓の題。</summary>
    public const string TrySaveDialogTitle = "音声ファイルに保存する";

    /// <summary>檔を選ぶ窓の絞り。</summary>
    public const string TrySaveFilter = "WAV（*.wav）|*.wav";

    /// <summary>保存を押したのに音が無いときの窓の題。</summary>
    public const string TrySaveDialogCaption = "保存";

    // ---- 声 ----

    /// <summary>一覧を読み直せなかった。</summary>
    public const string VoicesRefreshFailed = "一覧を読み直せませんでした。";

    /// <summary>消せなかった。</summary>
    public const string VoicesRemoveFailed = "消せませんでした。";

    /// <summary>下ごしらえを始められなかった。</summary>
    public const string VoicesPrecomputeFailed = "下ごしらえを始められませんでした。";

    /// <summary>一覧が読めず、判っている名前だけを出している。</summary>
    public const string VoicesPartialList = "声の一覧を読み込めませんでした。分かっている名前だけを出しています。";

    /// <summary>まだ組み込まれていない操作。</summary>
    public const string VoicesNotYet = "この操作はまだできません。";

    /// <summary>この声は消せない（既定の理由）。</summary>
    public const string VoicesCannotRemove = "この声は消せません。";

    /// <summary>この声は試聴できない（既定の理由）。</summary>
    public const string VoicesCannotPreview = "この声は試聴できません。";

    /// <summary>下ごしらえの最中は消せない。</summary>
    public const string VoicesPrecomputeRunning = "いま下ごしらえの最中です。終わってから消してください。";

    /// <summary>やり直しが要る声が 1 人も居ない。</summary>
    public const string VoicesNothingStale = "やり直しが要る声はありません。";

    /// <summary>まだ準備ができていないので下ごしらえできない。</summary>
    public const string VoicesPrecomputeNotReady = "まだ準備ができていないので、下ごしらえはできません。";

    /// <summary>声の一覧（台帳）が読めなかった。</summary>
    public const string VoicesTableUnreadable = "声の一覧が読めませんでした。";

    /// <summary>音声ファイルを取り込めなかった。</summary>
    public const string VoicesCopyFailed = "音声ファイルを取り込めませんでした。";

    /// <summary>入れ直す同梱の声が 1 人も居ない。</summary>
    public const string VoicesNothingToRestore = "入れ直す声はありませんでした。";

    /// <summary>同梱を入れ直せなかった。</summary>
    public const string VoicesRestoreFailed = "最初から入っている声を入れ直せませんでした。";

    /// <summary>元にする音声の長さの目安（右の欄の薄字）。</summary>
    public const string VoicesLengthAdvice =
        "10〜30 秒くらいの、その人だけがしゃべっている録音がよく合います";

    /// <summary>檔を選ぶ窓の題。</summary>
    public const string VoicesBrowseDialogTitle = "元にする音声ファイルを選ぶ";

    /// <summary>檔を選ぶ窓の絞り（前半）。</summary>
    public const string VoicesBrowseFilterAudio = "音声ファイル";

    /// <summary>檔を選ぶ窓の絞り（後半）。</summary>
    public const string VoicesBrowseFilterAll = "すべてのファイル（*.*）";

    /// <summary>消す前の確認の題。</summary>
    public const string VoicesRemoveDialogCaption = "声を消す";

    /// <summary>消す前の確認の本文（前半）。</summary>
    public const string VoicesRemoveConfirmTail = "この声のために取り込んだ音声ファイルも消えます。";

    /// <summary>同梱の声を消すときに添える 1 行。</summary>
    public const string VoicesRemoveConfirmPreset =
        "最初から入っている声は〔最初から入っている声を入れ直す〕でいつでも戻せます。";

    /// <summary>いま何人ぶんの声を用意しているか（合計の数は出さない＝憲章 §4 の 3 つだけ）。</summary>
    public const string VoicesSelectedNone = "声を選んでいません。";

    // ---- 但し書き（平易化はしても短縮しない＝`v2-copy.md` §1-8 の逐語）----

    /// <summary>元にする音声の但し書き（声のタブと このアプリについて で同文）。</summary>
    public const string ImpersonationNotice =
        "元にする音声は、使ってよいと許しを得た物だけにしてください。"
        + "実在する人の声を、本人の許しなくまねることは、この音声合成の利用条件"
        + "（Ethical Restrictions 1・No Impersonation）で禁じられています。";

    /// <summary>非公式の断り（このアプリについて の冒頭・<c>decisions.md</c> 1）。</summary>
    public const string Disclaimer =
        "これは非公式のアプリです。"
        + "もとになった音声合成 Irodori-TTS の作者（Aratako 氏）とは関係がありません。"
        + "うまく動かないときも、Aratako 氏へは問い合わせないでください。";

    // ---- 設定・状態から出る 1 行 ----

    /// <summary>適用したあと（旧「設定を保存しました。変種・GPU・ポートを…」）。</summary>
    public const string SettingsSaved = "設定を保存しました。変えた設定は、次にアプリを開いたときから効きます。";

    /// <summary>取り消したあと。</summary>
    public const string SettingsReverted = "変更を取り消しました。";

    /// <summary>走行中に適用した設定の告知（旧「設定は次回の起動から有効です（…）」）。</summary>
    public const string SettingsPending = "変えた設定は、次にアプリを開いたときから効きます。";

    /// <summary>グラフィックスを探している間。</summary>
    public const string SettingsGpuSearching = "グラフィックスを探しています…";

    /// <summary>グラフィックスが 1 台も無い。</summary>
    public const string SettingsGpuNotFound = "グラフィックスが見つかりませんでした。";

    /// <summary>数え直しが期限内に終わらなかった。</summary>
    public const string SettingsGpuTimedOut = "グラフィックスを探しきれませんでした。";

    /// <summary>まだ組み込まれていない（工事中の個体）。</summary>
    public const string SettingsNotYet = "まだできません。";

    /// <summary>この動かし方の一式が配布物に無い。</summary>
    public const string SettingsVariantUnsupported = "この動かし方には対応していません。";

    /// <summary>つなぎ口の番号の下限・上限（<b>設定の詳細には行として並べない</b>＝手で直したとき用）。</summary>
    public const string SettingsPortRange = "つなぎ口の番号は 1〜65535 です。";

    /// <summary>精度の註（おまかせのとき）。</summary>
    public const string SettingsPrecisionAuto = "おまかせだと、GPU では bf16、CPU では FP32 になります。";

    /// <summary>精度の註（CPU（高速）＝int8 だけ）。</summary>
    public const string SettingsPrecisionCpuFast = "この動かし方は int8 だけです。";

    /// <summary>精度の註（bf16 だけの動かし方）。</summary>
    public const string SettingsPrecisionFixed = "この動かし方は bf16 だけです。";

    /// <summary>一時ファイルを消す釦（空のとき）。</summary>
    public const string SettingsCacheEmpty = "一時ファイルはありません";

    /// <summary>取得が未了（詳しい状態の 1 行）。</summary>
    public const string StatusAcquisitionLine = "まだ準備が終わっていません。";

    /// <summary>入れ直している間（旧「実行系を組み直しています…」）。</summary>
    public const string StatusRebuilding = "動かすための一式を入れ直しています…";

    // ---- 一式の焼き印の食い違い（Services/Ledger/RuntimeStamp.cs の 3 本）--------------
    // 段 C の申し送り ⑵＝この 3 本は段 E の席が触っている檔に在ったので据え置かれていた。
    // 出所を UiStrings に寄せる（画面に出る文は必ずここが綴る）＝Services 側は綴らない。

    /// <summary>配布物の台帳が変わった＝入れ直しの 1 手を出す（旧「…実行系を組み直してください。」）。</summary>
    public const string StatusRebuildLedgerChanged =
        "このアプリが新しくなりました。動かすための一式を入れ直してください。";

    /// <summary>途中までしか組み上がっていない（旧「実行系（…）が途中までしか…」）。</summary>
    public const string StatusRebuildIncomplete =
        "動かすための一式が途中までしか入っていません。入れ直してください。";

    /// <summary>
    /// 台帳は同じで版だけ動いた＝<b>黙って焼き直す</b>ときに記録へ落とす 1 行（画面には出ない）。
    /// </summary>
    public const string StatusAppVersionChangedLog =
        "動かすための一式は前の版のまま使えます（入れ直しは要りません）。";

    // ---- 一時ファイルの掃除が断るとき（Services/Ledger/CacheCleaner.cs の 3 本）--------
    // 段 C の申し送り ⑶＝RuntimeStamp と対で読む文なので同じ回に寄せる。

    /// <summary>一式がまだ無いので消さない。</summary>
    public const string CacheBlockedNotInstalled =
        "動かすための一式がまだ入っていないので、一時ファイルは消しません。";

    /// <summary>何で組んだかが判らないので消さない。</summary>
    public const string CacheBlockedUnknown =
        "何を使って組み上げたかが判らないので、一時ファイルは消しません"
        + "（動かすための一式を入れ直すと判るようになります）。";

    /// <summary>いま在る一式と配布物が食い違うので消さない。</summary>
    public const string CacheBlockedMismatch =
        "いま入っている一式と、このアプリが持っている内容が違うので、一時ファイルは消しません"
        + "（動かすための一式を入れ直してから消してください）。";

    // ---- 差分の取り直し（段 E の RuntimeDiff／ModelDiff を段 F が配線した）------------

    /// <summary>差分の取り直しを始める（帯の 1 行＝状態は「準備しています…」のまま）。</summary>
    public const string DifferentialStarting = "新しくなった分をダウンロードしています…";

    /// <summary>差分の取り直しが通った。</summary>
    public const string DifferentialDone = "新しくなった分を入れました。";

    /// <summary>差分では足りないので丸ごと入れ直す（押す前に告げる 1 行）。</summary>
    public const string DifferentialFallsBack =
        "変わった量が多いので、動かすための一式を丸ごと入れ直します。";

    /// <summary>
    /// 落とす物も入れ替える物も無い（是正・2026-09-11・medium 6）＝
    /// 中身は既に新しい内容と同じで、動いたのは持ち物の一覧の見出しだけ、という回。
    /// </summary>
    public const string DifferentialNothingToDo =
        "新しくする物はありませんでした（いま入っている一式のままで動きます）。";

    /// <summary>
    /// 入れ替えが通らなかった（是正・2026-09-11・medium 4）。
    /// <para>
    /// <see cref="DifferentialFallsBack"/>（<b>始める前</b>に「量が多いから丸ごとにする」と告げる 1 行）
    /// とは<b>別の場面</b>である＝こちらは<b>当て込みを始めたあと</b>で落ちた回で、
    /// 落ちた地点によっては新旧が混ざっている。だから量の話をしない。
    /// </para>
    /// </summary>
    public const string DifferentialApplyFailed =
        "新しくなった分だけでは入れ替えられませんでした。動かすための一式を丸ごと入れ直します。";

    /// <summary>選んだグラフィックスと、実際に使われたグラフィックスの食い違い。</summary>
    public const string StatusGpuMismatch =
        "選んだグラフィックスと、実際に使われたグラフィックスが違います。";

    /// <summary>アプリと、動いている中身の版の食い違い。</summary>
    public const string StatusUpstreamMismatch =
        "アプリと、いま動いている中身の版が食い違っています。入れ直してください。";

    /// <summary>まだ読み込んでいない（詳細の中の数の代わり）。</summary>
    public const string StatusModelNotLoaded = "—（まだ読み込んでいません）";

    /// <summary>まだ準備ができていない（詳細の中の数の代わり）。</summary>
    public const string StatusNotReady = "—（まだ準備ができていません）";

    /// <summary>いま使っている量（旧「torch 使用量」）。</summary>
    public const string StatusMemoryUsed = "いま使っている量";

    /// <summary>確保している量（旧「占有量」）。</summary>
    public const string StatusMemoryReserved = "確保している量";

    /// <summary>必要な部品が足りない（はじめの準備からやり直す）。</summary>
    public const string AcquisitionRestart = "必要な部品が足りないので、はじめの準備からやり直します。";

    /// <summary>まだ準備が終わっていない（主画面の側の 1 行）。</summary>
    public const string NotPreparedYet = "まだ準備が終わっていません。";

    /// <summary>記録がまだ無い（〔ログを開く〕の空振り）。</summary>
    public const string NoLogYet = "まだ記録がありません。";

    /// <summary>動かすための一式がまだ入っていない（GPU の検分・torch の検分の断り）。</summary>
    public const string RuntimeMissingPlain = "動かすための一式がまだ入っていません。";

    /// <summary>動かし方を変える口への案内（門と勧めの 1 手）。</summary>
    public const string SwitchInSettings = "設定の「詳細」で動かし方を変えてください";

    /// <summary>はじめの準備をやり直して動かし方を変える口への案内。</summary>
    public const string SwitchInFirstRun = "はじめの準備をやり直して動かし方を変えてください";

    // ===================== 詳しい状態＝いま動いている場所（`v2-spec.md` §2-2 の 2）=========

    /// <summary>
    /// GPU で動いているが製品名が読めない回（<c>cuda:0</c> の綴りは<b>出さない</b>＝
    /// `v2-copy.md` §1-2 の 40 行目・`v2-spec.md` §2-2 の 2）。
    /// </summary>
    public const string StatusDeviceGpu = "GPU";

    /// <summary>CPU で動いている回（設定の側と同じ 1 行を綴る＝同じ事実に 2 つの名を置かない）。</summary>
    public const string StatusDeviceCpu = "CPU（GPU を使いません）";

    /// <summary>使うグラフィックスが決まっていない回（詳細の中）。</summary>
    public const string StatusGpuUnselected = "未選択";

    // ===================== 起動のときの告知（画面の側・`v2-copy.md` §3-2 E-06）===========
    //
    // **画面に出す文とログに落とす文を分ける**（`v2-copy.md` §1-8 の `VariantGate.cs:102-165`）。
    // ここに在るのは画面の半分だけで、工学の綴り（検分・実行系・裁定の番号）は
    // `GateDecision.Trail` に残り、記録の檔にだけ落ちる。

    /// <summary>動かすための一式が無くてグラフィックスを確かめられなかった（止めずに伝える）。</summary>
    public const string GateProbeUnavailable =
        "このパソコンのグラフィックスを確かめられませんでした。動かすための一式が読めませんでした。"
        + "そのまま始めますが、うまく動かないときは" + SwitchInSettings + "。";

    /// <summary>確かめる手は撃てたが答えが読めなかった（止めずに伝える）。</summary>
    public const string GateProbeUnreadable =
        "このパソコンのグラフィックスを確かめられませんでした。"
        + "グラフィックスドライバか、動かすための一式が読めませんでした。"
        + "そのまま始めますが、うまく動かないときは" + SwitchInSettings + "。";

    /// <summary>まだ動作を確かめていないドライバの帯（前半＝ドライバの版の数字を挟む）。</summary>
    public const string GateUnmeasuredDriverHead = "ドライバ ";

    /// <summary>同・後半（ドライバの版の数字は残す＝憲章 §6-2）。</summary>
    public const string GateUnmeasuredDriverTail =
        " は、まだ動作を確かめていない版です。読み上げできますが、うまく動かないときは"
        + SwitchInSettings + "。";

    // ===================== はじめの準備（FirstRunViewModel）=====================

    /// <summary>段 3 の詳細＝起こしてみて動くか見ている間（`v2-copy.md` §1-8 の :1301-1324）。</summary>
    public const string WizardVerifyingRun = "動くか確かめています…";

    /// <summary>
    /// <b>声を読み込んでいる間の 1 行</b>の前半（決裁 135 ⑴＝v2.0.1・言い換えは決裁 137 ⒝）。
    /// <para>
    /// 取得の直後の 1 回目だけ、声の読み込みが実測（RTX 機・段 H 射 2）で 120 秒では終わらず、
    /// 次の起動は 36.62 秒・その次は 12 秒だった。待っている間は「止まりました。」ではなく
    /// <b>まだ働いていること</b>を名乗る。
    /// </para>
    /// <para>
    /// <b>v2.0.1（2）で言い換えた</b>（決裁 136 ⒝・137 ⒝）＝⑴ <b>経過秒を挟む</b>
    /// （1 秒ごとに動く＝決裁 137 の測り方 ⑶）⑵ <b>なぜ待つのかを言う</b>
    /// （パソコンの安全機能が新しいファイルを確認している）。組むのは純関数
    /// <see cref="FirstRunViewModel.LoadingVoicesLine"/> 1 箇所だけである。
    /// </para>
    /// </summary>
    public const string WizardLoadingVoicesHead = "声を読み込んでいます（";

    /// <summary>同・後半（秒の数を挟んだ後ろ）。</summary>
    public const string WizardLoadingVoicesTail =
        " 秒）… 初めてのときは、パソコンの安全機能が新しいファイルを確認するので数分かかります。";

    /// <summary>
    /// <b>新しいファイルを確認している段の 1 行</b>の前半（決裁 136 ⒜・137 ⒜・v2.0.1（2））。
    /// <para>
    /// 組むのは純関数 <see cref="FirstRunViewModel.WarmupPhaseLine"/> 1 箇所だけ＝
    /// 「新しいファイルを確認しています（1,234 / 25,300）」。
    /// <b>この数は「目に見えて動く物」である</b>（決裁 137 の測り方 ⑶）＝
    /// 1 行が 5 秒を越えて変わらない回でも、この数が動いていれば固まってはいない。
    /// </para>
    /// </summary>
    public const string WizardWarmupHead = "新しいファイルを確認しています（";

    /// <summary>同・数と数の間（<c>1,234 / 25,300</c> の区切り）。</summary>
    public const string WizardWarmupSeparator = " / ";

    /// <summary>同・後半。</summary>
    public const string WizardWarmupTail = "）";

    /// <summary>
    /// <b>働いている段に添える経過秒</b>の区切り（決裁 137 ⒜の是正・検分）。
    /// <para>
    /// <b>なぜ要るか</b>＝檔の数だけでは、<b>1 つの檔が大きい間</b>は何も動かない
    /// （モデルの <c>model.safetensors</c> は 3 GB 余りで、その 1 檔の初回走査だけで数十秒に達する）。
    /// 檔の数が <c>25,299 / 25,300</c> で止まっている間も、この秒は 1 秒ごとに動く＝
    /// 決裁 137 の測り方 ⑶ の「<b>目に見えて動く物</b>」を<b>常に</b>切らさないための錠である。
    /// </para>
    /// </summary>
    public const string WizardSecondsJoin = "・";

    /// <summary>同・秒の後ろ（括弧の中に収まる＝「（1,234 / 25,300・63 秒）」）。</summary>
    public const string WizardSecondsTail = " 秒";

    /// <summary>
    /// <b>モデルを落としている間の 1 行</b>の前半（決裁 137 ⒜の是正・検分）。
    /// <para>
    /// この段は数 GB を数分かけて落とすので、秒を添えないと 1 行も数も動かない回がある
    /// （バーは <c>overall_downloaded</c> から動くが、遅い回線では 1 % に 5 秒以上かかる）。
    /// </para>
    /// </summary>
    public const string WizardModelsHead = "声のデータをダウンロードしています（";

    /// <summary>同・後半。</summary>
    public const string WizardModelsTail = " 秒）";

    /// <summary>声のデータがもう揃っていて、壊れていないかだけを見ている間の前半（落としていないので、そう言わない）。</summary>
    public const string WizardModelsCheckHead = "声のデータを確かめています（";

    /// <summary>
    /// <b>起こしている間の 1 行</b>の前半（決裁 137 ⒝の是正・検分）。
    /// <para>
    /// 口が開くまでの間（python.exe の起動と読み込みの始まり）は
    /// <see cref="WizardVerifyingRun"/> のまま 1 行も動かなかった＝実測で 12 秒以上ある。
    /// 口が開いた後は <see cref="WizardLoadingVoicesHead"/> の 1 行に替わるが、
    /// <b>秒はそのまま数え続ける</b>（刻みを止めて始め直さない）。
    /// </para>
    /// </summary>
    public const string WizardStartingHead = "起動しています（";

    /// <summary>同・後半。</summary>
    public const string WizardStartingTail = " 秒）…";

    /// <summary>数え上げている間の前半（総数がまだ判らない＝見つかった数だけを出す）。</summary>
    public const string WizardWarmupCountingHead = "新しいファイルを数えています（";

    /// <summary>同・後半。</summary>
    public const string WizardWarmupCountingTail = "）";

    /// <summary>落とす量が判らない回（推測の数字を出さない・詳しい字は記録へ）。</summary>
    public const string WizardSizeUnknown = "必要な大きさが分かりませんでした。";

    /// <summary>内訳の 1 つ目＝動かすための一式（畳みの中・実数は `GiB` のまま）。</summary>
    public const string WizardSizeRuntime = "動かすための一式 ";

    /// <summary>内訳の 2 つ目＝声のデータ。</summary>
    public const string WizardSizeModels = "・声のデータ ";

    /// <summary>内訳の 3 つ目＝Microsoft の部品（要る機体だけ）。</summary>
    public const string WizardSizeVcRedist = "・Microsoft の部品 ";

    // ===================== 声の名付けと元にする音声（VoiceNameValidator）===============

    /// <summary>名前が空。</summary>
    public const string VoiceNameRequired = "声の名前を入れてください。";

    /// <summary>名前が長すぎる（前半＝上限の数を挟む）。</summary>
    public const string VoiceNameTooLongHead = "名前が長すぎます（上限 ";

    /// <summary>同・後半。</summary>
    public const string VoiceNameTooLongTail = " 字）。";

    /// <summary>名前に制御文字。</summary>
    public const string VoiceNameControlChar = "名前に制御文字は使えません。";

    /// <summary>取ってある名（「◯」に続けて綴る）。</summary>
    public const string VoiceNameReservedTail = "」は、はじめから在る声の名前なので使えません。";

    /// <summary>同じ名前が既にある。</summary>
    public const string VoiceNameTaken = "その名前の声は既にあります。";

    /// <summary>元にする音声ファイルを選んでいない。</summary>
    public const string VoiceSourceRequired = "元にする音声ファイルを選んでください。";

    /// <summary>受けられない形式（前半＝受ける拡張子の列を挟む）。</summary>
    public const string VoiceSourceUnsupportedHead = "この形式は元にする音声ファイルには使えません（";

    /// <summary>同・後半。</summary>
    public const string VoiceSourceUnsupportedTail = "）。";

    /// <summary>元にする音声が短め（止めない＝注意だけ）。</summary>
    public const string VoiceSourceShortHead = "元にする音声が短めです（";

    /// <summary>同・長め。</summary>
    public const string VoiceSourceLongHead = "元にする音声が長めです（";

    /// <summary>同・後半（推奨の秒数を挟む）。</summary>
    public const string VoiceSourceLengthTail = " 秒くらいがよく合います。";

    /// <summary>下ごしらえを片づけられなかったので消せなかった（`v2-copy.md` §1-4 の語彙）。</summary>
    public const string VoicesLatentDetachFailed =
        "この声の下ごしらえを片づけられなかったので、消せませんでした。";

    /// <summary>同・時間内に返らなかった回。</summary>
    public const string VoicesLatentDetachTimedOut =
        "この声の下ごしらえを片づける手が、時間内に終わりませんでした。";

    // ============ ほかのアプリから受け取った声（裁定 160・v2.0.7）============
    //
    // 本体（読み分けちゃん2）などのアプリが渡してきた参照ボイスを、このアプリが
    // 話者にする（契約 ⑷ 4-5）。利用者は何も押していないので、**起きたことを 1 行で告げる**。

    /// <summary>渡してきたアプリの名が判らない・名乗りが読めないときの呼び方。</summary>
    public const string VoiceIntakeAppUnknown = "ほかのアプリ";

    /// <summary>
    /// 本体の呼び名（名乗りは <c>VoiceInbox.HontaiClientId</c> で、画面にはこちらを出す）。
    /// </summary>
    public const string VoiceIntakeHontaiName = "読み分けちゃん2";

    /// <summary>受け取れた 1 行の前半（アプリの名の後ろに継ぐ）。</summary>
    public const string VoiceIntakeReceivedHead = " から声「";

    /// <summary>同・後半。</summary>
    public const string VoiceIntakeReceivedTail = "」を受け取りました。";

    /// <summary>受け取れなかった 1 行の後半（理由 1 行を挟む）。</summary>
    public const string VoiceIntakeFailedHead = "」を受け取れませんでした（";

    /// <summary>同・閉じ。</summary>
    public const string VoiceIntakeFailedTail = "）。";

    /// <summary>音声ファイルが見当たらなかった回の理由 1 行。</summary>
    public const string VoiceIntakeNoAudio = "音声ファイルが見当たりませんでした。";

    /// <summary>理由が 1 字も読めなかったときの理由 1 行。</summary>
    public const string VoiceIntakeUnknownReason = "理由が分かりませんでした。";

    /// <summary>
    /// キャプションの前置きの閉じ（前に渡してきたアプリの名が入る＝
    /// 「［読み分けちゃん2 から］」）。<b>どのアプリから来たかを台帳に残すのはここだけ</b>。
    /// </summary>
    public const string VoiceIntakeNoteTail = " から］";

    // ===================== 〔報告用のログを保存〕（`v2-copy.md` §8）=====================

    /// <summary>まとめ終わった 1 行（後ろに檔の路を継ぐ）。</summary>
    public const string AboutReportSaved = "記録をまとめました。";

    /// <summary>まとめられなかった回。</summary>
    public const string AboutReportSaveFailed = "記録をまとめられませんでした。";

    // ============ スマート アプリ コントロール（`decisions.md` 140・145〜147・v2.0.3）============

    // **語は「スマート アプリ コントロール」で綴る**（`decisions.md` 147・司令官の逐語
    // 「SAC という語句ではなくスマートアプリコントロールと本来の語句で表現する。」）＝
    // 利用者が設定の画面で探す札そのものがこの語である（間の空白も Windows の表記のまま）。
    // **利用者の目に入る面では「SAC」とも「Smart App Control」とも書かない**＝この節の文字列・
    // `Views/*.xaml` の可視属性・着地頁・`docs/guide.md`・リリース文の 5 面がその範囲で、
    // 錠は `WordLintTests` の `HiddenUserFacing` が持つ。
    // **識別子と内輪の帳面は据え置き**（`SmartAppControl.cs`・`SmartAppControlNotice`・
    // この註・`Markers` の英字＝英語の機体の OS の文を見分ける標識）＝1 文字も替えない。
    //
    // **「読み込めないことがあります」と書く**（`decisions.md` 145／146）＝決定実験で、
    // **同一の未署名ハッシュが同じ起動セッションの中で block → allow に反転した**（原因は
    // ISG＝クラウドの評判の揺れ）。有効な機体でも評判が許可へ振れている間は読み込めて鳴る＝
    // 「読み込め<b>ません</b>」は事実でない。1 巡目の言い切り（裁定 143 の読み）は**この条で退いた**。
    //
    // **切れとは言わない**（所有者の規則＝防護の設定を決めるのは利用者）＝
    // ここに並ぶ文が言うのは ⑴ 事実 ⑵ その結果できないこと ⑶ 設定の在り処、の 3 つだけである。
    //
    // **可逆性には触れない**（`decisions.md` 142・司令官の補足の逐語「最近の Windows アップデートで
    // 戻せるようになっている。」）＝1 巡目のこの節は「一度無効にすると Windows を入れ直すまで
    // 戻せません」と書いていた。**それは誤りである**（裁定 140／141 の下書きから入った）。
    // オンにできるのか・できないのかは Windows の版で変わるので、**こちらは 1 文字も言わない**。
    //
    // **Windows の道順は「→」で綴る**（是正・検分 low 5）＝`docs/guide.md`（§1・§7・§9 ほか）と
    // `site/index.html` が前からこの矢印なので、画面の文だけ「›」だと同じ道が 2 通りに見える。
    // 製品の中で「›」を使っている利用者向けの文字列は 1 つも無い（註だけ）＝こちらを揃える。

    /// <summary>設定 › 詳細に 1 行だけ出す状態（有効）。</summary>
    public const string SmartAppControlStatusOn = "スマート アプリ コントロール: 有効";

    /// <summary>同・評価中（Windows が有効にするか見極めている途中）。</summary>
    public const string SmartAppControlStatusEvaluation = "スマート アプリ コントロール: 評価中";

    /// <summary>
    /// 設定 → 詳細のその 1 行に添える註（<b>有効な機体</b>）。
    /// <para>
    /// <b>「ことがあります」と言う</b>（`decisions.md` 145／146）＝有効な機体でも、評判が許可へ
    /// 振れている間は部品が読み込めて鳴る（決定実験で同一ハッシュの block → allow を実測した）。
    /// 1 巡目の言い切り（是正・検分 low 6＝裁定 143 の読み）は、この 2 条で退いた＝
    /// 着地頁「読み込めないことがあり、動かないことがあります」と<b>同じ強さ</b>に揃える。
    /// </para>
    /// </summary>
    public const string SmartAppControlStatusNoteOn =
        "有効なパソコンでは、このアプリが使う部品を読み込めないことがあります。"
        + "読み込めないと、読み上げできません。";

    /// <summary>
    /// 同・評価中（Windows がまだ有効にするか決めていない＝
    /// 止まると決まっていない機体に、止まると言い切らない）。
    /// </summary>
    public const string SmartAppControlStatusNoteEvaluation =
        "有効になると、このアプリが使う部品を読み込めないことがあります。";

    /// <summary>
    /// <b>はじめの準備の「これからすること」に出す告知</b>（有効な機体だけ・
    /// ダウンロードが始まる<b>前</b>＝憲章 原則 3 の正直さ）。
    /// </summary>
    public const string SmartAppControlWizardNotice =
        "このパソコンでは Windows のスマート アプリ コントロールが有効です。"
        + "このままダウンロードしても、このアプリが使う部品を読み込めないことがあります。"
        + "読み込めないと、読み上げできません。"
        + "スマート アプリ コントロールの設定は、Windows セキュリティ → アプリとブラウザー コントロール → "
        + "スマート アプリ コントロール にあります。";

    /// <summary>帯の ⑴ 何が起きたか（<b>生の ImportError は帯に出さない</b>＝記録へ落とす）。</summary>
    public const string SmartAppControlFailedWhat = "読み上げに必要な部品が読み込めませんでした。";

    /// <summary>
    /// 帯の ⑵ なぜか（止められた檔の名は<b>例として</b>出す＝これが無いと
    /// Windows セキュリティの通知と目の前の帯が同じ事件だと判らない）。
    /// <para>
    /// <b>ここは「ことがあります」にしない</b>＝この文が出るのは<b>現に止められた後</b>で、
    /// 起きた事の報告だからである（`decisions.md` 145 が直させたのは<b>押す前の告知</b>のほう）。
    /// </para>
    /// </summary>
    public const string SmartAppControlFailedWhy =
        "このパソコンのスマート アプリ コントロールが、"
        + "初回にダウンロードした部品（例＝_spline.cp312-win_amd64.pyd）を止めました。"
        + "スマート アプリ コントロールの設定は、Windows セキュリティ → アプリとブラウザー コントロール → "
        + "スマート アプリ コントロール にあります。";

    /// <summary>
    /// 同・CPU（高速）で動かしている回（止められるのは同梱の読み上げの実行ファイルなので、
    /// 「初回にダウンロードした部品」も上の例の檔名も当たらない）。
    /// </summary>
    public const string SmartAppControlFailedWhyCpuFast =
        "このパソコンのスマート アプリ コントロールが、"
        + "このアプリが使う部品（例＝irodori-cpu.exe）を止めました。"
        + "スマート アプリ コントロールの設定は、Windows セキュリティ → アプリとブラウザー コントロール → "
        + "スマート アプリ コントロール にあります。";

    /// <summary>帯の ⑶ 次の 1 手（押すと Windows の設定が開く）。</summary>
    public const string SmartAppControlOpenSettingsButton = "設定を開く";
}

using System;
using System.Globalization;
using IrodoriTtsYwk.Launcher.Contracts;
using IrodoriTtsYwk.Launcher.Services.Security;
using IrodoriTtsYwk.Launcher.Services.Server;

namespace IrodoriTtsYwk.Launcher.ViewModels;

/// <summary>状態の帯の丸の色（色そのものは XAML の Style が持つ）。</summary>
public enum BandSeverity
{
    /// <summary>灰＝準備中・止まっている（失敗ではない）。</summary>
    Neutral,

    /// <summary>緑＝使える。</summary>
    Ok,

    /// <summary>赤＝止まりました。</summary>
    Bad,
}

/// <summary>
/// 帯に出す「次の 1 手」の種類（<b>釦の中身は窓が決める</b>＝ここは何をするかの名前だけ持つ）。
/// </summary>
public enum BandActionKind
{
    /// <summary>1 手を出さない。</summary>
    None,

    /// <summary>もう一度動かす（<c>StartCommand</c>）。</summary>
    Start,

    /// <summary>いったん止めて、動かし直す（<c>StopCommand</c> → <c>StartCommand</c>）。</summary>
    Restart,

    /// <summary>はじめの準備（ウィザードを開く＝窓が要る仕事）。</summary>
    FirstRun,

    /// <summary>
    /// 動かすための一式を<b>入れ直す</b>（<c>RebuildRuntimeCommand</c>）。
    /// 札は <see cref="UiStrings.StatusRebuildButton"/> の 1 箇所だけが綴る（是正・段 C の検分）＝
    /// `v2-copy.md` §1-2 の 88 行目と §3-2 E-04 が正で、`v2-spec.md` §2-2 の
    /// 「新しくする」は copy に揃える（同じ操作に 2 つの名を出さない）。
    /// </summary>
    RebuildRuntime,

    /// <summary>設定の詳細を開く（設定のタブへ移り、畳みを開く）。</summary>
    OpenSettings,

    /// <summary>「使う GPU」の一覧を開く（主窓の帯の中・v2.2.1）。</summary>
    PickGpu,

    /// <summary>ログを開く（在り処ごと開く）。</summary>
    OpenLog,

    /// <summary>NVIDIA のドライバ更新ページを開く。</summary>
    OpenDriverPage,

    /// <summary>使い方（困ったときは）を開く。</summary>
    OpenGuide,

    /// <summary>
    /// Windows の設定の<b>スマート アプリ コントロール</b>の頁を開く
    /// （<c>decisions.md</c> 140・v2.0.2）。<b>切る操作はこちらではしない</b>＝
    /// 連れて行くだけで、決めるのは利用者である。
    /// </summary>
    OpenSmartAppControl,

    /// <summary>休止からの再開（両対応版・2026-12-24）＝1 押しで読み上げの用意を始める。</summary>
    Wake,
}

/// <summary>
/// 帯が文を組むのに要る事実（<b>内部の 1 行から掻き回して取らない</b>＝
/// 判っている側が渡す。判らない欄は null のままでよく、そのときは文から括弧ごと落ちる）。
/// </summary>
/// <param name="RuntimeLoaded"><c>/ywk/status.runtime.loaded</c>（声を読み終えたか）。</param>
/// <param name="UserStopped">利用者が止めた（＝開いた直後の「まだ起こしていない」と区別する）。</param>
/// <param name="AutoStartDisabled">
/// <c>autoStartServer:false</c> を明示している機体（<b>誰も起こさない</b>＝待っていても始まらない）。
/// <b>この 1 行が無いと、釦を消した機体で行き止まりになる</b>（`v2-spec.md` §2-5 末尾）。
/// </param>
/// <param name="DriverVersion">読めたグラフィックスドライバの版（例＝<c>537.58</c>）。</param>
/// <param name="Variant">いまの動かし方（台帳の綴り）。</param>
/// <param name="AlternativeVariant">切り替えれば動く動かし方（無ければ null）。</param>
/// <param name="GpuName">設定に覚えてあるグラフィックスの名前。</param>
/// <param name="MissingModelCount">足りない声のデータの数（判らなければ null）。</param>
/// <param name="ExitCode">
/// 落ちた子プロセスの終了コード（D6 の ⑵ に差す<b>唯一の手がかり</b>＝利用者が報告に書ける数。
/// 判らない回は null＝括弧ごと落とす）。
/// </param>
/// <param name="RebuildRuntimeLine">
/// <b>台帳が動いた回の 1 行</b>（`v2-spec.md` §2-1a の <b>E1</b>＝
/// <c>RuntimeStamp.Compare</c> が <c>LedgerChanged</c> を返した回・合っていれば null）。
/// <b>これが帯に載らないと憲章 §4-24（v2.0 の必須要件）が起きない</b>＝上書き更新した機体は
/// 古い一式のままでも起こせてしまうので、帯は緑の「使えます」のまま止まり、
/// 差分の取り直しへの導線が 詳しい状態 の畳みの中にしか無くなる（是正・段 G・high 1）。
/// </param>
/// <param name="FirstRunPending">
/// <b>はじめの準備が最後まで済んでいない</b>（<c>MainViewModel.NeedsFirstRun</c> ないし
/// <c>NeedsAcquisition</c>）。<b>これが無いと行き止まりになる</b>（是正・段 G・high 7）＝
/// ウィザードを閉じた機体はサーバを起こさないので <see cref="ServerState.Stopped"/> のまま、
/// 帯が「準備しています…」と<b>嘘をついたまま釦を 1 つも出さない</b>。
/// </param>
/// <param name="ElapsedSeconds">
/// <b>準備を待っている秒</b>（決裁 137 ⒞・v2.0.1（2）＝判らない回は null＝括弧ごと落とす）。
/// <b>ここは数を受け取るだけで、数えない</b>（帯の文は純関数のまま）＝刻むのは
/// <see cref="StatusViewModel"/> が持つ <see cref="ElapsedTicker"/> である。
/// </param>
/// <param name="SmartAppControlBlocked">
/// <b>Smart App Control が部品を止めた</b>（<c>decisions.md</c> 140・v2.0.2）。
/// <b>どの状態より先に効く</b>＝サーバが「使えます」のまま射だけが止められる形があるので
/// （参照ボイスを選んだ 1 射で初めて <c>scipy</c> の拡張が読まれる）、
/// <see cref="ServerState"/> では見分けられない。渡すのは判っている側
/// （<see cref="StatusViewModel.ApplySmartAppControlBlock"/>）である。
/// <b>効くのは立っている間だけ</b>（是正・検分 medium 8）＝
/// <see cref="ServerState.Ready"/>／<see cref="ServerState.Warming"/> 以外の回は見ない。
/// これが無いと、1 度止められた後の帯が<b>止まった回も落ちた回も同じ 1 行に塗り潰され</b>、
/// 〔もう一度動かす〕が主窓から消え、次に起きた別の失敗（裁定 83 の 0xC0000005 など）を
/// 利用者が 1 度も知らされなくなる（憲章 原則 6）。
/// </param>
/// <param name="SmartAppControl">
/// <b>この機体の Smart App Control の状態</b>（是正・検分 high 1）＝
/// 日本語でも英語でもない機体では、止められた 1 行に載る OS の文がその言語で返るので
/// 標識で見分けられない。有効／評価中の機体に限り
/// 「<c>DLL load failed</c>」を含む 1 行も畳む（<see cref="SmartAppControlNotice.Blocked"/>）。
/// </param>
/// <param name="SwitchingWithCpu">進んでいる切り替えの元か行き先が CPU か（「GPU を切り替えています」と言わない）。</param>
/// <param name="OfferRadeonSafeMode">速い動かし方で起こす形で、「安全な動かし方」へ戻す手がまだ残っているか。</param>
public sealed record BandContext(
    bool RuntimeLoaded = false,
    bool UserStopped = false,
    bool AutoStartDisabled = false,
    bool HeldAfterFailure = false,
    string? DriverVersion = null,
    string? Variant = null,
    string? AlternativeVariant = null,
    string? GpuName = null,
    int? MissingModelCount = null,
    int? ExitCode = null,
    string? RebuildRuntimeLine = null,
    bool FirstRunPending = false,
    int? ElapsedSeconds = null,
    bool SmartAppControlBlocked = false,
    SmartAppControlState SmartAppControl = SmartAppControlState.Off,
    string? ControlState = null,
    bool Resuming = false,
    bool AudioBroken = false,
    bool SwitchingWithCpu = false,
    bool OfferRadeonSafeMode = false);

/// <summary>帯の 1 行（丸・ひとこと・理由 1 行・1 手）。</summary>
/// <param name="Severity">丸の色。</param>
/// <param name="Headline">名乗る語（<b>3 語だけ</b>）。</param>
/// <param name="Reason">⑴ 何が起きたか ＋ ⑵ なぜか を 1 行に畳んだ物（ふだんは null）。</param>
/// <param name="ActionLabel">⑶ 次にやること（釦の札・出せる手が無ければ null）。</param>
/// <param name="Action">その 1 手の種類。</param>
public sealed record BandLine(
    BandSeverity Severity,
    string Headline,
    string? Reason,
    string? ActionLabel,
    BandActionKind Action);

/// <summary>
/// 状態の帯の文を組む<b>純関数</b>（`v2-spec.md` §2-1・§2-1a・§2-1b）。
/// <para>
/// <b>名乗るのは 3 語だけ</b>＝準備しています…／使えます／止まりました。内部の
/// <see cref="ServerState"/> の 6 値は 1 つも触らない（<see cref="StatusViewModel.StateLabel"/> は
/// 6 語のまま <c>MainStateText</c> に残る＝無人検分の錨）。
/// </para>
/// <para>
/// <b>失敗の 1 行は 3 部品で言い直す</b>（憲章 原則 6）＝⑴ 何が起きたか（利用者の言葉）
/// ⑵ なぜか（1 行・技術語つきでよい）⑶ 次にやること（1 つだけ）。<b>⑶ の無い文が出る道は 1 本も無い</b>
/// ＝見分けがつかない 1 行は必ず〔ログを開く〕へ落ちる。
/// </para>
/// <para>
/// <b>見分けは前方一致と定数だけで行う</b>（`v2-spec.md` §2-1b）＝正規表現で本文を掻き回さない。
/// ここに置いた標識は、内部の 1 行を実際に綴っている所（<see cref="ServerBindFailure.Message"/>・
/// <see cref="ServerExitCodes.Describe"/>・<c>VariantRecommendation.StartRefusalReason</c>・
/// <c>VariantGate.Decide</c>・<c>GpuResolver.NotFoundMessage</c>・
/// <c>GpuEnumerator.StartStalledMessage</c>）の綴りの写しであり、<b>試験は写しではなく本物に
/// 組ませた 1 行を通す</b>ので、向こうの綴りが変われば試験が落ちる。
/// </para>
/// <para>
/// <b>ログへ落とす文は従来のまま</b>＝画面用と記録用を分ける。ここは読むだけで、元の理由は捨てない。
/// </para>
/// </summary>
public static class BandText
{
    /// <summary>準備しています…（灰）。</summary>
    public const string Preparing = "準備しています…";

    /// <summary>準備しています…（秒を挟む前半＝決裁 137 ⒞）。</summary>
    public const string PreparingSecondsHead = "準備しています…（";

    /// <summary>同・後半。</summary>
    public const string PreparingSecondsTail = " 秒）";

    /// <summary>
    /// 声を読み込んでいる間の<b>理由の 1 行</b>（決裁 136 ⒝・137 ⒝・v2.0.1（2））。
    /// <para>
    /// <b>2 行を一緒に書き直した</b>＝v2.0.1（1）の記帳（`v2-plan.md` 段 H）は、帯の
    /// 「初回は 1〜2 分かかります」と、同じ待ちのウィザードの「数分かかることがあります」が
    /// 食い違ったまま据え置かれていた。決裁 136 が原因を<b>パソコンの安全機能の初回確認</b>と
    /// 名指したので、<b>両方ともその事実を言う</b>1 行に揃えた
    /// （ウィザード側＝<see cref="UiStrings.WizardLoadingVoicesHead"/>）。
    /// </para>
    /// <para>
    /// <b>名乗り（ひとこと）は「準備しています…」のまま</b>＝3 語は増やさない。
    /// この 1 行は理由の行に載り、<b>1 手は出さない</b>（失敗ではない）。
    /// </para>
    /// </summary>
    public const string PreparingVoicesWhy =
        "声を読み込んでいます。初めてのときは、パソコンの安全機能が新しいファイルを確認するので数分かかります。";

    /// <summary>
    /// 名乗りに<b>待っている秒</b>を挟む（<b>純関数</b>・決裁 137 ⒞）＝
    /// 「準備しています…（12 秒）」。<paramref name="seconds"/> が null／負なら
    /// <see cref="Preparing"/> のまま（<b>推測の数を出さない</b>）。
    /// </summary>
    public static string PreparingWith(int? seconds) =>
        seconds is int value && value >= 0
            ? PreparingSecondsHead + value.ToString(CultureInfo.InvariantCulture) + PreparingSecondsTail
            : Preparing;

    /// <summary>発話待機中（緑・旧「使えます」＝司令官の指示 2026-09-13）。</summary>
    // ---- 休止と再開・GPU の切り替え（両対応版・司令官の裁定 2026-12-24） ----
    // 言葉は「休止」「再開」（詳しく書く所は「休止（VRAM を解放）」「再開（VRAM を確保）」）。

    // 並び（司令官の裁定 2026-12-24 夜）＝使えます／休止の処理中…（経過 N 秒）／休止中／再開の準備中…（経過 N 秒）。
    // 「休止しています…」と「休止中」は近すぎて見分けにくい（Astra の初見検分）ので、向かっている間は
    // 「処理中」と言う。

    /// <summary>休止へ向かっている間（数秒）。秒は <see cref="WithSeconds"/> が添える。</summary>
    public const string Suspending = "休止の処理中…";

    /// <summary>休止中。</summary>
    public const string Sleeping = "休止中";

    /// <summary>
    /// 休止中の理由 1 行（休止中ずっと出る）＝何が起きていて、読み上げがどうなり、戻すのにどれだけ掛かるか。
    /// <b>読み分けちゃん2 を使っていない人にも当てはまる字</b>にする（「使っているときは」を前に置く）。
    /// 「解放しました」とは言い切らない＝休止中と答えた瞬間に返り切っているかは測っていない。
    /// </summary>
    public const string SleepingWhy =
        "GPU のメモリを空けています。読み分けちゃん2 で使っているときは、十数秒ほどで代わりの声に切り替わります。"
        + "再開には 30 秒〜1 分かかります。";

    /// <summary>同・CPU で動かす回（空けるのは GPU ではない・待ちの秒は測っていないので言わない）。</summary>
    public const string SleepingWhyCpu =
        "パソコンのメモリを空けています。読み分けちゃん2 で使っているときは、十数秒ほどで代わりの声に切り替わります。"
        + "再開には少し時間がかかります。";

    /// <summary>再開の間の名乗り。</summary>
    public const string Resuming = "再開の準備中…";

    /// <summary>再開の間の理由 1 行（「初めてのとき…数分」は、初めての起動の文＝ここでは出さない）。</summary>
    public const string ResumingWhy = "声を読み込んでいます。再開には 30 秒〜1 分ほどかかります。";

    /// <summary>同・CPU で動かす回。</summary>
    public const string ResumingWhyCpu = "声を読み込んでいます。";

    /// <summary>GPU を切り替えている間。</summary>
    public const string Switching = "GPU を切り替えています…";

    /// <summary>同じく、行き先か元が CPU の回（GPU どうしの切り替えではない）。</summary>
    public const string SwitchingWithCpu = "動かし方を切り替えています…";

    /// <summary>準備の読み上げで出た音が、音ではなかった回の名乗り。</summary>
    public const string AudioBrokenHeadline = "この GPU では、声を正しく作れていません。";

    /// <summary>その理由と、次にする事。</summary>
    public const string AudioBrokenWhy =
        "準備のための読み上げで出た音が、無音か、こわれていました。この下の「使う GPU」で別の GPU に切り替えるか、"
        + "〔結果の知らせ方〕で知らせてください。";

    /// <summary>
    /// 同・速い動かし方の回に続ける 1 文。直るとは言い切らない（無音が速い動かし方のせいかは、確かめていない）。
    /// </summary>
    public const string AudioBrokenSafeMode =
        "「設定」→「詳細（上級者向け）」の「安全な動かし方にする」に✓を入れて〔適用〕を押し、アプリを開き直して試す事もできます。";

    /// <summary>同・CPU で動かしている回の名乗り（別の GPU を勧めても直らない）。</summary>
    public const string AudioBrokenHeadlineCpu = "声を正しく作れていません。";

    /// <summary>同・CPU の回の理由と、次にする事。</summary>
    public const string AudioBrokenWhyCpu =
        "準備のための読み上げで出た音が、無音か、こわれていました。設定の「詳細」で動かし方を変えてください。";

    /// <summary>その 1 手（CPU の回。GPU の回は <see cref="GpuReselectButton"/>）。</summary>
    public const string AudioBrokenAction = "設定を開く";

    // ---- 画面のドライバが止まった記録（司令官の指示 2026-12-30・Services/DisplayDriverWatch） ----

    /// <summary>黄色の知らせの名乗り。</summary>
    public const string DisplayDriverHeadline = "画面のドライバが一時止まった記録があります。";

    /// <summary>その理由と、次にする事（{0}＝回数・{1}＝最後の時刻）。</summary>
    private const string DisplayDriverWhyFormat =
        "Windows の記録に、画面のドライバが止まって復旧した跡が {0} 回あります（最後は {1}）。"
        + "この GPU での読み上げが元かもしれません。まず〔結果の知らせ方〕を押して、知らせてください。"
        + "画面が暗くなる事が続くときは、そのあとで「設定」→「詳細（上級者向け）」の「安全な動かし方にする」を試してください。";

    /// <summary>記録に残す 1 行（同上）。</summary>
    private const string DisplayDriverLogFormat = "画面のドライバが一時止まった記録があります（{0} 回・最後 {1}）。";

    /// <summary>知らせの理由の字（<b>純関数</b>・<paramref name="now"/>＝いまの時刻）。</summary>
    public static string DisplayDriverWhy(int count, DateTimeOffset last, DateTimeOffset now) =>
        FormatStops(DisplayDriverWhyFormat, count, last, now);

    /// <summary>記録に残す 1 行（<b>純関数</b>）。</summary>
    public static string DisplayDriverLogLine(int count, DateTimeOffset last, DateTimeOffset now) =>
        FormatStops(DisplayDriverLogFormat, count, last, now);

    /// <summary>数と時刻を差す。<b>今日でない時刻には月日を添える</b>＝開いたまま日をまたぐと、いつの事か判らない。</summary>
    private static string FormatStops(string format, int count, DateTimeOffset last, DateTimeOffset now)
    {
        var at = last.ToLocalTime();
        return string.Format(
            CultureInfo.InvariantCulture, format, count,
            at.ToString(at.Date == now.ToLocalTime().Date ? "HH:mm" : "M/d HH:mm", CultureInfo.InvariantCulture));
    }

    /// <summary>名乗りに経過の秒を添える（<c>休止の処理中…（経過 3 秒）</c>）。秒が無ければそのまま。</summary>
    public static string WithSeconds(string headline, int? seconds) =>
        seconds is int value && value >= 0
            ? headline + "（経過 " + value.ToString(CultureInfo.InvariantCulture) + PreparingSecondsTail
            : headline;

    /// <summary>使えます（緑）。司令官の裁定 2026-12-24 夜＝「発話待機中」から戻した。</summary>
    public const string Ready = "使えます";

    /// <summary>発話待機中（声を先に用意している間）。</summary>
    public const string ReadyWarming = "使えます（声を準備しています）";

    /// <summary>利用者が止めた（灰）。</summary>
    public const string StoppedByUser = "止まっています";

    /// <summary>
    /// はじめの準備が済んでいない（灰・E-01 の ⑴）。<b>綴りは A 群の ⑴ と同じ</b>＝
    /// 同じ事情に 2 通りの名乗りを出さない。
    /// </summary>
    public const string NotPreparedYet = "まだ準備が終わっていません。";

    /// <summary>同・⑵（E-01 の理由の行）。</summary>
    public const string NotPreparedYetWhy = "はじめの準備が最後まで済んでいません。";

    /// <summary>止まりました（赤）。</summary>
    public const string Failed = "止まりました。";

    /// <summary>
    /// 自動で起こさない設定の機体への導線（<b>行き止まりを作らない</b>＝`v2-spec.md` §2-5 末尾）。
    /// </summary>
    /// <remarks>
    /// <b>指す先は札そのもの</b>（是正・段 G・medium 11）＝この印は
    /// <c>SettingsAutoStartCheck</c> であって、<c>SettingsView.xaml</c> の**ふだんの設定**
    /// （畳みの外）に在る。「詳細 › 読み上げの動作」には〔いったん止める〕〔もう一度動かす〕
    /// 〔はじめの準備をやり直す〕の 3 釦しか無いので、そこを指すとこの 1 行が在る理由
    /// （行き止まりにしない）が丸ごと消える。
    /// </remarks>
    /// <summary>試作の板で前回起こせなかった回の 1 行（自動では起こさない理由と、次の手）。</summary>
    public const string HeldAfterFailureHint =
        "前回、この GPU（試作）では読み上げの用意ができませんでした。自動では始めません。"
        + "もう一度試すか、この下の「使う GPU」で別の GPU を選んでください。";

    /// <summary>同・確かめた世代の、確かめていない板（RX 7600 XT など）の回＝「試作」とは言わない。</summary>
    public const string HeldAfterFailureHintUnverified =
        "前回、この GPU では読み上げの用意ができませんでした。自動では始めません。"
        + "もう一度試すか、この下の「使う GPU」で別の GPU を選んでください。";

    /// <summary>同・速い動かし方の回に続ける 1 文（GPU が 1 枚の人にも、次の手が在るように）。</summary>
    public const string HeldAfterFailureSafeMode =
        "「設定」→「詳細（上級者向け）」の「安全な動かし方にする」に✓を入れて〔適用〕を押してから、もう一度試す事もできます。";

    /// <summary>前回起こせなかった回の 1 行を組む（<b>純関数</b>）。</summary>
    public static string HeldAfterFailureLine(string? variant, bool offerSafeMode) =>
        (RadeonGenerations.ForVariant(variant) is { Verified: true }
            ? HeldAfterFailureHintUnverified
            : HeldAfterFailureHint)
        + (offerSafeMode ? HeldAfterFailureSafeMode : null);

    /// <summary>選んである板が居ない回の釦（「使う GPU」の一覧を開く）。</summary>
    public const string GpuReselectButton = "使う GPU を選び直す";

    public const string AutoStartOffHint =
        "アプリを開いても自動で準備しない設定になっています。（設定 の「"
        + UiStrings.SettingsAutoStart + "」で変えられます）";

    /// <summary>連携の 1 行＝呼べる状態である。</summary>
    public const string HostAvailable = "読み分けちゃん2 から使えます";

    /// <summary>連携の 1 行＝この起動ではまだ 1 度も呼ばれていない。</summary>
    public const string HostIdle = "まだ読み分けちゃん2 から呼ばれていません";

    /// <summary>連携の 1 行＝いま読み上げに使われている（現在形）。</summary>
    public const string HostBusy = "いま読み分けちゃん2 の読み上げに使われています";

    /// <summary>NVIDIA のドライバ更新ページ（⑶ の行き先）。</summary>
    public const string DriverPageUrl = "https://www.nvidia.com/Download/index.aspx";

    // ---- 内部の 1 行の標識（綴りの出所は上の註のとおり・試験が本物と突き合わせる） ----

    private const string RuntimeMissingMarker = "変種「";
    private const string ModelsMissingMarker = "モデルがまだありません（不足＝";

    /// <summary>
    /// CPU（高速）の実行ファイルが無いので起こさなかった回の内部の 1 行（<b>逐語</b>＝綴るのは
    /// <see cref="MainViewModel.StartServerAsync"/>・見分けるのは下の <c>Explain</c>）。
    /// </summary>
    public const string CpuFastExeMissingReason =
        "CPU（高速）の実行ファイル（irodori-cpu.exe）が見つかりません。アプリを入れ直してください。";

    /// <summary>CPU が AVX2 を持たないので起こさなかった回の内部の 1 行（綴るのも見分けるのも同上）。</summary>
    public const string CpuFastNeedsAvx2Reason =
        "このパソコンの CPU は AVX2 に対応していないので、CPU（高速）は使えません。";

    /// <summary>
    /// 実行ファイルは在るのに起こせなかった回に、読み上げ側が綴る句（<c>server/ywk_cpu_backend.py</c>）。
    /// <c>runtime.error</c> で届くので「モデルの読込に失敗」の頭が付くが、声のデータの問題ではない。
    /// </summary>
    public const string CpuFastExeStartFailedMarker = "irodori-cpu could not be started";

    private const string GpuNotFoundMarker = " が見つかりません。設定で GPU を選び直してください。";
    private const string DriverRefusalMarker = "このドライバ（";
    private const string DriverRefusalNoAlternative = UiStrings.SwitchInFirstRun + "。";
    private const string GateCannotSeeMarker = "この機体で GPU を見られません（";
    private const string GateProbeFailedMarker = " GPU 検分ができませんでした（";
    private const string GateBelowMinimumMarker = " に届きません。";
    private const string PortInUseMarker = "このアプリのつなぎ口（";
    private const string LeftoverMarker = "）が残っていて、このアプリのつなぎ口（";
    private const string LiveOwnerMarker = "）が、いまこのアプリのつなぎ口（";
    private const string UncertainOwnerMarker = "）が、すでにこのアプリのつなぎ口（";
    private const string LeftoverPidMarker = "・pid ";
    private const string SpawnStalledMarker = "実行系を起こす段が ";
    private const string SpawnFailedMarker = "サーバのプロセスを起こせませんでした";
    private const string PythonFailedMarker = "python.exe を起こせませんでした（";
    private const string ReadyTimeoutMarker = " 秒で終わりませんでした。";
    private const string ExitPrecheckMarker = "起動前の検査で止まった";
    private const string ExitUpstreamMarker = "モデルの読み込みに失敗した。";
    private const string ExitAbnormalMarker = "サーバが異常終了した（終了コード ";
    private const string ExitCleanMarker = "サーバが終了した。";

    /// <summary>
    /// 帯の 1 行を組む（<b>純関数</b>）。
    /// </summary>
    /// <param name="state">状態機械のいまの値（6 値のまま渡す）。</param>
    /// <param name="internalReason">その状態に付いている内部の 1 行（<b>ログの綴りのまま</b>・null 可）。</param>
    /// <param name="ctx">文を組むのに要る事実（判らない欄は null のままでよい）。</param>
    public static BandLine For(ServerState state, string? internalReason, BandContext? ctx = null)
    {
        var facts = ctx ?? new BandContext();
        var onCpu = RuntimeVariants.IsCpu(facts.Variant);
        var reason = internalReason?.Trim();
        if (reason?.Length == 0)
        {
            reason = null;
        }

        // **Smart App Control はどの状態より先に出す**（`decisions.md` 140・v2.0.2）＝
        // ⑴ 止められたのは射だけで、サーバは「使えます」のまま立っていることがある
        // ⑵ 起こす途中で止められた回は Failed の理由にも標識が載る（下の Explain も同じ枝へ落ちる）。
        // どちらも、部品が読めない事実の方が先に要る 1 行である。
        //
        // **ただし ⑴ の札が効くのは立っている間だけ**（是正・検分 medium 8）＝射の失敗は
        // 状態機械から見えないので札で運ぶが、その札は次の起動まで下りない。止まった回・落ちた回も
        // この枝へ落ちていたころは、〔もう一度動かす〕が主窓から消え、別の失敗（裁定 83）が
        // 1 行も出なくなっていた。理由そのものに標識が載る ⑵ は、どの状態でも先のままでよい。
        var blockedWhileUp = facts.SmartAppControlBlocked
            && state is ServerState.Ready or ServerState.Warming;
        if (blockedWhileUp || SmartAppControlNotice.Blocked(reason, facts.SmartAppControl))
        {
            // 名乗る語は状態が決める（是正・検分 medium 4）＝立ったままの回に「止まりました。」は嘘。
            return SmartAppControlNotice.Band(state, facts.Variant);
        }

        // 応答が消えて降格した回は**赤にしない**（帯は「準備しています…」へ戻る＝§2-1a D3）。
        if (reason is not null
            && string.Equals(reason, ServerStateMachine.UnreachableReason, StringComparison.Ordinal))
        {
            // **ここも秒を添える**（決裁 137 ⒞の是正・検分）＝この枝は
            // <see cref="ServerState.Listening"/> のまま降格した回で、刻みは走っている。
            // 秒の無い <see cref="Preparing"/> を返していたころは、帯が組み直されても
            // 同じ 1 行になり、束縛が動かず「準備しています…」のまま何分でも止まって見えた。
            return new BandLine(
                BandSeverity.Neutral,
                PreparingWith(facts.ElapsedSeconds),
                "反応がなくなりました。 返事が返らなくなりました。",
                "いったん止めて、動かし直す",
                BandActionKind.Restart);
        }

        // **休止と切り替えは、子の状態より先に名乗る**（両対応版）＝その間、子は止まって起き直すので、
        // 子の状態だけを見ると「止まっています」「準備しています…」と、頼んだ事と違う字が出る。
        // 向かっている間は 1 手を出さない（処理中は押せない）。休止中は〔再開〕の 1 押しだけを出す。
        switch (facts.ControlState)
        {
            case Services.Control.ControlContract.StateSuspending:
                return new BandLine(
                    BandSeverity.Neutral, WithSeconds(Suspending, facts.ElapsedSeconds), null, null,
                    BandActionKind.None);

            case Services.Control.ControlContract.StateSwitching:
                return new BandLine(
                    BandSeverity.Neutral,
                    WithSeconds(facts.SwitchingWithCpu ? SwitchingWithCpu : Switching, facts.ElapsedSeconds), null, null,
                    BandActionKind.None);

            // 再開を押した直後＝子をまだ起こしていない数秒（GPU を数えている間）。ここが無いと、
            // 押した直後の帯が「止まっています」＋〔もう一度動かす〕に戻って見える。
            case Services.Control.ControlContract.StateLoading when state is ServerState.Stopped:
                return facts.Resuming
                    ? new BandLine(
                        BandSeverity.Neutral, WithSeconds(Resuming, facts.ElapsedSeconds),
                        onCpu ? ResumingWhyCpu : ResumingWhy, null,
                        BandActionKind.None)
                    : new BandLine(
                        BandSeverity.Neutral, PreparingWith(facts.ElapsedSeconds), null, null,
                        BandActionKind.None);

            case Services.Control.ControlContract.StateSleeping when state is ServerState.Stopped:
                return new BandLine(
                    BandSeverity.Neutral, Sleeping, onCpu ? SleepingWhyCpu : SleepingWhy,
                    onCpu ? UiStrings.WakeButtonCpu : UiStrings.WakeButton, BandActionKind.Wake);
        }

        if (state is ServerState.Failed)
        {
            return Explain(reason, facts);
        }

        // **準備の読み上げで出た音が、音ではなかった**（無音・数ではない値）＝例外は出ていないので、
        // 子は「使える」と名乗っている。そのまま緑にすると、コメントが全部無音で読まれる。
        // 試作の世代の Radeon で起き得る（他人の機体の報告＝計算が黙って 0 になる）。
        if (facts.AudioBroken && state is ServerState.Ready or ServerState.Warming && facts.AudioBroken)
        {
            return new BandLine(
                BandSeverity.Bad, onCpu ? AudioBrokenHeadlineCpu : AudioBrokenHeadline,
                onCpu ? AudioBrokenWhyCpu
                    : facts.OfferRadeonSafeMode ? AudioBrokenWhy + AudioBrokenSafeMode : AudioBrokenWhy,
                onCpu ? AudioBrokenAction : GpuReselectButton,
                onCpu ? BandActionKind.OpenSettings : BandActionKind.PickGpu);
        }

        // 再開の間は、初めての起動とは別の字で名乗る（声を読み込んでいる最中まで）。
        if (facts.Resuming && state is ServerState.Starting or ServerState.Listening && facts.Resuming)
        {
            return new BandLine(
                BandSeverity.Neutral, WithSeconds(Resuming, facts.ElapsedSeconds),
                        onCpu ? ResumingWhyCpu : ResumingWhy, null,
                BandActionKind.None);
        }

        return state switch
        {
            // E1＝台帳が動いた回（憲章 §4-24）＝**緑のまま**理由と 1 手を載せる（E 群は赤にしない）。
            ServerState.Ready when facts.RebuildRuntimeLine is not null => new BandLine(
                BandSeverity.Ok, Ready, facts.RebuildRuntimeLine,
                UiStrings.StatusRebuildButton, BandActionKind.RebuildRuntime),
            ServerState.Warming when facts.RebuildRuntimeLine is not null => new BandLine(
                BandSeverity.Ok, ReadyWarming, facts.RebuildRuntimeLine,
                UiStrings.StatusRebuildButton, BandActionKind.RebuildRuntime),
            ServerState.Ready => new BandLine(BandSeverity.Ok, Ready, null, null, BandActionKind.None),
            ServerState.Warming =>
                new BandLine(BandSeverity.Ok, ReadyWarming, null, null, BandActionKind.None),
            // 口は開いた＝ここから先が決裁 136 の 115 秒である。**秒は必ず動く**（137 ⒞）。
            ServerState.Listening => new BandLine(
                BandSeverity.Neutral,
                PreparingWith(facts.ElapsedSeconds),
                facts.RuntimeLoaded ? null : PreparingVoicesWhy,
                null,
                BandActionKind.None),
            // E-01＝**はじめの準備が終わっていない機体**（`v2-copy.md` §3-2 の E-01）。
            // ウィザードを閉じた回は誰もサーバを起こさないので Stopped のまま止まる＝
            // ここが無いと「準備しています…」＋釦なしの行き止まりになる（是正・段 G・high 7）。
            ServerState.Stopped when facts.FirstRunPending => new BandLine(
                BandSeverity.Neutral,
                NotPreparedYet,
                NotPreparedYetWhy,
                UiStrings.StatusAcquireButton,
                BandActionKind.FirstRun),
            // 試作の板で前回起こせなかった＝開いても自動では起こさず、押すのを待つ。
            ServerState.Stopped when facts.HeldAfterFailure && !facts.UserStopped => new BandLine(
                BandSeverity.Neutral,
                StoppedByUser,
                HeldAfterFailureLine(facts.Variant, facts.OfferRadeonSafeMode),
                UiStrings.BandTryAgainButton,
                BandActionKind.Start),
            ServerState.Stopped when facts.UserStopped || facts.AutoStartDisabled => new BandLine(
                BandSeverity.Neutral,
                StoppedByUser,
                facts.AutoStartDisabled && !facts.UserStopped ? AutoStartOffHint : null,
                UiStrings.SettingsStartButton,
                BandActionKind.Start),
            // 起こしている最中（Starting）もここ＝待っている秒を同じ形で添える。
            ServerState.Starting => new BandLine(
                BandSeverity.Neutral, PreparingWith(facts.ElapsedSeconds), null, null,
                BandActionKind.None),
            _ => new BandLine(BandSeverity.Neutral, Preparing, null, null, BandActionKind.None),
        };
    }

    /// <summary>
    /// 連携の 1 行（<b>純関数</b>・§2-1c）。<b>ポート番号も <c>/health</c> も出さない。</b>
    /// </summary>
    /// <param name="state">状態機械のいまの値。</param>
    /// <param name="hostFieldPresent">
    /// <c>/ywk/status</c> に本体の走行数の欄が在るか（古い個体＝偽＝「使えます」だけを出す＝嘘にならない）。
    /// </param>
    /// <param name="hostSeen">この起動で 1 度でも本体から呼ばれたか。</param>
    /// <param name="hostBusy">いま本体の読み上げが走っているか。</param>
    public static string HostLine(
        ServerState state, bool hostFieldPresent, bool hostSeen, bool hostBusy, bool controlBusy = false)
    {
        // 休止へ向かう間・切り替えの間は出さない＝「いま…使われています」が休止の失敗に見える
        // （Astra の初見検分）。その間に走っている 1 件は、待ってから止める物である。
        if (controlBusy || state is not (ServerState.Ready or ServerState.Warming))
        {
            return string.Empty;
        }

        if (!hostFieldPresent)
        {
            return HostAvailable;
        }

        if (hostBusy)
        {
            return HostBusy;
        }

        return hostSeen ? HostAvailable : HostIdle;
    }

    /// <summary>失敗の 1 行を 3 部品へ言い直す（<b>純関数</b>・§2-1a の A〜D 群）。</summary>
    private static BandLine Explain(string? reason, BandContext ctx)
    {
        if (reason is null)
        {
            return Fail("うまく動きませんでした。", "理由が分かりませんでした。", "ログを開く", BandActionKind.OpenLog);
        }

        // A 群＝起こす前に断った（取得が未了）。
        if (reason.Contains(Services.Models.AcquisitionCheck.Hint, StringComparison.Ordinal))
        {
            var why = reason.StartsWith(RuntimeMissingMarker, StringComparison.Ordinal)
                ? "動かすための一式が、まだこのパソコンにありません。"
                : reason.StartsWith(ModelsMissingMarker, StringComparison.Ordinal)
                    ? MissingModelsLine(ctx.MissingModelCount)
                    : "はじめの準備が最後まで済んでいません。";
            return Fail("まだ準備が終わっていません。", why, "はじめの準備をする", BandActionKind.FirstRun);
        }

        // CPU（高速）の実行ファイルはアプリに入っている物＝はじめの準備をやり直しても戻らない。
        if (string.Equals(reason, CpuFastExeMissingReason, StringComparison.Ordinal))
        {
            return Fail(
                "読み上げに必要なファイルが見つかりません。",
                "CPU（高速）で使うファイル（irodori-cpu.exe）がありません"
                    + "（ウイルス対策ソフトが取り除いたときなどに起きます）。"
                    + "アプリを入れ直すか、設定の「詳細」で別の動かし方を選んでください。",
                "設定の詳細を開く",
                BandActionKind.OpenSettings);
        }

        // AVX2 の無い CPU＝入れ直しても直らない。別の動かし方へ。
        if (string.Equals(reason, CpuFastNeedsAvx2Reason, StringComparison.Ordinal))
        {
            return Fail(
                "この動かし方は、このパソコンでは使えません。",
                "CPU（高速）は、AVX2 に対応した CPU でだけ動きます。"
                    + "設定の「詳細」で別の動かし方を選んでください。",
                "設定の詳細を開く",
                BandActionKind.OpenSettings);
        }

        // 実行ファイルは在るのに起こせない（ウイルス対策ソフトが止めた・檔が壊れた）＝これも、はじめの準備では
        // 直らない。下の「モデルの読込に失敗」の枝より先に見る。
        if (reason.Contains(CpuFastExeStartFailedMarker, StringComparison.Ordinal))
        {
            return Fail(
                "読み上げに必要なファイルを動かせませんでした。",
                "CPU（高速）で使うファイル（irodori-cpu.exe）が動きません"
                    + "（ウイルス対策ソフトが止めたときや、ファイルが壊れたときなどに起きます）。"
                    + "アプリを入れ直すか、設定の「詳細」で別の動かし方を選んでください。",
                "設定の詳細を開く",
                BandActionKind.OpenSettings);
        }

        // A3＝設定に覚えてある GPU が居ない。
        if (reason.EndsWith(GpuNotFoundMarker, StringComparison.Ordinal))
        {
            var name = string.IsNullOrWhiteSpace(ctx.GpuName) ? null : ctx.GpuName!.Trim();
            return Fail(
                "選んである GPU が見つかりません。",
                (name is null ? "前に使っていた GPU" : "「" + name + "」")
                    + "が、いまこのパソコンに見当たりません（外した・差し替えたときに起きます）。"
                    + "この下の「使う GPU」で選び直してください。",
                GpuReselectButton,
                BandActionKind.PickGpu);
        }

        // A4／A4'＝ドライバが下限に届かないので起こす前に断った。
        if (reason.StartsWith(DriverRefusalMarker, StringComparison.Ordinal))
        {
            return reason.EndsWith(DriverRefusalNoAlternative, StringComparison.Ordinal)
                ? Fail(
                    "この GPU では、いまの動かし方が使えません。",
                    "グラフィックスドライバが古いためです" + DriverNumbers(ctx)
                        + "。このパソコンで使える別の動かし方がありません。",
                    "NVIDIA のドライバ更新ページを開く",
                    BandActionKind.OpenDriverPage)
                : Fail(
                    "この GPU では、いまの動かし方が使えません。",
                    "グラフィックスドライバが古いためです" + DriverNumbers(ctx) + "。"
                        + AlternativeWorks(ctx),
                    SwitchLabel(ctx),
                    BandActionKind.FirstRun);
        }

        // B 群＝動かし方の門が断った。
        if (reason.Contains(GateCannotSeeMarker, StringComparison.Ordinal))
        {
            return Fail(
                "グラフィックスが使えませんでした。",
                Particle(VariantName(ctx.Variant), "で") + "このパソコンの GPU を見つけられませんでした"
                    + DriverOnly(ctx) + "。",
                SwitchOrSettingsLabel(ctx),
                SwitchOrSettingsKind(ctx));
        }

        if (reason.Contains(GateProbeFailedMarker, StringComparison.Ordinal))
        {
            return Fail(
                "グラフィックスを確かめられませんでした。",
                "確認の途中で止まりました。確かめないまま動かすと、"
                    + "最初に読み上げたときにアプリごと終わってしまうことがあります。",
                "もう一度動かす",
                BandActionKind.Start);
        }

        if (reason.StartsWith("ドライバ ", StringComparison.Ordinal)
            && reason.Contains(GateBelowMinimumMarker, StringComparison.Ordinal))
        {
            return Fail(
                "この GPU では、いまの動かし方が使えません。",
                "グラフィックスドライバが古いためです" + DriverNumbers(ctx) + "。",
                SwitchOrSettingsLabel(ctx),
                SwitchOrSettingsKind(ctx));
        }

        // C 群・D 群＝起こす途中で失敗した／走り出してから落ちた。
        // **「ほかのソフト」より先に見る**（v2.0.12）＝前の回の残りも同じ「つなぎ口（」を含む。
        if (reason.Contains(LeftoverMarker, StringComparison.Ordinal))
        {
            var number = LeftoverPid(reason);
            return Fail(
                "前に動かした読み上げの用意が、終わらずに残っています。",
                "タスク マネージャーで python.exe"
                + (number is null ? string.Empty : "（番号 " + number + "）")
                + " を終了してから、もう一度起動してください。",
                "使っているソフトを調べる方法を見る",
                BandActionKind.OpenGuide);
        }

        // 持ち主が居る回（もう一方の版・別の窓）＝**終了を勧めない**（検分の是正）。
        if (reason.Contains(LiveOwnerMarker, StringComparison.Ordinal))
        {
            return Fail(
                "もう一方の版（RTX（CUDA）／Radeon（ROCm））か、このアプリの別の窓が開いています。",
                "そちらを閉じてから、もう一度起動してください。",
                "使っているソフトを調べる方法を見る",
                BandActionKind.OpenGuide);
        }

        // 持ち主が居るかを確かめられなかった回＝断定しない。
        if (reason.Contains(UncertainOwnerMarker, StringComparison.Ordinal))
        {
            var number = LeftoverPid(reason);
            return Fail(
                "このアプリの読み上げの用意が、すでに動いています。",
                "もう一方の版（RTX（CUDA）／Radeon（ROCm））を開いていませんか。開いていなければ、前に動かしたときの残りです。"
                + "そのときは、タスク マネージャーで python.exe"
                + (number is null ? string.Empty : "（番号 " + number + "）")
                + " を終了してから、もう一度起動してください。",
                "使っているソフトを調べる方法を見る",
                BandActionKind.OpenGuide);
        }

        if (reason.Contains(PortInUseMarker, StringComparison.Ordinal))
        {
            return Fail(
                "ほかのソフトが、このアプリのつなぎ口（18088）を使っています。",
                "同じ番号を先に使っているソフトがあると、読み上げの用意ができません。",
                "使っているソフトを調べる方法を見る",
                BandActionKind.OpenGuide);
        }

        if (reason.StartsWith(SpawnStalledMarker, StringComparison.Ordinal)
            || reason.StartsWith(SpawnFailedMarker, StringComparison.Ordinal)
            || reason.StartsWith(PythonFailedMarker, StringComparison.Ordinal))
        {
            return Fail(
                "動かすための一式を起こせませんでした。",
                "一式のファイルが壊れているようです。",
                UiStrings.StatusRebuildButton,
                BandActionKind.RebuildRuntime);
        }

        if (reason.StartsWith("起動が ", StringComparison.Ordinal)
            && reason.Contains(ReadyTimeoutMarker, StringComparison.Ordinal))
        {
            return Fail(
                "準備に時間がかかりすぎました。",
                "待っても声の読み込みが終わりませんでした。",
                "もう一度動かす",
                BandActionKind.Restart);
        }

        // D2＝<c>runtime.error</c> の 1 行。**その本文は帯に出さない**（憲章 原則 6／原則 7・
        // `v2-copy.md` §3-2 の書き方の規則）＝生の記録・スタックトレース・絶対パスが載りうる
        // （`ServerLogParser.ForLog` は 1000 字で切るだけで畳まない）。⑵ は E-07 の固定文にし、
        // 元の 1 行はログ（`LauncherLogFile`）と 詳しい状態 の `StatusReasonText` に残す。
        if (reason.StartsWith(ServerStateMachine.RuntimeLoadFailedPrefix, StringComparison.Ordinal))
        {
            return Fail(
                "声の読み込みに失敗しました。",
                "声のデータが途中までしか入っていない可能性があります。",
                "はじめの準備をやり直す",
                BandActionKind.FirstRun);
        }

        if (reason.StartsWith(ExitPrecheckMarker, StringComparison.Ordinal))
        {
            return Fail(
                "設定と合いませんでした。",
                "動かすための一式が、いまの設定では動けません。",
                "設定の詳細を開く",
                BandActionKind.OpenSettings);
        }

        if (reason.StartsWith(ExitUpstreamMarker, StringComparison.Ordinal))
        {
            return Fail(
                "声のデータを読み込めませんでした。",
                "読み込みの途中で終わりました。",
                "はじめの準備をやり直す",
                BandActionKind.FirstRun);
        }

        if (reason.StartsWith(ExitAbnormalMarker, StringComparison.Ordinal))
        {
            return Fail(
                "とちゅうで終わってしまいました。",
                "予期しない終わり方をしました" + ExitCodeNumber(ctx) + "。",
                "ログを開く",
                BandActionKind.OpenLog);
        }

        // D7（exit 0）＝**理由の行は出さない**（`v2-spec.md` §2-1a の D7）＝
        // 見出しと同じ「止まりました。」を 2 度並べない。`Fail` を通さないのはそのためである。
        if (reason.StartsWith(ExitCleanMarker, StringComparison.Ordinal))
        {
            return new BandLine(BandSeverity.Bad, Failed, null, "もう一度動かす", BandActionKind.Start);
        }

        // 見分けがつかない 1 行（新しい失敗・上流の変な行）＝必ず〔ログを開く〕を付ける。
        return Fail("うまく動きませんでした。", "理由が分かりませんでした。", "ログを開く", BandActionKind.OpenLog);
    }

    /// <summary>「前の回の残り」の 1 行から番号だけを抜く（無ければ null）。</summary>
    private static string? LeftoverPid(string reason)
    {
        var at = reason.IndexOf(LeftoverPidMarker, StringComparison.Ordinal);
        if (at < 0)
        {
            return null;
        }

        var start = at + LeftoverPidMarker.Length;
        var end = start;
        while (end < reason.Length && char.IsAsciiDigit(reason[end]))
        {
            end++;
        }

        return end > start ? reason[start..end] : null;
    }

    private static BandLine Fail(string what, string? why, string label, BandActionKind kind) =>
        new(BandSeverity.Bad, Failed, why is null ? what : what + " " + why, label, kind);

    private static string MissingModelsLine(int? count) =>
        count is int n and > 0
            ? "声のデータが " + n.ToString(System.Globalization.CultureInfo.InvariantCulture) + " 件足りません。"
            : "声のデータが足りません。";

    /// <summary>「（いまの版 537.58・CUDA 13.0 には 580.00 以上が必要）」＝判らない欄は括弧ごと落とす。</summary>
    private static string DriverNumbers(BandContext ctx)
    {
        var driver = string.IsNullOrWhiteSpace(ctx.DriverVersion) ? null : ctx.DriverVersion!.Trim();
        var minimum = DriverRequirement.Minimum(ctx.Variant);
        if (driver is null && minimum is null)
        {
            return string.Empty;
        }

        if (driver is null)
        {
            return "（" + Particle(VariantName(ctx.Variant), "には") + " " + minimum + " 以上が必要です）";
        }

        return minimum is null
            ? "（いまの版 " + driver + "）"
            : "（いまの版 " + driver + "・" + Particle(VariantName(ctx.Variant), "には")
                + " " + minimum + " 以上が必要です）";
    }

    /// <summary>
    /// 動かし方の名に助詞を継ぐ（<c>CUDA 13.0 には</c>／<c>いまの動かし方には</c>）。
    /// 名が ASCII で終わるときだけ空白を入れる＝二重の切れ目を作らない
    /// （<c>VariantGate.With</c> と同じ作法）。
    /// </summary>
    private static string Particle(string name, string particle) =>
        name.Length > 0 && name[^1] <= 0x7F ? name + " " + particle : name + particle;

    private static string DriverOnly(BandContext ctx) =>
        string.IsNullOrWhiteSpace(ctx.DriverVersion)
            ? string.Empty
            : "（ドライバ " + ctx.DriverVersion!.Trim() + "）";

    /// <summary>「（終了コード 9）」＝判らない回は括弧ごと落とす（`DriverNumbers` と同じ作法）。</summary>
    private static string ExitCodeNumber(BandContext ctx) =>
        ctx.ExitCode is int code
            ? "（終了コード " + code.ToString(System.Globalization.CultureInfo.InvariantCulture) + "）"
            : string.Empty;

    private static string AlternativeWorks(BandContext ctx) =>
        string.IsNullOrWhiteSpace(ctx.AlternativeVariant)
            ? "別の動かし方に切り替えれば動きます。"
            : VariantName(ctx.AlternativeVariant) + " なら動きます。";

    private static string SwitchLabel(BandContext ctx) =>
        string.IsNullOrWhiteSpace(ctx.AlternativeVariant)
            ? "はじめの準備をやり直す"
            : VariantName(ctx.AlternativeVariant) + " で準備しなおす";

    private static string SwitchOrSettingsLabel(BandContext ctx) =>
        string.IsNullOrWhiteSpace(ctx.AlternativeVariant)
            ? "設定の詳細を開く"
            : VariantName(ctx.AlternativeVariant) + " で準備しなおす";

    private static BandActionKind SwitchOrSettingsKind(BandContext ctx) =>
        string.IsNullOrWhiteSpace(ctx.AlternativeVariant)
            ? BandActionKind.OpenSettings
            : BandActionKind.FirstRun;

    /// <summary>
    /// 文中に差す<b>動かし方の短い名</b>（判らない綴りは「いまの動かし方」＝台帳の生の綴りを出さない）。
    /// <para>
    /// <b><see cref="RuntimeVariants.ShortDisplayName"/> を帯から呼ばない</b>のが眼目である＝
    /// あちらは <c>rocm-gfx1151</c> に「Radeon gfx1151」を、<c>cuda</c> に「CUDA 版」を返す。
    /// <c>gfx1151</c> は憲章 附録 5 が「綴りだけを落とす」と決めた語であり、
    /// 「CUDA 版」だけ・「ROCm 版」だけの名乗りは `v2-spec.md` §6-1（版の名は
    /// <b>RTX（CUDA）／Radeon（ROCm）の併記が正</b>）に反する。ここに置く語は
    /// 憲章 §6-1 の「変種」の欄（CUDA 13.0／CUDA 12.6／ROCm／CPU）と、あとから足した CPU（高速）である。
    /// </para>
    /// <para>
    /// <b>公開してあるのは、はじめの準備も同じ 4 語で名乗るためである</b>（v2.0 段 B・
    /// <see cref="FirstRunViewModel.DecisionLineFor"/>）＝同じ画面に 2 通りの名が並ばない。
    /// </para>
    /// </summary>
    public static string VariantName(string? variant) => variant?.Trim() switch
    {
        RuntimeVariants.Cu130 => "CUDA 13.0",
        RuntimeVariants.Cu126 => "CUDA 12.6",
        RuntimeVariants.RocmGfx1151 => "ROCm",
        RuntimeVariants.CpuFast => "CPU（高速）",
        RuntimeVariants.Cpu => "CPU",
        var other when RuntimeVariants.IsRocm(other) => "ROCm",
        _ => "いまの動かし方",
    };
}

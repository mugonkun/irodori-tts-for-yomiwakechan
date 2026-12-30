using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using IrodoriTtsYwk.Launcher.Audio;
using IrodoriTtsYwk.Launcher.Contracts;
using IrodoriTtsYwk.Launcher.Services.Logging;
using IrodoriTtsYwk.Launcher.ViewModels;

namespace IrodoriTtsYwk.Launcher.Views;

/// <summary>
/// 主窓。<b>持つのは 3 つだけ</b>＝⑴ ViewModel の組み立て ⑵ 子プロセスの事象を UI スレッドへ
/// 渡す marshal ⑶ 初回取得ウィザードの開閉。
/// <para>
/// <b>窓は <c>/ywk/status</c> を叩かない</b>（low 3・裁定 88 ⑶）＝見張りは
/// <see cref="IServerProcess"/> の 1 本に寄せ、窓はその標本
/// （<see cref="IServerProcess.LatestStatus"/>／<see cref="IServerProcess.StatusSampled"/>）を
/// 読むだけである。時計（<c>DispatcherTimer</c>）は無くなった＝2 秒ごとの GET が生む
/// uvicorn の access log も、窓と状態機械の二重の書き手も消える。
/// </para>
/// <para>
/// 判断も文言も <see cref="MainViewModel"/> 以下に在る。<b>窓の × はアプリを終える</b>
/// （裁定 124＝裁定 6 の反転）＝閉じれば <c>App.OnExit</c> が wrapper をツリー kill して VRAM を返す。
/// 隠す枝は無い（<see cref="Services.Server.ShutdownSequence.WindowCloseHidesToTray"/>）。
/// </para>
/// </summary>
public partial class MainWindow : Window
{
    private readonly IAudioPlayer _player = new NAudioPlayer();
    private readonly MainViewModel _model;

    /// <summary>アプリ内更新の口（裁定 160）＝HttpClient を抱えるので閉じるときに捨てる。</summary>
    private readonly Services.Update.AppUpdateService _updater;

    /// <summary>
    /// 更新のために閉じる途中か（裁定 160・検分の是正）＝⑴ 読み上げ中の確認を飛ばす（利用者はもう
    /// 「更新する」に同意している）⑵ setup は <see cref="App.PendingSetupPath"/> に置き、<b>閉じ終えて錠を返してから</b>
    /// App.OnExit が起こす＝Inno の AppMutex の「実行中です」窓を出さない。
    /// </summary>
    private bool _closingForUpdate;

    private ReleaseFlavor _flavor = ReleaseFlavor.Cuda;
    private bool _firstRunShown;

    /// <summary>読み分けちゃん2 に起こされた回に、前へ出るかの決まり。</summary>
    private readonly Services.QuietLaunch _quiet;

    /// <summary>開いている準備の窓（前へ出す時は、主窓ではなくこちら）。</summary>
    private FirstRunWizard? _wizard;

    public MainWindow(Services.QuietLaunch quiet)
    {
        ArgumentNullException.ThrowIfNull(quiet);
        _quiet = quiet;
        InitializeComponent();

        // 起きた個体を叩く口の開け閉めは起動席（Services/LauncherComposition）の手を借りる。
        // ViewModel は名前で参照しない（手を渡すだけ＝檔の依存を作らない）。
        _model = new MainViewModel(
            AppServices.Paths,
            AppServices.Settings,
            AppServices.SettingsStore,
            _player,
            Services.LauncherComposition.AttachWrapper,
            Services.LauncherComposition.DetachWrapper);
        DataContext = _model;

        // v2.0 段 C＝**版の番号だけ**（`v2-copy.md` §1-1 の 33 行目）＝名札（RTX（CUDA））も
        // 元になった実装の pin の綴りも 〔このアプリについて〕 の側にだけ出す。
        VersionText.Text = AppVersion.Display;

        var paths = AppServices.Paths;

        // 窓題は版で分ける（裁定 109 → v2.0 段 F-1）。XAML 側の Title（MainWindow.xaml:5）は
        // 設計時（デザイナ）用の見本で、実行時は必ずこの行が版つきに差し替える＝
        // 素の幹が利用者の目に入る経路は無い。
        // 樹が読めないときも DetectFrom は投げず ReleaseFlavor.Cuda を返す＝「－ RTX（CUDA）」と名乗る。
        _flavor = ReleaseFlavors.DetectFrom(paths.LedgerDir);
        Title = ReleaseFlavors.AppTitle(_flavor);

        // **開発ビルドのときだけ本文を入れる**（v2.0 段 A-1）＝要素と id（MainHeaderText）は残す。
        // 出来上がりの配布物では 1 文字も出ない＝主画面から「変種」の語が消える。
        HeaderText.Text = AppVersion.IsReleaseBuild
            ? string.Empty
            : "変種 " + RuntimeVariants.DisplayName(AppServices.Settings.Variant)
              + (paths.DeveloperMode ? "／開発モード（" + paths.AppDir + "）" : string.Empty);

        if (AppServices.SettingsStore.LastLoadError is string loadError)
        {
            _model.AppendLog(loadError);
        }

        // 窓が構えるより前（LauncherComposition.Compose）に出た 1 行＝同梱の話者が増えた等
        // （裁定 121）。控えは 1 度だけ流れる。
        foreach (var note in Services.LauncherComposition.DrainNotes())
        {
            _model.AppendLog(note);
        }

        // 状態帯の「取得へ進む」（裁定 121）＝ウィザードを開けるのは窓だけなので、ここで繋ぐ。
        StatusPage.AcquireRequested += (_, _) => ShowFirstRun();

        // 「初回取得をやり直す」は設定 › 詳細へ要素ごと移った（v2.0 段 A-1）。
        // **ウィザードは窓が要る仕事**なので、押された事実だけを受け取って窓側で開く。
        // **この 1 押しだけは「アプリに決め直させる」回である**（是正・検分）＝利用者は
        // やり直したくて押しているので、設定に残っている変種を明示の選択として固めない
        // （固めると、ドライバを上げても古い変種のまま勧めが効かなくなる）。
        SettingsPage.FirstRunRequested += (_, _) => ShowFirstRun(decideAgain: true);

        // v2.0 段 C＝設定 › ふだんの 4 つと このアプリについて の 2 釦。
        // **開ける仕事は窓が 1 箇所で持つ**（在り処ごと開く 1 本を 3 度書かない）。
        SettingsPage.OpenLogRequested += (_, _) => OpenLog();
        LogPage.OpenLogRequested += (_, _) => OpenLog();
        SettingsPage.OpenFolderRequested += (_, path) => OpenFolder(path);
        AboutPage.GuideRequested += (_, _) => OpenGuide();

        // 〔報告用のログを保存〕は〔ログを開く〕とは**別の仕事**である（是正・段 C の検分）＝
        // 記録を 1 檔にまとめ、その檔の路を画面へ返す（v2-spec.md §2-6・v2-copy.md §8）。
        AboutPage.SaveLogAsync = SaveReportLogAsync;
        AboutPage.OpenReportFolderRequested += (_, e) => SelectInExplorer(e.Path);

        // アプリ内更新（裁定 160・2026-09-24）＝**配線はここ 1 箇所**である。
        // ⑴ 版（RTX（CUDA）／Radeon（ROCm））は上で樹から読んだ物をそのまま渡す
        //    ＝app.json の installers のどちらを読むかが決まる。
        // ⑵ 終わらせる手は **既存の終了の入口 1 本**（Close → OnClosing → App.OnExit で
        //    子をツリー kill）＝ViewModel は Process も Application も知らない。
        // ⑶ 読み上げ中の柵は状態の標本（/ywk/status の requests.in_flight）を覗くだけ。
        // 記録の 1 行は**取得のスレッドから飛んでくる**ので、ほかの子の事象と同じく
        // Dispatcher で窓のスレッドへ渡す（跨ぐ marshal は View の仕事）。
        _updater = new Services.Update.AppUpdateService(
            AppVersion.Display,
            // 版は AppPaths が 3 段で解いた物（App.xaml.cs の錠と同じ）＝DetectFrom は「台帳が読めない」と
            // 「CUDA」を区別できない（ReleaseFlavor.cs の註）ので、どの setup を取るかの鍵には使わない。
            paths.Flavor,
            paths.UpdatesDir,
            // 起こすのは App.OnExit（錠を返した後）＝ここでは置き場を覚えるだけ。
            launchInstaller: path =>
            {
                App.PendingSetupPath = path;
                return true;
            },
            log: line => Dispatcher.BeginInvoke(() =>
            {
                _model.AppendLog(line);
                RefreshLogButton();
            }));
        _model.About.AttachUpdater(
            _updater,
            () =>
            {
                _closingForUpdate = true;
                Close();
            },
            () => _model.Status.HostBusy);

        RefreshLogButton();

        // **檔が生えた瞬間に釦を出す**（是正・検分）＝当日のログ檔を作るのは
        // `Status.LogSink`（＝`LauncherLogFile.Append`）が書く**最初の 1 行**で、それは
        // サーバの記録行とは限らない。清潔導入の初回起動で起こす前に断った回（A1〜A4・
        // つなぎ口の塞がり）は子が 1 行も吐かないので、`OnServerLogLine` だけを頼りにすると
        // **いちばん報告が要る回でだけ〔ログを開く〕が消えた**。`LogText` は画面に出た 1 行ごとに
        // 必ず動くので、そこに相乗りする。
        _model.Status.PropertyChanged += OnStatusPropertyChanged;

        // **下限に届かない変種で保存されている機体を取得へ連れて行く**（裁定 126 ⑽）＝
        // 判断も文言も ViewModel の側に在り、窓は求めに応じて 1 枚開くだけである。
        _model.WizardRequested += OnWizardRequested;

        // 記録を読むのは別の糸＝読めなかった 1 行は画面の糸へ渡す。
        _model.DisplayDriver.Source = new Services.WindowsDisplayDriverStops(
            line => Dispatcher.BeginInvoke(() => _model.AppendLog(line)));

        AppServices.Server.StateChanged += OnServerStateChanged;
        AppServices.Server.LogLine += OnServerLogLine;
        AppServices.Server.StatusSampled += OnStatusSampled;
        _model.ApplyServerState(AppServices.Server.State, AppServices.Server.FailureReason);
        _model.ApplyStatusSample(
            AppServices.Server.LatestStatus, AppServices.Server.LatestOsGpuMemory,
            AppServices.Server.LatestMainMemory);

        StartControl();

        WatchActivation(this);
        Loaded += OnLoaded;
    }

    // ===================== 前へ出るか・後ろに控えるか（docs/design/preparation-status.md §6） =====================

    /// <summary>
    /// 起動の 1 度だけ＝窓を出す。読み分けちゃん2 に起こされて、利用者の手がまだ要らない回は、
    /// 動く窓にせず、いま前に在る窓の後ろへ置く。
    /// </summary>
    public void ShowAtLaunch()
    {
        if (!_quiet.OpensBehind(_model.Preparation.Snapshot()))
        {
            _quiet.BeginOwnActivation();
            EndOwnActivationSoon();
            Show();
            return;
        }

        _model.LogFile.Append("読み分けちゃん2 から開かれたので、操作が要るまで窓を後ろに置きます。");
        ShowActivated = false;

        // **描かれる前に後ろへ置く**＝出してから送ると、1 コマだけ前に見える。窓の実体を先に作り、
        // 並びを決めてから出す（動く窓にしない出し方は、並びを変えない）。
        _ = new System.Windows.Interop.WindowInteropHelper(this).EnsureHandle();
        ForegroundWindows.SendBehind(this);

        // **Show の中で Loaded が上がり、準備の窓が閉じるまで返らない回が在る**＝準備の窓を出す時には、
        // 主窓も一緒に後ろへ送る（ShowFirstRun）。返った後のここは、準備の窓が要らない回と、自分で閉じた後の分。
        Show();
        if (_quiet.Active && IsVisible)
        {
            ForegroundWindows.SendBehind(this);
        }
    }

    /// <summary>利用者がこのアプリを開いた（2 個目の起動）。</summary>
    public void UserCame() => _quiet.UserCame();

    /// <summary>利用者が自分でこの窓に触ったら、控えるのを終える。</summary>
    private void WatchActivation(Window window)
    {
        window.Activated += (_, _) =>
        {
            if (_quiet.Active && !_quiet.ActivatingOurselves)
            {
                // 本当に前へ来たかは、切り替わりが済んでから見る。
                Dispatcher.BeginInvoke(() => _quiet.WindowActivated(ForegroundWindows.IsOursInFront()));
            }
        };
        window.PreviewMouseDown += (_, _) => _quiet.UserCame();
        window.PreviewKeyDown += (_, _) => _quiet.UserCame();
    }

    private void EndOwnActivationSoon() => Dispatcher.BeginInvoke(
        _quiet.EndOwnActivation, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

    /// <summary>
    /// 利用者の手が要る事か失敗が、立った（書いた糸から来る）。Windows の確認の窓の前だけは<b>待ってから返す</b>＝
    /// 後ろに居るアプリが頼むと、確認の窓がタスクバーで光るだけになる。
    /// </summary>
    private void OnAttentionChanged(object? sender, EventArgs e)
    {
        if (!_quiet.Active)
        {
            return;
        }

        if (Dispatcher.CheckAccess())
        {
            ComeForwardIfNeeded();
            return;
        }

        if (_model.Preparation.Snapshot().NeedsUser?.Kind != Services.Control.PreparationNeeds.KindWindowsPermission)
        {
            Dispatcher.BeginInvoke(ComeForwardIfNeeded);
            return;
        }

        try
        {
            Dispatcher.Invoke(
                ComeForwardIfNeeded, System.Windows.Threading.DispatcherPriority.Send,
                System.Threading.CancellationToken.None, TimeSpan.FromSeconds(1));
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            // 画面が塞がっている・終わりかけ＝前へ出られなくても、確認の窓は出す。
        }
    }

    private void ComeForwardIfNeeded()
    {
        if (_quiet.ShouldComeForward(_model.Preparation.Snapshot()))
        {
            ComeForward();
        }
    }

    /// <summary>
    /// 前へ出る（控えている回だけ）。Windows が断った回は、タスクバーのアイコンが光る。
    /// </summary>
    private void ComeForward()
    {
        if (!_quiet.Active || !IsVisible)
        {
            return;
        }

        _quiet.BeginOwnActivation();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        (_wizard is { IsVisible: true } wizard ? wizard : (Window)this).Activate();
        EndOwnActivationSoon();
    }

    /// <summary>
    /// 契約 ⑽＝<b>制御の口</b>（<c>127.0.0.1:18089</c>）を開ける。読み分けちゃん2 はここで
    /// 「今の GPU」「GPU の一覧」「切り替え」「休止と復帰」を頼む。
    /// <para>
    /// <b>最初の起動より前に開ける</b>＝開いた番号を子（wrapper）へ渡すので（<c>/ywk/status.control</c>）。
    /// <b>掴めなければ別の番号へは逃げない</b>＝理由 1 行を出して、口なしで今までどおり動く。
    /// </para>
    /// </summary>
    private void StartControl()
    {
        var tracker = new Services.Control.ControlStateTracker();
        var coordinator = new Services.Control.ControlCoordinator(
            new Services.Control.WindowControlHost(Dispatcher, _model, AppServices.Paths),
            AppServices.Server,
            tracker,
            AppVersion.Display,
            serverPort: static () => AppServices.Settings.Port,
            selectedUuid: static () => AppServices.Settings.GpuUuid,
            preparation: _model.Preparation);

        var server = new Services.Control.ControlHttpServer(coordinator);
        AppServices.Control = coordinator;
        _control = server;

        // 帯は休止・切り替えを子の状態より先に名乗る＝口の状態が動くたびに画面の糸で読み直す。
        tracker.Changed += OnControlChanged;
        _model.Status.SleepAction = RequestSleepAsync;
        _model.Status.ApplyControl(tracker.State);

        // 帯の「使う GPU」＝一覧も切り替えも、制御の口と同じ 1 本を通る。終わりの「CPU（高速）」の行だけは
        // この窓が足す＝口の一覧には載らない。
        _model.GpuPicker.Attach(
            coordinator.EntriesAsync, SwitchGpuAsync,
            static () => CpuFastPick.From(AppServices.Paths, AppServices.Settings));
        _model.GpuPicker.ReportAction = CopyGpuReport;
        _model.Settings.Applied += OnSettingsApplied;
        _ = RefreshGpuPickerAsync(refresh: false);

        // **口を開ける前に**、この後どうするか（はじめの準備・自動で起こす・押すのを待つ）を準備の段階へ写す。
        _model.PublishLaunchDecision();

        if (!server.TryStart(Services.Control.ControlContract.DefaultPort, out _))
        {
            _model.AppendLog(
                Services.Control.ControlHttpServer.BindFailureMessage(Services.Control.ControlContract.DefaultPort));
        }
    }

    private Services.Control.ControlHttpServer? _control;

    /// <summary>ランチャの画面から押した休止と切り替えの、走っている合成を待つ上限（秒）。</summary>
    private const int ScreenDrainSeconds = 5;

    /// <summary>〔準備して切り替える〕で取得へ進んだ（使えるようになった回に、一覧と 1 行を直す）。</summary>
    private bool _acquiringForGpu;

    /// <summary>直前に画面へ配った口の状態（再開が済んだ回を 1 度だけ拾うため）。</summary>
    private string? _lastControlState;

    /// <summary>この窓の画面から再開を押した（済んだ回に案内を 1 行出す）。</summary>
    private bool _wakeRequestedHere;

    private void OnControlChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            if (AppServices.Control is not { } control)
            {
                return;
            }

            var state = control.Tracker.State;
            _model.Status.ApplyControl(state, SwitchingToCpuFast(control.Tracker.Operation));
            SyncGpuPicker(control.Tracker, state);

            // 切り替えが済んだ・落ちた回は、一覧の印（いまの板）を読み直す（数え直しはしない）。
            if (_lastControlState == Services.Control.ControlContract.StateSwitching && state != _lastControlState)
            {
                _ = RefreshGpuPickerAsync(refresh: false);
            }

            // 〔準備して切り替える〕の取得が済んで使えるようになった回＝一覧を数え直し（板の id が、一式が入ると
            // 変わる）、押した時の「取得します」の 1 行を「切り替えました」に替える（入れた形の通しで見つけた）。
            if (_acquiringForGpu && state == Services.Control.ControlContract.StateReady)
            {
                _acquiringForGpu = false;
                _model.GpuPicker.NoteSwitched();
                _ = RefreshGpuPickerAsync(refresh: true);
            }
            else if (state == Services.Control.ControlContract.StateFailed && _lastControlState != state)
            {
                // 落ちた・起こせなかった回＝一覧を数え直す（選んである板が居なくなった回に、残った板を見せる）。
                _ = RefreshGpuPickerAsync(refresh: true);
            }
            else if (state == Services.Control.ControlContract.StateReady
                     && _lastControlState != state
                     && _model.GpuPicker.CpuFastRowIsStale(_model.Status.RunsOnCpu))
            {
                // CPU（高速）の準備が済んで使えるようになった＝「はじめに、動かすための一式の取得が要ります」と
                // 〔準備して切り替える〕のままの行を引き直す（板は数え直さない＝行の中身は置き場を見て決まる）。
                _ = RefreshGpuPickerAsync(refresh: false);
            }
            else if (state == Services.Control.ControlContract.StateReady
                     && _lastControlState != state
                     && !_model.Status.RunsOnCpu
                     && !_model.GpuPicker.Rows.Any(static r => r.Entry is { Current: true }))
            {
                // 使えるようになったのに、一覧に「いま使っている板」が居ない＝はじめの準備が済んだ直後など、
                // 一式が入る前に数えた一覧のまま（入れた形の通しで見つけた）。1 度だけ数え直す。
                _ = RefreshGpuPickerAsync(refresh: true);
            }

            // 使えるようになった・休んだ回に、起動や切り替えで触ったきりのメモリを 1 度 Windows に返す（裁定 170）。
            if (_lastControlState != state
                && (state == Services.Control.ControlContract.StateReady
                    || state == Services.Control.ControlContract.StateSleeping))
            {
                Services.WorkingSetTrimmer.TrimSoon();
            }

            // 再開が済んだ回にだけ、読み分けちゃん2 の側の事を 1 行（このアプリの字では約束しない）。
            if (_wakeRequestedHere
                && state == Services.Control.ControlContract.StateReady
                && _lastControlState != state)
            {
                _wakeRequestedHere = false;
                _model.AppendLog(UiStrings.WakeHostHint);
                _model.Status.ShowWakeHint();
            }

            _lastControlState = state;
        });

    /// <summary>行き先の板の無い切り替え＝CPU（高速）へ向かっている。</summary>
    private static bool SwitchingToCpuFast(Services.Control.ControlOperation? operation) =>
        operation is { Kind: Services.Control.ControlContract.KindSwitch, Target: null };

    /// <summary>「使う GPU」の欄に、いまの状態を配る。</summary>
    private void SyncGpuPicker(Services.Control.ControlStateTracker tracker, string state)
    {
        var operation = tracker.Operation;
        _model.GpuPicker.ApplyControl(
            state, tracker.CurrentGpu, tracker.SelectedGpu, operation?.Target,
            _model.Status.RunsOnCpu, _model.Status.RunsOnCpuFast, SwitchingToCpuFast(operation));
    }

    /// <summary>
    /// 設定 › 詳細 で〔適用〕した＝止まっている・休止の間は口の状態が動かないので、ここで「使う GPU」の欄へ配る
    /// （配らないと、CPU（高速）から GPU へ替えた後も「いまの行」が CPU のまま残る）。
    /// </summary>
    private void OnSettingsApplied(object? sender, EventArgs e)
    {
        if (AppServices.Control is { } control)
        {
            control.SyncSelected();
            SyncGpuPicker(control.Tracker, control.Tracker.State);
        }
    }

    /// <summary>〔休止する〕＝制御の口と同じ 1 本を、出所を「ランチャの画面」にして頼む。</summary>
    private System.Threading.Tasks.Task RequestSleepAsync()
    {
        if (AppServices.Control is { } control)
        {
            var reply = control.Sleep(ScreenDrainSeconds, Services.Control.ControlContract.ByLauncherUi);
            if (reply.Status >= 400)
            {
                _model.AppendLog("休止を始められませんでした（別の操作が進んでいます）。");
            }
            else
            {
                _model.AppendLog(_model.Status.RunsOnCpu
                    ? "休止します。メモリを空けます。"
                    : "休止します。GPU のメモリを空けます。");
            }
        }

        return System.Threading.Tasks.Task.CompletedTask;
    }

    private void RequestWake()
    {
        if (AppServices.Control is not { } control)
        {
            return;
        }

        var reply = control.Wake(Services.Control.ControlContract.ByLauncherUi);
        if (reply.Status >= 400)
        {
            _model.AppendLog("再開を始められませんでした（別の操作が進んでいます）。");
            return;
        }

        _wakeRequestedHere = true;
        _model.AppendLog("再開します。声を読み込みなおします。");
    }

    private async System.Threading.Tasks.Task RefreshGpuPickerAsync(bool refresh)
    {
        try
        {
            await _model.GpuPicker.RefreshAsync(refresh).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _model.AppendLog("GPU の一覧を読めませんでした：" + Mvvm.AsyncRelayCommand.Describe(ex));
        }
    }

    /// <summary>報告に名乗る板＝選んである板、無ければ いま使っている板（「CPU（高速）」の回は無し）。</summary>
    private Services.Control.GpuEntry? ReportEntry()
    {
        var picker = _model.GpuPicker;
        return picker.Selected is { RunsOnCpuFast: true }
            ? null
            : picker.Selected?.Entry
              ?? picker.Rows.Select(static r => r.Entry).FirstOrDefault(static e => e is { Current: true });
    }

    /// <summary>
    /// 〔結果の知らせ方〕＝知らせるのに要る中身を 1 か所で取れるようにする（司令塔の頼み 3）。
    /// 板の名前・世代・ドライバの版・動かし方・状態と理由・記録の終わりの数行を、クリップボードへ写す。
    /// <b>利用者名の入った絶対パスは畳む</b>。
    /// </summary>
    private async System.Threading.Tasks.Task<string?> CopyGpuReport()
    {
        var facts = await _model.ReportFactsAsync().ConfigureAwait(true);
        var entry = ReportEntry();

        // Radeon のドライバの版は板の一覧に入っていない（nvidia-smi の道でしか埋まらない）ので、Windows の控えから足す。
        if (entry is { DriverVersion: null, Vendor: "amd" })
        {
            entry = entry with
            {
                DriverVersion = Services.Gpu.DisplayDriverRegistry.ShortVersion(
                    Services.Gpu.DisplayDriverRegistry.Read(), entry.Name),
            };
        }

        var snapshot = AppServices.Control?.Snapshot();
        var text = Services.Control.GpuReport.Short(
            AppVersion.Display, entry, AppServices.Settings.Variant, snapshot, _model.Status.FullLogLines,
            facts);

        try
        {
            Clipboard.SetText(text);
            return UiStrings.GpuReportCopied;
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            return "コピーできませんでした。もう一度押してください。";
        }
    }

    /// <summary>
    /// 「使う GPU」の〔切り替える〕。返りは画面に出す 1 行。
    /// <para>
    /// 動かすための一式がもう在る板＝制御の口と同じ切り替え（止めてから起こす）。
    /// まだ無い板＝設定をその板に書き換え、いまの読み上げを止めて、はじめの準備（取得）を開く。
    /// 取得が済めば、はじめの準備が最後に起こして確かめる。
    /// </para>
    /// </summary>
    private async System.Threading.Tasks.Task<string?> SwitchGpuAsync(GpuPickRow row)
    {
        if (AppServices.Control is not { } control)
        {
            return null;
        }

        // **板ではない行を先に分ける**＝この先の「板を選ぶ」路には、CPU の行の鍵を 1 度も渡さない。
        if (row.Entry is not { } entry)
        {
            return await SwitchToCpuFastAsync(control, row).ConfigureAwait(true);
        }

        if (row.NeedsAcquisition)
        {
            return await AcquireForGpuAsync(entry).ConfigureAwait(true);
        }

        var reply = await control
            .SelectAsync(
                entry.Id, ScreenDrainSeconds, Services.Control.ControlContract.ByLauncherUi,
                System.Threading.CancellationToken.None)
            .ConfigureAwait(true);
        return DescribeSwitch(
            control, reply, entry.Name, "GPU を切り替えます（" + entry.Name + "）。", UiStrings.GpuPickerAlready);
    }

    /// <summary>
    /// 「CPU（高速）」の行の〔切り替える〕（司令官の裁定 2026-12-29）。流れは板と同じ＝一式と声のデータが在れば
    /// 止めて・書いて・起こす。まだ無ければ、設定を書き換えて はじめの準備を開く。
    /// </summary>
    private async System.Threading.Tasks.Task<string?> SwitchToCpuFastAsync(
        Services.Control.ControlCoordinator control, GpuPickRow row)
    {
        // 在否は**押した時に**見直す（一覧は前に読んだ物）。
        if (CpuFastPick.From(AppServices.Paths, AppServices.Settings) is not { } pick)
        {
            return UiStrings.GpuPickerCpuUnavailable;
        }

        if (pick.NeedsAcquisition)
        {
            return control.Tracker.Operation is not null
                ? UiStrings.GpuPickerBusy
                : await StopAndAcquireAsync(
                    row.Name, RuntimeVariants.CpuFast, null, Services.Control.WindowControlHost.ApplyCpuFast)
                    .ConfigureAwait(true);
        }

        var reply = await control.SelectCpuFastAsync(ScreenDrainSeconds).ConfigureAwait(true);
        return DescribeSwitch(
            control, reply, row.Name, "「" + row.Name + "」へ切り替えます。", UiStrings.GpuPickerCpuAlready);
    }

    /// <summary>頼んだ切り替えの答えを、画面に出す 1 行にする。</summary>
    private string? DescribeSwitch(
        Services.Control.ControlCoordinator control, Services.Control.ControlReply reply, string name,
        string startedLog, string already)
    {
        switch (reply.Body)
        {
            case Services.Control.ControlAccepted { Operation: not null }:
                // 欄の下には何も足さない（帯と、欄の上の「切り替え中　A → B」が同じ事を言っている＝
                // Astra の 4 回目の検分）。済んだら「切り替えました。」が出る。
                _model.AppendLog(startedLog);
                return null;

            case Services.Control.ControlAccepted { Changed: true }:
                // 起こさずに書き換えただけの回は口の状態が動かない＝「いま」の 1 行をここで描き直す。
                SyncGpuPicker(control.Tracker, control.Tracker.State);
                return string.Format(CultureInfo.InvariantCulture, UiStrings.GpuPickerSavedFormat, name);

            case Services.Control.ControlAccepted:
                return already;

            case Services.Control.ControlErrorResponse { Error.Code: Services.Control.ControlContract.ErrorBusy }:
                return UiStrings.GpuPickerBusy;

            case Services.Control.ControlErrorResponse error:
                return error.Error.Message;

            default:
                return null;
        }
    }

    /// <summary>動かすための一式がまだ無い板へ切り替える＝設定を書き換えて、取得を開く。</summary>
    private async System.Threading.Tasks.Task<string?> AcquireForGpuAsync(Services.Control.GpuEntry entry)
    {
        var paths = AppServices.Paths;

        string variant;
        string? driverVersion = null;
        string? uuid = null;

        if (entry.Vendor == "nvidia")
        {
            // 綴りとドライバの版は、動かすための一式が無くても NVIDIA の道具で読める。
            if (AppServices.GpuEnumerator is { } enumerator)
            {
                try
                {
                    using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(6));
                    var found = await enumerator
                        .EnumerateAsync(new GpuEnumerationRequest(null, TimeSpan.FromSeconds(5)), cts.Token)
                        .ConfigureAwait(true);
                    driverVersion = Services.Gpu.GpuEnumerator.DriverVersionOf(found.Gpus);
                    uuid = GpuResolver.FindSameNamed(found.Gpus, entry.Name)?.Uuid;
                }
                catch (OperationCanceledException)
                {
                }
            }

            var cuda = AppServices.RuntimeChoices(paths)
                .Where(static v => RuntimeVariants.IsCuda(v))
                .ToArray();
            if (cuda.Length == 0)
            {
                return UiStrings.GpuPickerUnusable;
            }

            if (GpuPickerViewModel.DriverTooOldLine(cuda, driverVersion) is { } tooOld)
            {
                return tooOld;
            }

            variant = Services.Gpu.VariantRecommendation.Recommend(
                cuda, new Services.Gpu.DriverProbe(driverVersion, 1, Probed: true));
        }
        else
        {
            // その板の世代の一式（一覧が PCI のデバイス番号の表から決めてある）。
            variant = entry.Variant ?? RadeonGenerations.ForArch(entry.Arch)?.Variant ?? RuntimeVariants.RocmGfx1151;
        }

        return await StopAndAcquireAsync(entry.Name, variant, driverVersion, settings =>
        {
            Services.Settings.SettingsDefaults.ApplyVariant(settings, variant);
            settings.VariantChosenByUser = true;
            settings.GpuUuid = uuid;
            settings.GpuName = entry.Name;
        }).ConfigureAwait(true);
    }

    /// <summary>止めて、行き先を設定に書いて、はじめの準備（取得）を開く＝板と CPU（高速）で同じ 1 本。</summary>
    private async System.Threading.Tasks.Task<string?> StopAndAcquireAsync(
        string name, string variant, string? driverVersion, Action<LauncherSettings> apply)
    {
        // 止めた後の「何も無い」姿を見せない＝この後すぐ準備の窓が開く。
        _model.AnnounceWizard();

        // いまの読み上げを止める（画面から止めた扱い＝取得が済めば、はじめの準備が起こす）。
        await _model.StopServerAsync().ConfigureAwait(true);

        apply(AppServices.Settings);
        AppServices.SaveSettings();
        _model.ReapplySettings();

        _acquiringForGpu = true;
        var line = string.Format(CultureInfo.InvariantCulture, UiStrings.GpuPickerAcquiringFormat, name);
        _model.AppendLog(line);

        // その場では開かない（釦の手の途中で ShowDialog を回さない）。
        _ = Dispatcher.BeginInvoke(() =>
        {
            ShowFirstRun(line, variant, driverVersion);
            _ = RefreshAfterAcquireAsync();
        });
        return line;
    }

    /// <summary>
    /// はじめの準備を閉じた後＝一覧を数え直し、「いま」の 1 行を描き直す
    /// （準備の途中で閉じた回は口の状態が動かないので、ここで配る）。
    /// </summary>
    private async System.Threading.Tasks.Task RefreshAfterAcquireAsync()
    {
        await RefreshGpuPickerAsync(refresh: true).ConfigureAwait(true);
        if (AppServices.Control is { } control)
        {
            SyncGpuPicker(control.Tracker, control.Tracker.State);
        }
    }

    private void OnSleepClick(object sender, RoutedEventArgs e) => _model.Status.OpenSleepConfirm();

    private void OnSleepCancelClick(object sender, RoutedEventArgs e) => _model.Status.SleepConfirmOpen = false;

    private void OnWakeHintCloseClick(object sender, RoutedEventArgs e) => _model.Status.DismissWakeHint();

    private async void OnSleepConfirmClick(object sender, RoutedEventArgs e)
    {
        try
        {
            await _model.Status.ConfirmSleepAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _model.AppendLog("休止が失敗しました：" + Mvvm.AsyncRelayCommand.Describe(ex));
        }
    }

    /// <summary>
    /// 窓を閉じる＝<b>アプリを終える</b>（裁定 124）。
    /// <para>
    /// <b>取り消すのは 1 つの回だけ</b>（憲章 §4-21 の後半・是正・段 G・medium 3）＝
    /// <b>配信中に読み分けちゃん2 が読み上げに使っている間</b>に × を押したら 1 行だけ確かめる。
    /// 「いいえ」なら <c>e.Cancel</c> を真にして<b>何も片づけずに</b>返る（購読も
    /// <c>_player</c> も生かしたままにする＝ここで外すと、閉じるのをやめた窓が抜け殻になる）。
    /// 走っていない回・無人の回（<c>WizardSilent</c> 相当）は今までどおり素通りする。
    /// </para>
    /// <para>
    /// そのほかは<b>取り消さない</b>（隠さない）＝鳴っている音を止め、見張りの購読を外して閉じる。
    /// 閉じた窓が最後の 1 枚なら（<c>App.xaml</c> の <c>ShutdownMode=OnLastWindowClose</c>）
    /// <c>App.OnExit</c> が続き、そこで wrapper をツリー kill し切ってからプロセスが消える
    /// ＝VRAM が返る（<see cref="Services.Server.ShutdownSequence"/>）。
    /// 起動中・読込中・暖機中に閉じても同じ。
    /// </para>
    /// </summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        // 後ろに控えたまま閉じるよう頼まれた回に、確かめの箱を隠れた所へ出さない。
        if (!_closingForUpdate && _model.Status.HostBusy)
        {
            ComeForward();
        }

        // 確かめは**片づけより先**（片づけたあとで取り消すと、窓は生きているのに標本が届かない）。
        if (!_closingForUpdate
            && _model.Status.HostBusy
            && MessageBox.Show(
                this,
                UiStrings.ExitWhileHostBusy,
                Title,
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            e.Cancel = true;
            return;
        }

        _player.Stop();
        _model.RememberBeforeClose();

        // 発話テストの 2 欄を残す。書くのは別の糸＝書き終わりは App.OnExit が上限つきで待つ。
        App.PendingSettingsSave = _model.Try.SaveCaptionsAsync();

        // 制御の口を先に閉じる＝終わりかけのアプリが新しい頼み事を受けない。
        _control?.Dispose();
        _control = null;
        if (AppServices.Control is { } closing)
        {
            closing.Tracker.Changed -= OnControlChanged;
        }

        _model.DisplayDriver.Close();
        AppServices.Server.StateChanged -= OnServerStateChanged;
        AppServices.Server.LogLine -= OnServerLogLine;
        AppServices.Server.StatusSampled -= OnStatusSampled;
        _model.Status.PropertyChanged -= OnStatusPropertyChanged;
        _model.WizardRequested -= OnWizardRequested;
        _model.Settings.Applied -= OnSettingsApplied;
        _model.Preparation.AttentionChanged -= OnAttentionChanged;
        _player.Dispose();
        _updater.Dispose();
        base.OnClosing(e);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;

        // ここから先に立った用件で前へ出る。もう立っている用件（同意待ち など）も、ここで 1 度見る。
        _model.Preparation.AttentionChanged += OnAttentionChanged;
        ComeForwardIfNeeded();

        // 初回取得を通していなければ、まずウィザードを出す（設計書 §6）。
        if (_model.NeedsFirstRun && !_firstRunShown)
        {
            ShowFirstRun();
            return;
        }

        // **札は立っているのに実体が無い**（裁定 121・司令官の報告 2026-09-10）＝
        // 古いデータ樹・消したモデル置き場では「サーバ起動」が断られるか、起こした個体が
        // offline でモデルを読めずに落ちる。そこに取得への導線が無かったので、
        // <b>自動起動はやめて</b>ウィザードを出す（閉じれば主窓はそのまま使える）。
        if (_model.NeedsAcquisition && !_firstRunShown)
        {
            var notice = MainViewModel.AcquisitionNotice(_model.AcquisitionSummary);
            _model.AppendLog(notice);
            ShowFirstRun(notice);
            return;
        }

        if (AppServices.Settings.HeldAfterFailure())
        {
            // 試作の板で前回起こせなかった＝開くたびに同じ事故を繰り返さない。帯が理由と〔もう一度試す〕を出す。
            _model.AppendLog(ViewModels.BandText.HeldAfterFailureLine(
                AppServices.Settings.Variant,
                ServerEnvironment.FastPathOn(AppServices.Settings.Variant, AppServices.Settings.RadeonSafeMode)));
            return;
        }

        if (AppServices.Settings.AutoStartServer)
        {
            // 契約 ⑽＝この 1 回は「自動起動」（利用者が画面で押した起動と分ける）。
            AppServices.Control?.Tracker.MarkNextStartAsStartup();
            _ = _model.StartServerAsync();
        }
    }

    /// <summary>
    /// <b>ViewModel がウィザードを求めた</b>（裁定 126 ⑽＝保存された変種がドライバの下限に
    /// 届かない）。<b>その場では開かない</b>（<c>BeginInvoke</c>）＝求めは
    /// <c>StartServerAsync</c> の途中で上がるので、ここで <c>ShowDialog</c> を回すと
    /// 断りの後始末がウィザードを閉じるまで止まる。
    /// </summary>
    private void OnWizardRequested(object? sender, FirstRunRequest e) =>
        Dispatcher.BeginInvoke(() => ShowFirstRun(e.Notice, e.Variant, e.DriverVersion));

    /// <param name="notice">
    /// ウィザードの Trail に先に置いておく 1 行（裁定 121＝なぜ勝手に開いたかを書く）。null＝置かない。
    /// </param>
    /// <param name="preselect">
    /// 変種の段の初期値（裁定 126 ⑽＝勧める変種。null＝ウィザードの既定に任せる）。
    /// </param>
    /// <param name="driverVersion">その判断に使ったドライバの版（null＝ウィザード自身の検分に任せる）。</param>
    /// <param name="decideAgain">
    /// 〔はじめの準備をやり直す〕から開いた回＝真（是正・検分）＝設定に残っている変種を
    /// 「利用者の明示の選択」として固めない＝アプリがこの機体に合わせて決め直す。
    /// </param>
    private void ShowFirstRun(
        string? notice = null,
        string? preselect = null,
        string? driverVersion = null,
        bool decideAgain = false)
    {
        _firstRunShown = true;
        var firstRun = _model.CreateFirstRun(openedForAcquisition: !decideAgain);
        if (notice is not null)
        {
            firstRun.Note(notice);
        }

        if (preselect is not null)
        {
            firstRun.Preselect(preselect, driverVersion);
        }

        try
        {
            var wizard = new FirstRunWizard(firstRun) { Owner = this, BeforeAsking = ComeForward };
            WatchActivation(wizard);
            _wizard = wizard;
            if (_quiet.OpensBehind(_model.Preparation.Snapshot()))
            {
                // 主窓の時と同じ＝後ろへ出す。ShowDialog は閉じるまで返らないので、出た直後の 1 手として積んでおく。
                wizard.ShowActivated = false;

                // 主窓と同じ＝描かれる前に並びを決めておく（下の 1 手は、出た後の念押し）。
                _ = new System.Windows.Interop.WindowInteropHelper(wizard).EnsureHandle();
                ForegroundWindows.SendBehind(this);
                ForegroundWindows.SendBehind(wizard);
                _ = Dispatcher.BeginInvoke(
                    () =>
                    {
                        // 出している間に用件が立って、もう前へ出た回は戻さない。
                        if (_quiet.OpensBehind(_model.Preparation.Snapshot()))
                        {
                            ForegroundWindows.SendBehind(this);
                            ForegroundWindows.SendBehind(wizard);
                        }
                    },
                    System.Windows.Threading.DispatcherPriority.Send);
            }
            else
            {
                _quiet.BeginOwnActivation();
                EndOwnActivationSoon();
            }

            wizard.ShowDialog();
        }
        catch
        {
            _model.WizardClosed(firstRun); // 窓を出せなかった＝利用者待ちのまま残さない
            throw;
        }
        finally
        {
            _wizard = null;
        }

        // ウィザードで変種・場所が変わりうる＝状態帯と話者を引き直す
        // （GPU メモリ欄の可否は状態帯の束縛が拾う＝low 6 の ⑸）。
        _model.ReapplySettings();
        _model.WizardClosed(firstRun);
        _model.Voices.Reload();
    }

    private void OnServerStateChanged(object? sender, ServerStateChangedEventArgs e) =>
        Dispatcher.BeginInvoke(() => _model.ApplyServerState(e.Current, e.Reason));

    /// <summary>
    /// 画面に出た 1 行が増えた＝当日のログ檔が生まれた（かもしれない）＝〔ログを開く〕を見直す。
    /// <b>ここは在否を見るだけ</b>で、檔を開きはしない。
    /// </summary>
    private void OnStatusPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(StatusViewModel.LogText))
        {
            return;
        }

        // 1 行は UI の糸から積むのが常だが、**釦は UI の糸でしか触れない**ので念のため渡す。
        if (Dispatcher.CheckAccess())
        {
            RefreshLogButton();
            return;
        }

        Dispatcher.BeginInvoke(() => RefreshLogButton());
    }

    private void OnServerLogLine(object? sender, ServerLogLineEventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            _model.AppendLog(e.Event.Line);
            RefreshLogButton();
        });

    // ===================== 状態の帯と歯車の層（v2.0 段 A・v2-spec.md §2-1）=====================

    /// <summary>
    /// 歯車＝「詳しい状態」と「このアプリについて」の層を開け閉てする。
    /// <b>別窓にしない</b>＝同じ窓の中の層なので、無人検分の root は主窓のままである。
    /// </summary>
    private void OnGearClick(object sender, RoutedEventArgs e) =>
        DetailOverlay.Visibility = DetailOverlay.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;

    private void OnDetailCloseClick(object sender, RoutedEventArgs e) =>
        DetailOverlay.Visibility = Visibility.Collapsed;

    /// <summary>
    /// 帯の「次の 1 手」（憲章 原則 6 の ⑶）。<b>何をするかは純関数が決め</b>
    /// （<see cref="BandText.For"/> が返す <see cref="BandActionKind"/>）、
    /// <b>窓はそれを実行するだけ</b>である。
    /// </summary>
    private async void OnBandActionClick(object sender, RoutedEventArgs e)
    {
        // **投げ捨てにしない**＝async void の中で漏れた例外はアプリごと落とす。
        // ここは 1 手を撃つだけの席なので、落ちた理由は帯とログに残して窓は生かす。
        try
        {
            await RunBandActionAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _model.AppendLog("次の 1 手が失敗しました：" + Mvvm.AsyncRelayCommand.Describe(ex));
        }
    }

    private async System.Threading.Tasks.Task RunBandActionAsync()
    {
        switch (_model.Status.BandAction)
        {
            case BandActionKind.Start:
                await _model.StartServerAsync().ConfigureAwait(true);
                break;

            case BandActionKind.Restart:
                await _model.StopServerAsync().ConfigureAwait(true);
                await _model.StartServerAsync().ConfigureAwait(true);
                break;

            case BandActionKind.FirstRun:
                ShowFirstRun();
                break;

            case BandActionKind.RebuildRuntime:
                await _model.RebuildRuntimeAsync().ConfigureAwait(true);
                break;

            case BandActionKind.OpenSettings:
                OpenSettingsAdvanced();
                break;

            case BandActionKind.PickGpu:
                FocusGpuPicker();
                break;

            case BandActionKind.OpenLog:
                OpenLog();
                break;

            case BandActionKind.OpenDriverPage:
                OpenExternal(BandText.DriverPageUrl);
                break;

            case BandActionKind.OpenGuide:
                OpenGuide();
                break;

            // Windows の設定のスマート アプリ コントロールの頁（decisions.md 140・v2.0.2）。
            // **連れて行くだけ**＝こちらは 1 つも切らない。頁の綴りが無い版のために
            // Windows セキュリティそのものへ落ちる道を持つ。
            case BandActionKind.OpenSmartAppControl:
                OpenSmartAppControlSettings();
                break;

            // 休止からの再開＝1 押し（両対応版）。頼むのは制御の口と同じ 1 本で、出所だけが違う。
            case BandActionKind.Wake:
                RequestWake();
                break;

            case BandActionKind.None:
            default:
                break;
        }
    }

    private void OnOpenLogClick(object sender, RoutedEventArgs e) => OpenLog();

    /// <summary>
    /// 設定 › 詳細を開く＝タブを選び、畳みを開く（釦を移した先へ利用者を連れて行く）。
    /// </summary>
    private void OpenSettingsAdvanced()
    {
        DetailOverlay.Visibility = Visibility.Collapsed;
        MainTabs.SelectedItem = SettingsTab;
        SettingsPage.OpenAdvanced();
    }

    /// <summary>
    /// 帯の「使う GPU」の一覧を開く（v2.2.1 で設定のタブから主窓へ移った）。
    /// 板が 1 枚だけで一覧を出していない回は、選び直せる所が 設定 › 詳細 にしか無いので、そちらへ連れて行く。
    /// </summary>
    private void FocusGpuPicker()
    {
        if (!GpuPickerCombo.IsVisible || !GpuPickerCombo.IsEnabled)
        {
            OpenSettingsAdvanced();
            return;
        }

        GpuPickerCombo.Focus();
        GpuPickerCombo.IsDropDownOpen = true;
    }

    /// <summary>
    /// 当日のログを<b>在り処ごと</b>開く（関連付けの無い機体でも必ず開く）。
    /// 檔が無い回は釦を出さないので、ここへは来ない。
    /// </summary>
    private void OpenLog()
    {
        var path = CurrentLogPath();
        if (path is null || !File.Exists(path))
        {
            _model.AppendLog(UiStrings.NoLogYet);
            RefreshLogButton();
            return;
        }

        SelectInExplorer(path);
    }

    /// <summary>1 つの檔を在り処ごと選んで開く（路が無い・檔が無い回は何もしない）。</summary>
    private void SelectInExplorer(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return;
        }

        StartShell("explorer.exe", "/select,\"" + path + "\"");
    }

    /// <summary>
    /// <b>報告用に記録を 1 檔へまとめる</b>（`v2-spec.md` §2-6＝「1 檔にまとめて<b>その檔の場所を
    /// 出すだけ</b>」・`v2-copy.md` §8 の 1 行）。
    /// <para>
    /// 集めるのは <c>AppPaths.LogDir</c> に在る記録の檔（新しい順に最大 5 日ぶん）。
    /// <b>送らない・開かない</b>＝出来た檔の路を返すだけで、送り先は隣の 1 行が指す
    /// （X の @yomiwakechan＝裁定 131）。まとめられなければ null。
    /// </para>
    /// </summary>
    private async System.Threading.Tasks.Task<string?> SaveReportLogAsync()
    {
        var facts = await _model.ReportFactsAsync().ConfigureAwait(true);
        try
        {
            var dir = AppServices.Paths.LogDir;
            if (!Directory.Exists(dir))
            {
                return null;
            }

            var sources = Directory.GetFiles(dir, "*.log")
                .Where(path => !Path.GetFileName(path)
                    .StartsWith(ReportPrefix, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase)
                .Take(5)
                .Reverse()
                .ToArray();

            if (sources.Length == 0)
            {
                return null;
            }

            var target = Path.Combine(
                dir,
                ReportPrefix + DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)
                + ".log");

            using (var writer = new StreamWriter(target, append: false, new UTF8Encoding(false)))
            {
                writer.WriteLine("# " + AboutViewModel.VersionText(_flavor));
                if (ReportEntry() is { Vendor: "amd" } board)
                {
                    // 画面の暗転やドライバの時間切れは、ドライバの版で切り分ける。板の名と 2 つの版を頭に置く。
                    writer.WriteLine(
                        "GPU: " + board.Name + "／ドライバ: "
                        + (Services.Gpu.DisplayDriverRegistry.FullVersion(
                               Services.Gpu.DisplayDriverRegistry.Read(), board.Name) ?? "-"));
                }

                foreach (var line in Services.Control.GpuReport.FileHeader(
                             AppServices.Settings.Variant, AppServices.Control?.Snapshot(), facts))
                {
                    writer.WriteLine(line);
                }

                foreach (var source in sources)
                {
                    writer.WriteLine();
                    writer.WriteLine("### " + Path.GetFileName(source));
                    writer.WriteLine(File.ReadAllText(source));
                }
            }

            _model.AppendLog(UiStrings.AboutReportSaved + target);
            RefreshLogButton();
            return target;
        }
        catch (IOException ex)
        {
            _model.AppendLog(UiStrings.AboutReportSaveFailed + "：" + ex.Message);
            return null;
        }
        catch (UnauthorizedAccessException ex)
        {
            _model.AppendLog(UiStrings.AboutReportSaveFailed + "：" + ex.Message);
            return null;
        }
    }

    /// <summary>まとめた檔の名の頭（自分自身を集め直さないための印）。</summary>
    private const string ReportPrefix = "report-";

    /// <summary>
    /// 困ったときの手引き（<c>docs\guide.md</c>）を開く。
    /// <para>
    /// <b>指すのは 1 檔である</b>（是正・2026-09-11・low 19）＝`v2-spec.md` §2-6 も
    /// <c>installer/irodori-tts-ywk.iss</c> の註も「〔使い方を見る〕が開くのは
    /// <c>docs\guide.md</c>」と書いているのに、ここは<b>置き場</b>を開いていた。
    /// 置き場には作る側の帳面（<c>README.md</c>）も並んでいるので、押した人がどれを読むのか
    /// 判らない。<b>檔を選んで開く</b>（<c>/select,</c>＝置き場を開いてその 1 檔を選んだ形＝
    /// <c>.md</c> の開き手が入っていない機体でも失敗しない）。
    /// 檔が無い機体（古い配布）は、これまでどおり置き場→記録の順に落ちる。
    /// </para>
    /// </summary>
    private void OpenGuide()
    {
        var docs = Path.Combine(AppServices.Paths.AppDir, "docs");
        var guide = Path.Combine(docs, GuideFileName);
        if (File.Exists(guide))
        {
            SelectInExplorer(guide);
            return;
        }

        if (Directory.Exists(docs))
        {
            StartShell("explorer.exe", "\"" + docs + "\"");
            return;
        }

        OpenLog();
    }

    /// <summary>利用者向けの 1 檔（<c>installer/irodori-tts-ywk.iss</c> の <c>[Files]</c> と同じ綴り）。</summary>
    private const string GuideFileName = "guide.md";

    private void OpenExternal(string url) => StartShell(url, null);

    /// <summary>
    /// スマート アプリ コントロールの頁を開く（<c>decisions.md</c> 140・v2.0.2）。
    /// <para>
    /// 開けなかったら Windows セキュリティそのものへ落ちる＝<b>押した釦が黙って何もしない形を作らない</b>。
    /// どちらも開けない機体は、<see cref="StartShell"/> が理由を記録へ落とす。
    /// </para>
    /// </summary>
    private void OpenSmartAppControlSettings()
    {
        if (TryStartShell(Services.Security.SmartAppControl.SettingsUri))
        {
            return;
        }

        StartShell(Services.Security.SmartAppControl.FallbackSettingsUri, null);
    }

    /// <summary>1 つ開いてみる（開けたら真・開けなければ<b>記録を汚さずに</b>偽）。</summary>
    private static bool TryStartShell(string target)
    {
        try
        {
            var info = new ProcessStartInfo(target) { UseShellExecute = true };
            using var started = Process.Start(info);
            return true;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>置き場を 1 つ開く（無ければ何もしない＝押せる釦が必ず失敗する形を作らない）。</summary>
    private void OpenFolder(string path)
    {
        if (Directory.Exists(path))
        {
            StartShell("explorer.exe", "\"" + path + "\"");
        }
    }

    private void StartShell(string target, string? arguments)
    {
        try
        {
            var info = new ProcessStartInfo(target) { UseShellExecute = true };
            if (arguments is not null)
            {
                info.Arguments = arguments;
            }

            using var started = Process.Start(info);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            _model.AppendLog("開けませんでした：" + ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            _model.AppendLog("開けませんでした：" + ex.Message);
        }
    }

    private static string? CurrentLogPath()
    {
        try
        {
            return LauncherLogFile.PathFor(AppServices.Paths.LogDir, DateTimeOffset.Now);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// <b>開けない釦は出さない</b>（v2-spec.md §2-1a）＝当日の記録が無い回は
    /// <c>IsEnabled=false</c> ではなく <c>Visibility</c> で消す。
    /// </summary>
    private void RefreshLogButton()
    {
        var path = CurrentLogPath();
        var exists = path is not null && File.Exists(path);
        OpenLogButton.Visibility = exists ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// 見張りが採った <c>/ywk/status</c> の標本（窓は読むだけ＝low 3）。
    /// <b>OS の GPU 計数も同じ回の物を読む</b>（裁定 110）＝見張りが標本の直後に置いた
    /// <see cref="IServerProcess.LatestOsGpuMemory"/> をそのまま配る。PDH を叩くのは
    /// <b>開設も collect も</b>見張りの糸で、UI の糸（ここ）では 1 度も走らない。
    /// </summary>
    private void OnStatusSampled(object? sender, StatusResponse e)
    {
        var osGpuMemory = AppServices.Server.LatestOsGpuMemory;
        var mainMemory = AppServices.Server.LatestMainMemory;
        Dispatcher.BeginInvoke(() => _model.ApplyStatusSample(e, osGpuMemory, mainMemory));
    }
}

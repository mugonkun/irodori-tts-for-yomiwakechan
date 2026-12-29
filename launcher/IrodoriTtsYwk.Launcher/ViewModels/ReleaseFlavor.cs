using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using IrodoriTtsYwk.Launcher.Contracts;

namespace IrodoriTtsYwk.Launcher.ViewModels;

/// <summary>どのリリースの配布樹の上で走っているか（裁定 5＝Radeon 版は別リリース）。</summary>
public enum ReleaseFlavor
{
    /// <summary>CUDA 版（cu130／cu126／cpu を選べる）。</summary>
    Cuda,

    /// <summary>Radeon 版（rocm-gfx1151／cpu だけ・CUDA の選択肢は出さない）。</summary>
    Radeon,
}

/// <summary>
/// <b>選択肢は配布樹が決める</b>（純関数）。
/// <para>
/// 初回取得ウィザードと設定画面が出す変種の一覧は、<b>その配布物に取得台帳が入っている変種</b>に
/// 限る＝<c>ledger/runtime-rocm-gfx1151.json</c> を持つ配布物は Radeon 版であり、
/// CUDA の選択肢を出してはならない（裁定 5＝出しても台帳が無いので取得が始まらない）。
/// 版の種類をアプリに焼き込まず樹から読むのは、同じ exe が両リリースで動くからである。
/// </para>
/// </summary>
public static class ReleaseFlavors
{
    /// <summary>
    /// 取得台帳の檔名（拡張子なし）の並びから判る変種（純関数）。
    /// <c>runtime-rocm-*</c> が 1 件でもあれば Radeon 版。
    /// </summary>
    public static ReleaseFlavor Detect(IEnumerable<string> ledgerNames)
    {
        ArgumentNullException.ThrowIfNull(ledgerNames);
        foreach (var name in ledgerNames)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var trimmed = name.Trim();
            if (trimmed.StartsWith("runtime-", StringComparison.OrdinalIgnoreCase)
                && RuntimeVariants.IsRocm(trimmed["runtime-".Length..]))
            {
                return ReleaseFlavor.Radeon;
            }
        }

        return ReleaseFlavor.Cuda;
    }

    /// <summary>UI に出す変種の並び（純関数）。</summary>
    // ---- 両対応版（裁定 168-2 の乙・2026-12-24）-----------------------------------------
    // **素性（どのインストーラで入れたか）と、動かし方（どの実行系を使うか）を切り離す**。
    // これまでは「導入先の台帳に Radeon 用が在れば Radeon 版」で両方を 1 度に決めていた。両対応版は
    // 台帳を全部入れるので、その決め方だと全員が Radeon 版になり、RTX の人が Radeon 用を落とす。
    //   素性＝インストーラが置く印（<see cref="MarkerFileName"/>）→ 導入先の名 →（片方の台帳しか無い
    //        旧い形の樹だけ）台帳 → もう出来ているデータの樹。データの置き場・錠・更新の行き先はこれで決まる。
    //   動かし方＝台帳に在る物のうち、**このパソコンに在る GPU の分**だけ（<see cref="RuntimeChoices"/>）。

    /// <summary>インストーラが導入先の根に置く印の檔名（中身は <c>cuda</c> か <c>radeon</c> の 1 語）。</summary>
    public const string MarkerFileName = "release-flavor.txt";

    /// <summary>
    /// インストーラが置いた印から素性を読む（無い・読めない・知らない語なら偽）。
    /// </summary>
    public static bool TryDetectFromMarker(string? appDir, out ReleaseFlavor flavor)
    {
        flavor = ReleaseFlavor.Cuda;
        if (string.IsNullOrWhiteSpace(appDir))
        {
            return false;
        }

        try
        {
            var path = Path.Combine(appDir, MarkerFileName);
            if (!File.Exists(path))
            {
                return false;
            }

            var word = File.ReadAllText(path).Trim();
            if (string.Equals(word, AppPaths.FlavorId(ReleaseFlavor.Radeon), StringComparison.OrdinalIgnoreCase))
            {
                flavor = ReleaseFlavor.Radeon;
                return true;
            }

            return string.Equals(word, AppPaths.FlavorId(ReleaseFlavor.Cuda), StringComparison.OrdinalIgnoreCase);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>台帳に RTX 用（cu130／cu126）と Radeon 用（rocm-*）の<b>両方</b>が在るか＝両対応版の樹。</summary>
    public static bool HasBothFamilies(IEnumerable<string> ledgerNames)
    {
        ArgumentNullException.ThrowIfNull(ledgerNames);
        var cuda = false;
        var rocm = false;
        foreach (var name in ledgerNames)
        {
            var variant = VariantOf(name);
            if (variant is null)
            {
                continue;
            }

            rocm |= RuntimeVariants.IsRocm(variant);
            cuda |= RuntimeVariants.IsCuda(variant);
        }

        return cuda && rocm;
    }

    /// <summary>
    /// 選べる動かし方（<b>純関数</b>）。
    /// <para>
    /// <b>片方の台帳しか無い樹（今までの版・開発の樹）は、今までどおり</b>＝素性の一覧と台帳の積
    /// （<see cref="AvailableChoices"/>）。GPU は見ない。
    /// </para>
    /// <para>
    /// <b>両対応版の樹</b>は、台帳に在る物のうち、<b>在る GPU の分だけ</b>を出す＝
    /// NVIDIA が在れば cu130・cu126／AMD が在れば rocm-*／CPU は最後に必ず。
    /// GPU を調べられなかった回（両方とも null）は全部を出す（隠して行き止まりにしない）。
    /// 調べた上で NVIDIA も AMD も居ない回は CPU だけ。
    /// </para>
    /// </summary>
    /// <param name="ledgerNames">導入先の台帳の檔名（拡張子なし）。</param>
    /// <param name="hasNvidia">NVIDIA の板が在るか（null＝調べられなかった）。</param>
    /// <param name="hasAmd">AMD の板が在るか（null＝調べられなかった）。</param>
    public static IReadOnlyList<string> RuntimeChoices(
        IEnumerable<string> ledgerNames, bool? hasNvidia, bool? hasAmd) =>
        RuntimeChoices(ledgerNames, hasNvidia, hasAmd, null);

    /// <param name="ledgerNames">導入先の台帳の檔名（拡張子なし）。</param>
    /// <param name="hasNvidia">NVIDIA の板が在るか（null＝調べられなかった）。</param>
    /// <param name="hasAmd">AMD の板が在るか（null＝調べられなかった）。</param>
    /// <param name="rocmVariants">
    /// 在る Radeon の世代に合う Radeon 用の一式（<see cref="RadeonGenerations"/> の表から）。
    /// null＝世代を見ていない（今までどおり gfx1151 の一式を出す）。空＝在る Radeon に合う一式が無い。
    /// </param>
    /// <param name="cpuFastExePresent">
    /// CPU（高速）の実行ファイルが在るか。真で、しかも一式の台帳と v5 のモデルの台帳が
    /// <paramref name="ledgerNames"/> に在る回だけ、CPU（高速）を従来の CPU の前に出す（GPU の有無は問わない＝
    /// GPU で問題が出た人も選べるように）。
    /// </param>
    public static IReadOnlyList<string> RuntimeChoices(
        IEnumerable<string> ledgerNames, bool? hasNvidia, bool? hasAmd, IReadOnlyList<string>? rocmVariants,
        bool cpuFastExePresent = false)
    {
        ArgumentNullException.ThrowIfNull(ledgerNames);
        var names = ledgerNames.Where(static n => !string.IsNullOrWhiteSpace(n)).Select(static n => n.Trim()).ToArray();
        if (!HasBothFamilies(names))
        {
            return WithCpuFast(AvailableChoices(Detect(names), names), names, cpuFastExePresent);
        }

        var present = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        var unknown = hasNvidia is null && hasAmd is null;
        var found = new List<string>(4);

        void Add(string variant)
        {
            if (present.Contains(RuntimeVariants.LedgerName(variant)))
            {
                found.Add(variant);
            }
        }

        if (unknown || hasNvidia == true)
        {
            Add(RuntimeVariants.Cu130);
            Add(RuntimeVariants.Cu126);
        }

        if (unknown)
        {
            // 調べられなかった回は、台帳に在る Radeon 用を全部出す（隠して行き止まりにしない）。
            foreach (var variant in RadeonGenerations.Variants)
            {
                Add(variant);
            }
        }
        else if (hasAmd == true)
        {
            foreach (var variant in rocmVariants ?? [RuntimeVariants.RocmGfx1151])
            {
                Add(variant);
            }
        }

        Add(RuntimeVariants.Cpu);
        return WithCpuFast(found.Count > 0 ? found : [RuntimeVariants.Cpu], names, cpuFastExePresent);
    }

    /// <summary>出せる回だけ、CPU（高速）を従来の CPU の前へ差し込む（<b>純関数</b>）。</summary>
    private static IReadOnlyList<string> WithCpuFast(
        IReadOnlyList<string> choices, IReadOnlyCollection<string> ledgerNames, bool exePresent)
    {
        if (!exePresent
            || !ledgerNames.Contains(
                RuntimeVariants.LedgerName(RuntimeVariants.CpuFast), StringComparer.OrdinalIgnoreCase)
            || !ledgerNames.Contains(
                Services.Ledger.LedgerFileNames.ModelsV5, StringComparer.OrdinalIgnoreCase))
        {
            return choices;
        }

        var list = choices.ToList();
        var cpu = list.FindIndex(static v => RuntimeVariants.IsCpu(v));
        list.Insert(cpu >= 0 ? cpu : list.Count, RuntimeVariants.CpuFast);
        return list;
    }

    private static string? VariantOf(string? ledgerName)
    {
        if (string.IsNullOrWhiteSpace(ledgerName))
        {
            return null;
        }

        var trimmed = ledgerName.Trim();
        return trimmed.StartsWith("runtime-", StringComparison.OrdinalIgnoreCase)
            ? trimmed["runtime-".Length..]
            : null;
    }

    public static IReadOnlyList<string> Choices(ReleaseFlavor flavor) => flavor switch
    {
        ReleaseFlavor.Radeon => RuntimeVariants.RadeonReleaseChoices,
        _ => RuntimeVariants.CudaReleaseChoices,
    };

    /// <summary>
    /// <b>実際に取得台帳が在る変種だけ</b>に絞る（純関数）。台帳の無い変種を選ばせない。
    /// 1 件も残らなければ <see cref="Choices"/> をそのまま返す（樹が読めなかった＝止めない）。
    /// </summary>
    public static IReadOnlyList<string> AvailableChoices(
        ReleaseFlavor flavor,
        IEnumerable<string> ledgerNames)
    {
        ArgumentNullException.ThrowIfNull(ledgerNames);
        var present = new HashSet<string>(
            ledgerNames.Where(static n => !string.IsNullOrWhiteSpace(n)).Select(static n => n.Trim()),
            StringComparer.OrdinalIgnoreCase);

        var filtered = Choices(flavor)
            .Where(v => present.Contains(RuntimeVariants.LedgerName(v)))
            .ToArray();

        return filtered.Length > 0 ? filtered : Choices(flavor);
    }

    // ---- 版の名札（裁定 109 → v2.0 段 F-1 で綴りを改めた）------------------------------
    // 司令官の逐語（2026-09-07）＝「『CUDA版とROCm版の区別』インストーラーが別のはずだが、アプリ名称も
    // (CUDA版)(ROCm版)としてデフォルトインストールフォルダも分けたい。……Windowタイトルも別に分ける。」
    // 所有者の指示（2026-09-10・憲章 §6-2 附録 4／`v2-spec.md` §9）＝**併記が正**である＝
    //   「（CUDA 版）」「（ROCm 版）」→ **「RTX（CUDA）」「Radeon（ROCm）」**。
    //   利用者は自分の機体の箱に書いてある語（RTX／Radeon）で選ぶのであって、CUDA／ROCm は
    //   どの箱にも書いていない。だから**利用者の語を先に置き、技術の語を括弧で添える**。
    // ここに置く理由＝exe は 1 本で両リリースを兼ねる（樹から読む）ので、名札も樹から導く純関数にする。
    // 内部の識別子（enum の Radeon・台帳名 runtime-rocm-*・Flavor id の radeon）は 1 字も変えない
    // ＝利用者に見せる名だけが「Radeon（ROCm）」である。
    //
    // **版の名札を綴るのはこの 1 箇所だけ**（`v2-plan.md` F-1 の規則）＝
    // `RuntimeVariants.ShortDisplayName` と `VariantGate.Label` の「CUDA」は**動かし方の短い名**で
    // あって版の名札ではない（同じ文で「動かし方」と「版」の名を混ぜない）。
    // インストーラ側の逐語は `installer/irodori-tts-ywk.iss` の MyAppName＝**同じ 2 語**である。

    /// <summary>版に依らないアプリの名（表示名の幹）。</summary>
    public const string AppBaseName = "irodori-TTS for 読み分けちゃん";

    /// <summary>幹と版の名札のあいだの飾り（全角ダッシュ＝インストーラの表示名と 1 字も違えない）。</summary>
    public const string Separator = " － ";

    /// <summary>版の名札（<c>RTX（CUDA）</c>／<c>Radeon（ROCm）</c>・純関数）。</summary>
    public static string FlavorLabel(ReleaseFlavor flavor) => flavor switch
    {
        ReleaseFlavor.Radeon => "Radeon（ROCm）",
        _ => "RTX（CUDA）",
    };

    /// <summary>
    /// 幹に版の名札を足す（<c>幹 － RTX（CUDA）</c>）。
    /// <b>括弧では飾らない</b>＝名札そのものが括弧を持つので「…（RTX（CUDA））」と二重になる。
    /// </summary>
    public static string Decorate(string baseName, ReleaseFlavor flavor)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseName);
        return baseName + Separator + FlavorLabel(flavor);
    }

    // **窓の題に版の名札を付けない**（司令官の裁定 2026-12-24 夜・decisions.md 168-2 ⑵）＝
    // 題は「irodori-TTS for 読み分けちゃん」だけ。両対応版では 1 つのアプリが RTX も Radeon も動かすので、
    // 題が「Radeon（ROCm）」と名乗ると嘘になる。いま使っている GPU の名前は、窓の中（帯・設定）に出す。
    // 引数は残す（呼び手を動かさない）が、読まない。
    public static string AppTitle(ReleaseFlavor flavor) => AppBaseName;

    public static string WizardTitle(ReleaseFlavor flavor) => WizardBaseName;

    /// <summary>はじめの準備の窓の題。</summary>
    public const string WizardBaseName = "はじめの準備";

    // トレイの吹き出し（TrayBaseName／TrayText）は裁定 124 で消えた＝常駐しないので
    // NotifyIcon も 63 字の枠も無い。状態の日本語は StatusViewModel.StateLabel が 1 箇所で綴る。

    /// <summary>配布樹の <c>ledger/</c> を読んで版を決める（薄い殻＝読めなければ RTX（CUDA））。</summary>
    public static ReleaseFlavor DetectFrom(string? ledgerDir) =>
        string.IsNullOrWhiteSpace(ledgerDir)
            ? ReleaseFlavor.Cuda
            : Detect(LedgerNames(ledgerDir));

    /// <summary>
    /// <b>読めたときだけ真</b>で版を返す（<c>decisions.md</c> 133・是正・2026-09-11）。
    /// <para>
    /// <see cref="DetectFrom"/> は <c>ledger/</c> が無い・読めない回も <see cref="ReleaseFlavor.Cuda"/> を
    /// 返す＝<b>「空を読んだ」と「CUDA だと判った」が同じ顔になる</b>。名札しか決めていなかった頃
    /// （裁定 109）は無害だったが、いまは<b>データ樹・単一起動の錠・移送の行き先</b>がこの 1 値で決まる＝
    /// Radeon 機で <c>ledger/</c> の読みが 1 度こければ CUDA の樹で起動し、未移送の共有樹を
    /// <b>CUDA の樹へ移してしまう</b>（Radeon 版は二度と見ないし、Radeon の撤去でも消えない）。
    /// だから「判らなかった」を呼び手へ返す口を分ける（<see cref="Contracts.AppPaths.FromEnvironment"/>）。
    /// </para>
    /// </summary>
    /// <param name="ledgerDir">配布樹の <c>ledger/</c>。</param>
    /// <param name="flavor">判った版（偽のときは <see cref="ReleaseFlavor.Cuda"/>）。</param>
    /// <returns>台帳が 1 檔でも読めたか（＝この判定を信じてよいか）。</returns>
    public static bool TryDetectFrom(string? ledgerDir, out ReleaseFlavor flavor)
    {
        flavor = ReleaseFlavor.Cuda;
        if (string.IsNullOrWhiteSpace(ledgerDir))
        {
            return false;
        }

        var names = LedgerNames(ledgerDir);
        if (names.Count == 0)
        {
            return false; // 無い／読めない＝**CUDA だと判ったことにはしない**
        }

        // **両方の台帳が在る樹（両対応版）では、台帳は素性を語らない**＝印か導入先の名に任せる。
        if (HasBothFamilies(names))
        {
            return false;
        }

        flavor = Detect(names);
        return true;
    }

    /// <summary>
    /// 導入先の名から版を当てる（<b>純関数</b>＝<c>.iss</c> の <c>MyDirName</c> は版ごと＝
    /// <c>irodori-tts-ywk-cuda</c>／<c>…-radeon</c>）。<see cref="TryDetectFrom"/> が黙った回の 1 段目の控え。
    /// </summary>
    public static bool TryDetectFromDirectoryName(string? installDir, out ReleaseFlavor flavor)
    {
        flavor = ReleaseFlavor.Cuda;
        if (string.IsNullOrWhiteSpace(installDir))
        {
            return false;
        }

        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(installDir.Trim()));
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        if (name.EndsWith("-" + Contracts.AppPaths.FlavorId(ReleaseFlavor.Radeon), StringComparison.OrdinalIgnoreCase))
        {
            flavor = ReleaseFlavor.Radeon;
            return true;
        }

        return name.EndsWith("-" + Contracts.AppPaths.FlavorId(ReleaseFlavor.Cuda), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>配布樹の <c>ledger/</c> を読む（薄い殻＝檔が読めなければ CUDA 版として振る舞う）。</summary>
    public static IReadOnlyList<string> LedgerNames(string ledgerDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ledgerDir);
        try
        {
            return Directory.Exists(ledgerDir)
                ? Directory.GetFiles(ledgerDir, "*.json")
                    .Select(Path.GetFileNameWithoutExtension)
                    .Where(static n => !string.IsNullOrWhiteSpace(n))
                    .Select(static n => n!)
                    .ToArray()
                : [];
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }
}

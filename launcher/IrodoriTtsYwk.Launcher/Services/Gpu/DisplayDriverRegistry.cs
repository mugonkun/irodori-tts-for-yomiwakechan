using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Win32;

namespace IrodoriTtsYwk.Launcher.Services.Gpu;

/// <summary>Windows が控えている、画面のドライバ 1 つ分。</summary>
/// <param name="Description">板の名前（<c>DriverDesc</c>＝「使う GPU」に出る名前と同じ）。</param>
/// <param name="DriverVersion">Windows の版（<c>32.0.32031.5009</c> の形）。</param>
/// <param name="RadeonSoftwareVersion">AMD のソフトの版（<c>26.12.1</c> の形・Radeon だけ）。</param>
public sealed record DisplayDriverInfo(string Description, string? DriverVersion, string? RadeonSoftwareVersion);

/// <summary>
/// <b>Radeon のドライバの版を、報告に載せるために読む</b>（司令官の指示 2026-12-30＝問題はユーザーレポートで回収する）。
/// <para>
/// 板の一覧のドライバの版は <c>nvidia-smi</c> の道でしか埋まらないので、Radeon の〔結果の知らせ方〕は
/// 「ドライバ: -」になっていた（v2.2.2 の候補を RX 7600 に入れて気づいた）。画面の暗転やドライバの時間切れは
/// ドライバの版に左右されるので、版が無い報告は切り分けに使えない。
/// </para>
/// <para>
/// 読む所＝画面のアダプタのクラスの控え（<c>HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-…}\NNNN</c>）。
/// 管理者でなくても読める。<b>読めない・無い回は空を返す</b>（報告は今までどおり「-」になるだけ）。
/// </para>
/// </summary>
public static class DisplayDriverRegistry
{
    private const string ClassKey =
        @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

    /// <summary>この PC の画面のドライバの控えを全部読む（例外は飲んで、読めた分だけ返す）。</summary>
    public static IReadOnlyList<DisplayDriverInfo> Read()
    {
        var found = new List<DisplayDriverInfo>();
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(ClassKey);
            if (root is null)
            {
                return found;
            }

            foreach (var name in root.GetSubKeyNames())
            {
                // 板ごとの鍵は 4 桁の数字。ほかの鍵（Properties など）は、開けない事が在る。
                if (name.Length != 4 || !name.All(char.IsAsciiDigit))
                {
                    continue;
                }

                try
                {
                    using var key = root.OpenSubKey(name);
                    if (key?.GetValue("DriverDesc") is string description && !string.IsNullOrWhiteSpace(description))
                    {
                        found.Add(new DisplayDriverInfo(
                            description.Trim(),
                            Text(key.GetValue("DriverVersion")),
                            Text(key.GetValue("RadeonSoftwareVersion"))));
                    }
                }
                catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException
                                               or System.IO.IOException)
                {
                    // 1 つ読めなくても、ほかの板の分は返す。
                }
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException
                                       or System.IO.IOException)
        {
            // 読めない PC では、報告の「ドライバ」は今までどおり「-」になる。
        }

        return found;
    }

    /// <summary>
    /// 短いまとめに載せる版（<b>純関数</b>）＝AMD のソフトの版（利用者が知っている数字）が在ればそれ、無ければ Windows の版。
    /// 同じ名前の板が見つからなければ null。
    /// </summary>
    public static string? ShortVersion(IReadOnlyList<DisplayDriverInfo> drivers, string? adapterName) =>
        Find(drivers, adapterName) is { } driver
            ? driver.RadeonSoftwareVersion ?? driver.DriverVersion
            : null;

    /// <summary>保存するファイルに載せる版（<b>純関数</b>）＝両方（<c>26.12.1（32.0.32031.5009）</c>）。</summary>
    public static string? FullVersion(IReadOnlyList<DisplayDriverInfo> drivers, string? adapterName)
    {
        if (Find(drivers, adapterName) is not { } driver)
        {
            return null;
        }

        if (driver.RadeonSoftwareVersion is null)
        {
            return driver.DriverVersion;
        }

        return driver.DriverVersion is null
            ? driver.RadeonSoftwareVersion
            : string.Format(
                CultureInfo.InvariantCulture, "{0}（{1}）", driver.RadeonSoftwareVersion, driver.DriverVersion);
    }

    private static DisplayDriverInfo? Find(IReadOnlyList<DisplayDriverInfo> drivers, string? adapterName)
    {
        ArgumentNullException.ThrowIfNull(drivers);
        if (string.IsNullOrWhiteSpace(adapterName))
        {
            return null;
        }

        var wanted = adapterName.Trim();
        return drivers.FirstOrDefault(d => string.Equals(d.Description, wanted, StringComparison.OrdinalIgnoreCase));
    }

    private static string? Text(object? value) =>
        value is string text && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
}

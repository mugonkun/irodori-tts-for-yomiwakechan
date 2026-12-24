using System;
using System.Globalization;
using System.Runtime.InteropServices;

namespace IrodoriTtsYwk.Launcher.Services.Gpu;

/// <summary>
/// <b>メインモニタが繋がっている板</b>を読む（両対応版・司令官の裁定 2026-12-24）。
/// <para>
/// はじめに選んでおく GPU の決まりの 2 つ目＝「同じ条件なら、メインモニタと繋げられていない物」のための 1 手。
/// Windows の表示デバイスの一覧（<c>EnumDisplayDevices</c>）で、<c>PRIMARY_DEVICE</c> の札が付いた物の
/// <c>DeviceID</c>（<c>PCI\VEN_10DE&amp;DEV_2204&amp;…</c>）から PCI の素性を取り出す。
/// </para>
/// <para>
/// <b>取れない回は null</b>＝遠隔操作の仮想ディスプレイが主になっている・モニタが無い・綴りが読めない。
/// そのときは決まりの 3 つ目（どちらでもよい＝一覧の並びの先）へ落ちる。<b>投げない。</b>
/// </para>
/// </summary>
public static class PrimaryDisplay
{
    private const int DisplayDevicePrimaryDevice = 0x4;

    /// <summary>メインモニタが繋がっている板の（ベンダ・デバイス）。取れなければ null。</summary>
    public static (uint VendorId, uint DeviceId)? Read()
    {
        try
        {
            for (uint index = 0; index < 64; index++)
            {
                var device = new DisplayDevice { cb = Marshal.SizeOf<DisplayDevice>() };
                if (!EnumDisplayDevices(null, index, ref device, 0))
                {
                    break;
                }

                if ((device.StateFlags & DisplayDevicePrimaryDevice) != 0)
                {
                    return Parse(device.DeviceID);
                }
            }
        }
        catch (DllNotFoundException)
        {
        }
        catch (EntryPointNotFoundException)
        {
        }

        return null;
    }

    /// <summary><c>PCI\VEN_10DE&amp;DEV_2204&amp;SUBSYS_…</c> から 2 つの番号を取り出す（<b>純関数</b>）。</summary>
    public static (uint VendorId, uint DeviceId)? Parse(string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
        {
            return null;
        }

        var vendor = Field(deviceId, "VEN_");
        var device = Field(deviceId, "DEV_");
        return vendor is uint v && device is uint d ? (v, d) : null;
    }

    private static uint? Field(string text, string marker)
    {
        var at = text.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (at < 0 || at + marker.Length + 4 > text.Length)
        {
            return null;
        }

        return uint.TryParse(
            text.AsSpan(at + marker.Length, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevices(
        string? lpDevice, uint iDevNum, ref DisplayDevice lpDisplayDevice, uint dwFlags);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int cb;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;

        public int StateFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }
}

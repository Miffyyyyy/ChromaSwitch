using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace ChromaSwitch.Core;

/// <summary>
/// Reads the desktop color sliders the NVIDIA Control Panel saved for each monitor.
/// NVCP keeps them per monitor under HKCU\Software\NVIDIA Corporation\Global\NVTweak\Devices\&lt;id&gt;\Color:
///   3538946–3538948  brightness R, G, B
///   3538949–3538951  contrast   R, G, B
///   3538952–3538954  gamma      R, G, B
/// Brightness/contrast are stored as 80–120 (0–100 %, 100 = 50 %), gamma ×100.
/// The &lt;id&gt; isn't derivable from public monitor data, so when several monitors have
/// entries the most recently adjusted one is used.
/// </summary>
public static class NvcpImport
{
    const string DevicesKey = @"Software\NVIDIA Corporation\Global\NVTweak\Devices";
    const int FirstValue = 3538946;

    public sealed record Entry(string DeviceId, DateTime LastWriteUtc, ChannelValues Red, ChannelValues Green, ChannelValues Blue)
    {
        public bool IsNeutral => Red.IsNeutral && Green.IsNeutral && Blue.IsNeutral;

        public string Describe()
        {
            var s = new ColorSettings { Red = Red, Green = Green, Blue = Blue };
            return s.Describe();
        }
    }

    public static double ToPercent(int stored) => Math.Clamp(Math.Round(50 + (stored - 100) * 2.5), 0, 100);
    public static double ToGamma(int stored) => Math.Clamp(stored / 100.0, ChannelValues.MinGamma, ChannelValues.MaxGamma);

    public static List<Entry> ReadAll()
    {
        var list = new List<Entry>();
        try
        {
            using var devices = Registry.CurrentUser.OpenSubKey(DevicesKey);
            if (devices == null) return list;
            foreach (var id in devices.GetSubKeyNames())
            {
                using var color = devices.OpenSubKey(id + @"\Color");
                if (color == null) continue;
                int? Read(int offset) => color.GetValue((FirstValue + offset).ToString()) is int v ? v : null;
                if (Enumerable.Range(0, 9).Any(i => Read(i) == null)) continue;

                ChannelValues Channel(int ch) => new()
                {
                    Brightness = ToPercent(Read(ch)!.Value),
                    Contrast = ToPercent(Read(3 + ch)!.Value),
                    Gamma = ToGamma(Read(6 + ch)!.Value),
                };
                list.Add(new Entry(id, LastWrite(color), Channel(0), Channel(1), Channel(2)));
            }
        }
        catch (Exception ex) { Services.Logger.Error("Reading NVIDIA Control Panel settings failed", ex); }
        return list;
    }

    /// <summary>The entry to import: the most recently adjusted non-neutral one, else the most recent.</summary>
    public static Entry? Best()
    {
        var all = ReadAll();
        return all.Where(e => !e.IsNeutral).OrderByDescending(e => e.LastWriteUtc).FirstOrDefault()
               ?? all.OrderByDescending(e => e.LastWriteUtc).FirstOrDefault();
    }

    public static bool HasCustomSettings() => ReadAll().Any(e => !e.IsNeutral);

    [DllImport("advapi32.dll")]
    static extern int RegQueryInfoKey(SafeRegistryHandle hKey, IntPtr cls, IntPtr clsLen, IntPtr reserved, IntPtr subKeys, IntPtr maxSubKeyLen,
        IntPtr maxClassLen, IntPtr values, IntPtr maxValueNameLen, IntPtr maxValueLen, IntPtr securityDescriptor, out long lastWriteTime);

    static DateTime LastWrite(RegistryKey key)
    {
        try { return RegQueryInfoKey(key.Handle, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, out long ft) == 0 ? DateTime.FromFileTimeUtc(ft) : DateTime.MinValue; }
        catch { return DateTime.MinValue; }
    }
}

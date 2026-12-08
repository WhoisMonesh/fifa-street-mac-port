using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FifaStreetLauncher.MacOS;

// Screen sizes, refresh rates, monitors and GPU name from macOS system_profiler SPDisplaysDataType.
internal static partial class Displays
{
    private static readonly string[] CommonSizes = { "3840x2160", "2560x1440", "1920x1080", "1600x900", "1366x768", "1280x720" };

    [GeneratedRegex(@"(\d+)\s*x\s*(\d+)(?:\s*@\s*([0-9.]+)\s*Hz)?", RegexOptions.IgnoreCase)]
    private static partial Regex ResolutionMatch();

    public static (string[] Sizes, string[] Rates, string[] Monitors, string Gpu) Detect()
    {
        var sizes = new List<string>();
        var rates = new SortedSet<int>(Comparer<int>.Create((a, b) => b.CompareTo(a)));
        var monitors = new List<string>();
        string current = "";
        int currentRate = 0;
        string gpu = "Apple GPU / Metal";

        try
        {
            using var sp = Process.Start(new ProcessStartInfo("system_profiler", "SPDisplaysDataType -json")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false
            });
            if (sp != null)
            {
                string json = sp.StandardOutput.ReadToEnd();
                sp.WaitForExit(4000);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("SPDisplaysDataType", out var gpus) && gpus.ValueKind == JsonValueKind.Array)
                {
                    foreach (var g in gpus.EnumerateArray())
                    {
                        if (g.TryGetProperty("sppci_model", out var model) && model.ValueKind == JsonValueKind.String &&
                            !string.IsNullOrWhiteSpace(model.GetString()))
                        {
                            gpu = model.GetString()!.Trim();
                        }
                        if (!g.TryGetProperty("spdisplays_ndrvs", out var displays) || displays.ValueKind != JsonValueKind.Array) continue;
                        foreach (var d in displays.EnumerateArray())
                        {
                            string name = d.TryGetProperty("_name", out var nv) && nv.ValueKind == JsonValueKind.String
                                ? nv.GetString() ?? $"Display {monitors.Count}"
                                : $"Display {monitors.Count}";
                            bool main = d.TryGetProperty("spdisplays_main", out var mv) && mv.ValueKind == JsonValueKind.String &&
                                        mv.GetString() == "spdisplays_yes";
                            monitors.Add($"{monitors.Count}: {name}{(main ? " • Primary" : "")}");

                            foreach (string key in new[] { "_spdisplays_resolution", "_spdisplays_pixels" })
                            {
                                if (!d.TryGetProperty(key, out var rv) || rv.ValueKind != JsonValueKind.String) continue;
                                var m = ResolutionMatch().Match(rv.GetString() ?? "");
                                if (!m.Success) continue;
                                string res = $"{m.Groups[1].Value}x{m.Groups[2].Value}";
                                if (!sizes.Contains(res)) sizes.Add(res);
                                if (main && current.Length == 0 && key == "_spdisplays_resolution") current = res;
                                if (m.Groups[3].Success && double.TryParse(m.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double hz))
                                {
                                    int r = (int)Math.Round(hz);
                                    if (r >= 24) rates.Add(r);
                                    if (main && currentRate == 0) currentRate = r;
                                }
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or JsonException)
        {
            Debug.WriteLine(ex.Message);
        }

        var list = new List<string>(sizes);
        foreach (string s in CommonSizes)
            if (!list.Contains(s)) list.Add(s);
        if (current.Length > 0) { list.Remove(current); list.Insert(0, current); }
        if (rates.Count == 0) foreach (int r in new[] { 120, 60 }) rates.Add(r);
        var rateList = rates.Select(r => r.ToString(CultureInfo.InvariantCulture)).ToList();
        if (currentRate > 0)
        {
            string cr = currentRate.ToString(CultureInfo.InvariantCulture);
            rateList.Remove(cr);
            rateList.Insert(0, cr);
        }
        if (monitors.Count == 0) monitors.Add("0: Primary");
        return (list.ToArray(), rateList.ToArray(), monitors.ToArray(), gpu);
    }
}

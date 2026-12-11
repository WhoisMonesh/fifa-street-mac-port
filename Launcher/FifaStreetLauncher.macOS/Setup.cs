using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FifaStreetLauncher.MacOS;

// First run (no ReStreet folder yet): installs ReStreet natively on macOS using BuildFifaStreet.sh (when the
// repository build tools are present) or through CrossOver / Whisky / Wine using the release setup.
internal sealed partial class Setup : IPageHost
{
    private const string Repo = "WhoisMonesh/fifa-street-mac-port";
    private const string FallbackSetupRepo = "samuelit0davila/fifa-street-pc-port";

    private static readonly (string Name, string Address)[] Regions =
    {
        ("Europe", "restreet-pt.duckdns.org"), ("South America", "216.238.113.7"),
    };

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9 _-]{1,13}[A-Za-z0-9_-]\z")]
    private static partial Regex OnlineName();

    [GeneratedRegex(@"^\[(\d+)%\]\s*(.*)$")]
    private static partial Regex ProgressLine();

    private readonly object sync = new();
    private readonly List<MacRunner.WineInstall> wineRunners = MacRunner.FindWineRunners();
    private readonly string? buildScript = MacRunner.FindNativeBuildScript();
    private string iso = FindIso() ?? "";
    private string target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Games", "ReStreet");
    private string name = "";
    private int region;
    private int mode; // 0 = Native macOS (ReXGlue), 1 = CrossOver / Wine
    private string stage = "";
    private int percent = -1;
    private string error = "";
    private bool busy, done;
    private readonly List<string> log = new();

    public bool Busy { get { lock (sync) return busy; } }
    public PageServer? Page { get; set; }
    public Func<string, string, Task<string?>>? PickFile { get; set; }
    public Func<string, string, Task<string?>>? PickFolder { get; set; }
    public Action? CloseWindow { get; set; }

    public Setup()
    {
        mode = buildScript != null ? 0 : 1;
    }

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private static string? FindIso()
    {
        var folders = new[] { "Downloads", "Desktop", "Games", "" }
            .Select(f => Path.Combine(Home, f)).Where(Directory.Exists);
        foreach (string dir in folders)
        {
            try
            {
                var isos = Directory.GetFiles(dir, "*.iso").Concat(Directory.GetFiles(dir, "*.ISO")).ToList();
                string? fifa = isos.FirstOrDefault(f => Path.GetFileName(f).Contains("fifa", StringComparison.OrdinalIgnoreCase));
                if (fifa != null) return fifa;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex.Message); }
        }
        return null;
    }

    public void OnMessage(string json)
    {
        JsonElement m;
        try { using var doc = JsonDocument.Parse(json); m = doc.RootElement.Clone(); }
        catch (JsonException) { return; }
        string Str(string p) => m.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        switch (Str("cmd"))
        {
            case "pickIso": _ = Pick(true); return;
            case "pickTarget": _ = Pick(false); return;
            case "set":
                lock (sync)
                {
                    if (busy) break;
                    if (m.TryGetProperty("name", out _)) name = Str("name").Trim();
                    if (m.TryGetProperty("iso", out _)) iso = Str("iso").Trim();
                    if (m.TryGetProperty("target", out _)) target = Str("target").Trim();
                    if (m.TryGetProperty("region", out var r) && r.TryGetInt32(out int ri) && ri >= 0 && ri < Regions.Length) region = ri;
                    if (m.TryGetProperty("mode", out var md) && md.TryGetInt32(out int mi) && mi is 0 or 1) mode = mi;
                }
                break;
            case "install": _ = Task.Run(Install); return;
            case "play": OpenLauncher(); return;
            case "close": CloseWindow?.Invoke(); return;
            case "state": break;
        }
        Push();
    }

    private async Task Pick(bool isoFile)
    {
        var picker = isoFile ? PickFile : PickFolder;
        if (picker == null) return;
        string start;
        lock (sync) start = Path.GetDirectoryName(isoFile ? iso : target) is { Length: > 0 } d && Directory.Exists(d) ? d : Home;
        string? chosen = await picker(isoFile ? "Choose your FIFA Street (Xbox 360) ISO" : "Choose where to install ReStreet", start);
        if (string.IsNullOrEmpty(chosen)) return;
        lock (sync)
        {
            if (isoFile) iso = chosen;
            else target = Directory.Exists(chosen) && Directory.EnumerateFileSystemEntries(chosen).Any() ? Path.Combine(chosen, "ReStreet") : chosen;
        }
        Push();
    }

    private (bool Ok, string Text) RunnerStatus()
    {
        if (mode == 0)
        {
            return buildScript != null
                ? (true, "Native macOS build (ReXGlue + MoltenVK)")
                : (false, "BuildFifaStreet.sh was not found beside the launcher; switch to CrossOver / Wine or run from the source repo.");
        }
        return wineRunners.Count > 0
            ? (true, wineRunners[0].Name)
            : (false, "CrossOver, Whisky, or Wine was not found. Install CrossOver/Wine, or choose Native macOS build.");
    }

    public void Push()
    {
        string json;
        lock (sync)
        {
            var (runnerOk, runnerText) = RunnerStatus();
            json = JsonSerializer.Serialize(new
            {
                type = "setup", iso, target, name, region, mode,
                modes = new[] { "Native macOS (ReXGlue / MoltenVK)", "Windows release via CrossOver / Wine" },
                regions = Regions.Select(r => r.Name).ToArray(),
                runner = runnerText, runnerOk,
                stage, percent, error, busy, done, log = log.TakeLast(8).ToArray(),
                version = "V" + typeof(Setup).Assembly.GetName().Version!.ToString(3),
            });
        }
        Page?.Send(json);
    }

    private void Step(string text, int pct = -1)
    {
        lock (sync)
        {
            stage = text;
            if (pct >= 0) percent = pct;
            log.Add(text);
        }
        Push();
    }

    private string? Check()
    {
        var (runnerOk, runnerText) = RunnerStatus();
        if (!runnerOk) return runnerText;
        if (!File.Exists(iso)) return "Choose your FIFA Street (Xbox 360) ISO file.";
        if (!OnlineName().IsMatch(name)) return "Choose an online name with 3 to 15 letters, numbers, spaces, _ or -.";
        if (string.IsNullOrWhiteSpace(target) || !Path.IsPathRooted(target)) return "Choose the folder to install ReStreet to.";
        if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
            return InstallFolder.IsInstall(target) ? "ReStreet is already installed there. Pick another folder." : "That folder is not empty. Pick a new or empty folder.";
        try
        {
            string probe = Path.GetFullPath(target);
            while (!Directory.Exists(probe)) probe = Path.GetDirectoryName(probe)!;
            if (new DriveInfo(probe).AvailableFreeSpace < 12L * 1024 * 1024 * 1024) return "Not enough free space there: about 12 GB are needed.";
        }
        catch (Exception ex) when (ex is IOException or ArgumentException) { Debug.WriteLine(ex.Message); }
        return null;
    }

    private async Task Install()
    {
        lock (sync)
        {
            if (busy || done) return;
            error = Check() ?? "";
            if (error.Length > 0) { Push(); return; }
            busy = true;
            percent = 0;
            log.Clear();
        }
        Push();
        bool createdTarget = !Directory.Exists(target);
        try
        {
            Directory.CreateDirectory(Path.GetFullPath(target));
            if (mode == 0)
            {
                await RunNativeBuild();
            }
            else
            {
                string setupExe = await GetSetup();
                await RunWineSetup(setupExe);
            }
            Step("Copying the macOS launcher", 98);
            string macDir = Path.Combine(target, "macOS");
            string? appBundle = AppContext.BaseDirectory.Contains(".app/Contents/MacOS", StringComparison.Ordinal)
                ? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", ".."))
                : null;
            if (appBundle != null && Directory.Exists(appBundle))
            {
                string targetApp = Path.Combine(macDir, "ReStreet.app");
                CopyFolder(appBundle, targetApp);
                MacAppBundle.Create(Path.Combine(targetApp, "Contents", "MacOS", "restreet-launcher"), target);
            }
            else
            {
                CopyFolder(AppContext.BaseDirectory, macDir);
                MacAppBundle.Create(Path.Combine(macDir, "restreet-launcher"), target);
            }
            EnsureOnlineConfig();
            InstallFolder.Save(target);
            Step("ReStreet is installed. Press PLAY to open the launcher.", 100);
            lock (sync) done = true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or HttpRequestException
                                       or TaskCanceledException or System.ComponentModel.Win32Exception or JsonException)
        {
            if (createdTarget && Directory.Exists(target) && !InstallFolder.IsInstall(target))
            {
                try { Directory.Delete(target, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            lock (sync) error = ex.Message;
        }
        finally
        {
            lock (sync) busy = false;
            Push();
        }
    }

    private async Task RunNativeBuild()
    {
        if (buildScript == null) throw new InvalidOperationException("BuildFifaStreet.sh was not found.");
        Step("Building native macOS binaries from ISO (first build takes 15-30 min)...", 5);
        var info = new ProcessStartInfo("/bin/bash")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        info.ArgumentList.Add(buildScript);
        info.ArgumentList.Add("--iso");
        info.ArgumentList.Add(iso);
        info.ArgumentList.Add("--output");
        info.ArgumentList.Add(target);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start BuildFifaStreet.sh.");
        var stderrLines = new List<string>();
        var stderrTask = Task.Run(async () =>
        {
            while (!process.StandardError.EndOfStream)
            {
                string? errLine = await process.StandardError.ReadLineAsync();
                if (!string.IsNullOrWhiteSpace(errLine)) stderrLines.Add(errLine.Trim());
            }
        });
        while (!process.StandardOutput.EndOfStream)
        {
            string? line = await process.StandardOutput.ReadLineAsync();
            if (string.IsNullOrWhiteSpace(line)) continue;
            var p = ProgressLine().Match(line.Trim());
            if (p.Success) Step(p.Groups[2].Value, Math.Clamp(int.Parse(p.Groups[1].Value), 5, 96));
            else Step(line.Trim());
        }
        await stderrTask;
        await process.WaitForExitAsync();
        if (process.ExitCode != 0 || !InstallFolder.HasNativeBinary(target))
        {
            string? explicitErr = stderrLines.LastOrDefault(l => l.StartsWith("ERROR:", StringComparison.Ordinal));
            string detail = explicitErr ?? (stderrLines.Count > 0 ? string.Join(" ", stderrLines.TakeLast(4)) : "check build log.");
            throw new InvalidOperationException("Native macOS build failed: " + detail);
        }
    }

    internal static Version SetupVersion(string file)
    {
        string name = Path.GetFileName(file);
        return name.StartsWith("ReStreet-", StringComparison.Ordinal) && name.EndsWith("-Setup.exe", StringComparison.Ordinal) &&
               Version.TryParse(name["ReStreet-".Length..^"-Setup.exe".Length], out var v) ? v : new Version(0, 0);
    }

    private static string? NewestSetup(IEnumerable<string> dirs) =>
        dirs.Where(Directory.Exists).SelectMany(d => Directory.GetFiles(d, "ReStreet-*-Setup.exe")).MaxBy(SetupVersion);

    private async Task<string> GetSetup()
    {
        string? beside = NewestSetup(new[] { AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "..") });
        if (beside != null) { Step("Using " + Path.GetFileName(beside), 1); return beside; }
        string[] downloads = { Path.Combine(Home, "Downloads"), Path.Combine(Home, "Desktop") };
        Step("Looking for the latest ReStreet release", 1);
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ReStreet-macOS-Launcher");
        string? releaseJson = null;
        foreach (string repo in new[] { Repo, FallbackSetupRepo })
        {
            try
            {
                string candidate = await http.GetStringAsync($"https://api.github.com/repos/{repo}/releases/latest");
                if (candidate.Contains("-Setup.exe", StringComparison.Ordinal))
                {
                    releaseJson = candidate;
                    break;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                Debug.WriteLine(ex.Message);
            }
        }
        if (releaseJson == null)
        {
            if (NewestSetup(downloads) is { } offline)
            {
                Step("No release setup found online; using " + Path.GetFileName(offline), 1);
                return offline;
            }
            throw new InvalidOperationException("Could not find a ReStreet Windows Setup release asset.");
        }
        var release = JsonNode.Parse(releaseJson)!;
        var assets = release["assets"]!.AsArray();
        string Url(string suffix) => assets.Select(a => a!).FirstOrDefault(a => a["name"]!.GetValue<string>().EndsWith(suffix, StringComparison.Ordinal))
            ?["browser_download_url"]?.GetValue<string>() ?? throw new InvalidOperationException("The latest release has no " + suffix + " file.");
        string exeUrl = Url("-Setup.exe"), shaUrl = Url("-Setup.exe.sha256");
        string cache = Path.Combine(Home, "Library/Caches/ReStreet");
        Directory.CreateDirectory(cache);
        string fileName = Path.GetFileName(new Uri(exeUrl).LocalPath);
        string file = Path.Combine(cache, fileName);
        string expected = (await http.GetStringAsync(shaUrl)).Split(' ', '\t', '\n')[0].Trim().ToLowerInvariant();
        string? downloaded = downloads.Select(d => Path.Combine(d, fileName)).FirstOrDefault(f => File.Exists(f) && Sha256(f) == expected);
        if (downloaded != null) { Step("Using " + fileName + " from " + Path.GetDirectoryName(downloaded), 15); return downloaded; }
        if (!File.Exists(file) || Sha256(file) != expected)
        {
            using var response = await http.GetAsync(exeUrl, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            long total = response.Content.Headers.ContentLength ?? 0;
            await using (var source = await response.Content.ReadAsStreamAsync())
            await using (var output = File.Create(file + ".part"))
            {
                var buffer = new byte[1 << 20];
                long got = 0;
                int read, lastShown = -1;
                while ((read = await source.ReadAsync(buffer)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read));
                    got += read;
                    int shown = total > 0 ? (int)(got * 100 / total) : -1;
                    if (shown != lastShown && shown % 5 == 0)
                    {
                        lastShown = shown;
                        Step($"Downloading the setup: {got / (1024 * 1024)} of {total / (1024 * 1024)} MB", 1 + shown * 14 / 100);
                    }
                }
            }
            File.Move(file + ".part", file, true);
            if (Sha256(file) != expected)
            {
                File.Delete(file);
                throw new InvalidOperationException("The downloaded setup does not match its checksum. Try again.");
            }
        }
        Step("Setup downloaded and checked", 15);
        return file;
    }

    private static string Sha256(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private async Task RunWineSetup(string setupExe)
    {
        string logFile = Path.GetFullPath(target).TrimEnd('/') + ".iso-install-test.log";
        File.Delete(logFile);
        string prefix = MacRunner.DefaultPrefix(target);
        var runner = wineRunners.FirstOrDefault() ?? throw new InvalidOperationException(MacRunner.MissingWine(wineRunners)!);
        var info = MacRunner.WineStartInfo(setupExe, prefix, runner);
        foreach (string a in new[] { "--iso-install-test", InstallFolder.WindowsPath(iso), InstallFolder.WindowsPath(target), name }) info.ArgumentList.Add(a);
        info.RedirectStandardOutput = info.RedirectStandardError = true;
        Step($"Starting {runner.Name}...", 16);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start Wine/CrossOver.");
        _ = process.StandardOutput.ReadToEndAsync();
        _ = process.StandardError.ReadToEndAsync();
        long position = 0;
        string last = "";
        while (true)
        {
            bool exited = process.WaitForExit(1000);
            if (File.Exists(logFile))
            {
                using var stream = new FileStream(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                stream.Seek(position, SeekOrigin.Begin);
                using var reader = new StreamReader(stream);
                string? line;
                while ((line = reader.ReadLine()) != null)
                {
                    last = line.Trim().Length > 0 ? line.Trim() : last;
                    var p = ProgressLine().Match(line.Trim());
                    if (p.Success) Step(p.Groups[2].Value.TrimEnd('…', '.'), 16 + int.Parse(p.Groups[1].Value) * 82 / 100);
                }
                position = stream.Position;
            }
            if (exited) break;
        }
        await Task.CompletedTask;
        if (last.StartsWith("ERROR:", StringComparison.Ordinal)) throw new InvalidOperationException(last[6..].Trim());
        if (!InstallFolder.IsInstall(target))
            throw new InvalidOperationException("The setup stopped before the end" + (last.Length > 0 ? ": " + last : ". See " + logFile));
    }

    private static void CopyFolder(string from, string to)
    {
        from = Path.GetFullPath(from).TrimEnd('/');
        Directory.CreateDirectory(to);
        foreach (string dir in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        foreach (string file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            string dest = Path.Combine(to, Path.GetRelativePath(from, file));
            File.Copy(file, dest, true);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(dest, File.GetUnixFileMode(file));
        }
    }

    private void EnsureOnlineConfig()
    {
        string address = Regions[region].Address;
        string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        foreach (string path in new[] { Path.Combine(target, "online.json"), Path.Combine(target, "Binaries", "online.json") })
        {
            if (File.Exists(path))
            {
                var node = JsonNode.Parse(File.ReadAllText(path))!;
                node["server"] = address;
                File.WriteAllText(path, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var obj = new JsonObject { ["server"] = address, ["name"] = name, ["key"] = key };
                File.WriteAllText(path, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }
        }
    }

    private void OpenLauncher()
    {
        string appLauncher = Path.Combine(target, "macOS", "ReStreet.app", "Contents", "MacOS", "restreet-launcher");
        string plainLauncher = Path.Combine(target, "macOS", "restreet-launcher");
        string launcher = File.Exists(appLauncher) ? appLauncher : plainLauncher;
        if (!done || !File.Exists(launcher)) return;
        Process.Start(new ProcessStartInfo(launcher) { WorkingDirectory = Path.GetDirectoryName(launcher)!, UseShellExecute = false });
        CloseWindow?.Invoke();
    }
}

// Creates ~/Applications/ReStreet.app so macOS users can launch ReStreet from Spotlight or Finder.
internal static class MacAppBundle
{
    public static string Create(string launcherBinary, string root)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string appDir = Path.Combine(home, "Applications", "ReStreet.app");
        string contents = Path.Combine(appDir, "Contents");
        string macos = Path.Combine(contents, "MacOS");
        string resources = Path.Combine(contents, "Resources");
        Directory.CreateDirectory(macos);
        Directory.CreateDirectory(resources);

        string bundledIcns = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Resources", "AppIcon.icns"));
        bool hasIcon = File.Exists(bundledIcns);
        if (hasIcon) File.Copy(bundledIcns, Path.Combine(resources, "AppIcon.icns"), true);

        string execScript = Path.Combine(macos, "ReStreet");
        string script = $"#!/bin/bash\nexec \"{launcherBinary}\" --root \"{root}\" \"$@\"\n";
        File.WriteAllText(execScript, script);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(execScript,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }

        string iconEntry = hasIcon ? "  <key>CFBundleIconFile</key>\n  <string>AppIcon</string>\n" : "";
        string plist = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
              <key>CFBundleExecutable</key>
              <string>ReStreet</string>
              <key>CFBundleIdentifier</key>
              <string>com.restreet.launcher</string>
              <key>CFBundleName</key>
              <string>ReStreet</string>
              <key>CFBundleDisplayName</key>
              <string>ReStreet</string>
            {iconEntry}  <key>CFBundlePackageType</key>
              <string>APPL</string>
              <key>CFBundleShortVersionString</key>
              <string>2.1.4</string>
              <key>NSHighResolutionCapable</key>
              <true/>
            </dict>
            </plist>
            """;
        File.WriteAllText(Path.Combine(contents, "Info.plist"), plist);
        return appDir;
    }
}

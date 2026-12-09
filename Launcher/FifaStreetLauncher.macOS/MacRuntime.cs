using System.Diagnostics;

namespace FifaStreetLauncher.MacOS;

internal static class InstallFolder
{
    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static string SavedPathFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "ReStreet", "install-path.txt");

    public static string? Find()
    {
        foreach (string dir in new[]
        {
            AppContext.BaseDirectory,
            Path.Combine(AppContext.BaseDirectory, ".."),
            Path.Combine(AppContext.BaseDirectory, "..", ".."),
            Path.Combine(AppContext.BaseDirectory, "..", "..", ".."),
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."),
            Environment.CurrentDirectory
        })
        {
            string full = Path.GetFullPath(dir);
            if (IsInstall(full)) return full;
        }
        try
        {
            if (File.Exists(SavedPathFile))
            {
                string saved = File.ReadAllText(SavedPathFile).Trim();
                if (!string.IsNullOrEmpty(saved))
                {
                    string full = Path.GetFullPath(saved);
                    if (IsInstall(full)) return full;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex.Message); }

        string defaultGames = Path.Combine(Home, "Games", "ReStreet");
        if (IsInstall(defaultGames)) return defaultGames;

        return null;
    }

    public static void Save(string dir)
    {
        try
        {
            string? parent = Path.GetDirectoryName(SavedPathFile);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            File.WriteAllText(SavedPathFile, Path.GetFullPath(dir));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex.Message); }
    }

    public static bool HasNativeBinary(string dir) => File.Exists(Path.Combine(dir, "Binaries", "fifastreet"));
    public static bool HasWindowsBinary(string dir) => File.Exists(Path.Combine(dir, "Binaries", "fifastreet.exe"));
    public static bool IsInstall(string dir) => HasNativeBinary(dir) || HasWindowsBinary(dir);

    // Wine / CrossOver maps the macOS root to Z:.
    public static string WindowsPath(string macPath) => "Z:" + Path.GetFullPath(macPath).Replace('/', '\\');
}

// Finds native macOS execution or CrossOver / Whisky / Wine / Game Porting Toolkit for Windows ReStreet builds.
internal static class MacRunner
{
    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public sealed record WineInstall(string Name, string Executable, bool IsCrossOver);

    public static List<WineInstall> FindWineRunners()
    {
        var found = new List<WineInstall>();
        void TryAdd(string name, string path, bool cx = false)
        {
            if (File.Exists(path) && !found.Any(f => string.Equals(f.Executable, path, StringComparison.Ordinal)))
                found.Add(new WineInstall(name, path, cx));
        }

        // CrossOver (recommended Wine compatibility layer on macOS, including Apple Silicon)
        foreach (string apps in new[] { "/Applications", Path.Combine(Home, "Applications") })
        {
            TryAdd("CrossOver", Path.Combine(apps, "CrossOver.app/Contents/SharedSupport/CrossOver/bin/wine"), cx: true);
            TryAdd("CrossOver (wine64)", Path.Combine(apps, "CrossOver.app/Contents/SharedSupport/CrossOver/bin/wine64"), cx: true);
            TryAdd("Whisky", Path.Combine(apps, "Whisky.app/Contents/Resources/Wine/bin/wine64"));
        }

        TryAdd("Whisky", Path.Combine(Home, "Library/Application Support/com.isaacmarovitz.Whisky/Libraries/Wine/bin/wine64"));
        TryAdd("Game Porting Toolkit", "/opt/homebrew/bin/gameportingtoolkit");
        TryAdd("Game Porting Toolkit", "/usr/local/bin/gameportingtoolkit");
        TryAdd("Wine (Homebrew)", "/opt/homebrew/bin/wine64");
        TryAdd("Wine (Homebrew)", "/opt/homebrew/bin/wine");
        TryAdd("Wine (Local)", "/usr/local/bin/wine64");
        TryAdd("Wine (Local)", "/usr/local/bin/wine");
        return found;
    }

    public static string? FindNativeBuildScript(string? installRoot = null)
    {
        var candidates = new List<string>
        {
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Resources", "port", "Installer", "BuildFifaStreet.sh")),
        };
        if (!string.IsNullOrEmpty(installRoot))
        {
            candidates.Add(Path.Combine(installRoot, "Installer", "BuildFifaStreet.sh"));
            candidates.Add(Path.Combine(installRoot, "..", "Installer", "BuildFifaStreet.sh"));
        }
        foreach (string start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            string? dir = Path.GetFullPath(start);
            for (int i = 0; i < 6 && dir != null; i++, dir = Path.GetDirectoryName(dir))
                candidates.Add(Path.Combine(dir, "Installer", "BuildFifaStreet.sh"));
        }
        return candidates.FirstOrDefault(File.Exists);
    }

    public static string DefaultPrefix(string root)
    {
        string beside = Path.GetFullPath(Path.Combine(root, "..", "prefix-restreet"));
        if (Directory.Exists(beside)) return beside;
        return Path.Combine(Home, "Library/Application Support/ReStreet/prefix");
    }

    public static string? MissingWine(List<WineInstall> runners) =>
        runners.Count > 0 ? null : "Neither a native macOS build (Binaries/fifastreet) nor CrossOver/Whisky/Wine was found.";

    public static ProcessStartInfo NativeStartInfo(string binaryPath, string binariesDir)
    {
        var info = new ProcessStartInfo(binaryPath)
        {
            WorkingDirectory = binariesDir,
            UseShellExecute = false
        };
        string existingDyld = Environment.GetEnvironmentVariable("DYLD_LIBRARY_PATH") ?? "";
        info.Environment["DYLD_LIBRARY_PATH"] = string.IsNullOrEmpty(existingDyld)
            ? binariesDir
            : binariesDir + ":" + existingDyld;

        // Point Vulkan loader to bundled MoltenVK ICD when shipped beside the binary.
        foreach (string icd in new[]
        {
            Path.Combine(binariesDir, "vulkan", "share", "vulkan", "icd.d", "MoltenVK_icd.json"),
            Path.Combine(binariesDir, "MoltenVK_icd.json")
        })
        {
            if (File.Exists(icd))
            {
                info.Environment["VK_ICD_FILENAMES"] = icd;
                info.Environment["VK_DRIVER_FILES"] = icd;
                break;
            }
        }
        return info;
    }

    public static ProcessStartInfo WineStartInfo(string exe, string prefix, WineInstall runner)
    {
        Directory.CreateDirectory(prefix);
        var info = new ProcessStartInfo(runner.Executable)
        {
            WorkingDirectory = Path.GetDirectoryName(exe) ?? Environment.CurrentDirectory,
            UseShellExecute = false
        };
        if (runner.IsCrossOver)
        {
            string bottle = Path.Combine(prefix, "crossover");
            Directory.CreateDirectory(bottle);
            info.Environment["CX_BOTTLE_PATH"] = Path.GetDirectoryName(bottle)!;
            info.Environment["WINEPREFIX"] = bottle;
            info.ArgumentList.Add("--cx-app");
            info.ArgumentList.Add(exe);
        }
        else
        {
            info.Environment["WINEPREFIX"] = prefix;
            info.ArgumentList.Add(exe);
        }
        info.Environment["WINEDEBUG"] = "-all";
        info.Environment["MVK_CONFIG_SYNCHRONOUS_QUEUE_SUBMITS"] = "0";
        return info;
    }
}

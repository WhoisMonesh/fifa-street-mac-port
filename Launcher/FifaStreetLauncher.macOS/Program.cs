using System.Diagnostics;
using Photino.NET;

namespace FifaStreetLauncher.MacOS;

// ReStreet launcher for macOS: the Windows launcher's page (ui/launcher.html) in a native WKWebView window
// (Photino.NET), launching either the native macOS ReXGlue/MoltenVK binary or the Windows build through
// CrossOver / Whisky / Wine. Without a ReStreet folder beside it, it first opens macos-setup.html.
internal static class Program
{
    private static int Main(string[] args)
    {
        string? root = null;
        bool play = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--root" && i + 1 < args.Length) root = args[++i];
            else if (args[i] == "--play") play = true;
        }
        root ??= InstallFolder.Find();
        string ui = Path.Combine(AppContext.BaseDirectory, "ui");

        if (root == null)
        {
            if (play)
            {
                Console.Error.WriteLine("ReStreet folder not found. Run from the ReStreet folder or pass --root <folder>.");
                return 1;
            }
            var setup = new Setup();
            using var setupServer = new PageServer(ui, setup, "macos-setup.html");
            setup.Page = setupServer;
            bool closed = false;
            ShowPage(setupServer, "ReStreet Setup", 980, 740, window =>
            {
                setup.CloseWindow = () => { closed = true; window?.Invoke(window.Close); };
                setup.PickFile = (title, start) => Pick(window, title, start, false);
                setup.PickFolder = (title, start) => Pick(window, title, start, true);
            }, () => closed || (!setup.Busy && DateTime.UtcNow - setupServer.LastSeen > TimeSpan.FromSeconds(90)));
            return 0;
        }

        var launcher = new Launcher(root);
        if (play) return launcher.PlayAndWait();

        using var server = new PageServer(ui, launcher);
        launcher.Page = server;
        launcher.StartServices();
        bool launcherClosed = false;
        ShowPage(server, "ReStreet Launcher", 1250, 760,
            window => launcher.CloseWindow = () => { launcherClosed = true; window?.Invoke(window.Close); },
            () => launcherClosed || !launcher.KeepBrowserOpen(server));
        launcher.Shutdown();
        return 0;
    }

    private static void ShowPage(PageServer server, string title, int width, int height, Action<PhotinoWindow?> setUp, Func<bool> done)
    {
        if (Environment.GetEnvironmentVariable("RESTREET_BROWSER_UI") != "1")
        {
            try
            {
                var window = new PhotinoWindow()
                    .SetLogVerbosity(0)
                    .SetTitle(title)
                    .SetUseOsDefaultSize(false)
                    .SetSize(width, height)
                    .SetMinSize(Math.Min(width, 1000), Math.Min(height, 620))
                    .Center()
                    .SetIconFile(Path.Combine(AppContext.BaseDirectory, "restreet.jpg"))
                    .SetContextMenuEnabled(false)
                    .SetDevToolsEnabled(false)
                    .Load(new Uri(server.Url));
                setUp(window);
                window.WaitForClose();
                return;
            }
            catch (Exception ex) when (ex is DllNotFoundException or TypeInitializationException or EntryPointNotFoundException)
            {
                Console.Error.WriteLine("Native webview unavailable (" + ex.Message + "); opening the page in the browser.");
            }
        }
        setUp(null);
        Console.WriteLine("ReStreet page: " + server.Url);
        try { Process.Start(new ProcessStartInfo("/usr/bin/open") { ArgumentList = { server.Url }, UseShellExecute = false }); }
        catch (System.ComponentModel.Win32Exception) { Console.WriteLine("Open that address in your browser."); }
        while (!done()) Thread.Sleep(1000);
    }

    // Native Cocoa file/folder dialog via Photino, with AppleScript (osascript) fallback in browser mode.
    private static async Task<string?> Pick(PhotinoWindow? window, string title, string start, bool folder)
    {
        if (window != null)
        {
            var result = new TaskCompletionSource<string?>();
            window.Invoke(async () =>
            {
                try
                {
                    string[] chosen = folder
                        ? await window.ShowOpenFolderAsync(title, start, false)
                        : await window.ShowOpenFileAsync(title, start, false, new[] { ("Xbox 360 ISO", new[] { "*.iso", "*.ISO" }), ("All files", new[] { "*" }) });
                    result.TrySetResult(chosen?.FirstOrDefault());
                }
                catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException) { result.TrySetResult(null); }
            });
            return await result.Task;
        }
        try
        {
            string escapedTitle = title.Replace("\"", "\\\"");
            string escapedStart = start.Replace("\"", "\\\"");
            string script = folder
                ? $"POSIX path of (choose folder with prompt \"{escapedTitle}\" default location POSIX file \"{escapedStart}\")"
                : $"POSIX path of (choose file with prompt \"{escapedTitle}\" of type {{\"iso\", \"ISO\"}} default location POSIX file \"{escapedStart}\")";
            var info = new ProcessStartInfo("/usr/bin/osascript") { RedirectStandardOutput = true, UseShellExecute = false };
            info.ArgumentList.Add("-e");
            info.ArgumentList.Add(script);
            using var process = Process.Start(info);
            if (process == null) return null;
            string path = (await process.StandardOutput.ReadToEndAsync()).Trim();
            await process.WaitForExitAsync();
            return process.ExitCode == 0 && path.Length > 0 ? path : null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}

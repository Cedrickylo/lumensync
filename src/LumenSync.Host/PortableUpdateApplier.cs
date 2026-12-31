using System.Diagnostics;
using LumenSync.Core.Engine;

namespace LumenSync.Host;

/// <summary>
/// Pure C# .NET 11 portable update applier executed from a staged extracted archive
/// (<c>LumenSync.Host.exe --apply-portable-update --source "..." --target "..." --wait-pid N --relaunch</c>).
/// Waits for existing LumenSync processes in the target directory to exit, replaces binaries cleanly
/// with retry handling, and relaunches the updated <c>LumenSync.exe</c> with zero shell/script popups.
/// </summary>
internal static class PortableUpdateApplier
{
    public static int Run(string[] args)
    {
        string? sourceDir = Program.ParseStringArg(args, "--source");
        string? targetDir = Program.ParseStringArg(args, "--target");
        int waitPid = Program.ParseIntArg(args, "--wait-pid", 0);
        bool relaunch = args.Any(a => a.Equals("--relaunch", StringComparison.OrdinalIgnoreCase));

        if (string.IsNullOrWhiteSpace(sourceDir) || string.IsNullOrWhiteSpace(targetDir))
        {
            SettingsStore.AppendCrashLog("Host:updater", "Missing --source or --target arguments for portable update.");
            return 2;
        }

        try
        {
            string fullSource = Path.GetFullPath(sourceDir);
            string fullTarget = Path.GetFullPath(targetDir);
            if (!Directory.Exists(fullSource))
            {
                SettingsStore.AppendCrashLog("Host:updater", $"Staging source directory not found: {fullSource}");
                return 3;
            }

            Directory.CreateDirectory(fullTarget);

            // 1. Wait for the launching UI process and any host processes running from targetDir to exit
            WaitForProcessExit(waitPid, timeoutMs: 12000);
            WaitForTargetProcessesToExit(fullTarget, timeoutMs: 12000);

            // 2. Copy all updated files from staged directory into target portable directory
            CopyDirectoryWithRetry(fullSource, fullTarget);

            // 3. Relaunch updated LumenSync.exe
            if (relaunch)
            {
                string updatedExe = Path.Combine(fullTarget, "LumenSync.exe");
                if (File.Exists(updatedExe))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = updatedExe,
                        WorkingDirectory = fullTarget,
                        UseShellExecute = false
                    });
                }
            }

            return 0;
        }
        catch (Exception ex)
        {
            SettingsStore.AppendCrashLog("Host:updater", $"Portable update failed: {ex}");
            return 1;
        }
    }

    private static void WaitForProcessExit(int pid, int timeoutMs)
    {
        if (pid <= 0 || pid == Environment.ProcessId) return;
        try
        {
            using var proc = Process.GetProcessById(pid);
            proc.WaitForExit(timeoutMs);
        }
        catch { }
    }

    private static void WaitForTargetProcessesToExit(string targetDir, int timeoutMs)
    {
        string normalizedTarget = EnsureTrailingSlash(targetDir);
        long startTicks = Stopwatch.GetTimestamp();

        while (Stopwatch.GetElapsedTime(startTicks).TotalMilliseconds < timeoutMs)
        {
            bool anyRunning = false;
            foreach (string name in new[] { "LumenSync", "LumenSync.Host" })
            {
                foreach (Process proc in Process.GetProcessesByName(name))
                {
                    try
                    {
                        if (proc.Id == Environment.ProcessId) continue;
                        string? exePath = proc.MainModule?.FileName;
                        if (!string.IsNullOrWhiteSpace(exePath)
                            && Path.GetFullPath(exePath).StartsWith(normalizedTarget, StringComparison.OrdinalIgnoreCase))
                        {
                            anyRunning = true;
                        }
                    }
                    catch { }
                    finally
                    {
                        proc.Dispose();
                    }
                }
            }

            if (!anyRunning) return;
            Thread.Sleep(200);
        }

        // Best-effort force close if a hung child process is still locking a DLL in targetDir
        foreach (string name in new[] { "LumenSync", "LumenSync.Host" })
        {
            foreach (Process proc in Process.GetProcessesByName(name))
            {
                try
                {
                    if (proc.Id == Environment.ProcessId) continue;
                    string? exePath = proc.MainModule?.FileName;
                    if (!string.IsNullOrWhiteSpace(exePath)
                        && Path.GetFullPath(exePath).StartsWith(normalizedTarget, StringComparison.OrdinalIgnoreCase))
                    {
                        proc.Kill();
                        proc.WaitForExit(2000);
                    }
                }
                catch { }
                finally
                {
                    proc.Dispose();
                }
            }
        }
    }

    private static void CopyDirectoryWithRetry(string sourceDir, string targetDir)
    {
        foreach (string dirPath in Directory.EnumerateDirectories(sourceDir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(sourceDir, dirPath);
            Directory.CreateDirectory(Path.Combine(targetDir, rel));
        }

        foreach (string filePath in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(sourceDir, filePath);
            string destPath = Path.Combine(targetDir, rel);
            string? destDir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrWhiteSpace(destDir)) Directory.CreateDirectory(destDir);

            CopyFileWithRetry(filePath, destPath);
        }
    }

    private static void CopyFileWithRetry(string sourceFile, string destFile)
    {
        Exception? lastError = null;
        for (int attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                File.Copy(sourceFile, destFile, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lastError = ex;
                Thread.Sleep(200);
            }
        }

        throw lastError ?? new IOException($"Failed to replace '{destFile}'.");
    }

    private static string EnsureTrailingSlash(string path)
        => path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;
}

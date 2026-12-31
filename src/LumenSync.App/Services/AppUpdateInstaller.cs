using System.Diagnostics;
using System.IO.Compression;
using LumenSync.Core.Engine;
using LumenSync.Core.Models;
using LumenSync.Hardware.System;
using Microsoft.Win32;

namespace LumenSync.App.Services;

public enum LumenSyncInstallKind
{
    InnoSetupInstalled = 0,
    PortableWritable = 1,
    InteractiveFallback = 2
}

/// <summary>
/// Downloads, SHA-256 verifies, and applies GitHub Release updates cleanly for both
/// per-user Inno Setup installations (silent zero-UAC upgrade + automatic relaunch)
/// and Portable ZIP builds (pure C# staged binary swap + relaunch).
/// </summary>
public static class AppUpdateInstaller
{
    private const string InnoUninstallSubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{6B4E2C91-9A74-4D53-9F0E-1D7B23C84A12}_is1";

    public static LumenSyncInstallKind DetectInstallKind()
    {
        string baseDir = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('\\', '/');

        // 1. Direct check: Inno Setup places unins000.exe beside LumenSync.exe
        if (File.Exists(Path.Combine(baseDir, "unins000.exe")))
        {
            return LumenSyncInstallKind.InnoSetupInstalled;
        }

        // 2. Registry check: Inno Setup AppId uninstall entry matches current folder
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(InnoUninstallSubKey);
            string? installLocation = key?.GetValue("InstallLocation") as string;
            if (!string.IsNullOrWhiteSpace(installLocation))
            {
                string normReg = Path.GetFullPath(installLocation).TrimEnd('\\', '/');
                if (normReg.Equals(baseDir, StringComparison.OrdinalIgnoreCase))
                {
                    return LumenSyncInstallKind.InnoSetupInstalled;
                }
            }
        }
        catch { }

        // 3. Avoid overwriting a Visual Studio / dotnet Debug build output folder automatically
        if (baseDir.Contains(@"\bin\x64\Debug\", StringComparison.OrdinalIgnoreCase)
            || baseDir.Contains(@"\bin\Debug\", StringComparison.OrdinalIgnoreCase))
        {
            return LumenSyncInstallKind.InteractiveFallback;
        }

        // 4. Writable non-Inno folder -> Portable ZIP install
        if (IsDirectoryWritable(baseDir))
        {
            return LumenSyncInstallKind.PortableWritable;
        }

        return LumenSyncInstallKind.InteractiveFallback;
    }

    public static async Task DownloadAndApplyUpdateAsync(
        AvailableUpdateInfo update,
        IProgress<UpdateDownloadProgress>? progress,
        CancellationToken ct)
    {
        LumenSyncInstallKind installKind = DetectInstallKind();
        bool preferPortable = installKind == LumenSyncInstallKind.PortableWritable
            && !string.IsNullOrWhiteSpace(update.PortableAssetUrl);

        using var service = new GitHubUpdateService(isOnlineCheck: NetworkConnectivityHelper.IsInternetAvailable);
        var (downloadedPath, isPortableZip) = await service.DownloadAndVerifyAssetAsync(
            update,
            preferPortable,
            progress,
            ct).ConfigureAwait(false);

        if (isPortableZip)
        {
            await ApplyPortableZipUpdateAsync(update.Version, downloadedPath, ct).ConfigureAwait(false);
            return;
        }

        await ApplyInnoSetupUpdateAsync(downloadedPath, silentAutoUpdate: installKind == LumenSyncInstallKind.InnoSetupInstalled).ConfigureAwait(false);
    }

    private static Task ApplyInnoSetupUpdateAsync(string installerPath, bool silentAutoUpdate)
    {
        string installDir = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('\\', '/');

        return AppController.Current.PrepareAndLaunchUpdateAsync(() =>
        {
            if (silentAutoUpdate)
            {
                string args = $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS /SP- /DIR=\"{installDir}\" /AUTOUPDATE=1";
                Process.Start(new ProcessStartInfo
                {
                    FileName = installerPath,
                    Arguments = args,
                    UseShellExecute = false
                });
            }
            else
            {
                // Interactive dark-mode Inno Setup wizard fallback (e.g., dev build or read-only folder)
                Process.Start(new ProcessStartInfo
                {
                    FileName = installerPath,
                    UseShellExecute = true
                });
            }
        });
    }

    private static Task ApplyPortableZipUpdateAsync(string version, string zipPath, CancellationToken ct)
    {
        string stageDir = Path.Combine(SettingsStore.UpdatesDirectory, $"stage-{version}-{Environment.ProcessId}");
        if (Directory.Exists(stageDir))
        {
            try { Directory.Delete(stageDir, recursive: true); } catch { }
        }

        Directory.CreateDirectory(stageDir);
        ZipFile.ExtractToDirectory(zipPath, stageDir, overwriteFiles: true);
        ct.ThrowIfCancellationRequested();

        string stagedHostExe = Path.Combine(stageDir, "LumenSync.Host.exe");
        if (!File.Exists(stagedHostExe))
        {
            throw new InvalidDataException("Portable update archive is missing LumenSync.Host.exe.");
        }

        string targetDir = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('\\', '/');
        int currentUiPid = Environment.ProcessId;

        return AppController.Current.PrepareAndLaunchUpdateAsync(() =>
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = stagedHostExe,
                Arguments = $"--apply-portable-update --source \"{stageDir}\" --target \"{targetDir}\" --wait-pid {currentUiPid} --relaunch",
                WorkingDirectory = stageDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
        });
    }

    private static bool IsDirectoryWritable(string dir)
    {
        try
        {
            string probe = Path.Combine(dir, $".lumensync-write-test-{Environment.ProcessId}.tmp");
            using (File.Create(probe)) { }
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }
}

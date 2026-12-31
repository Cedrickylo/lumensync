using LumenSync.Core.Engine;

namespace LumenSync.Host;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        string role = ResolveRole(args);

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            SettingsStore.AppendCrashLog($"Host:{role}", $"UnhandledException (terminating={e.IsTerminating}): {e.ExceptionObject}");
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            SettingsStore.AppendCrashLog($"Host:{role}", $"UnobservedTaskException: {e.Exception}");
            e.SetObserved();
        };

        try
        {
            return role switch
            {
                "capture" => CaptureWorkerProcess.Run(args),
                "engine" => EngineProcess.RunAsync(args).GetAwaiter().GetResult(),
                "apply-portable-update" => PortableUpdateApplier.Run(args),
                _ => SupervisorProcess.Run(args)
            };
        }
        catch (Exception ex)
        {
            SettingsStore.AppendCrashLog($"Host:{role}", $"Fatal top-level exception: {ex}");
            return 1;
        }
    }

    private static string ResolveRole(string[] args)
    {
        foreach (string a in args)
        {
            if (a.Equals("--capture", StringComparison.OrdinalIgnoreCase)) return "capture";
            if (a.Equals("--engine", StringComparison.OrdinalIgnoreCase)) return "engine";
            if (a.Equals("--apply-portable-update", StringComparison.OrdinalIgnoreCase)) return "apply-portable-update";
            if (a.Equals("--supervisor", StringComparison.OrdinalIgnoreCase)) return "supervisor";
        }
        return "supervisor";
    }

    internal static string? ParseStringArg(string[] args, string flag)
    {
        for (int i = 0; i + 1 < args.Length; i++)
        {
            if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }
        return null;
    }

    internal static int ParseIntArg(string[] args, string flag, int defaultValue = 0)
    {
        for (int i = 0; i + 1 < args.Length; i++)
        {
            if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase) && int.TryParse(args[i + 1], out int v))
            {
                return v;
            }
        }
        return defaultValue;
    }
}

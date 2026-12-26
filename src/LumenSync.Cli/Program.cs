using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LumenSync.Core.Engine;
using LumenSync.Core.Icons;

if (args.Length >= 2 && args[0] == "--generate-icons")
{
    LumenSyncIconGenerator.EnsureIconFiles(args[1]);
    Console.WriteLine($"Generated LumenSync icons in {args[1]}");
    return 0;
}

var settings = SettingsStore.LoadOrCreate();
if (!settings.Integrations.LocalApiEnabled || string.IsNullOrWhiteSpace(settings.Integrations.LocalApiToken))
{
    Console.Error.WriteLine("Local automation API is disabled. Enable it in LumenSync -> Integrations -> Local Automation.");
    return 1;
}

if (args.Length == 0)
{
    PrintHelp();
    return 0;
}

using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{settings.Integrations.LocalApiPort}/") };
http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", settings.Integrations.LocalApiToken);

try
{
    string cmd = args[0].ToLowerInvariant();
    if (cmd == "status")
    {
        Console.WriteLine(await http.GetStringAsync("/api/status"));
        return 0;
    }
    if (cmd == "power" && args.Length >= 2)
    {
        bool on = args[1].Equals("on", StringComparison.OrdinalIgnoreCase);
        var resp = await PostJsonAsync(http, "/api/power", new { on });
        Console.WriteLine(resp);
        return 0;
    }
    if (cmd == "brightness" && args.Length >= 2 && int.TryParse(args[1], out int b))
    {
        Console.WriteLine(await PostJsonAsync(http, "/api/brightness", new { value = b }));
        return 0;
    }
    if (cmd == "color" && args.Length >= 2)
    {
        Console.WriteLine(await PostJsonAsync(http, "/api/color", new { hex = args[1] }));
        return 0;
    }
    if (cmd == "scenes" && args.Length >= 2 && args[1].Equals("list", StringComparison.OrdinalIgnoreCase))
    {
        Console.WriteLine(await http.GetStringAsync("/api/scenes"));
        return 0;
    }
    if (cmd == "scenes" && args.Length >= 3 && args[1].Equals("apply", StringComparison.OrdinalIgnoreCase))
    {
        bool allowCapture = args.Any(a => a.Equals("--allow-capture", StringComparison.OrdinalIgnoreCase));
        Console.WriteLine(await PostJsonAsync(http, "/api/scenes/apply", new { scene = args[2], allowCapture }));
        return 0;
    }
    if (cmd == "routines")
    {
        Console.WriteLine(await http.GetStringAsync("/api/routines"));
        return 0;
    }

    PrintHelp();
    return 1;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Could not reach LumenSync desktop app: {ex.Message}");
    return 2;
}

static async Task<string> PostJsonAsync(HttpClient http, string path, object body)
{
    var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
    var resp = await http.PostAsync(path, content);
    resp.EnsureSuccessStatusCode();
    return await resp.Content.ReadAsStringAsync();
}

static void PrintHelp()
{
    Console.WriteLine("""
LumenSync CLI — control the running LumenSync desktop engine over authenticated loopback API

Commands:
  lumensync status [--json]
  lumensync power on|off
  lumensync brightness <0-100>
  lumensync color <#RRGGBB>
  lumensync scenes list
  lumensync scenes apply <scene-id-or-name> [--allow-capture]
  lumensync routines status [--json]
""");
}

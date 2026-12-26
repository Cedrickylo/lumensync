using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LumenSync.Hardware.Engine;

namespace LumenSync.Hardware.Integrations;

/// <summary>
/// Strictly opt-in local Counter-Strike 2 Game State Integration (GSI) receiver.
/// Allocates zero sockets or background threads unless explicitly enabled in Settings > Game Mode.
/// </summary>
public sealed class OptInIntegrationsHost : IDisposable
{
    private readonly LumenSyncEngine _engine;
    private HttpListener? _cs2Listener;
    private CancellationTokenSource? _cs2Cts;
    private int _lastCs2Health = 100;
    private int _lastCs2Kills = 0;
    private string? _lastCs2BombState;
    private string? _lastCs2Phase;

    public OptInIntegrationsHost(LumenSyncEngine engine)
    {
        _engine = engine;
    }

    public void SyncListenersFromSettings()
    {
        var cfg = _engine.Settings.Integrations;
        if (cfg.Cs2TelemetryEnabled)
        {
            if (string.IsNullOrWhiteSpace(cfg.Cs2AuthToken))
            {
                cfg.Cs2AuthToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
                _engine.SaveSettings();
            }
            StartCs2Listener(cfg.Cs2TelemetryPort);
        }
        else
        {
            StopListener(ref _cs2Listener, ref _cs2Cts);
        }
    }

    public string ExportCs2GsiConfig()
    {
        var cfg = _engine.Settings.Integrations;
        if (string.IsNullOrWhiteSpace(cfg.Cs2AuthToken))
        {
            cfg.Cs2AuthToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
            _engine.SaveSettings();
        }
        return $$"""
"LumenSync Telemetry v1"
{
 "uri" "http://127.0.0.1:{{cfg.Cs2TelemetryPort}}/cs2"
 "timeout" "5.0"
 "buffer" "0.1"
 "throttle" "0.1"
 "heartbeat" "15.0"
 "auth"
 {
   "token" "{{cfg.Cs2AuthToken}}"
 }
 "data"
 {
   "provider" "1"
   "round" "1"
   "player_state" "1"
   "player_match_stats" "1"
 }
}
""";
    }

    private void StartCs2Listener(int port)
    {
        if (_cs2Listener is { IsListening: true }) return;
        try
        {
            _cs2Listener = new HttpListener();
            _cs2Listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            _cs2Listener.Start();
            _cs2Cts = new CancellationTokenSource();
            var ct = _cs2Cts.Token;
            _ = Task.Run(() => ServeLoopAsync(_cs2Listener, HandleCs2RequestAsync, ct), ct);
        }
        catch { StopListener(ref _cs2Listener, ref _cs2Cts); }
    }

    private static async Task ServeLoopAsync(HttpListener listener, Func<HttpListenerContext, Task> handler, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && listener.IsListening)
        {
            try
            {
                var ctx = await listener.GetContextAsync().WaitAsync(ct).ConfigureAwait(false);
                _ = Task.Run(() => handler(ctx), ct);
            }
            catch (OperationCanceledException) { break; }
            catch (HttpListenerException) { break; }
            catch (ObjectDisposedException) { break; }
            catch { }
        }
    }

    private async Task HandleCs2RequestAsync(HttpListenerContext ctx)
    {
        try
        {
            string body = await ReadBodyAsync(ctx.Request).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            if (!root.TryGetProperty("auth", out var auth) ||
                !auth.TryGetProperty("token", out var tok) ||
                tok.GetString() != _engine.Settings.Integrations.Cs2AuthToken)
            {
                ctx.Response.StatusCode = 401;
                ctx.Response.Close();
                return;
            }

            if (root.TryGetProperty("player", out var player))
            {
                if (player.TryGetProperty("state", out var state) && state.TryGetProperty("health", out var hpEl))
                {
                    int hp = hpEl.GetInt32();
                    if (hp < _lastCs2Health && hp >= 0) _engine.HandleGameEvent("cs2", "damage");
                    _lastCs2Health = hp;
                }
                if (player.TryGetProperty("match_stats", out var stats) && stats.TryGetProperty("kills", out var kEl))
                {
                    int kills = kEl.GetInt32();
                    if (kills > _lastCs2Kills) _engine.HandleGameEvent("cs2", "kill");
                    _lastCs2Kills = kills;
                }
            }

            if (root.TryGetProperty("round", out var round))
            {
                if (round.TryGetProperty("phase", out var phEl))
                {
                    string? ph = phEl.GetString();
                    if (ph == "live" && _lastCs2Phase != "live") _engine.HandleGameEvent("cs2", "round_start");
                    _lastCs2Phase = ph;
                }
                if (round.TryGetProperty("bomb", out var bombEl))
                {
                    string? bomb = bombEl.GetString();
                    if (bomb == "planted" && _lastCs2BombState != "planted") _engine.HandleGameEvent("cs2", "bomb_planted");
                    else if (bomb == "exploded" && _lastCs2BombState != "exploded") _engine.HandleGameEvent("cs2", "bomb_exploded");
                    _lastCs2BombState = bomb;
                }
            }

            ctx.Response.StatusCode = 200;
            ctx.Response.Close();
        }
        catch
        {
            try { ctx.Response.StatusCode = 400; ctx.Response.Close(); } catch { }
        }
    }

    private static async Task<string> ReadBodyAsync(HttpListenerRequest req)
    {
        using var sr = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8);
        return await sr.ReadToEndAsync().ConfigureAwait(false);
    }

    private static void StopListener(ref HttpListener? listener, ref CancellationTokenSource? cts)
    {
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
            cts = null;
        }
        if (listener is not null)
        {
            try { listener.Stop(); listener.Close(); } catch { }
            listener = null;
        }
    }

    public void Dispose()
    {
        StopListener(ref _cs2Listener, ref _cs2Cts);
    }
}

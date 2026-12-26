using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LumenSync.Core.Engine;
using LumenSync.Core.Models;
using LumenSync.Hardware.Engine;
using LumenSync.Hardware.System;

namespace LumenSync.Hardware.Integrations;

/// <summary>
/// Strictly opt-in local servers with ZERO sockets/threads allocated unless explicitly enabled by the user:
/// 1. Local Loopback HTTP Automation API (127.0.0.1, bearer token authenticated, powers `lumensync` CLI & Stream Deck)
/// 2. Local Network Phone Remote (expiring 6-digit pairing code, offline controls only — never starts capture)
/// 3. Counter-Strike 2 Game State Integration (GSI) authenticated local receiver
/// </summary>
public sealed class OptInIntegrationsHost : IDisposable
{
    private readonly LumenSyncEngine _engine;
    private HttpListener? _apiListener;
    private CancellationTokenSource? _apiCts;

    private HttpListener? _phoneListener;
    private CancellationTokenSource? _phoneCts;
    private string? _activePairingCode;
    private DateTimeOffset _pairingCodeExpiresAt;
    private readonly HashSet<string> _pairedPhoneSessions = new();

    private HttpListener? _cs2Listener;
    private CancellationTokenSource? _cs2Cts;
    private int _lastCs2Health = 100;
    private int _lastCs2Kills = 0;
    private string? _lastCs2BombState;
    private string? _lastCs2Phase;

    public string? ActivePairingCode => DateTimeOffset.UtcNow < _pairingCodeExpiresAt ? _activePairingCode : null;
    public int PairedPhoneCount => _pairedPhoneSessions.Count;

    public OptInIntegrationsHost(LumenSyncEngine engine)
    {
        _engine = engine;
    }

    public void SyncListenersFromSettings()
    {
        var cfg = _engine.Settings.Integrations;

        // 1. Local Loopback Automation API
        if (cfg.LocalApiEnabled)
        {
            if (string.IsNullOrWhiteSpace(cfg.LocalApiToken))
            {
                cfg.LocalApiToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
                _engine.SaveSettings();
            }
            StartApiListener(cfg.LocalApiPort);
        }
        else
        {
            StopListener(ref _apiListener, ref _apiCts);
        }

        // 2. Local Phone Remote (offline controls only)
        if (cfg.PhoneRemoteEnabled)
        {
            StartPhoneListener(cfg.PhoneRemotePort);
        }
        else
        {
            _pairedPhoneSessions.Clear();
            StopListener(ref _phoneListener, ref _phoneCts);
        }

        // 3. CS2 GSI Receiver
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

    public string GeneratePhonePairingCode()
    {
        _activePairingCode = RandomNumberGenerator.GetInt32(100000, 999999).ToString();
        _pairingCodeExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5);
        return _activePairingCode;
    }

    public void RevokeAllPhonePairings()
    {
        _pairedPhoneSessions.Clear();
        _activePairingCode = null;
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

    private void StartApiListener(int port)
    {
        if (_apiListener is { IsListening: true }) return;
        try
        {
            _apiListener = new HttpListener();
            _apiListener.Prefixes.Add($"http://127.0.0.1:{port}/");
            _apiListener.Start();
            _apiCts = new CancellationTokenSource();
            var ct = _apiCts.Token;
            _ = Task.Run(() => ServeLoopAsync(_apiListener, HandleApiRequestAsync, ct), ct);
        }
        catch { StopListener(ref _apiListener, ref _apiCts); }
    }

    private void StartPhoneListener(int port)
    {
        if (_phoneListener is { IsListening: true }) return;
        try
        {
            _phoneListener = new HttpListener();
            _phoneListener.Prefixes.Add($"http://localhost:{port}/");
            _phoneListener.Start();
            _phoneCts = new CancellationTokenSource();
            var ct = _phoneCts.Token;
            _ = Task.Run(() => ServeLoopAsync(_phoneListener, HandlePhoneRequestAsync, ct), ct);
        }
        catch { StopListener(ref _phoneListener, ref _phoneCts); }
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
            catch { break; }
        }
    }

    private async Task HandleApiRequestAsync(HttpListenerContext ctx)
    {
        try
        {
            string expected = _engine.Settings.Integrations.LocalApiToken;
            string? auth = ctx.Request.Headers["Authorization"];
            if (auth != $"Bearer {expected}")
            {
                await WriteJsonAsync(ctx.Response, 401, new { error = "unauthorized" }).ConfigureAwait(false);
                return;
            }

            string path = (ctx.Request.Url?.AbsolutePath ?? "/").TrimEnd('/').ToLowerInvariant();
            string body = await ReadBodyAsync(ctx.Request).ConfigureAwait(false);

            if (path == "/api/status")
            {
                await WriteJsonAsync(ctx.Response, 200, new
                {
                    app = "LumenSync",
                    connectedDevices = _engine.ConnectedDeviceCount,
                    anyLightOn = _engine.AnyLightOn,
                    ecoQosActive = PowerEfficiencyManager.IsEcoQosActive,
                    devices = _engine.GetDeviceSnapshots().Select(d => new { d.Id, d.Name, transport = d.Transport.ToString(), status = d.Status.ToString(), d.PowerOn, d.Brightness, mode = d.Mode.ToString(), d.SyncGroupId })
                }).ConfigureAwait(false);
                return;
            }

            if (path == "/api/scenes")
            {
                await WriteJsonAsync(ctx.Response, 200, _engine.Settings.Scenes.Select(s => new { s.Id, s.Name, mode = s.Mode.ToString(), s.Brightness, s.IsFavorite })).ConfigureAwait(false);
                return;
            }

            if (path == "/api/routines")
            {
                await WriteJsonAsync(ctx.Response, 200, new
                {
                    schedules = _engine.Settings.Schedules.Count,
                    appRules = _engine.Settings.AppRules.Count,
                    quietHoursActive = _engine.Settings.QuietHours.IsActiveAt(TimeOnly.FromDateTime(DateTime.Now)),
                    focusTimerRunning = _engine.FocusTimer.IsRunning,
                    focusRemainingSeconds = (int)_engine.FocusTimer.Remaining.TotalSeconds
                }).ConfigureAwait(false);
                return;
            }

            using var doc = string.IsNullOrWhiteSpace(body) ? null : JsonDocument.Parse(body);
            var root = doc?.RootElement;

            if (path == "/api/power" && root.HasValue && root.Value.TryGetProperty("on", out var onEl))
            {
                await _engine.SetAllPowerAsync(onEl.GetBoolean()).ConfigureAwait(false);
                await WriteJsonAsync(ctx.Response, 200, new { ok = true }).ConfigureAwait(false);
                return;
            }

            if (path == "/api/brightness" && root.HasValue && root.Value.TryGetProperty("value", out var bEl))
            {
                int val = Math.Clamp(bEl.GetInt32(), 0, 100);
                foreach (var d in _engine.Settings.Devices) d.Brightness = val;
                _engine.NotifySettingsMutated();
                await WriteJsonAsync(ctx.Response, 200, new { ok = true, brightness = val }).ConfigureAwait(false);
                return;
            }

            if (path == "/api/color" && root.HasValue && root.Value.TryGetProperty("hex", out var hexEl))
            {
                string hex = hexEl.GetString() ?? "#FFFFFF";
                if (RgbColor.TryParseHex(hex, out _))
                {
                    foreach (var d in _engine.Settings.Devices)
                    {
                        d.Mode = LightingMode.Color;
                        d.Tuning.Color.UseWhiteTemperature = false;
                        d.Tuning.Color.HexColor = hex;
                    }
                    _engine.NotifySettingsMutated();
                    await WriteJsonAsync(ctx.Response, 200, new { ok = true, hex }).ConfigureAwait(false);
                    return;
                }
            }

            if (path == "/api/scenes/apply" && root.HasValue && root.Value.TryGetProperty("scene", out var scEl))
            {
                bool allowCapture = _engine.Settings.Integrations.LocalApiAllowCapture
                                 && root.Value.TryGetProperty("allowCapture", out var ac) && ac.GetBoolean();
                await _engine.ApplySceneAsync(scEl.GetString() ?? "", allowCaptureModes: allowCapture).ConfigureAwait(false);
                await WriteJsonAsync(ctx.Response, 200, new { ok = true }).ConfigureAwait(false);
                return;
            }

            await WriteJsonAsync(ctx.Response, 404, new { error = "not_found" }).ConfigureAwait(false);
        }
        catch
        {
            try { ctx.Response.StatusCode = 500; ctx.Response.Close(); } catch { }
        }
    }

    private async Task HandlePhoneRequestAsync(HttpListenerContext ctx)
    {
        try
        {
            string path = (ctx.Request.Url?.AbsolutePath ?? "/").TrimEnd('/').ToLowerInvariant();
            if (path == "" || path == "/")
            {
                string html = """
<!doctype html><html><head><meta name="viewport" content="width=device-width,initial-scale=1"><title>LumenSync Remote</title>
<style>body{font-family:system-ui;background:#111318;color:#f3f4f6;margin:0;padding:24px;max-width:440px}input,button{font-size:16px;padding:10px 14px;border-radius:8px;border:1px solid #2b303b;background:#1a1e26;color:#fff;margin:6px 0;width:100%;box-sizing:border-box}button{background:#2563eb;border:none;font-weight:600}</style>
</head><body><h2>LumenSync Remote</h2><p>Pair with the 6-digit code shown in LumenSync Integrations.</p>
<input id="code" placeholder="6-digit pairing code"><button onclick="pair()">Pair</button>
<div id="ctl" style="display:none"><hr><input type="color" id="col" value="#ffb86c" onchange="cmd('/remote/color',{hex:this.value})">
<input type="range" min="0" max="100" value="80" onchange="cmd('/remote/brightness',{value:+this.value})">
<button onclick="cmd('/remote/power',{on:true})">Power On</button><button onclick="cmd('/remote/power',{on:false})">Power Off</button></div>
<script>let tok='';async function pair(){let r=await fetch('/remote/pair',{method:'POST',body:JSON.stringify({code:code.value})});if(r.ok){tok=(await r.json()).token;ctl.style.display='block';}}
async function cmd(p,b){await fetch(p,{method:'POST',headers:{Authorization:'Bearer '+tok},body:JSON.stringify(b)});}</script></body></html>
""";
                byte[] bytes = Encoding.UTF8.GetBytes(html);
                ctx.Response.ContentType = "text/html; charset=utf-8";
                ctx.Response.ContentLength64 = bytes.Length;
                await ctx.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
                ctx.Response.Close();
                return;
            }

            string body = await ReadBodyAsync(ctx.Request).ConfigureAwait(false);
            using var doc = string.IsNullOrWhiteSpace(body) ? null : JsonDocument.Parse(body);

            if (path == "/remote/pair" && doc is not null && doc.RootElement.TryGetProperty("code", out var codeEl))
            {
                if (ActivePairingCode is not null && codeEl.GetString() == ActivePairingCode)
                {
                    string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
                    _pairedPhoneSessions.Add(token);
                    _activePairingCode = null;
                    await WriteJsonAsync(ctx.Response, 200, new { token }).ConfigureAwait(false);
                    return;
                }
                await WriteJsonAsync(ctx.Response, 403, new { error = "invalid_or_expired_code" }).ConfigureAwait(false);
                return;
            }

            string? auth = ctx.Request.Headers["Authorization"]?.Replace("Bearer ", "");
            if (string.IsNullOrEmpty(auth) || !_pairedPhoneSessions.Contains(auth))
            {
                await WriteJsonAsync(ctx.Response, 401, new { error = "unpaired" }).ConfigureAwait(false);
                return;
            }

            // Offline-only phone remote commands (never starts screen/audio capture)
            if (path == "/remote/power" && doc is not null && doc.RootElement.TryGetProperty("on", out var onEl))
            {
                await _engine.SetAllPowerAsync(onEl.GetBoolean()).ConfigureAwait(false);
                await WriteJsonAsync(ctx.Response, 200, new { ok = true }).ConfigureAwait(false);
                return;
            }
            if (path == "/remote/brightness" && doc is not null && doc.RootElement.TryGetProperty("value", out var bEl))
            {
                int v = Math.Clamp(bEl.GetInt32(), 0, 100);
                foreach (var d in _engine.Settings.Devices) d.Brightness = v;
                _engine.NotifySettingsMutated();
                await WriteJsonAsync(ctx.Response, 200, new { ok = true }).ConfigureAwait(false);
                return;
            }
            if (path == "/remote/color" && doc is not null && doc.RootElement.TryGetProperty("hex", out var hexEl))
            {
                string hex = hexEl.GetString() ?? "#FFFFFF";
                if (RgbColor.TryParseHex(hex, out _))
                {
                    foreach (var d in _engine.Settings.Devices)
                    {
                        d.Mode = LightingMode.Color;
                        d.Tuning.Color.UseWhiteTemperature = false;
                        d.Tuning.Color.HexColor = hex;
                    }
                    _engine.NotifySettingsMutated();
                }
                await WriteJsonAsync(ctx.Response, 200, new { ok = true }).ConfigureAwait(false);
                return;
            }

            await WriteJsonAsync(ctx.Response, 404, new { error = "not_found" }).ConfigureAwait(false);
        }
        catch
        {
            try { ctx.Response.StatusCode = 500; ctx.Response.Close(); } catch { }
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

    private static async Task WriteJsonAsync(HttpListenerResponse resp, int statusCode, object payload)
    {
        resp.StatusCode = statusCode;
        resp.ContentType = "application/json; charset=utf-8";
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, SettingsStore.JsonOptions));
        resp.ContentLength64 = bytes.Length;
        await resp.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        resp.Close();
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
        StopListener(ref _apiListener, ref _apiCts);
        StopListener(ref _phoneListener, ref _phoneCts);
        StopListener(ref _cs2Listener, ref _cs2Cts);
    }
}

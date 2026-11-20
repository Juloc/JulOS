using System.Collections.Concurrent;
using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using JulOS.Backend.Modules;
using Microsoft.Extensions.Logging;

namespace JulOS.Backend.Integrations;

public enum Problem
{
    None, NotFound, Off, Virtual, AboveCeiling, BadName, BadIcon, BadLevel, BadAddress, AddressNotAllowed, NeedsHttps, AddressFromEnv, NoCredentials, NoSecretKey, BadSecretFile, BadPin,
    BadInterval, BadTimeout, BadBodyLimit, NotHardened, TestFailed, UnknownItem, LogsClosed, TooManyItems, NotReadable,
}

/// <summary>Ergebnis einer Hub-Operation: ein Wert oder ein Grund, warum nicht. Die Texte dazu stehen an der Schnittstelle (HTTP), nicht hier.</summary>
public readonly record struct Outcome<T>(T? Value, Problem Problem)
{
    public bool Ok => Problem == Problem.None;
    public static Outcome<T> Of(T value) => new(value, Problem.None);
    public static Outcome<T> Fail(Problem p) => new(default, p);
}

/// <summary>Wer etwas getan hat (fuer den Verlauf).</summary>
public sealed record Actor(Guid UserId, string UserName);

/// <summary>
/// Die gemeinsame Integrationsschicht: Liste, Konfiguration (mit Pruefung und Obergrenze), Abfragen mit Zwischenspeicher, Gesundheit, Not-Aus und Verlauf (docs/INTEGRATIONS.md, 1.3 bis 1.7).
/// Regeln, alle getestet: die wirksame Stufe ist nie hoeher als die Obergrenze der Umgebung (auch nicht, wenn die Datenbank mehr sagt); ein Abruf je Integration gleichzeitig (Single-Flight),
/// sonst Zwischenspeicher bis zum Intervall; nach drei Fehlern in Folge wartet der Server immer laenger (hoechstens 5 Minuten); ein misslungener Abruf zeigt den letzten guten Stand als
/// "veraltet" drei Intervalle lang, dann grau; Not-Aus (pause) wirkt sofort und bricht laufende Abrufe ab; jede Aenderung kommt in den Verlauf.
/// </summary>
public sealed class IntegrationHub(IntegrationStore store, IntegrationAuditStore audit, IntegrationSettings settings, IEnumerable<IIntegration> adapterList, IEnumerable<IVirtualIntegration> virtualList,
    IntegrationHttpFactory httpFactory, ISecretReader secrets, SecretBox box, TimeProvider time, ILogger<IntegrationHub> log)
{
    public const int MaxStatsItems = 12, MaxLogLines = 500, DefaultLogLines = 200;
    public static readonly TimeSpan StatsCache = TimeSpan.FromSeconds(15), SelfTestEvery = TimeSpan.FromHours(6), MaxBackoff = TimeSpan.FromMinutes(5), PollLimit = TimeSpan.FromSeconds(30);
    private const int Concurrency = 4, BackoffAfter = 3, AuthPauseAfter = 3;

    private readonly Dictionary<string, IIntegration> _adapters = adapterList.ToDictionary(a => a.Kind, StringComparer.Ordinal);
    private readonly Dictionary<string, IVirtualIntegration> _virtuals = virtualList.ToDictionary(v => v.Id, StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Runtime> _runtimes = new();
    private readonly SemaphoreSlim _ensure = new(1, 1);
    private HashSet<string> _ensured = [];

    private sealed class Runtime
    {
        public readonly SemaphoreSlim Flight = new(1, 1), Gate = new(Concurrency, Concurrency);
        public IntegrationSnapshot? Last;
        public DateTimeOffset? LastOkAt, LastTry, NextTry;
        public int Failures, AuthFailures;
        public string? LastError;
        public int? LastHttp;
        public CancellationTokenSource Cancel = new();
        public bool CancelPaused;
        public bool? TestOk; public string? TestError; public DateTimeOffset TestAt;
        public HttpClient? Client; public string ClientKey = "";
        public readonly ConcurrentDictionary<string, (DateTimeOffset At, ItemStats Stats)> Stats = new();
    }

    private Runtime Rt(string id) => _runtimes.GetOrAdd(id, _ => new Runtime());

    /// <summary>Meldungen zu den Einstellungen der bekannten Arten (ohne Werte), fuer das Log beim Start.</summary>
    public IEnumerable<string> Warnings()
    {
        var w = new List<string>();
        var max = settings.GlobalMax(w);
        foreach (var a in _adapters.Values)
        {
            var kind = settings.KindLevel(a.Kind, w);
            if (kind == ModuleMode.Off || max == ModuleMode.Off) continue;
            if (kind == ModuleMode.Control && a.MaxLevel < ModuleMode.Control) w.Add($"JULOS_{a.Kind.ToUpperInvariant()}=control: Steuern gibt es hier noch nicht, es gilt read.");
            if (a.Address == AddressSource.Env) settings.Address(a.Kind, w);
        }
        return w;
    }

    private ModuleMode Ceiling(IIntegration a) => settings.Ceiling(a.Kind, a.MaxLevel);

    // ---------- Liste ----------

    private async Task EnsureRowsAsync(CancellationToken ct)
    {
        await _ensure.WaitAsync(ct);
        try
        {
            foreach (var a in _adapters.Values)
            {
                if (a.Address != AddressSource.Env || Ceiling(a) == ModuleMode.Off || _ensured.Contains(a.Kind)) continue;
                await store.EnsureAsync(a.Kind, a.Name, a.Icon, a.DefaultIntervalSeconds, a.DefaultMaxBodyKb, null, ct);
                _ensured.Add(a.Kind);
            }
        }
        finally { _ensure.Release(); }
    }

    /// <summary>Welche Arten die Oberflaeche anbieten darf (Obergrenze der Umgebung, nicht die gespeicherte Stufe): fuer GET /api/modules. Dazu Caddy und DDNS, wenn ihr Schalter an ist.</summary>
    public Dictionary<string, string> Offered()
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var a in _adapters.Values) if (Ceiling(a) != ModuleMode.Off) d[a.Kind] = IntegrationLevels.Name(Ceiling(a));
        return d;
    }

    public async Task<IntegrationInfo[]> ListAsync(CancellationToken ct)
    {
        await EnsureRowsAsync(ct);
        var list = new List<IntegrationInfo>();
        foreach (var r in await store.ListAsync(ct))
            if (_adapters.TryGetValue(r.Kind, out var a) && Ceiling(a) != ModuleMode.Off) list.Add(Info(r, a));
        foreach (var v in _virtuals.Values) if (v.Mode != ModuleMode.Off) list.Add(VirtualInfo(v));
        return [.. list];
    }

    private static string Level(ModuleMode m) => IntegrationLevels.Name(m);

    private IntegrationInfo Info(IntegrationRecord r, IIntegration a)
    {
        var ceiling = Ceiling(a);
        var effective = r.Paused ? ModuleMode.Off : IntegrationLevels.Min(r.Level, ceiling);
        var address = a.Address == AddressSource.Env ? settings.Address(a.Kind)?.GetLeftPart(UriPartial.Authority) ?? "" : r.BaseUrl;
        return new IntegrationInfo(r.Id.ToString(), r.Kind, r.Name, r.Icon, false, a.Address == AddressSource.Env ? "env" : "ui", address, r.PlainHttp, Level(r.Level), Level(effective), Level(ceiling), r.Paused,
            r.HasReadSecret, r.HasControlSecret, r.SecretFile, r.TlsPin.Length > 0, r.TlsPin, r.IntervalSeconds, r.TimeoutSeconds, r.MaxBodyKb, a.UsesCredentials, a.SelfTest,
            a is ILogSource && settings.DockerLogsForAll, address.Length > 0);
    }

    private static IntegrationInfo VirtualInfo(IVirtualIntegration v) =>
        new(v.Id, v.Kind, v.Name, v.Icon, true, "server", "", false, Level(v.Mode), Level(v.Mode), Level(v.Mode), false, false, false, "", false, "", 30, 5, 256, false, false, false, true);

    public async Task<Outcome<IntegrationInfo>> GetInfoAsync(string id, CancellationToken ct)
    {
        if (_virtuals.TryGetValue(id, out var v)) return v.Mode == ModuleMode.Off ? Outcome<IntegrationInfo>.Fail(Problem.Off) : Outcome<IntegrationInfo>.Of(VirtualInfo(v));
        var (r, a, p) = await FindAsync(id, ct);
        return r is null ? Outcome<IntegrationInfo>.Fail(p) : Outcome<IntegrationInfo>.Of(Info(r, a!));
    }

    private async Task<(IntegrationRecord?, IIntegration?, Problem)> FindAsync(string id, CancellationToken ct)
    {
        if (!Guid.TryParse(id, out var guid)) return (null, null, Problem.NotFound);
        await EnsureRowsAsync(ct);
        if (await store.GetAsync(guid, ct) is not { } r || !_adapters.TryGetValue(r.Kind, out var a)) return (null, null, Problem.NotFound);
        return Ceiling(a) == ModuleMode.Off ? (null, null, Problem.Off) : (r, a, Problem.None);
    }

    private ModuleMode Effective(IntegrationRecord r, IIntegration a) => r.Paused ? ModuleMode.Off : IntegrationLevels.Min(r.Level, Ceiling(a));

    // ---------- Status ----------

    public async Task<Outcome<IntegrationStatus>> StatusAsync(string id, bool force, CancellationToken ct)
    {
        if (_virtuals.TryGetValue(id, out var v))
        {
            if (v.Mode == ModuleMode.Off) return Outcome<IntegrationStatus>.Fail(Problem.Off);
            var t = new Target(v.Id, v.Kind, v.Name, v.Mode, false, 30, c => v.PollAsync(time, c));
            return Outcome<IntegrationStatus>.Of(await PollAsync(t, force, ct));
        }
        var (r, a, p) = await FindAsync(id, ct);
        if (r is null) return Outcome<IntegrationStatus>.Fail(p);
        var level = Effective(r, a!);
        var rt = Rt(id);
        if (level == ModuleMode.Off) return Outcome<IntegrationStatus>.Of(Compose(new Target(id, r.Kind, r.Name, level, r.Paused, r.IntervalSeconds, _ => throw new InvalidOperationException()), rt));
        var target = new Target(id, r.Kind, r.Name, level, false, r.IntervalSeconds, async c =>
        {
            var ctx = Context(r, a!, level, rt);
            if (a!.SelfTest) await EnsureTestedAsync(rt, a, ctx, force, c);
            return await a.PollAsync(ctx, c);
        });
        return Outcome<IntegrationStatus>.Of(await PollAsync(target, force, ct));
    }

    private sealed record Target(string Id, string Kind, string Name, ModuleMode Level, bool Paused, int IntervalSeconds, Func<CancellationToken, Task<IntegrationSnapshot>> Poll);

    private IntegrationContext Context(IntegrationRecord r, IIntegration a, ModuleMode level, Runtime rt)
    {
        var baseUri = a.Address == AddressSource.Env ? settings.Address(a.Kind) : Uri.TryCreate(r.BaseUrl, UriKind.Absolute, out var u) ? u : null;
        if (baseUri is null) throw new IntegrationException("notConfigured");
        // Ein Client je Adresse und Pin; wechselt einer von beiden, wird ein neuer gebaut
        var key = baseUri + "|" + r.TlsPin;
        if (rt.Client is null || rt.ClientKey != key) { rt.Client?.Dispose(); rt.Client = httpFactory.Create(r); rt.ClientKey = key; }
        return new IntegrationContext(r, baseUri, level, rt.Client, httpFactory.Hosts, time, secrets, rt.Gate);
    }

    /// <summary>Der Selbsttest vor dem ersten Abruf (und alle 6 Stunden, und bei "jetzt pruefen"): besteht er nicht, gibt es keine Abfrage.</summary>
    private async Task EnsureTestedAsync(Runtime rt, IIntegration a, IntegrationContext ctx, bool force, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (rt.TestOk is null || force || now - rt.TestAt > SelfTestEvery)
        {
            var result = await a.TestAsync(ctx, ct);
            rt.TestOk = result.Ok; rt.TestError = result.Error; rt.TestAt = now;
        }
        if (rt.TestOk != true) throw new IntegrationException(rt.TestError ?? "notHardened");
    }

    private async Task<IntegrationStatus> PollAsync(Target t, bool force, CancellationToken ct)
    {
        var rt = Rt(t.Id);
        var interval = TimeSpan.FromSeconds(t.IntervalSeconds);
        await rt.Flight.WaitAsync(ct);      // ein Abruf je Integration; wer wartet, sieht danach das frische Ergebnis
        try
        {
            var now = time.GetUtcNow();
            if (force) { rt.Failures = 0; rt.NextTry = null; }
            else if (rt.LastTry is { } last && now - last < interval) return Compose(t, rt);
            else if (rt.NextTry is { } next && now < next) return Compose(t, rt);

            var cancel = rt.Cancel;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct, cancel.Token);
            cts.CancelAfter(PollLimit);
            rt.LastTry = now;
            try
            {
                var snap = await t.Poll(cts.Token);
                rt.Last = snap; rt.LastOkAt = time.GetUtcNow(); rt.Failures = 0; rt.AuthFailures = 0; rt.NextTry = null; rt.LastError = null; rt.LastHttp = null;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Not-Aus (pause) oder zu langsam: bei Not-Aus ist die Stufe jetzt off und nichts bleibt stehen
                if (cancel.IsCancellationRequested) return Compose(t with { Level = ModuleMode.Off, Paused = rt.CancelPaused }, rt);
                Fail(rt, "timeout", null, t, interval);
            }
            catch (IntegrationException e) { Fail(rt, e.Code, e.HttpStatus, t, interval); }
            catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or InvalidCastException or ArgumentException or OverflowException)
            {
                Fail(rt, "invalid", null, t, interval);       // eine unerwartete Antwort ist "invalid", nie ein Raten
            }
            if (rt.AuthFailures >= AuthPauseAfter && Guid.TryParse(t.Id, out var guid))
            {
                // Zugang abgelehnt: nach drei Versuchen nicht weiter probieren (Sperren beim Ziel vermeiden)
                rt.AuthFailures = 0;
                await store.SetPausedAsync(guid, true, ct);
                CancelPolls(t.Id, true);
                await AuditAsync(null, guid, t.Kind, "pause", "", "auto", true, "auth", "drei abgelehnte Anmeldungen in Folge", ct);
                return Compose(t with { Level = ModuleMode.Off, Paused = true }, rt);
            }
            return Compose(t, rt);
        }
        finally { rt.Flight.Release(); }
    }

    private void Fail(Runtime rt, string code, int? http, Target t, TimeSpan interval)
    {
        rt.Failures++; rt.LastError = code; rt.LastHttp = http;
        rt.AuthFailures = code == "auth" ? rt.AuthFailures + 1 : 0;
        if (rt.Failures >= BackoffAfter)
        {
            var wait = TimeSpan.FromTicks(Math.Min(MaxBackoff.Ticks, interval.Ticks * (1L << Math.Min(rt.Failures - BackoffAfter + 1, 10))));
            rt.NextTry = time.GetUtcNow() + wait;
        }
        if (code == "notHardened") rt.Last = null;       // von einem Proxy, der Schreibzugriffe durchlaesst, wird nichts mehr angezeigt
        log.LogWarning("Integration {Kind}: Abruf fehlgeschlagen ({Code}, {Failures} in Folge)", t.Kind, code, rt.Failures);
    }

    private IntegrationStatus Compose(Target t, Runtime rt)
    {
        var now = time.GetUtcNow();
        var health = new IntegrationHealth(rt.Failures, rt.LastOkAt, rt.NextTry);
        if (t.Level == ModuleMode.Off)
            return new IntegrationStatus(t.Id, t.Kind, t.Name, Level(t.Level), t.Paused ? "paused" : "off", "idle", false, t.Paused, null, null, null, null, [], 0, [], health);
        var interval = TimeSpan.FromSeconds(t.IntervalSeconds);
        var last = rt.Last;
        if (last is null)
        {
            if (rt.LastError is null) return new IntegrationStatus(t.Id, t.Kind, t.Name, Level(t.Level), "unknown", "idle", false, false, null, null, null, null, [], 0, [], health);
            var light = rt.LastError is "notConfigured" or "busy" ? "idle" : "bad";
            return new IntegrationStatus(t.Id, t.Kind, t.Name, Level(t.Level), rt.LastError == "notConfigured" ? "unknown" : "down", light, false, false, rt.LastTry, null, rt.LastError, rt.LastHttp, [], 0, [], health);
        }
        if (rt.LastError is null)
            return new IntegrationStatus(t.Id, t.Kind, t.Name, Level(t.Level), last.State, last.Level, false, false, last.CheckedAt, last.Ms, null, null, last.Metrics, last.Items.Length, last.Info, health);
        // Der letzte Abruf ist gescheitert: der letzte gute Stand bleibt drei Intervalle als "veraltet" sichtbar, danach grau
        var fresh = now - last.CheckedAt <= interval * 3;
        return new IntegrationStatus(t.Id, t.Kind, t.Name, Level(t.Level), fresh ? last.State : "unknown", fresh ? last.Level : "idle", true, false, last.CheckedAt, null, rt.LastError, rt.LastHttp,
            fresh ? last.Metrics : [], fresh ? last.Items.Length : 0, last.Info, health);
    }

    public async Task<Outcome<IntegrationItem[]>> ItemsAsync(string id, string? type, CancellationToken ct)
    {
        var s = await StatusAsync(id, false, ct);
        if (!s.Ok) return Outcome<IntegrationItem[]>.Fail(s.Problem);
        var rt = Rt(id);
        // Nur frische oder veraltete (noch nicht graue) Eintraege; bei Off und paused gibt es keine
        if (s.Value!.State is "off" or "paused" || rt.Last is null || (s.Value.State == "unknown" && s.Value.Stale)) return Outcome<IntegrationItem[]>.Of([]);
        return Outcome<IntegrationItem[]>.Of([.. rt.Last.Items.Where(i => type is null || i.Type == type)]);
    }

    // ---------- Kennzahlen und Protokolle je Eintrag ----------

    public async Task<Outcome<ItemStats[]>> StatsAsync(string id, IReadOnlyList<string> ids, CancellationToken ct)
    {
        if (ids.Count == 0 || ids.Count > MaxStatsItems) return Outcome<ItemStats[]>.Fail(Problem.TooManyItems);
        var (r, a, p) = await FindAsync(id, ct);
        if (r is null) return Outcome<ItemStats[]>.Fail(p);
        if (Effective(r, a!) == ModuleMode.Off) return Outcome<ItemStats[]>.Fail(Problem.NotReadable);
        if (a is not IStatsSource source) return Outcome<ItemStats[]>.Fail(Problem.NotFound);
        var rt = Rt(id);
        var items = rt.Last?.Items ?? (await ItemsAsync(id, null, ct)).Value ?? [];
        var known = items.ToDictionary(i => i.Id);
        if (ids.Any(i => !known.ContainsKey(i))) return Outcome<ItemStats[]>.Fail(Problem.UnknownItem);       // nur Ids aus dem letzten Abruf
        var now = time.GetUtcNow();
        var result = new List<ItemStats>();
        var missing = new List<IntegrationItem>();
        foreach (var i in ids.Distinct())
            if (rt.Stats.TryGetValue(i, out var c) && now - c.At < StatsCache) result.Add(c.Stats); else missing.Add(known[i]);
        if (missing.Count > 0)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct, rt.Cancel.Token);
            cts.CancelAfter(PollLimit);
            try
            {
                var fresh = await source.StatsAsync(Context(r, a, Effective(r, a), rt), missing, cts.Token);
                foreach (var s in fresh) { rt.Stats[s.Id] = (time.GetUtcNow(), s); result.Add(s); }
            }
            catch (IntegrationException) { return Outcome<ItemStats[]>.Fail(Problem.TestFailed); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Outcome<ItemStats[]>.Fail(Problem.NotReadable); }
        }
        return Outcome<ItemStats[]>.Of([.. result.OrderBy(s => ids.ToList().IndexOf(s.Id))]);
    }

    public async Task<Outcome<LogTail>> LogsAsync(string id, string itemId, int tail, CancellationToken ct)
    {
        var (r, a, p) = await FindAsync(id, ct);
        if (r is null) return Outcome<LogTail>.Fail(p);
        if (Effective(r, a!) == ModuleMode.Off) return Outcome<LogTail>.Fail(Problem.NotReadable);
        if (a is not ILogSource source) return Outcome<LogTail>.Fail(Problem.NotFound);
        var rt = Rt(id);
        var items = rt.Last?.Items ?? (await ItemsAsync(id, null, ct)).Value ?? [];
        var item = items.FirstOrDefault(i => i.Id == itemId);
        if (item is null) return Outcome<LogTail>.Fail(Problem.UnknownItem);
        if (!source.CanLogs(item, settings)) return Outcome<LogTail>.Fail(Problem.LogsClosed);
        try { return Outcome<LogTail>.Of(await source.LogsAsync(Context(r, a, Effective(r, a), rt), item, Math.Clamp(tail, 1, MaxLogLines), ct)); }
        catch (IntegrationException) { return Outcome<LogTail>.Fail(Problem.TestFailed); }
    }

    // ---------- Updates (optionale Faehigkeit, nur lesen) ----------

    public static readonly TimeSpan UpdatesCache = TimeSpan.FromMinutes(5);
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, UpdateInfo[] Info)> _updates = new();

    /// <summary>Die Update-Lage einer Integration (nur Arten mit <see cref="IUpdateSource"/>; sonst NotFound). Das Pruefen ist teuer, darum 5 Minuten Zwischenspeicher, "force" ueberspringt ihn.</summary>
    public async Task<Outcome<UpdateInfo[]>> UpdatesAsync(string id, bool force, CancellationToken ct)
    {
        var (r, a, p) = await FindAsync(id, ct);
        if (r is null) return Outcome<UpdateInfo[]>.Fail(p);
        if (a is not IUpdateSource source) return Outcome<UpdateInfo[]>.Fail(Problem.NotFound);
        var level = Effective(r, a);
        if (level == ModuleMode.Off) return Outcome<UpdateInfo[]>.Fail(Problem.NotReadable);
        var now = time.GetUtcNow();
        if (!force && _updates.TryGetValue(id, out var c) && now - c.At < UpdatesCache) return Outcome<UpdateInfo[]>.Of(c.Info);
        var rt = Rt(id);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct, rt.Cancel.Token);
        cts.CancelAfter(PollLimit);
        try
        {
            var info = await source.UpdatesAsync(Context(r, a, level, rt), cts.Token);
            _updates[id] = (time.GetUtcNow(), info);
            return Outcome<UpdateInfo[]>.Of(info);
        }
        catch (IntegrationException) { return Outcome<UpdateInfo[]>.Fail(Problem.TestFailed); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Outcome<UpdateInfo[]>.Fail(Problem.NotReadable); }
    }

    /// <summary>Die Uebersicht ueber alle Integrationen, die Updates melden koennen (und eingeschaltet sind). Eine, die nicht antwortet, fehlt einfach.</summary>
    public async Task<UpdateInfo[]> AllUpdatesAsync(CancellationToken ct)
    {
        var result = new List<UpdateInfo>();
        foreach (var i in await ListAsync(ct))
        {
            if (i.Virtual || i.EffectiveLevel == "off" || !_adapters.TryGetValue(i.Kind, out var a) || a is not IUpdateSource) continue;
            var u = await UpdatesAsync(i.Id, false, ct);
            if (u.Ok) result.AddRange(u.Value!);
        }
        return [.. result];
    }

    // ---------- Test-Verbindung ----------

    public async Task<Outcome<IntegrationTest>> TestAsync(string id, Actor actor, CancellationToken ct)
    {
        var (r, a, p) = await FindAsync(id, ct);
        if (r is null) return Outcome<IntegrationTest>.Fail(p);
        IntegrationTest result;
        try { result = await a!.TestAsync(Context(r, a, Effective(r, a) == ModuleMode.Off ? ModuleMode.Read : Effective(r, a), Rt(id)), ct); }
        catch (IntegrationException e) { result = new IntegrationTest(false, e.Code, [new IntegrationCheck("connect", false, e.Code)], []); }
        if (a!.SelfTest) { var rt = Rt(id); rt.TestOk = result.Ok; rt.TestError = result.Error; rt.TestAt = time.GetUtcNow(); }
        await AuditAsync(actor, r.Id, r.Kind, "test", "", "button", result.Ok, result.Ok ? "ok" : result.Error ?? "failed", string.Join(", ", result.Checks.Select(c => c.Name + (c.Ok ? "" : ":" + c.Error))), ct);
        return Outcome<IntegrationTest>.Of(result);
    }

    // ---------- Konfiguration ----------

    public async Task<Outcome<IntegrationInfo>> SetConfigAsync(string id, IntegrationConfigRequest body, Actor actor, CancellationToken ct)
    {
        if (_virtuals.ContainsKey(id)) return Outcome<IntegrationInfo>.Fail(Problem.Virtual);
        var (old, a, p) = await FindAsync(id, ct);
        if (old is null) return Outcome<IntegrationInfo>.Fail(p);
        var ceiling = Ceiling(a!);

        async Task<Outcome<IntegrationInfo>> Refuse(Problem why, string field)
        {
            await AuditAsync(actor, old.Id, old.Kind, "config", field, "button", false, "refused", why.ToString(), ct);
            return Outcome<IntegrationInfo>.Fail(why);
        }

        var name = old.Name;
        if (body.Name is not null) { name = body.Name.Trim(); if (name.Length is < 1 or > 60) return Outcome<IntegrationInfo>.Fail(Problem.BadName); }
        var icon = old.Icon;
        if (body.Icon is not null) { icon = body.Icon.Trim(); if (!ServiceRules.Icons.Contains(icon)) return Outcome<IntegrationInfo>.Fail(Problem.BadIcon); }

        var level = old.Level;
        if (body.Level is not null)
        {
            if (IntegrationLevels.Parse(body.Level) is not { } parsed) return Outcome<IntegrationInfo>.Fail(Problem.BadLevel);
            if (parsed > ceiling) return await Refuse(Problem.AboveCeiling, "level");
            level = parsed;
        }

        var baseUrl = old.BaseUrl;
        var plain = body.PlainHttp ?? old.PlainHttp;
        if (body.BaseUrl is not null)
        {
            if (a!.Address == AddressSource.Env) { if (body.BaseUrl.Length > 0) return Outcome<IntegrationInfo>.Fail(Problem.AddressFromEnv); }
            else
            {
                var warnings = new List<string>();
                if (OutboundHttp.ParseHttpUrl("baseUrl", body.BaseUrl, warnings, rootOnly: true) is not { } uri) return Outcome<IntegrationInfo>.Fail(Problem.BadAddress);
                if (!httpFactory.Hosts.Allows(uri.Host)) return await Refuse(Problem.AddressNotAllowed, "baseUrl");
                baseUrl = uri.GetLeftPart(UriPartial.Authority);
            }
        }
        // Zugangsdaten gehen nur ueber https; http nur mit ausdruecklichem Haken und nur zu einer Adresse im eigenen Netz
        if (a!.UsesCredentials && a.Address == AddressSource.Ui && baseUrl.StartsWith("http://", StringComparison.Ordinal))
        {
            var host = new Uri(baseUrl).Host;
            var literalPublic = System.Net.IPAddress.TryParse(host.Trim('[', ']'), out var ip) && !DdnsMonitor.IsPrivate(ip);
            if (!plain || literalPublic) return Outcome<IntegrationInfo>.Fail(Problem.NeedsHttps);
        }

        var anySecret = !string.IsNullOrEmpty(body.ReadSecret) || !string.IsNullOrEmpty(body.ControlSecret);
        if (!a.UsesCredentials && (anySecret || !string.IsNullOrEmpty(body.SecretFile))) return Outcome<IntegrationInfo>.Fail(Problem.NoCredentials);
        if (anySecret && !box.Enabled) return Outcome<IntegrationInfo>.Fail(Problem.NoSecretKey);
        var secretFile = old.SecretFile;
        if (body.SecretFile is not null)
        {
            secretFile = body.SecretFile.Trim();
            if (secretFile.Length > 0 && (secretFile.Length > 200 || !secretFile.StartsWith('/') || secretFile.Contains("..") || secretFile.Any(char.IsControl))) return Outcome<IntegrationInfo>.Fail(Problem.BadSecretFile);
        }

        var pin = old.TlsPin;
        if (body.TlsPin is not null)
        {
            if (body.TlsPin.Trim().Length == 0) pin = "";
            else if (GuardedHttp.NormalizePin(body.TlsPin) is { } n) pin = n;
            else return Outcome<IntegrationInfo>.Fail(Problem.BadPin);
        }

        var interval = body.IntervalSeconds ?? old.IntervalSeconds;
        if (interval is < ServiceRules.MinInterval or > ServiceRules.MaxInterval) return Outcome<IntegrationInfo>.Fail(Problem.BadInterval);
        var timeout = body.TimeoutSeconds ?? old.TimeoutSeconds;
        if (timeout is < 2 or > 30) return Outcome<IntegrationInfo>.Fail(Problem.BadTimeout);
        var maxKb = body.MaxBodyKb ?? old.MaxBodyKb;
        if (maxKb is < 64 or > 2048) return Outcome<IntegrationInfo>.Fail(Problem.BadBodyLimit);

        var options = old.Options;
        if (body.PlainHttp is not null) options = JsonSerializer.Serialize(new Dictionary<string, bool> { ["plainHttp"] = plain });

        var updated = old with
        {
            Name = name, Icon = icon, Level = level, BaseUrl = baseUrl, SecretFile = secretFile, TlsPin = pin, IntervalSeconds = interval, TimeoutSeconds = timeout, MaxBodyKb = maxKb, Options = options,
        };

        // Einschalten (off -> read oder control): bei Arten mit Selbsttest muss er jetzt bestehen. Das Ziel wird dafuer mit der neuen Konfiguration getestet.
        var tested = false;
        if (old.Level == ModuleMode.Off && level != ModuleMode.Off && a.SelfTest)
        {
            tested = true;
            IntegrationTest test;
            var rt0 = Rt(id);
            try { test = await a.TestAsync(Context(updated, a, level, rt0), ct); }
            catch (IntegrationException e) { test = new IntegrationTest(false, e.Code, [], []); }
            rt0.TestOk = test.Ok; rt0.TestError = test.Error; rt0.TestAt = time.GetUtcNow();
            if (!test.Ok)
            {
                await AuditAsync(actor, old.Id, old.Kind, "level", "off -> " + Level(level), "button", false, test.Error ?? "failed", "Selbsttest nicht bestanden", ct);
                return Outcome<IntegrationInfo>.Fail(test.Error == "notHardened" ? Problem.NotHardened : Problem.TestFailed);
            }
        }

        // Adresse oder Pin gewechselt: gespeicherte Zugaenge gehen weg, damit ein Geheimnis nie zu einem anderen Ziel geht
        var redirected = baseUrl != old.BaseUrl || pin != old.TlsPin;
        var cleared = false;
        if (redirected && (old.HasReadSecret || old.HasControlSecret)) cleared = await store.ClearSecretsAsync(old.Id, ct);
        if (redirected && old.SecretFile.Length > 0 && body.SecretFile is null) { updated = updated with { SecretFile = "" }; cleared = true; }

        var saved = await store.UpdateAsync(updated, ct);
        if (saved is null) return Outcome<IntegrationInfo>.Fail(Problem.NotFound);

        foreach (var (purpose, value) in new[] { ("read", body.ReadSecret), ("control", body.ControlSecret) })
        {
            if (value is null) continue;
            if (value.Length == 0) { if (await HasSecret(old.Id, purpose, ct)) { await store.RemoveSecretAsync(old.Id, purpose, ct); await AuditAsync(actor, old.Id, old.Kind, "secret", purpose, "button", true, "removed", "", ct); } }
            else
            {
                var secretId = Guid.NewGuid();
                await store.SetSecretAsync(old.Id, purpose, secretId, box.Encrypt(value, secretId), ct);
                await AuditAsync(actor, old.Id, old.Kind, "secret", purpose, "button", true, "set", "", ct);     // nie der Wert
            }
        }
        if (cleared) await AuditAsync(actor, old.Id, old.Kind, "secret", "all", "button", true, "cleared", "Adresse oder Pin geaendert", ct);

        var changed = new List<string>();
        if (name != old.Name) changed.Add("name");
        if (icon != old.Icon) changed.Add("icon");
        if (baseUrl != old.BaseUrl) changed.Add("baseUrl");
        if (plain != old.PlainHttp) changed.Add("plainHttp");
        if (secretFile != old.SecretFile) changed.Add("secretFile");
        if (interval != old.IntervalSeconds) changed.Add($"interval {old.IntervalSeconds} -> {interval}");
        if (timeout != old.TimeoutSeconds) changed.Add($"timeout {old.TimeoutSeconds} -> {timeout}");
        if (maxKb != old.MaxBodyKb) changed.Add($"maxBodyKb {old.MaxBodyKb} -> {maxKb}");
        if (changed.Count > 0) await AuditAsync(actor, old.Id, old.Kind, "config", "", "button", true, "changed", string.Join(", ", changed), ct);
        if (pin != old.TlsPin) await AuditAsync(actor, old.Id, old.Kind, "pin", "", "button", true, pin.Length > 0 ? "set" : "removed", "", ct);
        if (level != old.Level) await AuditAsync(actor, old.Id, old.Kind, "level", "", "button", true, Level(level), Level(old.Level) + " -> " + Level(level), ct);

        Forget(id);
        if (redirected && !tested) Rt(id).TestOk = null;           // ein neues Ziel muss den Selbsttest neu bestehen
        if (Effective(saved, a) == ModuleMode.Off) CancelPolls(id, false);
        return Outcome<IntegrationInfo>.Of(Info(await store.GetAsync(old.Id, ct) ?? saved, a));
    }

    private async Task<bool> HasSecret(Guid id, string purpose, CancellationToken ct) => await store.GetSecretAsync(id, purpose, ct) is not null;

    // ---------- Not-Aus ----------

    /// <summary>Not-Aus: die wirksame Stufe wird sofort off, laufende Abrufe werden abgebrochen, der Zwischenspeicher geleert. Nichts wird geloescht.</summary>
    public async Task<Outcome<IntegrationInfo>> PauseAsync(string id, bool paused, Actor actor, CancellationToken ct)
    {
        if (_virtuals.ContainsKey(id)) return Outcome<IntegrationInfo>.Fail(Problem.Virtual);
        var (r, a, p) = await FindAsync(id, ct);
        if (r is null) return Outcome<IntegrationInfo>.Fail(p);
        if (r.Paused != paused)
        {
            await store.SetPausedAsync(r.Id, paused, ct);
            if (paused) CancelPolls(id, true);
            Forget(id);
            await AuditAsync(actor, r.Id, r.Kind, paused ? "pause" : "resume", "", "button", true, paused ? "off" : "on", "", ct);
        }
        return Outcome<IntegrationInfo>.Of(Info(r with { Paused = paused }, a!));
    }

    private void CancelPolls(string id, bool paused)
    {
        var rt = Rt(id);
        rt.CancelPaused = paused;
        var old = rt.Cancel;
        rt.Cancel = new CancellationTokenSource();
        old.Cancel();
        rt.Last = null;
    }

    /// <summary>Vergisst Zwischenspeicher, Fehlerstand und Selbsttest (nach einer Aenderung der Konfiguration).</summary>
    private void Forget(string id)
    {
        var rt = Rt(id);
        rt.Last = null; rt.LastTry = null; rt.NextTry = null; rt.Failures = 0; rt.AuthFailures = 0; rt.LastError = null; rt.Stats.Clear();
        _updates.TryRemove(id, out _);
    }

    // ---------- Verlauf ----------

    public Task AuditAsync(Actor? actor, Guid? integrationId, string kind, string action, string target, string trigger, bool ok, string outcome, string detail, CancellationToken ct) =>
        audit.AddAsync(new IntegrationAuditEntry(time.GetUtcNow(), actor?.UserId, actor?.UserName, integrationId, kind, action, target, trigger, ok, outcome, detail), ct);

    /// <param name="id">null: alle sichtbaren Integrationen (fuer die Aktivitaeten am Handy)</param>
    public async Task<Outcome<IntegrationAuditEntry[]>> HistoryAsync(string? id, int count, CancellationToken ct)
    {
        if (id is null)
        {
            var visible = _adapters.Values.Where(a => Ceiling(a) != ModuleMode.Off).Select(a => a.Kind).ToHashSet();
            var all = await audit.RecentAsync(null, Math.Min(count * 3, 300), ct);
            return Outcome<IntegrationAuditEntry[]>.Of([.. all.Where(e => visible.Contains(e.Kind)).Take(count)]);
        }
        var (r, _, p) = await FindAsync(id, ct);
        return r is null ? Outcome<IntegrationAuditEntry[]>.Fail(p) : Outcome<IntegrationAuditEntry[]>.Of([.. await audit.RecentAsync(r.Id, count, ct)]);
    }
}

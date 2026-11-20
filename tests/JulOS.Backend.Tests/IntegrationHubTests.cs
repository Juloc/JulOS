using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Backend.Integrations;
using JulOS.Backend.Logic;
using JulOS.Backend.Modules;
using Microsoft.Extensions.Logging.Abstractions;

namespace JulOS.Backend.Tests;

/// <summary>Die Integrationsschicht gegen eine echte Datenbank: Obergrenze, Zwischenspeicher, Single-Flight, Ausfall und Wartezeit, Not-Aus, Zugangsdaten, Pruefungen, Verlauf, Selbsttest.</summary>
public sealed class IntegrationHubTests
{
    private static readonly string Key = Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)(i + 7)).ToArray());
    private static readonly Actor Jul = new(Guid.NewGuid(), "jul");
    private const string Secret = "wegwerf-geheim-4711";

    private sealed class Rig : IAsyncDisposable
    {
        public TestDb Db = null!;
        public ManualTime Time = new(new DateTimeOffset(2026, 11, 19, 12, 0, 0, TimeSpan.Zero));
        public IntegrationHub Hub = null!;
        public IntegrationStore Store = null!;
        public IntegrationAuditStore Audit = null!;
        public FakeIntegration Fake = new();
        public FakeDockerProxy Docker = new();
        public CountingSecrets Secrets = null!;
        public SecretBox Box = new(Key);

        public static async Task<Rig> CreateAsync(Dictionary<string, string?> env, IEnumerable<IVirtualIntegration>? virtuals = null)
        {
            var r = new Rig { Db = await TestDb.CreateAsync() };
            r.Store = new IntegrationStore(r.Db.Data);
            r.Audit = new IntegrationAuditStore(r.Db.Data);
            var settings = new IntegrationSettings(k => env.GetValueOrDefault(k));
            r.Secrets = new CountingSecrets(new IntegrationSecrets(r.Store, r.Box));
            var http = new IntegrationHttpFactory(settings.Hosts(), row => r.Docker);
            r.Hub = new IntegrationHub(r.Store, r.Audit, settings, [r.Fake, new DockerIntegration()], virtuals ?? [], http, r.Secrets, r.Box, r.Time, NullLogger<IntegrationHub>.Instance);
            return r;
        }

        public async Task<string> FakeRowAsync(string level = "read")
        {
            var row = await Store.EnsureAsync("fake", "Fake", "server", 30, 256, null);
            await Db.ExecAsync("update integrations set level = $2, base_url = 'https://10.0.0.10:8006' where id = $1", row.Id, level);
            return row.Id.ToString();
        }

        public async Task<string> DockerRowAsync(string level = "off")
        {
            var info = (await Hub.ListAsync(CancellationToken.None)).Single(i => i.Kind == "docker");
            await Db.ExecAsync("update integrations set level = $2 where id = $1", Guid.Parse(info.Id), level);
            return info.Id;
        }

        public async ValueTask DisposeAsync() => await Db.DisposeAsync();
    }

    private static Dictionary<string, string?> Env(string fake = "control", string? max = null, string? docker = null) => new()
    {
        ["JULOS_FAKE"] = fake, ["JULOS_INTEGRATIONS_MAX"] = max, ["JULOS_DOCKER"] = docker, ["JULOS_DOCKER_URL"] = docker is null ? null : "http://docker-proxy:2375",
    };

    private static IntegrationConfigRequest Cfg(string? level = null, string? baseUrl = null, string? readSecret = null, string? controlSecret = null, string? pin = null, int? interval = null, bool? plain = null, string? file = null,
        string? name = null, string? icon = null, int? timeout = null, int? maxKb = null) => new(name, icon, level, baseUrl, plain, readSecret, controlSecret, file, pin, interval, timeout, maxKb);

    private static async Task<IntegrationStatus> Status(Rig r, string id, bool force = false) => (await r.Hub.StatusAsync(id, force, CancellationToken.None)).Value!;

    // ---------- Stufen und Obergrenze ----------

    [Fact]
    public async Task Everything_is_off_by_default_and_a_kind_without_its_switch_is_invisible()
    {
        await using var r = await Rig.CreateAsync(new());
        Assert.Empty(await r.Hub.ListAsync(CancellationToken.None));
        Assert.Empty(r.Hub.Offered());
        var id = await r.FakeRowAsync();
        Assert.Equal(Problem.Off, (await r.Hub.StatusAsync(id, false, CancellationToken.None)).Problem);
        Assert.Equal(Problem.Off, (await r.Hub.SetConfigAsync(id, Cfg(level: "off"), Jul, CancellationToken.None)).Problem);
        Assert.Equal(0, r.Fake.Polls);
    }

    [Fact]
    public async Task A_stored_level_above_the_ceiling_acts_as_the_ceiling()
    {
        await using var r = await Rig.CreateAsync(Env(fake: "read"));
        var id = await r.FakeRowAsync("control");                       // von Hand in der Datenbank: mehr als erlaubt
        var info = (await r.Hub.GetInfoAsync(id, CancellationToken.None)).Value!;
        Assert.Equal(("control", "read", "read"), (info.Level, info.EffectiveLevel, info.Ceiling));
        Assert.Equal("read", (await Status(r, id)).Level);
    }

    [Fact]
    public async Task The_global_maximum_caps_every_kind_and_a_bad_value_means_off()
    {
        await using (var r = await Rig.CreateAsync(Env(fake: "control", max: "read")))
            Assert.Equal("read", (await r.Hub.GetInfoAsync(await r.FakeRowAsync("control"), CancellationToken.None)).Value!.EffectiveLevel);
        await using (var r = await Rig.CreateAsync(Env(fake: "control", max: "off")))
            Assert.Equal(Problem.Off, (await r.Hub.GetInfoAsync(await r.FakeRowAsync("control"), CancellationToken.None)).Problem);
        await using (var r = await Rig.CreateAsync(Env(fake: "control", max: "irgendwas")))
            Assert.Empty(await r.Hub.ListAsync(CancellationToken.None));
    }

    [Fact]
    public async Task The_ui_can_only_go_below_the_ceiling_and_a_refused_attempt_is_audited()
    {
        await using var r = await Rig.CreateAsync(Env(fake: "read"));
        var id = await r.FakeRowAsync("off");
        var up = await r.Hub.SetConfigAsync(id, Cfg(level: "control"), Jul, CancellationToken.None);
        Assert.Equal(Problem.AboveCeiling, up.Problem);
        Assert.Equal("off", (await r.Hub.GetInfoAsync(id, CancellationToken.None)).Value!.Level);
        var refused = (await r.Hub.HistoryAsync(id, 10, CancellationToken.None)).Value!.Single();
        Assert.Equal(("config", "level", false, "refused", Jul.UserId), (refused.Action, refused.Target, refused.Ok, refused.Outcome, refused.UserId));
        Assert.Equal("read", (await r.Hub.SetConfigAsync(id, Cfg(level: "read"), Jul, CancellationToken.None)).Value!.Level);
        Assert.Equal(Problem.BadLevel, (await r.Hub.SetConfigAsync(id, Cfg(level: "root"), Jul, CancellationToken.None)).Problem);
    }

    [Fact]
    public async Task A_kind_that_cannot_control_yet_is_capped_at_read_even_with_a_control_ceiling()
    {
        await using var r = await Rig.CreateAsync(Env(fake: "off", docker: "control"));
        var info = (await r.Hub.ListAsync(CancellationToken.None)).Single();
        Assert.Equal(("docker", "read"), (info.Kind, info.Ceiling));
        Assert.Contains(r.Hub.Warnings(), w => w.Contains("JULOS_DOCKER=control"));
        Assert.Equal(Problem.AboveCeiling, (await r.Hub.SetConfigAsync(info.Id, Cfg(level: "control"), Jul, CancellationToken.None)).Problem);
    }

    // ---------- Zwischenspeicher, Ausfall, Wartezeit ----------

    [Fact]
    public async Task Parallel_requests_cause_one_poll_and_the_cache_lasts_one_interval()
    {
        await using var r = await Rig.CreateAsync(Env());
        var id = await r.FakeRowAsync();
        var all = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Status(r, id)));
        Assert.Equal(1, r.Fake.Polls);
        Assert.All(all, s => Assert.Equal(("up", "ok", false), (s.State, s.Light, s.Stale)));
        r.Time.Advance(TimeSpan.FromSeconds(29)); await Status(r, id);
        Assert.Equal(1, r.Fake.Polls);
        r.Time.Advance(TimeSpan.FromSeconds(2)); await Status(r, id);
        Assert.Equal(2, r.Fake.Polls);
        await Status(r, id, force: true);
        Assert.Equal(3, r.Fake.Polls);
    }

    [Fact]
    public async Task A_failed_poll_keeps_the_last_good_state_as_stale_for_three_intervals_then_goes_grey()
    {
        await using var r = await Rig.CreateAsync(Env());
        var id = await r.FakeRowAsync();
        await Status(r, id);
        r.Fake.Poll = (_, _) => throw new IntegrationException("timeout");
        r.Time.Advance(TimeSpan.FromSeconds(31));
        var stale = await Status(r, id);
        Assert.Equal(("up", "ok", true, "timeout"), (stale.State, stale.Light, stale.Stale, stale.Error));
        Assert.Single(stale.Metrics);
        r.Time.Advance(TimeSpan.FromSeconds(95));                                  // mehr als drei Intervalle seit dem letzten guten Abruf
        var grey = await Status(r, id);
        Assert.Equal(("unknown", "idle", true), (grey.State, grey.Light, grey.Stale));
        Assert.Empty(grey.Metrics);
    }

    [Fact]
    public async Task After_three_failures_the_server_waits_longer_each_time_and_check_now_resets_it()
    {
        await using var r = await Rig.CreateAsync(Env());
        var id = await r.FakeRowAsync();
        r.Fake.Poll = (_, _) => throw new IntegrationException("refused");
        var s = await Status(r, id);                                               // 1
        Assert.Equal(("down", "bad", "refused"), (s.State, s.Light, s.Error));
        r.Time.Advance(TimeSpan.FromSeconds(31)); await Status(r, id);            // 2
        r.Time.Advance(TimeSpan.FromSeconds(31)); s = await Status(r, id);         // 3
        Assert.Equal(3, s.Health.Failures);
        Assert.NotNull(s.Health.NextTryAt);
        var polls = r.Fake.Polls;
        r.Time.Advance(TimeSpan.FromSeconds(40));                                  // Intervall um, aber die Wartezeit (60 s) noch nicht
        await Status(r, id);
        Assert.Equal(polls, r.Fake.Polls);
        r.Time.Advance(TimeSpan.FromSeconds(30));
        await Status(r, id);
        Assert.Equal(polls + 1, r.Fake.Polls);
        r.Fake.Poll = null;
        s = await Status(r, id, force: true);
        Assert.Equal((0, "up"), (s.Health.Failures, s.State));
        Assert.NotNull(s.Health.LastOkAt);
    }

    [Fact]
    public async Task The_backoff_is_capped_at_five_minutes()
    {
        await using var r = await Rig.CreateAsync(Env());
        var id = await r.FakeRowAsync();
        r.Fake.Poll = (_, _) => throw new IntegrationException("refused");
        IntegrationStatus s = null!;
        DateTimeOffset at = default;
        for (var i = 0; i < 14; i++) { at = r.Time.GetUtcNow(); s = await Status(r, id); r.Time.Advance(TimeSpan.FromMinutes(6)); }
        Assert.Equal(14, s.Health.Failures);
        Assert.Equal(TimeSpan.FromMinutes(5), s.Health.NextTryAt - at);
    }

    [Fact]
    public async Task Garbage_from_the_target_is_invalid_and_never_leaks_into_the_status()
    {
        await using var r = await Rig.CreateAsync(Env());
        var id = await r.FakeRowAsync();
        r.Fake.Poll = (_, _) => throw new JsonException("<html>geheimer Text</html>");
        var s = await Status(r, id);
        Assert.Equal("invalid", s.Error);
        Assert.DoesNotContain("geheimer", JsonSerializer.Serialize(s));
    }

    // ---------- Not-Aus ----------

    [Fact]
    public async Task Pause_acts_at_once_cancels_a_running_poll_sends_nothing_more_and_is_audited()
    {
        await using var r = await Rig.CreateAsync(Env());
        var id = await r.FakeRowAsync();
        var started = new TaskCompletionSource();
        var cancelled = new TaskCompletionSource();
        r.Fake.Poll = async (_, ct) =>
        {
            started.SetResult();
            try { await Task.Delay(Timeout.Infinite, ct); } catch (OperationCanceledException) { cancelled.SetResult(); throw; }
            return null!;
        };
        var running = Status(r, id);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var paused = await r.Hub.PauseAsync(id, true, Jul, CancellationToken.None);
        Assert.True(paused.Value!.Paused);
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var ended = await running;
        Assert.Equal(("paused", "off", true), (ended.State, ended.Level, ended.Paused));
        var polls = r.Fake.Polls;
        r.Time.Advance(TimeSpan.FromHours(1));
        var after = await Status(r, id, force: true);
        Assert.Equal(("paused", "off", polls), (after.State, after.Level, r.Fake.Polls));        // auch "jetzt pruefen" fragt nichts
        Assert.Equal("off", (await r.Hub.GetInfoAsync(id, CancellationToken.None)).Value!.EffectiveLevel);
        Assert.Equal("read", (await r.Hub.GetInfoAsync(id, CancellationToken.None)).Value!.Level);   // nichts geloescht

        r.Fake.Poll = null;
        await r.Hub.PauseAsync(id, false, Jul, CancellationToken.None);
        Assert.Equal("up", (await Status(r, id)).State);
        var actions = (await r.Hub.HistoryAsync(id, 10, CancellationToken.None)).Value!.Select(e => e.Action).ToArray();
        Assert.Equal(new[] { "resume", "pause" }, actions);
    }

    [Fact]
    public async Task Three_rejected_logins_in_a_row_pause_the_integration_by_itself()
    {
        await using var r = await Rig.CreateAsync(Env());
        var id = await r.FakeRowAsync();
        r.Fake.Poll = (_, _) => throw new IntegrationException("auth", 401);
        await Status(r, id, true); await Status(r, id, true);
        Assert.False((await r.Hub.GetInfoAsync(id, CancellationToken.None)).Value!.Paused);
        var third = await Status(r, id, true);
        Assert.Equal(("paused", true), (third.State, third.Paused));
        Assert.True((await r.Hub.GetInfoAsync(id, CancellationToken.None)).Value!.Paused);
        var e = (await r.Hub.HistoryAsync(id, 5, CancellationToken.None)).Value![0];
        Assert.Equal(("pause", "auto", "auth"), (e.Action, e.Trigger, e.Outcome));
    }

    // ---------- Zugangsdaten ----------

    [Fact]
    public async Task Secrets_are_encrypted_write_only_and_only_the_read_secret_is_loaded_for_a_read()
    {
        await using var r = await Rig.CreateAsync(Env());
        var id = await r.FakeRowAsync();
        string? seen = null;
        r.Fake.Poll = async (ctx, ct) => { seen = await ctx.SecretAsync("read", ct); return new IntegrationSnapshot("up", "ok", [], [], ctx.Time.GetUtcNow(), 1, []); };

        var saved = await r.Hub.SetConfigAsync(id, Cfg(readSecret: Secret, controlSecret: Secret + "-control"), Jul, CancellationToken.None);
        Assert.True(saved.Value!.HasReadSecret && saved.Value.HasControlSecret);
        Assert.DoesNotContain(Secret, JsonSerializer.Serialize(saved.Value));
        // in der Datenbank steht Chiffre; sie oeffnet sich nur mit dem Schluessel des Servers und der Id der Zeile
        var sealedRead = await r.Db.ScalarAsync<byte[]>("select secret from integration_secrets where purpose = 'read'");
        Assert.DoesNotContain(Secret, System.Text.Encoding.UTF8.GetString(sealedRead));
        Assert.Null(new SecretBox(Convert.ToBase64String(Enumerable.Range(50, 32).Select(i => (byte)i).ToArray())).Decrypt(sealedRead, await r.Db.ScalarAsync<Guid>("select id from integration_secrets where purpose = 'read'")));

        await Status(r, id);
        Assert.Equal(Secret, seen);
        Assert.Equal(new[] { "read" }, r.Secrets.Reads);                              // der Zugang control wurde nicht angefasst

        // und selbst ein Adapter, der ihn haben will, bekommt ihn auf Stufe read nicht
        r.Fake.Poll = async (ctx, ct) => { await ctx.SecretAsync("control", ct); return null!; };
        var s = await Status(r, id, true);
        Assert.Equal("invalid", s.Error);
        Assert.DoesNotContain("control", r.Secrets.Reads.Skip(1));
    }

    [Fact]
    public async Task A_secret_can_be_removed_with_an_empty_string_and_unchanged_with_null()
    {
        await using var r = await Rig.CreateAsync(Env());
        var id = await r.FakeRowAsync();
        await r.Hub.SetConfigAsync(id, Cfg(readSecret: Secret), Jul, CancellationToken.None);
        Assert.True((await r.Hub.SetConfigAsync(id, Cfg(interval: 60), Jul, CancellationToken.None)).Value!.HasReadSecret);
        Assert.False((await r.Hub.SetConfigAsync(id, Cfg(readSecret: ""), Jul, CancellationToken.None)).Value!.HasReadSecret);
        Assert.Equal(0L, await r.Db.ScalarAsync<long>("select count(*) from integration_secrets"));
    }

    [Fact]
    public async Task Changing_the_address_or_the_pin_deletes_the_stored_secrets()
    {
        await using var r = await Rig.CreateAsync(Env());
        var id = await r.FakeRowAsync();
        await r.Hub.SetConfigAsync(id, Cfg(readSecret: Secret), Jul, CancellationToken.None);
        var moved = await r.Hub.SetConfigAsync(id, Cfg(baseUrl: "https://10.0.0.77:8006"), Jul, CancellationToken.None);
        Assert.False(moved.Value!.HasReadSecret);
        await r.Hub.SetConfigAsync(id, Cfg(readSecret: Secret), Jul, CancellationToken.None);
        var pin = new string('a', 64);
        Assert.False((await r.Hub.SetConfigAsync(id, Cfg(pin: pin), Jul, CancellationToken.None)).Value!.HasReadSecret);
        // zusammen mit einem neuen Geheimnis bleibt das neue
        Assert.True((await r.Hub.SetConfigAsync(id, Cfg(baseUrl: "https://10.0.0.78:8006", readSecret: "neu"), Jul, CancellationToken.None)).Value!.HasReadSecret);
        var actions = (await r.Hub.HistoryAsync(id, 30, CancellationToken.None)).Value!;
        Assert.Contains(actions, e => e is { Action: "secret", Outcome: "cleared" });
    }

    [Fact]
    public async Task A_secret_file_is_read_on_every_use_the_first_line_only()
    {
        await using var r = await Rig.CreateAsync(Env());
        var id = await r.FakeRowAsync();
        var path = Path.Combine(Path.GetTempPath(), "julos-test-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(path, "erste-zeile\nzweite\n");
        try
        {
            var seen = new List<string?>();
            r.Fake.Poll = async (ctx, ct) => { seen.Add(await ctx.SecretAsync("read", ct)); return new IntegrationSnapshot("up", "ok", [], [], ctx.Time.GetUtcNow(), 1, []); };
            Assert.Equal(path, (await r.Hub.SetConfigAsync(id, Cfg(file: path), Jul, CancellationToken.None)).Value!.SecretFile);
            await Status(r, id);
            await File.WriteAllTextAsync(path, "geaendert\n");
            await Status(r, id, true);
            Assert.Equal(new[] { "erste-zeile", "geaendert" }, seen);
        }
        finally { File.Delete(path); }
        Assert.Equal(Problem.BadSecretFile, (await r.Hub.SetConfigAsync(id, Cfg(file: "relativ/pfad"), Jul, CancellationToken.None)).Problem);
        Assert.Equal(Problem.BadSecretFile, (await r.Hub.SetConfigAsync(id, Cfg(file: "/etc/../shadow"), Jul, CancellationToken.None)).Problem);
    }

    [Fact]
    public async Task Without_a_server_key_no_secret_can_be_saved()
    {
        await using var r = await Rig.CreateAsync(Env());
        var id = await r.FakeRowAsync();
        var noKey = new IntegrationHub(r.Store, r.Audit, new IntegrationSettings(k => Env().GetValueOrDefault(k)), [r.Fake], [], new IntegrationHttpFactory(new ServiceHosts(null, null)), r.Secrets, new SecretBox(null), r.Time, NullLogger<IntegrationHub>.Instance);
        Assert.Equal(Problem.NoSecretKey, (await noKey.SetConfigAsync(id, Cfg(readSecret: Secret), Jul, CancellationToken.None)).Problem);
    }

    // ---------- Pruefungen ----------

    [Fact]
    public async Task The_address_must_be_root_only_pass_the_allow_list_and_use_https_for_credentials()
    {
        await using var r = await Rig.CreateAsync(Env());
        var id = await r.FakeRowAsync();
        async Task<Problem> Try(string url, bool? plain = null) => (await r.Hub.SetConfigAsync(id, Cfg(baseUrl: url, plain: plain), Jul, CancellationToken.None)).Problem;
        Assert.Equal(Problem.BadAddress, await Try("ftp://10.0.0.1"));
        Assert.Equal(Problem.BadAddress, await Try("https://10.0.0.1/api2/json"));
        Assert.Equal(Problem.BadAddress, await Try("https://user:pass@10.0.0.1"));
        Assert.Equal(Problem.AddressNotAllowed, await Try("https://8.8.8.8:8006"));             // oeffentliche Adresse, keine Liste
        Assert.Equal(Problem.AddressNotAllowed, await Try("https://169.254.169.254"));
        Assert.Equal(Problem.NeedsHttps, await Try("http://10.0.0.10:8123"));                   // Zugangsdaten nie im Klartext ...
        Assert.Equal(Problem.None, await Try("http://10.0.0.10:8123", plain: true));            // ... ausser mit ausdruecklichem Haken im eigenen Netz
        Assert.Equal(Problem.None, await Try("https://pve.lan:8006"));
        Assert.Equal("https://pve.lan:8006", (await r.Hub.GetInfoAsync(id, CancellationToken.None)).Value!.BaseUrl);
    }

    [Fact]
    public async Task With_an_allow_list_only_listed_names_may_be_saved()
    {
        var env = Env(); env["JULOS_INTEGRATIONS_HOSTS"] = "pve.lan";
        await using var r = await Rig.CreateAsync(env);
        var id = await r.FakeRowAsync();
        async Task<Problem> Try(string url) => (await r.Hub.SetConfigAsync(id, Cfg(baseUrl: url), Jul, CancellationToken.None)).Problem;
        Assert.Equal(Problem.None, await Try("https://pve.lan:8006"));
        Assert.Equal(Problem.AddressNotAllowed, await Try("https://anderer.lan:8006"));
        Assert.Equal(Problem.AddressNotAllowed, await Try("https://10.0.0.10:8006"));          // auch eine private Adresse muss dann auf der Liste stehen
    }

    [Fact]
    public async Task Limits_and_names_are_checked()
    {
        await using var r = await Rig.CreateAsync(Env());
        var id = await r.FakeRowAsync();
        async Task<Problem> Try(IntegrationConfigRequest c) => (await r.Hub.SetConfigAsync(id, c, Jul, CancellationToken.None)).Problem;
        Assert.Equal(Problem.BadInterval, await Try(Cfg(interval: 9)));
        Assert.Equal(Problem.BadInterval, await Try(Cfg(interval: 3601)));
        Assert.Equal(Problem.BadTimeout, await Try(Cfg(timeout: 1)));
        Assert.Equal(Problem.BadTimeout, await Try(Cfg(timeout: 31)));
        Assert.Equal(Problem.BadBodyLimit, await Try(Cfg(maxKb: 63)));
        Assert.Equal(Problem.BadBodyLimit, await Try(Cfg(maxKb: 2049)));
        Assert.Equal(Problem.BadName, await Try(Cfg(name: " ")));
        Assert.Equal(Problem.BadName, await Try(Cfg(name: new string('x', 61))));
        Assert.Equal(Problem.BadIcon, await Try(Cfg(icon: "../x")));
        Assert.Equal(Problem.BadPin, await Try(Cfg(pin: "nicht-hex")));
        Assert.Equal(Problem.None, await Try(Cfg(interval: 10, timeout: 30, maxKb: 2048, name: "Neu", icon: "box")));
        var info = (await r.Hub.GetInfoAsync(id, CancellationToken.None)).Value!;
        Assert.Equal(("Neu", 10, 30, 2048), (info.Name, info.IntervalSeconds, info.TimeoutSeconds, info.MaxBodyKb));
    }

    [Fact]
    public async Task The_pin_is_normalised_and_shown_but_can_be_removed()
    {
        await using var r = await Rig.CreateAsync(Env());
        var id = await r.FakeRowAsync();
        var colon = string.Join(':', Enumerable.Range(0, 32).Select(i => "AB"));
        var info = (await r.Hub.SetConfigAsync(id, Cfg(pin: colon), Jul, CancellationToken.None)).Value!;
        Assert.True(info.Pinned);
        Assert.Equal(string.Concat(Enumerable.Repeat("ab", 32)), info.TlsPin);
        Assert.False((await r.Hub.SetConfigAsync(id, Cfg(pin: ""), Jul, CancellationToken.None)).Value!.Pinned);
    }

    [Fact]
    public async Task Kinds_with_an_address_from_the_environment_refuse_an_address_and_credentials_from_the_ui()
    {
        await using var r = await Rig.CreateAsync(Env(fake: "off", docker: "read"));
        var id = (await r.Hub.ListAsync(CancellationToken.None)).Single().Id;
        Assert.Equal(Problem.AddressFromEnv, (await r.Hub.SetConfigAsync(id, Cfg(baseUrl: "http://evil.example:2375"), Jul, CancellationToken.None)).Problem);
        Assert.Equal(Problem.NoCredentials, (await r.Hub.SetConfigAsync(id, Cfg(readSecret: Secret), Jul, CancellationToken.None)).Problem);
        Assert.Equal(Problem.NoCredentials, (await r.Hub.SetConfigAsync(id, Cfg(file: "/run/x"), Jul, CancellationToken.None)).Problem);
        var info = (await r.Hub.GetInfoAsync(id, CancellationToken.None)).Value!;
        Assert.Equal(("env", "http://docker-proxy:2375", false), (info.Source, info.BaseUrl, info.UsesCredentials));
    }

    // ---------- Verlauf ----------

    [Fact]
    public async Task Every_kind_of_change_is_in_the_history_and_no_secret_ever_is()
    {
        await using var r = await Rig.CreateAsync(Env());
        var id = await r.FakeRowAsync("off");
        await r.Hub.SetConfigAsync(id, Cfg(level: "read", interval: 60, readSecret: Secret), Jul, CancellationToken.None);
        await r.Hub.SetConfigAsync(id, Cfg(readSecret: ""), Jul, CancellationToken.None);
        await r.Hub.SetConfigAsync(id, Cfg(pin: new string('c', 64)), Jul, CancellationToken.None);
        await r.Hub.PauseAsync(id, true, Jul, CancellationToken.None);
        await r.Hub.PauseAsync(id, false, Jul, CancellationToken.None);
        await r.Hub.SetConfigAsync(id, Cfg(level: "control"), Jul, CancellationToken.None);          // Obergrenze control: ok
        var rows = (await r.Hub.HistoryAsync(id, 50, CancellationToken.None)).Value!;
        var kinds = rows.Select(e => e.Action + ":" + e.Outcome).ToHashSet();
        foreach (var want in new[] { "level:read", "config:changed", "secret:set", "pin:set", "secret:removed", "pause:off", "resume:on", "level:control" }) Assert.Contains(want, kinds);
        Assert.All(rows, e => { Assert.Equal(Jul.UserId, e.UserId); Assert.Equal("button", e.Trigger); Assert.True(e.Detail.Length <= IntegrationAuditStore.MaxDetail); });
        Assert.DoesNotContain(Secret, JsonSerializer.Serialize(rows));
        Assert.DoesNotContain(Secret, await r.Db.ScalarAsync<string>("select string_agg(action || target || outcome || detail, ' ') from integration_audit"));
    }

    [Fact]
    public async Task The_history_keeps_the_last_thousand_rows_and_clips_long_notes()
    {
        await using var r = await Rig.CreateAsync(Env());
        for (var i = 0; i < 3; i++) await r.Audit.AddAsync(new IntegrationAuditEntry(DateTimeOffset.UtcNow, null, null, null, "fake", "test", "t", "button", true, "ok", new string('x', 500) + "\nZeile 2"), default);
        Assert.Equal(200, (await r.Audit.RecentAsync(null, 5, default))[0].Detail.Length);
        await r.Db.ExecAsync("insert into integration_audit (kind, action, trigger, ok) select 'fake', 'bulk', 'auto', true from generate_series(1, 1100)");
        await r.Audit.AddAsync(new IntegrationAuditEntry(DateTimeOffset.UtcNow, null, null, null, "fake", "last", "", "auto", true, "", ""), default);
        Assert.Equal(1000L, await r.Db.ScalarAsync<long>("select count(*) from integration_audit"));
        Assert.Equal("last", (await r.Audit.RecentAsync(null, 1, default))[0].Action);
    }

    // ---------- Docker: Selbsttest, Eintraege, Kennzahlen, Protokolle ----------

    [Fact]
    public async Task Switching_docker_on_runs_the_self_test_first_and_refuses_a_proxy_that_lets_post_through()
    {
        await using var r = await Rig.CreateAsync(Env(fake: "off", docker: "read"));
        var id = (await r.Hub.ListAsync(CancellationToken.None)).Single().Id;
        Assert.Equal("off", (await r.Hub.GetInfoAsync(id, CancellationToken.None)).Value!.Level);          // beginnt immer aus
        r.Docker.Hardened = false;
        Assert.Equal(Problem.NotHardened, (await r.Hub.SetConfigAsync(id, Cfg(level: "read"), Jul, CancellationToken.None)).Problem);
        Assert.Equal("off", (await r.Hub.GetInfoAsync(id, CancellationToken.None)).Value!.Level);
        var failed = (await r.Hub.HistoryAsync(id, 5, CancellationToken.None)).Value!.Single();
        Assert.Equal(("level", false, "notHardened"), (failed.Action, failed.Ok, failed.Outcome));
        Assert.DoesNotContain(r.Docker.Requests, q => q.Url.StartsWith("/containers/json") && q.Method == "POST");

        r.Docker.Hardened = true;
        Assert.Equal("read", (await r.Hub.SetConfigAsync(id, Cfg(level: "read"), Jul, CancellationToken.None)).Value!.EffectiveLevel);
        var s = await Status(r, id);
        Assert.Equal(("up", "bad", 6), (s.State, s.Light, s.ItemCount));
        // der Selbsttest lief beim Einrichten; die Abfrage danach wiederholt ihn nicht
        Assert.Equal(2, r.Docker.Requests.Count(q => q.Method == "POST"));
    }

    [Fact]
    public async Task A_proxy_that_becomes_unhardened_stops_the_polling_with_a_clear_code_on_check_now()
    {
        await using var r = await Rig.CreateAsync(Env(fake: "off", docker: "read"));
        var id = await r.DockerRowAsync("read");
        Assert.Equal("up", (await Status(r, id)).State);
        r.Docker.Hardened = false;
        var s = await Status(r, id, force: true);
        Assert.Equal(("down", "bad", "notHardened", 0), (s.State, s.Light, s.Error, s.ItemCount));
        Assert.Empty((await r.Hub.ItemsAsync(id, null, CancellationToken.None)).Value!);
    }

    [Fact]
    public async Task Items_are_typed_and_stats_and_logs_only_work_for_ids_of_the_last_snapshot()
    {
        await using var r = await Rig.CreateAsync(Env(fake: "off", docker: "read"));
        var id = await r.DockerRowAsync("read");
        await Status(r, id);
        var items = (await r.Hub.ItemsAsync(id, "container", CancellationToken.None)).Value!;
        Assert.Equal(6, items.Length);
        Assert.Empty((await r.Hub.ItemsAsync(id, "vm", CancellationToken.None)).Value!);

        Assert.Equal(Problem.UnknownItem, (await r.Hub.StatsAsync(id, [FakeDockerProxy.Id('9')], CancellationToken.None)).Problem);
        Assert.Equal(Problem.UnknownItem, (await r.Hub.StatsAsync(id, ["../../etc/passwd"], CancellationToken.None)).Problem);
        Assert.Equal(Problem.TooManyItems, (await r.Hub.StatsAsync(id, [], CancellationToken.None)).Problem);
        Assert.Equal(Problem.TooManyItems, (await r.Hub.StatsAsync(id, Enumerable.Range(0, 13).Select(i => items[0].Id + i).ToArray(), CancellationToken.None)).Problem);
        var before = r.Docker.Requests.Count;
        var ok = await r.Hub.StatsAsync(id, [FakeDockerProxy.Web, FakeDockerProxy.Db], CancellationToken.None);
        Assert.Equal(2, ok.Value!.Length);
        Assert.Equal(before + 2, r.Docker.Requests.Count);
        await r.Hub.StatsAsync(id, [FakeDockerProxy.Web, FakeDockerProxy.Db], CancellationToken.None);       // 15 s Zwischenspeicher
        Assert.Equal(before + 2, r.Docker.Requests.Count);
        r.Time.Advance(TimeSpan.FromSeconds(16));
        await r.Hub.StatsAsync(id, [FakeDockerProxy.Web], CancellationToken.None);
        Assert.Equal(before + 3, r.Docker.Requests.Count);

        Assert.Equal(Problem.UnknownItem, (await r.Hub.LogsAsync(id, "nicht-da", 50, CancellationToken.None)).Problem);
        Assert.Equal(Problem.LogsClosed, (await r.Hub.LogsAsync(id, FakeDockerProxy.Web, 50, CancellationToken.None)).Problem);       // ohne Label julos.logs=true
        var logs = await r.Hub.LogsAsync(id, FakeDockerProxy.Proxy, 9999, CancellationToken.None);
        Assert.Equal(2, logs.Value!.Lines.Length);
        Assert.Contains($"/containers/{FakeDockerProxy.Proxy}/logs?stdout=1&stderr=1&tail=500", r.Docker.Requests[^1].Url);       // Obergrenze 500 Zeilen
    }

    [Fact]
    public async Task Logs_can_be_opened_for_all_containers_only_by_the_operator_setting()
    {
        var env = Env(fake: "off", docker: "read"); env["JULOS_DOCKER_LOGS"] = "all";
        await using var r = await Rig.CreateAsync(env);
        var id = await r.DockerRowAsync("read");
        await Status(r, id);
        Assert.True((await r.Hub.LogsAsync(id, FakeDockerProxy.Web, 20, CancellationToken.None)).Ok);
    }

    [Fact]
    public async Task Stats_and_logs_are_refused_while_the_integration_is_off_or_paused_and_for_kinds_without_them()
    {
        await using var r = await Rig.CreateAsync(Env(docker: "read"));
        var docker = await r.DockerRowAsync("read");
        await Status(r, docker);
        await r.Hub.PauseAsync(docker, true, Jul, CancellationToken.None);
        Assert.Equal(Problem.NotReadable, (await r.Hub.StatsAsync(docker, [FakeDockerProxy.Web], CancellationToken.None)).Problem);
        Assert.Equal(Problem.NotReadable, (await r.Hub.LogsAsync(docker, FakeDockerProxy.Proxy, 5, CancellationToken.None)).Problem);
        var fake = await r.FakeRowAsync();
        Assert.Equal(Problem.NotFound, (await r.Hub.StatsAsync(fake, ["x"], CancellationToken.None)).Problem);
        Assert.Equal(Problem.NotFound, (await r.Hub.LogsAsync(fake, "x", 5, CancellationToken.None)).Problem);
    }

    // ---------- Updates (optionale Faehigkeit) ----------

    [Fact]
    public async Task The_updates_capability_is_optional_read_only_cached_and_summarised()
    {
        await using var r = await Rig.CreateAsync(Env(docker: "read"));
        r.Fake.UpdateList =
        [
            new UpdateInfo("h1", "Rechner Eins", 3, 1, true, r.Time.GetUtcNow(), "apt", [new UpdateItem("openssl", "openssl", "3.0.1", "3.0.2", "security", true, "apt")], false),
            new UpdateInfo("h2", "Rechner Zwei", 0, 0, false, r.Time.GetUtcNow(), "apt", [], false),
        ];
        var fake = await r.FakeRowAsync();
        var docker = await r.DockerRowAsync("read");
        var u = (await r.Hub.UpdatesAsync(fake, false, CancellationToken.None)).Value!;
        Assert.Equal((3, 1, true), (u[0].Count, u[0].SecurityCount, u[0].RestartRequired));
        Assert.Equal("security", u[0].Items[0].Severity);
        Assert.Equal(Problem.NotFound, (await r.Hub.UpdatesAsync(docker, false, CancellationToken.None)).Problem);       // Docker meldet noch keine (siehe docs)
        Assert.Equal(2, (await r.Hub.AllUpdatesAsync(CancellationToken.None)).Length);
        r.Fake.UpdateList = [];
        Assert.Equal(2, (await r.Hub.UpdatesAsync(fake, false, CancellationToken.None)).Value!.Length);                   // Zwischenspeicher
        Assert.Empty((await r.Hub.UpdatesAsync(fake, true, CancellationToken.None)).Value!);
        await r.Hub.PauseAsync(fake, true, Jul, CancellationToken.None);
        Assert.Equal(Problem.NotReadable, (await r.Hub.UpdatesAsync(fake, false, CancellationToken.None)).Problem);
    }

    // ---------- virtuelle Eintraege ----------

    private sealed class StubVirtual(ModuleMode mode) : IVirtualIntegration
    {
        public string Id => "caddy"; public string Kind => "caddy"; public string Name => "Caddy"; public string Icon => "shield"; public ModuleMode Mode => mode;
        public Task<IntegrationSnapshot> PollAsync(TimeProvider time, CancellationToken ct) => Task.FromResult(new IntegrationSnapshot("up", "warn", [new IntegrationMetric("domains", 3, null, "plain")], [], time.GetUtcNow(), 4, []));
    }

    [Fact]
    public async Task Caddy_and_ddns_style_entries_show_the_same_status_read_only_and_cannot_be_changed_here()
    {
        await using var r = await Rig.CreateAsync(Env(fake: "off"), [new StubVirtual(ModuleMode.Read)]);
        var list = await r.Hub.ListAsync(CancellationToken.None);
        var caddy = Assert.Single(list);
        Assert.Equal(("caddy", true, "server", "read"), (caddy.Id, caddy.Virtual, caddy.Source, caddy.EffectiveLevel));
        var s = await Status(r, "caddy");
        Assert.Equal(("up", "warn", false), (s.State, s.Light, s.Paused));
        Assert.Equal(Problem.Virtual, (await r.Hub.PauseAsync("caddy", true, Jul, CancellationToken.None)).Problem);
        Assert.Equal(Problem.Virtual, (await r.Hub.SetConfigAsync("caddy", Cfg(level: "off"), Jul, CancellationToken.None)).Problem);
        await using var off = await Rig.CreateAsync(Env(fake: "off"), [new StubVirtual(ModuleMode.Off)]);
        Assert.Empty(await off.Hub.ListAsync(CancellationToken.None));
        Assert.Equal(Problem.Off, (await off.Hub.StatusAsync("caddy", false, CancellationToken.None)).Problem);
    }

    // ---------- Datenbank und Sicherung ----------

    [Fact]
    public async Task The_backup_dump_contains_the_new_tables_keeps_secrets_encrypted_and_restores_them()
    {
        await using var r = await Rig.CreateAsync(Env());
        var id = await r.FakeRowAsync("off");
        await r.Hub.SetConfigAsync(id, Cfg(readSecret: Secret, level: "read"), Jul, CancellationToken.None);
        var sw = new StringWriter();
        var summary = await DbDump.WriteAsync(r.Db.Data, sw, DateTimeOffset.UtcNow);
        foreach (var table in new[] { "integrations", "integration_secrets", "integration_audit" }) Assert.Contains(table, summary.Rows.Keys);
        Assert.DoesNotContain(Secret, sw.ToString());
        await using var dst = await TestDb.CreateAsync();
        await DbDump.RestoreAsync(dst.Data, new StringReader(sw.ToString()), false);
        Assert.Equal(1L, await dst.ScalarAsync<long>("select count(*) from integration_secrets"));
        var box = new SecretBox(Key);
        var row = await new IntegrationStore(dst.Data).GetSecretAsync(Guid.Parse(id), "read");
        Assert.Equal(Secret, box.Decrypt(row!.Value.Sealed, row.Value.Id));
        Assert.True(await dst.ScalarAsync<long>("select count(*) from integration_audit") >= 2);
    }

    [Fact]
    public async Task Migration_016_is_additive_deleting_an_integration_removes_its_secrets_and_levels_are_checked()
    {
        await using var r = await Rig.CreateAsync(Env());
        var id = await r.FakeRowAsync();
        await r.Hub.SetConfigAsync(id, Cfg(readSecret: Secret), Jul, CancellationToken.None);
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => r.Db.ExecAsync("update integrations set level = 'root'"));
        await r.Db.ExecAsync("delete from integrations");
        Assert.Equal(0L, await r.Db.ScalarAsync<long>("select count(*) from integration_secrets"));
    }
}

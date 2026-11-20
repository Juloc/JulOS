using System.Text;
using System.Text.RegularExpressions;
using JulOS.Backend.Integrations;
using JulOS.Backend.Logic;
using JulOS.Backend.Modules;
using static JulOS.Backend.Tests.FakeDockerProxy;

namespace JulOS.Backend.Tests;

/// <summary>Docker lesen: reine Regeln (Felder, Zustaende, Formeln, Protokollrahmen) und der Adapter gegen den Fake-Socket-Proxy, samt Aufzeichnung jeder gesendeten Anfrage.</summary>
public sealed class DockerTests
{
    private static IntegrationRecord Row(int bodyKb = 1024) => new(Guid.NewGuid(), "docker", "Docker", "box", 0, "", ModuleMode.Read, false, "", "", "{}", 15, 5, bodyKb, false, false);

    private sealed class Rig(FakeDockerProxy fake)
    {
        public ManualTime Time { get; } = new(new DateTimeOffset(2026, 11, 19, 12, 0, 0, TimeSpan.Zero));
        public DockerIntegration Docker { get; } = new();
        private readonly IntegrationRecord _row = Row();
        public IntegrationContext Ctx() => new(_row, new Uri("http://docker-proxy:2375"), ModuleMode.Read, new HttpClient(fake), new ServiceHosts(null, null), Time, new CountingSecrets(null!), new SemaphoreSlim(4));
    }

    // ---------- reine Regeln ----------

    [Theory]
    [InlineData("Up 3 hours (healthy)", "healthy")]
    [InlineData("Up 3 hours (unhealthy)", "unhealthy")]
    [InlineData("Up 5 seconds (health: starting)", "starting")]
    [InlineData("Up 2 days", "none")]
    [InlineData("Exited (1) 2 minutes ago", "none")]
    public void Health_comes_from_the_status_text(string status, string health) => Assert.Equal(health, DockerRules.Health(status));

    [Theory]
    [InlineData("Up Less than a second", 0L)]
    [InlineData("Up 5 seconds", 5L)]
    [InlineData("Up About a minute", 60L)]
    [InlineData("Up 3 minutes (healthy)", 180L)]
    [InlineData("Up About an hour", 3600L)]
    [InlineData("Up 2 days", 172800L)]
    [InlineData("Up 3 weeks", 1814400L)]
    public void Uptime_is_read_from_the_status_text(string status, long seconds) => Assert.Equal(seconds, DockerRules.UptimeSeconds(status));

    [Fact]
    public void Exit_codes_and_uptime_only_where_they_exist()
    {
        Assert.Equal(137, DockerRules.ExitCode("Exited (137) 2 days ago"));
        Assert.Null(DockerRules.ExitCode("Up 3 hours"));
        Assert.Null(DockerRules.UptimeSeconds("Exited (0) 1 hour ago"));
        Assert.Null(DockerRules.UptimeSeconds("Restarting (1) 4 seconds ago"));
    }

    [Fact]
    public void The_list_gives_named_fields_stack_health_ports_and_labels()
    {
        var (list, truncated) = DockerRules.ParseList(Encoding.UTF8.GetBytes(ListJson()));
        Assert.False(truncated);
        Assert.Equal(6, list.Length);
        var web = list.Single(c => c.Name == "shop-web-1");
        Assert.Equal(("shop", "web", "running", "healthy", "nginx:1.27"), (web.Stack, web.Service, web.State, web.Health, web.Image));
        Assert.Equal("8080→80/tcp", web.Ports);                 // IPv4 und IPv6 doppelt, der nur exponierte Port 443 fehlt
        Assert.Equal("127.0.0.1:2019→2019/tcp", list.Single(c => c.Name == "edge").Ports);
        Assert.True(list.Single(c => c.Name == "edge").LogsLabel);
        Assert.False(web.LogsLabel);
        Assert.Equal(137, list.Single(c => c.Name == "nightly-job").ExitCode);
        Assert.Equal(new[] { "ok", "bad", "bad", "warn", "idle", "ok" }, list.Select(DockerRules.Light));
    }

    [Fact]
    public void Garbage_is_invalid_and_an_entry_without_a_valid_id_is_skipped()
    {
        Assert.Equal("invalid", Assert.Throws<IntegrationException>(() => DockerRules.ParseList(Encoding.UTF8.GetBytes("""{"a":1}"""))).Code);
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => DockerRules.ParseList(Encoding.UTF8.GetBytes("<html>")));
        var (list, _) = DockerRules.ParseList(Encoding.UTF8.GetBytes("""[{"Id":"../../etc","Names":["/x"]},{"Id":"%s"},5]""".Replace("%s", Id('1'))));
        Assert.Single(list);
    }

    [Fact]
    public void Cpu_percent_follows_the_documented_formula_by_hand()
    {
        // (200M - 100M) / (2000M - 1000M) x 4 Kerne x 100 = 40
        Assert.Equal(40.0, DockerRules.CpuPercent(200_000_000, 2_000_000_000, 100_000_000, 1_000_000_000, 4));
        Assert.Null(DockerRules.CpuPercent(5, 100, 5, 100, 4));       // keine Systemzeit vergangen
        Assert.Null(DockerRules.CpuPercent(1, 100, 9, 50, 4));        // Zaehler zurueckgesetzt (Neustart)
    }

    [Fact]
    public void Memory_subtracts_the_file_cache_for_cgroup_v2_and_v1()
    {
        var v2 = DockerRules.ParseStats(Encoding.UTF8.GetBytes(StatsV2(200_000_000, 2_000_000_000, 100_000_000, 1_000_000_000)));
        Assert.Equal((104857600L, 20971520L, 1073741824L, 4), (v2.MemUsage!.Value, v2.MemInactive!.Value, v2.MemLimit!.Value, v2.Cpus));
        var v1 = DockerRules.ParseStats(Encoding.UTF8.GetBytes(StatsV1(7, 9)));
        Assert.Equal((31457280L, 4), (v1.MemInactive!.Value, v1.Cpus));       // total_inactive_file vor cache; Kerne aus percpu_usage
    }

    [Fact]
    public void Logs_are_demultiplexed_or_read_as_raw_text_and_cleaned()
    {
        var mux = Mux((1, "eins\nzwei\n"), (2, "\u001b[31mrot\u001b[0m\r\n"));
        Assert.Equal("eins\nzwei\n\u001b[31mrot\u001b[0m\r\n", DockerRules.Demux(mux, "application/vnd.docker.multiplexed-stream"));
        Assert.Equal("eins\nzwei\n\u001b[31mrot\u001b[0m\r\n", DockerRules.Demux(mux, null));                  // ohne Typ: am Kopf erkannt
        var tty = Encoding.UTF8.GetBytes("2024 hallo\r\nzweite\n");
        Assert.Equal("2024 hallo\r\nzweite\n", DockerRules.Demux(tty, "application/vnd.docker.raw-stream"));
        Assert.Equal("2024 hallo\r\nzweite\n", DockerRules.Demux(tty, null));                                    // TTY: kein Rahmenkopf
        var lines = DockerRules.Lines("eins\r\n\u001b[31mrot\u001b[0m\u0007\n", 10, 1000);
        Assert.Equal(new[] { "eins", "rot" }, lines.Lines);
        Assert.False(lines.Truncated);
    }

    [Fact]
    public void Log_lines_are_capped_by_count_and_by_size_keeping_the_newest()
    {
        var text = string.Join('\n', Enumerable.Range(1, 100).Select(i => "zeile " + i)) + "\n";
        var byCount = DockerRules.Lines(text, 5, 100_000);
        Assert.Equal(new[] { "zeile 96", "zeile 97", "zeile 98", "zeile 99", "zeile 100" }, byCount.Lines);
        Assert.True(byCount.Truncated);
        var bySize = DockerRules.Lines(text, 500, 40);
        Assert.True(bySize.Lines.Length is > 0 and < 10);
        Assert.Equal("zeile 100", bySize.Lines[^1]);
        Assert.True(bySize.Truncated);
        Assert.Equal(2000, DockerRules.Lines(new string('x', 5000), 5, 100_000).Lines[0].Length);
    }

    // ---------- der Adapter ----------

    [Fact]
    public async Task A_poll_gives_counts_states_stacks_and_the_light_without_inspect()
    {
        var fake = new FakeDockerProxy();
        var rig = new Rig(fake);
        var snap = await rig.Docker.PollAsync(rig.Ctx(), CancellationToken.None);
        Assert.Equal(("up", "bad"), (snap.State, snap.Level));
        double M(string key) => snap.Metrics.Single(m => m.Key == key).Number!.Value;
        Assert.Equal((3, 6, 1, 1, 1), ((int)M("running"), (int)M("total"), (int)M("unhealthy"), (int)M("restarting"), (int)M("crashed")));
        Assert.Equal(8349999104, M("memTotal"));
        Assert.Equal("27.3.1", snap.Info["version"]);
        Assert.DoesNotContain("private-host-name", string.Join(' ', snap.Info.Values));             // der Rechnername aus /info gehoert nicht in die Antwort
        // nach Stack sortiert (zuerst benannte Stacks, dann ohne), die Felder sind kurz und benannt
        Assert.Equal(new[] { "ops", "ops", "shop", "shop", null, null }, snap.Items.Select(i => i.Group));
        var web = snap.Items.Single(i => i.Name == "shop-web-1");
        Assert.Equal(("container", "running", "ok", "healthy", "8080→80/tcp"), (web.Type, web.State, web.Level, web.Fields["health"], web.Fields["ports"]));
        Assert.DoesNotContain("/srv/private/path", System.Text.Json.JsonSerializer.Serialize(snap));   // Mounts und Netze der Liste werden nie weitergegeben
        Assert.Equal("1", snap.Items.Single(i => i.Name == "edge").Fields["logs"]);
        Assert.DoesNotContain("logs", web.Fields.Keys);
    }

    [Fact]
    public async Task Only_the_documented_request_shapes_are_ever_sent()
    {
        var fake = new FakeDockerProxy();
        var rig = new Rig(fake);
        var ctx = rig.Ctx();
        var snap = await rig.Docker.PollAsync(ctx, CancellationToken.None);
        await rig.Docker.StatsAsync(ctx, [snap.Items[0], snap.Items[1]], CancellationToken.None);
        await rig.Docker.StatsAsync(ctx, [snap.Items[0]], CancellationToken.None);
        await rig.Docker.LogsAsync(ctx, snap.Items.Single(i => i.Name == "edge"), 50, CancellationToken.None);
        await rig.Docker.TestAsync(ctx, CancellationToken.None);
        var allowed = new[]
        {
            @"^GET /containers/json\?all=true$", @"^GET /info$", @"^GET /version$",
            @"^GET /containers/[0-9a-f]{64}/stats\?stream=false(&one-shot=true)?$",
            @"^GET /containers/[0-9a-f]{64}/logs\?stdout=1&stderr=1&tail=\d{1,3}&timestamps=1$",
            @"^POST /containers/julos-selftest-none/exec$",
        };
        Assert.NotEmpty(fake.Requests);
        foreach (var (method, url) in fake.Requests) Assert.Contains(allowed, re => Regex.IsMatch($"{method} {url}", re));
        // das einzige nicht lesende Anfrage: die Pruefanfrage, genau einmal (nur durch TestAsync)
        Assert.Single(fake.Requests, r => r.Method != "GET");
        Assert.DoesNotContain(fake.Requests, r => r.Url.Contains("/json") && r.Url.StartsWith("/containers/") && r.Url != "/containers/json?all=true");   // kein Inspect
        Assert.DoesNotContain(fake.Requests, r => r.Url.Contains("/archive") || r.Url.Contains("/attach") || r.Url.Contains("/exec") && r.Method == "GET");
    }

    [Fact]
    public async Task Stats_use_the_daemons_own_sample_first_then_our_previous_one()
    {
        var fake = new FakeDockerProxy();
        var rig = new Rig(fake);
        var ctx = rig.Ctx();
        var web = (await rig.Docker.PollAsync(ctx, CancellationToken.None)).Items.Single(i => i.Name == "shop-web-1");

        var first = (await rig.Docker.StatsAsync(ctx, [web], CancellationToken.None)).Single();
        Assert.EndsWith("stats?stream=false", fake.Requests[^1].Url);
        Assert.Equal(40.0, first.CpuPercent);                                   // gegen precpu_stats des Daemons
        Assert.Equal(104857600L - 20971520L, first.MemoryBytes);                // Speicher ohne Datei-Cache (cgroup v2)
        Assert.Equal(7.8, first.MemoryPercent);                                 // 83886080 / 1 GiB

        rig.Time.Advance(TimeSpan.FromSeconds(15));
        fake.StatsFor = _ => StatsV2(300_000_000, 3_000_000_000, 0, 0);          // one-shot: precpu leer, Delta gegen unsere Probe (200M, 2000M)
        var second = (await rig.Docker.StatsAsync(ctx, [web], CancellationToken.None)).Single();
        Assert.EndsWith("stats?stream=false&one-shot=true", fake.Requests[^1].Url);
        Assert.Equal(40.0, second.CpuPercent);
    }

    [Fact]
    public async Task Cgroup_v1_stats_work_too_and_a_failing_container_gives_empty_figures()
    {
        var fake = new FakeDockerProxy { StatsFor = _ => StatsV1(50_000_000, 1_000_000_000) };
        var rig = new Rig(fake);
        var ctx = rig.Ctx();
        var web = (await rig.Docker.PollAsync(ctx, CancellationToken.None)).Items.Single(i => i.Name == "shop-web-1");
        var s = (await rig.Docker.StatsAsync(ctx, [web], CancellationToken.None)).Single();
        Assert.Null(s.CpuPercent);                                              // precpu ist 0: ohne Probe kein Wert, kein Raten
        Assert.Equal(104857600L - 31457280L, s.MemoryBytes);
        fake.StatsFor = _ => "{ kaputt";
        var broken = (await rig.Docker.StatsAsync(ctx, [web], CancellationToken.None)).Single();
        Assert.Equal((null, null), (broken.CpuPercent, broken.MemoryBytes));
    }

    [Fact]
    public async Task Observed_restarts_are_counted_from_state_changes_and_shorter_uptime()
    {
        var fake = new FakeDockerProxy();
        var rig = new Rig(fake);
        var ctx = rig.Ctx();
        // erster Blick: nichts ist "neu"; web laeuft 3 Stunden, worker steht
        fake.ListBody = ListJson().Replace("Restarting (1) 4 seconds ago", "Up 2 hours").Replace("\"State\":\"restarting\"", "\"State\":\"running\"");
        var first = await rig.Docker.PollAsync(ctx, CancellationToken.None);
        Assert.DoesNotContain(first.Items, i => i.Fields.ContainsKey("restarts"));
        // zweiter Blick: web hat nur noch 5 Sekunden Laufzeit (neu gestartet), worker startet dauernd neu
        fake.ListBody = ListJson().Replace("Up 3 hours (healthy)", "Up 5 seconds (healthy)");
        var second = await rig.Docker.PollAsync(ctx, CancellationToken.None);
        Assert.Equal("1", second.Items.Single(i => i.Name == "shop-web-1").Fields["restarts"]);
        Assert.Equal("1", second.Items.Single(i => i.Name == "lonely-worker").Fields["restarts"]);
        Assert.DoesNotContain("restarts", second.Items.Single(i => i.Name == "edge").Fields.Keys);
        // dritter Blick, nichts Neues: der Zaehler bleibt
        var third = await rig.Docker.PollAsync(ctx, CancellationToken.None);
        Assert.Equal("1", third.Items.Single(i => i.Name == "shop-web-1").Fields["restarts"]);
    }

    [Fact]
    public async Task Logs_are_demultiplexed_cleaned_and_a_tty_container_reads_as_plain_text()
    {
        var fake = new FakeDockerProxy();
        var rig = new Rig(fake);
        var ctx = rig.Ctx();
        var edge = (await rig.Docker.PollAsync(ctx, CancellationToken.None)).Items.Single(i => i.Name == "edge");
        var tail = await rig.Docker.LogsAsync(ctx, edge, 50, CancellationToken.None);
        Assert.Equal(new[] { "2024-05-01T10:00:00Z hello", "2024-05-01T10:00:01Z warn" }, tail.Lines);
        Assert.Contains("tail=50", fake.Requests[^1].Url);
        fake.LogBody = Encoding.UTF8.GetBytes("tty-zeile 1\r\ntty-zeile 2\r\n"); fake.LogType = "application/vnd.docker.raw-stream";
        Assert.Equal(new[] { "tty-zeile 1", "tty-zeile 2" }, (await rig.Docker.LogsAsync(ctx, edge, 50, CancellationToken.None)).Lines);
    }

    [Fact]
    public async Task A_log_body_over_the_read_cap_is_refused_not_stored_or_cut_mid_frame()
    {
        var fake = new FakeDockerProxy { LogBody = new byte[1024 * 1024 + 10] };
        var rig = new Rig(fake);
        var edge = (await rig.Docker.PollAsync(rig.Ctx(), CancellationToken.None)).Items.Single(i => i.Name == "edge");
        Assert.Equal("tooLarge", (await Assert.ThrowsAsync<IntegrationException>(() => rig.Docker.LogsAsync(rig.Ctx(), edge, 50, CancellationToken.None))).Code);
    }

    [Fact]
    public async Task A_missing_info_gives_a_degraded_state_but_keeps_the_list()
    {
        var fake = new FakeDockerProxy { InfoDenied = true };
        var rig = new Rig(fake);
        var snap = await rig.Docker.PollAsync(rig.Ctx(), CancellationToken.None);
        Assert.Equal("degraded", snap.State);
        Assert.Equal("info", snap.Info["partial"]);
        Assert.Equal(6, snap.Items.Length);
    }

    [Fact]
    public async Task A_proxy_that_denies_the_container_section_is_a_status_error_with_the_code_not_an_auth_error()
    {
        var rig = new Rig(new FakeDockerProxy());
        var denied = new FakeServiceWeb(new() { ["http://docker-proxy:2375/containers/json?all=true"] = (System.Net.HttpStatusCode.Forbidden, "Forbidden") });
        var ctx = new IntegrationContext(Row(), new Uri("http://docker-proxy:2375"), ModuleMode.Read, new HttpClient(denied), new ServiceHosts(null, null), rig.Time, new CountingSecrets(null!), new SemaphoreSlim(4));
        var e = await Assert.ThrowsAsync<IntegrationException>(() => rig.Docker.PollAsync(ctx, CancellationToken.None));
        Assert.Equal(("status", 403), (e.Code, e.HttpStatus));
    }

    // ---------- Haertungs-Selbsttest ----------

    [Fact]
    public async Task The_self_test_passes_when_the_proxy_refuses_post_and_reports_every_step()
    {
        var fake = new FakeDockerProxy();
        var rig = new Rig(fake);
        var t = await rig.Docker.TestAsync(rig.Ctx(), CancellationToken.None);
        Assert.True(t.Ok);
        Assert.Equal(new[] { "version", "containers", "info", "hardened" }, t.Checks.Select(c => c.Name));
        Assert.All(t.Checks, c => Assert.True(c.Ok));
        Assert.Equal(("27.3.1", "1.47", "6"), (t.Info["version"], t.Info["apiVersion"], t.Info["containers"]));
        var post = Assert.Single(fake.Requests, r => r.Method == "POST");
        Assert.Equal(DockerIntegration.SelfTestPath, post.Url);
    }

    [Fact]
    public async Task The_self_test_fails_when_the_proxy_lets_post_through()
    {
        var fake = new FakeDockerProxy { Hardened = false };
        var rig = new Rig(fake);
        var t = await rig.Docker.TestAsync(rig.Ctx(), CancellationToken.None);
        Assert.False(t.Ok);
        Assert.Equal("notHardened", t.Error);
        Assert.Equal("notHardened", t.Checks.Single(c => c.Name == "hardened").Error);
    }

    [Fact]
    public async Task The_self_test_sends_no_post_when_the_target_is_unreachable_and_names_the_reason()
    {
        var fake = new FakeDockerProxy { Down = true };
        var rig = new Rig(fake);
        var t = await rig.Docker.TestAsync(rig.Ctx(), CancellationToken.None);
        Assert.False(t.Ok);
        Assert.Equal("refused", t.Error);
        Assert.DoesNotContain(fake.Requests, r => r.Method == "POST");
    }

    [Fact]
    public void Docker_cannot_control_yet_and_needs_no_credentials()
    {
        var d = new DockerIntegration();
        Assert.Equal((ModuleMode.Read, false, AddressSource.Env, true), (d.MaxLevel, d.UsesCredentials, d.Address, d.SelfTest));
        Assert.Empty(d.Actions);
    }
}

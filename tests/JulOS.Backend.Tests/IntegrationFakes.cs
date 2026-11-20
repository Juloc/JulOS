using System.Net;
using System.Text;
using JulOS.Backend.Integrations;
using JulOS.Backend.Logic;
using JulOS.Backend.Modules;

namespace JulOS.Backend.Tests;

/// <summary>
/// Ein Fake-Socket-Proxy fuer Docker. Die Antworten sind nach den Beispielen der Docker Engine API geschrieben (Liste, info, version, stats mit cgroup v1 und v2, Protokoll mit und ohne TTY),
/// NICHT von einem echten Daemon kopiert: Feldnamen und Form stammen aus der API-Beschreibung, die Werte sind erfunden. Jede Anfrage wird mit Methode und Pfad aufgezeichnet.
/// Hardened = der Proxy lehnt jedes POST mit 403 ab (wie CONTAINERS=1, POST=0); sonst antwortet "Docker" selbst (404 fuer den unbekannten Container).
/// </summary>
internal sealed class FakeDockerProxy : HttpMessageHandler
{
    public static string Id(char c) => new(c, 64);
    public static readonly string Web = Id('a'), Db = Id('b'), Worker = Id('c'), Job = Id('d'), Old = Id('e'), Proxy = Id('f');

    public List<(string Method, string Url)> Requests { get; } = [];
    public bool Hardened { get; set; } = true;
    public bool InfoDenied { get; set; }
    public bool Down { get; set; }
    public string? ListBody { get; set; }
    public byte[]? LogBody { get; set; }
    public string LogType { get; set; } = "application/vnd.docker.multiplexed-stream";
    public TaskCompletionSource? Gate { get; set; }
    public Func<string, string>? StatsFor { get; set; }

    public static string ListJson() => $$$$"""
    [
     {"Id":"{{{{Web}}}}","Names":["/shop-web-1"],"Image":"nginx:1.27","ImageID":"sha256:0a1b","Command":"nginx -g 'daemon off;'","Created":1700000000,
      "Ports":[{"IP":"0.0.0.0","PrivatePort":80,"PublicPort":8080,"Type":"tcp"},{"IP":"::","PrivatePort":80,"PublicPort":8080,"Type":"tcp"},{"PrivatePort":443,"Type":"tcp"}],
      "Labels":{"com.docker.compose.project":"shop","com.docker.compose.service":"web"},"State":"running","Status":"Up 3 hours (healthy)",
      "HostConfig":{"NetworkMode":"shop_default"},"NetworkSettings":{"Networks":{"shop_default":{"IPAMConfig":null,"NetworkID":"x","IPAddress":"172.20.0.2"}}},"Mounts":[{"Type":"bind","Source":"/srv/private/path","Destination":"/data"}]},
     {"Id":"{{{{Db}}}}","Names":["/shop-db-1"],"Image":"postgres:16","Ports":[],"Labels":{"com.docker.compose.project":"shop","com.docker.compose.service":"db"},"State":"running","Status":"Up 3 hours (unhealthy)"},
     {"Id":"{{{{Worker}}}}","Names":["/lonely-worker"],"Image":"busybox","Ports":[],"Labels":{},"State":"restarting","Status":"Restarting (1) 4 seconds ago"},
     {"Id":"{{{{Job}}}}","Names":["/nightly-job"],"Image":"alpine:3","Ports":[],"Labels":{"com.docker.compose.project":"ops"},"State":"exited","Status":"Exited (137) 2 days ago"},
     {"Id":"{{{{Old}}}}","Names":["/finished"],"Image":"alpine:3","Ports":[],"Labels":{"com.docker.compose.project":"ops"},"State":"exited","Status":"Exited (0) 5 days ago"},
     {"Id":"{{{{Proxy}}}}","Names":["/edge"],"Image":"caddy:2","Ports":[{"IP":"127.0.0.1","PrivatePort":2019,"PublicPort":2019,"Type":"tcp"}],"Labels":{"julos.logs":"true"},"State":"running","Status":"Up 2 days"}
    ]
    """;

    public const string InfoJson = """{"ID":"X","Containers":6,"ContainersRunning":3,"ContainersPaused":0,"ContainersStopped":3,"Images":9,"Name":"private-host-name","MemTotal":8349999104,"NCPU":4,"ServerVersion":"27.3.1","OperatingSystem":"Debian"}""";
    public const string VersionJson = """{"Platform":{"Name":"Docker Engine - Community"},"Version":"27.3.1","ApiVersion":"1.47","MinAPIVersion":"1.24","Os":"linux","Arch":"amd64","KernelVersion":"6.1.0"}""";

    /// <summary>cgroup v2: inactive_file im Speicher; Delta gegen precpu_stats (ein Aufruf ohne one-shot).</summary>
    public static string StatsV2(long total, long system, long preTotal, long preSystem, long usage = 104857600, long inactive = 20971520, long limit = 1073741824) => $$$$"""
    {"read":"2024-05-01T10:00:00Z","preread":"2024-05-01T09:59:59Z","pids_stats":{"current":3},
     "cpu_stats":{"cpu_usage":{"total_usage":{{{{total}}}},"usage_in_usermode":50000000,"usage_in_kernelmode":30000000},"system_cpu_usage":{{{{system}}}},"online_cpus":4},
     "precpu_stats":{"cpu_usage":{"total_usage":{{{{preTotal}}}}},"system_cpu_usage":{{{{preSystem}}}},"online_cpus":4},
     "memory_stats":{"usage":{{{{usage}}}},"stats":{"anon":1,"file":2,"inactive_file":{{{{inactive}}}}},"limit":{{{{limit}}}}}}
    """;

    /// <summary>cgroup v1: total_inactive_file und cache.</summary>
    public static string StatsV1(long total, long system, long usage = 104857600, long inactive = 31457280, long limit = 536870912) => $$$$"""
    {"cpu_stats":{"cpu_usage":{"total_usage":{{{{total}}}},"percpu_usage":[1,2,3,4]},"system_cpu_usage":{{{{system}}}}},
     "precpu_stats":{"cpu_usage":{"total_usage":0},"system_cpu_usage":0},
     "memory_stats":{"usage":{{{{usage}}}},"stats":{"cache":41943040,"total_inactive_file":{{{{inactive}}}}},"limit":{{{{limit}}}}}}
    """;

    public static byte[] Mux(params (int Stream, string Text)[] frames)
    {
        using var ms = new MemoryStream();
        foreach (var (stream, text) in frames)
        {
            var data = Encoding.UTF8.GetBytes(text);
            ms.Write([(byte)stream, 0, 0, 0, (byte)(data.Length >> 24), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length]);
            ms.Write(data);
        }
        return ms.ToArray();
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        lock (Requests) Requests.Add((request.Method.Method, request.RequestUri!.PathAndQuery));
        if (Gate is not null) await Gate.Task.WaitAsync(ct);
        if (Down) throw new HttpRequestException("refused");
        var path = request.RequestUri!.AbsolutePath;
        if (request.Method != HttpMethod.Get)
            return Hardened ? Json(HttpStatusCode.Forbidden, "Forbidden") : Json(HttpStatusCode.NotFound, """{"message":"No such container: julos-selftest-none"}""");
        if (path == "/containers/json") return Json(HttpStatusCode.OK, ListBody ?? ListJson());
        if (path == "/info") return InfoDenied ? Json(HttpStatusCode.Forbidden, "Forbidden") : Json(HttpStatusCode.OK, InfoJson);
        if (path == "/version") return Json(HttpStatusCode.OK, VersionJson);
        if (path.EndsWith("/stats")) return Json(HttpStatusCode.OK, StatsFor?.Invoke(request.RequestUri.PathAndQuery) ?? StatsV2(200_000_000, 2_000_000_000, 100_000_000, 1_000_000_000));
        if (path.EndsWith("/logs"))
        {
            var content = new ByteArrayContent(LogBody ?? Mux((1, "2024-05-01T10:00:00Z hello\n"), (2, "2024-05-01T10:00:01Z \u001b[31mwarn\u001b[0m\n")));
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(LogType);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }
        return Json(HttpStatusCode.NotFound, """{"message":"page not found"}""");
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}

/// <summary>Eine frei steuerbare Art mit Zugangsdaten und Adresse aus der Oberflaeche: damit pruefen die Tests die Regeln der Schicht (Geheimnisse, Adresse, Pin, Stufen), die Docker allein nicht beruehrt.</summary>
internal class FakeIntegration : IIntegration, IUpdateSource
{
    public string Kind => "fake";
    public string Name => "Fake";
    public string Icon => "server";
    public AddressSource Address => AddressSource.Ui;
    public bool UsesCredentials => true;
    public ModuleMode MaxLevel => ModuleMode.Control;
    public int DefaultIntervalSeconds => 30;
    public int DefaultMaxBodyKb => 256;
    public bool SelfTest => false;
    public IReadOnlyList<ActionDef> Actions => [];
    public int Polls;
    public Func<IntegrationContext, CancellationToken, Task<IntegrationSnapshot>>? Poll { get; set; }
    public UpdateInfo[] UpdateList { get; set; } = [];

    public virtual async Task<IntegrationSnapshot> PollAsync(IntegrationContext ctx, CancellationToken ct)
    {
        Interlocked.Increment(ref Polls);
        if (Poll is not null) return await Poll(ctx, ct);
        return new IntegrationSnapshot("up", "ok", [new IntegrationMetric("things", 2, null, "plain")], [new IntegrationItem("i1", "thing", "Eins", "running", "ok", null, [])], ctx.Time.GetUtcNow(), 3, []);
    }

    public Task<IntegrationTest> TestAsync(IntegrationContext ctx, CancellationToken ct) => Task.FromResult(new IntegrationTest(true, null, [new IntegrationCheck("connect", true, null)], []));
    public Task<UpdateInfo[]> UpdatesAsync(IntegrationContext ctx, CancellationToken ct) => Task.FromResult(UpdateList);
}

/// <summary>Zaehlt, wer welchen Zugang liest (damit ein Test zeigen kann, dass der Zugang control beim Lesen nie angefasst wird).</summary>
internal sealed class CountingSecrets(ISecretReader inner) : ISecretReader
{
    public List<string> Reads { get; } = [];

    public Task<string?> ReadAsync(IntegrationRecord row, string purpose, CancellationToken ct)
    {
        lock (Reads) Reads.Add(purpose);
        return inner.ReadAsync(row, purpose, ct);
    }
}

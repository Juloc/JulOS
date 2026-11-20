using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Text;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using JulOS.Backend.Modules;

namespace JulOS.Backend.Integrations;

/// <summary>Holt die Zugangsdaten einer Integration (entschluesselt, nur fuer einen Aufruf). Eine Schnittstelle, damit Tests mitzaehlen koennen, wer wann etwas liest.</summary>
public interface ISecretReader
{
    /// <param name="purpose">read oder control</param>
    Task<string?> ReadAsync(IntegrationRecord row, string purpose, CancellationToken ct);
}

/// <summary>
/// Liest einen Zugang aus der Datenbank (AES-GCM mit dem Schluessel des Servers, die Id der Geheimnis-Zeile als zugehoerige Daten) oder, fuer "read", aus der Datei secret_file
/// (bei jedem Gebrauch neu gelesen, nur die erste Zeile, hoechstens 4 KB). Ein Zugang, der sich nicht lesen laesst (anderer Schluessel), ergibt null.
/// </summary>
public sealed class IntegrationSecrets(IntegrationStore store, SecretBox box) : ISecretReader
{
    public async Task<string?> ReadAsync(IntegrationRecord row, string purpose, CancellationToken ct)
    {
        if (purpose == "read" && row.SecretFile.Length > 0)
        {
            try
            {
                await using var fs = new FileStream(row.SecretFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var buf = new byte[4096];
                var n = await fs.ReadAsync(buf, ct);
                var line = Encoding.UTF8.GetString(buf, 0, n).Split('\n')[0].Trim();
                return line.Length == 0 ? null : line;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }
        if (await store.GetSecretAsync(row.Id, purpose, ct) is not { } s) return null;
        return box.Decrypt(s.Sealed, s.Id);
    }
}

/// <summary>Baut den HTTP-Client einer Integration: abgesichert (<see cref="GuardedHttp"/>), mit dem Pin der Integration. Tests setzen <paramref name="testHandler"/>, um ein Fake einzuhaengen.</summary>
public sealed class IntegrationHttpFactory(ServiceHosts hosts, Func<IntegrationRecord, HttpMessageHandler>? testHandler = null)
{
    public ServiceHosts Hosts => hosts;

    public HttpClient Create(IntegrationRecord row) =>
        new(testHandler?.Invoke(row) ?? GuardedHttp.Handler(hosts, row.TlsPin), disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan,     // die Frist je Abruf setzt der Kontext
            DefaultRequestHeaders = { UserAgent = { new ProductInfoHeaderValue("JulOS", null) } },
        };
}

/// <summary>Die Antwort eines Abrufs. Truncated: der Koerper war laenger als die Grenze und wurde abgeschnitten (nur wo der Aufrufer es erlaubt hat).</summary>
public sealed record IntegrationResponse(int Status, byte[] Body, string? ContentType, bool Truncated, int Ms);

/// <summary>
/// Alles, was ein Adapter fuer einen Abruf braucht: die Adresse, die Stufe, die Uhr und den abgesicherten HTTP-Weg. Fristen, Groessengrenze, hoechstens 4 Abrufe gleichzeitig und die Fehlercodes
/// regelt der Kontext einheitlich fuer alle Arten. Der Zugang steht nur im Aufruf von <see cref="SecretAsync"/> und wird nie gespeichert. Der Zugang "control" ist hier gesperrt, solange die Stufe nicht control
/// ist und kein Aufrufer ausdruecklich <c>allowControl</c> gesetzt hat (also bei jedem Lesen).
/// </summary>
public sealed class IntegrationContext(IntegrationRecord row, Uri baseUri, ModuleMode level, HttpClient http, ServiceHosts hosts, TimeProvider time, ISecretReader secrets, SemaphoreSlim gate, bool allowControl = false)
{
    public IntegrationRecord Row => row;
    public Guid Id => row.Id;
    public Uri BaseUri => baseUri;
    public ModuleMode Level => level;
    public TimeProvider Time => time;
    public TimeSpan Timeout => TimeSpan.FromSeconds(row.TimeoutSeconds);

    public async Task<string?> SecretAsync(string purpose, CancellationToken ct)
    {
        if (purpose is not ("read" or "control")) throw new ArgumentException("Unbekannter Zweck.", nameof(purpose));
        if (purpose == "control" && !(allowControl && level == ModuleMode.Control)) throw new InvalidOperationException("Der Zugang control wird beim Lesen nicht geladen.");
        return await secrets.ReadAsync(row, purpose, ct);
    }

    /// <summary>GET auf einen festen Pfad der Adresse. Ein Status ausserhalb von 2xx ist ein Fehler (<c>status</c>, bei <paramref name="authStatus"/> 401 und 403: <c>auth</c>).</summary>
    public async Task<IntegrationResponse> GetAsync(string pathAndQuery, CancellationToken ct, int? maxBytes = null, bool cut = false, bool authStatus = true, Action<HttpRequestMessage>? configure = null)
    {
        var res = await SendAsync(HttpMethod.Get, pathAndQuery, ct, maxBytes, cut, configure);
        if (res.Status is >= 200 and < 300) return res;
        if (authStatus && res.Status is 401 or 403) throw new IntegrationException("auth", res.Status);
        throw new IntegrationException("status", res.Status);
    }

    /// <summary>Beliebige Methode, ohne Statuspruefung. Der Pfad kommt aus dem Adapter (feste Texte, nie vom Browser); er muss mit einem einzelnen / beginnen und bleibt bei der Adresse.</summary>
    public async Task<IntegrationResponse> SendAsync(HttpMethod method, string pathAndQuery, CancellationToken ct, int? maxBytes = null, bool cut = false, Action<HttpRequestMessage>? configure = null)
    {
        if (pathAndQuery.Length == 0 || pathAndQuery[0] != '/' || pathAndQuery.StartsWith("//", StringComparison.Ordinal) || pathAndQuery.Contains('\\') || pathAndQuery.Any(char.IsControl))
            throw new ArgumentException("Ungueltiger Pfad.", nameof(pathAndQuery));
        var uri = new Uri(baseUri.GetLeftPart(UriPartial.Authority) + pathAndQuery);
        if (!string.Equals(uri.Authority, baseUri.Authority, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Der Pfad verlaesst die Adresse.", nameof(pathAndQuery));
        if (!hosts.Allows(uri.Host)) throw new IntegrationException("notAllowed");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(Timeout);
        if (!await gate.WaitAsync(Timeout, ct)) throw new IntegrationException("busy");
        var sw = Stopwatch.StartNew();
        try
        {
            using var req = new HttpRequestMessage(method, uri);
            req.Headers.Accept.ParseAdd("application/json, text/plain;q=0.8, */*;q=0.5");
            configure?.Invoke(req);
            using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            var status = (int)res.StatusCode;
            var type = res.Content.Headers.ContentType?.MediaType;
            // Fehlerantworten haben keinen Nutzen fuer uns (nie an den Browser): Koerper nur lesen, wenn er gebraucht wird
            if (status is < 200 or >= 300) return new IntegrationResponse(status, [], type, false, (int)sw.ElapsedMilliseconds);
            var (body, truncated) = await GuardedHttp.ReadAsync(res, maxBytes ?? row.MaxBodyKb * 1024, cut, cts.Token);
            return new IntegrationResponse(status, body, type, truncated, (int)sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IntegrationException("timeout"); }
        catch (InvalidDataException) { throw new IntegrationException("tooLarge"); }
        catch (Exception e) when (e is NotAllowedException || e.InnerException is NotAllowedException) { throw new IntegrationException("notAllowed"); }
        catch (HttpRequestException e) when (e.InnerException is AuthenticationException || e.InnerException?.InnerException is AuthenticationException)
        {
            // Mit Pin: ein anderes Zertifikat (die Anfrage wurde nie gesendet). Ohne Pin: die Kette ist nicht vertrauenswuerdig, ein Pin loest es.
            throw new IntegrationException(row.TlsPin.Length > 0 ? "tlsChanged" : "tls");
        }
        catch (HttpRequestException) { throw new IntegrationException("refused"); }
        finally { gate.Release(); }
    }
}

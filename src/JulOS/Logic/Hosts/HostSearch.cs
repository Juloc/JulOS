using Base.Core;
using Base.Data;
using Base.Service;
using Base.Ui;
using Base.Web.Desk;
using Npgsql;

namespace JulOS.Hosts;

/// <summary>
/// The machines in the search of the desk (base decision 398): the person's OWN machines (the statement names the person, DATA-03), found by their name, host name or system; a hit opens the machine's page. On by default: it reads nothing but
/// JulOS's own list, no machine is asked.
/// </summary>
public sealed class HostSearch(NpgsqlDataSource db) : ISearchSource
{
    public string Id => "hosts";
    public string NameKey => "nav.hosts";
    public string Permission => Permissions.Session;
    public bool OnByDefault => true;

    public async ValueTask<IReadOnlyList<SearchHit>> SearchAsync(SearchQuery q, CancellationToken ct)
    {
        var rows = await db.QueryAsync("select id, name, hostname, os from hosts where user_id = $1 order by created_at, id",
            r => (Id: r.GetGuid(0), Name: r.GetString(1), Hostname: r.TextOrNull(2), Os: r.TextOrNull(3)), ct, q.Caller.UserId);
        return [.. rows.Select(h => (Host: h, Rank: new[] { h.Name, h.Hostname, h.Os }.Where(t => !string.IsNullOrEmpty(t)).Select(t => q.RankOf(t!)).Where(r => r >= 0).DefaultIfEmpty(-1).Min()))
            .Where(x => x.Rank >= 0).OrderBy(x => x.Rank)
            .Select(x => new SearchHit(x.Host.Name, "/hosts/" + x.Host.Id.ToString("D")) { Sub = x.Host.Os ?? x.Host.Hostname, Symbol = "monitor" })];
    }
}

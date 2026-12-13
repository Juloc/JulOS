using Base.Data;

namespace JulOS.Tools;

/// <summary>The app, the person and the client of a call of the door, found in the plan's order (moved from the old <c>McpStatementDoor.ResolveAsync</c>).</summary>
public sealed record ToolCall(ToolTarget Target, ToolClient Client);

public static class ToolCallers
{
    public static readonly DoorRefusal BadRequest = new(400, "bad_request", "sub, app and kind are required (kind: agent or assistant)."), NotFound = new(404, "not_found", "Not found.");

    /// <summary>
    /// App, person and client, in the plan's order. App, person and role share ONE refusal (404 <c>not_found</c>) so a caller cannot tell an unknown person from one without a role; a client that belongs to someone else is <c>person_mismatch</c>; a new client is made
    /// for THIS person with the kind the call names (the kind is fixed from then on); a blocked client is refused. Nothing is made for a person that fails.
    /// </summary>
    public static async ValueTask<(ToolCall? Call, DoorRefusal? Refusal)> ResolveAsync(SqlTx tx, ToolCaller caller, Guid? sub, string? app, string? kind, CancellationToken ct)
    {
        if (sub is null || ToolRules.OriginOf(app) is not { } origin || app!.Length > ToolRules.MaxApp || !ToolRules.IsKind(kind)) return (null, BadRequest);
        if (await ToolStore.ResolveAsync(tx, origin, sub.Value, ct) is not { } target) return (null, NotFound);
        var client = await ToolStore.FindClientAsync(tx, caller.ClientId, ct);
        if (client is null)
        {
            client = await ToolStore.CreateClientAsync(tx, target.UserId, caller.ClientId, caller.ClientName, kind!, ct);
            if (client is null) return (null, new DoorRefusal(409, "too_many", "Too many accesses for this person."));
        }
        // the person is checked on BOTH ways: a client that came back from the race in CreateClientAsync (another call was faster) may be another person's
        if (client.UserId != target.UserId)
        {
            await ToolStore.AuditAsync(tx, client.UserId, client.Name, "-", target.AppName, "person_mismatch", ct);
            return (null, new DoorRefusal(403, "person_mismatch", "This client belongs to another person."));
        }
        if (!client.Active)
        {
            await ToolStore.AuditAsync(tx, client.UserId, client.Name, "-", target.AppName, "client_blocked", ct);
            return (null, new DoorRefusal(403, "client_blocked", "This access is blocked."));
        }
        return (new ToolCall(target, client), null);
    }
}

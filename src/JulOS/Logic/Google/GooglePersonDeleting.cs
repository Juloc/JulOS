using Base.Accounts;
using Base.Service;

namespace JulOS.Google;

/// <summary>
/// A deleted person loses the Google access their apps held (decision 146, base <see cref="IPersonDeleting"/>). The base's order gives ONE moment before the person is removed: <see cref="VetoAsync"/>, asked for every hook before the delete, outside
/// the lock. This hook never refuses: it sends <c>revoke</c> to every linked app with the right while the person, their id at the apps and their access are still there, queues what did not arrive, and lets the delete go on, whatever happened. It asks
/// the administrator nothing. (Should the base then refuse the delete for another reason, the apps have forgotten the connection all the same and the person connects again.)
/// </summary>
public sealed class GooglePersonDeleting(GoogleGrant grant, AuditStore audit, ILogger<GooglePersonDeleting> log) : IPersonDeleting
{
    public IReadOnlyList<PersonDeleteChoice> Choices(Guid personId) => [];

    public async ValueTask<string?> VetoAsync(Guid personId, Caller admin, CancellationToken ct)
    {
        try
        {
            var round = await grant.RevokeForDeletionAsync(personId, ct);
            if (round.Apps.Count > 0)
                await audit.AddAsync(admin.Name, EndGoogleGrant.Event, null, "person deleted: " + EndGoogleGrant.Said(round), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning(e, "The Google access of a person who is deleted could not be ended");
        }
        return null;
    }

    public Task OnDeletedAsync(Guid personId, string chosenKey, CancellationToken ct) => Task.CompletedTask;
}

using Base.Web;

namespace JulOS.Vault;

/// <summary>The addresses of the vault door (docs/VAULT.md): an own door under <see cref="Prefix"/> (SEC-07, no cookie), the bearer is the connect key of any app that holds the right <c>vault</c>. A test compares this list with what the host maps.</summary>
public static class VaultPaths
{
    public const string Prefix = "/api/vault/v1";
    public const string Entries = Prefix + "/entries", Entry = Entries + "/{key}";
    public const string PersonHeader = JulOS.Hub.PersonSubs.Header;

    public static readonly IReadOnlyList<RawDoor> RawDoors =
    [
        new("GET", Entries, DoorProof.Bearer),
        new("GET", Entry, DoorProof.Bearer),
        new("PUT", Entry, DoorProof.Bearer),
        new("DELETE", Entry, DoorProof.Bearer),
    ];
}

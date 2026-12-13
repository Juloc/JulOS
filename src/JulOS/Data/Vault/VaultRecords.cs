namespace JulOS.Vault;

/// <summary>What a vault door passes to its service: the app the key belongs to (the namespace), the person's sub as sent, the key, the <c>If-Match</c> header and the body. Every field is checked by the service.</summary>
public sealed record VaultAsk(Guid AppId, string? Sub, string? Key = null, string? IfMatch = null, byte[]? Body = null);

/// <summary>One line of the list: never the value.</summary>
public sealed record VaultListed(string Key, int Version, int Size, DateTimeOffset Updated);
public sealed record VaultList(IReadOnlyList<VaultListed> Entries);

/// <summary>An entry as stored: <see cref="Value"/> is the JSON text exactly as it was sent.</summary>
public sealed record VaultEntry(string Key, int Version, DateTimeOffset Updated, string Value);

/// <summary>The answer of a write: the new version, or <see cref="Conflict"/> with the version that is there now.</summary>
public sealed record VaultWritten(string Key, int Version, bool Conflict = false);

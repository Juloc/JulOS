namespace JulOS.SignInCopy;

/// <summary>
/// One table of the copy (docs/SIGNIN-SERVICE.md, step 2). <paramref name="Where"/> is a fixed condition that names the rows to copy (a list of settings); <paramref name="ForwardOnly"/> marks a table that goes from JulOS to the service and never back
/// (the instance settings: JulOS keeps its own address, owner, trusted proxies and registration mode, decision 132).
/// </summary>
public sealed record CopyTable(string Name, string? Where = null, bool ForwardOnly = false);

/// <summary>
/// What one table came to: its rows on both sides and the SHA-256 of them in a fixed order (<see cref="Same"/>: the check of the copy). Toward the service the target holds exactly the rows of the source. On the way back the target keeps the rows
/// that only it has: <paramref name="TargetRows"/> and its hash are then those of the target's rows that the source also has (by key), and <paramref name="OnlyInTarget"/> counts the others (information, never a failure).
/// </summary>
public sealed record CopyCheck(string Table, long SourceRows, string SourceHash, long TargetRows, string TargetHash, long OnlyInTarget = 0)
{
    public bool Same => SourceRows == TargetRows && SourceHash == TargetHash;
}

/// <summary>The sealed values of the copied tables and how many of them open with the key of this server (a copy without a key is not made, so every sealed value is looked at).</summary>
public sealed record CopySealed(int Total, int Unreadable);

/// <summary>
/// The answer of a copy: a code when it was refused or failed (nothing is kept then), else the checks per table. <paramref name="OutsidePeople"/> and <paramref name="OutsideConnections"/> (toward the service only): the people of JulOS who sign in through an
/// outside provider and the connections to such a provider; the service does not serve that door (docs/SIGNIN-SERVICE.md), so the command says it.
/// </summary>
public sealed record CopyReport(string? Refusal, IReadOnlyList<CopyCheck> Checks, CopySealed Sealed, long OutsidePeople = 0, long OutsideConnections = 0)
{
    public bool Ok => Refusal is null && Checks.All(c => c.Same) && Sealed.Unreadable == 0;
}

/// <summary>What the command was asked: the other database, whether a target that holds people is replaced, and the direction.</summary>
public sealed record CopyAsk(string Other, bool Replace, bool Reverse);

/// <summary>
/// A failure of the database during the copy. Only the SQLSTATE and the table it was working on are kept: the message and the detail of the database may hold a value of a row (a name, a key) or a part of the connection, so they are never said
/// (<c>-</c>: before the first table, while opening or looking at the ends).
/// </summary>
public sealed class CopyFailure(string sqlState, string table) : Exception("database:" + sqlState + " table:" + table)
{
    public string Code => Message;
}

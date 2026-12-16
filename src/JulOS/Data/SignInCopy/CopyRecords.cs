namespace JulOS.SignInCopy;

/// <summary>
/// One table of the copy (docs/SIGNIN-SERVICE.md, step 2). <paramref name="Where"/> is a fixed condition that names the rows to copy (a list of settings); <paramref name="Root"/> marks a table whose rows other tables of the SAME database hang on
/// (<c>on delete cascade</c>): in JulOS those are the people and the apps, which tools, hosts, links and the vault hang on, so the way back never deletes a row of them (it writes them over, by their key).
/// </summary>
public sealed record CopyTable(string Name, string? Where = null, bool Root = false);

/// <summary>What one table came to: its rows on both sides and the SHA-256 of them in a fixed order (<see cref="Same"/>: the check of the copy).</summary>
public sealed record CopyCheck(string Table, long SourceRows, string SourceHash, long TargetRows, string TargetHash)
{
    public bool Same => SourceRows == TargetRows && SourceHash == TargetHash;
}

/// <summary>The sealed values of the copied tables and how many of them open with the key of this server (a copy without a key is not made, so every sealed value is looked at).</summary>
public sealed record CopySealed(int Total, int Unreadable);

/// <summary>The answer of a copy: a code when it was refused or failed (nothing is kept then), else the checks per table.</summary>
public sealed record CopyReport(string? Refusal, IReadOnlyList<CopyCheck> Checks, CopySealed Sealed)
{
    public bool Ok => Refusal is null && Checks.All(c => c.Same) && Sealed.Unreadable == 0;
}

/// <summary>What the command was asked: the other database, whether a target that holds people is replaced, and the direction.</summary>
public sealed record CopyAsk(string Other, bool Replace, bool Reverse);

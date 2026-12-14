namespace JulOS.Links;

// The records of the app links and the install codes (docs/ON-BASE.md step 4, decisions 32 to 36). Nothing here holds a key, a secret or a code in the clear but <see cref="InstallCodeMade"/>, which exists for one answer.

/// <summary>What JulOS made for a connected app, as the app page of the centre shows it: where it came from, what it holds, and who installed it (the name of the store app, null for a link made on the consent page).</summary>
public sealed record LinkView(Guid ConnectedAppId, string Origin, string Name, string[] Scopes, string? AppId, bool Live, string? InstalledBy, DateTimeOffset LinkedAt);

/// <summary>What the form of an install code sends: the app's address and what it asks for, exactly as typed (the checks are <see cref="LinkRules.CleanInstall"/>'s).</summary>
public sealed record InstallCodeInput(string? Origin, string? Name, string? AppId, string[] Scopes, string? SigninRedirect, string? SigninPostLogout, string? SigninRoles);

/// <summary>An install request after the checks: the origin an origin only, the rights cut to what JulOS offers, the addresses canonical and on the app's origin, the roles a list. <see cref="Replace"/>: it may replace a live link made by the same installer.</summary>
public sealed record InstallRequest(string Origin, string? Name, string? AppId, string[] Scopes, string? SigninRedirect, string? SigninPostLogout, string[] SigninRoles, bool Replace = false)
{
    public bool WantsSignIn => Scopes.Contains("signin") && SigninRedirect is not null;
}

/// <summary>An install code in the clear: shown ONCE in the answer to a POST (it is stored only as a hash). <see cref="ExpiresAt"/> is when it stops working.</summary>
public sealed record InstallCodeMade(string Code, string Origin, DateTimeOffset ExpiresAt);

/// <summary>What the install exchange found for a code (a row of <c>app_install_codes</c>).</summary>
public sealed record InstallCodeRow(string Hash, InstallRequest Request, Guid? IssuedBy, DateTimeOffset ExpiresAt, DateTimeOffset? UsedAt, Guid? ConnectedAppId, long? LinkGeneration, bool ByStore = false);

/// <summary>The AI app hands JulOS its key (<c>POST /api/ai/v1/handover</c>): the connected app that passed the check of the door, and the key as the body had it (null when the field is missing or not text). The key goes into one sealed row and nowhere else.</summary>
public sealed record HandoverAsk(Guid AppId, string? Key);

/// <summary>The handover was saved (nothing to say: the answer is 204).</summary>
public sealed record HandoverDone;

/// <summary>The answer of the AI app to the creation of an entry: its id, the key (once) and the address the app calls it by.</summary>
public sealed record AiEntry(Guid Id, string Key, string Base);

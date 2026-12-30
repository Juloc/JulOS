namespace JulOS.Hub;

/// <summary>A registered app of the sign-in centre (a row of <c>oidc_apps</c>). Of the secret only the hash exists.</summary>
public sealed record IssuerApp(Guid Id, string Name, string ClientId, string SecretHash, string[] RedirectUris, string[] PostLogoutUris, string? BackchannelUri, string[] Roles, bool Enabled,
    DateTimeOffset CreatedAt, DateTimeOffset SecretChangedAt, bool BackchannelPrivate = false, string Kind = IssuerApp.KindBase, string Alg = IssuerTokens.Alg)
{
    public const string KindBase = "base", KindStandard = "standard";

    /// <summary>An app of another platform that signs in with a stock OIDC client library (decision 124); every other app is a base app and is read as it always was.</summary>
    public bool Standard => Kind == KindStandard;
}

/// <summary>The fields of a request to <c>/oidc/authorize</c> as they arrived (none of them is checked yet).</summary>
public sealed record AuthorizeInput(string? ClientId, string? RedirectUri, string? ResponseType, string? Scope, string? State, string? Nonce, string? CodeChallenge, string? CodeChallengeMethod, string? Prompt, string? MaxAge, string? ResponseMode = null);

/// <summary>What the first check of an authorize request found (<see cref="CheckAuthorizeRequest"/>): the app and the return address are trusted from <see cref="Valid"/> or <see cref="Error"/> on; before that nothing may be sent there.</summary>
public abstract record AuthorizeCheck
{
    /// <summary>The centre is not set up (no public address, or the signing key cannot be opened).</summary>
    public sealed record Unavailable : AuthorizeCheck;

    /// <summary>App unknown, disabled, or the address not entered exactly: an error page, NO redirect (it would be an open redirect). The same answer for all three cases.</summary>
    public sealed record BadClient : AuthorizeCheck;

    /// <summary>An error to the (now checked) return address of the app.</summary>
    public sealed record Error(string RedirectUri, string Code, string Description, string? State, string Issuer) : AuthorizeCheck;

    /// <summary>The request is as the one safe flow wants it. <see cref="Silent"/> is <c>prompt=none</c>; <see cref="MaxAge"/> and <see cref="Login"/> (<c>prompt=login</c>) are checked for their form only and ask nobody again (decision 117).</summary>
    public sealed record Valid(Guid AppId, string AppName, string ClientId, string RedirectUri, string State, string? Nonce, string[] Scopes, string CodeChallenge, TimeSpan? MaxAge, bool Silent, bool Login, string Issuer) : AuthorizeCheck;
}

/// <summary>What issuing the code for a signed-in person came to (<see cref="IssueAuthorizationCode"/>).</summary>
public abstract record AuthorizeIssue
{
    /// <summary>The person has no role in this app: no code.</summary>
    public sealed record NoAccess : AuthorizeIssue;

    /// <summary>The code is issued: go on to this address (the app's return address with code, state and iss).</summary>
    public sealed record Issued(string Location) : AuthorizeIssue;

    /// <summary>An error to the checked return address of the app (for <c>prompt=none</c>).</summary>
    public sealed record Error(string Location) : AuthorizeIssue;
}

/// <summary>What the exchange of a code needs: the app's login (Basic or form, already read) and the fields of the request.</summary>
public sealed record TokenInput(string? ClientId, string? Secret, string? GrantType, string? Code, string? RedirectUri, string? Verifier, string? RefreshToken = null, string? Scope = null);

/// <summary>The answer of the token call. <see cref="RefreshToken"/> only for a standard client that was given <c>offline_access</c>.</summary>
public sealed record TokenBody(string AccessToken, string IdToken, int ExpiresIn, string Scope, string? RefreshToken = null);

/// <summary>The result of the token call: the body on success, else an error after RFC 6749 (status, code). The descriptions never reveal whether an app exists.</summary>
public sealed record TokenResult(int Status, string? Error = null, string? Description = null, TokenBody? Body = null);

public sealed record UserInfo(string Sub, string? Name, string? Role, RoleSet? Roles = null);

/// <summary>What an <c>id_token_hint</c> comes to: the app, the person (sub) and the session of the app (sid).</summary>
public sealed record SignOutHint(IssuerApp App, string Sub, string? Sid);

/// <summary>What a request to end the session carries: the <c>id_token_hint</c> and the <c>client_id</c>, as they arrived.</summary>
public sealed record SignOutQuery(string? IdTokenHint, string? ClientId);

/// <summary>What <see cref="ReadSignOut"/> found: the checked hint (null when there is none or it is not ours), and the one address of the app for "back to the app" (never taken from the request; the link is no redirect).</summary>
public sealed record SignOutLook(SignOutHint? Hint, string? BackName, string? BackUri);

/// <summary>A refresh token as the store reads it: whom it is for, what it was given for and whether it was used (a used one that comes back is a reuse).</summary>
public sealed record RefreshRow(Guid Family, Guid UserId, Guid SessionId, string Scope, DateTimeOffset AuthTime, DateTimeOffset ExpiresAt, DateTimeOffset? UsedAt);

/// <summary>An unredeemed code with what it is bound to (used by the exchange).</summary>
public sealed record AuthorizationCode(Guid UserId, Guid SessionId, string RedirectUri, string CodeChallenge, string? Nonce, string Scope, DateTimeOffset AuthTime, string? Browser = null);

/// <summary>A session of JulOS that is still valid, as the sign-in centre needs it: who, the sub the apps know them by, when they last proved who they are (auth_time) and how the session began.</summary>
public sealed record IssuerSession(Guid UserId, string UserName, Guid Sub, DateTimeOffset AuthTime, string Strength = "password");

public sealed record IssuerAccessToken(Guid AppId, Guid UserId, Guid SessionId, string Scope);

public sealed record LogoutJob(long Id, Guid AppId, string AppName, string ClientId, string? Uri, Guid Sub, string UserName, string Sid, string Reason, int Attempts, bool AllowPrivate = false, string Alg = IssuerTokens.Alg, bool Closes = false, bool AccessEnded = false)
{
    /// <summary>The entry is a settings event (decision 165), not a logout.</summary>
    public bool Settings => Reason == "settings";
}

/// <summary>The owner of the centre as a notice of the queue needs them.</summary>
public sealed record OwnerLang(Guid Id, string? Language);

/// <summary>The setting that says how the centre is addressed and whether it can work.</summary>
public sealed record IssuerState(string? Issuer, bool KeyUnusable)
{
    public bool Ready => Issuer is not null && !KeyUnusable;
}

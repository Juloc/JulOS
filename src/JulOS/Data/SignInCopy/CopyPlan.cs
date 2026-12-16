namespace JulOS.SignInCopy;

/// <summary>
/// The ONE list of what the sign-in service needs of JulOS's database (docs/SIGNIN-SERVICE.md, step 2), in the order the rows can be written (the tables others hang on first). A test compares it with the tables of the six scripts of the set
/// <c>signin</c> (every one of them is here) and with the tables of the service's database (nothing here that the service lacks).
/// <list type="bullet">
/// <item><b>The six scripts of the set <c>signin</c>:</b> <c>person_sub</c>, <c>oidc_apps</c>, <c>oidc_roles</c>, <c>oidc_codes</c>, <c>oidc_tokens</c>, <c>oidc_grants</c>, <c>oidc_logouts</c>, <c>oidc_keys</c> (the sealed signing keys), <c>app_invites</c>, <c>app_requests</c>, <c>app_request_refusals</c>, <c>oidc_app_permissions</c>, <c>oidc_refresh</c>.</item>
/// <item><b>The accounts of the base that signing in needs:</b> <c>users</c> (names, password hashes, the sealed authenticator secrets, roles), <c>recovery_codes</c>, <c>sessions</c>, <c>account_audit</c> (the history of sign-ins), <c>passkeys</c>, <c>sign_in_steps</c>, <c>remembered_devices</c>, <c>invites</c> (open invitations) and <c>user_settings</c> (the person's language, look and time zone, only these keys).</item>
/// <item><b>The settings the service reads</b> (<c>instance_settings</c>, only these keys): the address of the issuer, the pinned owner, the address of the app that passkeys are bound to (so the relying party stays <c>os.&lt;domain&gt;</c>), the trusted proxies, the registration mode and the time zone.</item>
/// </list>
/// NOT copied, on purpose: what only JulOS uses (tools, hosts, the vault, links, the store, the backup, notices, files, push, outside accounts, access tokens of the AI), what lives for seconds (<c>passkey_challenges</c>, <c>frame_handovers</c>, <c>oidc_flows</c>, <c>hub_flows</c>), and every other setting.
/// </summary>
public static class CopyPlan
{
    /// <summary>The instance settings the service reads; the same list for both directions.</summary>
    public static readonly string[] InstanceKeys = ["oidc.issuer", "oidc.owner", "site.address", "proxy.trusted", "people.registration", "zone"];

    /// <summary>The person's own settings that the service's pages read.</summary>
    public static readonly string[] PersonKeys = ["lang", "scheme", "accent", "density", "zone", "zone_device"];

    private static string Any(string[] keys) => "key = any (array[" + string.Join(", ", keys.Select(k => "'" + k + "'")) + "])";

    public static IReadOnlyList<CopyTable> Tables { get; } =
    [
        new("users", Root: true),
        new("user_settings", Where: Any(PersonKeys)),
        new("recovery_codes"),
        new("sessions"),
        new("account_audit"),
        new("passkeys"),
        new("sign_in_steps"),
        new("remembered_devices"),
        new("invites"),
        new("person_sub"),
        new("oidc_apps", Root: true),
        new("oidc_roles"),
        new("oidc_codes"),
        new("oidc_tokens"),
        new("oidc_grants"),
        new("oidc_logouts"),
        new("oidc_keys"),
        new("app_invites"),
        new("app_requests"),
        new("app_request_refusals"),
        new("oidc_app_permissions"),
        new("oidc_refresh"),
        new("instance_settings", Where: Any(InstanceKeys)),
    ];

    /// <summary>Tables that only JulOS has: a database that holds one of them is JulOS (or a copy of it), never the sign-in service, so the copy never writes toward it (decision 132).</summary>
    public static readonly string[] JulosOnly = ["hosts", "vault_entries", "tool_clients", "store_installs"];
}

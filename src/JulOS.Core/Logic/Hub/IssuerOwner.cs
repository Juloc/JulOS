using System.Text.Json;
using Base.Web.Settings;

namespace JulOS.Hub;

/// <summary>
/// The owner of the sign-in centre (moved from the old <c>OidcAppStore.OwnerIdAsync</c>): the ONE person who is <c>admin</c> in every connected app without an entry of <c>oidc_roles</c> and who administers the centre. It is a pinned person, the instance
/// setting <see cref="Key"/> (OPS-03): the import carries the old one, a new installation pins the oldest active administrator at the first use, and from then on it changes only on purpose (<c>SetCentreOwner</c>, with "Really?" (AUTH-15)). Another person with the
/// base role <c>admin</c> is NOT the owner: they have a role in an app only when one is given (decision 18). The owner must be an active administrator of JulOS; when the pinned person is gone, blocked or no administrator any more nobody is owner and
/// nobody inherits <c>admin</c> in the apps (no person moves up silently); the way out is to delete the row <see cref="Key"/> from <c>instance_settings</c>, and the oldest active administrator is the owner again.
/// </summary>
public static class IssuerOwner
{
    public const string Key = "oidc.owner";

    /// <summary>The rule of the setting: the id of a person, as text. No page or form changes it except the services of the centre.</summary>
    public static SettingRule Rule => new(Key, SettingScope.Instance, v =>
        v.ValueKind == JsonValueKind.String && Guid.TryParse(v.GetString(), out var id) ? JsonSerializer.Serialize(id.ToString()) : null);

    /// <summary>One statement, one value: the id of the owner or NULL. With a pinned person that person if they are an active administrator, else nobody; without a pin the oldest active administrator (<see cref="PinSql"/> makes that permanent at the first use).</summary>
    public const string IdSql = """
        select case when exists (select 1 from instance_settings where key = 'oidc.owner')
            then (select u.id from instance_settings s join users u on u.id::text = (s.value #>> '{}') where s.key = 'oidc.owner' and u.state = 'active' and u.hub_ended_at is null and 'admin' = any(u.roles))
            else (select id from users where state = 'active' and hub_ended_at is null and 'admin' = any(roles) order by created_at, id limit 1) end
        """;

    /// <summary>Pins the oldest active administrator when nobody was ever pinned. Does nothing when a row exists (also when its person is gone: that is a decision, not a gap).</summary>
    public const string PinSql = """
        insert into instance_settings (key, value)
        select 'oidc.owner', to_jsonb(id::text) from users where state = 'active' and hub_ended_at is null and 'admin' = any(roles) order by created_at, id limit 1
        on conflict (key) do nothing
        """;

    /// <summary>Makes a person the owner: only an active administrator can be. Gives true when it was done.</summary>
    public const string SetSql = """
        insert into instance_settings (key, value) select 'oidc.owner', to_jsonb(id::text) from users where id = $1 and state = 'active' and hub_ended_at is null and 'admin' = any(roles)
        on conflict (key) do update set value = excluded.value, updated_at = now()
        """;
}

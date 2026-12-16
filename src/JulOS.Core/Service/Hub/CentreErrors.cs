using Base.Core;

namespace JulOS.Hub;

/// <summary>The refusals the administration of the centre shares. Each code has a text in both languages (I18N-02).</summary>
internal static class CentreErrors
{
    /// <summary>The administration is the pinned owner's alone (<see cref="IssuerOwner"/>): another administrator of JulOS is refused, as the old centre refused everybody but its owner.</summary>
    public static readonly Error OwnerOnly = Error.Forbidden("hub.owner_only", "Only the owner of the sign-in centre administers it.");

    public static readonly Error AppMissing = Error.NotFound("hub.app_missing", "This app is not there (anymore).");

    public static readonly Error PersonMissing = Error.NotFound("hub.person_missing", "This person is not there, or not active.");

    /// <summary>The owner has <c>admin</c> in every app and is given nothing.</summary>
    public static readonly Error OwnerHasAdmin = Error.Invalid("hub.owner_role", "The owner has admin in every app.");

    /// <summary>One field of a form is wrong: <c>invalid</c> with the field's own code (its text is <c>form.error.&lt;code&gt;</c>).</summary>
    public static Error Field(string field, string code) => new(ErrorKind.Invalid, "invalid", "Some fields are not valid.", new Dictionary<string, string> { [field] = code });
}

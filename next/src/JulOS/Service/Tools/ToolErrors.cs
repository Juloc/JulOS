using Base.Core;

namespace JulOS.Tools;

/// <summary>The refusals of the person's side of the approvals. Each code has a text in both languages (<c>err.&lt;code&gt;</c>, I18N-02).</summary>
internal static class ToolErrors
{
    public static readonly Error ApprovalMissing = Error.NotFound("tool.approval_missing", "This request is not there (anymore).");
    public static readonly Error NotWaiting = Error.Conflict("tool.not_waiting", "This request is not waiting any more.");
    public static readonly Error NotOpen = Error.Conflict("tool.not_open", "This request is not open any more.");
    public static readonly Error FingerprintChanged = Error.Conflict("tool.fingerprint", "The values changed since you looked at them.");
    public static readonly Error ClientInactive = Error.Conflict("tool.client_inactive", "The access is gone or blocked.");
    public static readonly Error LevelChanged = Error.Conflict("tool.level_changed", "The access may not ask for writes in this app any more.");
    public static readonly Error NeedsProof = Error.Conflict("tool.needs_proof", "This request is dangerous: it is allowed with a passkey or a code.");
    public static readonly Error NoProofNeeded = Error.Conflict("tool.no_proof_needed", "This request is not dangerous.");
    public static readonly Error NoChat = Error.Conflict("tool.no_chat", "This request has no chat, or it is dangerous: it cannot be allowed for a chat.");
    public static readonly Error ClientMissing = Error.NotFound("tool.client_missing", "This access is not there.");
    public static readonly Error AppMissing = Error.NotFound("tool.app_missing", "This app is not there, or you have no role in it.");
    public static readonly Error GrantMissing = Error.NotFound("tool.grant_missing", "This permission for a chat is not there, or it is over already.");
    public static readonly Error BadChat = Error.Invalid("tool.bad_chat", "chat is missing or not 32 characters of A-Z a-z 0-9 _ -.");
    public static readonly Error Linked = Error.Conflict("tool.linked", "This app is linked and says its address and its id itself.");
    public static readonly Error NotWider = Error.Conflict("tool.not_wider", "This does not give more rights.");
    public static readonly Error NotNarrower = Error.Conflict("tool.not_narrower", "This does not take rights away.");

    public static Error Field(string field, string code) => new(ErrorKind.Invalid, "invalid", "Some fields are not valid.", new Dictionary<string, string> { [field] = code });
}

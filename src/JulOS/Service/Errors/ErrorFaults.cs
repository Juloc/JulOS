using Base.Core;

namespace JulOS.Errors;

/// <summary>The refusals of the owner's services of the error reports. Each code has a text in both languages (I18N-02).</summary>
internal static class ErrorFaults
{
    public static readonly Error AppMissing = Error.NotFound("errors.app_missing", "This app is not there (anymore).");

    public static readonly Error BadFingerprint = Error.Invalid("errors.bad_fingerprint", "A group is named by 16 lowercase hexadecimal characters.");

    public static readonly Error GroupMissing = Error.NotFound("errors.group_missing", "This group of errors is not there (anymore).");
}

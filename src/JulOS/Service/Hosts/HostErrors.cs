using Base.Core;

namespace JulOS.Hosts;

/// <summary>The refusals of the machines part. Each code has a text in both languages (<c>err.&lt;code&gt;</c>, I18N-02).</summary>
internal static class HostErrors
{
    public static readonly Error Missing = Error.NotFound("host.missing", "This machine is not there (anymore).");
    public static readonly Error AgentMissing = Error.NotFound("host.agent_missing", "No agent is set up on this machine.");
    public static readonly Error TooMany = Error.Conflict("host.too_many", "You have as many machines as you may (20).");
    public static readonly Error NotConnected = Error.Conflict("host.not_connected", "The agent is not connected right now.");
    public static readonly Error TooManyCodes = Error.Conflict("host.too_many_codes", "Too many codes in a short time. Wait a moment.");
    public static readonly Error BadStep = Error.Invalid("host.bad_step", "This step is not known.");
    public static Error Update(string code) => Error.Conflict("host.update." + code, "The agent was not updated.");
}

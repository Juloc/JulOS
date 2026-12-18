using System.Text.Json;
using JulOS.Hosts;
using Xunit;

namespace JulOS.Tests.Hosts;

/// <summary>The words of an agent's hello that JulOS keeps: "wol" (agent 0.14.1) was dropped, so the machine page hid it although the agent sent it.</summary>
public sealed class AgentLabelTests
{
    private static JsonElement Hello(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void Wol_is_kept_in_the_caps_and_the_rights_of_a_hello()
    {
        var root = Hello("""{"caps":["host","sysinfo","wol","made-up"],"allow":["wol","updates","made-up"]}""");
        var caps = AgentLabels.NormalizeCaps("linux-host", AgentLabels.Words(root, "caps", AgentLabels.Caps));
        Assert.Equal(["host", "sysinfo", "wol"], caps);
        Assert.Equal(["updates", "wol"], AgentLabels.Words(root, "allow", AgentLabels.Rights));
    }

    [Fact]
    public void Wol_alone_does_not_make_a_host_agent_of_a_desktop()
    {
        var caps = AgentLabels.NormalizeCaps("linux-x11", AgentLabels.Words(Hello("""{"caps":["wol"]}"""), "caps", AgentLabels.Caps));
        Assert.Equal(["desktop", "wol"], caps);
    }
}

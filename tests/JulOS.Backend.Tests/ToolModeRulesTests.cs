using JulOS.Backend.Data;
using JulOS.Backend.Logic;

namespace JulOS.Backend.Tests;

/// <summary>The pure rule that picks the mode of a hub statement (docs/TOOL-STATEMENTS.md, part 4 with the owner's decision 2): a test for every cell.</summary>
public sealed class ToolModeRulesTests
{
    private const string Agent = McpClientKind.Agent, Assistant = McpClientKind.Assistant, Read = McpClientKind.LevelRead, Propose = McpClientKind.LevelPropose;

    [Fact]
    public void A_taken_approval_is_approved_whatever_the_level_kind_or_trust()
    {
        foreach (var level in new[] { Read, Propose })
            foreach (var kind in new[] { Agent, Assistant })
                foreach (var trusted in new[] { false, true })
                    foreach (var outside in new[] { false, true })
                        Assert.Equal("approved", ToolModeRules.Decide(false, level, kind, outside, trusted, approvalTaken: true));
    }

    [Fact]
    public void Methods_and_level_read_only_read()
    {
        foreach (var kind in new[] { Agent, Assistant })
            foreach (var trusted in new[] { false, true })
                foreach (var outside in new[] { false, true })
                {
                    Assert.Equal("read", ToolModeRules.Decide(true, Propose, kind, outside, trusted, false));        // tools/list, ping, initialize
                    Assert.Equal("read", ToolModeRules.Decide(false, Read, kind, outside, trusted, false));         // level read, even trusted
                }
        Assert.True(ToolModeRules.IsMethod("tools/list") && ToolModeRules.IsMethod("ping") && ToolModeRules.IsMethod("initialize"));
        Assert.False(ToolModeRules.IsMethod("save_item") || ToolModeRules.IsMethod("tools/call"));
    }

    [Fact]
    public void At_level_propose_an_outside_agent_that_is_not_trusted_never_gets_freed_the_assistant_only_without_outside_text_and_a_trusted_client_always()
    {
        // an agent: never freed, whatever it says about outside text
        Assert.Equal("read", ToolModeRules.Decide(false, Propose, Agent, outside: true, trusted: false, false));
        Assert.Equal("read", ToolModeRules.Decide(false, Propose, Agent, outside: false, trusted: false, false));
        // the assistant: freed only when it has seen no outside text
        Assert.Equal("freed", ToolModeRules.Decide(false, Propose, Assistant, outside: false, trusted: false, false));
        Assert.Equal("read", ToolModeRules.Decide(false, Propose, Assistant, outside: true, trusted: false, false));
        // the person's trust switch (owner's decision 2): freed for an agent too, with or without outside text
        Assert.Equal("freed", ToolModeRules.Decide(false, Propose, Agent, outside: true, trusted: true, false));
        Assert.Equal("freed", ToolModeRules.Decide(false, Propose, Agent, outside: false, trusted: true, false));
        Assert.Equal("freed", ToolModeRules.Decide(false, Propose, Assistant, outside: true, trusted: true, false));
    }

    [Fact]
    public void Every_cell_follows_the_one_rule()
    {
        foreach (var isMethod in new[] { false, true })
            foreach (var level in new[] { Read, Propose })
                foreach (var kind in new[] { Agent, Assistant })
                    foreach (var outside in new[] { false, true })
                        foreach (var trusted in new[] { false, true })
                            foreach (var taken in new[] { false, true })
                            {
                                var expected = taken ? "approved" : isMethod || level != Propose ? "read" : (kind == Assistant && !outside) || trusted ? "freed" : "read";
                                Assert.Equal(expected, ToolModeRules.Decide(isMethod, level, kind, outside, trusted, taken));
                            }
    }

    [Fact]
    public void The_kinds_and_levels_have_their_words()
    {
        Assert.True(McpClientKind.IsKind("agent") && McpClientKind.IsKind("assistant"));
        Assert.False(McpClientKind.IsKind("admin") || McpClientKind.IsKind(null));
        Assert.True(McpClientKind.IsAppLevel("none") && McpClientKind.IsAppLevel("read") && McpClientKind.IsAppLevel("propose"));
        Assert.False(McpClientKind.IsAppLevel("critical") || McpClientKind.IsAppLevel(""));
    }
}

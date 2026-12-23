using JulOS.Hub;

namespace JulOS.Tests.Tools;

/// <summary>The decision of the mode, branch by branch, with the new "yes for this chat" in its place (decision 22).</summary>
public class ToolModeRulesTests
{
    [Theory]
    // approved first; a method or a level below propose only reads, whatever else is true
    [InlineData(false, ClientLevel.Propose, ClientKind.Agent, true, false, true, true, ToolMode.Approved)]
    [InlineData(true, ClientLevel.Propose, ClientKind.Assistant, false, true, false, true, ToolMode.Read)]
    [InlineData(false, ClientLevel.Read, ClientKind.Assistant, false, true, false, true, ToolMode.Read)]
    // the chat's yes comes before the person's freed tools and for every kind of client
    [InlineData(false, ClientLevel.Propose, ClientKind.Agent, true, false, false, true, ToolMode.Chat)]
    [InlineData(false, ClientLevel.Propose, ClientKind.Assistant, true, false, false, true, ToolMode.Chat)]
    [InlineData(false, ClientLevel.Propose, ClientKind.Agent, true, true, false, true, ToolMode.Chat)]
    // without it: freed for an assistant that saw no outside text or a trusted agent, else read
    [InlineData(false, ClientLevel.Propose, ClientKind.Assistant, false, false, false, false, ToolMode.Freed)]
    [InlineData(false, ClientLevel.Propose, ClientKind.Agent, true, true, false, false, ToolMode.Freed)]
    [InlineData(false, ClientLevel.Propose, ClientKind.Agent, true, false, false, false, ToolMode.Read)]
    [InlineData(false, ClientLevel.Propose, ClientKind.Assistant, true, false, false, false, ToolMode.Read)]
    public void The_mode_is_decided_in_this_order(bool method, ClientLevel level, ClientKind kind, bool outside, bool trusted, bool approval, bool chat, ToolMode expected) =>
        Assert.Equal(expected, ToolModeRules.Decide(method, level, kind, outside, trusted, approval, chat));

    [Theory]
    // decision 139, automatic: approved first, a method or a level below propose reads (an explicit read or none wins), a stored yes is chat as before
    [InlineData(false, ClientLevel.Propose, ClientKind.Agent, true, false, true, false, ToolMode.Approved)]
    [InlineData(false, ClientLevel.Propose, ClientKind.Agent, true, false, true, true, ToolMode.Approved)]
    [InlineData(true, ClientLevel.Propose, ClientKind.Agent, true, false, false, false, ToolMode.Read)]
    [InlineData(true, ClientLevel.Propose, ClientKind.Assistant, false, true, false, true, ToolMode.Read)]
    [InlineData(false, ClientLevel.Read, ClientKind.Agent, true, false, false, false, ToolMode.Read)]
    [InlineData(false, ClientLevel.Read, ClientKind.Assistant, false, true, false, true, ToolMode.Read)]
    [InlineData(false, ClientLevel.None, ClientKind.Agent, true, true, false, true, ToolMode.Read)]
    [InlineData(false, ClientLevel.Propose, ClientKind.Agent, true, false, false, true, ToolMode.Chat)]
    // at level propose with no stored yes: chat, for every kind, outside text or not, trusted or not (never freed)
    [InlineData(false, ClientLevel.Propose, ClientKind.Agent, true, false, false, false, ToolMode.Chat)]
    [InlineData(false, ClientLevel.Propose, ClientKind.Agent, false, true, false, false, ToolMode.Chat)]
    [InlineData(false, ClientLevel.Propose, ClientKind.Assistant, false, false, false, false, ToolMode.Chat)]
    [InlineData(false, ClientLevel.Propose, ClientKind.Assistant, true, true, false, false, ToolMode.Chat)]
    public void An_automatic_client_is_in_the_mode_chat_at_level_propose_and_every_other_rule_stays(bool method, ClientLevel level, ClientKind kind, bool outside, bool trusted, bool approval, bool chat, ToolMode expected) =>
        Assert.Equal(expected, ToolModeRules.Decide(method, level, kind, outside, trusted, approval, chat, auto: true));

    [Theory]
    [InlineData(ClientKind.Agent, false, false, true)]
    [InlineData(ClientKind.Agent, true, true, false)]
    [InlineData(ClientKind.Agent, true, true, true)]
    [InlineData(ClientKind.Assistant, false, false, false)]
    [InlineData(ClientKind.Assistant, true, true, true)]
    public void A_tool_that_goes_out_runs_on_an_approval_only(ClientKind kind, bool trusted, bool chat, bool auto)
    {
        Assert.Equal(ToolMode.Read, ToolModeRules.Decide(false, ClientLevel.Propose, kind, false, trusted, false, chat, auto, goesOut: true));
        Assert.Equal(ToolMode.Approved, ToolModeRules.Decide(false, ClientLevel.Propose, kind, false, trusted, true, chat, auto, goesOut: true));
    }

    [Fact]
    public void A_client_that_is_not_automatic_is_decided_as_before()
    {
        Assert.Equal(ToolMode.Read, ToolModeRules.Decide(false, ClientLevel.Propose, ClientKind.Agent, true, false, false, false, auto: false));
        Assert.Equal(ToolMode.Freed, ToolModeRules.Decide(false, ClientLevel.Propose, ClientKind.Agent, true, true, false, false, auto: false));
    }

    [Fact]
    public void The_words_and_the_methods_are_the_ones_the_base_reads()
    {
        Assert.Equal(["read", "approved", "freed", "chat"], new[] { ToolMode.Read, ToolMode.Approved, ToolMode.Freed, ToolMode.Chat }.Select(ToolModeRules.Word));
        Assert.True(ToolModeRules.IsMethod("tools/list") && ToolModeRules.IsMethod("ping") && ToolModeRules.IsMethod("initialize"));
        Assert.False(ToolModeRules.IsMethod("save_item"));
    }

    [Theory]
    [InlineData("routine", "chat-1", true, true)]
    [InlineData("dangerous", "chat-1", true, false)]
    [InlineData("routine", null, true, false)]
    [InlineData("routine", "chat-1", false, false)]
    public void The_button_for_a_chat_is_for_a_normal_request_from_a_chat_of_a_client_that_may_ask(string danger, string? chat, bool mayPropose, bool expected) =>
        Assert.Equal(expected, JulOS.Tools.ToolRules.CanChat(danger, chat, mayPropose));
}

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

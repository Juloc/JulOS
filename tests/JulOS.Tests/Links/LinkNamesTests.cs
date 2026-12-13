using JulOS.Links;

namespace JulOS.Tests.Links;

/// <summary>The names made for the AI app stay within the 60 characters it takes (pure rules, LVN-02).</summary>
public sealed class LinkNamesTests
{
    [Theory]
    [InlineData(50)]
    [InlineData(55)]
    [InlineData(60)]
    [InlineData(80)]
    public void Every_name_made_for_an_entry_is_at_most_60_characters(int length)
    {
        var name = new string('a', length);
        Assert.All(LinkRules.Names(name, "https://app.example.com"), n => Assert.True(n.Length <= LinkRules.MaxEntryName, n));
        var renewal = LinkRules.RenewalName(name, "abc123");
        Assert.True(renewal.Length <= LinkRules.MaxEntryName);
        Assert.EndsWith(" ~abc123", renewal);
        Assert.DoesNotContain("neu", renewal);
    }

    [Fact]
    public void A_short_name_is_kept_whole()
    {
        Assert.Equal("Notes ~abc123", LinkRules.RenewalName("Notes", "abc123"));
        Assert.Equal("Notes 2", LinkRules.Names("Notes", "https://n.example.com").ElementAt(2));
    }
}

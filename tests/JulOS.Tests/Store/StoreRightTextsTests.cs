using Base.Ui;
using JulOS.Links;
using JulOS.Store;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Tests.Store;

/// <summary>Every right a code or a link of the store can carry has all its texts in both languages: a missing one throws while the page is written (<c>TextSet.Get</c>).</summary>
public class StoreRightTextsTests
{
    [Fact]
    public async Task Every_right_the_store_can_carry_has_its_texts_in_both_languages()
    {
        await using var h = await StoreHost.StartAsync();
        var catalog = h.Links.Centre.Kit.App.Services.GetRequiredService<TextCatalog>();
        // everything StoreRules can hand out: what a store code is offered, the docker app's own right, and what RightsFor makes of an app that declares all of it
        string[] all = [.. LinkRules.Offered, .. LinkRules.StoreOnly, LinkRules.Install];
        var rights = all.Union(StoreRules.RightsFor("todo", true, all)).Union(StoreRules.RightsFor(StoreRules.AiApp, true, all)).ToList();
        Assert.Contains(LinkRules.Updates, rights);
        var missing = (from language in new[] { "de", "en" }
                       from right in rights
                       from key in new[] { "store.right." + right, "link.scope." + right, LinkRules.Scopes.Single(s => s.Key == right).TextKey }
                       where !catalog.For(language).Has(key)
                       select language + " " + key).ToList();
        Assert.Equal([], missing);
    }
}

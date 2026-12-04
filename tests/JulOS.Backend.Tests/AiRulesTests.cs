using JulOS.Backend.Logic;

namespace JulOS.Backend.Tests;

/// <summary>Reine Regeln der App-Schluessel (seit Teil A6 ohne die KI): Schluessel, Rechte, Namen, Budgets beim Verbinden, Sperre nach Fehlversuchen.</summary>
public sealed class AiRulesTests
{
    [Fact]
    public void Keys_are_random_hashed_and_only_found_by_their_own_hash()
    {
        var a = AiRules.NewKey(); var b = AiRules.NewKey();
        Assert.StartsWith(AiRules.KeyPrefix, a);
        Assert.NotEqual(a, b);
        Assert.True(a.Length >= 50);                                  // 256 Bit Zufall, kodiert
        Assert.Equal(AiRules.HashKey(a), AiRules.HashKey(a));
        Assert.Equal(4, AiRules.KeyHint(a).Length);

        var found = AiRules.Match(AiRules.HashKey(b), [(AiRules.HashKey(a), "a"), (AiRules.HashKey(b), "b")]);
        Assert.Equal("b", found);
        Assert.Null(AiRules.Match(AiRules.HashKey("jos_ai_other"), [(AiRules.HashKey(a), "a")]));

        Assert.Equal("abc", AiRules.BearerKey("Bearer abc"));
        Assert.Equal("abc", AiRules.BearerKey("bearer   abc "));
        Assert.Null(AiRules.BearerKey("Basic abc")); Assert.Null(AiRules.BearerKey("")); Assert.Null(AiRules.BearerKey(null)); Assert.Null(AiRules.BearerKey("Bearer " + new string('x', 201)));
    }

    [Fact]
    public void Failed_keys_block_an_address_before_a_key_is_checked_and_the_block_ends_with_the_window()
    {
        var time = new ManualTime(DateTimeOffset.Parse("2026-11-23T10:00:00Z"));
        var limiter = new AiAuthLimiter(time, max: 3);
        for (var i = 0; i < 3; i++) { Assert.False(limiter.Blocked("1.2.3.4")); limiter.Fail("1.2.3.4"); }
        Assert.True(limiter.Blocked("1.2.3.4"));                 // gesperrt, bevor der vierte Schluessel angesehen wird
        Assert.False(limiter.Blocked("5.6.7.8"));                // eine andere Adresse ist frei
        time.Advance(TimeSpan.FromSeconds(61));
        Assert.False(limiter.Blocked("1.2.3.4"));
    }

    [Fact]
    public void The_table_of_wrong_addresses_stays_bounded_and_a_full_table_is_swept_once_per_window()
    {
        var time = new ManualTime(DateTimeOffset.Parse("2026-11-23T10:00:00Z"));
        var limiter = new AiAuthLimiter(time, max: 3);
        for (var i = 0; i < AiAuthLimiter.MaxTracked + 500; i++) limiter.Fail("10.0." + (i / 250) + "." + (i % 250));
        Assert.Equal(AiAuthLimiter.MaxTracked, limiter.Tracked);                         // waechst nicht weiter
        Assert.False(limiter.Blocked("10.99.99.99"));
        time.Advance(TimeSpan.FromSeconds(61));
        limiter.Fail("11.0.0.1");                                                        // das Fenster ist um: aufgeraeumt, die neue Adresse wird gemerkt
        Assert.True(limiter.Tracked < 10);
    }

    [Fact]
    public void Scopes_are_a_known_set_in_a_fixed_order_and_may_be_empty_but_not_missing_and_ai_is_gone()
    {
        Assert.Equal(["signin", "notify", "bindings", "tools", "statements", "apps.install"], AiRules.Scopes);
        Assert.Equal(["notify", "tools"], AiRules.ValidateScopes(["tools", "notify", "notify"]).Scopes!);
        Assert.Equal([], AiRules.ValidateScopes([]).Scopes!);                    // nur zum Trennen
        Assert.NotNull(AiRules.ValidateScopes(null).Error);
        Assert.NotNull(AiRules.ValidateScopes(["notify", "root"]).Error);
        Assert.NotNull(AiRules.ValidateScopes(["ai"]).Error);                    // das Recht ai gibt es nicht mehr (die KI laeuft ueber die KI-App)
    }

    [Fact]
    public void Names_and_the_budgets_of_the_entry_in_the_ai_app_are_checked_before_anything_is_made()
    {
        Assert.Null(AiRules.ValidateName("Notizen")); Assert.NotNull(AiRules.ValidateName(" ")); Assert.NotNull(AiRules.ValidateName(new string('a', 61))); Assert.NotNull(AiRules.ValidateName("a\nb"));
        Assert.Null(AiRules.ValidateBudgets(null, null)); Assert.Null(AiRules.ValidateBudgets(100, 1000)); Assert.Null(AiRules.ValidateBudgets(100, null));
        Assert.NotNull(AiRules.ValidateBudgets(0, null)); Assert.NotNull(AiRules.ValidateBudgets(-5, 10)); Assert.NotNull(AiRules.ValidateBudgets(1000, 100));
    }
}

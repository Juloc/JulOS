using JulOS.Backend.Logic;

namespace JulOS.Backend.Tests;

/// <summary>Die Sperre je Schlüssel (docs/BACKLOG.md: der Test mit 15 gleichzeitigen Vorlagen eines OIDC-Codes scheiterte unter Last mit 500 durch einen leeren Pool).</summary>
public sealed class KeyedLockTests
{
    [Fact]
    public async Task The_same_key_runs_one_at_a_time_and_different_keys_do_not_wait_for_each_other()
    {
        var gate = new KeyedLock();
        var inside = 0; var peak = 0;
        async Task Work(string key)
        {
            using (await gate.AcquireAsync(key, TestContext.Current.CancellationToken))
            {
                var now = Interlocked.Increment(ref inside);
                lock (gate) peak = Math.Max(peak, now);
                await Task.Delay(5, TestContext.Current.CancellationToken);
                Interlocked.Decrement(ref inside);
            }
        }
        await Task.WhenAll(Enumerable.Range(0, 40).Select(_ => Work("code")));
        Assert.Equal(1, peak);                                   // nie zwei gleichzeitig im selben Schlüssel
        Assert.Equal(0, gate.InUse);                             // und nichts bleibt zurück

        // zwei Schlüssel: der zweite muss nicht auf den ersten warten
        using var a = await gate.AcquireAsync("a", TestContext.Current.CancellationToken);
        using var b = await gate.AcquireAsync("b", TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.Equal(2, gate.InUse);
    }

    [Fact]
    public async Task A_cancelled_wait_leaves_nothing_behind_and_a_double_release_is_harmless()
    {
        var gate = new KeyedLock();
        var held = await gate.AcquireAsync("k", TestContext.Current.CancellationToken);
        using var cts = new CancellationTokenSource(20);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await gate.AcquireAsync("k", cts.Token));
        held.Dispose(); held.Dispose();
        Assert.Equal(0, gate.InUse);
        using (await gate.AcquireAsync("k", TestContext.Current.CancellationToken)) Assert.Equal(1, gate.InUse);
        Assert.Equal(0, gate.InUse);
    }
}

namespace JulOS.Integrations.Display.Tests;

/// <summary>Die Sende-Warteschlange zum Server: Zeigerbewegungen werden zusammengefasst, alles andere bleibt, wie es kam; begrenzt in Bytes.</summary>
public sealed class SendQueueTests
{
    private static async Task<List<byte[]>> Drain(SendQueue queue)
    {
        queue.Complete();
        var taken = new List<byte[]>();
        while (await queue.TakeAsync(CancellationToken.None) is { } message)
        {
            taken.Add(message);
        }

        return taken;
    }

    [Fact]
    public async Task A_waiting_move_is_replaced_by_the_next_one()
    {
        var queue = new SendQueue(1024);
        queue.AddMove([1, 1]);
        queue.AddMove([1, 2]);
        queue.AddMove([1, 3]);
        var taken = await Drain(queue);
        Assert.Equal([[1, 3]], taken);
    }

    [Fact]
    public async Task Keys_and_buttons_are_never_merged_and_keep_their_order()
    {
        var queue = new SendQueue(1024);
        queue.AddMove([1, 1]);
        queue.Add([2, 1]);              // Knopf gedrueckt
        queue.AddMove([1, 2]);          // darf die Bewegung vor dem Knopf nicht ersetzen
        queue.AddMove([1, 3]);
        queue.Add([3, 9]);              // Taste
        queue.Add([3, 9]);              // dieselbe Taste noch einmal: bleibt
        var taken = await Drain(queue);
        Assert.Equal([[1, 1], [2, 1], [1, 3], [3, 9], [3, 9]], taken);
    }

    [Fact]
    public async Task A_move_the_writer_already_took_is_not_changed_afterwards()
    {
        var queue = new SendQueue(1024);
        queue.AddMove([1, 1]);
        var first = await queue.TakeAsync(CancellationToken.None);
        queue.AddMove([1, 2]);
        Assert.Equal([1, 1], first);
        Assert.Equal([[1, 2]], await Drain(queue));
    }

    [Fact]
    public async Task Over_the_limit_nothing_more_is_taken_but_moves_still_merge()
    {
        var queue = new SendQueue(6);
        Assert.True(queue.Add([1, 1, 1, 1]));
        Assert.True(queue.AddMove([5, 0]));
        Assert.True(queue.AddMove([5, 1]));     // ersetzt, braucht keinen Platz
        Assert.False(queue.Overflowed);
        Assert.False(queue.Add([3, 9]));
        Assert.True(queue.Overflowed);
        Assert.Equal(6, queue.QueuedBytes);
        Assert.Equal([[1, 1, 1, 1], [5, 1]], await Drain(queue));
    }

    [Fact]
    public async Task After_completing_the_rest_still_goes_out_and_nothing_new_comes_in()
    {
        var queue = new SendQueue(1024);
        queue.Add([7]);
        queue.Complete();
        Assert.False(queue.Add([8]));
        Assert.False(queue.Overflowed);
        Assert.Equal([7], await queue.TakeAsync(CancellationToken.None));
        Assert.Null(await queue.TakeAsync(CancellationToken.None));
        Assert.Null(await queue.TakeAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Many_writers_lose_no_key()
    {
        var queue = new SendQueue(1 << 20);
        var writers = Enumerable.Range(0, 4).Select(w => Task.Run(() =>
        {
            for (var i = 0; i < 1000; i++)
            {
                queue.AddMove([1, (byte)i]);
                queue.Add([3, (byte)w]);
            }
        })).ToArray();
        var reader = Task.Run(async () =>
        {
            var keys = 0;
            while (await queue.TakeAsync(CancellationToken.None) is { } message)
            {
                keys += message[0] == 3 ? 1 : 0;
            }

            return keys;
        });
        await Task.WhenAll(writers);
        queue.Complete();
        Assert.Equal(4000, await reader);
    }
}

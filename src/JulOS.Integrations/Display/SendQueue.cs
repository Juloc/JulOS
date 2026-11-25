namespace JulOS.Integrations.Display;

// What a client sends to its server (RDP or VNC): input, channel data, answers. Callers on any thread put a message in and never
// wait; one writer loop takes them out in order. Two things keep it from growing while the server does not read:
// - A pointer move that is still waiting is overwritten by the next one, so a slow server gets where the pointer is now,
//   not the trail of where it has been. Keys, buttons and everything else are never dropped or merged.
// - Above a limit in bytes nothing more is taken and Overflowed is set; the client then gives the connection up, because a
//   server that lets this much pile up is not reading any more.
public sealed class SendQueue(long limitBytes)
{
    private readonly Lock _gate = new();
    private readonly Queue<byte[]> _messages = new();
    private readonly SemaphoreSlim _ready = new(0);
    // The last message in the queue when it is a pointer move the writer has not taken yet.
    private byte[]? _waitingMove;
    private long _bytes;
    private bool _completed;

    public bool Overflowed { get; private set; }

    public long QueuedBytes
    {
        get
        {
            lock (_gate)
            {
                return _bytes;
            }
        }
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _messages.Count;
            }
        }
    }

    // False when the message was not taken: the queue is completed or full.
    public bool Add(byte[] message) => Put(message, false);

    // A pointer move: takes the place of a move that is still waiting at the end of the queue (same length, same kind of message).
    public bool AddMove(byte[] message) => Put(message, true);

    // Nothing new is taken; what is queued still goes out, then TakeAsync returns null.
    public void Complete()
    {
        lock (_gate)
        {
            if (_completed)
            {
                return;
            }

            _completed = true;
        }

        _ready.Release();
    }

    // The next message, or null once the queue is completed and empty. One reader only.
    public async ValueTask<byte[]?> TakeAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            await _ready.WaitAsync(cancellationToken).ConfigureAwait(false);
            lock (_gate)
            {
                if (_messages.TryDequeue(out var message))
                {
                    _bytes -= message.Length;
                    if (ReferenceEquals(message, _waitingMove))
                    {
                        _waitingMove = null;
                    }

                    return message;
                }

                if (_completed)
                {
                    // Stays signalled, so another call returns null at once too.
                    _ready.Release();
                    return null;
                }
            }
        }
    }

    // True when nothing is waiting: the writer flushes then instead of after every message.
    public bool IsEmpty
    {
        get
        {
            lock (_gate)
            {
                return _messages.Count == 0;
            }
        }
    }

    private bool Put(byte[] message, bool move)
    {
        lock (_gate)
        {
            if (_completed)
            {
                return false;
            }

            if (move && _waitingMove is not null && _waitingMove.Length == message.Length)
            {
                // Overwritten in place: the writer has not taken it, so nobody reads it meanwhile.
                message.CopyTo(_waitingMove, 0);
                return true;
            }

            if (_bytes + message.Length > limitBytes)
            {
                Overflowed = true;
                return false;
            }

            _messages.Enqueue(message);
            _bytes += message.Length;
            _waitingMove = move ? message : null;
        }

        _ready.Release();
        return true;
    }
}

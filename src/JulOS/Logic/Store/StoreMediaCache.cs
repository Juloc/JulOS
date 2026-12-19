using System.Security.Cryptography;

namespace JulOS.Store;

/// <summary>
/// A small cache of the images the store has fetched from the docker app's door, in memory only (nothing is written anywhere): one entry per app and image, with the ETag the docker app gave (so the next fetch asks <c>If-None-Match</c> and a 304 serves the copy) and the checked image.
/// Bounded in count and in bytes (the oldest entry goes first), so a docker app with many apps never grows it past <see cref="MaxEntries"/> and <see cref="MaxBytes"/>. The owner alone reaches the route that fills it.
/// </summary>
public sealed class StoreMediaCache
{
    public const int MaxEntries = 64, MaxBytes = 4 * 1024 * 1024;

    private sealed record Entry(string? DockerETag, MediaView View, long Seq);

    private readonly object _lock = new();
    private readonly Dictionary<string, Entry> _items = [];
    private long _seq, _bytes;

    /// <summary>The key of one image: the app, and <c>icon</c> or <c>s&lt;n&gt;</c> for a screenshot.</summary>
    public static string KeyOf(string app, int? shot) => app + "/" + (shot is { } n ? "s" + n.ToString(System.Globalization.CultureInfo.InvariantCulture) : "icon");

    /// <summary>The ETag JulOS serves an image with: a quoted hash of its bytes, so it is the same for the same image whoever sent it.</summary>
    public static string ETagOf(byte[] bytes) => "\"" + Convert.ToHexStringLower(SHA256.HashData(bytes))[..32] + "\"";

    public (string? DockerETag, MediaView View)? Get(string key)
    {
        lock (_lock) return _items.TryGetValue(key, out var e) ? (e.DockerETag, e.View) : null;
    }

    public void Put(string key, string? dockerETag, MediaView view)
    {
        lock (_lock)
        {
            Drop(key);
            _items[key] = new Entry(dockerETag, view, ++_seq);
            _bytes += view.Bytes.Length;
            while (_items.Count > MaxEntries || _bytes > MaxBytes)
            {
                var oldest = _items.MinBy(i => i.Value.Seq).Key;
                Drop(oldest);
            }
        }
    }

    /// <summary>Forgets an image (the docker app says it is gone). Inside the lock of the caller or alone.</summary>
    public void Drop(string key)
    {
        lock (_lock)
        {
            if (_items.Remove(key, out var e)) _bytes -= e.View.Bytes.Length;
        }
    }

    public int Count { get { lock (_lock) return _items.Count; } }
    public long Bytes { get { lock (_lock) return _bytes; } }
}

using System.Windows.Media.Imaging;

namespace TCFModManager.App.Behaviors;

//
// Decoded pictures kept by URL, most recently used first, up to a budget of decoded pixels. Only
// touched from the UI thread.
//
internal sealed class BitmapLru(long budget)
{
    private readonly Dictionary<string, LinkedListNode<(string Url, BitmapSource Bitmap, long Cost)>> _byUrl = new(StringComparer.Ordinal);
    private readonly LinkedList<(string Url, BitmapSource Bitmap, long Cost)> _byUse = new();

    public long Held { get; private set; }

    public int Count => _byUrl.Count;

    public BitmapSource? Find(string url)
    {
        if (!_byUrl.TryGetValue(url, out var node)) return null;

        _byUse.Remove(node);
        _byUse.AddFirst(node);
        return node.Value.Bitmap;
    }

    public void Add(string url, BitmapSource bitmap)
    {
        var cost = ImageSupport.CostOf(bitmap);
        if (cost > budget) return;

        if (_byUrl.TryGetValue(url, out var old))
        {
            _byUse.Remove(old);
            Held -= old.Value.Cost;
        }

        _byUrl[url] = _byUse.AddFirst((url, bitmap, cost));
        Held += cost;

        while (Held > budget && _byUse.Last is { } last)
        {
            _byUse.RemoveLast();
            _byUrl.Remove(last.Value.Url);
            Held -= last.Value.Cost;
        }
    }

    public void Clear()
    {
        _byUrl.Clear();
        _byUse.Clear();
        Held = 0;
    }
}

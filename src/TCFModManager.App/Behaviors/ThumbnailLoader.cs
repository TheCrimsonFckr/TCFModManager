using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

using TCFModManager.Core.Services;

namespace TCFModManager.App.Behaviors;

// 
// Attached behavior for loading remote thumbnail images onto an &lt;Image&gt; with bounded
// concurrency and an in-memory cache.
// 
public static class ThumbnailLoader
{
    // Caps concurrent thumbnail downloads.
    private static readonly SemaphoreSlim Gate = new(6, 6);

    // Decode resolution for thumbnails, which are only ever shown small.
    private const int DecodePixelWidth = 128;

    // Decode resolution for LargeSource - the hover preview's picture (OPEN-12 A6), 360 wide on screen.
    private const int LargeDecodePixelWidth = 720;

    private static readonly BitmapLru Small = new(48L * 1024 * 1024);

    private static readonly BitmapLru Large = new(32L * 1024 * 1024);

    // files.sp-mod.com serves images only to requests carrying a Referer from sp-mod.com itself;
    // anything else gets a 403.
    private static readonly Uri Referrer = new("https://sp-mod.com/");

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"TCFModManager/{AppVersion.Current}");
        http.DefaultRequestHeaders.Referrer = Referrer;
        return http;
    }

    public static readonly DependencyProperty SourceProperty = DependencyProperty.RegisterAttached(
        "Source", typeof(string), typeof(ThumbnailLoader), new PropertyMetadata(null, OnSourceChanged));

    public static void SetSource(DependencyObject element, string? value) => element.SetValue(SourceProperty, value);

    public static string? GetSource(DependencyObject element) => (string?)element.GetValue(SourceProperty);

    // The same picture decoded big enough to be shown large, cached apart from the small one.
    public static readonly DependencyProperty LargeSourceProperty = DependencyProperty.RegisterAttached(
        "LargeSource", typeof(string), typeof(ThumbnailLoader), new PropertyMetadata(null, OnLargeSourceChanged));

    public static void SetLargeSource(DependencyObject element, string? value) => element.SetValue(LargeSourceProperty, value);

    public static string? GetLargeSource(DependencyObject element) => (string?)element.GetValue(LargeSourceProperty);

    private static void OnSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        Begin(d, e.NewValue as string, SourceProperty, DecodePixelWidth);

    private static void OnLargeSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        Begin(d, e.NewValue as string, LargeSourceProperty, LargeDecodePixelWidth);

    private static void Begin(DependencyObject d, string? url, DependencyProperty property, int width)
    {
        if (d is not Image image) return;

        image.Source = null;
        if (string.IsNullOrWhiteSpace(url)) return;

        if (CacheFor(width).Find(url) is { } cached)
        {
            image.Source = cached;
            return;
        }

        AppLog.Debug("Thumbnails", $"ThumbnailLoader: queuing {url}");
        _ = LoadAsync(image, url, property, width);
    }

    private static BitmapLru CacheFor(int width) => width == DecodePixelWidth ? Small : Large;

    public static (int Small, long SmallBytes, int Large, long LargeBytes) Held() =>
        (Small.Count, Small.Held, Large.Count, Large.Held);

    public static void Clear()
    {
        Small.Clear();
        Large.Clear();
    }

    private static async Task LoadAsync(Image image, string url, DependencyProperty property, int width)
    {
        var cache = CacheFor(width);
        var sw = Stopwatch.StartNew();
        await Gate.WaitAsync();
        AppLog.Debug("Thumbnails", $"ThumbnailLoader: gate acquired after {sw.ElapsedMilliseconds}ms for {url}");
        try
        {
            // Re-check the cache in case another card loaded this URL while waiting on the gate.
            if (cache.Find(url) is { } cached)
            {
                if (image.GetValue(property) as string == url) image.Source = cached;
                return;
            }

            byte[] bytes;
            try
            {
                bytes = await PictureDiskCache.GetAsync(url, () => Http.GetByteArrayAsync(url));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UriFormatException or InvalidOperationException)
            {
                AppLog.Debug("Thumbnails", $"ThumbnailLoader: {url} failed after {sw.ElapsedMilliseconds}ms - {ex.Message}");
                return;
            }

            var fetched = sw.ElapsedMilliseconds;
            var bitmap = await DecodeThread.Run(() => Decode(bytes, width));
            if (bitmap is null)
            {
                PictureDiskCache.Forget(url);
                AppLog.Debug("Thumbnails", $"ThumbnailLoader: {url} could not be decoded");
                return;
            }

            AppLog.Debug("Thumbnails", $"ThumbnailLoader: loaded {bytes.Length} bytes in {fetched}ms, decoded in {sw.ElapsedMilliseconds - fetched}ms for {url}");

            cache.Add(url, bitmap);
            if (image.GetValue(property) as string == url) image.Source = bitmap;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static BitmapSource? Decode(byte[] bytes, int width)
    {
        try
        {
            var bitmap = new BitmapImage();
            using (var stream = new MemoryStream(bytes))
            {
                bitmap.BeginInit();
                bitmap.DecodePixelWidth = width;
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
            }

            return ImageSupport.Detached(bitmap);
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or IOException or OverflowException or FileFormatException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }
}

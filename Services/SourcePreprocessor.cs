using System.Net;
using System.Net.Sockets;
using ImageMagick;

namespace ShopifyCrm.Services;

// Source bytes remain private artifacts. Redirects/cookies and private-network destinations are forbidden.
public static class SourcePreprocessor
{
    public sealed record Result(byte[] Png, decimal? Aspect, string Backing);
    public static string DataUri(byte[] png) => "data:image/png;base64," + Convert.ToBase64String(png);
    public static bool PublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return false;
        var b = address.GetAddressBytes();
        if (b.Length == 16) return (b[0] & 0xe0) == 0x20; // Global unicast only; reject local/link-local/multicast.
        return b[0] != 0 && b[0] != 10 && b[0] != 127 && b[0] < 224 &&
            !(b[0] == 169 && b[1] == 254) && !(b[0] == 172 && b[1] is >= 16 and <= 31) &&
            !(b[0] == 192 && b[1] == 168) && !(b[0] == 100 && b[1] is >= 64 and <= 127) &&
            !(b[0] == 198 && b[1] is 18 or 19);
    }
    public static async Task<Result> LoadAsync(string url, CancellationToken ct)
        => Prepare(await DownloadPublicAsync(url, ct));

    internal static void RequirePublicAddresses(IPAddress[] addresses)
    {
        if (addresses.Length == 0 || addresses.Any(x => !PublicAddress(x)))
            throw new MockupDiagnosticException("source-download", "source", "non_public_address");
    }

    internal static async Task<byte[]> DownloadPublicAsync(string url, CancellationToken ct)
    {
        if (!MockupPolicy.SafeUrl(url) || new Uri(url).Port != 443) throw new MockupDiagnosticException("source-download", "source", "unsafe_url");
        using var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
            ConnectCallback = async (context, token) =>
            {
                var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, token);
                RequirePublicAddresses(addresses);
                var socket = new Socket(addresses[0].AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(addresses[0], context.DnsEndPoint.Port), token);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch { socket.Dispose(); throw; }
            }
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        return await DownloadAsync(http, url, TimeSpan.FromSeconds(30), ct);
    }
    internal static async Task<byte[]> DownloadAsync(HttpClient http, string url, TimeSpan timeout, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        var token = deadline.Token;
        HttpResponseMessage received;
        try { received = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token); }
        catch (HttpRequestException e) when (e.InnerException is MockupDiagnosticException)
        { throw (MockupDiagnosticException)e.InnerException; }
        using var response = received;
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > SourceConverter.MaxInputBytes) throw new MockupDiagnosticException("source-download", "source", "byte_limit");
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var bytes = new MemoryStream();
        var buffer = new byte[81920];
        int count;
        while ((count = await stream.ReadAsync(buffer, token)) != 0)
        {
            if (bytes.Length + count > SourceConverter.MaxInputBytes) throw new MockupDiagnosticException("source-download", "source", "byte_limit");
            bytes.Write(buffer, 0, count);
        }
        return bytes.ToArray();
    }
    public static Result Prepare(byte[] bytes, string? expectedFormat = null)
    {
        if (bytes.Length == 0) throw new MockupDiagnosticException("source-prepare", "source", "empty_bytes");
        if (bytes.Length > SourceConverter.MaxInputBytes) throw new MockupDiagnosticException("source-prepare", "source", "byte_limit");
        var format = SourceConverter.Sniff(bytes, null);
        if (!SourceImageFormats.Supported(format))
            throw new MockupDiagnosticException("source-prepare", "source", "unsupported_raster");
        if (expectedFormat != null && expectedFormat != format)
            throw new MockupDiagnosticException("source-prepare", "source", "source_format_mismatch");
        if (format == "svg")
        {
            try { bytes = SourceImageFormats.PrepareSvg(bytes); }
            catch (Exception ex) when (ex is System.Xml.XmlException or InvalidDataException)
            { throw new MockupDiagnosticException("source-prepare", "source", "unsafe_svg", ex); }
        }
        try
        {
            var settings = new MagickReadSettings { Format = SourceImageFormats.Codec(format), FrameIndex = 0, FrameCount = 1 };
            using var info = new MagickImage();
            info.Ping(bytes, settings);
            if (info.Width < 32 || info.Height < 32 || (long)info.Width * info.Height > 40_000_000)
                throw new MockupDiagnosticException("source-prepare", "source", "dimensions");
            using var decoded = new MagickImage(bytes, settings);
            if (decoded.Width < 32 || decoded.Height < 32 || (long)decoded.Width * decoded.Height > 40_000_000)
                throw new MockupDiagnosticException("source-prepare", "source", "dimensions");
            decoded.AutoOrient();
            using var image = new MagickImage(MagickColors.White, decoded.Width, decoded.Height);
            image.Composite(decoded, CompositeOperator.Over);
            image.AutoOrient();
            image.BackgroundColor = MagickColors.White;
            image.ColorSpace = ColorSpace.sRGB;
            // Crop only exact white surrounding space, never pale or dark pixels that may be artwork.
            image.Depth = 8;
            var originalWidth = image.Width; var originalHeight = image.Height;
            var originalRgb = image.ToByteArray(MagickFormat.Rgb);
            bool White(int x, int y)
            {
                var offset = (y * (int)originalWidth + x) * 3;
                return originalRgb[offset] == 255 && originalRgb[offset + 1] == 255 && originalRgb[offset + 2] == 255;
            }
            var lightSurround = Enumerable.Range(0, (int)originalWidth).All(x => White(x, 0) && White(x, (int)originalHeight - 1)) &&
                Enumerable.Range(0, (int)originalHeight).All(y => White(0, y) && White((int)originalWidth - 1, y));
            // Exact background only: near-white pixels can be genuine artwork, not disposable margins.
            image.ColorFuzz = new Percentage(0);
            if (lightSurround) image.Trim();
            // Four dark corners also describe a hollow page frame. Require opaque dark interior coverage.
            var rgb = image.ToByteArray(MagickFormat.Rgb);
            bool Dark(int x, int y)
            {
                var offset = (y * (int)image.Width + x) * 3;
                return rgb[offset] < 28 && rgb[offset + 1] < 28 && rgb[offset + 2] < 28;
            }
            long dark = 0, foreground = 0;
            for (var i = 0; i < rgb.Length; i += 3)
            {
                if (rgb[i] < 28 && rgb[i + 1] < 28 && rgb[i + 2] < 28) dark++;
                if (rgb[i] < 240 || rgb[i + 1] < 240 || rgb[i + 2] < 240) foreground++;
            }
            var area = (long)image.Width * image.Height;
            var bounded = lightSurround && image.Width + 4 < originalWidth && image.Height + 4 < originalHeight;
            var blackPanel = bounded && dark >= area * 0.7m &&
                Enumerable.Range(0, (int)image.Width).All(x => Dark(x, 0) && Dark(x, (int)image.Height - 1)) &&
                Enumerable.Range(0, (int)image.Height).All(y => Dark(0, y) && Dark((int)image.Width - 1, y));
            if (image.Width < 16 || image.Height < 16) throw new MockupDiagnosticException("source-prepare", "source", "design_too_small");
            // ponytail: no sheet/annotation segmentation. Sparse/frame/noisy bounds are not proven design geometry.
            decimal? aspect = bounded && foreground >= area * 0.9m ? (decimal)image.Height / image.Width : null;
            if (aspect <= 0.05m || aspect >= 20m) aspect = null;
            if (Math.Max(image.Width, image.Height) > 2048) image.Resize(new MagickGeometry(2048, 2048));
            image.Strip(); image.Format = MagickFormat.Png;
            // ponytail: only separately bounded rectangular black panels are proven locally; irregular/ambiguous panels default clear.
            return new(image.ToByteArray(), aspect, blackPanel ? "black" : "clear");
        }
        catch (MagickException e) { throw new MockupDiagnosticException("source-prepare", "source", "decode_failed", e); }
    }
}

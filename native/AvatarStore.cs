using System.Collections.Concurrent;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using SkiaSharp;

namespace HereSprint;

internal sealed class AvatarStore(string dataRoot)
{
    private const int MaxInput = 5 * 1024 * 1024;
    private readonly string _root = Path.Combine(dataRoot, "avatars");
    private readonly ConcurrentDictionary<string, byte[]> _uploads = new();
    private static readonly HttpClient Images = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseProxy = false, UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(4), ConnectCallback = ConnectPublicAsync
    }) { Timeout = TimeSpan.FromSeconds(8) };

    public object Stage(string path)
    {
        using var input = File.OpenRead(path);
        if (input.Length > MaxInput) throw new UserError("Choose an image under 5 MB.");
        var png = Normalize(input);
        if (_uploads.Count >= 16) _uploads.Clear();
        string key = Guid.NewGuid().ToString("N");
        _uploads[key] = png;
        return new { key, image = Preview(png) };
    }

    public async Task<Preset> ApplyAsync(Preset profile, Preset? previous, string operation, string? upload, CancellationToken cancel)
    {
        if (operation.Length == 0) return profile with { AvatarKey = previous?.AvatarKey, AvatarUrl = previous?.AvatarUrl };
        if (operation == "remove") return profile with { AvatarKey = null, AvatarUrl = null };
        string? url = null;
        byte[] png;
        if (operation == "upload")
        {
            if (upload is null || !_uploads.TryRemove(upload, out var bytes)) throw new UserError("Choose the profile image again.");
            png = bytes;
        }
        else if (operation == "link")
        {
            url = PublicUrl(profile.AvatarUrl).AbsoluteUri;
            try { png = await DownloadAsync(url, cancel); }
            catch (Exception error) when (!cancel.IsCancellationRequested && error is HttpRequestException or IOException or OperationCanceledException)
            {
                throw new UserError("That image could not be downloaded. Try another public HTTPS image link.");
            }
        }
        else throw new UserError("Choose an image or enter an image link.");
        string key = Guid.NewGuid().ToString("N");
        Save(key, png);
        return profile with { AvatarKey = key, AvatarUrl = url };
    }

    public async Task<string?> ReadAsync(Preset profile, CancellationToken cancel)
    {
        if (profile.AvatarKey is not { } key) return null;
        if (profile.AvatarUrl is { } url)
        {
            try
            {
                var png = await DownloadAsync(url, cancel);
                try { if (File.Exists(FilePath(key))) Save(key, png); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException) { }
                return Preview(png);
            }
            catch (Exception error) when (!cancel.IsCancellationRequested &&
                error is UserError or HttpRequestException or IOException or OperationCanceledException) { }
        }
        try
        {
            string path = FilePath(key);
            if (!File.Exists(path) || new FileInfo(path).Length > MaxInput) return null;
            var bytes = await File.ReadAllBytesAsync(path, cancel);
            if (AppLock.IsSealed(bytes))
                bytes = (AppLock.ForRoot(dataRoot) ?? throw new UserError("Unlock HereSprint to read this picture."))
                    .Unprotect(bytes, "avatar/" + Path.GetFileName(path));
            var png = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
            return Preview(png);
        }
        catch (Exception error) when (error is CryptographicException or IOException or UnauthorizedAccessException) { return null; }
    }

    public void Remove(string? key)
    {
        if (key is null) return;
        try { File.Delete(FilePath(key)); }
        catch (Exception error) when (error is UserError or IOException or UnauthorizedAccessException) { }
    }

    private string FilePath(string key) => Guid.TryParseExact(key, "N", out var id)
        ? Path.Combine(_root, id.ToString("N") + ".image")
        : throw new UserError("This profile image is invalid.");

    private void Save(string key, byte[] png)
    {
        Directory.CreateDirectory(_root);
        string path = FilePath(key);
        string staged = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            byte[] protectedImage = ProtectedData.Protect(png, null, DataProtectionScope.CurrentUser);
            if (AppLock.ForRoot(dataRoot) is { Enabled: true } privacy)
                protectedImage = privacy.Protect(protectedImage, "avatar/" + Path.GetFileName(path));
            File.WriteAllBytes(staged, protectedImage);
            File.Move(staged, path, overwrite: true);
        }
        finally { File.Delete(staged); }
    }

    private static string Preview(byte[] png) => "data:image/png;base64," + Convert.ToBase64String(png);

    private static async Task<byte[]> DownloadAsync(string url, CancellationToken cancel)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        cancel = deadline.Token;
        var uri = PublicUrl(url);
        for (int redirects = 0; redirects <= 4; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.UserAgent.ParseAdd("HereSprint/Avatar");
            using var response = await Images.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } next)
            {
                uri = PublicUrl(new Uri(uri, next).AbsoluteUri);
                continue;
            }
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > MaxInput) throw new UserError("Choose an image under 5 MB.");
            await using var body = await response.Content.ReadAsStreamAsync(cancel);
            using var output = new MemoryStream();
            byte[] buffer = new byte[16384];
            int count;
            while ((count = await body.ReadAsync(buffer, cancel)) > 0)
            {
                if (output.Length + count > MaxInput) throw new UserError("Choose an image under 5 MB.");
                output.Write(buffer, 0, count);
            }
            output.Position = 0;
            return Normalize(output);
        }
        throw new UserError("That image link had too many redirects.");
    }

    private static Uri PublicUrl(string? text) => text?.Length <= 2048 &&
        Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.IsDefaultPort && uri.UserInfo.Length == 0 && !uri.IsLoopback
        ? uri : throw new UserError("Enter a public HTTPS link to an image.");

    private static async ValueTask<Stream> ConnectPublicAsync(SocketsHttpConnectionContext context, CancellationToken cancel)
    {
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancel);
        foreach (var address in addresses.Where(IsPublic))
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(address, context.DnsEndPoint.Port, cancel);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException) { socket.Dispose(); }
            catch { socket.Dispose(); throw; }
        }
        throw new HttpRequestException("No public address was available for the image.");
    }

    internal static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        byte[] ip = address.GetAddressBytes();
        if (ip.Length == 16) return (ip[0] & 0xe0) == 0x20 && !(ip[0] == 0x20 && ip[1] == 0x02);
        return ip[0] is > 0 and < 224 and not (10 or 127) &&
            !(ip[0] == 169 && ip[1] == 254) && !(ip[0] == 172 && ip[1] is >= 16 and <= 31) &&
            !(ip[0] == 192 && ip[1] is 0 or 168) && !(ip[0] == 198 && ip[1] is 18 or 19) &&
            !(ip[0] == 100 && ip[1] is >= 64 and <= 127);
    }

    private static byte[] Normalize(Stream source)
    {
        Span<byte> header = stackalloc byte[12];
        int read = source.ReadAtLeast(header, header.Length, false);
        source.Position = 0;
        if (read == 12 && header[..4].SequenceEqual("RIFF"u8) && header[8..].SequenceEqual("WEBP"u8))
        {
            using var codec = SKCodec.Create(source);
            if (codec is null || codec.Info.Width is <= 0 or > 4096 || codec.Info.Height is <= 0 or > 4096)
                throw new UserError("Choose a valid WebP image up to 4,096 pixels on each side.");
            using var bitmap = SKBitmap.Decode(codec);
            if (bitmap is null) throw new UserError("That WebP image could not be decoded.");
            using var webp = SKImage.FromBitmap(bitmap);
            using var png = webp.Encode(SKEncodedImageFormat.Png, 100);
            using var decoded = png.AsStream();
            return Normalize(decoded);
        }
        try
        {
            using var image = Image.FromStream(source, useEmbeddedColorManagement: false, validateImageData: true);
            if (image.RawFormat.Guid != ImageFormat.Png.Guid && image.RawFormat.Guid != ImageFormat.Jpeg.Guid &&
                image.RawFormat.Guid != ImageFormat.Gif.Guid && image.RawFormat.Guid != ImageFormat.Bmp.Guid)
                throw new UserError("Use a WebP, PNG, JPEG, GIF, or BMP profile picture.");
            if (image.Width > 4096 || image.Height > 4096) throw new UserError("Choose an image up to 4,096 pixels on each side.");
            int side = Math.Min(image.Width, image.Height);
            using var avatar = new Bitmap(256, 256);
            using (var graphics = Graphics.FromImage(avatar))
            {
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.DrawImage(image, new Rectangle(0, 0, 256, 256),
                    new Rectangle((image.Width - side) / 2, (image.Height - side) / 2, side, side), GraphicsUnit.Pixel);
            }
            using var output = new MemoryStream();
            avatar.Save(output, ImageFormat.Png);
            return output.ToArray();
        }
        catch (Exception error) when (error is ArgumentException or System.Runtime.InteropServices.ExternalException or OutOfMemoryException)
        {
            throw new UserError("That file could not be opened as an image.");
        }
    }
}

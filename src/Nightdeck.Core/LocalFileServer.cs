using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Nightdeck.Core;

/// <summary>Serves one local audio file over HTTP so the BluOS player can fetch it with /Play?url=.</summary>
public sealed class LocalFileServer : IDisposable
{
    public static readonly LocalFileServer Shared = new();

    readonly object _lock = new();
    TcpListener? _listener;
    CancellationTokenSource? _acceptCts;
    string? _filePath;
    string _token = "";
    string _address = "";
    int _port;

    public readonly record struct ServedFile(string Address, int Port, string Token, string Name)
    {
        /// <summary>Path for the player: GET /Play?url=&lt;this, encoded&gt;</summary>
        public string PlayPath
        {
            get
            {
                string url = $"http://{Address}:{Port}/{Token}/{Uri.EscapeDataString(Name)}";
                return "/Play?url=" + Uri.EscapeDataString(url);
            }
        }
    }

    /// <summary>Serve a file on an address, replacing any previously served file with a new token.</summary>
    public ServedFile Serve(string filePath, string address)
    {
        if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("File path is empty.", nameof(filePath));
        if (string.IsNullOrWhiteSpace(address)) throw new ArgumentException("Address is empty.", nameof(address));

        lock (_lock)
        {
            string token = Guid.NewGuid().ToString("N");
            string name = Path.GetFileName(filePath);
            if (_listener != null && string.Equals(_address, address, StringComparison.OrdinalIgnoreCase))
            {
                _filePath = filePath;
                _token = token;
                return new ServedFile(_address, _port, token, name);
            }

            StopLocked();

            var ip = IPAddress.Parse(address);
            var listener = new TcpListener(ip, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var cts = new CancellationTokenSource();

            _listener = listener;
            _acceptCts = cts;
            _filePath = filePath;
            _token = token;
            _address = address;
            _port = port;

            _ = Task.Run(() => AcceptLoopAsync(listener, cts.Token));
            return new ServedFile(address, port, token, name);
        }
    }

    public void Stop()
    {
        lock (_lock) StopLocked();
    }

    public void Dispose() => Stop();

    void StopLocked()
    {
        try { _acceptCts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        try { _acceptCts?.Dispose(); } catch { }
        _listener = null;
        _acceptCts = null;
        _filePath = null;
        _token = "";
        _address = "";
        _port = 0;
    }

    async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { if (ct.IsCancellationRequested) break; continue; }
            catch { continue; }

            _ = Task.Run(() => HandleClientAsync(client, ct));
        }
    }

    async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                using var stream = client.GetStream();
                string? head = await ReadHeaderAsync(stream, ct).ConfigureAwait(false);
                if (head == null) return;
                await RespondAsync(stream, head, ct).ConfigureAwait(false);
            }
            catch { /* client closed or timed out */ }
        }
    }

    static async Task<string?> ReadHeaderAsync(NetworkStream stream, CancellationToken ct)
    {
        var buf = new byte[16_384];
        using var ms = new MemoryStream();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));

        while (ms.Length < 65_536)
        {
            int n = await stream.ReadAsync(buf, timeout.Token).ConfigureAwait(false);
            if (n <= 0) return null;
            ms.Write(buf, 0, n);
            var span = ms.GetBuffer().AsSpan(0, (int)ms.Length);
            int idx = span.IndexOf("\r\n\r\n"u8);
            if (idx >= 0)
                return Encoding.UTF8.GetString(ms.GetBuffer(), 0, idx);
        }
        return null;
    }

    async Task RespondAsync(NetworkStream stream, string head, CancellationToken ct)
    {
        string[] lines = head.Split("\r\n");
        string[] parts = (lines.Length > 0 ? lines[0] : "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string method = parts.Length >= 1 ? parts[0] : "";
        string rawPath = parts.Length >= 2 ? parts[1] : "";
        string path;
        try { path = Uri.UnescapeDataString(rawPath); }
        catch { path = ""; }

        string trimmedPath = path.TrimStart('/');
        int slash = trimmedPath.IndexOf('/');
        string reqToken = slash > 0 ? trimmedPath[..slash] : "";

        string? file;
        string expectedToken;
        lock (_lock)
        {
            file = _filePath;
            expectedToken = _token;
        }

        if (parts.Length < 3 || (method != "GET" && method != "HEAD") || slash <= 0
            || expectedToken.Length == 0 || !string.Equals(reqToken, expectedToken, StringComparison.Ordinal)
            || string.IsNullOrEmpty(file) || !File.Exists(file))
        {
            await SendTextAsync(stream, "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", ct).ConfigureAwait(false);
            return;
        }

        long size;
        try { size = new FileInfo(file).Length; }
        catch
        {
            await SendTextAsync(stream, "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", ct).ConfigureAwait(false);
            return;
        }

        // A WAV with chunks after data (such as C2PA) is served cut off after data.
        long? trimmed = WavEnd(file, size);
        if (trimmed.HasValue) size = trimmed.Value;

        long start = 0;
        long end = size - 1;
        bool partial = false;

        for (int i = 1; i < lines.Length; i++)
        {
            if (!lines[i].StartsWith("range:", StringComparison.OrdinalIgnoreCase)) continue;
            int eq = lines[i].IndexOf("bytes=", StringComparison.OrdinalIgnoreCase);
            if (eq < 0) break;
            string spec = lines[i][(eq + 6)..].Trim();
            int comma = spec.IndexOf(',');
            if (comma >= 0) spec = spec[..comma].Trim();
            int dash = spec.IndexOf('-');
            if (dash >= 0)
            {
                string left = spec[..dash].Trim();
                string right = spec[(dash + 1)..].Trim();
                bool hasFirst = long.TryParse(left, NumberStyles.None, CultureInfo.InvariantCulture, out long first);
                bool hasLast = long.TryParse(right, NumberStyles.None, CultureInfo.InvariantCulture, out long last);
                if (hasFirst)
                {
                    start = first;
                    if (hasLast) end = Math.Min(last, size - 1);
                    partial = true;
                }
                else if (hasLast)
                {
                    start = Math.Max(size - last, 0);
                    partial = true;
                }
            }
            break;
        }

        if (size <= 0 || start < 0 || start > end || start >= size)
        {
            await SendTextAsync(stream,
                $"HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */{size}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n",
                ct).ConfigureAwait(false);
            return;
        }

        long length = end - start + 1;
        string header = partial
            ? $"HTTP/1.1 206 Partial Content\r\nContent-Range: bytes {start}-{end}/{size}\r\n"
            : "HTTP/1.1 200 OK\r\n";
        header += $"Content-Type: {ContentType(file)}\r\nAccept-Ranges: bytes\r\nContent-Length: {length}\r\nConnection: close\r\n\r\n";

        await SendTextAsync(stream, header, ct).ConfigureAwait(false);
        if (method != "GET") return;

        uint? riffSize = trimmed.HasValue ? (uint)(trimmed.Value - 8) : null;
        await using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65_536, useAsync: true);
        fs.Seek(start, SeekOrigin.Begin);

        byte[] buffer = new byte[262_144];
        long offset = start;
        long remaining = length;
        while (remaining > 0)
        {
            int toRead = (int)Math.Min(remaining, buffer.Length);
            int read = await fs.ReadAsync(buffer.AsMemory(0, toRead), ct).ConfigureAwait(false);
            if (read <= 0) break;

            // The RIFF size counts only the bytes that are served.
            if (riffSize.HasValue)
            {
                long lo = Math.Max(offset, 4);
                long hi = Math.Min(offset + read, 8);
                for (long pos = lo; pos < hi; pos++)
                    buffer[pos - offset] = (byte)((riffSize.Value >> (int)(8 * (pos - 4))) & 0xFF);
            }

            await stream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            offset += read;
            remaining -= read;
        }
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    static Task SendTextAsync(NetworkStream stream, string text, CancellationToken ct)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(text);
        return stream.WriteAsync(bytes, ct).AsTask();
    }

    /// <summary>End of the data chunk when a RIFF/WAVE file has more chunks after it, else null.</summary>
    public static long? WavEnd(string filePath, long size)
    {
        if (size < 44) return null;
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            byte[] head = new byte[12];
            if (!ReadExact(fs, 0, head)) return null;
            if (head[0] != 'R' || head[1] != 'I' || head[2] != 'F' || head[3] != 'F'
                || head[8] != 'W' || head[9] != 'A' || head[10] != 'V' || head[11] != 'E')
                return null;
            if (Le32(head, 4) == uint.MaxValue) return null;

            byte[] chunk = new byte[8];
            long offset = 12;
            while (offset + 8 <= size)
            {
                if (!ReadExact(fs, offset, chunk)) return null;
                uint length = Le32(chunk, 4);
                if (length == uint.MaxValue) return null;
                long dataStart = offset + 8;
                if (chunk[0] == 'd' && chunk[1] == 'a' && chunk[2] == 't' && chunk[3] == 'a')
                {
                    long end = Math.Min(size, dataStart + length);
                    return end < size && end >= 44 ? end : null;
                }
                offset = dataStart + length + (length & 1);
            }
            return null;
        }
        catch { return null; }
    }

    static bool ReadExact(FileStream fs, long offset, byte[] buffer)
    {
        fs.Seek(offset, SeekOrigin.Begin);
        int total = 0;
        while (total < buffer.Length)
        {
            int n = fs.Read(buffer, total, buffer.Length - total);
            if (n <= 0) return false;
            total += n;
        }
        return true;
    }

    static uint Le32(byte[] b, int i)
        => (uint)b[i] | ((uint)b[i + 1] << 8) | ((uint)b[i + 2] << 16) | ((uint)b[i + 3] << 24);

    public static string ContentType(string filePath)
    {
        return Path.GetExtension(filePath).ToLowerInvariant() switch
        {
            ".mp3" => "audio/mpeg",
            ".flac" => "audio/flac",
            ".m4a" or ".alac" or ".mp4" => "audio/mp4",
            ".aac" => "audio/aac",
            ".wav" => "audio/wav",
            ".aif" or ".aiff" or ".aifc" => "audio/aiff",
            ".ogg" or ".oga" => "audio/ogg",
            _ => "application/octet-stream",
        };
    }
}

public static class LocalAddress
{
    /// <summary>This machine's IPv4 address on the interface that routes to the host.</summary>
    public static string? Reaching(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return null;
        try
        {
            IPAddress? target = null;
            if (IPAddress.TryParse(host.Trim(), out var parsed) && parsed.AddressFamily == AddressFamily.InterNetwork)
                target = parsed;
            else
            {
                foreach (var addr in Dns.GetHostAddresses(host.Trim()))
                    if (addr.AddressFamily == AddressFamily.InterNetwork) { target = addr; break; }
            }
            if (target == null) return null;
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(target, 9);
            if (socket.LocalEndPoint is IPEndPoint ep)
                return ep.Address.ToString();
            return null;
        }
        catch { return null; }
    }
}

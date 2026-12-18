using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using Nightdeck.Core;

namespace Nightdeck.Tests;

static class LocalFileTests
{
    public static void Run()
    {
        TestServeAndRanges();
        TestTokenRotationAnd404();
        TestWavTrailingChunkStripping();
        TestWavWithoutTrailingChunks();
        TestContentTypesAndPlayPath();
    }

    static string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "nightdeck-localtest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    static byte[] BuildWav(byte[] pcmData, byte[]? trailingChunkId = null, byte[]? trailingPayload = null)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);

        int fmtSize = 16;
        int dataPad = (pcmData.Length & 1) == 1 ? 1 : 0;
        int trailingTotal = 0;
        if (trailingChunkId != null && trailingPayload != null)
            trailingTotal = 8 + trailingPayload.Length + (trailingPayload.Length & 1);

        uint riffSize = (uint)(4 + (8 + fmtSize) + (8 + pcmData.Length + dataPad) + trailingTotal);
        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(riffSize);
        bw.Write(Encoding.ASCII.GetBytes("WAVE"));

        bw.Write(Encoding.ASCII.GetBytes("fmt "));
        bw.Write((uint)fmtSize);
        bw.Write((ushort)1); // PCM
        bw.Write((ushort)2); // channels
        bw.Write((uint)44100);
        bw.Write((uint)(44100 * 4));
        bw.Write((ushort)4);
        bw.Write((ushort)16);

        bw.Write(Encoding.ASCII.GetBytes("data"));
        bw.Write((uint)pcmData.Length);
        bw.Write(pcmData);
        if (dataPad == 1) bw.Write((byte)0);

        if (trailingChunkId != null && trailingPayload != null)
        {
            bw.Write(trailingChunkId);
            bw.Write((uint)trailingPayload.Length);
            bw.Write(trailingPayload);
            if ((trailingPayload.Length & 1) == 1) bw.Write((byte)0);
        }

        bw.Flush();
        return ms.ToArray();
    }

    static void TestServeAndRanges()
    {
        string dir = TempDir();
        try
        {
            string file = Path.Combine(dir, "sample track.flac");
            byte[] payload = new byte[1024];
            for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i & 0xFF);
            File.WriteAllBytes(file, payload);

            using var server = new LocalFileServer();
            var served = server.Serve(file, "127.0.0.1");
            string url = $"http://{served.Address}:{served.Port}/{served.Token}/{Uri.EscapeDataString(served.Name)}";

            using var http = new HttpClient();

            // Full GET
            using (var resp = http.GetAsync(url).GetAwaiter().GetResult())
            {
                TestHarness.Equal(resp.StatusCode, HttpStatusCode.OK, "local server full GET 200");
                TestHarness.Equal(resp.Content.Headers.ContentType?.MediaType, "audio/flac", "local server content type");
                TestHarness.Check(resp.Headers.AcceptRanges.Contains("bytes"), "local server accept-ranges");
                byte[] body = resp.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                TestHarness.Check(body.SequenceEqual(payload), "local server full body matches");
            }

            // HEAD
            using (var req = new HttpRequestMessage(HttpMethod.Head, url))
            using (var resp = http.SendAsync(req).GetAwaiter().GetResult())
            {
                TestHarness.Equal(resp.StatusCode, HttpStatusCode.OK, "local server HEAD 200");
                TestHarness.Equal(resp.Content.Headers.ContentLength, 1024L, "local server HEAD content-length");
                byte[] body = resp.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                TestHarness.Equal(body.Length, 0, "local server HEAD empty body");
            }

            // Range start-end
            using (var req = new HttpRequestMessage(HttpMethod.Get, url))
            {
                req.Headers.Range = new RangeHeaderValue(10, 29);
                using var resp = http.SendAsync(req).GetAwaiter().GetResult();
                TestHarness.Equal(resp.StatusCode, HttpStatusCode.PartialContent, "local server range 206");
                TestHarness.Equal(resp.Content.Headers.ContentRange?.ToString(), "bytes 10-29/1024", "local server content-range");
                byte[] body = resp.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                TestHarness.Check(body.SequenceEqual(payload[10..30]), "local server range slice matches");
            }

            // Suffix range -16
            using (var req = new HttpRequestMessage(HttpMethod.Get, url))
            {
                req.Headers.Range = new RangeHeaderValue(null, 16);
                using var resp = http.SendAsync(req).GetAwaiter().GetResult();
                TestHarness.Equal(resp.StatusCode, HttpStatusCode.PartialContent, "local server suffix range 206");
                byte[] body = resp.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                TestHarness.Check(body.SequenceEqual(payload[^16..]), "local server suffix slice matches");
            }

            // Invalid range -> 416
            using (var req = new HttpRequestMessage(HttpMethod.Get, url))
            {
                req.Headers.Range = new RangeHeaderValue(2000, 3000);
                using var resp = http.SendAsync(req).GetAwaiter().GetResult();
                TestHarness.Equal(resp.StatusCode, HttpStatusCode.RequestedRangeNotSatisfiable, "local server invalid range 416");
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    static void TestTokenRotationAnd404()
    {
        string dir = TempDir();
        try
        {
            string f1 = Path.Combine(dir, "one.mp3");
            string f2 = Path.Combine(dir, "two.mp3");
            File.WriteAllBytes(f1, "FIRST"u8.ToArray());
            File.WriteAllBytes(f2, "SECOND"u8.ToArray());

            using var server = new LocalFileServer();
            var s1 = server.Serve(f1, "127.0.0.1");
            var s2 = server.Serve(f2, "127.0.0.1");
            TestHarness.Equal(s2.Port, s1.Port, "local server reuses port on same address");
            TestHarness.Check(s2.Token != s1.Token, "local server rotates token");

            using var http = new HttpClient();
            using (var oldResp = http.GetAsync($"http://{s1.Address}:{s1.Port}/{s1.Token}/one.mp3").GetAwaiter().GetResult())
                TestHarness.Equal(oldResp.StatusCode, HttpStatusCode.NotFound, "old token returns 404");

            using (var newResp = http.GetAsync($"http://{s2.Address}:{s2.Port}/{s2.Token}/two.mp3").GetAwaiter().GetResult())
            {
                TestHarness.Equal(newResp.StatusCode, HttpStatusCode.OK, "new token returns 200");
                TestHarness.Equal(newResp.Content.ReadAsStringAsync().GetAwaiter().GetResult(), "SECOND", "new token serves second file");
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    static void TestWavTrailingChunkStripping()
    {
        string dir = TempDir();
        try
        {
            string file = Path.Combine(dir, "track.wav");
            byte[] pcm = new byte[128];
            for (int i = 0; i < pcm.Length; i++) pcm[i] = (byte)(i + 1);
            byte[] c2pa = Encoding.ASCII.GetBytes("synthetic-trailing-c2pa-metadata-payload");
            byte[] original = BuildWav(pcm, Encoding.ASCII.GetBytes("c2pa"), c2pa);
            File.WriteAllBytes(file, original);

            int expectedTrimmed = 44 + pcm.Length;
            long? wavEnd = LocalFileServer.WavEnd(file, original.Length);
            TestHarness.Equal(wavEnd, (long?)expectedTrimmed, "WavEnd finds end of data chunk before trailing c2pa");

            using var server = new LocalFileServer();
            var served = server.Serve(file, "127.0.0.1");
            string url = $"http://{served.Address}:{served.Port}/{served.Token}/{Uri.EscapeDataString(served.Name)}";

            using var http = new HttpClient();
            using (var resp = http.GetAsync(url).GetAwaiter().GetResult())
            {
                TestHarness.Equal(resp.StatusCode, HttpStatusCode.OK, "trimmed WAV 200");
                byte[] body = resp.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                TestHarness.Equal(body.Length, expectedTrimmed, "trimmed WAV omits trailing chunk");
                uint riffSize = BitConverter.ToUInt32(body, 4);
                TestHarness.Equal(riffSize, (uint)(expectedTrimmed - 8), "trimmed WAV patches RIFF size");
                TestHarness.Check(body[44..].SequenceEqual(pcm), "trimmed WAV preserves PCM audio");
            }

            // Range overlapping bytes 4..7 still patches RIFF size
            using (var req = new HttpRequestMessage(HttpMethod.Get, url))
            {
                req.Headers.Range = new RangeHeaderValue(0, 15);
                using var resp = http.SendAsync(req).GetAwaiter().GetResult();
                TestHarness.Equal(resp.StatusCode, HttpStatusCode.PartialContent, "trimmed WAV header range 206");
                byte[] head = resp.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                uint riffSize = BitConverter.ToUInt32(head, 4);
                TestHarness.Equal(riffSize, (uint)(expectedTrimmed - 8), "trimmed WAV range patches RIFF size");
            }

            // Range past trimmed end -> 416
            using (var req = new HttpRequestMessage(HttpMethod.Get, url))
            {
                req.Headers.Range = new RangeHeaderValue(expectedTrimmed, original.Length - 1);
                using var resp = http.SendAsync(req).GetAwaiter().GetResult();
                TestHarness.Equal(resp.StatusCode, HttpStatusCode.RequestedRangeNotSatisfiable, "range into stripped trailing chunk is 416");
            }

            // File on disk is untouched
            TestHarness.Check(File.ReadAllBytes(file).SequenceEqual(original), "WAV file on disk is never modified");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    static void TestWavWithoutTrailingChunks()
    {
        string dir = TempDir();
        try
        {
            string file = Path.Combine(dir, "clean.wav");
            byte[] wav = BuildWav(new byte[64]);
            File.WriteAllBytes(file, wav);
            TestHarness.Equal(LocalFileServer.WavEnd(file, wav.Length), (long?)null, "clean WAV returns null WavEnd");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    static void TestContentTypesAndPlayPath()
    {
        TestHarness.Equal(LocalFileServer.ContentType("a.mp3"), "audio/mpeg", "mp3 content type");
        TestHarness.Equal(LocalFileServer.ContentType("a.WAV"), "audio/wav", "wav content type");
        TestHarness.Equal(LocalFileServer.ContentType("a.m4a"), "audio/mp4", "m4a content type");
        TestHarness.Equal(LocalFileServer.ContentType("a.unknown"), "application/octet-stream", "unknown content type");

        var s = new LocalFileServer.ServedFile("127.0.0.1", 5555, "abc123", "my song.wav");
        TestHarness.Check(s.PlayPath.StartsWith("/Play?url=", StringComparison.Ordinal), "playPath starts with /Play?url=");
        string decoded = Uri.UnescapeDataString(s.PlayPath["/Play?url=".Length..]);
        TestHarness.Equal(decoded, "http://127.0.0.1:5555/abc123/my%20song.wav", "playPath encodes inner URL cleanly");
    }
}

using System.IO;
using System.Net.Http;
using System.Security.Cryptography;

namespace AC2ModL;

/// <summary>Downloads a file over HTTPS with progress, to a ".part" file that only becomes the real file once it is complete and checked.</summary>
internal static class Downloader
{
    private static HttpClient NewClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("AC2ModL/" + AppInfo.Version);
        return http;
    }

    /// <summary>
    /// Fetches <paramref name="url"/> to <paramref name="destination"/>. When <paramref name="sha256"/> is given the download must match it,
    /// and when <paramref name="size"/> is positive it must be exactly that long, or nothing is kept. Returns null on success, else the reason.
    /// </summary>
    public static async Task<string?> GetFileAsync(string url, string destination, string? sha256, long size,
                                                   IProgress<(long Done, long Total)>? progress, CancellationToken cancel)
    {
        var part = destination + ".part";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            using var http = NewClient();
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel);
            if (!response.IsSuccessStatusCode) return $"{new Uri(url).Host} answered {(int)response.StatusCode} for {Path.GetFileName(new Uri(url).AbsolutePath)}.";
            var total = response.Content.Headers.ContentLength ?? size;

            using var hash = SHA256.Create();
            await using (var source = await response.Content.ReadAsStreamAsync(cancel))
            await using (var target = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                var buffer = new byte[1 << 16];
                long done = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancel)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), cancel);
                    hash.TransformBlock(buffer, 0, read, null, 0);
                    done += read;
                    progress?.Report((done, total));
                }
                hash.TransformFinalBlock([], 0, 0);
                if (size > 0 && done != size) { target.Close(); TryDelete(part); return $"The download is {done:N0} bytes but should be {size:N0}. Try again."; }
            }
            if (sha256 is { Length: > 0 } &&
                !string.Equals(Convert.ToHexString(hash.Hash!), sha256, StringComparison.OrdinalIgnoreCase))
            { TryDelete(part); return "The download does not match its checksum, so it was thrown away. Try again."; }

            File.Move(part, destination, overwrite: true);
            return null;
        }
        catch (OperationCanceledException) { TryDelete(part); return "Cancelled."; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException)
        {
            TryDelete(part);
            return $"Could not download {new Uri(url).Host}: {ex.Message}";
        }
    }

    /// <summary>The text at a URL, or null when it cannot be had.</summary>
    public static async Task<string?> GetTextAsync(string url, CancellationToken cancel)
    {
        try
        {
            using var http = NewClient();
            http.Timeout = TimeSpan.FromSeconds(10);
            using var response = await http.GetAsync(url, cancel);
            return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync(cancel) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException) { return null; }
    }

    private static void TryDelete(string path) { try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
}

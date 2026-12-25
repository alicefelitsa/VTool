using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Net;

namespace Studio;

public sealed record ReleaseUpdate(Version Version, string? Download, string? Digest = null, long Size = 0)
{
    const string Repo = "alicefelitsa/VTool";
    static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(12) };
    public static readonly Version Current = new(typeof(MainWindow).Assembly.GetName().Version!.ToString(3));

    public static ReleaseUpdate Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var tag = root.GetProperty("tag_name").GetString();
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean() ||
            tag is null || !Version.TryParse(tag.TrimStart('v', 'V'), out var version) ||
            version.Build < 0 || version.Revision >= 0 || (tag != $"v{version}" && tag != $"V{version}" && tag != version.ToString()))
            throw new JsonException();

        var file = $"VTool-{version}-win-x64.zip";
        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != file || asset.GetProperty("state").GetString() != "uploaded") continue;
            var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
            long size = asset.TryGetProperty("size", out var s) ? s.GetInt64() : 0;
            return new(version, $"https://github.com/{Repo}/releases/download/{tag}/{file}",
                digest?.StartsWith("sha256:") == true ? digest[7..] : null, size);
        }
        return new(version, null);
    }

    public static async Task<ReleaseUpdate?> LatestAsync(CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/releases/latest");
        request.Headers.CacheControl = new() { NoCache = true };
        request.Headers.UserAgent.ParseAdd($"VTool/{Current}");
        using var response = await Client.SendAsync(request, token);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsStringAsync());
    }

    public async Task DownloadAsync(string work, IProgress<int> progress, CancellationToken token, HttpClient? transport = null)
    {
        if (Download == null || Digest?.Length != 64 || !Digest.All(char.IsAsciiHexDigit) || Size is <= 0 or > 1_500_000_000)
            throw new InvalidDataException("缺少有效的安装包校验信息。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(45));
        using var request = new HttpRequestMessage(HttpMethod.Get, Download);
        request.Headers.UserAgent.ParseAdd($"VTool/{Current}");
        using var response = await (transport ?? Client).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
        await using var output = new FileStream(Path.Combine(work, "package.zip"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, true);
        var buffer = new byte[81920];
        int last = -1;
        int count;
        while ((count = await input.ReadAsync(buffer, timeout.Token)) > 0)
        {
            if (output.Position + count > Size) throw new InvalidDataException();
            await output.WriteAsync(buffer.AsMemory(0, count), timeout.Token);
            int percent = (int)(output.Position * 100 / Size);
            if (percent != last) progress.Report(last = percent);
        }
        if (output.Position != Size) throw new InvalidDataException();
        token.ThrowIfCancellationRequested();
        output.Position = 0;
        PortableUpdate.Verify(output, Digest);
        File.WriteAllText(Path.Combine(work, "version"), Version.ToString());
    }
}

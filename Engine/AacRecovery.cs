using System.Buffers.Binary;
using System.Text.Json;

namespace VideoEngine;

public partial class Processor : IDisposable
{
    // Probe only candidate audio streams. MP4 carries AudioSpecificConfig in the
    // stream header, while TS may carry its only program config in the first ADTS frame.
    static async Task<bool> ProbeProgramConfig(string file, int index, bool adts, string[] options, CancellationToken ct)
    {
        string[] packet = adts ? ["-read_intervals", "%+#1"] : [];
        var data = await Execute("ffprobe", ["-v", "error", .. options, "-select_streams", index.ToString(Inv),
            .. packet, "-show_data", "-show_entries", adts ? "packet=data" : "stream=extradata",
            "-of", "json", "-i", Path.GetFullPath(file)], ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(data);
        var entries = doc.RootElement.GetProperty(adts ? "packets" : "streams");
        return entries.GetArrayLength() > 0 && entries[0].TryGetProperty(adts ? "data" : "extradata", out var dump)
            && HasProgramConfig(dump.GetString() ?? "", adts);
    }

    internal static bool HasProgramConfig(string dump, bool adts)
    {
        int colon = dump.IndexOf(':');
        if (colon < 0) return false;
        var hex = dump.AsSpan(colon + 1).TrimStart();
        const System.Globalization.NumberStyles style = System.Globalization.NumberStyles.HexNumber;
        if (hex.Length < 4 || !ushort.TryParse(hex[..4], style, Inv, out var head)) return false;
        // ffprobe groups the hex dump in two-byte words separated by a space.
        if (adts) return (head & 0xfff6) == 0xfff0 && hex.Length >= 9 &&
            ushort.TryParse(hex.Slice(5, 4), style, Inv, out var next) && (next & 0x1c0) == 0;
        if ((head >> 11) != 2) return false;
        if ((head >> 7 & 15) != 15) return (head & 0x78) == 0;
        // Explicit 24-bit sample frequency shifts the channel field by 3 bytes.
        return hex.Length >= 12 && byte.TryParse(hex.Slice(10, 2), style,
            Inv, out byte config) && (config & 0x78) == 0;
    }

    // The editor, preview and queued jobs can all read the same file. Never store
    // the temporary path in a Job. After a restart Inspect recreates it on demand.
    readonly SemaphoreSlim recoveryLock = new(1);
    readonly Dictionary<(string Path, long Size, DateTime Modified), Source> recovered = [];
    bool disposed;

    public void Dispose()
    {
        lock (recovered)
        {
            disposed = true;
            foreach (var source in recovered.Values) DeleteRecovery(source.InputPath);
            recovered.Clear();
        }
    }

    static void DeleteRecovery(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("清理音轨兼容副本失败：{0}", e.Message);
        }
    }

    async Task<Source> RecoverAac(string path, CancellationToken ct)
    {
        await recoveryLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var file = new FileInfo(path);
            var key = (path, file.Length, file.LastWriteTimeUtc);
            lock (recovered)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (recovered.TryGetValue(key, out var previous) && File.Exists(previous.InputPath)) return previous;
            }
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
            byte[] prefix = new byte[Math.Min(input.Length, 1024 * 1024)];
            await input.ReadExactlyAsync(prefix, ct).ConfigureAwait(false);
            if (!TryRestorePce(prefix, out var header, out int audio, out int config))
                throw new InvalidDataException("AAC 音轨缺少声道配置，无法安全恢复。");

            string temp = Path.Combine(Path.GetTempPath(), $"VTool-aac-{Guid.NewGuid():N}.mp4");
            bool created = false, saved = false;
            try
            {
                int channels;
                await using (var copy = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 65536, true))
                {
                    created = true;
                    channels = await DetectChannels(copy, header, config, ct).ConfigureAwait(false);
                    if (channels is 1 or 2)
                    {
                        header = prefix;
                        header[config - 1] |= (byte)(channels << 3);
                        header[audio + 25] = (byte)channels;
                    }
                    copy.SetLength(0);
                    copy.Position = 0;
                    await copy.WriteAsync(header, ct).ConfigureAwait(false);
                    await input.CopyToAsync(copy, ct).ConfigureAwait(false);
                }
                var source = await Inspect(temp, ct, false).ConfigureAwait(false);
                if (source.Duration <= 0 || !source.Tracks.Any(t => t.Type == "video") ||
                    source.Audio.Count() != 1 || source.Audio.First() is not { Codec: "aac" } track || track.Channels != channels)
                    throw new InvalidDataException("AAC 音轨配置异常，无法确认声道。");
                // A readable header alone doesn't establish that the packet layout matches.
                await Execute("ffmpeg", ["-nostdin", "-v", "error", "-xerror", "-abort_on", "empty_output",
                    "-threads", "2", "-i", temp, "-map", "0:a:0", "-af", channels == 6 ? RecoveredChannels : "anull",
                    "-f", "null", "-"], ct)
                    .ConfigureAwait(false);
                source = source with { Path = path, RecoveredPath = temp };
                lock (recovered)
                {
                    ct.ThrowIfCancellationRequested();
                    ObjectDisposedException.ThrowIf(disposed, this);
                    recovered[key] = source;
                    saved = true;
                }
                return source;
            }
            catch (Exception e) when (e is IOException or InvalidDataException && created &&
                !ct.IsCancellationRequested && e.Message.Contains("[aac @"))
            {
                throw new InvalidDataException("AAC 音轨缺少声道配置，恢复后解码验证未通过。", e);
            }
            finally { if (created && !saved) DeleteRecovery(temp); }
        }
        finally { recoveryLock.Release(); }
    }

    // FFmpeg decodes this PCE as six ordered channels without a layout. Supply
    // the layout before re-encoding or downmixing, without reordering samples.
    internal const string RecoveredChannels = "channelmap=0|1|2|3|4|5:5.1";

    // A decoder can silently pad missing channels. Verify which AAC elements
    // actually occur by changing one tag at a time in the temporary prefix.
    static async Task<int> DetectChannels(FileStream copy, byte[] header, int config, CancellationToken ct)
    {
        int elements = 0;
        foreach (var (offset, mask, tag, flag) in new[] {
            (4, 0x02, "1.0", 2), (5, 0x10, "0.0", 1), (6, 0x80, "0.1", 4), (6, 0x04, "1.1", 8) })
        {
            header[config + offset] ^= (byte)mask;
            copy.Position = 0;
            await copy.WriteAsync(header, ct).ConfigureAwait(false);
            await copy.FlushAsync(ct).ConfigureAwait(false);
            header[config + offset] ^= (byte)mask;
            try
            {
                await Execute("ffmpeg", ["-nostdin", "-v", "error", "-xerror", "-threads", "2",
                    "-i", copy.Name, "-map", "0:a:0", "-frames:a", "1", "-f", "null", "-"], ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or InvalidDataException &&
                e.Message.Contains($"channel element {tag} is not allocated", StringComparison.Ordinal))
            {
                elements |= flag;
            }
        }
        return elements switch
        {
            1 => 1, 2 => 2, 15 => 6,
            _ => throw new InvalidDataException("无法确认 AAC 音轨的声道配置。")
        };
    }

    // Some fragmented MP4 remuxers keep just two AudioSpecificConfig bytes.
    // Only handle the compact AAC-LC descriptor with channelConfiguration=0.
    // Bound every lookup by its MP4 parent; never search media payloads for tags.
    static bool TryRestorePce(byte[] data, out byte[] header, out int audioBox, out int config)
    {
        header = [];
        audioBox = config = 0;
        int Size(int offset) => BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(offset, 4));
        int Find(int first, int end, ReadOnlySpan<byte> type)
        {
            for (int p = first; p <= end - 8;)
            {
                int n = Size(p);
                if (n < 8 || n > end - p) return -1;
                if (data.AsSpan(p + 4, 4).SequenceEqual(type)) return p;
                p += n;
            }
            return -1;
        }
        int Child(int parent, ReadOnlySpan<byte> type, int skip = 0) =>
            parent < 0 ? -1 : Find(parent + 8 + skip, parent + Size(parent), type);

        int moov = Find(0, data.Length, "moov"u8);
        if (moov < 0 || Child(moov, "mvex"u8) < 0) return false;
        int end = moov + Size(moov);
        if (end + 8 > data.Length || !data.AsSpan(end + 4, 4).SequenceEqual("moof"u8)) return false;
        int[]? boxes = null;
        for (int track = Child(moov, "trak"u8); track >= 0; track = Find(track + Size(track), end, "trak"u8))
        {
            int media = Child(track, "mdia"u8), info = Child(media, "minf"u8), table = Child(info, "stbl"u8);
            int offsets = Child(table, "stco"u8);
            if (offsets < 0 || Size(offsets) != 16 || Size(offsets + 12) != 0) return false;
            int descriptions = Child(table, "stsd"u8);
            int audio = Child(descriptions, "mp4a"u8, 8);
            if (audio < 0) continue;
            int descriptor = Child(audio, "esds"u8, 28);
            if (boxes != null || descriptor < 0 || Size(descriptor) != 39 ||
                !data.AsSpan(descriptor + 12, 2).SequenceEqual("\x03\x19"u8) ||
                !data.AsSpan(descriptor + 16, 4).SequenceEqual("\x00\x04\x11\x40"u8) ||
                !data.AsSpan(descriptor + 32, 2).SequenceEqual("\x05\x02"u8) ||
                data[descriptor + 34] != 0x11 || data[descriptor + 35] != 0x80 ||
                Size(audio + 24) != 16 || Size(audio + 32) != unchecked((int)0xbb800000)) return false;
            boxes = [moov, track, media, info, table, descriptions, audio, descriptor];
        }
        if (boxes == null) return false;
        // 48 kHz AAC-LC program config: front CPE0/SCE0, side SCE1, back CPE1.
        ReadOnlySpan<byte> pce = [0x04, 0xc8, 0x44, 0x00, 0x20, 0x00, 0xc4, 0x00];
        int esds = boxes[^1], insert = esds + 36;
        audioBox = boxes[^2];
        config = insert;
        header = new byte[data.Length + pce.Length];
        data.AsSpan(0, insert).CopyTo(header);
        pce.CopyTo(header.AsSpan(insert));
        data.AsSpan(insert).CopyTo(header.AsSpan(insert + pce.Length));
        foreach (int box in boxes) BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(box), Size(box) + pce.Length);
        foreach (int field in new[] { 13, 18, 33 }) header[esds + field] += (byte)pce.Length;
        header[boxes[^2] + 25] = 6;
        return true;
    }
}

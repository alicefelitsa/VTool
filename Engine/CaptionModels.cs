using System.IO.Compression;
using System.Security.Cryptography;

namespace VideoEngine;

public enum CaptionText { Translated, Bilingual, Original }
public enum CaptionOutput { Srt, Soft, Burn }
public enum SpeechModel { Turbo, LargeV2, Fusion }
public record CaptionOptions(string Language = "auto",
    CaptionText Text = CaptionText.Translated, CaptionOutput Output = CaptionOutput.Srt,
    bool Cpu = true, int Audio = 0, string Target = "zh", bool DetectSpeech = true, bool JapaneseModel = true,
    SpeechModel Recognition = SpeechModel.Turbo)
{
    public bool NeedsTranslation(string language) => Text != CaptionText.Original && language != Target;
    internal bool UseHy => JapaneseModel && Language == "ja" && Target == "zh";
}

public sealed class CaptionModels(string? root = null)
{
    static readonly HttpClient Client = new() { Timeout = TimeSpan.FromMinutes(60) };
    static CaptionModels() => Client.DefaultRequestHeaders.UserAgent.ParseAdd("VTool/1.0");
    public readonly string Home = root ?? Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "VTool", "CaptionModels", "v1");

    record Part(string Name, long Size, string Url, string Digest)
    {
        public string PathIn(string home) => Path.Combine(home, Name);
        public bool Present(string home) => File.Exists(PathIn(home)) && new FileInfo(PathIn(home)).Length == Size;
    }

    static readonly Part Whisper = new("whisper.zip", 9168428,
        "https://github.com/ggml-org/whisper.cpp/releases/download/b5907/whisper-bin-x64.zip",
        "ecca07b277d943e9b9f4712856a144b857271a6b333104e511e1988e80db582b");
    static readonly Part Vad = new("vad.bin", 885098,
        "https://huggingface.co/ggml-org/whisper-vad/resolve/9ffd54a1e1ee413ddf265af9913beaf518d1639b/ggml-silero-v5.1.2.bin",
        "29940d98d42b91fbd05ce489f3ecf7c72f0a42f027e4875919a28fb4c04ea2cf");
    internal string VadPath => Vad.PathIn(Home);
    static readonly Part Llama = new("llama.zip", 31262702,
        "https://github.com/ggml-org/llama.cpp/releases/download/b13855/llama-b13855-bin-win-vulkan-x64.zip",
        "21c34440b00369f9e0022d297b641e194ad84aca1f2c4d0d19e9cb0bd2edac45");
    static readonly Part Turbo = new("turbo.bin", 574041195,
        "https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-large-v3-turbo-q5_0.bin",
        "394221709cd5ad1f40c46e6031ca61bce88931e6e088c188294c6d5a55ffa7e2");
    static readonly Part LargeV2 = new("large-v2.bin", 1080732091,
        "https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-large-v2-q5_0.bin",
        "3a214837221e4530dbc1fe8d734f302af393eb30bd0ed046042ebf4baf70f6f2");
    static readonly Part Translation = new("translate.gguf", 1117320736,
        "https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct-GGUF/resolve/91cad51170dc346986eccefdc2dd33a9da36ead9/qwen2.5-1.5b-instruct-q4_k_m.gguf",
        "6a1a2eb6d15622bf3c96857206351ba97e1af16c30d7a74ee38970e434e9407e");

    static readonly Part Hy = new("hy.gguf", 1133080512,
        "https://huggingface.co/tencent/HY-MT1.5-1.8B-GGUF/resolve/265b2e615a7dc9b06c435dc878829ad99a512ba2/HY-MT1.5-1.8B-Q4_K_M.gguf",
        "4383ac0c3c8e476de98ff979c2a3f069f8c4fb385e7860cf2d28da896cc477c7");

    static Part[] Required(CaptionOptions options, bool translate)
    {
        if (translate) return [Llama, options.UseHy ? Hy : Translation];
        if (options.Recognition == SpeechModel.Fusion)
            return options.DetectSpeech ? [Whisper, Turbo, LargeV2, Vad] : [Whisper, Turbo, LargeV2];
        var speech = options.Recognition switch
        {
            SpeechModel.Turbo => Turbo,
            SpeechModel.LargeV2 => LargeV2,
            _ => throw new ArgumentException("不支持的语音识别模型。")
        };
        return options.DetectSpeech ? [Whisper, speech, Vad] : [Whisper, speech];
    }

    internal string LargeV2Path => LargeV2.PathIn(Home);

    public long Missing(CaptionOptions options, bool translate) =>
        Required(options, translate).Where(p => !p.Present(Home)).Sum(p => p.Size);

    static async Task Verify(Part part, Stream stream, CancellationToken ct)
    {
        stream.Position = 0;
        if (stream.Length != part.Size || !Convert.ToHexString(await SHA256.HashDataAsync(stream, ct))
            .Equals(part.Digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"模型文件 {part.Name} 校验失败，请重试任务重新下载。");
        stream.Position = 0;
    }

    // Installation is explicit. Neither recognition nor translation calls a network service.
    public async Task Install(CaptionOptions options, bool translate, Action<string> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(Home);
        foreach (var part in Required(options, translate))
        {
            ct.ThrowIfCancellationRequested();
            if (part.Present(Home))
            {
                using var installed = File.OpenRead(part.PathIn(Home));
                try { await Verify(part, installed, ct); continue; }
                catch (InvalidDataException) { }
            }
            string temp = part.PathIn(Home) + "." + Guid.NewGuid().ToString("N") + ".part";
            try
            {
                progress($"正在连接 · {part.Name}");
                using var response = await Client.GetAsync(part.Url, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();
                using var input = await response.Content.ReadAsStreamAsync(ct);
                await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 131072, true))
                {
                    byte[] buffer = new byte[131072];
                    int n, pct = -1;
                    while ((n = await input.ReadAsync(buffer, ct)) > 0)
                    {
                        if (output.Position + n > part.Size) throw new InvalidDataException("下载文件过大。");
                        await output.WriteAsync(buffer.AsMemory(0, n), ct);
                        int next = (int)(output.Position * 100 / part.Size);
                        if (next != pct) progress($"正在下载 {part.Name} · {pct = next}%");
                    }
                    await Verify(part, output, ct);
                }
                File.Move(temp, part.PathIn(Home), true);
            }
            catch (HttpRequestException ex)
            {
                throw new IOException($"下载 {part.Name} 失败。请检查网络连接，稍后重试。", ex);
            }
            catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
            {
                throw new IOException($"下载 {part.Name} 超时，请稍后重试。", ex);
            }
            finally { File.Delete(temp); }
        }
    }

    internal async Task<string> Prepare(CaptionOptions options, bool translate, string dir, CancellationToken ct)
    {
        if (Missing(options, translate) > 0) throw new InvalidOperationException("本地模型缺失，请重试任务并确认下载。");
        foreach (var part in Required(options, translate))
        {
            using var file = File.OpenRead(part.PathIn(Home));
            try { await Verify(part, file, ct); }
            catch (InvalidDataException)
            {
                file.Dispose();
                File.Delete(part.PathIn(Home));
                throw;
            }
            if (part != Llama && part != Whisper) continue;
            using var zip = new ZipArchive(file, ZipArchiveMode.Read);
            string folder = Directory.CreateDirectory(Path.Combine(dir, part == Llama ? "llama" : "whisper")).FullName;
            string tool = part == Llama ? "llama-completion.exe" : "whisper-cli.exe";
            foreach (var entry in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (entry.Name == tool || entry.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    entry.ExtractToFile(Path.Combine(folder, entry.Name));
            }
        }
        return Required(options, translate)[1].PathIn(Home);
    }
}

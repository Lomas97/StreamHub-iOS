using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using StreamHub.Services;

namespace StreamHub.Mobile;

/// <summary>Audio de un trozo de vídeo a 16 kHz y un canal (lo da cada plataforma: MediaCodec en Android, AVAudioFile en iPhone).</summary>
public interface IAudioDecoder
{
    /// <summary>Un archivo de audio local (.aac ADTS, .mp3, .ac3 o .mp4/fMP4) entero.</summary>
    Task<float[]?> DecodeFileAsync(string path, CancellationToken ct);
    /// <summary>Un vídeo .mp4 en internet, de at a at + length segundos (null si la plataforma no puede).</summary>
    Task<float[]?> DecodeUrlAsync(Uri url, IReadOnlyDictionary<string, string> headers, double at, double length, CancellationToken ct);
}

/// <summary>
/// Modelos que se usan en el aparato, sin PC: la traducción inglés → español (Opus-MT en ONNX, 115 MB) y el detector de voz
/// (Silero VAD, 2 MB). Se bajan una vez (Hugging Face y GitHub, en una versión fija) y solo valen con su SHA-256.
/// </summary>
public static class OnDeviceModels
{
    private const string Opus = "https://huggingface.co/Xenova/opus-mt-en-es/resolve/4b002a4c7edd54a7ced58877258b87f7efd3f892/";
    private static readonly (string Name, string Url, string Sha256)[] TranslationFiles =
    [
        ("encoder_model_quantized.onnx", Opus + "onnx/encoder_model_quantized.onnx", "03434edd1147e6c49e22066e9dc5888235e99cc35a6711d1c4ea5b06455d5da9"),
        ("decoder_model_merged_quantized.onnx", Opus + "onnx/decoder_model_merged_quantized.onnx", "58ee5ddd6e22d1693d8722b90c1486afb93700a4376cf28fd74175052ad530ae"),
        ("source.spm", Opus + "source.spm", "4dd547c24816a335e7b0b2e63376a8f1b3cbfc671eda5ab808dd44fdadaa8791"),
        ("vocab.json", Opus + "vocab.json", "b074b4cca0036ade5a39ea97faabd534e1015482c480fc2cb02c6481983eb163")
    ];
    private static readonly (string Name, string Url, string Sha256) VadFile =
        ("silero_vad.onnx", "https://raw.githubusercontent.com/snakers4/silero-vad/v6.3/src/silero_vad/data/silero_vad.onnx",
         "f6f4407b41e05e277e7f5cfd9b9ae957b1dfe763c6076a934734c0b448e09b31");
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(15) };
    private static OnDeviceTranslator? translator;
    private static InferenceSession? vad;

    // ONNX Runtime no manda nada a Microsoft (su telemetría va desactivada antes de abrir ningún modelo).
    internal static void Private()
    {
        try { OrtEnv.Instance().DisableTelemetryEvents(); } catch (OnnxRuntimeException) { }
    }

    public static string Folder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Modelos");

    /// <summary>Lo que dice la pantalla mientras se baja la primera vez (porcentaje).</summary>
    public static event Action<string>? Status;

    public static bool TranslationReady => TranslationFiles.All(f => File.Exists(Path.Combine(Folder, "opus-mt-en-es", f.Name)));

    public static async Task<OnDeviceTranslator> TranslatorAsync(CancellationToken ct)
    {
        if (translator is not null) return translator;
        await Gate.WaitAsync(ct);
        try
        {
            if (translator is not null) return translator;
            var folder = Path.Combine(Folder, "opus-mt-en-es");
            foreach (var file in TranslationFiles) await EnsureAsync(folder, file, "traductor", ct);
            Private();
            return translator = await Task.Run(() => new OnDeviceTranslator(folder), ct);
        }
        finally { Gate.Release(); }
    }

    public static async Task<InferenceSession> VadAsync(CancellationToken ct)
    {
        if (vad is not null) return vad;
        await Gate.WaitAsync(ct);
        try
        {
            if (vad is not null) return vad;
            var folder = Path.Combine(Folder, "silero-vad");
            await EnsureAsync(folder, VadFile, "detector de voz", ct);
            Private();
            return vad = new InferenceSession(Path.Combine(folder, VadFile.Name), new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1 });
        }
        finally { Gate.Release(); }
    }

    private static async Task EnsureAsync(string folder, (string Name, string Url, string Sha256) file, string what, CancellationToken ct)
    {
        var path = Path.Combine(folder, file.Name);
        if (File.Exists(path)) return;
        Directory.CreateDirectory(folder);
        var part = path + ".parte";
        using (var response = await Http.GetAsync(file.Url, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? 0;
            await using var input = await response.Content.ReadAsStreamAsync(ct);
            await using var output = File.Create(part);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[1 << 16];
            long read = 0; var shown = -1;
            for (int n; (n = await input.ReadAsync(buffer, ct)) > 0;)
            {
                await output.WriteAsync(buffer.AsMemory(0, n), ct);
                hash.AppendData(buffer, 0, n);
                read += n;
                var percent = total > 0 ? (int)(read * 100 / total) : -1;
                if (percent >= 0 && percent / 10 != shown / 10) { shown = percent; Status?.Invoke($"Bajando el {what} ({percent} %)…"); }
            }
            if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                output.Close();
                File.Delete(part);
                throw new InvalidDataException("El modelo " + file.Name + " no coincide con su SHA-256.");
            }
        }
        File.Move(part, path, true);
    }

    /// <summary>Subtítulos en inglés → español en el aparato (las líneas repetidas se traducen una vez).</summary>
    public static async Task<IReadOnlyList<SubtitleCue>> TranslateAsync(IReadOnlyList<SubtitleCue> cues, CancellationToken ct)
    {
        if (cues.Count == 0) return [];
        var engine = await TranslatorAsync(ct);
        var lines = cues.Select(c => c.Text.ReplaceLineEndings(" ").Trim()).Distinct().ToArray();
        Status?.Invoke("Traduciendo del inglés en este aparato…");
        var translated = await Task.Run(() => engine.Translate(lines,
            done => { if (done % 160 < 16) Status?.Invoke($"Traduciendo del inglés en este aparato ({done * 100 / lines.Length} %)…"); }, ct), ct);
        var map = lines.Zip(translated).ToDictionary(p => p.First, p => p.Second);
        return cues.Select(c => c with { Text = map.GetValueOrDefault(c.Text.ReplaceLineEndings(" ").Trim(), c.Text) }).ToArray();
    }
}

/// <summary>
/// Sincronizar subtítulos con la voz en el propio aparato, sin PC: el mismo encaje que el PC (SpeechSyncMatch) con la voz que
/// detecta Silero VAD en el audio del vídeo. De una lista HLS se bajan solo los trozos de cada tramo (con su clave AES-128 si la
/// tienen; trozos «.png» con la cabecera de imagen delante también), del MPEG-TS se saca el audio (ADTS) y lo decodifica la
/// plataforma. Un .mp4 lo lee la plataforma por rangos.
/// </summary>
public sealed class OnDeviceSpeech(IAudioDecoder decoder)
{
    private static readonly SemaphoreSlim Running = new(1, 1);
    private const string Agent = "Mozilla/5.0 (Linux; Android 14) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Mobile Safari/537.36";

    // Registro en Modelos/voz.log (se vacía al pasar de 200 kB).
    public static Action<string> Log { get; set; } = text =>
    {
        try
        {
            var file = Path.Combine(OnDeviceModels.Folder, "voz.log");
            Directory.CreateDirectory(OnDeviceModels.Folder);
            if (File.Exists(file) && new FileInfo(file).Length > 200_000) File.Delete(file);
            File.AppendAllText(file, DateTime.Now.ToString("dd/MM HH:mm:ss ") + text + Environment.NewLine);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    };

    public async Task<SpeechSyncResult?> SyncAsync(Uri video, string? referer, IReadOnlyList<SubtitleCue> cues, CancellationToken ct)
    {
        var list = cues.Select(c => (c.Start, c.End))
            .Where(c => double.IsFinite(c.Start) && c.End > c.Start && c.Start >= 0).OrderBy(c => c.Start).ToArray();
        if (list.Length < 40) return null;
        await Running.WaitAsync(ct);
        try
        {
            var vad = await OnDeviceModels.VadAsync(ct);
            using var http = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All, AllowAutoRedirect = true })
            { Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd(Agent);
            if (!string.IsNullOrEmpty(referer) && Uri.TryCreate(referer, UriKind.Absolute, out var r)) http.DefaultRequestHeaders.Referrer = r;
            var reader = new MediaWindow(http, video);
            return await SpeechSyncMatch.RunAsync(list, async (at, length) =>
            {
                try
                {
                    var audio = await reader.AudioAsync(decoder, referer, at, length, ct);
                    if (audio is not { } found || found.Pcm.Length < 16000 * 5)
                    {
                        Log($"voz en el aparato: sin audio en {at:0} s ({audio?.Pcm.Length ?? 0} muestras)");
                        return null;
                    }
                    var speech = Speech(vad, found.Pcm);
                    Log($"voz en el aparato: {at:0} s, {found.Pcm.Length / 16000.0:0} s de audio, {speech.Count} tramos con voz");
                    return speech.Select(s => new[] { found.Start + s.Start, found.Start + s.End })
                        .Where(s => s[1] > at && s[0] < at + length).ToArray();
                }
                catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or IOException or InvalidDataException
                    or OnnxRuntimeException or TaskCanceledException or InvalidOperationException or FormatException)
                {
                    Log("voz en el aparato: " + ex.GetType().Name + " " + ex.Message);
                    return null;
                }
            }, video.IdnHost, text => Log(text));
        }
        finally { Running.Release(); }
    }

    /// <summary>Tramos con voz (segundos desde el principio del audio), como get_speech_timestamps de Silero.</summary>
    public static List<(double Start, double End)> Speech(InferenceSession vad, float[] pcm)
    {
        const int Window = 512, Context = 64;
        var state = new DenseTensor<float>([2, 1, 128]);
        var context = new float[Context];
        var sr = new DenseTensor<long>(new[] { 16000L }, []);
        var probs = new List<float>();
        var input = new float[Context + Window];
        for (var at = 0; at + Window <= pcm.Length; at += Window)
        {
            Array.Copy(context, input, Context);
            Array.Copy(pcm, at, input, Context, Window);
            using var result = vad.Run([
                NamedOnnxValue.CreateFromTensor("input", new DenseTensor<float>(input, [1, Context + Window])),
                NamedOnnxValue.CreateFromTensor("state", state),
                NamedOnnxValue.CreateFromTensor("sr", sr)]);
            probs.Add(result.First(v => v.Name == "output").AsTensor<float>().GetValue(0));
            state = result.First(v => v.Name == "stateN").AsTensor<float>().ToDenseTensor();
            Array.Copy(input, Window, context, 0, Context);
        }
        const double Frame = Window / 16000.0;
        var segments = new List<(double Start, double End)>();
        double? start = null; var silence = 0;
        for (var i = 0; i < probs.Count; i++)
        {
            if (probs[i] >= 0.5) { start ??= i * Frame; silence = 0; }
            else if (start is not null && probs[i] < 0.35 && ++silence * Frame >= 0.1)
            {
                var end = (i - silence + 1) * Frame;
                if (end - start.Value >= 0.25) segments.Add((start.Value, end));
                start = null; silence = 0;
            }
        }
        if (start is not null && probs.Count * Frame - start.Value >= 0.25) segments.Add((start.Value, probs.Count * Frame));
        return segments;
    }

    /// <summary>El audio de un tramo de un vídeo (HLS o .mp4): muestras a 16 kHz y el segundo del vídeo donde empiezan.</summary>
    private sealed class MediaWindow(HttpClient http, Uri video)
    {
        private Playlist? playlist;
        private bool? isHls;

        public async Task<(float[] Pcm, double Start)?> AudioAsync(IAudioDecoder decoder, string? referer, double at, double length, CancellationToken ct)
        {
            if (isHls is null)
            {
                var head = await GetAsync(video, ct, 4096);
                isHls = Encoding.UTF8.GetString(head).TrimStart('\uFEFF', ' ', '\r', '\n').StartsWith("#EXTM3U", StringComparison.Ordinal);
            }
            if (isHls == false)
            {
                var headers = new Dictionary<string, string> { ["User-Agent"] = Agent };
                if (!string.IsNullOrEmpty(referer)) headers["Referer"] = referer;
                var pcm = await decoder.DecodeUrlAsync(video, headers, at, length, ct);
                return pcm is null ? null : (pcm, at);
            }
            playlist ??= await Playlist.LoadAsync(this, video, ct);
            var parts = playlist.Segments.Where(s => s.Start + s.Duration > at && s.Start < at + length).Take(60).ToArray();
            if (parts.Length == 0) return null;
            var folder = Path.Combine(Path.GetTempPath(), "streamhub-voz");
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, Guid.NewGuid().ToString("N"));
            try
            {
                var bytes = new List<byte[]>();
                foreach (var part in parts) bytes.Add(await playlist.ReadAsync(this, part, ct));
                byte[] media; string extension;
                if (playlist.Map is { } map)
                {
                    media = [.. await GetAsync(map, ct), .. bytes.SelectMany(b => b)];
                    extension = ".mp4";
                }
                else
                {
                    var joined = bytes.SelectMany(b => b).ToArray();
                    (media, extension) = TransportStream.Audio(joined) ?? (Unwrap(joined), Unwrap(joined) is [0xFF, _, ..] or [0x49, 0x44, 0x33, ..] ? ".aac" : ".mp4");
                }
                file += extension;
                await File.WriteAllBytesAsync(file, media, ct);
                var pcm = await decoder.DecodeFileAsync(file, ct);
                return pcm is null ? null : (pcm, parts[0].Start);
            }
            finally { try { File.Delete(file); } catch (IOException) { } }
        }

        // Trozos con algo delante (cabecera de imagen): se busca dónde empieza el audio o el MP4.
        private static byte[] Unwrap(byte[] data)
        {
            if (data is [0xFF, _, ..] || data is [0x49, 0x44, 0x33, ..]) return data;
            for (var i = 4; i + 8 < data.Length && i < 1 << 16; i++)
                if (data[i] == 'f' && data[i + 1] == 't' && data[i + 2] == 'y' && data[i + 3] == 'p' ||
                    data[i] == 'm' && data[i + 1] == 'o' && data[i + 2] == 'o' && data[i + 3] == 'f')
                    return data[(i - 4)..];
            return data;
        }

        public async Task<byte[]> GetAsync(Uri url, CancellationToken ct, int limit = 0)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (limit > 0) request.Headers.Range = new RangeHeaderValue(0, limit - 1);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            if (limit <= 0) return await response.Content.ReadAsByteArrayAsync(ct);
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            var buffer = new byte[limit];
            var read = 0;
            for (int n; read < limit && (n = await stream.ReadAsync(buffer.AsMemory(read), ct)) > 0;) read += n;
            return buffer[..read];
        }
    }

    private sealed record Segment(Uri Url, double Start, double Duration, Uri? Key, byte[]? Iv, long Sequence);

    private sealed partial class Playlist
    {
        public List<Segment> Segments { get; } = [];
        public Uri? Map { get; private set; }
        private readonly Dictionary<Uri, byte[]> keys = [];

        public static async Task<Playlist> LoadAsync(MediaWindow window, Uri url, CancellationToken ct)
        {
            for (var depth = 0; depth < 4; depth++)
            {
                var text = Encoding.UTF8.GetString(await window.GetAsync(url, ct));
                if (!text.Contains("#EXT-X-STREAM-INF", StringComparison.Ordinal))
                    return Parse(url, text);
                // Lista principal: el audio aparte (EXT-X-MEDIA de audio con URI) o la calidad más baja (menos que bajar).
                var lines = text.Split('\n').Select(l => l.Trim()).ToArray();
                var audio = lines.Where(l => l.StartsWith("#EXT-X-MEDIA:", StringComparison.Ordinal) && l.Contains("TYPE=AUDIO", StringComparison.Ordinal))
                    .Select(l => (Uri: Attribute(l, "URI"), Default: Attribute(l, "DEFAULT") == "YES")).Where(a => a.Uri is not null)
                    .OrderByDescending(a => a.Default).FirstOrDefault();
                if (audio.Uri is not null) { url = new Uri(url, audio.Uri); continue; }
                Uri? lowest = null; var bandwidth = long.MaxValue;
                for (var i = 0; i < lines.Length - 1; i++)
                {
                    if (!lines[i].StartsWith("#EXT-X-STREAM-INF", StringComparison.Ordinal)) continue;
                    var next = lines.Skip(i + 1).FirstOrDefault(l => l.Length > 0 && !l.StartsWith('#'));
                    if (next is null) continue;
                    var b = long.TryParse(Attribute(lines[i], "BANDWIDTH"), out var value) ? value : long.MaxValue - 1;
                    if (b < bandwidth) { bandwidth = b; lowest = new Uri(url, next); }
                }
                url = lowest ?? throw new InvalidDataException("Lista HLS sin calidades.");
            }
            throw new InvalidDataException("Lista HLS demasiado anidada.");
        }

        private static Playlist Parse(Uri url, string text)
        {
            var result = new Playlist();
            double time = 0, duration = 0; long sequence = 0;
            Uri? key = null; byte[]? iv = null;
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                if (line.StartsWith("#EXT-X-MEDIA-SEQUENCE:", StringComparison.Ordinal)) long.TryParse(line[22..], out sequence);
                else if (line.StartsWith("#EXTINF:", StringComparison.Ordinal))
                    double.TryParse(line[8..].Split(',')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out duration);
                else if (line.StartsWith("#EXT-X-MAP:", StringComparison.Ordinal) && Attribute(line, "URI") is { } map) result.Map = new Uri(url, map);
                else if (line.StartsWith("#EXT-X-KEY:", StringComparison.Ordinal))
                {
                    var method = Attribute(line, "METHOD");
                    if (method == "NONE") { key = null; iv = null; }
                    else if (method == "AES-128" && Attribute(line, "URI") is { } k)
                    {
                        key = new Uri(url, k);
                        iv = Attribute(line, "IV") is { Length: > 2 } hex ? Convert.FromHexString(hex[2..].PadLeft(32, '0')) : null;
                    }
                    else throw new InvalidDataException("Cifrado HLS no admitido: " + method);
                }
                else if (line.Length > 0 && !line.StartsWith('#'))
                {
                    result.Segments.Add(new Segment(new Uri(url, line), time, duration, key, iv, sequence++));
                    time += duration;
                }
            }
            return result;
        }

        public async Task<byte[]> ReadAsync(MediaWindow window, Segment segment, CancellationToken ct)
        {
            var data = await window.GetAsync(segment.Url, ct);
            if (segment.Key is null) return data;
            if (!keys.TryGetValue(segment.Key, out var key)) keys[segment.Key] = key = await window.GetAsync(segment.Key, ct);
            using var aes = Aes.Create();
            aes.Key = key;
            var iv = segment.Iv ?? new byte[16];
            if (segment.Iv is null) System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(iv.AsSpan(8), segment.Sequence);
            return aes.DecryptCbc(data, iv, PaddingMode.PKCS7);
        }

        private static string? Attribute(string line, string name)
        {
            var match = Regex.Match(line, "(?:^|[:,])" + name + "=(\"[^\"]*\"|[^,]*)");
            return match.Success ? match.Groups[1].Value.Trim('"') : null;
        }
    }

    /// <summary>MPEG-TS → el audio que lleva (ADTS AAC, MP3 o AC-3), para que lo lea el decodificador de la plataforma.</summary>
    internal static class TransportStream
    {
        public static (byte[] Data, string Extension)? Audio(byte[] data)
        {
            var start = -1;
            for (var i = 0; i + 376 < data.Length && i < 1 << 16; i++)
                if (data[i] == 0x47 && data[i + 188] == 0x47 && data[i + 376] == 0x47) { start = i; break; }
            if (start < 0) return null;
            int pmt = -1, audio = -1; string? extension = null;
            var output = new MemoryStream();
            var collecting = false;
            for (var p = start; p + 188 <= data.Length; p += 188)
            {
                if (data[p] != 0x47) continue;
                var pid = (data[p + 1] & 0x1F) << 8 | data[p + 2];
                var unitStart = (data[p + 1] & 0x40) != 0;
                var adaptation = (data[p + 3] >> 4) & 3;
                var offset = p + 4;
                if (adaptation is 2 or 3) offset += 1 + data[p + 4];
                if (adaptation == 2 || offset >= p + 188) continue;
                if (pid == 0 && unitStart && pmt < 0)
                {
                    var t = offset + 1 + data[offset];
                    var sectionLength = (data[t + 1] & 0x0F) << 8 | data[t + 2];
                    for (var e = t + 8; e + 4 <= t + 3 + sectionLength - 4; e += 4)
                    {
                        var program = data[e] << 8 | data[e + 1];
                        if (program != 0) { pmt = (data[e + 2] & 0x1F) << 8 | data[e + 3]; break; }
                    }
                }
                else if (pid == pmt && unitStart && audio < 0)
                {
                    var t = offset + 1 + data[offset];
                    var sectionLength = (data[t + 1] & 0x0F) << 8 | data[t + 2];
                    var infoLength = (data[t + 10] & 0x0F) << 8 | data[t + 11];
                    for (var e = t + 12 + infoLength; e + 5 <= t + 3 + sectionLength - 4;)
                    {
                        var type = data[e];
                        var elementary = (data[e + 1] & 0x1F) << 8 | data[e + 2];
                        var esInfo = (data[e + 3] & 0x0F) << 8 | data[e + 4];
                        var ext = type switch { 0x0F => ".aac", 0x03 or 0x04 => ".mp3", 0x81 or 0x06 => ".ac3", _ => null };
                        if (ext is not null && (type != 0x06 || Descriptor(data, e + 5, esInfo, 0x6A)))
                        { audio = elementary; extension = ext; break; }
                        e += 5 + esInfo;
                    }
                }
                else if (pid == audio && audio >= 0)
                {
                    if (unitStart)
                    {
                        if (data[offset] != 0 || data[offset + 1] != 0 || data[offset + 2] != 1) { collecting = false; continue; }
                        var headerLength = data[offset + 8];
                        offset += 9 + headerLength;
                        collecting = true;
                    }
                    if (collecting && offset < p + 188) output.Write(data, offset, p + 188 - offset);
                }
            }
            return output.Length > 0 && extension is not null ? (output.ToArray(), extension) : null;
        }

        private static bool Descriptor(byte[] data, int at, int length, byte tag)
        {
            for (var i = at; i + 2 <= at + length; i += 2 + data[i + 1]) if (data[i] == tag) return true;
            return false;
        }
    }
}

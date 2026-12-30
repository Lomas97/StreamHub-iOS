using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace StreamHub.Mobile;

/// <summary>
/// Traducción inglés → español en el propio aparato (móvil, Agile TV, Google TV), sin PC: el mismo modelo que usa el PC
/// (Opus-MT en-es de Helsinki-NLP), en ONNX cuantizado, con ONNX Runtime. El tokenizador SentencePiece (unigram) va aquí mismo.
/// </summary>
public sealed class OnDeviceTranslator : IDisposable
{
    private const int Eos = 0, Unk = 1, Pad = 65000, Layers = 6, Heads = 8, HeadSize = 64;
    private readonly InferenceSession encoder, decoder;
    private readonly Unigram source;
    private readonly Dictionary<string, int> vocab;
    private readonly string[] tokens;

    public OnDeviceTranslator(string folder)
    {
        var options = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL, IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount, 1, 4) };
        encoder = new InferenceSession(Path.Combine(folder, "encoder_model_quantized.onnx"), options);
        decoder = new InferenceSession(Path.Combine(folder, "decoder_model_merged_quantized.onnx"), options);
        source = Unigram.Load(File.ReadAllBytes(Path.Combine(folder, "source.spm")));
        vocab = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(Path.Combine(folder, "vocab.json"))) ?? [];
        tokens = new string[vocab.Values.DefaultIfEmpty(0).Max() + 1];
        foreach (var (token, id) in vocab) tokens[id] = token;
    }

    public void Dispose() { encoder.Dispose(); decoder.Dispose(); }

    /// <summary>Traduce las líneas en lotes (las de longitud parecida juntas). Devuelve una por línea, en el mismo orden.</summary>
    public string[] Translate(IReadOnlyList<string> lines, Action<int>? progress = null, CancellationToken ct = default)
    {
        var result = new string[lines.Count];
        var ids = lines.Select(line => Encode(line)).ToArray();
        var order = Enumerable.Range(0, lines.Count).OrderBy(i => ids[i].Length).ToArray();
        var done = 0;
        foreach (var batch in order.Chunk(16))
        {
            ct.ThrowIfCancellationRequested();
            var outputs = Run(batch.Select(i => ids[i]).ToArray());
            for (var k = 0; k < batch.Length; k++) result[batch[k]] = string.IsNullOrWhiteSpace(lines[batch[k]]) ? "" : outputs[k];
            progress?.Invoke(done += batch.Length);
        }
        return result;
    }

    private long[] Encode(string text)
    {
        var list = new List<long>();
        foreach (var piece in source.Split(text)) list.Add(vocab.TryGetValue(piece, out var id) ? id : Unk);
        if (list.Count > 254) list.RemoveRange(254, list.Count - 254);
        list.Add(Eos);
        return [.. list];
    }

    private string[] Run(long[][] batch)
    {
        int b = batch.Length, length = batch.Max(x => x.Length);
        var input = new DenseTensor<long>([b, length]);
        var mask = new DenseTensor<long>([b, length]);
        for (var i = 0; i < b; i++)
            for (var j = 0; j < length; j++)
            {
                input[i, j] = j < batch[i].Length ? batch[i][j] : Pad;
                mask[i, j] = j < batch[i].Length ? 1 : 0;
            }
        using var encoded = encoder.Run([NamedOnnxValue.CreateFromTensor("input_ids", input), NamedOnnxValue.CreateFromTensor("attention_mask", mask)]);
        var hidden = encoded.First().AsTensor<float>().ToDenseTensor();
        var output = Enumerable.Range(0, b).Select(_ => new List<int>()).ToArray();
        var finished = new bool[b];
        var last = Enumerable.Repeat((long)Pad, b).ToArray();
        Dictionary<string, DenseTensor<float>>? past = null;
        var limit = Math.Min(512, length * 2 + 10);
        for (var step = 0; step < limit && finished.Contains(false); step++)
        {
            var inputs = new List<NamedOnnxValue>
            {
                NamedOnnxValue.CreateFromTensor("encoder_attention_mask", mask),
                NamedOnnxValue.CreateFromTensor("input_ids", new DenseTensor<long>(last, [b, 1])),
                NamedOnnxValue.CreateFromTensor("encoder_hidden_states", hidden),
                NamedOnnxValue.CreateFromTensor("use_cache_branch", new DenseTensor<bool>(new[] { past is not null }, [1]))
            };
            for (var layer = 0; layer < Layers; layer++)
                foreach (var part in new[] { "decoder.key", "decoder.value", "encoder.key", "encoder.value" })
                {
                    var name = $"past_key_values.{layer}.{part}";
                    inputs.Add(NamedOnnxValue.CreateFromTensor(name, past?[$"present.{layer}.{part}"] ?? new DenseTensor<float>([b, Heads, 0, HeadSize])));
                }
            using var results = decoder.Run(inputs);
            var next = new Dictionary<string, DenseTensor<float>>();
            DenseTensor<float>? logits = null;
            foreach (var r in results)
                if (r.Name == "logits") logits = r.AsTensor<float>().ToDenseTensor();
                else next[r.Name] = r.AsTensor<float>().ToDenseTensor();
            // En la rama sin caché, la parte del codificador no cambia: se guarda la del primer paso.
            if (past is not null)
                foreach (var key in next.Keys.Where(k => k.Contains(".encoder.", StringComparison.Ordinal)).ToArray())
                    if (next[key].Length == 0) next[key] = past[key];
            past = next;
            var size = logits!.Dimensions[2];
            var span = logits.Buffer.Span;
            for (var i = 0; i < b; i++)
            {
                if (finished[i]) { last[i] = Pad; continue; }
                var offset = i * logits.Dimensions[1] * size + (logits.Dimensions[1] - 1) * size;
                int best = Eos; var top = float.NegativeInfinity;
                for (var t = 0; t < size; t++)
                    if (t != Pad && span[offset + t] > top) { top = span[offset + t]; best = t; }
                if (best == Eos) { finished[i] = true; last[i] = Pad; continue; }
                output[i].Add(best);
                last[i] = best;
            }
        }
        return output.Select(ids =>
        {
            var text = new StringBuilder();
            foreach (var id in ids) if (id < tokens.Length && tokens[id] is { } token && token != "<unk>") text.Append(token);
            return text.ToString().Replace('▁', ' ').Trim();
        }).ToArray();
    }

    /// <summary>SentencePiece unigram (el de Opus-MT): piezas y puntuaciones del .spm y la segmentación más probable (Viterbi).</summary>
    private sealed class Unigram
    {
        private readonly Dictionary<string, float> pieces = new(StringComparer.Ordinal);
        private int longest = 1;
        private float lowest;

        public static Unigram Load(byte[] model)
        {
            var result = new Unigram();
            var reader = new Proto(model);
            while (reader.Next(out var field, out var wire))
            {
                if (field != 1 || wire != 2) { reader.Skip(wire); continue; }
                var piece = new Proto(reader.Bytes());
                string? text = null; float score = 0; var type = 1;
                while (piece.Next(out var f, out var w))
                    if (f == 1 && w == 2) text = Encoding.UTF8.GetString(piece.Bytes());
                    else if (f == 2 && w == 5) score = piece.Float();
                    else if (f == 3 && w == 0) type = (int)piece.Varint();
                    else piece.Skip(w);
                if (text is null || type is not (1 or 4)) continue;
                result.pieces[text] = score;
                result.longest = Math.Max(result.longest, text.Length);
                result.lowest = Math.Min(result.lowest, score);
            }
            return result;
        }

        public IEnumerable<string> Split(string text)
        {
            var clean = string.Join(' ', text.Normalize(NormalizationForm.FormKC).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (clean.Length == 0) yield break;
            var s = "▁" + clean.Replace(' ', '▁');
            var best = new float[s.Length + 1];
            var from = new int[s.Length + 1];
            Array.Fill(best, float.NegativeInfinity);
            best[0] = 0;
            for (var end = 1; end <= s.Length; end++)
            {
                for (var start = Math.Max(0, end - longest); start < end; start++)
                {
                    if (float.IsNegativeInfinity(best[start])) continue;
                    if (!pieces.TryGetValue(s[start..end], out var score)) continue;
                    if (best[start] + score > best[end]) { best[end] = best[start] + score; from[end] = start; }
                }
                // Un carácter que no está: pieza desconocida con mucha penalización.
                if (float.IsNegativeInfinity(best[end]) && !float.IsNegativeInfinity(best[end - 1])) { best[end] = best[end - 1] + lowest - 10; from[end] = end - 1; }
            }
            var parts = new List<string>();
            for (var end = s.Length; end > 0; end = from[end]) parts.Add(s[from[end]..end]);
            parts.Reverse();
            foreach (var part in parts) yield return part;
        }
    }

    private ref struct Proto(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> data = data;
        private int at;
        public bool Next(out int field, out int wire)
        {
            field = wire = 0;
            if (at >= data.Length) return false;
            var key = Varint();
            field = (int)(key >> 3); wire = (int)(key & 7);
            return true;
        }
        public ulong Varint()
        {
            ulong value = 0;
            for (var shift = 0; at < data.Length; shift += 7)
            {
                var b = data[at++];
                value |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) break;
            }
            return value;
        }
        public ReadOnlySpan<byte> Bytes() { var n = (int)Varint(); var s = data.Slice(at, n); at += n; return s; }
        public float Float() { var v = BinaryPrimitives.ReadSingleLittleEndian(data.Slice(at, 4)); at += 4; return v; }
        public void Skip(int wire)
        {
            switch (wire)
            {
                case 0: Varint(); break;
                case 1: at += 8; break;
                case 2: at += (int)Varint(); break;
                case 5: at += 4; break;
                default: at = data.Length; break;
            }
        }
    }
}

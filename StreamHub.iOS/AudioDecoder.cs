using AVFoundation;
using Foundation;
using StreamHub.Mobile;

namespace StreamHub.iOS;

/// <summary>
/// Audio a 16 kHz y un canal con AVAudioFile (lee .aac ADTS, .mp3, .ac3 y .mp4/fMP4 locales), para sincronizar los subtítulos con
/// la voz en el iPhone sin PC. Un .mp4 en internet no se lee por rangos aquí (sí las listas HLS, que se bajan por trozos).
/// </summary>
public sealed class AudioDecoder : IAudioDecoder
{
    public Task<float[]?> DecodeFileAsync(string path, CancellationToken ct) => Task.Run(() => Decode(path), ct);

    public Task<float[]?> DecodeUrlAsync(Uri url, IReadOnlyDictionary<string, string> headers, double at, double length, CancellationToken ct) =>
        Task.FromResult<float[]?>(null);

    private static float[]? Decode(string path)
    {
        using var file = new AVAudioFile(NSUrl.FromFilename(path), out var error);
        if (error is not null || file.Length <= 0) return null;
        var format = file.ProcessingFormat;
        var channels = (int)format.ChannelCount;
        var rate = format.SampleRate;
        using var buffer = new AVAudioPcmBuffer(format, (uint)Math.Min(file.Length, (long)(rate * 600)));
        if (buffer is null || !file.ReadIntoBuffer(buffer, out error) || error is not null) return null;
        var frames = (int)buffer.FrameLength;
        var mono = new float[frames];
        // FloatChannelData: un puntero por canal (formato de proceso: float sin intercalar).
        var channelsData = buffer.FloatChannelData;
        if (channelsData == IntPtr.Zero) return null;
        var samples = new float[frames];
        for (var c = 0; c < channels; c++)
        {
            System.Runtime.InteropServices.Marshal.Copy(System.Runtime.InteropServices.Marshal.ReadIntPtr(channelsData, c * IntPtr.Size), samples, 0, frames);
            for (var f = 0; f < frames; f++) mono[f] += samples[f] / channels;
        }
        if (Math.Abs(rate - 16000) < 1) return mono;
        var ratio = rate / 16000.0;
        var result = new float[(int)(frames / ratio)];
        for (var i = 0; i < result.Length; i++)
        {
            int start = (int)(i * ratio), end = Math.Min(frames, Math.Max(start + 1, (int)((i + 1) * ratio)));
            var sum = 0f;
            for (var k = start; k < end; k++) sum += mono[k];
            result[i] = sum / (end - start);
        }
        return result;
    }
}

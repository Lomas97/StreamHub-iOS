namespace StreamHub.Services;

/// <summary>Velocidad y desfase que llevan unos subtítulos al vídeo: tiempo en el vídeo = tiempo del subtítulo × Rate + Shift.</summary>
public sealed record SpeechSyncResult(double Rate, double Shift);

/// <summary>
/// El encaje de la sincronización con la voz, aparte de cómo se oye la voz: lo usan el PC (ffmpeg + whisper, SubtitleSpeechSync) y
/// los aparatos sin PC (móvil, Agile TV, Google TV: su propio decodificador de audio + detector de voz Silero, OnDeviceSpeech).
/// </summary>
public static class SpeechSyncMatch
{
    public const double Step = 0.1;
    public static readonly double[] Rates = [1, 23.976 / 25, 25 / 23.976];
    // Con tres trozos repartidos también se busca una velocidad cercana a 1 (subtítulos que se van separando poco a poco: un
    // español de Koddo de Amanecer en la cosecha iba 14 s tarde al principio y 37 s al final).
    private static readonly double[] FineRates = [.. Rates, .. Enumerable.Range(-20, 41).Where(k => k != 0).Select(k => 1 + k * 0.0005)];

    /// <summary>
    /// Dos pasadas: un trozo de 90 s con mucho diálogo hacia la mitad da la velocidad y el desfase aproximados; luego dos de 75 s
    /// donde los subtítulos dicen que se habla (ya en el tiempo del vídeo). segments(at, length) dice dónde se habla en ese trozo
    /// (tiempos del vídeo); null si no se pudo oír.
    /// </summary>
    public static async Task<SpeechSyncResult?> RunAsync((double Start, double End)[] list, Func<double, double, Task<double[][]?>> segments,
        string host, Action<string> log)
    {
        var span = list[^1].End;
        var windows = new List<(double At, double Length, double[][] Segments)>();
        async Task<bool> AddAsync(double at, double length)
        {
            at = Math.Max(0, Math.Round(at));
            var found = await segments(at, length) ?? await segments(at, length);
            if (found is not { Length: >= 3 }) return false;
            windows.Add((at, length, found));
            return true;
        }
        // 1.ª pasada: un trozo de 90 s con mucho diálogo hacia la mitad (si no se oye nada, otro antes).
        if (!await AddAsync(Densest(list, span * 0.42, span * 0.58, 90) - 5, 90) &&
            !await AddAsync(Densest(list, span * 0.30, span * 0.40, 90) - 5, 90))
        { log("sin voz en la mitad de " + host); return null; }
        // Sin encaje claro con un trozo, los otros dos se piden en el tiempo de los subtítulos (suele caer diálogo igual).
        var first = Match(list, windows, out _, fine: false) ?? new(1, 0);
        // 2.ª pasada: donde los subtítulos dicen que se habla, ya llevado al tiempo del vídeo.
        foreach (var (from, to) in new[] { (0.18, 0.32), (0.68, 0.82) })
            await AddAsync(Densest(list, span * from, span * to, 75) * first.Rate + first.Shift - 3, 75);
        var result = Match(list, windows, out var detail);
        log($"{windows.Count} trozos de {host}: {(result is null ? "sin encaje claro" : $"velocidad {result.Rate:0.#####}, {result.Shift:+0.0;-0.0} s")} ({detail})");
        return result;
    }

    /// <summary>Inicio (en tiempo del subtítulo) del tramo de esa longitud con más subtítulos entre from y to.</summary>
    public static double Densest((double Start, double End)[] cues, double from, double to, double length)
    {
        double best = from, most = -1;
        for (var at = from; at <= Math.Max(from, to - length); at += 15)
        {
            var talk = 0.0;
            foreach (var c in cues)
            {
                if (c.End < at) continue;
                if (c.Start > at + length) break;
                talk += Math.Min(c.End, at + length) - Math.Max(c.Start, at);
            }
            if (talk > most) { most = talk; best = at; }
        }
        return best;
    }

    /// <summary>
    /// Mejor encaje entre los tramos con voz (±1 cada 0,1 s) y los subtítulos: desfase de −90 a +90 s y tres velocidades. Tiene que
    /// destacar sobre el mejor encaje distinto (otra velocidad o a más de 5 s); si apenas mejora dejarlos como están, no se tocan.
    /// </summary>
    public static SpeechSyncResult? Match(IReadOnlyList<(double Start, double End)> cues, IReadOnlyList<(double At, double Length, double[][] Segments)> windows, out string detail,
        bool fine = true)
    {
        detail = "";
        var prepared = windows.Where(w => w.Segments.Length >= 3 && w.Length > 10).Select(w =>
        {
            var n = (int)Math.Round(w.Length / Step);
            var z = new sbyte[n];
            Array.Fill(z, (sbyte)-1);
            foreach (var s in w.Segments)
                for (var i = Math.Max(0, (int)Math.Floor((s[0] - w.At) / Step)); i < Math.Min(n, (int)Math.Ceiling((s[1] - w.At) / Step)); i++) z[i] = 1;
            return (w.At, z);
        }).ToArray();
        if (prepared.Length == 0 || cues.Count == 0) return null;
        var marks = new sbyte[(int)Math.Ceiling((cues.Max(c => c.End) + 200) / Step)];
        Array.Fill(marks, (sbyte)-1);
        foreach (var c in cues)
            for (var i = (int)Math.Floor(c.Start / Step); i < Math.Ceiling(c.End / Step) && i < marks.Length; i++) if (i >= 0) marks[i] = 1;
        var results = new List<(double Rate, double Shift, int Score)>();
        // La velocidad fina solo con trozos repartidos por la película (con uno solo, cualquier velocidad encaja igual).
        var spread = windows.Count >= 2 && windows.Max(w => w.At) - windows.Min(w => w.At) > 1200;
        foreach (var rate in fine && spread ? FineRates : Rates)
            for (var k = -900; k <= 900; k++)
            {
                var shift = k * Step;
                var score = 0;
                foreach (var (at, z) in prepared)
                    for (var i = 0; i < z.Length; i++)
                    {
                        var index = (int)Math.Floor((at + i * Step - shift) / rate / Step);
                        score += z[i] * (index >= 0 && index < marks.Length ? marks[index] : -1);
                    }
                results.Add((rate, Math.Round(shift, 1), score));
            }
        results.Sort((a, b) => b.Score.CompareTo(a.Score));
        var best = results[0];
        // Rival: el mejor encaje que pone los subtítulos en otro sitio (más de 5 s en alguno de los trozos oídos).
        var middles = prepared.Select(p => p.At + p.z.Length * Step / 2).ToArray();
        var rival = results.FirstOrDefault(r => middles.Any(m => Math.Abs((m - r.Shift) / r.Rate - (m - best.Shift) / best.Rate) > 5));
        var plain = results.First(r => r.Rate == 1 && Math.Abs(r.Shift) < 0.05);
        detail = $"{best.Score} frente a {rival.Score}, sin ajuste {plain.Score}";
        // El margen crece con lo que se ha oído: 40 puntos (4 s) con un trozo de 90 s.
        var margin = 40 * Math.Max(1, prepared.Sum(p => p.z.Length) / 900.0) * 0.6;
        if (best.Score <= 0 || best.Score - rival.Score < margin) return null;
        if (best.Score - plain.Score < margin * 0.75) return new(1, 0);
        return new(Math.Round(best.Rate, 5), best.Shift);
    }
}

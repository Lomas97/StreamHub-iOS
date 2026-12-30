namespace StreamHub.Mobile;

/// <summary>Fila del widget «Continuar viendo» (Android) y de los accesos rápidos del icono (iPhone).</summary>
public sealed record HomeWidgetItem(string Key, string Title, string Subtitle, double Percent, string? Poster);

/// <summary>Lo publica cada plataforma: en Android actualiza el widget; en iPhone, los accesos rápidos del icono.</summary>
public interface IHomeWidget
{
    void Publish(IReadOnlyList<HomeWidgetItem> items);
}

/// <summary>Petición de abrir un título desde el widget o un acceso rápido («tv:1399:1:3», «movie:603»).</summary>
public static class HomeLaunch
{
    private static string? pending;
    public static event Action? Requested;
    /// <summary>Prueba en el simulador: lo que se abre con «:play» empieza a reproducirse solo también en el móvil.</summary>
    public static bool AutoPlay { get; set; }
    public static string? Server { get; set; }

    public static void Request(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        pending = key;
        Requested?.Invoke();
    }

    public static string? Take() => Interlocked.Exchange(ref pending, null);
}

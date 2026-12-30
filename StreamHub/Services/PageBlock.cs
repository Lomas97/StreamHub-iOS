using System.Text.RegularExpressions;

namespace StreamHub.Services;

/// <summary>Qué devuelve la página de un servidor: el vídeo o el motivo por el que no se puede reproducir sola.</summary>
internal enum PageBlockKind
{
    Disponible,
    RecaptchaV2,
    RecaptchaV3,
    RecaptchaEnterprise,
    HCaptcha,
    CloudflareChallenge,
    DdosGuard,
    Prohibido403,
    Limite429,
    CuotaAgotada,
    ErrorProveedor,
    Desconocido
}

/// <summary>
/// Clasifica la respuesta de un servidor (estado HTTP, cabeceras y el principio del HTML). Solo detecta: StreamHub no resuelve
/// verificaciones ni fabrica tokens; un servidor que pide una verificación la hace la persona (en el PC, la tele o el móvil) o se
/// pasa al siguiente. Lo usan el diagnóstico de Proveedores y la captura del directo (la misma lista de señales en JavaScript).
/// </summary>
internal static partial class PageBlock
{
    /// <summary>Clave corta (la que escribe el escritorio en la marca «verificacion» y lee la tele).</summary>
    internal static string Code(PageBlockKind kind) => kind switch
    {
        PageBlockKind.RecaptchaV2 => "recaptcha-v2",
        PageBlockKind.RecaptchaV3 => "recaptcha-v3",
        PageBlockKind.RecaptchaEnterprise => "recaptcha-enterprise",
        PageBlockKind.HCaptcha => "hcaptcha",
        PageBlockKind.CloudflareChallenge => "cloudflare",
        PageBlockKind.DdosGuard => "ddos-guard",
        PageBlockKind.Prohibido403 => "http-403",
        PageBlockKind.Limite429 => "http-429",
        PageBlockKind.CuotaAgotada => "cuota",
        PageBlockKind.ErrorProveedor => "error-proveedor",
        PageBlockKind.Disponible => "disponible",
        _ => "desconocido"
    };

    internal static PageBlockKind? FromCode(string? code) =>
        Enum.GetValues<PageBlockKind>().Cast<PageBlockKind?>().FirstOrDefault(kind => Code(kind!.Value) == code?.Trim());

    internal static string Label(PageBlockKind kind) => kind switch
    {
        PageBlockKind.RecaptchaV2 => "reCAPTCHA v2",
        PageBlockKind.RecaptchaV3 => "reCAPTCHA v3",
        PageBlockKind.RecaptchaEnterprise => "reCAPTCHA Enterprise",
        PageBlockKind.HCaptcha => "hCaptcha",
        PageBlockKind.CloudflareChallenge => "verificación de Cloudflare",
        PageBlockKind.DdosGuard => "verificación de DDoS-Guard",
        PageBlockKind.Prohibido403 => "acceso denegado (HTTP 403)",
        PageBlockKind.Limite429 => "demasiadas peticiones (HTTP 429)",
        PageBlockKind.CuotaAgotada => "cuota del servidor agotada",
        PageBlockKind.ErrorProveedor => "página de error del servidor",
        PageBlockKind.Disponible => "vídeo disponible",
        _ => "sin vídeo reconocible"
    };

    /// <summary>Pide una verificación que solo puede hacer una persona.</summary>
    internal static bool NeedsPerson(PageBlockKind kind) => kind is PageBlockKind.RecaptchaV2 or PageBlockKind.RecaptchaV3 or
        PageBlockKind.RecaptchaEnterprise or PageBlockKind.HCaptcha or PageBlockKind.CloudflareChallenge or PageBlockKind.DdosGuard;

    /// <summary>No sirve ahora: hay que pasar al siguiente servidor.</summary>
    internal static bool Unavailable(PageBlockKind kind) => kind is not PageBlockKind.Disponible and not PageBlockKind.Desconocido;

    internal static PageBlockKind Classify(int status, Func<string, string?> header, string? body)
    {
        body ??= "";
        var server = header("Server") ?? "";
        var cookies = header("Set-Cookie") ?? "";
        // Primero las verificaciones: Cloudflare y DDoS-Guard responden 403/503 con su página.
        if ((header("cf-mitigated") ?? "").Contains("challenge", StringComparison.OrdinalIgnoreCase) || CloudflareBody().IsMatch(body))
            return PageBlockKind.CloudflareChallenge;
        if (server.Contains("ddos-guard", StringComparison.OrdinalIgnoreCase) && (status is 403 or 503 || DdosGuardBody().IsMatch(body)) ||
            DdosGuardBody().IsMatch(body) || cookies.Contains("__ddg", StringComparison.Ordinal) && status is 403 or 503)
            return PageBlockKind.DdosGuard;
        if (RecaptchaEnterprise().IsMatch(body)) return PageBlockKind.RecaptchaEnterprise;
        if (HCaptchaBody().IsMatch(body)) return PageBlockKind.HCaptcha;
        if (RecaptchaV3().IsMatch(body) && !RecaptchaWidget().IsMatch(body)) return PageBlockKind.RecaptchaV3;
        if (RecaptchaWidget().IsMatch(body) || RecaptchaScript().IsMatch(body)) return PageBlockKind.RecaptchaV2;
        if (status == 429) return PageBlockKind.Limite429;
        if (QuotaBody().IsMatch(body)) return PageBlockKind.CuotaAgotada;
        if (status == 403) return PageBlockKind.Prohibido403;
        if (status is 404 or 410 || status >= 500 || ProviderErrorBody().IsMatch(body)) return PageBlockKind.ErrorProveedor;
        if (status is >= 200 and < 300 && VideoBody().IsMatch(body)) return PageBlockKind.Disponible;
        return PageBlockKind.Desconocido;
    }

    [GeneratedRegex(@"challenges\.cloudflare\.com|cf-chl-|cf_chl_|id=""challenge-form""|<title>\s*Just a moment|cf-turnstile", RegexOptions.IgnoreCase)]
    private static partial Regex CloudflareBody();
    [GeneratedRegex(@"ddos-guard\.net|check\.ddos-guard|DDoS-Guard</title>|ddg-captcha|__ddg\d?_", RegexOptions.IgnoreCase)]
    private static partial Regex DdosGuardBody();
    [GeneratedRegex(@"recaptcha/enterprise\.js|grecaptcha\.enterprise", RegexOptions.IgnoreCase)]
    private static partial Regex RecaptchaEnterprise();
    [GeneratedRegex(@"hcaptcha\.com/1/api\.js|class=""h-captcha""|js\.hcaptcha\.com", RegexOptions.IgnoreCase)]
    private static partial Regex HCaptchaBody();
    [GeneratedRegex(@"recaptcha/api\.js\?[^""'>]*render=(?!explicit)[A-Za-z0-9_-]{20,}|grecaptcha\.execute\(", RegexOptions.IgnoreCase)]
    private static partial Regex RecaptchaV3();
    [GeneratedRegex(@"class=""g-recaptcha""|grecaptcha\.render\(|data-sitekey=", RegexOptions.IgnoreCase)]
    private static partial Regex RecaptchaWidget();
    [GeneratedRegex(@"google\.com/recaptcha/api\.js|recaptcha\.net/recaptcha/api\.js", RegexOptions.IgnoreCase)]
    private static partial Regex RecaptchaScript();
    [GeneratedRegex(@"quota (has been )?exceeded|bandwidth (limit )?exceeded|traffic limit|download limit reached|daily limit|l[ií]mite (diario|de (descargas|tr[aá]fico|cuota))|cuota (agotada|superada)", RegexOptions.IgnoreCase)]
    private static partial Regex QuotaBody();
    [GeneratedRegex(@"file (was )?(not found|deleted|removed)|video (not found|is not available|has been (deleted|removed))|file is no longer available|archivo (no (encontrado|disponible)|eliminado)|v[ií]deo (no (encontrado|disponible)|eliminado)|<title>\s*(404|Not Found|Error)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ProviderErrorBody();
    [GeneratedRegex(@"<video\b|\.m3u8|\.mp4\b|jwplayer\(|sources\s*:\s*\[|file\s*:\s*[""']https?://", RegexOptions.IgnoreCase)]
    private static partial Regex VideoBody();
}

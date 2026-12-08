using System.Security.Cryptography;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.Features;
using QRCoder;
using StreamHub.Data;

namespace StreamHub.Services;

internal static class ServerSettingsEndpoint
{
    internal const string Path = "/ajustes/servidor";

    internal static async Task<IResult> HandleAsync(HttpContext context, string action, LanServer server,
        ServerTransfer transfer, IProfileService profiles, IAntiforgery antiforgery, LibrarySyncLinks links)
    {
        if (!LocalAccess.IsLocal(context)) return Results.NotFound();
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        var upload = action == "importar";
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } body)
            body.MaxRequestBodySize = upload ? ServerTransfer.UploadLimit + 65536 : 8192;
        try { await antiforgery.ValidateRequestAsync(context); }
        catch (AntiforgeryValidationException) { return Results.BadRequest(); }
        try
        {
            var form = await context.Request.ReadFormAsync(context.RequestAborted);
            var address = form["address"].ToString();
            switch (action)
            {
                case "vincular-biblioteca":
                case "desvincular-biblioteca":
                    if (!int.TryParse(form["localProfile"], out var localProfile) || localProfile <= 0 ||
                        !await links.SetAsync(localProfile, action == "vincular-biblioteca" ? form["pairing"].ToString() : null,
                            context.RequestAborted))
                        return Redirect("vinculo-invalido", "sincronizar");
                    return Redirect("vinculo-guardado", "sincronizar");
                case "estado":
                    server.SetEnabled(form["enabled"] == "true");
                    return Redirect("reiniciar");
                case "movil":
                    var id = form["profile"].ToString();
                    if (!(await profiles.GetProfilesAsync(context.RequestAborted)).Any(profile => profile.SyncId == id))
                        return Results.BadRequest();
                    var code = server.NewMobileCode(address, id);
                    using (var qr = QRCodeGenerator.GenerateQrCode(code, QRCodeGenerator.ECCLevel.M))
                    using (var renderer = new PngByteQRCode(qr))
                        return Results.Content(Page(code, Convert.ToBase64String(renderer.GetGraphic(5))), "text/html; charset=utf-8");
                case "ordenador":
                    return Results.File(System.Text.Encoding.UTF8.GetBytes(server.NewPcCode(address)),
                        "application/octet-stream", "Mi-StreamHub.streamhub-pc");
                case "exportar":
                    var password = form["password"].ToString();
                    if (password != form["confirmation"].ToString()) return Redirect("contraseñas");
                    var output = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"streamhub-{Guid.NewGuid():N}.copia");
                    try
                    {
                        await transfer.DownloadAsync(output, password);
                        var file = new FileStream(output, FileMode.Open, FileAccess.Read, FileShare.Read,
                            4096, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
                        return Results.File(file, "application/octet-stream", $"StreamHub-{DateTime.Today:yyyy-MM-dd}.copia");
                    }
                    catch { File.Delete(output); throw; }
                case "importar":
                    if (form["confirmed"] != "yes" || form.Files.GetFile("backup") is not { Length: > 0 and <= ServerTransfer.UploadLimit } entry)
                        return Redirect("archivo");
                    await using (var input = entry.OpenReadStream())
                        await transfer.StageAsync(input, form["password"].ToString());
                    return Redirect("pendiente");
                case "cancelar":
                    await transfer.CancelAsync();
                    return Redirect("cancelada");
                default: return Results.NotFound();
            }
        }
        catch (CryptographicException) { return Redirect("descifrar", "copias"); }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or
            InvalidOperationException or System.Text.Json.JsonException or Microsoft.Data.Sqlite.SqliteException)
        { return Redirect("fallo", action is "movil" or "ordenador" ? "dispositivos" :
            action is "vincular-biblioteca" or "desvincular-biblioteca" ? "sincronizar" : action == "estado" ? null : "copias"); }
    }

    private static IResult Redirect(string status, string? panel = null) =>
        Results.LocalRedirect($"{Path}?estado={Uri.EscapeDataString(status)}" + (panel is null ? "" : $"&panel={panel}"));

    private static string Page(string code, string png) => $$"""
        <!doctype html><html lang="es"><meta charset="utf-8"><meta name="viewport" content="width=device-width">
        <title>Vincular iPhone · StreamHub</title>
        <body style="margin:clamp(20px,7vw,74px);background:#10151d;color:#f4faf8;font:17px system-ui">
          <main style="max-width:600px"><a style="color:#89f0c0" href="{{Path}}?panel=dispositivos">← Dispositivos</a>
          <h1>Vincular el iPhone</h1>
          <p>En el iPhone, abre StreamHub → Ajustes → Datos y sincronización → Escanear QR.</p>
          <img width="300" height="300" style="max-width:100%;height:auto;image-rendering:pixelated" alt="QR de vinculación"
              src="data:image/png;base64,{{png}}">
          <p><label>Alternativa si no puedes usar la cámara<br>
          <textarea readonly rows="4" style="width:100%;max-width:580px" autocomplete="off">{{HtmlEncoder.Default.Encode(code)}}</textarea></label></p>
          <p>Este código da acceso a este perfil. Si lo vuelves a generar, los iPhone vinculados a ese perfil tendrán que escanearlo de nuevo.</p>
          </main>
        </body></html>
        """;
}

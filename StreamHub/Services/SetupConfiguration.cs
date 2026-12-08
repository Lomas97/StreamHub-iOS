using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Antiforgery;

namespace StreamHub.Services;

internal sealed class SetupConfiguration(IConfigurationRoot configuration, string path)
{
    private readonly SemaphoreSlim writeLock = new(1);

    internal bool HasCatalog => Has("Tmdb:ApiToken");
    internal bool HasSubDl => Has("SubDL:ApiKey");
    internal bool HasOpenSubtitles => Has("OpenSubtitles:ApiKey") &&
        (Has("OpenSubtitles:Token") || (Has("OpenSubtitles:Username") && Has("OpenSubtitles:Password")));

    private bool Has(string key) => !string.IsNullOrWhiteSpace(configuration[key]);

    internal static async Task<IResult> SaveStepAsync(HttpContext context, IAntiforgery antiforgery,
        SetupConfiguration setup, IHttpClientFactory clients)
    {
        if (!context.Request.HasFormContentType || !await antiforgery.IsRequestValidAsync(context))
            return Results.BadRequest();

        var ct = context.RequestAborted;
        var form = await context.Request.ReadFormAsync(ct);
        var step = form["paso"].ToString();
        var key = form["clave"].ToString().Trim();
        var username = form["usuario"].ToString().Trim();
        var password = form["contrasena"].ToString();
        if (step is not ("1" or "2") || (step == "2" && !setup.HasCatalog))
            return Results.Redirect("/inicializacion");

        IResult Failure(string error) => Results.Redirect($"/inicializacion?paso={step}&error={error}");
        var openSubtitles = form["servicio"] == "opensubtitles";
        if (key.Length is 0 or > 4096 || key.Any(char.IsWhiteSpace) ||
            (step == "2" && openSubtitles && (username.Length is 0 or > 256 || password.Length is 0 or > 1024)))
            return Failure("datos");

        if (step == "1")
        {
            if (setup.HasCatalog) return Results.Redirect("/inicializacion?paso=2");
            using var client = clients.CreateClient("SetupTmdb");
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.themoviedb.org/3/configuration");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            try
            {
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    return Failure("clave");
                if (!response.IsSuccessStatusCode) return Failure("conexion");
            }
            catch (HttpRequestException) { return Failure("conexion"); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Failure("conexion"); }
        }
        else if (form["servicio"] != "subdl" && !openSubtitles) return Failure("datos");

        try
        {
            await setup.writeLock.WaitAsync(ct);
            try
            {
                if (step == "1" && !setup.HasCatalog)
                    await setup.WriteAsync("Tmdb", new() { ["ApiToken"] = key }, ct);
                else if (step == "2" && openSubtitles && !setup.HasOpenSubtitles)
                    await setup.WriteAsync("OpenSubtitles", new() { ["ApiKey"] = key, ["Username"] = username, ["Password"] = password }, ct);
                else if (step == "2" && !openSubtitles && !setup.HasSubDl)
                    await setup.WriteAsync("SubDL", new() { ["ApiKey"] = key }, ct);
            }
            finally { setup.writeLock.Release(); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return Failure("guardar");
        }

        return Results.Redirect("/inicializacion?paso=2" + (step == "2" ? "&guardado=true" : ""));
    }

    private async Task WriteAsync(string section, Dictionary<string, string> entries, CancellationToken ct)
    {
        var options = new JsonNodeOptions { PropertyNameCaseInsensitive = true };
        var settings = File.Exists(path)
            ? JsonNode.Parse(await File.ReadAllTextAsync(path, ct), options,
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) as JsonObject
                ?? throw new JsonException()
            : new JsonObject(options);
        var target = settings[section] as JsonObject ?? new JsonObject(options);
        foreach (var (name, value) in entries) target[name] = value;
        if (target.Parent is null) settings[section] = target;

        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), ct);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(temporary, path, overwrite: true);
            configuration.Reload();
        }
        finally { File.Delete(temporary); }
    }
}

using StreamHub.Services;

namespace StreamHub.Mobile;

/// <summary>
/// Solo lo registra StreamHub TV (la app de Agile TV / Android TV). En el móvil no existe, así que nada de este archivo se
/// ve ni cambia allí: <see cref="Main.Tv"/> es false y todo sigue igual.
/// </summary>
public interface ITvShell
{
    /// <summary>Dirección de la tele en la red de casa (https://IP:5444/), o null si no hay red.</summary>
    string? Address { get; }
    /// <summary>Código para vincular el móvil con esta tele: el QR (SVG) y el mismo código en texto.</summary>
    (string Svg, string Text)? PhonePairing(int profile);
    /// <summary>Móviles vinculados con este perfil de la tele.</summary>
    IReadOnlyList<string> Phones(int profile);
    void ForgetPhones(int profile);
    /// <summary>Algo ha cambiado (un móvil se ha vinculado, la tele ha recibido el vínculo con el PC…): repintar.</summary>
    event Action? Changed;
}

public sealed partial class Main
{
    private ITvShell? TvShell => Services.GetService(typeof(ITvShell)) as ITvShell;
    /// <summary>Esta app es la de la tele (mando, «¿Quién está viendo?», selector de idioma y servidor de tele).</summary>
    internal bool Tv => TvShell is not null;
    private bool tvProfilesOpen, tvShellHooked;

    private void TvFirstRender()
    {
        if (TvShell is not { } shell || tvShellHooked) return;
        tvShellHooked = true;
        tvProfilesOpen = true;
        shell.Changed += TvChanged;
        StateHasChanged();
    }

    private void TvChanged() => _ = InvokeAsync(StateHasChanged);

    private void TvDispose()
    {
        if (tvShellHooked && TvShell is { } shell) shell.Changed -= TvChanged;
    }

    private void OpenTvProfiles() => tvProfilesOpen = true;

    private async Task TvSelectProfileAsync(int id)
    {
        tvProfilesOpen = false;
        if (State.Data.Profiles.All(item => item.Id != id)) return;
        if (id != State.Profile.Id)
        {
            await State.ChangeAsync(data => data.ProfileId = id);
            syncAddress = null;
            syncStatus = null;
            pendingSyncProfile = null;
        }
        await HomeAsync();
    }

    private async Task TvCreateProfileAsync(TvNewProfile profile)
    {
        var name = profile.Name.Trim();
        if (name.Length == 0) name = $"Perfil {State.Data.Profiles.Max(item => item.Id) + 1}";
        if (name.Length > 40) name = name[..40];
        var language = PlaybackLanguage.IsPreference(profile.Language) ? profile.Language : "es-ES";
        var created = 0;
        await State.ChangeAsync(data =>
        {
            created = data.Profiles.Max(item => item.Id) + 1;
            data.Profiles.Add(new(created, name, AvatarKey: profile.Color, PreferredPlaybackLanguage: language));
            data.ProfileId = created;
        });
        await TvSelectProfileAsync(created);
    }

    // Servidores que piden «No soy un robot» antes del vídeo: en la tele van detrás de los que arrancan solos.
    private static readonly string[] VerificationHosts = ["powvideo", "powwideo", "streamplay", "straemplay"];

    internal static bool AsksVerification(PlaybackSource option) =>
        VerificationHosts.Any(host =>
            (option.Url?.IdnHost.Contains(host, StringComparison.OrdinalIgnoreCase) ?? false) ||
            (option.Provider?.Contains(host, StringComparison.OrdinalIgnoreCase) ?? false));

    /// <summary>Orden en la tele: el idioma del perfil (castellano) primero; dentro de cada idioma, primero los servidores
    /// que no piden verificación. Latino y VOSE siguen en la lista, detrás.</summary>
    private PlaybackSource[] TvOrder(PlaybackSource[] sorted)
    {
        if (!Tv) return sorted;
        return [.. sorted.Select((option, index) => (option, index))
            .OrderBy(x => GroupFor(x.option) == preferredAudio ? 0 : GroupFor(x.option) == MobilePlaybackOrder.InPlayer ? 1 : 2)
            .ThenBy(x => AsksVerification(x.option))
            .ThenBy(x => ServerKnownBad(x.option))
            .ThenBy(x => x.index)
            .Select(x => x.option)];
    }

    private string TvSourceNote(PlaybackSource option)
    {
        var issue = option.Url is { } url ? rejected.GetValueOrDefault(url) : null;
        issue ??= HealthNote(option);
        return string.Join(" · ", new[] { option.Quality, ServerCheckNote(option), issue }.Where(v => !string.IsNullOrWhiteSpace(v)));
    }

    private IReadOnlyList<TvSourceGroup> TvSourceGroups() =>
        [.. Groups.OrderByDescending(group => group.Code == preferredAudio)
            .Select(group => new TvSourceGroup(group.Code, group.Code == "server" ? "Idioma en el servidor" : group.Label,
                [.. options.Select((item, index) => (item, index)).Where(x => GroupFor(x.item) == group.Code)
                    .Select(x => new TvSourceChoice(x.index, SourceName(x.item), TvSourceNote(x.item), AsksVerification(x.item),
                        ServerKnownBad(x.item) || x.item.Url is { } address && rejected.ContainsKey(address)))]))
            .Where(group => group.Choices.Count > 0)];

    // ───── En el móvil: vincular StreamHub TV (la app de la tele) y compartir con ella la biblioteca del PC ─────
    private string? teleAddress, teleStatus;
    private bool teleBusy;

    /// <summary>«el PC» o «la tele»: con quién está ahora el mando del móvil.</summary>
    private string RemoteDevice => LibrarySync.RemoteOnTele ? "la tele" : "el PC";

    private async Task LoadTeleLinkAsync() => teleAddress = await LibrarySync.TeleAddressAsync(State.Profile.Id);

    private async Task ScanTeleAsync()
    {
        if (teleBusy || scanningQr || Services.GetService(typeof(IPairingScanner)) is not IPairingScanner scanner) return;
        var profile = State.Profile.Id;
        scanningQr = true;
        try
        {
            var code = await scanner.ScanAsync();
            if (code is null || profile != State.Profile.Id) return;
            teleBusy = true;
            teleStatus = "Conectando con la tele…";
            StateHasChanged();
            var result = await LibrarySync.ConfigureTeleAsync(profile, code);
            teleStatus = result.Message;
            if (result.Succeeded) teleAddress = result.Address;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { teleStatus = "El lector de QR no respondió."; }
        finally { scanningQr = false; teleBusy = false; }
    }

    private async Task ShareLibraryWithTeleAsync()
    {
        if (teleBusy || scanningQr || Services.GetService(typeof(IPairingScanner)) is not IPairingScanner scanner) return;
        var profile = State.Profile.Id;
        scanningQr = true;
        try
        {
            var code = await scanner.ScanAsync();
            if (code is null || profile != State.Profile.Id) return;
            teleBusy = true;
            teleStatus = "Enviando el código del PC a la tele…";
            StateHasChanged();
            teleStatus = (await LibrarySync.ShareLibraryWithTeleAsync(profile, code)).Message;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { teleStatus = "El lector de QR no respondió."; }
        finally { scanningQr = false; teleBusy = false; }
    }

    private string? telePairing;

    private async Task PasteTeleAsync()
    {
        if (teleBusy || string.IsNullOrWhiteSpace(telePairing)) return;
        teleBusy = true;
        teleStatus = "Conectando con la tele…";
        try
        {
            var result = await LibrarySync.ConfigureTeleAsync(State.Profile.Id, telePairing.Trim());
            teleStatus = result.Message;
            if (result.Succeeded) { teleAddress = result.Address; telePairing = null; }
        }
        finally { teleBusy = false; }
    }

    private async Task LaunchToTeleAsync()
    {
        if (detail is null || launchBusy) return;
        launchBusy = true;
        launchMessage = "Enviando a la tele…";
        var series = detailType == "tv";
        var result = await LibrarySync.LaunchTeleAsync(State.Profile.Id, detailType, detail.Id,
            series ? Math.Max(season, 1) : 0, series ? Math.Max(episode, 1) : 0, CancellationToken.None);
        launchMessage = result.Message;
        launchBusy = false;
        if (result.Succeeded) { launchOpen = false; notice = result.Message; }
    }

    private async Task DisconnectTeleAsync()
    {
        if (teleBusy) return;
        await LibrarySync.DisconnectTeleAsync(State.Profile.Id);
        teleAddress = null;
        teleStatus = "Tele olvidada en este móvil.";
    }
}

public sealed record TvNewProfile(string Name, string Language, string Color);
public sealed record TvSourceChoice(int Index, string Name, string Note, bool AsksVerification, bool Failing);
public sealed record TvSourceGroup(string Code, string Label, IReadOnlyList<TvSourceChoice> Choices);

using StreamHub.Services;

namespace StreamHub.Mobile;

public partial class Main
{
    private bool launchOpen, launchBusy;
    private string? launchMessage;
    private IReadOnlyList<MobileLibrarySync.Device> launchDevices = [];
    private IReadOnlyList<MobileLibrarySync.LaunchServer> launchServers = [];
    private string launchServer = "";

    /// <summary>Abre «Lanzar a…»: busca los StreamHub del wifi y marca el PC vinculado a este perfil.</summary>
    private async Task OpenLaunchAsync()
    {
        launchOpen = true;
        launchBusy = true;
        launchMessage = "Buscando dispositivos en el wifi…";
        launchDevices = [];
        StateHasChanged();
        teleAddress = await LibrarySync.TeleAddressAsync(State.Profile.Id);
        try
        {
            launchDevices = await LibrarySync.DiscoverAsync(State.Profile.Id, CancellationToken.None);
            launchMessage = launchDevices.Count == 0
                ? "No se encontró ningún dispositivo. Comprueba que el PC está encendido con StreamHub abierto y en este wifi."
                : launchDevices.Any(d => d.Linked) ? null : "Ninguno está vinculado a este perfil: vincula el PC con su QR en Ajustes.";
        }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or InvalidOperationException)
        { launchMessage = "No se pudo buscar en el wifi (revisa el permiso de red local)."; }
        launchBusy = false;
        launchServer = "";
        launchServers = launchDevices.Any(d => d.Linked) && detail is not null
            ? await LibrarySync.LaunchServersAsync(State.Profile.Id, detailType, CancellationToken.None) : [];
        StateHasChanged();
    }

    private void CloseLaunch() => launchOpen = false;

    private async Task LaunchToAsync()
    {
        if (detail is null || launchBusy) return;
        launchBusy = true;
        launchMessage = "Enviando…";
        var tv = detailType == "tv";
        var result = await LibrarySync.LaunchAsync(State.Profile.Id, detailType, detail.Id,
            tv ? Math.Max(season, 1) : 0, tv ? Math.Max(episode, 1) : 0, CancellationToken.None,
            launchServer.Length > 0 ? launchServer : null, launchServers.FirstOrDefault(item => item.Id == launchServer)?.Idioma);
        launchMessage = result.Message;
        launchBusy = false;
        if (result.Succeeded) launchOpen = false;
        if (result.Succeeded) notice = result.Message;
    }
}

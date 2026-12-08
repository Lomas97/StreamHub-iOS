using Microsoft.AspNetCore.Components;
using StreamHub.Data;
using StreamHub.Services;

namespace StreamHub.Components.Shared;

public abstract class ProfileComponentBase : ComponentBase, IDisposable
{
    [Inject] protected IActiveProfileService Active { get; set; } = default!;
    [Inject] protected NavigationManager Nav { get; set; } = default!;
    [Inject] private IServiceProvider Services { get; set; } = default!;
    protected CancellationTokenSource Cts { get; } = new();
    protected Profile? Profile => Active.Current;
    protected bool Ready { get; set; }
    protected string? Error { get; set; }
    protected virtual bool RequiresProfile => true;
    protected virtual bool RefreshOnLibrarySync => false;
    private LibrarySyncNotifications? notifications;
    private bool disposed;
    private bool refreshPending;
    private bool processingRefresh;

    protected override void OnAfterRender(bool firstRender)
    {
        if (!firstRender || !RefreshOnLibrarySync) return;
        notifications = Services.GetService<LibrarySyncNotifications>();
        if (notifications is not null) notifications.Changed += OnLibrarySync;
        Active.Changed += OnActiveProfileChanged;
    }

    private void OnLibrarySync(int profile) => _ = RefreshLibraryAsync(profile);

    private void OnActiveProfileChanged()
    {
        if (Active.Current is { } profile) OnLibrarySync(profile.Id);
    }

    private async Task RefreshLibraryAsync(int profile)
    {
        try
        {
            await InvokeAsync(async () =>
            {
                if (disposed || Profile?.Id != profile) return;
                Services.GetService<WatchlistCardState>()?.InvalidateProfile(profile);
                refreshPending = true;
                if (processingRefresh) return;
                processingRefresh = true;
                try
                {
                    while (refreshPending && !disposed && Profile is { } current)
                    {
                        refreshPending = false;
                        try
                        {
                            await LoadLibraryAsync(Cts.Token);
                            if (!disposed) StateHasChanged();
                        }
                        catch (OperationCanceledException) when (Cts.IsCancellationRequested) { }
                        catch (Exception ex)
                        {
                            Services.GetService<ILogger<ProfileComponentBase>>()?.LogWarning(ex,
                                "No se pudo actualizar la biblioteca del perfil {ProfileId}.", current.Id);
                        }
                    }
                }
                finally { processingRefresh = false; }
            });
        }
        catch (ObjectDisposedException) { }
    }

    protected override async Task OnInitializedAsync()
    {
        await Active.EnsureLoadedAsync(Cts.Token);
        if (RequiresProfile && Active.Current is null)
        {
            Nav.NavigateTo("/perfiles");
            return;
        }
        await ReloadAsync();
    }

    protected async Task ReloadAsync()
    {
        Error = null;
        try
        {
            await LoadAsync(Cts.Token);
        }
        catch (TmdbException ex)
        {
            Error = ex.Message;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Error = "Error inesperado: " + ex.GetType().Name + ": " + ex.Message;
        }
        Ready = true;
        StateHasChanged();
    }

    protected virtual Task LoadAsync(CancellationToken ct) => Task.CompletedTask;
    protected virtual Task LoadLibraryAsync(CancellationToken ct) => ReloadAsync();

    protected static string Href(string? mediaType, int id) =>
        mediaType == MediaTypes.Tv ? $"/serie/{id}" : $"/pelicula/{id}";

    public virtual void Dispose()
    {
        disposed = true;
        if (notifications is not null) notifications.Changed -= OnLibrarySync;
        if (RefreshOnLibrarySync) Active.Changed -= OnActiveProfileChanged;
        Cts.Cancel();
        Cts.Dispose();
    }
}

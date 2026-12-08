using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.JSInterop;
using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;
using Microsoft.Extensions.Options;
using StreamHub.Data;

namespace StreamHub.Services;

public interface IActiveProfileService
{
	Profile? Current { get; }
	string Language { get; }
	string Region { get; }
	event Action? Changed;

	/// <summary>Carga el perfil activo guardado en el navegador (si existe y pertenece al usuario).</summary>
	Task<Profile?> EnsureLoadedAsync(CancellationToken ct = default);
	Task SetActiveAsync(Profile? profile);
}

public class ActiveProfileService : IActiveProfileService, IDisposable
{
	private readonly IOptions<TmdbOptions> options;
	private readonly ProtectedLocalStorage storage;
	private readonly IProfileService profiles;
	private readonly ILogger<ActiveProfileService> logger;
	private readonly LibrarySyncNotifications? notifications;
	private const string StorageKey = "streamhub.profileId";
	private readonly SemaphoreSlim storageLock = new(1, 1);
	private bool _loaded;
	private bool disposed;

	public ActiveProfileService(IOptions<TmdbOptions> options, ProtectedLocalStorage storage,
		IProfileService profiles, ILogger<ActiveProfileService> logger, LibrarySyncNotifications? notifications = null)
	{
		this.options = options;
		this.storage = storage;
		this.profiles = profiles;
		this.logger = logger;
		this.notifications = notifications;
		if (notifications is not null) notifications.ProfileChanged += OnProfileSynced;
	}

	public Profile? Current { get; private set; }
	public string Language => Current?.Language ?? options.Value.DefaultLanguage;
	public string Region => Current?.Region ?? options.Value.DefaultRegion;
	public event Action? Changed;

	public async Task<Profile?> EnsureLoadedAsync(CancellationToken ct = default)
	{
		await storageLock.WaitAsync(ct);
		try
		{
			if (_loaded) return Current;

			ProtectedBrowserStorageResult<int> stored;
			try
			{
				stored = await storage.GetAsync<int>(StorageKey);
			}
			catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException)
			{
				logger.LogWarning("La selección de perfil guardada ya no se puede leer. Se solicitará elegir perfil de nuevo.");
				try { await storage.DeleteAsync(StorageKey); }
				catch (JSDisconnectedException) { }
				_loaded = true;
				return null;
			}
			catch (InvalidOperationException)
			{
				// Prerenderizado: JS no disponible todavía.
				return Current;
			}

			if (stored.Success && stored.Value > 0)
				Current = await profiles.GetAsync(stored.Value, ct);
			_loaded = true;
			return Current;
		}
		finally
		{
			storageLock.Release();
		}
	}

	public async Task SetActiveAsync(Profile? profile)
	{
		await storageLock.WaitAsync();
		try
		{
			if (profile is not null)
				profile = await profiles.GetAsync(profile.Id) ?? throw new InvalidOperationException("Perfil no disponible.");
			if (profile is null) await storage.DeleteAsync(StorageKey);
			else await storage.SetAsync(StorageKey, profile.Id);
			Current = profile;
			_loaded = true;
		}
		finally
		{
			storageLock.Release();
		}
		Changed?.Invoke();
	}

	private void OnProfileSynced(int id)
	{
		if (!disposed && Current?.Id == id) _ = ReloadSyncedProfileAsync(id);
	}

	private async Task ReloadSyncedProfileAsync(int id)
	{
		try
		{
			await storageLock.WaitAsync();
			try
			{
				if (disposed || Current?.Id != id) return;
				var latest = await profiles.GetAsync(id);
				if (disposed || latest is null) return;
				Current = latest;
			}
			finally { storageLock.Release(); }
			if (!disposed) Changed?.Invoke();
		}
		catch (System.Data.Common.DbException ex)
		{
			logger.LogDebug(ex, "No se pudo actualizar el perfil activo después de sincronizar.");
		}
	}

	public void Dispose()
	{
		disposed = true;
		if (notifications is not null) notifications.ProfileChanged -= OnProfileSynced;
	}
}

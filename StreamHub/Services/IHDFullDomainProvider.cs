namespace StreamHub.Services;

/// <summary>Resuelve dinámicamente un dominio de HDFull a partir de dominioshdfull.com.</summary>
public interface IHDFullDomainProvider
{
    Task<IReadOnlyList<Uri>> RefreshAsync(CancellationToken ct = default) => GetDomainsAsync(ct);
    Task<IReadOnlyList<Uri>> PublishedAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Uri>>([]);
    Task<Uri> GetBaseUriAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Uri>> GetDomainsAsync(CancellationToken cancellationToken = default);
}

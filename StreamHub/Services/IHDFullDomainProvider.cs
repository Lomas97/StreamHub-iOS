namespace StreamHub.Services;

/// <summary>Resuelve dinámicamente un dominio de HDFull a partir de dominioshdfull.com.</summary>
public interface IHDFullDomainProvider
{
    Task<Uri> GetBaseUriAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Uri>> GetDomainsAsync(CancellationToken cancellationToken = default);
}

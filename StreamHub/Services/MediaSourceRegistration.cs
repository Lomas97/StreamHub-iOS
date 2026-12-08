namespace StreamHub.Services;

internal static class MediaSourceRegistration
{
    internal static void AddMediaSourceProviders(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<IMediaSourceProvider, HDFullMediaSource>();
        services.AddScoped<IMediaSourceProvider, CuevanaMediaSource>();
        services.AddHttpClient<EntrePeliculasSource>(client => client.Timeout = TimeSpan.FromSeconds(8))
            .ConfigurePrimaryHttpMessageHandler(() => CuevanaHttpTransport.CreateFor("entrepeliculasyseries.nz"));
        services.AddHttpClient<LegalmenteGratisSource>(client => client.Timeout = TimeSpan.FromSeconds(8))
            .ConfigurePrimaryHttpMessageHandler(() => CuevanaHttpTransport.CreateFor("legalmentegratis.com"));
        services.AddScoped<IMediaSourceProvider>(sp => sp.GetRequiredService<EntrePeliculasSource>());
        services.AddScoped<IMediaSourceProvider>(sp => sp.GetRequiredService<LegalmenteGratisSource>());
        services.AddHttpClient<PelisflixSource>(client => client.Timeout = TimeSpan.FromSeconds(8))
            .ConfigurePrimaryHttpMessageHandler(() => CuevanaHttpTransport.CreateFor("pelisflix1.cfd"));
        services.AddScoped<IMediaSourceProvider>(sp => sp.GetRequiredService<PelisflixSource>());
        services.AddHttpClient<DoramasflixSource>(client => client.Timeout = TimeSpan.FromSeconds(7))
            .ConfigurePrimaryHttpMessageHandler(() => CuevanaHttpTransport.CreateFor(DoramasflixSource.ApiHost));
        services.AddHttpClient(DoramasflixSource.WebHost, client => client.Timeout = TimeSpan.FromSeconds(7))
            .ConfigurePrimaryHttpMessageHandler(() => CuevanaHttpTransport.CreateFor(DoramasflixSource.WebHost));
        services.AddScoped<IMediaSourceProvider>(sp => sp.GetRequiredService<DoramasflixSource>());
        services.AddScoped<IMediaSourceProvider, VidRiftSource>();
        services.AddHttpClient<KoddoSource>(client => client.Timeout = TimeSpan.FromSeconds(8))
            .ConfigurePrimaryHttpMessageHandler(() => CuevanaHttpTransport.CreateFor("koddo.to", useSecureDns: true));
        services.AddScoped<IMediaSourceProvider>(sp => sp.GetRequiredService<KoddoSource>());
        services.AddScoped<IMediaSourceProvider, RiveSource>();
        services.AddScoped<IMediaSourceProvider, ChillflixSource>();
        services.AddScoped<IMediaSourceProvider>(sp => new VidLinkEmbedSource(configuration.GetValue<bool>("ExperimentalSources:vidlink"),
            sp.GetService<RemoteConfiguration>()));
        foreach (var definition in DirectoryEmbedSource.All)
            services.AddScoped<IMediaSourceProvider>(sp => new DirectoryEmbedSource(definition,
                configuration.GetValue<bool>($"ExperimentalSources:{definition.Id}"), sp.GetService<RemoteConfiguration>()));
    }
}

using System.Globalization;

namespace StreamHub.Services;

internal static class DocumentedPlayerRoutes
{
    internal static DirectoryEmbedDefinition Chillflix { get; } = new("chillflix", "Chillflix", "https://www.chillflix.lol/player-api",
        "https://www.chillflix.pw/embed/movie/{0}?autoplay=false&watchparty=false&title=false",
        "https://www.chillflix.pw/embed/tv/{0}/{1}/{2}?autoplay=false&watchparty=false&title=false");
    internal static DirectoryEmbedDefinition VidLink { get; } = new("vidlink", "VidLink", "https://vidlink.pro/",
        "https://vidlink.pro/movie/{0}?autoplay=false", "https://vidlink.pro/tv/{0}/{1}/{2}?autoplay=false");

    internal static DirectoryEmbedDefinition Viduki { get; } = new("viduki", "Viduki", "https://www.viduki.net/",
        "https://www.viduki.net/1/movie/{0}", "https://www.viduki.net/1/tv/{0}/{1}/{2}");

    internal static DirectoryEmbedDefinition FrameXTv { get; } = new("framextv", "FrameXTV", "https://framextv.cc/api",
        "https://framextv.fun/embed/{0}?autoplay=1&muted=1", "https://framextv.fun/embed/{0}/{1}/{2}?autoplay=1&muted=1");

    internal static IReadOnlyList<DirectoryEmbedDefinition> WatchPages { get; } =
    [
        new("flystream", "FlyStream", "https://flystream.net/",
            "https://flystream.net/movie/{0}?play=1", "https://flystream.net/tv/{0}?play=1&season={1}&episode={2}"),
        new("arrowtv", "ArrowTV", "https://arrowtv.st/",
            "https://arrowtv.st/watch/movie/{0}", "https://arrowtv.st/watch/tv/{0}?season={1}&episode={2}"),
        new("meowtv", "MeowTV", "https://meowtv.ru/",
            "https://meowtv.ru/play/movie/{0}", "https://meowtv.ru/play/tv/{0}/{1}/{2}"),
        new("reelix", "Reelix", "https://reelix.ac/",
            "https://reelix.ac/watch/movie/{0}", "https://reelix.ac/watch/tv/{0}?season={1}&episode={2}"),
        // Audio en inglés con cinco servidores propios y subtítulos en muchos idiomas; no se deja meter en un marco.
        new("cinejoy", "CineJoy", "https://cinejoy.pk/",
            "https://cinejoy.pk/watch/movie/{0}", "https://cinejoy.pk/watch/tv/{0}/{1}/{2}")
    ];

    internal static IReadOnlyList<DirectoryEmbedDefinition> All { get; } =
    [
        new("vidfast", "VidFast", "https://vidfast.vc/",
            "https://vidfast.vc/movie/{0}?autoPlay=false", "https://vidfast.vc/tv/{0}/{1}/{2}?autoPlay=false"),
        new("vidcore-org", "VidCore.org", "https://vidcore.org/",
            "https://vidcore.org/embed/movie/{0}", "https://vidcore.org/embed/tv/{0}/{1}/{2}"),
        new("vidnest", "VidNest", "https://vidnest.fun/",
            "https://vidnest.fun/movie/{0}", "https://vidnest.fun/tv/{0}/{1}/{2}"),
        new("vidy", "Vidy", "https://www.vidy.st/",
            "https://www.vidy.st/movie/{0}?autoplay=true", "https://www.vidy.st/tv/{0}/{1}/{2}?autoplay=true"),
        new("vidsrc-sh", "VidSrc.sh", "https://vidsrc.sh/vidsrc/docs/",
            "https://vidsrc.sh/embed/movie/{0}?autoplay=0", "https://vidsrc.sh/embed/tv/{0}/{1}/{2}?autoplay=0"),
        new("mapple", "Mapple Player", "https://mappletv.uk/docs/getting-started/endpoints",
            "https://mapple.fun/watch/movie/{0}?autoPlay=false", "https://mapple.fun/watch/tv/{0}-{1}-{2}?autoPlay=false"),
        new("cinextream", "Cinextream API", "https://cinextream.cc/",
            "https://cinextream.cc/api/embed/movie/{0}?autoplay=false", "https://cinextream.cc/api/embed/tv/{0}/{1}/{2}?autoplay=false"),
        new("stellar", "Stellar API", "https://stellar.rip/en/api",
            "https://stellar.rip/en/watch/embed/movie/{0}?autoPlay=false", "https://stellar.rip/en/watch/embed/tv/{0}-{1}-{2}?autoPlay=false"),
        new("vidzee", "VidZee", "https://vidzee.wtf/",
            "https://player.vidzee.wtf/embed/movie/{0}", "https://player.vidzee.wtf/embed/tv/{0}/{1}/{2}"),
        new("vidbolt", "VidBolt", "https://vidbolt.pro/",
            "https://vidbolt.xyz/movie/{0}?autoPlay=false", "https://vidbolt.xyz/tv/{0}/{1}/{2}?autoPlay=false"),
        new("vidrock", "vidrock", "https://vidrock.net/",
            "https://vidrock.net/movie/{0}", "https://vidrock.net/tv/{0}/{1}/{2}"),
        new("vixsrc", "VixSrc", "https://vixsrc.to/",
            "https://vixsrc.to/movie/{0}?autoplay=false", "https://vixsrc.to/tv/{0}/{1}/{2}?autoplay=false"),
        // Varios doblajes (castellano, latino…) en su menú «Audio»: FrameAudio del escritorio pone el del perfil.
        new("vidgold", "VidGold", "https://vidgold.net/",
            "https://player.vidgold.net/embed/movie/{0}", "https://player.vidgold.net/embed/tv/{0}/{1}/{2}"),
        new("vidly", "Vidly", "https://vidly.pro/",
            "https://vidly.pro/movie/{0}", "https://vidly.pro/tv/{0}/{1}/{2}"),
        // Los servidores de Rive (rivestream.xyz) que no teníamos, con las mismas direcciones que usa su web (23/12).
        // Helium: varios idiomas; reproduce película y capítulo. VidSrc.to carga por dentro el reproductor de VidSrc.sh.
        new("helium", "Helium", "https://nxsha.space/",
            "https://nxsha.space/embed/movie/{0}?lang=es&sub=es&disable_app_ad=true&server=MhPly-[Multi-Lang]",
            "https://nxsha.space/embed/tv/{0}/{1}/{2}?lang=es&sub=es&disable_app_ad=true&server=MhPly-[Multi-Lang]"),
        new("cinezo", "Cinezo", "https://player.cinezo.live/",
            "https://player.cinezo.live/embed/movie/{0}", "https://player.cinezo.live/embed/tv/{0}/{1}/{2}"),
        new("vidsrc-to", "VidSrc.to", "https://vidsrc.to/",
            "https://vidsrc.to/embed/movie/{0}", "https://vidsrc.to/embed/tv/{0}/{1}/{2}"),
        new("vidsrc-me", "VidSrc.me", "https://vsembed.ru/",
            "https://vsembed.ru/embed/movie/{0}", "https://vsembed.ru/embed/tv/{0}/{1}/{2}"),
        new("multiembed", "MultiEmbed", "https://multiembed.mov/",
            "https://multiembed.mov/?video_id={0}&tmdb=1", "https://multiembed.mov/?video_id={0}&tmdb=1&s={1}&e={2}"),
        new("2embed", "2Embed", "https://www.2embed.cc/",
            "https://www.2embed.cc/embed/{0}", "https://www.2embed.cc/embedtv/{0}&s={1}&e={2}"),
        new("vidup", "Vidup", "https://vidup.to/",
            "https://vidup.to/movie/{0}", "https://vidup.to/tv/{0}/{1}/{2}")
    ];

    private static readonly IReadOnlyDictionary<string, DirectoryEmbedDefinition> ById =
        All.Concat([Viduki, FrameXTv, Chillflix, VidLink]).Concat(WatchPages).ToDictionary(definition => definition.Id);

    internal static DirectoryEmbedDefinition? Find(string id) => ById.GetValueOrDefault(id);

    /// <summary>Dominios originales de cada servidor documentado, para vigilar si se mudan.</summary>
    internal static IEnumerable<(string Name, string Host)> Hosts => ById.Values
        .Select(definition => (definition.Name, Host: definition.OriginalHost)).DistinctBy(item => item.Host);

    internal static bool Matches(string provider, Uri candidate, int tmdbId, int? season, int? episode)
    {
        if (tmdbId <= 0 ||
            !((season is null && episode is null) || (season is >= 0 && episode is > 0)) ||
            candidate is not { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0, Fragment.Length: 0 } ||
            Find(provider) is not { } definition)
            return false;

        var expected = definition.Address(tmdbId, season, episode);
        return candidate.IdnHost == expected.IdnHost && candidate.PathAndQuery == expected.PathAndQuery;
    }

    internal static bool PreferViewer(string id) => id is "viduki" or "vidy" or "chillflix" or "vixsrc" or "vidrock" or "vidcore-org";
}

internal sealed record DirectoryEmbedDefinition(string Id, string Name, string Documentation, string Movie, string Episode)
{
    internal string OriginalHost => new Uri(string.Format(CultureInfo.InvariantCulture, Movie, 1)).IdnHost;

    // Con el dominio nuevo si el servidor se ha mudado (ProviderDomains).
    internal Uri Address(int id, int? season, int? episode) => ProviderDomains.Map(new(season is null
        ? string.Format(CultureInfo.InvariantCulture, Movie, id)
        : string.Format(CultureInfo.InvariantCulture, Episode, id, season, episode)));
}

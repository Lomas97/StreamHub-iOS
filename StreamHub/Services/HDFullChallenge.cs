using System.Text.RegularExpressions;

namespace StreamHub.Services;

internal static class HDFullChallenge
{
    private static readonly Regex ChallengeTitle = new(
        @"<title\b[^>]*>\s*(?:Just a moment\s*(?:\.{3}|…)?|Attention Required!\s*\|\s*Cloudflare)\s*</title\s*>",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ChallengeMarkup = new(
        "/cdn-cgi/challenge-platform/[^\\s<>]*/orchestrate/chl_page/|window\\._cf_chl_opt\\b|__cf_chl_(?:tk|rt_tk)\\b|\\bid\\s*=\\s*['\"](?:challenge-form|challenge-stage|cf-chl-[\\w-]+)['\"]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static bool HasHeader(HttpResponseMessage response) =>
        response.Headers.TryGetValues("cf-mitigated", out var values) &&
        values.Any(value => value.Trim().Equals("challenge", StringComparison.OrdinalIgnoreCase));

    internal static bool HasMarkup(string html) =>
        ChallengeTitle.IsMatch(html) || ChallengeMarkup.IsMatch(html);
}

using System.Text.RegularExpressions;

namespace CodexStatusbar;

/// <summary>
/// Whether replies reach Codex through something other than the official OpenAI service. Only such a
/// route can drop the thinking signals the speed reading relies on, so only there is a missing
/// signal worth a caution; an official reply that simply did no thinking must never show one.
/// </summary>
internal static class CodexEndpoint
{
    private static readonly object Gate = new();
    private static DateTime _readAt;
    private static bool _custom;

    /// <param name="route">The provider a local gateway logged for the reply, or null when none did.</param>
    public static bool UsesProxy(string? route) =>
        string.IsNullOrWhiteSpace(route)
            ? ConfigUsesCustomEndpoint()
            : !Codex.SpeedMetrics.ResponseTimingRules.IsOfficialProvider(route);

    private static bool ConfigUsesCustomEndpoint()
    {
        lock (Gate)
        {
            if (DateTime.UtcNow - _readAt < TimeSpan.FromSeconds(30)) return _custom;
            _readAt = DateTime.UtcNow;
            try { _custom = ParseCustomEndpoint(File.ReadAllLines(CodexThemeSource.DefaultConfigPath)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return _custom;
        }
    }

    internal static bool ParseCustomEndpoint(IEnumerable<string> lines)
    {
        var section = "";
        string? provider = null;
        string? rootUrl = null;
        var providerUrls = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines)
        {
            var text = line.Trim();
            if (text.Length == 0 || text[0] == '#') continue;
            if (text[0] == '[') { section = text.Trim('[', ']', ' ', '\t'); continue; }
            var match = Regex.Match(text, "^(?<key>[A-Za-z_]+)\\s*=\\s*[\"'](?<value>[^\"']*)[\"']");
            if (!match.Success) continue;
            var key = match.Groups["key"].Value;
            var value = match.Groups["value"].Value;
            if (section.Length == 0 && key == "model_provider") provider = value;
            else if (section.Length == 0 && key == "openai_base_url") rootUrl = value;
            else if (key == "base_url" && section.StartsWith("model_providers.", StringComparison.OrdinalIgnoreCase))
                providerUrls[section["model_providers.".Length..].Trim('"', '\'')] = value;
        }
        if (provider is not null && !provider.Equals("openai", StringComparison.OrdinalIgnoreCase))
            return !providerUrls.TryGetValue(provider, out var url) || !IsOfficialUrl(url);
        return rootUrl is not null && !IsOfficialUrl(rootUrl);
    }

    private static bool IsOfficialUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && (uri.Host.Equals("openai.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".openai.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Equals("chatgpt.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".chatgpt.com", StringComparison.OrdinalIgnoreCase));
}

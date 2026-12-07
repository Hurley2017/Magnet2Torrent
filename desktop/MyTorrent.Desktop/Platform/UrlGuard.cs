namespace MyTorrent.Desktop.Platform;

/// <summary>
/// Scheme allowlist for URLs handed to the OS shell (<c>open</c>, <c>xdg-open</c>, ShellExecute).
/// Only absolute http:// and https:// URLs are permitted so callers can never launch arbitrary
/// local files, custom protocol handlers or executables through <c>OpenUrl</c>.
/// </summary>
public static class UrlGuard
{
    public static bool TryGetSafeHttpUrl(string? url, out string safeUrl)
    {
        safeUrl = string.Empty;
        if (string.IsNullOrWhiteSpace(url)) return false;

        var candidate = url.Trim();
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;
        if (string.IsNullOrEmpty(uri.Host)) return false;

        // Use the normalized, escaped form so control characters / whitespace cannot smuggle arguments.
        safeUrl = uri.AbsoluteUri;
        return true;
    }
}

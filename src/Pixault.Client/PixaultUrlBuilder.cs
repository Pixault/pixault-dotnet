using System.Security.Cryptography;
using System.Text;

namespace Pixault.Client;

/// <summary>
/// Fluent API for generating Pixault image transformation URLs.
/// </summary>
/// <example>
/// <code>
/// // Named transform (watermark locked server-side):
/// var url = images.For("tattoo", "sunset-beach")
///     .Transform("gallery")
///     .Width(800)
///     .Build();
/// // => "https://img.pixault.io/tattoo/t_gallery,w_800/sunset-beach.auto"
///
/// // Direct parameters (when allowed by project config):
/// var url = images.For("tattoo", "sunset-beach")
///     .Width(800)
///     .Quality(85)
///     .Build();
/// // => "https://img.pixault.io/tattoo/w_800,q_85/sunset-beach.auto"
/// </code>
/// </example>
public sealed class PixaultUrlBuilder
{
    private readonly string _baseUrl;
    private readonly string _project;
    private readonly string _publicId;
    private readonly string? _hmacSecret;
    private readonly List<string> _params = [];
    private string _format = "auto";
    private string? _transform;
    private long? _expiresAt;

    public PixaultUrlBuilder(string baseUrl, string project, string publicId, string? hmacSecret = null)
    {
        _baseUrl = baseUrl.TrimEnd('/');
        _project = project;
        _publicId = publicId;
        _hmacSecret = hmacSecret;
    }

    /// <summary>
    /// Applies a named transform preset. Watermark and other locked parameters
    /// are enforced server-side and cannot be stripped from the URL.
    /// Additional parameters (Width, Quality, etc.) act as overrides for
    /// unlocked preset values.
    /// </summary>
    public PixaultUrlBuilder Transform(string name)
    {
        _transform = name;
        return this;
    }

    public PixaultUrlBuilder Width(int w)
    {
        _params.Add($"w_{w}");
        return this;
    }

    public PixaultUrlBuilder Height(int h)
    {
        _params.Add($"h_{h}");
        return this;
    }

    public PixaultUrlBuilder Fit(FitMode mode)
    {
        _params.Add($"fit_{mode.ToUrlString()}");
        return this;
    }

    public PixaultUrlBuilder Quality(int q)
    {
        _params.Add($"q_{q}");
        return this;
    }

    public PixaultUrlBuilder Blur(int radius)
    {
        _params.Add($"blur_{radius}");
        return this;
    }

    public PixaultUrlBuilder Watermark(string id, WmPosition pos = WmPosition.BottomRight, int opacity = 30)
    {
        _params.Add($"wm_{id}");
        _params.Add($"wm_pos_{pos.ToUrlString()}");
        _params.Add($"wm_opacity_{opacity}");
        return this;
    }

    /// <summary>
    /// Adds an ImageSharp-powered text overlay. Spaces are encoded as plus signs;
    /// use a named transform for advanced styling and locked branding templates.
    /// </summary>
    public PixaultUrlBuilder TextOverlay(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        var encoded = Uri.EscapeDataString(text).Replace("%20", "+", StringComparison.Ordinal);
        _params.Add($"creative_{encoded}");
        return this;
    }

    public PixaultUrlBuilder Format(string fmt)
    {
        _format = fmt.TrimStart('.');
        return this;
    }

    /// <summary>
    /// Signs this URL for a limited duration using the configured HMAC secret.
    /// </summary>
    public PixaultUrlBuilder Sign(TimeSpan? validFor = null)
        => SignUntil(DateTimeOffset.UtcNow.Add(validFor ?? TimeSpan.FromHours(1)));

    /// <summary>
    /// Signs this URL with a fixed expiration time. Useful for deterministic server-side generation.
    /// </summary>
    public PixaultUrlBuilder SignUntil(DateTimeOffset expiresAt)
    {
        if (string.IsNullOrWhiteSpace(_hmacSecret))
            throw new InvalidOperationException(
                "HmacSecret must be configured before generating a signed URL.");
        if (expiresAt <= DateTimeOffset.UtcNow)
            throw new ArgumentOutOfRangeException(nameof(expiresAt), "Signed URL expiration must be in the future.");

        _expiresAt = expiresAt.ToUnixTimeSeconds();
        return this;
    }

    /// <summary>
    /// True when <paramref name="s"/> is a legacy id-shaped identifier (img_/vid_/eps_ prefix)
    /// rather than a human-readable slug/publicId. Must match the server's
    /// <c>DeliveryGrammar.IsLegacyId</c> exactly.
    /// </summary>
    /// <remarks>
    /// Null and empty are not legacy ids. The parameter is widened to <c>string?</c> deliberately:
    /// callers reach this from data, where a record with no image yields a null id, and a
    /// non-nullable <c>string</c> is a compile-time hint a nullable-oblivious caller never sees.
    /// Without this guard a null threw NullReferenceException out of <see cref="Build"/> — on
    /// 2026-08-09 one such row took all 309 barber.shop profile pages down. A URL builder should
    /// not throw over missing data.
    /// </remarks>
    private static bool IsLegacyId(string? s) =>
        !string.IsNullOrEmpty(s)
        && (s.StartsWith("img_", System.StringComparison.Ordinal)
            || s.StartsWith("vid_", System.StringComparison.Ordinal)
            || s.StartsWith("eps_", System.StringComparison.Ordinal));

    /// <summary>
    /// Builds the final CDN URL for this image transformation.
    /// </summary>
    public string Build()
    {
        var allParams = new List<string>();

        if (_transform is not null)
            allParams.Add($"t_{_transform}");

        allParams.AddRange(_params);

        if (IsLegacyId(_publicId))
        {
            // Legacy grammar: id first, transform (or "original") last.
            return SignUrl(allParams.Count == 0
                ? $"{_baseUrl}/{_project}/{_publicId}/original.{_format}"
                : $"{_baseUrl}/{_project}/{_publicId}/{string.Join(",", allParams)}.{_format}");
        }

        // Cloudinary order: transforms are a middle segment; the publicId + ext is the last
        // segment (the human filename). No transform → clean 2-segment URL.
        return SignUrl(allParams.Count == 0
            ? $"{_baseUrl}/{_project}/{_publicId}.{_format}"
            : $"{_baseUrl}/{_project}/{string.Join(",", allParams)}/{_publicId}.{_format}");
    }

    /// <summary>
    /// Generates a single <c>&lt;img&gt;</c> tag with <c>srcset</c> using auto-format negotiation.
    /// The browser picks the best width; the CDN picks the best format via <c>Vary: Accept</c>.
    /// </summary>
    public string ToImgTag(string alt, int[]? widths = null, string sizes = "100vw",
        string loading = "lazy", string? cssClass = null)
    {
        widths ??= [400, 800, 1200];
        var maxWidth = widths.Max();

        var srcset = string.Join(", ",
            widths.OrderBy(w => w).Select(w => $"{Encode(VariantUrl(w, "auto"))} {w}w"));
        var src = Encode(VariantUrl(maxWidth, "auto"));
        var cls = cssClass is not null ? $" class=\"{Encode(cssClass)}\"" : "";

        return $"<img src=\"{src}\" srcset=\"{srcset}\" sizes=\"{Encode(sizes)}\" alt=\"{Encode(alt)}\" width=\"{maxWidth}\" loading=\"{loading}\" decoding=\"async\"{cls}>";
    }

    /// <summary>
    /// Generates a <c>&lt;picture&gt;</c> element with AVIF and WebP <c>&lt;source&gt;</c> elements
    /// and a JPEG fallback <c>&lt;img&gt;</c>. Provides both format negotiation and responsive sizing.
    /// </summary>
    public string ToPictureTag(string alt, int[]? widths = null, string sizes = "100vw",
        string loading = "lazy", string? cssClass = null)
    {
        widths ??= [400, 800, 1200];
        var maxWidth = widths.Max();
        var cls = cssClass is not null ? $" class=\"{Encode(cssClass)}\"" : "";
        var encodedSizes = Encode(sizes);
        var encodedAlt = Encode(alt);

        var avifSrcset = string.Join(", ",
            widths.OrderBy(w => w).Select(w => $"{Encode(VariantUrl(w, "avif"))} {w}w"));
        var webpSrcset = string.Join(", ",
            widths.OrderBy(w => w).Select(w => $"{Encode(VariantUrl(w, "webp"))} {w}w"));
        var fallback = Encode(VariantUrl(maxWidth, "jpg"));

        return $"<picture>" +
            $"<source srcset=\"{avifSrcset}\" type=\"image/avif\" sizes=\"{encodedSizes}\">" +
            $"<source srcset=\"{webpSrcset}\" type=\"image/webp\" sizes=\"{encodedSizes}\">" +
            $"<img src=\"{fallback}\" alt=\"{encodedAlt}\" width=\"{maxWidth}\" loading=\"{loading}\" decoding=\"async\"{cls}>" +
            $"</picture>";
    }

    private string TransformSegment(int extraWidth)
    {
        var parts = new List<string>();
        if (_transform is not null) parts.Add($"t_{_transform}");
        parts.AddRange(_params);
        parts.Add($"w_{extraWidth}");
        return string.Join(",", parts);
    }

    /// <summary>
    /// Builds one width/format variant URL, branching on legacy vs. publicId grammar
    /// the same way <see cref="Build"/> does.
    /// </summary>
    private string VariantUrl(int width, string ext) =>
        SignUrl(IsLegacyId(_publicId)
            ? $"{_baseUrl}/{_project}/{_publicId}/{TransformSegment(width)}.{ext}"
            : $"{_baseUrl}/{_project}/{TransformSegment(width)}/{_publicId}.{ext}");

    private string SignUrl(string url)
    {
        if (!_expiresAt.HasValue)
            return url;

        return Sign(url, _hmacSecret!, _expiresAt.Value);
    }

    internal static string Sign(string url, string hmacSecret, long expiresAt)
    {
        var path = new Uri(url).AbsolutePath;
        var payload = Encoding.UTF8.GetBytes($"{path}:{expiresAt}");
        var key = Encoding.UTF8.GetBytes(hmacSecret);
        var signature = Convert.ToHexStringLower(HMACSHA256.HashData(key, payload));
        return $"{url}?exp={expiresAt}&sig={signature}";
    }

    private static string Encode(string value) =>
        System.Net.WebUtility.HtmlEncode(value);

    public override string ToString() => Build();
}

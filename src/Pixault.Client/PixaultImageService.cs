using Microsoft.Extensions.Options;

namespace Pixault.Client;

/// <summary>
/// Main service for generating Pixault image URLs.
/// Registered as a singleton via DI.
/// </summary>
public sealed class PixaultImageService
{
    private readonly PixaultOptions _options;
    private readonly string _publicUrl;

    public PixaultImageService(IOptions<PixaultOptions> options)
    {
        _options = options.Value;
        _publicUrl = _options.CdnUrl ?? _options.BaseUrl;
    }

    /// <summary>
    /// Creates a URL builder for the specified project and image.
    /// </summary>
    /// <param name="project">The project identifier (e.g., "barber", "tattoo")</param>
    /// <param name="publicId">The unique image identifier</param>
    public PixaultUrlBuilder For(string project, string publicId)
        => new(_publicUrl, project, publicId, _options.HmacSecret);

    /// <summary>
    /// Creates a URL builder using the default project.
    /// </summary>
    /// <param name="publicId">The unique image identifier</param>
    public PixaultUrlBuilder For(string publicId)
    {
        if (string.IsNullOrEmpty(_options.DefaultProject))
            throw new InvalidOperationException("DefaultProject must be configured when using For(publicId) without a project parameter.");

        return new PixaultUrlBuilder(_publicUrl, _options.DefaultProject, publicId, _options.HmacSecret);
    }

    /// <summary>
    /// Generates a video streaming URL for the specified project and video.
    /// </summary>
    public string VideoUrl(
        string project, string videoId, string contentType, TimeSpan? signedFor = null)
    {
        var ext = contentType switch
        {
            "video/mp4" => "mp4",
            "video/webm" => "webm",
            "video/quicktime" => "mov",
            _ => "mp4"
        };
        var url = $"{_publicUrl}/{project}/{videoId}/video.{ext}";
        if (!signedFor.HasValue)
            return url;
        if (string.IsNullOrWhiteSpace(_options.HmacSecret))
            throw new InvalidOperationException(
                "HmacSecret must be configured before generating a signed video URL.");
        if (signedFor.Value <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(
                nameof(signedFor), "Signed URL duration must be greater than zero.");

        var expiresAt = DateTimeOffset.UtcNow.Add(signedFor.Value).ToUnixTimeSeconds();
        return PixaultUrlBuilder.Sign(url, _options.HmacSecret, expiresAt);
    }
}

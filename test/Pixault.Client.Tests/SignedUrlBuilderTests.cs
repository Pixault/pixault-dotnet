using NUnit.Framework;
using Microsoft.Extensions.Options;
using Pixault.Client;

namespace Pixault.Client.Tests;

[TestFixture]
public class SignedUrlBuilderTests
{
    private const string Secret = "test-hmac-secret-key-for-testing";
    private static readonly DateTimeOffset Expiry =
        DateTimeOffset.FromUnixTimeSeconds(1893456000);

    [Test]
    public void Build_SignsPublicIdTransformationPath()
    {
        var url = new PixaultUrlBuilder(
                "https://img.pixault.io", "tattoo", "sunset-beach", Secret)
            .Width(800)
            .Format("webp")
            .SignUntil(Expiry)
            .Build();

        var uri = new Uri(url);
        var query = ParseQuery(uri.Query);
        var expected = Sign(uri.AbsolutePath, Expiry.ToUnixTimeSeconds());

        Assert.Multiple(() =>
        {
            Assert.That(uri.AbsolutePath, Is.EqualTo("/tattoo/w_800/sunset-beach.webp"));
            Assert.That(query["exp"], Is.EqualTo(Expiry.ToUnixTimeSeconds().ToString()));
            Assert.That(query["sig"], Is.EqualTo(expected));
        });
    }

    [Test]
    public void Build_SignsOriginalLegacyPath()
    {
        var url = new PixaultUrlBuilder(
                "https://img.pixault.io", "tattoo", "img_123", Secret)
            .Format("jpg")
            .SignUntil(Expiry)
            .Build();

        Assert.That(url, Does.StartWith(
            "https://img.pixault.io/tattoo/img_123/original.jpg?exp=1893456000&sig="));
    }

    [Test]
    public void PictureTag_SignsEveryResponsiveVariant()
    {
        var tag = new PixaultUrlBuilder(
                "https://img.pixault.io", "tattoo", "sunset-beach", Secret)
            .SignUntil(Expiry)
            .ToPictureTag("Sunset", widths: [400]);

        Assert.That(tag, Does.Match(@"avif\?exp=1893456000&amp;sig=[0-9a-f]{64}"));
        Assert.That(tag, Does.Match(@"webp\?exp=1893456000&amp;sig=[0-9a-f]{64}"));
        Assert.That(tag, Does.Match(@"jpg\?exp=1893456000&amp;sig=[0-9a-f]{64}"));
    }

    [Test]
    public void Sign_WithoutSecret_Throws()
    {
        var builder = new PixaultUrlBuilder(
            "https://img.pixault.io", "tattoo", "sunset-beach");

        Assert.That(() => builder.SignUntil(Expiry), Throws.InvalidOperationException);
    }

    [Test]
    public void VideoUrl_SignsRangeDeliveryPath()
    {
        var images = new PixaultImageService(Options.Create(new PixaultOptions
        {
            BaseUrl = "https://img.pixault.io",
            HmacSecret = Secret
        }));

        var url = images.VideoUrl(
            "tattoo", "vid_123", "video/mp4", TimeSpan.FromMinutes(15));
        var uri = new Uri(url);
        var query = ParseQuery(uri.Query);
        var expiry = long.Parse(query["exp"]);

        Assert.Multiple(() =>
        {
            Assert.That(uri.AbsolutePath, Is.EqualTo("/tattoo/vid_123/video.mp4"));
            Assert.That(expiry, Is.GreaterThan(DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
            Assert.That(query["sig"], Is.EqualTo(Sign(uri.AbsolutePath, expiry)));
        });
    }

    private static string Sign(string path, long expiresAt)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes($"{path}:{expiresAt}");
        var key = System.Text.Encoding.UTF8.GetBytes(Secret);
        return Convert.ToHexStringLower(
            System.Security.Cryptography.HMACSHA256.HashData(key, bytes));
    }

    private static Dictionary<string, string> ParseQuery(string query) =>
        query.TrimStart('?').Split('&')
            .Select(part => part.Split('=', 2))
            .ToDictionary(pair => pair[0], pair => pair[1]);
}

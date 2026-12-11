using Amazon.S3;
using Amazon.S3.Model;
using AqlamAcademy.Application.Features.Teacher.Videos;
using Microsoft.Extensions.Options;

namespace AqlamAcademy.Infrastructure.Persistence.Videos;

/// <summary>
/// Object storage through the S3 API (Cloudflare R2 by default: no download fees). The browser uploads and plays through
/// signed links, so video bytes never pass through the API server.
/// </summary>
public sealed class S3VideoStorage : IVideoStorage, IDisposable
{
    private readonly AmazonS3Client _client;
    private readonly string _bucket;

    public S3VideoStorage(IOptions<VideoOptions> options)
    {
        var o = options.Value;
        if (string.IsNullOrWhiteSpace(o.ServiceUrl) || string.IsNullOrWhiteSpace(o.Bucket) || string.IsNullOrWhiteSpace(o.AccessKey) || string.IsNullOrWhiteSpace(o.SecretKey))
            throw new InvalidOperationException("Videos:Provider is S3 but ServiceUrl, Bucket, AccessKey or SecretKey is missing.");
        _bucket = o.Bucket;
        _client = new AmazonS3Client(o.AccessKey, o.SecretKey, new AmazonS3Config
        {
            ServiceURL = o.ServiceUrl,
            ForcePathStyle = true,
            AuthenticationRegion = o.Region,
        });
    }

    public VideoUploadTarget CreateUploadTarget(string key, string contentType, long sizeBytes, TimeSpan lifetime)
    {
        var url = _client.GetPreSignedURL(new GetPreSignedUrlRequest
        {
            BucketName = _bucket,
            Key = key,
            Verb = HttpVerb.PUT,
            ContentType = contentType,
            Expires = DateTime.UtcNow.Add(lifetime),
        });
        return new VideoUploadTarget("PUT", url, new Dictionary<string, string> { ["Content-Type"] = contentType });
    }

    public async Task<StoredObject?> StatAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            var meta = await _client.GetObjectMetadataAsync(_bucket, key, cancellationToken);
            return new StoredObject(meta.ContentLength);
        }
        catch (AmazonS3Exception e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public string CreatePlaybackUrl(string key, string contentType, TimeSpan lifetime, string? attachmentName = null) =>
        _client.GetPreSignedURL(new GetPreSignedUrlRequest
        {
            BucketName = _bucket,
            Key = key,
            Verb = HttpVerb.GET,
            Expires = DateTime.UtcNow.Add(lifetime),
            ResponseHeaderOverrides = new ResponseHeaderOverrides { ContentType = contentType, ContentDisposition = ContentDispositions.For(attachmentName) },
        });

    public async Task<Stream> OpenReadAsync(string key, CancellationToken cancellationToken) =>
        (await _client.GetObjectAsync(_bucket, key, cancellationToken)).ResponseStream;

    /// <summary>Uploads through a signed address, the same way the browser does, so it behaves the same on every S3-compatible bucket.</summary>
    public async Task PutFileAsync(string key, string path, string contentType, CancellationToken cancellationToken)
    {
        var target = CreateUploadTarget(key, contentType, new FileInfo(path).Length, TimeSpan.FromMinutes(30));
        await using var file = File.OpenRead(path);
        using var content = new StreamContent(file);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        using var response = await Upload.PutAsync(target.Url, content, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    private static readonly HttpClient Upload = new() { Timeout = TimeSpan.FromMinutes(30) };

    public Task DeleteAsync(string key, CancellationToken cancellationToken) => _client.DeleteObjectAsync(_bucket, key, cancellationToken);

    public void Dispose() => _client.Dispose();
}

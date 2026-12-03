using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Factory.Shared;
using Factory.Shared.Db;

namespace Workshop.Painting;

/// <summary>Blob container `gifts` (public read). Real gifts at gifts/{letterId}.png, the cached pool at gifts/pool/{n}.png.</summary>
public sealed class GiftStore
{
    private readonly BlobContainerClient _gifts;
    private readonly string _publicBase;

    public GiftStore(WorkshopOptions options)
    {
        var conn = Env.Str(FactoryEnv.StorageConnection);
        var service = conn is not null
            ? new BlobServiceClient(conn)
            : new BlobServiceClient(new Uri(Env.Str(FactoryEnv.StorageBlobEndpoint) ?? throw new InvalidOperationException($"Set {FactoryEnv.StorageBlobEndpoint}")), FactoryCredential.Create());
        _gifts = service.GetBlobContainerClient("gifts");
        _publicBase = options.GiftsPublicBaseUrl ?? service.Uri.ToString().TrimEnd('/');
    }

    public string PoolUrl(int index) => $"{_publicBase}/gifts/pool/{index}.png";

    /// <summary>Uploads the PNG; the URL is returned only after the upload succeeded (HANDOFF §9 guardrail).</summary>
    public async Task<string> UploadAsync(string letterId, byte[] png, CancellationToken ct)
    {
        var blob = _gifts.GetBlobClient($"{letterId}.png");
        await blob.UploadAsync(new BinaryData(png), new BlobUploadOptions { HttpHeaders = new BlobHttpHeaders { ContentType = "image/png", CacheControl = "public, max-age=31536000, immutable" } }, ct);
        return $"{_publicBase}/gifts/{letterId}.png";
    }
}

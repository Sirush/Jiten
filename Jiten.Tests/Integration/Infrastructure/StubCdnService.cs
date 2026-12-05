using Jiten.Core;

namespace Jiten.Parser.Tests.Integration.Infrastructure;

public class StubCdnService : ICdnService
{
    public List<(byte[] File, string FileName)> Uploads { get; } = [];
    public List<string> Deletions { get; } = [];
    public List<string> Purges { get; } = [];

    /// <summary>Paths written to the private zone; background writers add to these lists, so readers take the list as the lock.</summary>
    public List<string> SecureUploads { get; } = [];

    /// <summary>Remaining UploadFile calls that throw, simulating a CDN outage; int.MaxValue for a total one.</summary>
    public int FailNextUploads { get; set; }

    public Task<string> UploadFile(byte[] file, string fileName, bool secure = false)
    {
        if (FailNextUploads > 0)
        {
            if (FailNextUploads != int.MaxValue) FailNextUploads--;
            throw new InvalidOperationException("Stub CDN outage.");
        }

        lock (Uploads) Uploads.Add((file, fileName));
        if (secure)
            lock (SecureUploads) SecureUploads.Add(fileName);
        return Task.FromResult($"https://cdn.test/{fileName}");
    }

    public Task DeleteFile(string storagePath, bool secure = false)
    {
        lock (Deletions) Deletions.Add(storagePath);
        return Task.CompletedTask;
    }

    public string GetCdnUrl(string storagePath) => $"https://cdn.test/{storagePath}";

    public string GetSignedUrl(string storagePath, TimeSpan ttl) =>
        $"https://stub-cdn/{storagePath}?token=stub&expires=9999999999";

    public Task PurgeUrl(string cdnUrl)
    {
        lock (Purges) Purges.Add(cdnUrl);
        return Task.CompletedTask;
    }

    public Task<byte[]?> DownloadFile(string storagePath, bool secure = false)
    {
        lock (Uploads) return Task.FromResult<byte[]?>(Uploads.LastOrDefault(u => u.FileName == storagePath).File);
    }
}

using Microsoft.Extensions.Caching.Memory;
using System.Security.Cryptography;
using Serve100.Host;

namespace HF100.CloudGateway;

// Read-only capability, independent of both the short-lived login session and the native ticket.
internal sealed class DamageAccess(string? directory) : IDisposable
{
    private readonly MemoryCache grants = new(new MemoryCacheOptions { SizeLimit = 10000 });

    public string? Issue(string mid, DateTimeOffset expires)
    {
        if (directory is null) return null;
        var ticket = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var path = Path.Combine(directory, DamageFeed.Id("cloud:" + mid) + ".json");
        grants.Set(ticket, path, new MemoryCacheEntryOptions { AbsoluteExpiration = expires, Size = 1 });
        return ticket;
    }

    public async Task<IResult> ReadAsync(HttpContext context)
    {
        string header = context.Request.Headers.Authorization.ToString();
        if (directory is null || header.Length != 71 || !header.StartsWith("Bearer ", StringComparison.Ordinal)
            || !grants.TryGetValue(header.AsSpan(7), out string? path) || path is null) return Results.Unauthorized();
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length is <= 0 or > 16384 || file.LastWriteTimeUtc < DateTime.UtcNow.AddSeconds(-12))
                return Results.NoContent();
            return Results.Bytes(await File.ReadAllBytesAsync(path, context.RequestAborted), "application/json");
        }
        catch (IOException) { return Results.NoContent(); } // Left the dungeon between stat and open.
    }

    public void Dispose() => grants.Dispose();
}

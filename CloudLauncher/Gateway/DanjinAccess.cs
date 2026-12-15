using System.Security.Cryptography;
using System.Text.Json;
using DNF110.Danjin;
using Microsoft.Extensions.Caching.Memory;

namespace HF100.CloudGateway;

internal sealed class DanjinAccess(string? directory, byte[] key) : IDisposable
{
    private sealed record Grant(string Account, string Binding, DateTimeOffset Expires)
    {
        public int Busy;
    }

    private readonly MemoryCache grants = new(new MemoryCacheOptions { SizeLimit = 10000 });
    private readonly SemaphoreSlim slots = new(32,32);

    internal string? Issue(string mid, byte[] token, DateTimeOffset expires)
    {
        if(directory is null)return null;
        string ticket=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        grants.Set(ticket,new Grant("cloud:"+mid,DanjinMailbox.Binding(token),expires),
            new MemoryCacheEntryOptions { AbsoluteExpiration = expires, Size = 1 });
        return ticket;
    }

    internal async Task<IResult> HandleAsync(HttpContext context)
    {
        context.Response.Headers.CacheControl="no-store";
        string auth=context.Request.Headers.Authorization.ToString();
        if(directory is null || auth.Length!=71 || !auth.StartsWith("Bearer ",StringComparison.Ordinal)
            || !grants.TryGetValue(auth.AsSpan(7),out Grant? grant) || grant is null)return Results.Unauthorized();
        if(!context.Request.HasJsonContentType())return Results.BadRequest();
        JarAction? action;
        try { action=await context.Request.ReadFromJsonAsync<JarAction>(context.RequestAborted); }
        catch(JsonException) { return Results.BadRequest(); }
        if(action?.Valid()!=true)return Results.BadRequest();
        if(Interlocked.Exchange(ref grant.Busy,1)!=0)return Results.StatusCode(429);
        if(!slots.Wait(0))
        {
            Volatile.Write(ref grant.Busy,0);
            return Results.StatusCode(429);
        }
        Guid id=Guid.NewGuid();
        string path=Path.Combine(directory,id.ToString("N")+".jar");
        try
        {
            DateTimeOffset now=DateTimeOffset.UtcNow;
            if(grant.Expires<=now)return Results.Unauthorized();
            DateTimeOffset deadline=now.AddSeconds(8);
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            timeout.Token.ThrowIfCancellationRequested();
            DanjinMailbox.Write(path,new JarRequest(id,grant.Account,grant.Binding,
                deadline<grant.Expires?deadline:grant.Expires,action),key);
            while(!File.Exists(path+".reply"))await Task.Delay(60,timeout.Token);
            var result=DanjinMailbox.Read<JarResponse>(path+".reply",key);
            if(result.Id!=id)return Results.StatusCode(502);
            return Results.Ok(result.Reply);
        }
        catch(OperationCanceledException) { return Results.StatusCode(504); }
        catch(Exception error) when(error is UnauthorizedAccessException or IOException or InvalidDataException or JsonException)
        { return Results.StatusCode(503); }
        finally
        {
            DanjinMailbox.Remove(path);
            DanjinMailbox.Remove(path+".reply");
            slots.Release();
            Volatile.Write(ref grant.Busy,0);
        }
    }

    public void Dispose()
    {
        grants.Dispose();
        slots.Dispose();
    }
}

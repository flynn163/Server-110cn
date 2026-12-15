using System.Security.Cryptography;
using System.Text.Json;

namespace DNF110.Danjin;

// Private, explicitly provisioned local runtime directory shared by the gateway and game only.
// Files are bounded, atomically published, and authenticated separately in each direction.
internal sealed record JarRequest(Guid Id, string Account, string Binding, DateTimeOffset Deadline, JarAction Command);
internal sealed record JarResponse(Guid Id, JarReply Reply);
internal static class DanjinMailbox
{
    internal static string? Root()
    {
        string? path = Environment.GetEnvironmentVariable("HF110_DANJIN_DIRECTORY");
        return !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) && Directory.Exists(path)
            && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) ? path : null;
    }

    internal static string Binding(ReadOnlySpan<byte> token) => Convert.ToHexString(SHA256.HashData(token));

    private static byte[] Tag<T>(byte[] key, ReadOnlySpan<byte> body)
    {
        byte[] subkey = HMACSHA256.HashData(key, typeof(T)==typeof(JarRequest)
            ? "110-danjin-request-v1"u8 : "110-danjin-response-v1"u8);
        try { return HMACSHA256.HashData(subkey, body); }
        finally { CryptographicOperations.ZeroMemory(subkey); }
    }

    internal static void Write<T>(string path, T data, byte[] key)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(data);
        if (body.Length > Limit<T>()) throw new InvalidDataException();
        string temp = path + ".tmp";
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(Tag<T>(key, body));
                output.Write(body);
            }
            File.Move(temp, path);
        }
        finally { Remove(temp); }
    }

    private static int Limit<T>() => typeof(T)==typeof(JarRequest) ? 2048 : 256*1024;
    internal static T Read<T>(string path, byte[] key)
    {
        using var input = File.OpenRead(path);
        if (input.Length <= 32 || input.Length > 32+Limit<T>()) throw new InvalidDataException();
        byte[] data = new byte[input.Length];
        input.ReadExactly(data);
        if (!CryptographicOperations.FixedTimeEquals(data.AsSpan(0,32), Tag<T>(key,data.AsSpan(32))))
            throw new InvalidDataException();
        return JsonSerializer.Deserialize<T>(data.AsSpan(32)) ?? throw new InvalidDataException();
    }

    internal static void Remove(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

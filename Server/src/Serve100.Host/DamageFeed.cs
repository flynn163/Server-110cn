using System.Security.Cryptography;
using System.Text;

namespace Serve100.Host;

internal static class DamageFeed
{
    public static string? DirectoryPath()
    {
        var root = Environment.GetEnvironmentVariable("HF100_DPS_DIRECTORY");
        return !string.IsNullOrEmpty(root) && Path.IsPathFullyQualified(root) ? root : null;
    }

    public static string Id(string account) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(account)));
}

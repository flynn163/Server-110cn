extern alias gmhost;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text.Json;
using Bridge = gmhost::Serve100.Host.GmGatewayBridge;
using Operator = gmhost::Serve100.Host.LocalGmOperatorService;

namespace HF100.CloudGateway;

internal static class GmBridgeSelfTest
{
    public static async Task RunAsync()
    {
        string root = Directory.CreateTempSubdirectory("gm-test-").FullName;
        string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        string hash = new('A', 64);
        Guid id = Guid.NewGuid();
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "config"));
            Directory.CreateDirectory(Path.Combine(root, "runtime"));
            File.WriteAllText(Path.Combine(root, "key"), key);
            Environment.SetEnvironmentVariable("DNF_GM_ROOT", root);
            Environment.SetEnvironmentVariable("DNF_GM_KEY_FILE", Path.Combine(root, "key"));
            Environment.SetEnvironmentVariable("MOCK_GM_CONNECTION",
                "Server=127.0.0.1;Port=1;Database=mock;User ID=mock;SslMode=Required;ServerRedirectionMode=Disabled");
            File.WriteAllText(Path.Combine(root, "config", "server.json"), JsonSerializer.Serialize(new
            {
                Gameplay = new { GmAccounts = new[] { "local" } },
                Storage = new { Provider = "MySql", MySql = new { DatabaseId = id, Database = "mock",
                    ServerUuid = Guid.NewGuid(), ConnectionStringEnvironmentVariable = "MOCK_GM_CONNECTION" } }
            }));
            using var process = Process.GetCurrentProcess();
            File.WriteAllText(Path.Combine(root, "runtime", "next-ready.json"), JsonSerializer.Serialize(new
            {
                DatabaseId = id, PvfSha256 = hash, ProcessId = process.Id, StartedUtcTicks = process.StartTime.ToUniversalTime().Ticks
            }));
            await using var app = GatewayApplication.CreateGmSelfTest(Bridge.FromEnvironment()!);
            await app.StartAsync();
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false })
                { BaseAddress = new Uri($"http://127.0.0.1:{Bridge.Port}/"), Timeout = TimeSpan.FromSeconds(10) };
            async Task<string> Check(string url, int expected, string? secret, string fingerprint, Guid database)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(new { Op = "online" }) };
                request.Headers.Add("X-GM-Key", secret);
                request.Headers.Add("X-GM-Pvf", fingerprint);
                request.Headers.Add("X-GM-Database", database.ToString());
                using var response = await client.SendAsync(request);
                if ((int)response.StatusCode != expected) throw new Exception($"{url} returned {response.StatusCode}, expected {expected}");
                return await response.Content.ReadAsStringAsync();
            }
            string player = app.Urls.Single(x => !x.EndsWith(":" + Bridge.Port));
            await Check(player + "/gm/identity", 404, key, hash, id);
            await Check("gm/identity", 403, null, hash, id);
            await Check("gm/identity", 403, new string('0', 64), hash, id);
            await Check("gm/identity", 409, key, new string('B', 64), id);
            await Check("gm/ready", 409, key, hash, Guid.NewGuid());
            await Check("gm/Wallet", 403, key, hash, id);
            await Check("gm/identity", 200, key, hash, id);
            await Check("gm/ready", 200, key, hash, id);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var pipe = new NamedPipeServerStream(Operator.PipeName(root, id), PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            var online = Check("gm/Admin", 200, key, hash, id);
            var token = timeout.Token;
            await pipe.WaitForConnectionAsync(token);
            byte[] header = new byte[4];
            await pipe.ReadExactlyAsync(header, token);
            byte[] data = new byte[BinaryPrimitives.ReadInt32LittleEndian(header)];
            await pipe.ReadExactlyAsync(data, token);
            using var json = JsonDocument.Parse(data);
            if (json.RootElement.GetProperty("Op").GetString() != "online") throw new Exception("Wrong pipe operation");
            byte[] reply = JsonSerializer.SerializeToUtf8Bytes(new { Status = "Ok", OnlinePlayers = Array.Empty<object>() });
            BinaryPrimitives.WriteInt32LittleEndian(header, reply.Length);
            await pipe.WriteAsync(header, token);
            await pipe.WriteAsync(reply, token);
            if (!(await online).Contains("OnlinePlayers", StringComparison.OrdinalIgnoreCase)) throw new Exception("Missing reply");
            await app.StopAsync();
            Console.WriteLine("GM bridge isolation, key, identity, PVF and online pipe checks passed.");
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}

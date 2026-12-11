using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal readonly record struct MySqlSlowEvent(string Stage, long ElapsedMilliseconds, string? Detail);

internal sealed class MySqlConnectionFactory
{
    private readonly string _pooledConnectionString;
    private readonly string _dedicatedConnectionString;
    private readonly ConcurrentDictionary<int, byte> _validatedServerThreads = new();
    private Action<MySqlSlowEvent>? _slowDiagnostic;
    private long _slowThresholdMilliseconds = 500;

    public MySqlConnectionFactory(string connectionString, string database, Guid serverUuid)
    {
        ArgumentNullException.ThrowIfNull(database);
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("MySQL connection configuration is required.", nameof(connectionString));
        if (serverUuid == Guid.Empty)
            throw new ArgumentException("An explicit MySQL server UUID is required.", nameof(serverUuid));
        if (database.Length is < 1 or > 64 ||
            !database.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
            throw new ArgumentException("The MySQL schema name must be an ASCII identifier.", nameof(database));

        MySqlConnectionStringBuilder options;
        DbConnectionStringBuilder supplied;
        try
        {
            options = new MySqlConnectionStringBuilder(connectionString);
            supplied = new DbConnectionStringBuilder { ConnectionString = connectionString };
        }
        catch (ArgumentException)
        {
            // Connector errors may include unrecognized keys and supplied values.
            throw new ArgumentException("The MySQL connection configuration is invalid.", nameof(connectionString));
        }

        if (!string.Equals(options.Database, database, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(options.UserID) ||
            !supplied.ContainsKey("Port") ||
            options.Port is < 1 or > 65535 ||
            options.ConnectionProtocol != MySqlConnectionProtocol.Sockets ||
            !(options.Server.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                options.Server is "127.0.0.1" or "::1"))
            throw new ArgumentException("Select the configured loopback MySQL endpoint, port, schema and user explicitly.",
                nameof(connectionString));
        if (options.ServerRedirectionMode != MySqlServerRedirectionMode.Disabled ||
            !Enum.IsDefined(options.SslMode) || options.SslMode == MySqlSslMode.None ||
            !string.IsNullOrWhiteSpace(options.TlsCipherSuites) ||
            options.NoBackslashEscapes || options.AllowUserVariables)
            throw new ArgumentException("The MySQL connection configuration requests an unsupported transport or SQL mode.",
                nameof(connectionString));

        Database = database;
        ServerUuid = serverUuid;
        Port = options.Port;
        if (options.Server.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            options.Server = "127.0.0.1";
        if (options.SslMode == MySqlSslMode.Preferred)
            options.SslMode = MySqlSslMode.Required;
        options.PersistSecurityInfo = false;
        options.AutoEnlist = false;
        options.IgnoreCommandTransaction = false;
        options.AllowLoadLocalInfile = false;
        options.AllowPublicKeyRetrieval = false;
        options.UseAffectedRows = false;
        options.Pooling = true;
        options.ConnectionReset = false;
        options.MinimumPoolSize = 0;
        options.MaximumPoolSize = 16;
        options.ConnectionTimeout = 5;
        options.DefaultCommandTimeout = 10;
        _pooledConnectionString = options.ConnectionString;
        options.Pooling = false;
        options.ConnectionReset = true;
        _dedicatedConnectionString = options.ConnectionString;
    }

    public string Database { get; }
    public Guid ServerUuid { get; }
    internal uint Port { get; }
    internal bool PooledConnectionReset => new MySqlConnectionStringBuilder(_pooledConnectionString).ConnectionReset;
    internal bool DedicatedConnectionReset => new MySqlConnectionStringBuilder(_dedicatedConnectionString).ConnectionReset;

    internal void AttachSlowDiagnostic(Action<MySqlSlowEvent>? handler, long thresholdMilliseconds = 500)
    {
        if (thresholdMilliseconds < 0)
            throw new ArgumentOutOfRangeException(nameof(thresholdMilliseconds));
        Volatile.Write(ref _slowThresholdMilliseconds, thresholdMilliseconds);
        Volatile.Write(ref _slowDiagnostic, handler);
    }

    internal void ObserveSlow(string stage, long startTimestamp, string? detail = null)
    {
        var handler = Volatile.Read(ref _slowDiagnostic);
        if (handler is null)
            return;
        long elapsedMs = (long)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
        if (elapsedMs < Volatile.Read(ref _slowThresholdMilliseconds))
            return;
        try { handler(new MySqlSlowEvent(stage, elapsedMs, detail)); }
        catch { /* 诊断日志绝不反向干扰业务事务或连接池状态。 */ }
    }

    internal void ObserveSlow<TState>(string stage, long startTimestamp, TState state, Func<TState, string?> detailFactory)
    {
        var handler = Volatile.Read(ref _slowDiagnostic);
        if (handler is null)
            return;
        long elapsedMs = (long)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
        if (elapsedMs < Volatile.Read(ref _slowThresholdMilliseconds))
            return;
        try { handler(new MySqlSlowEvent(stage, elapsedMs, detailFactory(state))); }
        catch { /* 诊断日志绝不反向干扰业务事务或连接池状态。 */ }
    }

    public static bool SupportsVersion(string version, string comment)
    {
        if (!comment.StartsWith("MySQL ", StringComparison.OrdinalIgnoreCase))
            return false;
        if (version.EndsWith("-log", StringComparison.Ordinal))
            version = version[..^4];
        return Version.TryParse(version, out var parsed) &&
            parsed.Major == 8 && parsed.Minor == 4 && parsed.Build >= 0;
    }

    public async Task<MySqlConnection> OpenAsync(CancellationToken token, bool dedicated = false)
    {
        long started = Stopwatch.GetTimestamp();
        var connection = new MySqlConnection(dedicated ? _dedicatedConnectionString : _pooledConnectionString);
        int serverThread = 0;
        try
        {
            await connection.OpenAsync(token);
            serverThread = connection.ServerThread;
            if (!dedicated && serverThread > 0 && _validatedServerThreads.ContainsKey(serverThread))
            {
                ObserveSlow("open_connection", started, Database);
                return connection;
            }
            using var command = connection.CreateCommand();
            // Both statements use one COM_QUERY. The batch can only change this
            // connection's session settings even when the identity is rejected;
            // no business statement is sent until validation and draining finish.
            command.CommandText = """
                SELECT VERSION(), @@version_comment, @@server_uuid, DATABASE(), @@port;
                SET SESSION time_zone = '+00:00',
                    SESSION sql_mode = 'STRICT_ALL_TABLES,ONLY_FULL_GROUP_BY,NO_ENGINE_SUBSTITUTION',
                    SESSION innodb_lock_wait_timeout = 4
                """;
            await using (var reader = await command.ExecuteReaderAsync(token))
            {
                if (!await reader.ReadAsync(token) ||
                    !SupportsVersion(reader.GetString(0), reader.GetString(1)))
                    throw new InvalidOperationException("S9A1 MySQL storage requires MySQL 8.4 LTS.");
                if (!Guid.TryParse(reader.GetString(2), out var uuid) || uuid != ServerUuid ||
                    reader.IsDBNull(3) || !string.Equals(reader.GetString(3), Database, StringComparison.Ordinal) ||
                    reader.GetUInt32(4) != Port)
                    throw new InvalidOperationException("The MySQL instance or schema differs from the configured identity.");
                // Consume the SET response with the caller's cancellation token.
                // Returning after the SELECT alone would hide a later SET error.
                while (await reader.NextResultAsync(token)) { }
            }
            if (!dedicated && serverThread > 0)
            {
                if (_validatedServerThreads.Count >= 128)
                    _validatedServerThreads.Clear();
                _validatedServerThreads[serverThread] = 1;
            }
            ObserveSlow(dedicated ? "open_dedicated" : "open_connection", started, Database);
            return connection;
        }
        catch (MySqlException error)
        {
            if (serverThread > 0)
                _validatedServerThreads.TryRemove(serverThread, out _);
            await connection.DisposeAsync();
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException($"MySQL connection or identity check failed (error {error.Number}).");
        }
        catch (NotSupportedException)
        {
            await connection.DisposeAsync();
            throw new InvalidOperationException("The MySQL client does not support the configured transport.");
        }
        catch
        {
            if (serverThread > 0)
                _validatedServerThreads.TryRemove(serverThread, out _);
            await connection.DisposeAsync();
            throw;
        }
    }

    internal async Task ClearPoolAsync()
    {
        _validatedServerThreads.Clear();
        await using var connection = new MySqlConnection(_pooledConnectionString);
        await MySqlConnection.ClearPoolAsync(connection);
    }
}

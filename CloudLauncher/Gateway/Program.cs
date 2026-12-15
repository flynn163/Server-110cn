using HF100.CloudGateway;

if(args is ["--self-test-gm"])
{
    await GmBridgeSelfTest.RunAsync();
    return;
}

if(args is ["--self-test-direct"])
{
    await CloudDirectGatewaySelfTest.RunAsync();
    return;
}

if(args is ["--self-test-diagnostics"])
{
    await TunnelDiagnosticsSelfTest.RunAsync();
    await GatewayConsoleSelfTest.RunAsync();
    return;
}

if (args is ["--self-test-updates"])
{
    await ClientUpdateSelfTest.RunAsync();
    await LauncherUpdateSelfTest.RunAsync();
    return;
}

if (args is ["--self-test-launcher-updates"])
{
    await LauncherUpdateSelfTest.RunAsync();
    return;
}

if (args is ["--self-test"])
{
    await GatewaySelfTest.RunAsync();
    return;
}

try
{
    if(args is ["--initialize-database"])
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(45));
        await AccountStore.InitializeDatabaseAsync(GatewayApplication.ReadMySqlConnection(maintenance:true),timeout.Token,
            Environment.GetEnvironmentVariable("HF100_GATEWAY_MYSQL_SERVER_UUID"));
        Console.WriteLine("MySQL account database initialized.");
        return;
    }
    if(args is ["--bounded-console"])
        await GatewayConsole.RunAsync(()=>GatewayApplication.Create([]),AppContext.BaseDirectory);
    else
    {
        if(args.Length!=0)throw new ArgumentException("Use --initialize-database, --self-test, --self-test-direct, --self-test-updates, --self-test-launcher-updates, --self-test-diagnostics, --bounded-console, or no arguments.");
        await using var app=GatewayApplication.Create(args);
        await app.RunAsync();
    }
}
catch(Exception error)
{
    // Connection-string and provider exception details can contain credentials.
    Console.Error.WriteLine("Gateway startup failed ("+error.GetType().Name+"). Check HTTPS and MySQL account configuration.");
    Environment.ExitCode=1;
}

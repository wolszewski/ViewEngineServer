var builder = DistributedApplication.CreateBuilder(args);

var useWebHostContainerArg = args.FirstOrDefault(arg =>
    arg.StartsWith("--use-webhost-container", StringComparison.OrdinalIgnoreCase)
    || arg.StartsWith("--UseWebHostInContainer", StringComparison.OrdinalIgnoreCase));

var useWebHostContainer =
    bool.TryParse(builder.Configuration["UseWebHostInContainer"], out var configuredValue) && configuredValue
    || useWebHostContainerArg is not null &&
        !useWebHostContainerArg.Contains("false", StringComparison.OrdinalIgnoreCase);
var tcpIngestPort =
    int.TryParse(builder.Configuration["TcpIngestPort"], out var configuredTcpIngestPort)
        ? configuredTcpIngestPort
        : 6000;
var includeLightstreamer = bool.TryParse(builder.Configuration["IncludeLightstreamer"], out var configuredIncludeLightstreamer)
    && configuredIncludeLightstreamer;
var includeLoadTestStudio = bool.TryParse(builder.Configuration["IncludeLoadTestStudio"], out var configuredIncludeLoadTestStudio)
    && configuredIncludeLoadTestStudio;

if (useWebHostContainer)
{
    builder.AddDockerfile("webhost", "../../..", "src/LiveViewEngine.WebHost/Dockerfile")
        .WithEnvironment("ASPNETCORE_URLS", "http://+:8080")
        .WithEnvironment("TcpIngest__ListenAddress", "0.0.0.0")
        .WithEnvironment("TcpIngest__Port", tcpIngestPort.ToString())
        .WithHttpEndpoint(port: 5100, targetPort: 8080, isProxied: false)
        .WithEndpoint(port: tcpIngestPort, targetPort: tcpIngestPort, scheme: "tcp", name: "tcp-ingest", isProxied: false)
        .WithExternalHttpEndpoints()
        .WithContainerRuntimeArgs("--cpus=4", "--memory=8g");
}
else
{
    builder.AddDotnetProject("webhost", "../../LiveViewEngine.WebHost/LiveViewEngine.WebHost.csproj")
        .WithEnvironment("TcpIngest__ListenAddress", "127.0.0.1")
        .WithEnvironment("TcpIngest__Port", tcpIngestPort.ToString())
        .WithHttpEndpoint(port: 5100, name: "http", isProxied: false)
        .WithExternalHttpEndpoints();
}

builder.AddDotnetProject("dataprovider", "../LiveViewEngine.Poc.DataProvider/LiveViewEngine.Poc.DataProvider.csproj")
    .WithEnvironment("WebHost__BaseUrl", "http://127.0.0.1:5100")
    .WithEnvironment("TcpIngest__Host", "127.0.0.1")
    .WithEnvironment("TcpIngest__Port", tcpIngestPort.ToString())
    .WithHttpEndpoint(port: 5101, name: "http", isProxied: false)
    .WithExternalHttpEndpoints();

builder.AddDotnetProject("ui", "../LiveViewEngine.Poc.Ui/LiveViewEngine.Poc.Ui.csproj")
    .WithHttpEndpoint(port: 5102, name: "http", isProxied: false)
    .WithExternalHttpEndpoints();

if (includeLightstreamer)
{
    var lightstreamer = builder.AddContainer("lightstreamer", "lightstreamer", "latest")
        .WithHttpEndpoint(port: 8080, targetPort: 8080, name: "http")
        .WithEndpoint(port: 6661, targetPort: 6661, name: "request-reply")
        .WithEndpoint(port: 6662, targetPort: 6662, name: "request-reply-command")
        .WithEndpoint(port: 6663, targetPort: 6663, name: "request-reply-pure-command")
        .WithBindMount(Path.GetFullPath("./lightstreamer-adapters"), "/lightstreamer/adapters/TRADES")
        .WithContainerRuntimeArgs("--cpus=4", "--memory=8g")
        .WithLifetime(ContainerLifetime.Session);

    var lightstreamerDataProvider = builder.AddDotnetProject("lightstreamer-dataprovider", "../Lightstreamer.DataProvider/Lightstreamer.DataProvider.csproj")
        .WithHttpEndpoint(port: 5111, name: "http", isProxied: false)
        .WithExternalHttpEndpoints()
        .WaitFor(lightstreamer);

    builder.AddDotnetProject("lightstreamer-ui", "../Lightstreamer.UI/Lightstreamer.UI.csproj")
        .WithEnvironment("Lightstreamer__BaseUrl", "http://127.0.0.1:8080")
        .WithHttpEndpoint(port: 5112, name: "http", isProxied: false)
        .WithExternalHttpEndpoints()
        .WaitFor(lightstreamer)
        .WaitFor(lightstreamerDataProvider);
}

if (includeLoadTestStudio)
{
    // Mirrors nbomber/docker-compose.yaml (TimescaleDB + NBomber Studio) so `--use-webhost-container`
    // load tests can be run entirely from the AppHost, without a separate `docker compose up`.
    var timescaledb = builder.AddContainer("timescaledb", "timescale/timescaledb", "2.25.0-pg18-oss")
        .WithArgs("postgres", "-c", "max_connections=500")
        .WithEndpoint(port: 5432, targetPort: 5432, name: "postgres", isProxied: false)
        .WithEnvironment("POSTGRES_DB", "nb_studio_db")
        .WithEnvironment("POSTGRES_USER", "nb_studio_db")
        .WithEnvironment("POSTGRES_PASSWORD", "nb_studio_db")
        .WithLifetime(ContainerLifetime.Session);

    builder.AddContainer("nbomber-studio", "nbomberdocker/nbomber-studio", "latest")
        .WithHttpEndpoint(port: 5333, targetPort: 8080, name: "http", isProxied: false)
        .WithEnvironment(
            "POSTGRESQL__CONNECTIONSTRING",
            "Host=timescaledb;Port=5432;Username=nb_studio_db;Password=nb_studio_db;Database=nb_studio_db;Pooling=true;")
        .WithEnvironment("AUTH__ENABLED", "false")
        .WithExternalHttpEndpoints()
        .WithLifetime(ContainerLifetime.Session)
        .WaitFor(timescaledb);
}

builder.Build().Run();
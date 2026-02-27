using BcMCPProxyWebApp.Auth;
using BcMCPProxyWebApp.Models;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Web;

// ── Configuration ──────────────────────────────────────────────────────────
var builder = WebApplication.CreateBuilder(args);

var config = new ConfigOptions
{
    TenantId          = builder.Configuration["BC_TENANT_ID"]        ?? builder.Configuration["TenantId"] ?? "",
    ClientId          = builder.Configuration["BC_CLIENT_ID"]        ?? builder.Configuration["ClientId"] ?? "",
    ClientSecret      = builder.Configuration["BC_CLIENT_SECRET"]    ?? "",
    Environment       = builder.Configuration["BC_ENVIRONMENT_NAME"] ?? builder.Configuration["Environment"] ?? "Production",
    Company           = builder.Configuration["BC_COMPANY_NAME"]     ?? builder.Configuration["Company"] ?? "",
    ConfigurationName = builder.Configuration["BC_MCP_CONFIG_NAME"]  ?? builder.Configuration["ConfigurationName"],
    ApiKey            = builder.Configuration["BCMCPPROXY_API_KEY"]  ?? "",
};

// ── Fail-fast validation ───────────────────────────────────────────────────
var missing = new List<string>();
if (string.IsNullOrWhiteSpace(config.TenantId))    missing.Add("BC_TENANT_ID");
if (string.IsNullOrWhiteSpace(config.ClientId))    missing.Add("BC_CLIENT_ID");
if (string.IsNullOrWhiteSpace(config.ClientSecret)) missing.Add("BC_CLIENT_SECRET");
if (string.IsNullOrWhiteSpace(config.Company))     missing.Add("BC_COMPANY_NAME");
if (string.IsNullOrWhiteSpace(config.ApiKey))      missing.Add("BCMCPPROXY_API_KEY");
if (missing.Count > 0)
    throw new InvalidOperationException(
        $"Missing required configuration: {string.Join(", ", missing)}. " +
        "Set them as environment variables or in App Service Application Settings.");

var logger = LoggerFactory.Create(b => b.AddConsole()).CreateLogger("BcMCPProxyWebApp");
logger.LogInformation("BcMCPProxyWebApp starting — target: {Url}/v2.0/{Env}/mcp  company: {Co}",
    config.Url, config.Environment, config.Company);

// ── Build outbound BC MCP client (lazy — connects on first /mcp request) ──
var authService = new ConfidentialAuthenticationService(
    config.TenantId, config.ClientId, config.ClientSecret,
    [config.TokenScope]);

// Pre-validate that we can acquire a token (fail informatively)
try
{
    var testToken = await authService.AcquireTokenAsync();
    logger.LogInformation("Token acquisition OK (token length={Len})", testToken.Length);
}
catch (Exception ex)
{
    logger.LogError(ex, "Failed to acquire token from Entra ID. " +
        "Check BC_CLIENT_ID, BC_CLIENT_SECRET, BC_TENANT_ID, and that the app " +
        "registration has Application permission 'Dynamics 365 Business Central / API.ReadWrite.All' with admin consent.");
    // Don't crash — let the app start so /healthz works and logs are accessible
}

var bcHttpClient = new HttpClient(new BcAuthHandler(authService)
{
    InnerHandler = new HttpClientHandler()
});

var transportOptions = new HttpClientTransportOptions
{
    Name = "BcMCP",
    Endpoint = new Uri($"{config.Url.TrimEnd('/')}/v2.0/{config.Environment}/mcp"),
    TransportMode = HttpTransportMode.StreamableHttp,
    AdditionalHeaders = new Dictionary<string, string>
    {
        { "Company", HttpUtility.UrlDecode(config.Company) },
        { "X-Client-Application", "BcMCPProxyWebApp" }
    }
};

if (!string.IsNullOrEmpty(config.ConfigurationName))
    transportOptions.AdditionalHeaders.Add("ConfigurationName",
        HttpUtility.UrlDecode(config.ConfigurationName));

// Lazy BC MCP client — connects on first use, reconnects on failure or TTL expiry
McpClient? bcMcpClient = null;
DateTime bcClientCreatedUtc = DateTime.MinValue;
var bcClientLock = new SemaphoreSlim(1, 1);
var bcClientMaxAge = TimeSpan.FromMinutes(30); // proactively reconnect before sessions go stale

async Task<McpClient> GetBcClientAsync()
{
    // Fast path: return cached client if still alive and within TTL
    var client = bcMcpClient;
    if (client != null && (DateTime.UtcNow - bcClientCreatedUtc) < bcClientMaxAge)
        return client;

    await bcClientLock.WaitAsync();
    try
    {
        // Double-check after acquiring lock
        client = bcMcpClient;
        if (client != null && (DateTime.UtcNow - bcClientCreatedUtc) < bcClientMaxAge)
            return client;

        // Dispose stale client if TTL expired
        if (client != null)
        {
            logger.LogInformation("BC MCP client TTL expired (age={Age}min), reconnecting...",
                (DateTime.UtcNow - bcClientCreatedUtc).TotalMinutes.ToString("F1"));
            await DisposeBcClientAsync(client);
        }

        logger.LogInformation("Connecting to BC MCP endpoint...");
        var transport = new HttpClientTransport(transportOptions, bcHttpClient);
        bcMcpClient = await McpClient.CreateAsync(transport);
        bcClientCreatedUtc = DateTime.UtcNow;
        logger.LogInformation("Connected to Business Central MCP endpoint");
        return bcMcpClient;
    }
    finally
    {
        bcClientLock.Release();
    }
}

/// <summary>
/// Invalidate the cached client so the next call reconnects.
/// Call this when an MCP operation fails with a transport/protocol error.
/// </summary>
async Task InvalidateBcClientAsync()
{
    await bcClientLock.WaitAsync();
    try
    {
        if (bcMcpClient != null)
        {
            logger.LogWarning("Invalidating stale BC MCP client (age={Age}min)",
                (DateTime.UtcNow - bcClientCreatedUtc).TotalMinutes.ToString("F1"));
            await DisposeBcClientAsync(bcMcpClient);
            bcMcpClient = null;
        }
    }
    finally
    {
        bcClientLock.Release();
    }
}

async Task DisposeBcClientAsync(McpClient? client)
{
    if (client == null) return;
    try
    {
        await client.DisposeAsync();
    }
    catch (Exception ex)
    {
        logger.LogWarning(ex, "Error disposing BC MCP client (ignored)");
    }
}

// ── Register MCP server (HTTP transport for Foundry) ───────────────────────
builder.Services.AddMcpServer(options =>
{
    options.ServerInfo = new Implementation
    {
        Name = config.ServerName,
        Version = config.ServerVersion
    };
    options.Handlers = new McpServerHandlers
    {
        ListToolsHandler = async (request, cancellationToken) =>
        {
            return await ExecuteWithReconnectAsync(async () =>
            {
                var client = await GetBcClientAsync();
                var tools = await client.ListToolsAsync();
                var result = new ListToolsResult();
                foreach (var tool in tools.Select(t => t.ProtocolTool))
                    result.Tools.Add(tool);
                return result;
            });
        },
        CallToolHandler = async (request, cancellationToken) =>
        {
            return await ExecuteWithReconnectAsync(async () =>
            {
                var client = await GetBcClientAsync();
                var arguments = request?.Params?.Arguments?
                    .Where(kv => kv.Value.ValueKind != JsonValueKind.Null)
                    .ToDictionary(kv => kv.Key, kv => ConvertJsonElement(kv.Value));

                return await client.CallToolAsync(
                    request?.Params?.Name ?? "", arguments);
            });
        },
    };
})
.WithHttpTransport();

// ── Build app ──────────────────────────────────────────────────────────────
var app = builder.Build();

// ── API key middleware (only for /mcp) ──────────────────────────────────────
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/mcp"))
    {
        var hasKey = context.Request.Headers.TryGetValue("x-api-key", out var providedKey);
        logger.LogInformation("MCP request: {Method} {Path} — x-api-key present: {HasKey}, length: {Len}",
            context.Request.Method, context.Request.Path,
            hasKey && !string.IsNullOrEmpty(providedKey),
            providedKey.ToString()?.Length ?? 0);

        if (!hasKey || string.IsNullOrEmpty(providedKey))
        {
            logger.LogWarning("MCP request rejected: missing x-api-key header");
            context.Response.StatusCode = 401;
            await context.Response.WriteAsync("Missing x-api-key header");
            return;
        }

        if (!CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(providedKey.ToString().Trim()),
                System.Text.Encoding.UTF8.GetBytes(config.ApiKey.Trim())))
        {
            logger.LogWarning("MCP request rejected: invalid API key (provided length={Len})", providedKey.ToString().Length);
            context.Response.StatusCode = 403;
            await context.Response.WriteAsync("Invalid API key");
            return;
        }
    }

    await next();
});

app.MapMcp("/mcp");
app.MapGet("/healthz", () => Results.Ok("healthy"));

logger.LogInformation("BcMCPProxyWebApp ready — MCP endpoint at /mcp");
await app.RunAsync();

// ── Helpers ────────────────────────────────────────────────────────────────

/// <summary>
/// Executes an MCP operation against BC. If it fails with a transport/protocol
/// error, invalidates the cached client and retries once with a fresh connection.
/// </summary>
async Task<T> ExecuteWithReconnectAsync<T>(Func<Task<T>> operation)
{
    try
    {
        return await operation();
    }
    catch (Exception ex) when (IsTransientMcpError(ex))
    {
        logger.LogWarning(ex, "BC MCP operation failed — invalidating client and retrying with fresh connection");
        await InvalidateBcClientAsync();

        // Retry once with a fresh client
        return await operation();
    }
}

/// <summary>
/// Determines whether an exception is a transient MCP/transport error
/// that warrants reconnection (as opposed to a user/logic error).
/// </summary>
static bool IsTransientMcpError(Exception ex)
{
    // Transport/protocol errors that warrant reconnection:
    // HttpRequestException (network), IOException (broken pipe/stream),
    // TaskCanceledException wrapping timeout, InvalidOperationException (disposed client),
    // or any exception whose message indicates MCP protocol failure
    return ex is HttpRequestException
        || ex is IOException
        || ex is InvalidOperationException
        || ex is ObjectDisposedException
        || (ex is TaskCanceledException tce && tce.InnerException is TimeoutException)
        || (ex.Message?.Contains("Request failed", StringComparison.OrdinalIgnoreCase) ?? false)
        || (ex.Message?.Contains("McpProtocol", StringComparison.OrdinalIgnoreCase) ?? false)
        || (ex.InnerException != null && IsTransientMcpError(ex.InnerException));
}

static object? ConvertJsonElement(JsonElement element) => element.ValueKind switch
{
    JsonValueKind.String => element.GetString(),
    JsonValueKind.Number => element.TryGetInt64(out long l) ? l
                          : element.TryGetDouble(out double d) ? d : (object?)null,
    JsonValueKind.True or JsonValueKind.False => element.GetBoolean(),
    JsonValueKind.Null or JsonValueKind.Undefined => null,
    _ => element,
};

/// <summary>
/// DelegatingHandler that adds Authorization: Bearer token to every outbound BC request.
/// </summary>
sealed class BcAuthHandler(IAuthenticationService auth) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var token = await auth.AcquireTokenAsync();
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await base.SendAsync(request, cancellationToken);
    }
}
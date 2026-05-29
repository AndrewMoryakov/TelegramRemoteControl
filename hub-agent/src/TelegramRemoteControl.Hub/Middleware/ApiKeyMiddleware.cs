using System.Security.Cryptography;
using System.Text;

namespace TelegramRemoteControl.Hub.Middleware;

public class ApiKeyMiddleware
{
    private const string HeaderName = "X-Api-Key";
    private readonly RequestDelegate _next;
    private readonly byte[] _apiKeyBytes;
    private readonly bool _keyConfigured;
    private readonly bool _isDevelopment;
    private readonly ILogger<ApiKeyMiddleware> _logger;
    private int _missingKeyLogged;

    public ApiKeyMiddleware(RequestDelegate next, IConfiguration config, ILogger<ApiKeyMiddleware> logger)
    {
        _next = next;
        _logger = logger;
        var key = config.GetSection("HubSettings:ApiKey").Value ?? string.Empty;
        _keyConfigured = !string.IsNullOrWhiteSpace(key);
        _apiKeyBytes = _keyConfigured ? Encoding.UTF8.GetBytes(key) : Array.Empty<byte>();
        _isDevelopment = string.Equals(
            Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"),
            "Development", StringComparison.OrdinalIgnoreCase);
    }

    public async Task InvokeAsync(HttpContext context)
    {
        // Fail-CLOSED: if no API key is configured, reject every guarded request (401),
        // unless running in Development where pass-through is allowed with a loud warning.
        if (!_keyConfigured)
        {
            if (_isDevelopment)
            {
                if (Interlocked.Exchange(ref _missingKeyLogged, 1) == 0)
                {
                    _logger.LogWarning(
                        "HubSettings:ApiKey is NOT configured. Allowing UNAUTHENTICATED /api access " +
                        "because ASPNETCORE_ENVIRONMENT=Development. This is INSECURE — never run like this in production.");
                }
                await _next(context);
                return;
            }

            if (Interlocked.Exchange(ref _missingKeyLogged, 1) == 0)
            {
                _logger.LogError(
                    "HubSettings:ApiKey is NOT configured. Rejecting all /api requests with 401 (fail-closed). " +
                    "Configure HubSettings:ApiKey to enable the API.");
            }

            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync("{\"error\":\"Unauthorized\"}");
            return;
        }

        if (!context.Request.Headers.TryGetValue(HeaderName, out var incoming)
            || !FixedTimeEquals(incoming.ToString(), _apiKeyBytes))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync("{\"error\":\"Unauthorized\"}");
            return;
        }

        await _next(context);
    }

    private static bool FixedTimeEquals(string incoming, byte[] expected)
    {
        var incomingBytes = Encoding.UTF8.GetBytes(incoming);
        return CryptographicOperations.FixedTimeEquals(incomingBytes, expected);
    }
}

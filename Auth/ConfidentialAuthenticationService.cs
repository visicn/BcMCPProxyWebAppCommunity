namespace BcMCPProxyWebApp.Auth;

using Microsoft.Identity.Client;

/// <summary>
/// Acquires tokens using OAuth 2.0 client credentials (app-only).
/// Suitable for server / Azure App Service scenarios (no interactive UI).
/// </summary>
public class ConfidentialAuthenticationService : IAuthenticationService
{
    private readonly IConfidentialClientApplication _app;
    private readonly string[] _scopes;
    private readonly string _clientId;

    public ConfidentialAuthenticationService(
        string tenantId, string clientId, string clientSecret, string[] scopes)
    {
        _scopes = scopes;
        _clientId = clientId;
        _app = ConfidentialClientApplicationBuilder.Create(clientId)
            .WithClientSecret(clientSecret)
            .WithAuthority(AzureCloudInstance.AzurePublic, tenantId)
            .Build();
    }

    public async Task<string> AcquireTokenAsync()
    {
        try
        {
            var result = await _app.AcquireTokenForClient(_scopes).ExecuteAsync();
            Console.WriteLine($"[Auth] Token acquired for client {_clientId}, " +
                $"scopes=[{string.Join(",", _scopes)}], expires={result.ExpiresOn:u}");
            return result.AccessToken;
        }
        catch (MsalServiceException ex)
        {
            Console.WriteLine($"[Auth] MSAL service error: {ex.ErrorCode} — {ex.Message}");
            Console.WriteLine($"[Auth] Claims: {ex.Claims}");
            throw;
        }
        catch (MsalClientException ex)
        {
            Console.WriteLine($"[Auth] MSAL client error: {ex.ErrorCode} — {ex.Message}");
            throw;
        }
    }
}

namespace BcMCPProxyWebApp.Models
{
    public class ConfigOptions
    {
        public string ServerName { get; set; } = "BcMCPProxyWebApp";
        public string ServerVersion { get; set; } = "1.0.0";

        // Entra ID / OAuth
        public string TenantId { get; set; } = "";
        public string ClientId { get; set; } = "";
        public string ClientSecret { get; set; } = "";
        public string TokenScope { get; set; } = "https://api.businesscentral.dynamics.com/.default";

        // Business Central target
        public string Url { get; set; } = "https://api.businesscentral.dynamics.com";
        public string Environment { get; set; } = "Production";
        public string Company { get; set; } = "";
        public string? ConfigurationName { get; set; }

        // Inbound auth (Foundry → proxy)
        public string ApiKey { get; set; } = "";
    }
}

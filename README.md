# BcMCPProxyWebApp (Business Central MCP Proxy)

An **ASP.NET Core** (.NET 8) web app that exposes a **Remote MCP Server** endpoint at `/mcp` and forwards MCP tool discovery and tool calls to **Business Central MCP**.

## ⚠️ Experimental

This project is intended for **experimentation / community learning**. Review and harden it before any production use.

## What it does

- **Inbound (client → proxy):** MCP client calls `https://<host>/mcp` using **Streamable HTTP**.
- **Outbound (proxy → Business Central):** proxy calls Business Central MCP at:
  - `https://api.businesscentral.dynamics.com/v2.0/<BC_ENVIRONMENT_NAME>/mcp`
- **Tool forwarding:** `ListTools` and `CallTool` are forwarded to Business Central MCP.

### Supported integration flows

- ✅ **Foundry Agent → BcMCPProxyWebApp → Business Central MCP** (typical)
- ✅ Any MCP client that supports **Streamable HTTP** + custom headers
- ⚠️ **Business Central (AL) → BcMCPProxyWebApp → Business Central MCP** is *not* supported directly unless you add a REST facade. AL can call REST easily, but it is not an MCP client by default.

## Security model (current)

- **Inbound authentication** (`/mcp` only): requires header `x-api-key` matching `BCMCPPROXY_API_KEY`.
- **Outbound authentication** (to Business Central): OAuth 2.0 **client credentials** using `BC_TENANT_ID`, `BC_CLIENT_ID`, `BC_CLIENT_SECRET`.

> Important: Never commit secrets. Use environment variables (and for cloud hosting, use your platform’s secure configuration settings).

## Prerequisites

- .NET 8 SDK
- Business Central environment with **MCP endpoint available**
- Microsoft Entra ID app registration for this proxy (app-only / client credentials)

### Entra ID app registration (outbound to Business Central)

Create an app registration and configure:

1) **Client secret** (or another confidential credential strategy)
2) **API permissions**
   - Add **Dynamics 365 Business Central** → **Application** permission: `API.ReadWrite.All`
   - Grant **admin consent**

Depending on your tenant governance, you may also need to configure Business Central-side application access and permissions.

## Configuration

The app reads configuration from **environment variables**.

Required:

- `BC_TENANT_ID` – Entra tenant ID (GUID)
- `BC_CLIENT_ID` – app registration client ID
- `BC_CLIENT_SECRET` – client secret
- `BC_ENVIRONMENT_NAME` – Business Central environment name (e.g. `Production`, `SandboxDev2`)
- `BC_COMPANY_NAME` – Business Central company name
- `BCMCPPROXY_API_KEY` – shared inbound API key for `/mcp`

Optional:

- `BC_MCP_CONFIG_NAME` – Business Central MCP configuration name (sent as header `ConfigurationName`)

Defaults:

- Base URL is `https://api.businesscentral.dynamics.com`
- Token scope is `https://api.businesscentral.dynamics.com/.default`

## Quickstart (local)

### 1) Provide environment variables

This repo includes a `.env.example` file for local convenience, but **the app does not automatically load `.env`**.

Copy `.env.example` to `.env` and then load it into your shell session (or set the variables via your OS/host).

You can either:

- set OS environment variables, or
- load `.env` into your shell session before running.

PowerShell example (loads `.env` into the current session):

```powershell
Get-Content .env |
  Where-Object { $_ -and -not $_.StartsWith('#') } |
  ForEach-Object {
    $name, $value = $_.Split('=', 2)
    if ($name -and $value) { Set-Item -Path "Env:$name" -Value $value }
  }
```

### 2) Run the web app

```powershell
dotnet run --project .\BcMCPProxyWebApp.csproj
```

### 3) Verify health

```powershell
curl http://localhost:5000/healthz
```

If you call `/mcp` without a key you should get `401`:

```powershell
curl -i http://localhost:5000/mcp
```

## Using it from an MCP client

Point your MCP client at:

- Remote MCP server URL: `https://<host>/mcp`
- Required header: `x-api-key: <BCMCPPROXY_API_KEY>`

The proxy will forward to Business Central MCP with headers:

- `Company: <BC_COMPANY_NAME>`
- `ConfigurationName: <BC_MCP_CONFIG_NAME>` (only if configured)
- `X-Client-Application: BcMCPProxyWebApp`

## Troubleshooting

- **`401 Missing x-api-key header`**: add `x-api-key` to the MCP client configuration.
- **`403 Invalid API key`**: ensure the key matches `BCMCPPROXY_API_KEY` exactly (the app trims whitespace).
- **Startup error: missing required configuration**: set all required environment variables.
- **Token acquisition errors**: verify `BC_TENANT_ID`, `BC_CLIENT_ID`, `BC_CLIENT_SECRET`, and that `API.ReadWrite.All` is granted with admin consent.
- **Company / configuration name with spaces**: pass the raw value in configuration; the proxy URL-decodes before sending headers.

## Notes for public publishing

- Do not commit `.env` (it is ignored by default via `.gitignore`).
- Keep `.env.example` with placeholders for community setup.
- Add a `LICENSE` file that matches your intended distribution.
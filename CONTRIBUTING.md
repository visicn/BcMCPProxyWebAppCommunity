# Contributing

Thanks for taking the time to contribute.

## Prerequisites

- .NET 8 SDK

## Local development

1) Create a local `.env` file by copying `.env.example`:

```powershell
Copy-Item .env.example .env
```

2) Load `.env` into your PowerShell session (the app does not auto-load it):

```powershell
Get-Content .env |
  Where-Object { $_ -and -not $_.StartsWith('#') } |
  ForEach-Object {
    $name, $value = $_.Split('=', 2)
    if ($name -and $value) { Set-Item -Path "Env:$name" -Value $value }
  }
```

3) Build and run:

```powershell
dotnet build .\BcMCPProxyWebApp.csproj
dotnet run --project .\BcMCPProxyWebApp.csproj
```

## Pull requests

- Keep changes focused and minimal.
- Do not include secrets or `.env`.
- Ensure `dotnet build` succeeds.

# Development

You need the .NET 10 SDK, Node 22 or newer, and pnpm.

```bash
dotnet test                         # runs the gateway against mock providers over HTTP
cd web && pnpm install && pnpm build  # builds the dashboard into src/Gateway/wwwroot
```

## Run it locally

```bash
ADMIN_TOKEN=dev ASPNETCORE_URLS=http://127.0.0.1:8080 dotnet run --no-launch-profile --project src/Gateway
```

In a second terminal, run the dashboard with live reload. It sends API calls to port 8080:

```bash
cd web && pnpm dev
```

`node scripts/demo.mjs` runs the gateway with mock providers and made-up traffic.

## Layout

| Path | Contents |
| --- | --- |
| `src/Gateway/Api` | `/v1` and `/admin/api` endpoints |
| `src/Gateway/Execution` | Dispatch, streaming, and failover |
| `src/Gateway/Routing` | Which models can take a request, and strategies |
| `src/Gateway/Quota` | Usage counts and reservations |
| `src/Gateway/Health` | Cooldowns, trials, and provider checks |
| `src/Gateway/Intelligence` | Cache, privacy filters, replay, forecasts, and benchmarks |
| `src/Gateway/Providers` | Provider adapters |
| `src/Gateway/Data` | Database, migrations, and the built-in providers and routes |
| `web` | Dashboard, in React |
| `design-system` | Dashboard colours, type, and motion rules |
| `tools/MockUpstream` | Fake providers for tests and the demo |
| `tests` | Tests |

## Add a provider adapter

Most services work with the `openai` adapter and need no code. Write one only if a service needs changes to its requests or reports quota in its own way.

1. Add a class that extends `OpenAiAdapter` in `src/Gateway/Providers/Adapters.cs`, and give it a `Name`.
2. Override what differs: `Prepare` to change the request, `ReadQuota` to read rate limit headers, `Classify` to interpret errors, or `CheckAsync` to check the key.
3. Register it in `src/Gateway/Program.cs` next to the others.

It then appears in the **Adapter** list in the dashboard.

## Change the database

Edit the classes in `src/Gateway/Domain/Entities.cs`, then add a migration with the `dotnet-ef` tool:

```bash
dotnet ef migrations add YourChange --project src/Gateway --output-dir Data/Migrations
```

Migrations run when the gateway starts.

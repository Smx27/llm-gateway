<div align="center">

# Personal LLM Gateway

**One OpenAI-compatible endpoint in front of all your LLM providers.**

![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![React 19](https://img.shields.io/badge/React-19-149ECA?logo=react&logoColor=white)
![Docker](https://img.shields.io/badge/Docker-ready-2496ED?logo=docker&logoColor=white)
![Personal use only](https://img.shields.io/badge/use-personal%20only-F59E0B)

![The dashboard: figures counting up, live traffic between apps and providers, benchmarks, and the light theme](docs/images/demo.gif)

</div>

> [!IMPORTANT]
> **This project is for personal use only. Commercial use is not permitted.**

Your apps hold a gateway key and ask for a route such as `coding`. The gateway picks a model that supports the request, has quota left, is healthy, and is allowed by your spending policy. If a provider fails, it tries the next one.

[Features](#features) · [Screenshots](#screenshots) · [Run it](#run-it) · [Documentation](#documentation)

## Features

| | |
| --- | --- |
| **Smart routing** | Eight built-in strategies, your own weighted ones, and a route that matches the model to the kind of request |
| **Quota tracking** | Requests, tokens, and spend per minute, day, and month, with a warning before a limit runs out |
| **Failover** | Cooldowns and safe retries, with streaming support |
| **Spending control** | Free-only mode, daily and monthly caps, and limits for each client key |
| **Response cache** | Reuses answers to identical or similar prompts |
| **Privacy filters** | Masks or blocks keys, emails, card numbers, and similar data before anything is sent |
| **Playground and benchmarks** | Compare models side by side, or score them on short checked tests |
| **Quick find** | Press Ctrl+K or ⌘K to jump to a page, provider, route or model |
| **Traffic investigations** | Open a chart interval in the request log and search by client, route, model, provider, error or ID |
| **Usage reports** | Download CSVs for the selected period by time, provider, model or client |
| **Live dashboard** | Animated figures and a live view of each request, in dark and light themes, on desktop and phone |

Gemini, Groq, NVIDIA NIM, and OpenRouter are set up already. Any other OpenAI-compatible service can be added in the dashboard.

## Screenshots

These use the built-in demo, so the data is simulated.

### Overview

![Overview with key figures and live traffic](docs/images/overview.png)

### Live traffic and provider mix

Select a KPI card for its detailed timeline. Switch **Provider mix** between requests and tokens to see which providers handle the most work.

![Requests flowing from apps through the gateway to providers, with provider shares alongside](docs/images/live-traffic.png)

### Investigate a spike or export usage

Open **App requests → View requests** to inspect the busiest interval. Use **Export** on Overview to download a report for the full selected period. [Follow the illustrated guide](docs/dashboard.md#investigate-a-spike).

| Inspect an interval | Export a model report |
| --- | --- |
| ![Peak interval in the requests chart](docs/images/peak.png) | ![Preview of model usage before downloading CSV](docs/images/export.png) |

| Requests | Benchmarks |
| --- | --- |
| ![Request log](docs/images/requests.png) | ![Benchmark results by model](docs/images/benchmarks.png) |
| **Playground** | **Routing preview** |
| ![Two models answering the same prompt](docs/images/playground.png) | ![The order in which models would be tried](docs/images/routes.png) |
| **Providers** | **Privacy policy** |
| ![Provider quota and models](docs/images/providers.png) | ![Privacy and replay settings](docs/images/policy.png) |

<details>
<summary>Light theme and phone layout</summary>
<br>

![Overview in the light theme](docs/images/overview-light.png)

<img src="docs/images/mobile.png" alt="Overview on a phone" width="320">

</details>

## Run it

You need Docker. From the project folder:

```bash
docker compose up -d --build
docker compose exec gateway cat /data/admin-token
```

Open http://localhost:8080 and sign in with that token. Then:

1. **Providers:** add an API key for at least one provider.
2. **Client keys:** create a key for each app.
3. Point the app at the gateway:

```bash
curl http://localhost:8080/v1/chat/completions \
  -H "Authorization: Bearer gw-..." -H "Content-Type: application/json" \
  -d '{"model":"auto","stream":true,"messages":[{"role":"user","content":"Hello"}]}'
```

Set `ADMIN_TOKEN` and `MASTER_KEY` in `.env` to choose your own. `MASTER_KEY` encrypts provider keys, so back it up (or `/data/master.key`): without it, saved keys cannot be read. The port is bound to localhost. Put HTTPS in front before exposing it further.

## Try it without provider keys

```bash
node scripts/demo.mjs
```

This needs the .NET 10 SDK, Node 22+, and a built dashboard (`cd web && pnpm install && pnpm build`). It starts mock providers, fills in two months of made-up history, and keeps sending traffic with some failures. The admin token is `demo-admin`.

## Documentation

Full guides are in [`docs/`](docs/README.md).

- **Start here:** [Getting started](docs/getting-started.md) · [Connect your apps](docs/connect-apps.md)
- **Set it up your way:** [Providers and models](docs/providers.md) · [Routing and failover](docs/routing.md) · [Limits and spending](docs/limits-and-spending.md) · [Cache, privacy, and replay](docs/cache-and-privacy.md)
- **Day to day:** [Using the dashboard](docs/dashboard.md) · [Running and maintaining it](docs/operations.md) · [Troubleshooting](docs/troubleshooting.md)
- **Reference:** [API](docs/api.md) · [Development](docs/development.md)

## Not supported yet

- `/v1/responses`, `/v1/embeddings`, and the Anthropic `/v1/messages` API. Claude Code needs the last one.
- Checking model replies for sensitive data. Privacy filters cover what is sent, not what comes back.
- Caching across restarts. The cache lives in memory.
- More than one gateway process. Quota reservations live in memory and are saved to SQLite every second, so a crash can lose about a second of counts.

## Usage terms

This project is for personal use only. You may not use it, or any part of it, for commercial purposes.

The providers you connect have their own terms and limits, and those still apply.

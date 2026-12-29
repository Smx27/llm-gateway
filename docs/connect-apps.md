# Connect your apps

Any app that lets you set an OpenAI-compatible base URL can use the gateway. It needs three values:

| Setting | Value |
| --- | --- |
| Base URL | `http://localhost:8080/v1` |
| API key | A client key from the dashboard, starting with `gw-` |
| Model | A route such as `auto` or `coding` |

Create a separate client key for each app, so you can see its usage and limit it on its own.

The gateway supports the Chat Completions API. Apps that need OpenAI's Responses API or Anthropic's Messages API cannot connect, and that includes Claude Code.

App settings change over time. If an example below does not work, check the app's own documentation.

## Which model name to use

| Name | Picks from |
| --- | --- |
| `auto` | Every model you allow |
| `smart` | Every model, trying those suited to the prompt first |
| `coding` | Models tagged for coding |
| `balanced` | Models tagged as balanced |
| `free-fast` | Free, fast models |
| `free-reasoning` | Free models tagged for reasoning |
| `premium` | Paid models only. Blocked until you [allow paid models](limits-and-spending.md#allow-paid-models) |
| `gemini`, `groq` | That provider only |
| `gpt-4o-mini` | Free, fast models, for apps with that name built in |

You can also name one model directly, such as `groq/openai/gpt-oss-120b`. That request goes only to that model. See [Routing](routing.md) to change these routes or add your own.

## OpenCode

Set `GATEWAY_API_KEY` to your client key, and add the block for your version to `opencode.json`. Run `opencode --version` to check which you have. Then choose `gateway/coding`.

**Version 1:**

```json
{
  "$schema": "https://opencode.ai/config.json",
  "provider": {
    "gateway": {
      "npm": "@ai-sdk/openai-compatible",
      "name": "LLM Gateway",
      "options": {
        "baseURL": "http://localhost:8080/v1",
        "apiKey": "{env:GATEWAY_API_KEY}"
      },
      "models": {
        "coding": { "name": "Coding" },
        "auto": { "name": "Auto" }
      }
    }
  }
}
```

**Version 2:**

```json
{
  "$schema": "https://opencode.ai/config.json",
  "providers": {
    "gateway": {
      "name": "LLM Gateway",
      "env": ["GATEWAY_API_KEY"],
      "package": "@opencode/ai/providers/openai-compatible",
      "settings": { "baseURL": "http://localhost:8080/v1" },
      "models": {
        "coding": { "name": "Coding" },
        "auto": { "name": "Auto" }
      }
    }
  }
}
```

## Continue

Add this to Continue's `config.yaml`:

```yaml
name: LLM Gateway
version: 0.0.1
schema: v1
models:
  - name: Gateway coding
    provider: openai
    model: coding
    apiBase: http://localhost:8080/v1
    apiKey: gw-your-key
```

## Aider

```bash
export OPENAI_API_BASE=http://localhost:8080/v1
export OPENAI_API_KEY=gw-your-key
aider --model openai/coding
```

Keep the `openai/` prefix. Aider uses it to choose the API type.

## Open WebUI

Run it as part of the same Compose project, so it can reach the gateway by name. Save this as `compose.override.yaml` next to `compose.yaml`:

```yaml
services:
  open-webui:
    image: ghcr.io/open-webui/open-webui:main
    ports:
      - "127.0.0.1:3000:8080"
    environment:
      OPENAI_API_BASE_URL: http://gateway:8080/v1
      OPENAI_API_KEY: gw-your-key
    volumes:
      - open-webui:/app/backend/data
volumes:
  open-webui:
```

Run `docker compose up -d` and open http://localhost:3000. Any other app in Docker works the same way: inside a container, `localhost` means the container itself, so use `http://gateway:8080/v1`.

## Python

```python
from openai import OpenAI

client = OpenAI(base_url="http://localhost:8080/v1", api_key="gw-your-key")

stream = client.chat.completions.create(
    model="auto",
    messages=[{"role": "user", "content": "Hello"}],
    stream=True,
)
for chunk in stream:
    if chunk.choices:
        print(chunk.choices[0].delta.content or "", end="")
```

## JavaScript and TypeScript

```js
import OpenAI from 'openai'

const client = new OpenAI({ baseURL: 'http://localhost:8080/v1', apiKey: 'gw-your-key' })

const reply = await client.chat.completions.create({
  model: 'auto',
  messages: [{ role: 'user', content: 'Hello' }],
})
console.log(reply.choices[0].message.content)
```

Use the SDK on a server or in a script, not in a web page, where anyone could read the key.

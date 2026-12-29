# Getting started

You need Docker with Compose, and an API key from at least one provider. To look around without a key, use the [demo](#try-the-demo-first).

## 1. Start the gateway

From the project folder:

```bash
docker compose up -d --build
```

The dashboard is at http://localhost:8080. Only your own computer can reach it.

## 2. Sign in

![Admin sign-in screen before entering a token](images/sign-in.png)

The gateway creates an admin token the first time it starts. Print it with:

```bash
docker compose exec gateway cat /data/admin-token
```

Paste it into the sign-in page. To choose your own token instead, see [Settings](operations.md#settings).

## 3. Add a provider key

![Provider key form with an empty API key field and Save and check](images/provider-key.png)

1. Open **Providers** and choose a provider.
2. Select **Add API key**, paste the key, and select **Save and check**.

Gemini, Groq, NVIDIA NIM, and OpenRouter are already listed. The key is encrypted before it is stored, and the dashboard never shows it again.

> [!WARNING]
> Free-only mode is on by default, but it trusts the **Free on my account** setting on each model. If billing is turned on for your provider account, a model marked free can still cost money. Check that setting on each model before you send requests.

## 4. Create a client key

![Client key setup with route and provider restrictions](images/create-key.png)

Open **Client keys**, select **Create key**, and give it the name of the app that will use it. Copy the key straight away: it is shown only once.

## 5. Send a request

```bash
curl http://localhost:8080/v1/chat/completions \
  -H "Authorization: Bearer gw-your-key" \
  -H "Content-Type: application/json" \
  -d '{"model": "auto", "messages": [{"role": "user", "content": "Hello"}]}'
```

The request appears under **Requests**, with the model that answered it. If you get an error, see [Troubleshooting](troubleshooting.md).

Next: [connect your apps](connect-apps.md).

## Try the demo first

![Demo gateway showing live traffic from simulated clients](images/live-traffic.png)

The demo uses made-up providers and data, so it needs no keys. It needs the .NET 10 SDK, Node 22 or newer, and pnpm.

```bash
cd web && pnpm install && pnpm build && cd ..
node scripts/demo.mjs
```

Open http://localhost:8080 and sign in with `demo-admin`. Stop the Docker version first, because both use port 8080. The demo's data is erased each time it starts.

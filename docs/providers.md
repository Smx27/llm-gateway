# Providers and models

![Provider quota and models](images/providers.png)

A **provider** is an account with a service such as Groq. A **model** belongs to a provider. Both are managed on the **Providers** page.

## Provider keys

Select **Add API key** or **Replace key**. The gateway checks the key without using model quota.

If a provider rejects its key, the gateway stops using that provider for an hour. Replace the key, or select **Check** to try again now.

Changing a provider's host removes its saved key, so a key is never sent to a different service by accident.

## Add a provider

Any service with an OpenAI-compatible chat API can be added. Select **Add provider** and fill in:

| Field | Meaning |
| --- | --- |
| **ID** | Short name used in model names, such as `groq` in `groq/openai/gpt-oss-120b`. Cannot be changed later |
| **Base URL** | The part of the address before `/chat/completions` |
| **Adapter** | `openai`, unless the service is one of the four built in |
| **Daily reset time zone** | When the provider's daily limits start again |
| **Priority** | Lower numbers are tried first |
| **Weight** | Share of traffic when the `weighted` strategy is used |
| **Limits** | Limits shared by all of the provider's models. **Free models only** counts free models alone |

Then add its key and at least one model.

If the service runs on the same computer as Docker, `localhost` will not reach it from inside the container. Use an address the container can reach.

## Add a model

![Add a model form with model ID, prices, context window and capabilities](images/add-model.png)

Open the provider and select **Add model**. **Load the provider's model list** fills in suggestions if a key is saved.

- **Free on my account** decides whether free-only mode allows the model. Turn it off if the provider bills you for it.
- **Prices** are in USD per million tokens. A paid model without a price is never used, because spending caps could not apply to it. For a free model, the price is used only to work out savings.
- **Context window** and **Maximum output** stop the gateway from sending requests that are too large.
- **Supports** lists features. A request with images, for example, only goes to models with **Image input**.
- **Embeddings only** is for models used by the [semantic cache](cache-and-privacy.md#response-cache). They never answer chat requests.
- **Tags** decide which routes use the model. The built-in routes use `coding`, `reasoning`, `fast`, and `balanced`.

Select **Test** to send the model one short request. It counts toward your quota.

## Check the built-in values

The built-in models, prices, and limits came from provider pages in December 2026, and providers change them often. Compare them with your own account.

No free limits are set for Gemini or NVIDIA. Add yours on each model. Until then, the gateway learns about a limit only when the provider refuses a request.

## Provider states

| State | Meaning |
| --- | --- |
| Healthy | Working normally |
| Degraded | Some recent failures. Its models are tried last |
| Cooling down | Paused after a rate limit or repeated failures |
| Down | The key was rejected, or the latest check failed |
| No traffic yet | Nothing has been sent |
| No key | Add an API key to use it |
| Off | Turned off in its settings |

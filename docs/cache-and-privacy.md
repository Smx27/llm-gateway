# Cache, privacy, and replay

All three are off until you turn them on under **Policy**.

## Response cache

![Cache settings, embedding model and similarity threshold in the demo](images/cache.png)

**Policy > Cache** lets the gateway reuse an earlier answer instead of calling a provider.

- **Identical requests** matches the same messages and settings.
- **Identical and similar requests** also matches prompts that mean nearly the same thing. Choose an embedding model from a provider with a saved key. Each new prompt usually uses one request from that model.

What to know:

- Answers are kept apart for each client key and route.
- Requests with tools are never cached.
- Similar prompts must share the same earlier conversation, and the same numbers and words such as "not".
- Answers last 60 minutes by default. Up to 1,000 are kept in memory, and they are lost on restart.
- If similar prompts get the wrong answer, raise **Similarity needed**. The default is 0.95.

To skip the cache for one request, send the header `x-gateway-cache: bypass`. A route can have its own cache setting.

## Privacy filters

![Privacy and replay settings](images/policy.png)

**Policy > Privacy** checks prompts before they leave the gateway. There are separate settings for two groups:

| Group | Finds |
| --- | --- |
| **Passwords and keys** | Private keys, JWTs, and API keys from common services. An ordinary password is not recognised |
| **Personal data** | Email addresses, card numbers, phone numbers starting with `+`, Indian PANs, and US SSNs |

For each group, choose:

- **Send as written:** no check.
- **Mask, then restore in the reply:** the provider sees a stand-in such as `[EMAIL_1]`. Your app gets the real value back in the answer.
- **Reject the request:** nothing is sent, and the app gets a `sensitive_content_blocked` error.

> [!WARNING]
> Detection uses patterns, so it can miss things. It does not check names, street addresses, images, tool definitions, or anything the model writes back.

## What is stored

Request logs always hold the time, client key name, route, model, token counts, cost, result, and any error message from the provider. They do not hold prompts or replies. Logs are deleted after 90 days by default.

## Save and replay requests

![Details of a captured request with the model selector and Replay button](images/replay.png)

**Policy > Privacy > Save request content** can keep the content of failed requests or all requests. Values the privacy filters recognise are masked first, even when the filters are off, and the copy is encrypted. Copies are deleted after 24 hours by default. Replies are never saved.

To resend one, open it under **Requests**, choose a model, and select **Replay**. This uses quota. The masked values stay masked.

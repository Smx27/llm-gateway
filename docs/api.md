# API reference

## Endpoints

| Endpoint | Purpose |
| --- | --- |
| `POST /v1/chat/completions` | OpenAI Chat Completions, with or without streaming |
| `GET /v1/models` | Routes and models this key can ask for |
| `GET /healthz` | Returns `{"status":"ok"}`. Needs no key |

Other `/v1` paths, such as `/v1/responses`, `/v1/embeddings`, and `/v1/messages`, return 404.

Send a client key as `Authorization: Bearer gw-...` or `x-api-key: gw-...`. Request bodies can be up to 50 MB.

## Chat completions

`model` and `messages` are required. `model` is a route or a full model name such as `groq/openai/gpt-oss-120b`. Other fields are passed to the provider, so support for them depends on the model.

The gateway reads some fields to choose a model:

| Field | Effect |
| --- | --- |
| `stream` | Uses models that support streaming |
| `tools` | Uses models that support tool calling |
| Images in `messages` | Uses models that accept images |
| `response_format` | Uses models that support JSON output |
| `max_tokens`, `max_completion_tokens` | Uses models that allow that much output, and lowers the quota and cost reserved |

The `model` in the reply is the name your app asked for. The headers show which one answered.

## Headers

Request:

| Header | Effect |
| --- | --- |
| `x-gateway-cache: bypass` | Neither reads nor saves a cached answer. `Cache-Control: no-store` does the same |

Response:

| Header | Meaning |
| --- | --- |
| `x-request-id` | The ID shown in the request's details |
| `x-gateway-provider`, `x-gateway-model` | What answered. Not sent for cached answers |
| `x-gateway-cache` | `exact` or `semantic`, when the answer came from the cache |
| `Retry-After` | Seconds to wait after a 429, when known |

## Errors

Errors use OpenAI's format:

```json
{"error": {"message": "...", "type": "rate_limit_error", "param": null, "code": "key_limit_reached"}}
```

| Status | Code | Meaning |
| --- | --- | --- |
| 400 | `invalid_body` | The body is not JSON, or `model` or `messages` is missing |
| 400 | `invalid_request` | The provider rejected the request |
| 400 | `incompatible_request` | No available model supports the features or size |
| 400 | `sensitive_content_blocked` | A privacy filter rejected it |
| 401 | `invalid_api_key` | The client key is missing, wrong, expired, or paused |
| 402 | `spend_cap_reached` | It could go over your spending cap |
| 403 | `blocked_by_policy` | Matching models are paid, or not allowed for this key |
| 404 | `model_not_found` | No such route or model, or this key cannot use it |
| 404 | `unknown_endpoint` | That `/v1` path is not supported |
| 429 | `key_limit_reached` | The client key's own limit is used up |
| 429 | `providers_rate_limited` | Every matching provider is at its limit or cooling down |
| 502 | `upstream_failed` | Every model that was tried failed |
| 502 | `stream_interrupted` | The provider stopped partway. Sent as an event inside the stream |
| 503 | `no_provider_key` | No matching provider has a saved key |
| 503 | `no_route` | The route has no models |
| 503 | `no_provider_available` | Matching models are turned off, down, or have no price |
| 504 | `upstream_timeout` | The provider took too long |

The dashboard uses a separate API under `/admin/api`, which needs the admin token. It is internal and may change.

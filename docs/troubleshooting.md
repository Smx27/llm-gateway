# Troubleshooting

Start with **Requests** in the dashboard. **Details** shows every model that was tried and why it failed. **Routes > Preview a decision** shows why a model is being skipped.

## Errors in your app

If errors came in a burst, [open the affected interval](dashboard.md#investigate-a-spike) and select **Failed**. Search by request ID or error code to narrow the list.

![Request search within a selected time interval](images/interval.png)

**401 `invalid_api_key`**
Use a client key that starts with `gw-`, not the admin token or a provider key. Check that it has not expired or been paused.

**404 `model_not_found`**
Check the spelling of the route, and whether the client key is limited to other routes. If you added `/v1` to the base URL and the app adds it too, the code is `unknown_endpoint` instead.

**403 `blocked_by_policy`**
The matching models are paid, or the key cannot use those providers. See [Allow paid models](limits-and-spending.md#allow-paid-models).

**402 `spend_cap_reached` with budget left**
The gateway checks the largest possible cost. Set `max_tokens` in the request, or raise the cap.

**429 `providers_rate_limited`**
Every matching provider is at its limit. Wait for the time in `Retry-After`, add another provider, or use a route with more models, such as `auto`.

**503 `no_provider_key`**
Add an API key under **Providers**.

**400 `incompatible_request`**
No available model supports what was sent, for example images or a very long prompt. Check **Supports** and **Context window** on your models.

All codes are in the [API reference](api.md#errors).

## Connection problems

**An app in Docker cannot connect**
Inside a container, `localhost` is the container itself. Put the app in the same Compose project and use `http://gateway:8080/v1`. See the [Open WebUI example](connect-apps.md#open-webui).

**Another device cannot connect**
The port is open only to your own computer. See [Use it from other devices](operations.md#use-it-from-other-devices).

**Port 8080 is already in use**
See [Change the port](operations.md#change-the-port).

**Replies arrive all at once instead of streaming**
Turn off response buffering in your reverse proxy.

## Dashboard problems

**The admin token is lost**
Run `docker compose exec gateway cat /data/admin-token`. If you set `ADMIN_TOKEN` in `.env`, that value is used instead.

**"Too many failed sign-ins"**
Wait a minute and try again.

**A provider shows "No key" after a restart or a move**
The master key probably changed. `docker compose logs gateway` will say that the stored key cannot be decrypted. Put the old `MASTER_KEY` back, or enter the provider keys again.

**A provider shows "Down"**
Its key was rejected or the latest check failed. Fix the key or connection, then select **Check**.

**Quota does not match the provider's site**
Usage outside the gateway is not counted. Select **Correct** next to the quota and enter the right figure.

## Unexpected answers

**An old or wrong answer keeps coming back**
It may be cached. Look for "exact cache" or "semantic cache" under **Requests**. Clear the cache or raise **Similarity needed** under **Policy > Cache**.

**The model says it sees `[EMAIL_1]`**
A privacy filter masked that value. See [Privacy filters](cache-and-privacy.md#privacy-filters).

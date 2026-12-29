# Limits and spending

## Client keys

![Client access controls, quotas, expiration and paid model permission](images/create-key.png)

Each app should have its own client key. A key can be limited by:

- **Routes:** the model names it may use. Empty means all routes and direct model names.
- **Providers:** the providers its requests may go to. Empty means all.
- **Limits:** requests, tokens, or USD per minute, day, or month. Days and months are counted in UTC.
- **Expires:** the key stops working at that time.
- **May use paid models:** off by default.

Clear **Key is active** to pause a key. Deleting it cannot be undone, and the app stops working at once. The gateway stores only a hash, so a lost key has to be replaced.

## Provider quota

Limits are set on a provider or on a single model. The gateway reserves quota before each request and corrects the figure when the real usage is known, so several requests at once cannot go over a limit it knows about.

Each figure says where it came from:

- **Reported:** the provider sent it.
- **Estimated:** counted from requests through the gateway.
- **Unknown:** no limit is known.

If you use the same provider key outside the gateway, estimates will be too low. Select **Correct** next to the quota and enter the figure from the provider's site.

The gateway stops 10% short of daily and monthly provider limits by default. Change **Quota held back** under **Policy > Routing and failover**. Spending caps and client key limits are used in full.

## Forecasts

The overview warns you when a daily or monthly limit is likely to run out before it resets. Forecasts use the last three hours of traffic and need at least five requests.

## Free-only mode

![Spending policy showing the free-only switch and spending caps](images/spending.png)

**Policy > Spending > Free models only** is on by default and keeps paid models out of every route. It relies on **Free on my account** being right for each model. The gateway cannot see whether your provider account has billing turned on.

## Allow paid models

All of these have to be true before a paid model is used:

1. **Free models only** is off.
2. The client key has **May use paid models** on.
3. The model has a price.
4. The app asked for a paid model by name, or used a **Paid only** route such as `premium`. Turning on **Allow failover from free to paid** lets any route use paid models.
5. The request fits under your spending caps.

## Spending caps

The defaults are $5 a day and $20 a month, counted in UTC. Before each paid request, the gateway checks its largest possible cost against what is left. A request with no output limit counts as the model's full maximum, so set `max_tokens` if requests are refused while you still have budget.

Caps use the prices you enter and only cover requests through the gateway. Set a budget with your provider too.

# Routing and failover

A **route** is a name your apps use as the model, such as `coding`. The gateway decides which real model answers.

## What happens to a request

1. The client key is checked, and the route name gives a set of models.
2. If caching is on and a saved answer matches, that answer is returned.
3. Models that cannot take the request are dropped: turned off, missing a feature, too small, against policy, cooling down, or out of quota.
4. The rest are put in order by the route's strategy. Degraded models go last.
5. Quota is reserved, and the first model is called.
6. If it fails in a way that is safe to retry, the next model is tried.

To see this for any route, open **Routes > Preview a decision**. It lists the order and why each other model was skipped. Nothing is sent to a provider.

![The order in which models would be tried](images/routes.png)

## Add or change a route

Open **Routes** and select **Add route** or **Edit**.

- **By rule** picks models by tag, provider, and price. New models that match join automatically.
- **From an ordered list** uses exactly the models you choose. Use the `priority` strategy to follow your order.
- **Price tier** limits the route to free or paid models. **Paid only** also counts as asking for paid models on purpose.
- **Strategy** and **Cache** follow the global settings unless you change them here.

## Strategies

![Strategies tab with the weights of a custom strategy](images/strategies.png)

The global strategy is set under **Policy > Routing and failover**. The default is `free-first`.

| Strategy | Tries first |
| --- | --- |
| `free-first` | Free models, then provider priority |
| `quota-aware` | Free models, then those with the largest share of quota left |
| `quota-paced` | Free models, then those furthest ahead of an even spend over the day or month |
| `priority` | Your provider priority, or the order of the route's list |
| `cheapest` | The lowest price. Free counts as zero |
| `lowest-latency` | The fastest recent first token. Untested models go first, so they get measured |
| `round-robin` | Each model in turn |
| `weighted` | Random, in proportion to provider weight |

To make your own, open **Routes > Strategies**. Give quota left, speed, low cost, reliability, and provider priority a weight from 0 to 10. The model with the highest score goes first. `balanced-score` is included as an example.

## The `smart` route

`smart` sorts each prompt with simple word rules on your own machine, then tries models with the matching tag first. It uses no tokens. Other models are still used if none of those are available.

| Kind of request | Preferred tag |
| --- | --- |
| Coding | `coding` |
| Reasoning | `reasoning` |
| Summarization, extraction | `fast` |
| Chat | `balanced` |

To do this on another route, turn on **Match the model to the request**.

## When a provider fails

A request is tried up to 3 times by default. You can change that under **Policy > Routing and failover**, and turn retries off for rate limits, timeouts, or provider errors.

Two rules cannot be turned off:

- **A reply that has started is never restarted.** If a stream breaks after text has reached your app, the app gets an error.
- **A paid request that may have been processed is never repeated,** because you might be billed twice.

| Failure | Pause before the model is used again |
| --- | --- |
| Rate limit | The time the provider gives. Otherwise 60 seconds, doubling each time up to 30 minutes |
| Daily limit | Until the provider's daily reset |
| Payment needed, or model not found | 1 hour |
| Timeout or server error | After 3 failures in a row: 60 seconds, doubling up to 30 minutes |
| API key rejected | 1 hour for the whole provider |

After a pause, one request is let through as a trial before normal traffic returns.

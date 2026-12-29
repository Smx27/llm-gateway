# Using the dashboard

## Quick find

Press **Ctrl+K** (Mac: **⌘K**) or choose **Quick find** in the sidebar. On a phone, open the menu first. Type part of a page, provider, route or model name. Use ↑ and ↓ to select a result, **Enter** to open it, or **Esc** to cancel. You can also tap a result.

![Searching for Gemini across providers, routes and individual models](images/quick-find.png)

Choosing a model opens its provider and highlights the matching model. Choosing a route highlights it in **Routes**. Searching does not send a model request.

## Overview

![Overview with key figures and live traffic](images/overview.png)

- **Key figures** cover the period chosen at the top. Select a card to inspect its chart and hover or tap to read a time interval. Arrows compare with the period before it, and appear once there is enough history.
- **Provider mix** splits provider usage by requests or tokens. Hover over a segment or focus a provider name to see its total. Select a name to open its settings. Cache hits without a provider are excluded; gateway calls are included.
- **Saved on free models** is what the same tokens would have cost at the prices entered for those models.
- **Live traffic** shows each app request moving to a provider and back. Red is a failed attempt, and cyan is an answer from the cache. Recent requests are played when the page opens.
- **Remaining capacity** shows the quota closest to running out for each provider.

Select **Pause** to stop traffic animations. Counts still update. The pause setting survives range changes and reloads in this tab. The dashboard respects your device’s reduced-motion preference.

## Investigate a spike

1. Choose a time range on **Overview**, then select **App requests**, **Total tokens**, **Success rate** or **Avg. latency**.
2. The chart selects the highest interval, or the lowest for success rate. Pick a different point on the chart or use the list below it. Times are local. The newest interval can still be in progress.

![App requests with the peak interval selected and View requests below the chart](images/peak.png)

3. Select **View requests**. The highlighted time window stays in place while you search or change tabs. **Total tokens** opens **All**, because internal calls also consume tokens. Other cards open **Apps**.
4. For example, search for `opencode` to isolate one client. Choose **Details** to check retries, latency, and the model that answered. **Clear interval** returns to the default live log.

![Request log narrowed to a time interval and a client name](images/interval.png)

## Export usage

Choose the period on **Overview** and select **Export**. This takes a snapshot of the displayed period, not just the peak interval. The button appears once usage is available. Choose a report, review up to five example rows, then select **Download CSV** for all rows. Reopen Export to refresh the snapshot.

![Model report showing the preview and Download CSV button](images/export.png)

| Report | Use it for |
| --- | --- |
| Timeline | Compare app requests, failures, cache hits, tokens, estimated savings and average latency across recorded intervals. |
| Providers by interval | Track requests, tokens and USD cost by provider over time. Calls without a provider, including cache hits, are omitted. |
| Models | Compare model usage, cost and average latency. Only requests with a recorded model are included. |
| Clients | Attribute requests, tokens and cost to client names, including internal gateway activity. |

CSV timestamps and filename dates use UTC. Empty intervals are omitted. App failures exclude client cancellations (499); the **Failed** log tab includes all HTTP errors, including 499. Token counts include gateway calls and may be estimated. Exports are built in your browser without prompts, replies or key values. Review client and model names before sharing.

## Requests

![Request log](images/requests.png)

Select **Apps**, **Gateway**, **All**, **Failed**, **Retried**, **Cached** or **Replayable**. Enter part of a client name, route, provider ID, model, error code or request ID and press **Search**. This searches retained metadata, not prompts or responses. **Load older** keeps the current search and interval. **Clear search** removes only the text filter.

Select **Details** to see every model that was tried and why it failed.

![Request details with attempt history and replay controls](images/replay.png)

The gateway's own calls are playground, benchmark, replay, test, and semantic cache requests. They use quota too.

## Playground

![Two models answering the same prompt](images/playground.png)

Send one prompt to as many as six models and compare the answers, speed, and cost. Privacy filters apply. Prompts are not saved.

## Benchmarks

![Benchmark results by model](images/benchmarks.png)

**Run benchmark** gives each chosen model nine short tests with answers that can be checked automatically: following instructions, JSON, reasoning, coding, and tool use. Select a mark to read the answer.

- Each test uses one request from the model's quota.
- If a per-minute limit is reached, the test waits. If the model still cannot answer, the test is skipped.
- **Add test** creates your own. The answer can be checked for exact text, text it contains, a pattern, or JSON.

Treat the scores as a quick comparison. Nine short tests cannot tell you how a model handles your real work.

## Other pages

- **Providers:** [Providers and models](providers.md)
- **Routes:** [Routing and failover](routing.md)
- **Client keys:** [Limits and spending](limits-and-spending.md)
- **Policy:** [Spending](limits-and-spending.md), [routing](routing.md), [cache and privacy](cache-and-privacy.md), and [monitoring](operations.md#health-checks)

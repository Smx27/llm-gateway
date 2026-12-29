export type Metric = 'requests' | 'tokens' | 'usd'
export type Window = 'minute' | 'day' | 'month'
export type Limit = { metric: Metric; window: Window; limit: number; freeModelsOnly?: boolean }
export type Quota = { scope: string; metric: Metric; window: Window; used: number; limit: number | null; remaining: number | null; source: 'reported' | 'estimated' | 'unknown'; resetAt: string }
export type HealthState = 'Unknown' | 'Healthy' | 'Degraded' | 'CoolingDown' | 'Down'
export type Health = { state: HealthState; successRate: number | null; latencyMs: number | null; ttftMs: number | null; until: string | null; reason: string | null; samples: number }
export type Model = {
  id: number; providerId: string; model: string; enabled: boolean; isFree: boolean; inputPrice: number; outputPrice: number; contextWindow: number; maxOutput: number | null
  tools: boolean; vision: boolean; json: boolean; reasoning: boolean; streaming: boolean; embedding: boolean; tags: string[]; limits: Limit[]
}
export type ProviderConfig = { id: string; name: string; adapter: string; baseUrl: string; enabled: boolean; priority: number; weight: number; resetTimeZone: string; limits: Limit[]; keyHint: string | null }
export type ModelState = { config: Model; health: Health; quota: Quota[] }
export type Provider = { config: ProviderConfig; hasKey: boolean; blocked: string | null; probes: { at: string; ok: boolean; latencyMs: number; detail: string }[]; quota: Quota[]; freeQuota: Quota[]; models: ModelState[] }
export type Alias = { name: string; description: string; strategy: string | null; providerId: string | null; tag: string | null; tier: 'any' | 'free' | 'paid'; targets: number[]; classify: boolean; cacheMode: CacheMode | null }
export type CacheMode = 'off' | 'exact' | 'semantic'
export type PrivacyAction = 'off' | 'mask' | 'block'
export type Strategy = { name: string; quota: number; speed: number; cost: number; reliability: number; priority: number }
export type ClientKey = { id: number; name: string; prefix: string; enabled: boolean; createdAt: number; expiresAt: number | null; allowPaid: boolean; allowedModels: string[]; allowedProviders: string[]; limits: Limit[] }
export type Settings = {
  freeOnly: boolean; allowPaidFallback: boolean; strategy: string; maxAttempts: number; retryRateLimit: boolean; retryTimeout: boolean; retryServerError: boolean
  reservePercent: number; cooldownSeconds: number; firstTokenTimeoutSeconds: number; streamIdleTimeoutSeconds: number; requestTimeoutSeconds: number
  probeIntervalSeconds: number; modelProbesPerDay: number; dailyUsdCap: number; monthlyUsdCap: number; logRetentionDays: number
  cacheMode: CacheMode; cacheTtlMinutes: number; semanticThreshold: number; embeddingModelId: number | null
  secretAction: PrivacyAction; personalDataAction: PrivacyAction; captureMode: 'off' | 'failed' | 'all'; captureRetentionHours: number
}
export type State = { settings: Settings; strategies: string[]; customStrategies: Strategy[]; categories: Record<string, string>; cacheEntries: number; adapters: string[]; globalQuota: Quota[]; providers: Provider[]; aliases: { config: Alias; members: number[] }[]; keys: { config: ClientKey; quota: Quota[] }[] }
type Totals = { requests: number; failed: number; fallbacks: number; cacheHits: number; redactions: number; inputTokens: number; outputTokens: number; freeTokens: number; cost: number; saved: number; latency: number }
export type Overview = {
  from: number; to: number; bucketMs: number
  totals: Totals | null; previous: Totals | null
  trend: { bucket: number; requests: number; failed: number; cacheHits: number; tokens: number; saved: number; latency: number | null }[]
  series: { bucket: number; providerId: string; requests: number; tokens: number; cost: number }[]
  models: { providerId: string; model: string; requests: number; tokens: number; cost: number; latency: number }[]
  clients: { name: string; requests: number; tokens: number; cost: number }[]
  categories: { name: string; requests: number; tokens: number }[]
}
export type RequestRow = {
  id: string; time: number; keyName: string; requestedModel: string; providerId: string | null; model: string | null; stream: boolean; isFree: boolean; status: number; error: string | null
  inputTokens: number; outputTokens: number; tokensEstimated: boolean; costUsd: number; savedUsd: number; latencyMs: number; ttftMs: number | null; attemptCount: number
  category: string | null; cache: string | null; redactions: number; captured: boolean
  attempts: { provider: string; model: string; outcome: string; status: number | null; detail: string | null; ms: number }[]
}
export type Explanation = {
  strategy: string
  candidates: { provider: string; model: string; isFree: boolean; health: HealthState; quotaRemaining: number | null; ttftMs: number | null }[]
  rejected: { provider: string; model: string; reason: string; detail: string; retryAt: string | null }[]
}
export type HealthEvent = { id: number; time: number; providerId: string; model: string | null; kind: string; detail: string }

export type Forecast = { scope: string; provider: string; model: string | null; metric: Metric; window: Window; perHour: number; runsOutAt: string; resetAt: string; beforeReset: boolean }
export type Reply = { modelId: number; model: string; ok: boolean; content: string; toolCalls: unknown[] | null; latencyMs: number; inputTokens: number; outputTokens: number; costUsd: number; error: string | null }
export type BenchmarkTest = { id: number; name: string; category: string; prompt: string; check: string; expected: string }
export type BenchmarkResult = { id: number; model: string; test: string; category: string; outcome: 'passed' | 'failed' | 'skipped'; latencyMs: number; outputTokens: number; costUsd: number; output: string }
export type BenchmarkRun = { id: number; time: number; status: string; total: number; results: BenchmarkResult[] }
export type Benchmarks = { runs: BenchmarkRun[]; builtIn: BenchmarkTest[]; custom: BenchmarkTest[] }

const STORAGE = 'gateway-admin-token'
export const token = {
  get: () => sessionStorage.getItem(STORAGE),
  set: (value: string) => sessionStorage.setItem(STORAGE, value),
  clear: () => sessionStorage.removeItem(STORAGE),
}

export class ApiError extends Error {
  constructor(public status: number, message: string) { super(message) }
}

export async function api<T = void>(path: string, method = 'GET', body?: unknown): Promise<T> {
  const response = await fetch(`/admin/api/${path}`, {
    method,
    headers: { Authorization: `Bearer ${token.get() ?? ''}`, ...(body !== undefined && { 'Content-Type': 'application/json' }) },
    body: body === undefined ? undefined : JSON.stringify(body),
  }).catch(() => { throw new ApiError(0, 'The gateway is not reachable.') })
  const text = await response.text()
  if (!response.ok) {
    let message = `Request failed (${response.status})`
    try { const p = JSON.parse(text); message = p.detail ?? p.title ?? message } catch { /* keep default */ }
    throw new ApiError(response.status, message)
  }
  return (text ? JSON.parse(text) : undefined) as T
}

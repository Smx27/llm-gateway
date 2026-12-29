import { useState } from 'react'
import { api, type CacheMode, type PrivacyAction, type Settings } from '../api'
import { useSection, useStore } from '../store'
import { Button, Check, Field, NumberInput, Page, Panel, QuotaBar, Select, Tabs } from '../ui'

const about: Record<string, string> = {
  'free-first': 'Free models first, then provider priority.', 'quota-aware': 'Whichever has the largest share of its quota left.', 'quota-paced': 'Whichever is furthest ahead of an even spend across the day or month.',
  priority: 'Your provider priority, top to bottom.', cheapest: 'Lowest list price. Free counts as zero.', 'lowest-latency': 'Fastest recent first token. Untested models get tried first.', 'round-robin': 'Takes turns.', weighted: 'Random, in proportion to provider weight.',
}
const tabs = { spending: 'Spending', routing: 'Routing and failover', cache: 'Cache', privacy: 'Privacy', monitoring: 'Monitoring' }
type NumberKey = { [K in keyof Settings]: Settings[K] extends number ? K : never }[keyof Settings]

export function Policy() {
  const { state, run } = useStore()
  const [draft, setDraft] = useState<Settings | null>(null)
  const [section, go] = useSection('policy')
  const tab = section in tabs ? (section as keyof typeof tabs) : 'spending'
  const s = draft ?? state.settings
  const set = (patch: Partial<Settings>) => setDraft({ ...s, ...patch })
  const number = (key: NumberKey, label: string, hint?: string, min = 1, max?: number) => <Field label={label} hint={hint}><NumberInput required min={min} max={max} value={s[key]} onValue={(n) => set({ [key]: n ?? 0 })} /></Field>
  const privacy = (key: 'secretAction' | 'personalDataAction', label: string, hint: string) => <Field label={label} hint={hint}><Select value={s[key]} onChange={(e) => set({ [key]: e.target.value as PrivacyAction })}><option value="off">Send as written</option><option value="mask">Mask, then restore in the reply</option><option value="block">Reject the request</option></Select></Field>
  const embedders = state.providers.flatMap((p) => p.models.map((m) => ({ ...m.config, ready: p.hasKey }))).filter((m) => m.embedding)
  return (
    <form onSubmit={(e) => { e.preventDefault(); run(async () => { await api('settings', 'PUT', s); setDraft(null); return 'Policy saved' }) }}>
      <Page title="Policy" intro="Rules for every app and route." actions={<>{draft && <span className="text-sm text-warn">Unsaved changes</span>}{draft && <Button onClick={() => setDraft(null)}>Discard</Button>}<Button type="submit" variant="primary" disabled={!draft}>Save changes</Button></>}>
        <Tabs label="Policy section" value={tab} options={tabs} onChange={go} />
        <div className="max-w-4xl space-y-4">
          {tab === 'spending' && <Panel title="Spending"><div className="space-y-5">
            <Check label="Free models only" hint="Paid models are excluded from every route. This relies on each model being marked free or paid correctly." checked={s.freeOnly} onChange={(freeOnly) => set({ freeOnly })} />
            <Check label="Allow failover from free to paid" hint="When off, paid models are used only if an app asks for a paid route or names a paid model." checked={s.allowPaidFallback} onChange={(allowPaidFallback) => set({ allowPaidFallback })} />
            <div className="grid gap-4 sm:grid-cols-2">{number('dailyUsdCap', 'Daily cap, USD', 'Checked before each request against its largest possible cost.', 0)}{number('monthlyUsdCap', 'Monthly cap, USD', undefined, 0)}</div>
            <div className="grid gap-4 sm:grid-cols-2">{state.globalQuota.filter((q) => q.metric === 'usd' && q.limit != null).map((q) => <QuotaBar key={q.window} quota={q} />)}</div>
          </div></Panel>}
          {tab === 'routing' && <><Panel title="Routing"><div className="grid gap-4 sm:grid-cols-2">
            <Field label="Default strategy" hint={about[s.strategy] ?? 'Your own weighted strategy.'}><Select value={s.strategy} onChange={(e) => set({ strategy: e.target.value })}>{state.strategies.map((x) => <option key={x}>{x}</option>)}</Select></Field>
            {number('reservePercent', 'Quota held back, percent', 'Stops this far short of each daily and monthly provider limit.', 0, 90)}
          </div></Panel>
          <Panel title="Failover"><div className="space-y-5">
            <div className="grid gap-3 sm:grid-cols-3"><Check label="After a rate limit" checked={s.retryRateLimit} onChange={(v) => set({ retryRateLimit: v })} /><Check label="After a timeout" checked={s.retryTimeout} onChange={(v) => set({ retryTimeout: v })} /><Check label="After a provider error" checked={s.retryServerError} onChange={(v) => set({ retryServerError: v })} /></div>
            <p className="text-sm text-soft">A reply that has started streaming is never restarted, and a paid request that may have been processed is never repeated.</p>
            <div className="grid gap-4 sm:grid-cols-2">{number('maxAttempts', 'Attempts per request', undefined, 1, 10)}{number('cooldownSeconds', 'First cooldown, seconds', 'Doubles with each repeat, up to 30 minutes.')}{number('firstTokenTimeoutSeconds', 'Wait for first token, seconds')}{number('streamIdleTimeoutSeconds', 'Longest pause in a stream, seconds')}{number('requestTimeoutSeconds', 'Non-streaming timeout, seconds')}</div>
          </div></Panel></>}
          {tab === 'cache' && <Panel title="Response cache" note="Kept in memory and separate for each client key. Requests with tools are never cached." actions={<Button onClick={() => run(async () => { await api('cache/clear', 'POST'); return 'Cache cleared' })}>Clear {state.cacheEntries} saved</Button>}><div className="space-y-5">
            <Field label="Reuse answers for" hint="Apps can skip the cache with the header x-gateway-cache: bypass."><Select value={s.cacheMode} onChange={(e) => set({ cacheMode: e.target.value as CacheMode })}><option value="off">Nothing (cache off)</option><option value="exact">Identical requests</option><option value="semantic">Identical and similar requests</option></Select></Field>
            {s.cacheMode !== 'off' && number('cacheTtlMinutes', 'Keep answers for, minutes', undefined, 1, 43200)}
            {s.cacheMode === 'semantic' && <><Field label="Embedding model" hint="Compares prompts by meaning. Each new prompt uses one request from this model."><Select required value={s.embeddingModelId ?? ''} onChange={(e) => set({ embeddingModelId: e.target.value ? Number(e.target.value) : null })}><option value="">Choose a model</option>{embedders.map((m) => <option key={m.id} value={m.id}>{m.providerId}/{m.model}{m.ready ? '' : ' (no API key)'}</option>)}</Select></Field>
              {number('semanticThreshold', 'Similarity needed, 0.8 to 1', 'Higher is safer. Prompts with different numbers or a different "not" never match.', 0.8, 1)}</>}
          </div></Panel>}
          {tab === 'privacy' && <><Panel title="Before sending to a provider"><div className="space-y-5">
            {privacy('secretAction', 'Passwords and keys', 'Finds private keys, JWTs, and API keys from common services.')}
            {privacy('personalDataAction', 'Personal data', 'Finds email addresses, card numbers, phone numbers starting with +, Indian PANs, and US SSNs.')}
            <p className="text-sm text-soft">Detection uses patterns, so it can miss things. Names, addresses, and images are not checked.</p>
          </div></Panel>
          <Panel title="Saving requests for replay"><div className="grid gap-4 sm:grid-cols-2">
            <Field label="Save request content" hint="Sensitive values are masked and the copy is encrypted. Replies are not saved."><Select value={s.captureMode} onChange={(e) => set({ captureMode: e.target.value as Settings['captureMode'] })}><option value="off">Never</option><option value="failed">Failed requests</option><option value="all">All requests</option></Select></Field>
            {number('captureRetentionHours', 'Delete after, hours', undefined, 1, 720)}
          </div></Panel></>}
          {tab === 'monitoring' && <Panel title="Monitoring and logs"><div className="grid gap-4 sm:grid-cols-2">{number('probeIntervalSeconds', 'Provider check interval, seconds', 'Uses no model quota.', 15)}{number('modelProbesPerDay', 'Model test requests per day', 'Each one counts toward free quota. 0 turns them off.', 0)}{number('logRetentionDays', 'Keep request logs, days')}</div></Panel>}
        </div>
      </Page>
    </form>
  )
}

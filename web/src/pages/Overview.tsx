import { AlertTriangle, ChevronDown, Terminal } from 'lucide-react'
import { useMemo, useState } from 'react'
import { Bar, BarChart, CartesianGrid, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import type { Forecast, HealthEvent, Overview as Data, Provider, RequestRow } from '../api'
import { amount, clock, count, ms, tightest, until, usd } from '../format'
import { calm } from '../motion'
import { usePoll, useStore } from '../store'
import { Empty, Mono, Page, Panel, QuotaBar, Scroll, Skeleton, Status, Tabs } from '../ui'
import { Flow, Latest, POLL } from './Flow'
import { Kpis } from './Kpis'
import { Reports } from './Reports'

export function providerState(p: Provider) {
  if (!p.config.enabled) return 'Off' as const
  if (!p.hasKey) return 'NoKey' as const
  if (p.blocked || (p.probes.length > 0 && !p.probes.at(-1)!.ok)) return 'Down' as const
  const active = p.models.filter((m) => m.config.enabled).map((m) => m.health.state)
  if (active.length > 0 && active.every((s) => s === 'CoolingDown')) return 'CoolingDown' as const
  if (active.some((s) => s === 'CoolingDown' || s === 'Degraded')) return 'Degraded' as const
  return p.probes.length > 0 || active.includes('Healthy') ? ('Healthy' as const) : ('Unknown' as const)
}

function Capacity({ provider, forecast, color }: { provider: Provider; forecast?: Forecast; color: string }) {
  const chat = provider.models.filter((m) => m.config.enabled && !m.config.embedding)
  const quota = tightest([...provider.quota, ...provider.freeQuota, ...chat.flatMap((m) => m.quota)])
  const model = quota?.scope.startsWith('model:') && provider.models.find((m) => `model:${m.config.id}` === quota.scope)?.config.model
  const latencies = chat.map((m) => m.health.ttftMs ?? m.health.latencyMs).filter((n) => n != null)
  return (
    <li className="rise flex flex-col gap-3 rounded-lg border border-line bg-panel p-4">
      <div className="flex items-start justify-between gap-2">
        <a href={`#providers/${provider.config.id}`} className="flex min-w-0 items-center gap-2 font-semibold hover:underline"><span aria-hidden className="size-2.5 shrink-0 rounded-sm" style={{ background: color }} />{provider.config.name}</a>
        <Status state={providerState(provider)} detail={provider.blocked ?? provider.probes.at(-1)?.detail} />
      </div>
      {!provider.hasKey ? <a className="text-sm underline" href={`#providers/${provider.config.id}`}>Add an API key</a>
        : quota ? <QuotaBar quota={quota} /> : <p className="text-sm text-soft">No daily limit is known for this provider.</p>}
      <p className="mt-auto text-[13px] text-soft">
        {model && <Mono className="block break-all">{model}</Mono>}
        {latencies.length > 0 && `Fastest model: ${ms(Math.min(...latencies))}. `}
        {forecast && (forecast.beforeReset ? <span className="text-warn">Runs out about {clock(forecast.runsOutAt)}.</span> : 'Lasts until reset at this rate.')}
      </p>
    </li>
  )
}

const Warning = ({ f, name }: { f: Forecast; name: (id: string) => string }) => <><strong className="font-semibold">{f.model ?? name(f.provider)}</strong> will run out of {f.window === 'day' ? 'daily' : 'monthly'} {f.metric} about {clock(f.runsOutAt)}, before it resets in {until(f.resetAt)}. <span className="text-soft">Using {amount(f.metric, f.perHour)} an hour.</span></>

function Ranking({ rows }: { rows: { name: string; note?: string; value: number; detail: string }[] }) {
  const max = Math.max(1, ...rows.map((r) => r.value))
  return <ol className="space-y-3">{rows.slice(0, 8).map((r) => (
    <li key={r.name + r.note} className="text-sm">
      <div className="flex justify-between gap-3"><span className="min-w-0 truncate" title={r.name}>{r.name}{r.note && <span className="text-soft"> {r.note}</span>}</span><span className="font-mono text-[13px] whitespace-nowrap">{r.detail}</span></div>
      <div className="mt-1 h-1 rounded-full bg-sunk"><div className="h-full rounded-full bg-soft grow-x transition-[width] duration-700" style={{ width: `${(100 * r.value) / max}%` }} /></div>
    </li>))}</ol>
}

const ranges = { '1h': '1 hour', '24h': '24 hours', '7d': '7 days', '30d': '30 days' }
const metrics = { requests: 'Requests', tokens: 'Tokens', cost: 'Spend' }

export function Overview() {
  const { state } = useStore()
  const [range, setRange] = useState<keyof typeof ranges>('24h')
  const [metric, setMetric] = useState<keyof typeof metrics>('requests')
  const { data, error } = usePoll<Data>(`overview?range=${range}`, 10)
  const feed = usePoll<RequestRow[]>('requests?filter=apps', POLL)
  const forecasts = usePoll<Forecast[]>('forecast', 30).data ?? []
  const events = usePoll<HealthEvent[]>('events', 10).data ?? []
  const warnings = forecasts.filter((f) => f.beforeReset)
  const t = data?.totals

  const { rows, ids } = useMemo(() => {
    const ids = state.providers.map((p) => p.config.id).filter((id) => data?.series.some((s) => s.providerId === id))
    if (!data) return { rows: [], ids }
    const rows: Record<string, number>[] = []
    for (let b = data.from; b <= data.to; b += data.bucketMs) rows.push({ bucket: b, ...Object.fromEntries(ids.map((id) => [id, 0])) })
    const byBucket = new Map(rows.map((r) => [r.bucket, r]))
    for (const s of data.series) { const row = byBucket.get(s.bucket); if (row) row[s.providerId] = s[metric] }
    return { rows, ids }
  }, [data, metric, state.providers])
  const color = (id: string) => `var(--c${(state.providers.findIndex((p) => p.config.id === id) % 6) + 1}, var(--edge))`
  const name = (id: string) => state.providers.find((p) => p.config.id === id)?.config.name ?? id
  const label = (v: number) => new Date(v).toLocaleString('en', range === '7d' || range === '30d' ? { month: 'short', day: 'numeric' } : { hour: 'numeric', minute: '2-digit' })
  const show = (v: number) => (metric === 'cost' ? usd(v) : count(v))

  return (
    <Page title="Overview" actions={<><Tabs label="Time range" value={range} options={ranges} onChange={setRange} />{data && t && <Reports data={data}/>}<a href="#playground" className="hidden h-10 items-center gap-2 rounded-xl bg-accent px-4 text-sm font-semibold text-on-accent hover:opacity-85 sm:flex"><Terminal className="size-4"/>Playground</a></>}>
      {warnings.length > 0 && <details className="rise group rounded-lg border border-warn/50 bg-warn-bg text-sm">
        <summary className="flex list-none items-center gap-3 px-4 py-2.5"><AlertTriangle aria-hidden className="size-4 shrink-0 text-warn" /><span className="min-w-0 flex-1"><Warning f={warnings[0]} name={name} /></span>
          {warnings.length > 1 && <span className="flex shrink-0 items-center gap-1 font-medium">{warnings.length - 1} more<ChevronDown aria-hidden className="size-4 transition-transform group-open:rotate-180" /></span>}</summary>
        {warnings.length > 1 && <ul className="space-y-1 px-4 pb-3 pl-11">{warnings.slice(1).map((f) => <li key={f.scope + f.metric + f.window}><Warning f={f} name={name} /></li>)}</ul>}</details>}
      {error && <p role="alert" className="text-sm text-bad">{error}</p>}
      {!data ? !error && <Skeleton className="h-80" /> : t && <><Kpis key={range} data={data} /><Flow rows={feed.data} data={data} color={color} /><Kpis data={data} extra /></>}
      <h2 className="pt-2 text-[15px] font-semibold">Remaining capacity</h2>
      <ul className="capacity grid gap-4 sm:grid-cols-2 xl:grid-cols-4">{state.providers.map((p) => <Capacity key={p.config.id} provider={p} color={color(p.config.id)} forecast={forecasts.find((f) => f.provider === p.config.id)} />)}</ul>
      {data && !t && <Empty title="No requests in this period">{state.keys.length === 0 ? 'Create a client key and point an app at the gateway.' : 'Pick a longer range, or send a request.'}</Empty>}
      {data && t && <>
        <div className="grid gap-4 xl:grid-cols-3">
          <Panel className="xl:col-span-2" title="Traffic by provider" note="Includes the gateway's own calls" actions={<Tabs label="Chart metric" value={metric} options={metrics} onChange={setMetric} />}>
            <ul className="mb-3 flex flex-wrap gap-x-4 gap-y-1 text-sm">{ids.map((id) => <li key={id} className="flex items-center gap-1.5"><span aria-hidden className="size-2.5 rounded-sm" style={{ background: color(id) }} />{name(id)}</li>)}</ul>
            <div className="h-64" role="img" aria-label={`${metrics[metric]} over the last ${ranges[range]}, by provider. The model and client lists give the totals.`}>
              <ResponsiveContainer>
                <BarChart data={rows} margin={{ left: 0, right: 0, top: 4, bottom: 0 }} barCategoryGap="12%">
                  <CartesianGrid vertical={false} stroke="var(--line)" />
                  <XAxis dataKey="bucket" tickFormatter={label} tick={{ fill: 'var(--soft)', fontSize: 12 }} axisLine={{ stroke: 'var(--line)' }} tickLine={false} minTickGap={40} />
                  <YAxis tickFormatter={show} tick={{ fill: 'var(--soft)', fontSize: 12 }} axisLine={false} tickLine={false} width={48} allowDecimals={metric === 'cost'} />
                  <Tooltip cursor={{ fill: 'var(--sunk)' }} labelFormatter={(v) => label(Number(v))} formatter={(v, id) => [show(Number(v)), name(String(id))]}
                    contentStyle={{ background: 'var(--panel)', border: '1px solid var(--edge)', borderRadius: 6, fontSize: 13 }} />
                  {ids.map((id) => <Bar key={id} dataKey={id} stackId="a" fill={color(id)} stroke="var(--panel)" strokeWidth={1} isAnimationActive={!calm()} animationDuration={600} />)}
                </BarChart>
              </ResponsiveContainer>
            </div>
          </Panel>
          <Latest rows={feed.data} color={color} />
        </div>
        <div className="grid gap-4 xl:grid-cols-3">
          <Panel flush title="Models" className="xl:col-span-2"><Scroll><table className="text-sm"><thead><tr><th>Model</th><th className="!text-right">Requests</th><th className="!text-right">Tokens</th><th className="!text-right">Average time</th><th className="!text-right">Spent</th></tr></thead>
            <tbody>{data.models.slice(0, 10).map((m) => <tr key={m.providerId + m.model}><td><span aria-hidden className="mr-2 inline-block size-2 rounded-sm" style={{ background: color(m.providerId) }} /><Mono className="whitespace-nowrap">{m.model}</Mono></td><td className="text-right font-mono text-[13px]">{count(m.requests)}</td><td className="text-right font-mono text-[13px]">{count(m.tokens)}</td><td className="text-right font-mono text-[13px] whitespace-nowrap">{ms(m.latency)}</td><td className="text-right font-mono text-[13px]">{usd(m.cost)}</td></tr>)}</tbody></table></Scroll></Panel>
          <div className="space-y-4">
          <Panel title="Kinds of request" note="Sorted by the gateway from the prompt">
            <Ranking rows={data.categories.map((c) => ({ name: c.name[0].toUpperCase() + c.name.slice(1), value: c.requests, detail: count(c.requests) }))} />
          </Panel>
          <Panel title="Clients"><Ranking rows={data.clients.map((c) => ({ name: c.name, value: c.requests, detail: `${count(c.requests)}, ${count(c.tokens)} tok` }))} /></Panel></div>
        </div>
      </>}
      {events.length > 0 && <Panel flush title="Provider events"><Scroll><table className="text-sm"><tbody>{events.slice(0, 8).map((e) => (
        <tr key={e.id}><td className="w-28 whitespace-nowrap text-soft">{until(new Date(2 * Date.now() - e.time).toISOString())} ago</td><td className="font-medium whitespace-nowrap">{name(e.providerId)}</td><td className="whitespace-nowrap"><Mono>{e.model}</Mono></td><td className="min-w-72 text-soft">{e.detail}</td></tr>))}</tbody></table></Scroll></Panel>}
    </Page>
  )
}

import { ArrowDown, ArrowUp, Activity, Layers, Timer, CircleCheck, ArrowUpRight } from 'lucide-react'
import { useState } from 'react'
import { AreaChart, Area, ResponsiveContainer, XAxis, Tooltip, CartesianGrid } from 'recharts'
import { Dialog } from '../ui'

import type { Overview } from '../api'
import { count, ms, usd } from '../format'
import { calm, Glow, Spark, Ticker } from '../motion'
import { useStore } from '../store'

function Change({ now, before, better, points }: { now: number; before?: number | null; better?: 'up' | 'down'; points?: boolean }) {
  if (before == null || (!points && before === 0)) return null
  const change = points ? 100 * (now - before) : (100 * (now - before)) / before
  const size = Math.abs(change)
  const text = `${size >= 10 || !points ? Math.round(size) : size.toFixed(1)}${points ? ' pts' : '%'}`
  if (Number.parseFloat(text) === 0) return <span className="text-[13px] text-soft">No change</span>
  const Icon = change > 0 ? ArrowUp : ArrowDown
  const tone = !better ? 'text-soft' : (change > 0) === (better === 'up') ? 'text-ok' : 'text-warn'
  return <span className={`inline-flex items-center gap-0.5 text-[13px] font-medium whitespace-nowrap ${tone}`}><Icon aria-hidden className="size-3.5" strokeWidth={2.5} /><span className="sr-only">{change > 0 ? 'Up' : 'Down'} </span>{text}</span>
}

export function Kpis({ data, extra = false }: { data: Overview; extra?: boolean }) {
  const { state } = useStore()
  const [selected, select] = useState<number | null>(null)
  const t = data.totals!
  const p = data.previous
  const byBucket = new Map(data.trend.map((b) => [b.bucket, b]))
  const buckets: (Overview['trend'][number] | undefined)[] = []
  for (let b = data.from; b <= data.to; b += data.bucketMs) buckets.push(byBucket.get(b))
  const whole = buckets.slice(0, -1).filter(Boolean).length > 1 ? buckets.slice(0, -1) : buckets
  const line = (key: 'requests' | 'tokens' | 'saved') => whole.map((b) => b?.[key] ?? 0)
  const latency = whole.map((b) => b?.latency).filter((n) => n != null)
  let sum = 0
  const saved = line('saved').map((n) => (sum += n))
  const success = 1 - t.failed / Math.max(1, t.requests)
  const hits = t.cacheHits / Math.max(1, t.requests)
  const tokens = t.inputTokens + t.outputTokens
  const written = t.outputTokens / Math.max(1, tokens)
  const cacheOff = state.settings.cacheMode === 'off'
  const figures = [
    { name: 'App requests', icon: Activity, color: 'var(--accent)', value: t.requests, format: count, values: line('requests'), change: <Change now={t.requests} before={p?.requests} /> },
    { name: 'Total tokens', icon: Layers, color: 'var(--c3)', value: tokens, format: count, values: line('tokens'), change: <Change now={tokens} before={p && p.inputTokens + p.outputTokens} /> },
    { name: 'Success rate', icon: CircleCheck, color: 'var(--ok)', value: success * 100, format: (n: number) => `${n.toFixed(1)}%`, values: whole.filter(b => b?.requests).map(b => 1 - b!.failed / b!.requests), change: <Change points better="up" now={success} before={p && 1 - p.failed / Math.max(1, p.requests)} /> },
    { name: 'Avg. latency', icon: Timer, color: 'var(--c2)', value: t.latency, format: ms, values: latency, change: <Change better="down" now={t.latency} before={p?.latency} /> },
  ]
  const detail = selected === null ? null : figures[selected]
  const [interval, setIntervalStart] = useState<number | null>(null)
  const points = buckets.map((b,i) => ({
    bucket: data.from + i * data.bucketMs,
    time: new Date(data.from+i*data.bucketMs).toLocaleString('en',{month:'short',day:'numeric',hour:'numeric',minute:'2-digit'}),
    value: [b?.requests ?? 0,b?.tokens ?? 0,b?.requests ? 100*(1-b.failed/b.requests) : null,b?.latency][selected ?? 0]
  }))
  const available = points.filter(p => p.value != null)
  const peak = available.slice().sort((a,b) => selected === 2 ? a.value! - b.value! : b.value! - a.value!)[0]
  const point = available.find(p => p.bucket === interval) ?? peak
  const summary = [
    `${count(t.fallbacks)} retried · ${count(t.cacheHits)} answered from cache`,
    `${count(t.inputTokens)} input · ${count(t.outputTokens)} output, including gateway calls`,
    `${count(t.failed)} failed out of ${count(t.requests)} app requests`,
    'Average response time for app requests',
  ]
  if (!extra) return <section aria-label="Key figures">
    <dl className="grid grid-cols-2 gap-3 sm:gap-4 md:grid-cols-4">
      {figures.map(({name, icon: Icon, color, value, format, values, change}, i) => <Glow key={name} index={i} className="p-3 sm:p-4 xl:p-5">
        <dt className="flex items-center gap-2 text-[13px] font-medium text-soft sm:text-sm"><Icon aria-hidden className="size-7 rounded-lg p-1.5 sm:size-8" style={{color,background:`color-mix(in srgb,${color} 14%, transparent)`}}/><button className="group text-left after:absolute after:inset-0 after:z-10 hover:text-ink" aria-haspopup="dialog" onClick={() => select(i)}>{name}<ArrowUpRight aria-hidden className="absolute top-4 right-4 size-4 opacity-0 transition-opacity group-hover:opacity-100"/></button></dt>
        <dd className="mt-3 text-2xl font-semibold tracking-[-.045em] tabular-nums xl:text-[32px]"><Ticker value={value} format={format}/></dd>
        <dd className="mt-1 flex items-center justify-between gap-1" title="Compared with the previous period">{change}<Spark values={values} color={color} className="ml-auto mr-1 h-9 w-[53%]"/></dd>
      </Glow>)}
    </dl>
    {detail && selected !== null && <Dialog wide title={detail.name} onClose={() => {select(null); setIntervalStart(null)}}>
      <div className="flex items-center gap-3"><strong className="text-3xl font-semibold">{detail.format(detail.value)}</strong>{detail.change}{p && <span className="text-xs text-soft">vs. previous period</span>}</div>
      <p className="mt-2 mb-6 text-sm text-soft">{summary[selected]}</p>
      <div className="h-60">
        <ResponsiveContainer>
          <AreaChart data={points} onClick={s => {const p = points[Number(s.activeTooltipIndex)]; if (p?.value != null) setIntervalStart(p.bucket)}} margin={{left:12,right:12}}>
            <CartesianGrid vertical={false} stroke="var(--line)"/>
            <XAxis dataKey="time" minTickGap={30} tick={{fontSize:11,fill:'var(--soft)'}} tickLine={false}/>
            <Tooltip contentStyle={{background:'var(--panel)',borderColor:'var(--line)',borderRadius:12,fontSize:13}} formatter={v=>[detail.format(Number(v)),detail.name]}/>
            <Area type="monotone" dataKey="value" stroke={detail.color} strokeWidth={2} fill={detail.color} fillOpacity={.16} isAnimationActive={!calm()} animationDuration={500}/>
          </AreaChart>
        </ResponsiveContainer>
      </div>
      {point && <div className="mt-4 flex flex-wrap items-end justify-between gap-3 rounded-xl bg-sunk p-4">
        <label className="grid gap-2 text-sm">
          {point === peak ? selected === 2 ? 'Lowest success rate' : 'Peak interval' : 'Selected interval'}
          <select aria-label="Inspect interval" className="rounded-lg border border-edge bg-panel p-2" value={point.bucket} onChange={e => setIntervalStart(Number(e.target.value))}>
            {available.map(p => <option key={p.bucket} value={p.bucket}>{p.time} · {detail.format(p.value!)}</option>)}
          </select>
        </label>
        <a className="rounded-lg bg-accent px-3 py-2 text-sm font-semibold text-on-accent" href={`#requests/${point.bucket}/${Math.min(point.bucket+data.bucketMs,data.to+1)}${selected === 1 ? '/1' : ''}`}>View requests →</a>
      </div>}
    </Dialog>}
  </section>
  return <dl className="grid gap-4 md:grid-cols-3">
    <Glow className="space-y-3 p-5">
      <dt className="font-semibold">Token usage</dt>
      <dd className="meter flex h-7 overflow-hidden rounded"><div className="grow-x bg-(--c1)" style={{width:`${100 * (1-written)}%`}}/><div className="flex-1 bg-(--c3)"/></dd>
      <dd className="flex flex-wrap justify-between gap-2 text-sm"><span className="text-accent">{count(t.inputTokens)} read</span><span className="text-(--c3)">{count(t.outputTokens)} written</span></dd>
    </Glow>
    <Glow className="p-5"><dt className="font-semibold">Answered from cache</dt>
      <dd className="my-2 flex items-center gap-3"><span className="text-3xl font-semibold"><Ticker value={100*hits} format={n=>`${Math.round(n)}%`}/></span><Change points better="up" now={hits} before={p && p.cacheHits / Math.max(1,p.requests)}/></dd>
      <dd className="text-sm text-soft">{cacheOff ? <a href="#policy/cache" className="underline">Turn on the cache</a> : `${count(t.cacheHits)} answers reused`}</dd>
    </Glow>
    <Glow className="p-5"><dt className="font-semibold">Saved on free models</dt>
      <dd className="my-2 flex items-center gap-3 text-3xl font-semibold"><Ticker value={t.saved} format={usd}/><Change now={t.saved} before={p?.saved}/><Spark values={saved} color="var(--c4)" className="ml-auto h-9 w-1/3"/></dd>
      <dd className="text-sm text-soft">Actually spent {usd(t.cost)}</dd>
    </Glow>
  </dl>
}

import { Pause, Play, Layers, Terminal, Smartphone, FolderCode, Box, Sparkle, Cpu, Orbit, Network } from 'lucide-react'
import { useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react'
import type { Overview, Provider, RequestRow } from '../api'
import { count, ms } from '../format'
import { calm } from '../motion'
import { useStore } from '../store'
import { Button, Mono, Panel, Status } from '../ui'
import { Distribution } from './Distribution'
import { providerState } from './Overview'

export const POLL = 3
const ROW = 76
const MOST = 6
const OTHER = 'Other'

function limit(names: string[], used: (n: string) => number) {
  const sorted = [...names].sort((a, b) => used(b) - used(a))
  return sorted.length <= MOST ? names : [...sorted.slice(0, MOST - 1), OTHER]
}

type Feed = { rows: RequestRow[] | null; color: (id: string) => string }

export function Flow({ data, color, rows }: Feed & { data: Overview }) {
  const { state } = useStore()
  const [paused, setPaused] = useState(() => sessionStorage.getItem('traffic-paused') === 'true')
  useEffect(() => { sessionStorage.setItem('traffic-paused', String(paused)) }, [paused])
  const [width, setWidth] = useState(0)
  const box = useRef<HTMLDivElement>(null)
  const layer = useRef<SVGGElement>(null)
  const hub = useRef<HTMLDivElement>(null)
  const seen = useRef<Set<string> | null>(null)
  const timers = useRef<ReturnType<typeof setTimeout>[]>([])
  useEffect(() => () => timers.current.forEach(clearTimeout), [])
  const still = useRef(paused)
  still.current = paused

  const clientUse = (n: string) => data.clients.find((c) => c.name === n)?.requests ?? 0
  const providerUse = (id: string) => data.models.filter((m) => m.providerId === id).reduce((n, m) => n + m.requests, 0)
  const clients = limit(state.keys.map((k) => k.config.name), clientUse)
  const providers = limit(state.providers.filter((p) => p.hasKey && p.config.enabled).map((p) => p.config.id), providerUse)
  const height = Math.max(3, clients.length, providers.length) * ROW

  useLayoutEffect(() => {
    if (!box.current) return
    const watch = new ResizeObserver(([e]) => setWidth(e.contentRect.width))
    watch.observe(box.current)
    return () => watch.disconnect()
  }, [])

  const side = Math.min(205, width * 0.34)
  const middle = width / 2
  const y = (i: number, n: number) => (height * (i + 0.5)) / n
  const lines = useMemo(() => {
    const curve = (x1: number, y1: number, x2: number, y2: number) => `M${x1} ${y1}C${(x1 + x2) / 2} ${y1} ${(x1 + x2) / 2} ${y2} ${x2} ${y2}`
    const heaviest = Math.max(1, ...clients.map(clientUse), ...providers.map(providerUse))
    return [
      ...clients.map((n, i) => ({ id: `in:${n}`, d: curve(side, y(i, clients.length), middle, height / 2), color: 'var(--accent)', weight: clientUse(n) / heaviest })),
      ...providers.map((n, i) => ({ id: `out:${n}`, d: curve(middle, height / 2, width - side, y(i, providers.length)), color: n === OTHER ? 'var(--edge)' : color(n), weight: providerUse(n) / heaviest })),
    ]
  }, [width, height, clients.join(), providers.join(), data])
  const paths = useRef(lines)
  paths.current = lines

  useEffect(() => {
    if (!rows) return
    const first = seen.current === null
    const known = seen.current ?? new Set<string>()
    const fresh = rows.filter((r) => !known.has(r.id)).reverse()
    seen.current = new Set(rows.map((r) => r.id))
    if (calm() || paused || document.hidden) return

    const streak = async (id: string, tint: string, back: boolean) => {
      const line = paths.current.find((l) => l.id === id)
      if (!line || !layer.current || still.current) return
      const el = document.createElementNS('http://www.w3.org/2000/svg', 'path')
      for (const [k, v] of Object.entries({ d: line.d, pathLength: '100', fill: 'none', 'stroke-width': '4', 'stroke-linecap': 'round', 'stroke-dasharray': '9 300' })) el.setAttribute(k, v)
      el.style.stroke = tint
      el.style.filter = `drop-shadow(0 0 5px ${tint})`
      layer.current.append(el)
      const ends = [{ strokeDashoffset: '8' }, { strokeDashoffset: '-100' }]
      await el.animate(back ? ends.reverse() : ends, { duration: 620, easing: 'cubic-bezier(.45,.05,.4,1)', fill: 'both' }).finished.catch(() => {})
      el.remove()
    }
    const pulse = (tint: string) => hub.current?.animate([{ boxShadow: `0 0 0 0 ${tint}` }, { boxShadow: '0 0 0 16px transparent' }], { duration: 650, easing: 'ease-out' })
    const play = async (r: RequestRow) => {
      const from = `in:${clients.includes(r.keyName) ? r.keyName : OTHER}`
      await streak(from, 'var(--ink)', false)
      let tint = r.status < 400 ? 'var(--accent)' : 'var(--bad)'
      if (r.cache) tint = 'var(--c3)'
      pulse(tint)
      for (const a of r.cache ? [] : r.attempts) {
        const to = `out:${providers.includes(a.provider) ? a.provider : OTHER}`
        const shade = a.outcome === 'ok' ? (to === `out:${OTHER}` ? 'var(--ink)' : color(a.provider)) : 'var(--bad)'
        await streak(to, shade, false)
        await streak(to, shade, true)
        pulse(shade)
      }
      await streak(from, tint, true)
    }
    const queue = first ? fresh.slice(-14) : fresh.slice(-20)
    const gap = first ? 450 : Math.min(450, (POLL * 1000) / Math.max(1, queue.length))
    timers.current = queue.map((r, i) => setTimeout(() => { if (!still.current) play(r) }, i * gap))
  }, [rows])

  const share = (n: number, all: number) => `${Math.round((100 * n) / Math.max(1, all))}%`
  const routed = providers.reduce((n, id) => n + (id === OTHER ? 0 : providerUse(id)), 0)
  const provider = (id: string): Provider | undefined => state.providers.find((p) => p.config.id === id)


  return (
    <div className="grid gap-4 xl:grid-cols-3">
      <Panel className="traffic xl:col-span-2" title="Live traffic"  actions={!calm() && <Button aria-pressed={paused} onClick={() => setPaused(!paused)}>{paused ? <Play aria-hidden className="size-4" /> : <Pause aria-hidden className="size-4" />}{paused ? 'Resume' : 'Pause'}</Button>}>
        <div ref={box} className="network relative" style={{ height }}>
          {width > 0 && <>
            <svg aria-hidden className="absolute inset-0 size-full overflow-visible" fill="none">
              {lines.map((l) => <path key={l.id} d={l.d} stroke={l.color} strokeWidth={1.5 + 2 * l.weight} opacity={l.weight > 0 ? 0.62 : 0.22} strokeLinecap="round" strokeDasharray={l.weight > 0 ? undefined : '2 7'} />)}
              <g ref={layer} />
            </svg>
            <ul aria-label="Apps">{clients.map((n, i) => {
              const Icon = /mobile/i.test(n) ? Smartphone : /project/i.test(n) ? FolderCode : Terminal
              return <li key={n} className="absolute left-0 -translate-y-1/2 border border-line" style={{ top: y(i, clients.length), width: side }}>
                <Icon aria-hidden/><div className="min-w-0"><a href="#keys" className="block truncate text-[13px] font-medium" title={n}>{n}</a><span className="block truncate text-xs text-soft">{n === OTHER ? 'More apps' : `${count(clientUse(n))} requests`}</span></div></li>})}</ul>
            <div ref={hub} className="core absolute grid size-12 -translate-1/2 place-items-center rounded-2xl text-white sm:size-16" style={{ left: middle, top: height / 2 }}>
              <Layers role="img" aria-label="Gateway" className="size-8" /></div>
            <ul aria-label="Providers">{providers.map((id, i) => {
              const p = provider(id)
              const Icon = ({gemini: Sparkle, groq: Orbit, nvidia: Cpu, openrouter: Network})[id] ?? Box
              return <li key={id} className="absolute right-0 -translate-y-1/2 border border-line" style={{ top: y(i, providers.length), width: side }}>
                <Icon aria-hidden style={{color:color(id)}}/><div className="min-w-0 flex-1"><a href={p ? `#providers/${id}` : '#providers'} className="block truncate text-[13px] font-medium" title={p?.config.name}>{p?.config.name ?? 'More providers'}</a>
                {p && <span className="flex justify-between gap-1 text-xs text-soft"><span className="truncate"><Status state={providerState(p)} /></span><span className="hidden sm:inline">{share(providerUse(id), routed)}</span></span>}</div></li> })}</ul>
          </>}
        </div>
        <ul className="mt-4 flex flex-wrap gap-x-4 gap-y-1 text-[13px] text-soft">{[['From cache', 'var(--c3)'], ['Failed', 'var(--bad)'], ['Answered', 'var(--accent)']].map(([label, tint]) => <li key={label} className="flex items-center gap-1.5"><span aria-hidden className="h-1 w-4 rounded-full" style={{ background: tint }} />{label}</li>)}</ul>
      </Panel>
      <Distribution data={data} color={color}/>
    </div>
  )
}

export function Latest({ color, rows }: Feed) {
  const latest = rows?.slice(0, 6) ?? []
  return (
      <Panel title="Latest requests" actions={<a href="#requests" className="text-sm underline underline-offset-2">See all</a>} flush>
        <ol>{latest.map((r) => <li key={r.id} className="enter flex items-center gap-3 border-b border-line px-4 py-2.5 last:border-0">
          <span aria-hidden className="h-8 w-1 shrink-0 rounded-full" style={{ background: r.cache ? 'var(--c3)' : r.status >= 400 ? 'var(--bad)' : r.providerId ? color(r.providerId) : 'var(--edge)' }} />
          <span className="min-w-0 flex-1"><span className="block truncate text-sm font-medium">{r.keyName}<span className="font-normal text-soft"> asked for {r.requestedModel}</span></span><Mono className="block truncate text-soft">{r.cache ? `${r.cache} cache` : r.model ?? 'No model answered'}</Mono></span>
          <span className={`font-mono text-[13px] whitespace-nowrap ${r.status >= 400 ? 'text-bad' : ''}`}>{r.status >= 400 ? r.status : ms(r.latencyMs)}</span></li>)}</ol>
        {rows && latest.length === 0 && <p className="p-4 text-sm text-soft">No app requests yet.</p>}
      </Panel>
  )
}

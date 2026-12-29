import { useState } from 'react'
import type { Overview } from '../api'
import { count } from '../format'
import { Ticker } from '../motion'
import { useStore } from '../store'
import { Panel } from '../ui'

export function Distribution({ data, color }: { data: Overview; color: (id: string) => string }) {
  const { state } = useStore()
  const [active, setActive] = useState('')
  const [metric, setMetric] = useState<'requests' | 'tokens'>('requests')
  const totals = new Map<string, number>()
  for (const row of data.series) {
    if (row.providerId && row[metric]) totals.set(row.providerId, (totals.get(row.providerId) ?? 0) + row[metric])
  }
  const total = [...totals.values()].reduce((a, b) => a + b, 0)
  let offset = 0
  const parts = [...totals].sort((a, b) => b[1] - a[1]).map(([id, value]) => {
    const name = state.providers.find(p => p.config.id === id)?.config.name ?? id
    const share = 100 * value / total
    const start = offset
    offset += share
    return { id, value, name, share, start }
  })
  const selected = parts.find(p => p.id === active)
  return <Panel title="Provider mix" actions={
    <select aria-label="Provider mix metric" className="rounded-lg border border-line bg-panel px-2 py-1.5 text-xs text-soft" value={metric} onChange={e => setMetric(e.target.value as typeof metric)}>
      <option value="requests">Requests</option><option value="tokens">Tokens</option>
    </select>
  }>
    <div className="relative mx-auto grid size-44 place-items-center">
      <svg viewBox="0 0 120 120" className="absolute size-full -rotate-90" fill="none" aria-hidden onMouseLeave={() => setActive('')}>
        <circle cx="60" cy="60" r="49" stroke="var(--sunk)" strokeWidth="14"/>
        {parts.map(({id, share, start}) => (
          <circle key={metric + id} cx="60" cy="60" r="49" pathLength="100" stroke={color(id)}
            strokeDasharray={`${share - (parts.length > 1 ? Math.min(share / 4, .8) : 0)} 100`}
            strokeDashoffset={-start} strokeWidth={active === id ? 19 : 14} opacity={!selected || active === id ? 1 : .45}
            className="slice" onMouseEnter={() => setActive(id)} />
        ))}
      </svg>
      <div className="pointer-events-none w-28 text-center">
        <div className="text-2xl font-semibold tracking-tight"><Ticker value={selected?.value ?? total} format={count}/></div>
        <div className="truncate text-xs text-soft">{selected?.name ?? `Total ${metric}`}</div>
      </div>
    </div>
    <div className="mt-3 max-h-40 overflow-y-auto" onMouseLeave={() => setActive('')}>
      {parts.map(({id,name,share}) => <a key={id} href={`#providers/${id}`} onMouseEnter={() => setActive(id)} onFocus={() => setActive(id)} onBlur={() => setActive('')}
        className="flex items-center gap-2 rounded-lg px-2 py-1.5 text-[13px] hover:bg-sunk focus-visible:-outline-offset-2">
        <span className="size-2.5 shrink-0 rounded-full" style={{background:color(id)}}/><span className="truncate">{name}</span>
        <span className="ml-auto font-medium tabular-nums">{share.toFixed(1)}%</span>
      </a>)}
      {!total && <p className="text-center text-sm text-soft">No provider {metric} in this period.</p>}
    </div>
  </Panel>
}

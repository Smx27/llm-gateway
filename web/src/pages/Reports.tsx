import { Download } from 'lucide-react'
import { useState } from 'react'
import type { Overview } from '../api'
import { Button, Dialog, Scroll, Select } from '../ui'

const kinds = { trend: 'Timeline', series: 'Providers by interval', models: 'Models', clients: 'Clients' }
const iso = (t: number) => new Date(t).toISOString()

function csvCell(value: string | number) {
  if (typeof value === 'number') return String(value)
  const safe = /^\s*[=+\-@]/.test(value) ? `'${value}` : value
  return `"${safe.replaceAll('"', '""')}"`
}

export function Reports({ data }: { data: Overview }) {
  const [kind, setKind] = useState<keyof typeof kinds>('trend')
  const [snapshot, setSnapshot] = useState<Overview | null>(null)
  if (!snapshot) return <Button onClick={() => setSnapshot(data)}><Download className="size-4"/>Export</Button>
  const reports = {
    trend: [['Start UTC','App requests','Failed','Cache hits','Tokens','Saved USD','Avg latency ms'],
      ...snapshot.trend.map(r => [iso(r.bucket), r.requests, r.failed, r.cacheHits, r.tokens, r.saved, r.latency ?? ''])],
    series: [['Start UTC','Provider','Requests','Tokens','Cost USD'],
      ...snapshot.series.map(r => [iso(r.bucket), r.providerId, r.requests, r.tokens, r.cost])],
    models: [['Provider','Model','Requests','Tokens','Cost USD','Avg latency ms'],
      ...snapshot.models.map(r => [r.providerId ?? '', r.model, r.requests, r.tokens, r.cost, r.latency])],
    clients: [['Client','Requests','Tokens','Cost USD'],
      ...snapshot.clients.map(r => [r.name, r.requests, r.tokens, r.cost])],
  }
  const [headers, ...rows] = reports[kind]
  const download = () => {
    const csv = [headers,...rows].map(row => row.map(csvCell).join(',')).join('\r\n')
    const url = URL.createObjectURL(new Blob(['\uFEFF',csv],{type:'text/csv;charset=utf-8'}))
    const a = document.createElement('a')
    a.href = url
    a.download = `gateway-${kind}-${iso(snapshot.from).slice(0,16)}-${iso(snapshot.to).slice(0,16)}.csv`.replaceAll(':','')
    a.click()
    setTimeout(() => URL.revokeObjectURL(url), 1000)
  }
  return <Dialog wide title="Export usage" onClose={() => setSnapshot(null)}>
    <p className="mb-4 text-sm text-soft">{new Date(snapshot.from).toLocaleString()} – {new Date(snapshot.to).toLocaleString()} · Local time</p>
    <Select aria-label="Report" value={kind} onChange={e => setKind(e.target.value as typeof kind)}>
      {Object.entries(kinds).map(([id,name]) => <option value={id} key={id}>{name}</option>)}
    </Select>
    <div className="my-5 rounded-xl border border-line">
      <Scroll><table className="text-sm whitespace-nowrap"><thead><tr>{headers.map(h => <th key={h}>{h}</th>)}</tr></thead>
        <tbody>{rows.slice(0,5).map((row,i) => <tr key={i}>{row.map((v,j) => <td key={j}>{v}</td>)}</tr>)}</tbody>
      </table></Scroll>
    </div>
    <p className="text-sm text-soft">{rows.length > 5 ? `Showing 5 of ${rows.length} rows.` : `${rows.length} rows.`} No prompts, replies or key values. Reports can include client and model names.</p>
    <div className="mt-5 flex justify-end"><Button variant="primary" disabled={!rows.length} onClick={download}><Download className="size-4"/>Download CSV</Button></div>
  </Dialog>
}

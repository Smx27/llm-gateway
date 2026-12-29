import { useEffect, useState } from 'react'
import { api, type Model, type Reply } from '../api'
import { count, ms, usd } from '../format'
import { useStore } from '../store'
import { Button, Check, Empty, Field, Mono, NumberInput, Page, Panel, Tag, TextArea } from '../ui'
import { ReplyBody } from './Requests'

const MAX = 6

export function ModelPicker({ value, onChange, max }: { value: number[]; onChange: (ids: number[]) => void; max?: number }) {
  const { state } = useStore()
  const usable = (m: Model) => !m.embedding && m.enabled && (m.isFree || !state.settings.freeOnly)
  const groups = state.providers.filter((p) => p.hasKey && p.models.some((m) => usable(m.config)))
  if (groups.length === 0) return <p className="text-sm text-soft">No model is ready. <a className="text-ink underline" href="#providers">Add an API key</a></p>
  return <div className="space-y-4">{groups.map((p) => <fieldset key={p.config.id}><legend className="mb-1.5 text-[13px] text-soft">{p.config.name}</legend>
    <div className="space-y-2">{p.models.map((m) => m.config).filter(usable).map((m) => <Check key={m.id} label={m.model} hint={m.isFree ? undefined : 'Paid'} checked={value.includes(m.id)} disabled={!value.includes(m.id) && max != null && value.length >= max}
      onChange={(on) => onChange(on ? [...value, m.id] : value.filter((x) => x !== m.id))} />)}</div></fieldset>)}</div>
}

function Waiting({ id }: { id: number }) {
  const { state } = useStore()
  const [elapsed, setElapsed] = useState(0)
  useEffect(() => { const start = Date.now(); const timer = setInterval(() => setElapsed(Date.now() - start), 100); return () => clearInterval(timer) }, [])
  const model = state.providers.flatMap((p) => p.models).find((m) => m.config.id === id)?.config
  return <Panel><div aria-busy="true"><div className="mb-3 flex justify-between gap-3"><Mono className="font-semibold break-all">{model?.providerId}/{model?.model}</Mono><Mono className="text-soft">{(elapsed / 1000).toFixed(1)} s</Mono></div>
    <div className="space-y-2">{['92%', '78%', '55%'].map((w) => <div key={w} className="shimmer h-3 rounded" style={{ width: w }} />)}</div></div></Panel>
}

export function Playground() {
  const [prompt, setPrompt] = useState('')
  const [system, setSystem] = useState('')
  const [maxTokens, setMaxTokens] = useState<number | null>(1024)
  const [models, setModels] = useState<number[]>([])
  const [replies, setReplies] = useState<Reply[]>([])
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  const answered = replies.filter((r) => r.ok)
  const fastest = Math.min(...answered.map((r) => r.latencyMs))
  return (
    <Page title="Playground" intro="Send one prompt to several models and compare. Each reply uses that provider's quota. Nothing here is saved except usage counts.">
      <form className="grid items-start gap-4 lg:grid-cols-[1fr_20rem]" onSubmit={async (e) => {
        e.preventDefault(); setBusy(true); setError(''); setReplies([])
        try { setReplies(await api<Reply[]>('playground', 'POST', { prompt, system, maxTokens, models })) } catch (x) { setError((x as Error).message) }
        setBusy(false)
      }}>
        <Panel><div className="space-y-4">
          <Field label="Prompt"><TextArea required rows={8} value={prompt} onChange={(e) => setPrompt(e.target.value)} /></Field>
          <Field label="System prompt (optional)"><TextArea rows={2} value={system} onChange={(e) => setSystem(e.target.value)} /></Field>
          <div className="flex flex-wrap items-end justify-between gap-4"><div className="w-44"><Field label="Maximum output tokens"><NumberInput min={1} max={32768} value={maxTokens} onValue={setMaxTokens} /></Field></div>
            <Button type="submit" variant="primary" disabled={busy || models.length === 0}>{busy ? 'Waiting for replies…' : models.length > 1 ? `Compare ${models.length} models` : 'Send'}</Button></div>
          {error && <p role="alert" className="text-sm text-bad">{error}</p>}
        </div></Panel>
        <Panel title="Models" note={`Choose up to ${MAX}`}><ModelPicker value={models} onChange={setModels} max={MAX} /></Panel>
      </form>
      {busy && <div className="grid gap-4 lg:grid-cols-2">{models.map((m) => <Waiting key={m} id={m} />)}</div>}
      {!busy && replies.length === 0 && !error && <Empty title="Replies appear here side by side" />}
      <div className="grid items-start gap-4 lg:grid-cols-2">{replies.map((r) => <Panel key={r.modelId} className="rise">
        <div className="mb-3 flex flex-wrap items-center justify-between gap-2"><Mono className="font-semibold break-all">{r.model}</Mono>{answered.length > 1 && r.ok && r.latencyMs === fastest && <Tag tone="good">Fastest</Tag>}</div>
        <ReplyBody reply={r} />
        {r.ok && <p className="mt-3 border-t border-line pt-2 text-[13px] text-soft">{ms(r.latencyMs)}, {count(r.outputTokens)} tokens out, {Math.round((1000 * r.outputTokens) / Math.max(1, r.latencyMs))} per second{r.costUsd > 0 && `, ${usd(r.costUsd)}`}</p>}
      </Panel>)}</div>
    </Page>
  )
}

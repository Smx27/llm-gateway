import { useState } from 'react'
import { api, type Reply, type RequestRow } from '../api'
import { count, ms, usd } from '../format'
import { usePoll, useSection, useStore } from '../store'
import { Button, Dialog, Empty, Input, Mono, Page, Panel, Scroll, Select, Skeleton, Tabs, Tag } from '../ui'

const filters = { apps: 'Apps', gateway: 'Gateway', all: 'All', failed: 'Failed', fallback: 'Retried', cached: 'Cached', captured: 'Replayable' }
const when = (t: number) => new Date(t).toLocaleString('en', { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit', second: '2-digit', hour12: false })

export function ReplyBody({ reply }: { reply: Reply }) {
  return reply.ok ? <pre className="max-h-96 overflow-auto font-mono text-[13px] break-words whitespace-pre-wrap">{reply.content || (reply.toolCalls ? JSON.stringify(reply.toolCalls, null, 2) : 'The model returned no text.')}</pre>
    : <p role="alert" className="text-sm text-bad">{reply.error}</p>
}

function Replay({ row }: { row: RequestRow }) {
  const { state } = useStore()
  const models = state.providers.filter((p) => p.hasKey).flatMap((p) => p.models.map((m) => m.config)).filter((m) => !m.embedding && (m.isFree || !state.settings.freeOnly))
  const [model, setModel] = useState(models[0]?.id ?? 0)
  const [payload, setPayload] = useState('')
  const [reply, setReply] = useState<Reply | null>(null)
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  return (
    <section>
      <h3 className="mb-2 font-semibold">Replay</h3>
      <p className="mb-3 text-sm text-soft">Send the saved copy to another model. Sensitive values were masked before saving. This uses quota.</p>
      <div className="flex flex-wrap gap-2">
        <Select aria-label="Model" className="!w-72 max-w-full" value={model} onChange={(e) => setModel(Number(e.target.value))}>{models.map((m) => <option key={m.id} value={m.id}>{m.providerId}/{m.model}</option>)}</Select>
        <Button variant="primary" disabled={busy || !model} onClick={async () => { setBusy(true); setError(''); setReply(null); try { setReply(await api<Reply>(`requests/${encodeURIComponent(row.id)}/replay`, 'POST', { modelId: model })) } catch (e) { setError((e as Error).message) } setBusy(false) }}>{busy ? 'Waiting…' : 'Replay'}</Button>
        <Button onClick={async () => { try { setPayload(payload ? '' : JSON.stringify(await api(`requests/${encodeURIComponent(row.id)}/payload`), null, 2)) } catch (e) { setError((e as Error).message) } }}>{payload ? 'Hide request' : 'Show request'}</Button>
      </div>
      {error && <p role="alert" className="mt-3 text-sm text-bad">{error}</p>}
      {payload && <pre className="mt-3 max-h-72 overflow-auto rounded-md bg-page p-3 font-mono text-[13px] whitespace-pre-wrap">{payload}</pre>}
      {reply && <div className="mt-3 rounded-md bg-page p-3"><p className="mb-2 text-[13px] text-soft">{reply.model}, {ms(reply.latencyMs)}, {count(reply.outputTokens)} tokens out</p><ReplyBody reply={reply} /></div>}
    </section>
  )
}

function Details({ row, close }: { row: RequestRow; close: () => void }) {
  const facts: [string, string][] = [
    ['Client', row.keyName], ['Route', row.requestedModel], ['Kind', row.category ?? 'Not classified'], ['Format', row.stream ? 'Streaming' : 'Single response'],
    ['Input tokens', `${row.tokensEstimated ? 'about ' : ''}${count(row.inputTokens)}`], ['Output tokens', `${row.tokensEstimated ? 'about ' : ''}${count(row.outputTokens)}`],
    ['Time to first token', ms(row.ttftMs)], ['Total time', ms(row.latencyMs)], ['Cost', row.costUsd > 0 ? usd(row.costUsd) : 'None'], ['Values masked', String(row.redactions)],
  ]
  return (
    <Dialog side wide title={`Request at ${when(row.time)}`} onClose={close}>
      <div className="space-y-6">
        <dl className="grid grid-cols-2 gap-x-6 gap-y-3 text-sm sm:grid-cols-3">{facts.map(([k, v]) => <div key={k} className="min-w-0"><dt className="text-soft">{k}</dt><dd className="font-medium break-words">{v}</dd></div>)}</dl>
        {row.error && <p className="rounded-md bg-bad-bg px-3 py-2 text-sm break-words text-bad">{row.error}</p>}
        <section><h3 className="mb-2 font-semibold">Attempts</h3>
          {row.cache ? <p className="text-sm">Answered from the {row.cache} cache. No provider was called.</p> : row.attempts.length === 0 ? <p className="text-sm text-soft">No provider was called.</p> :
            <ol className="space-y-3 border-l border-edge pl-4">{row.attempts.map((a, i) => <li key={i} className="text-sm"><p><span className={a.outcome === 'ok' ? 'text-ok' : 'text-bad'}>{a.outcome === 'ok' ? 'Answered' : a.outcome}{a.status != null && a.status !== 200 && ` (${a.status})`}</span> <span className="text-soft">after {ms(a.ms)}</span></p><Mono className="break-all">{a.provider}/{a.model}</Mono>{a.detail && <p className="break-words text-soft">{a.detail}</p>}</li>)}</ol>}
        </section>
        {row.captured ? <Replay row={row} /> : <p className="text-sm text-soft">This request can't be replayed because its content was not saved. <a className="text-ink underline" href="#policy/privacy">Change what is saved</a></p>}
        <p className="text-[13px] text-soft">Request ID <Mono className="break-all">{row.id}</Mono></p>
      </div>
    </Dialog>
  )
}

export function Requests() {
  const [section] = useSection('requests')
  return <RequestLog key={section} section={section}/>
}

function RequestLog({section}: {section:string}) {
  const { state } = useStore()
  const [start, end, includeGateway] = section.split('/').map(Number)
  const bounded = start > 0 && end > start && end <= 8640000000000000
  const [input, setInput] = useState('')
  const [query, setQuery] = useState('')
  const [filter, setFilter] = useState<keyof typeof filters>(bounded && includeGateway === 1 ? 'all' : 'apps')
  const path = `requests?filter=${filter}&q=${encodeURIComponent(query)}${bounded ? `&from=${start}` : ''}`
  return (
    <Page title="Requests" intro={state.settings.captureMode === 'off' ? 'Prompts and replies are not saved.' : `${state.settings.captureMode === 'all' ? 'All' : 'Failed'} request content is saved for ${state.settings.captureRetentionHours} hours, masked and encrypted. Replies are not saved.`}
      actions={<Tabs label="Filter requests" value={filter} options={filters} onChange={setFilter} />}>
      {bounded && <div className="flex flex-wrap items-center justify-between gap-2 rounded-xl bg-accent-wash p-3 text-sm">
        <span>{when(start)} – {when(end)} · Local time</span><a className="underline" href="#requests">Clear interval</a>
      </div>}
      <form className="flex flex-wrap gap-2" onSubmit={e => { e.preventDefault(); setQuery(input.trim()) }}>
        <Input type="search" aria-label="Search requests" placeholder="Client, route, provider, model, error or request ID" className="min-w-40 flex-1" value={input} onChange={e => {setInput(e.target.value); if (!e.target.value) setQuery('')}}/>
        <Button type="submit">Search</Button>
        {query && <Button onClick={() => { setQuery(''); setInput('') }}>Clear search</Button>}
      </form>
      <Results key={path} path={path} end={bounded ? end : undefined}/>
    </Page>
  )
}

function Results({path,end}: {path:string;end?:number}) {
  const { run } = useStore()
  const [older, setOlder] = useState<RequestRow[]>([])
  const [open, setOpen] = useState<RequestRow | null>(null)
  const { data, error } = usePoll<RequestRow[]>(path + (end ? `&before=${end}` : ''), 5)
  const seen = new Set<string>()
  const rows = [...(data ?? []), ...older].filter((r) => !seen.has(r.id) && seen.add(r.id))
  const last = rows.at(-1)
  return <>
      {error && <p role="alert" className="text-sm text-bad">{error}</p>}
      {!data ? !error && <Skeleton className="h-96" /> : rows.length === 0 ? <Empty title="No requests match">Send a request through the gateway, or pick another filter.</Empty> : <Panel flush>
        <Scroll><table className="text-sm"><thead><tr><th>Time</th><th>Result</th><th>Client</th><th>Route and model</th><th>Kind</th><th className="!text-right">Tokens</th><th className="!text-right">Time</th><th><span className="sr-only">Details</span></th></tr></thead>
          <tbody>{rows.map((r) => <tr key={r.id}>
            <td className="font-mono text-[13px] whitespace-nowrap text-soft">{when(r.time)}</td>
            <td className="whitespace-nowrap"><span className={`font-mono font-semibold ${r.status < 400 ? 'text-ok' : 'text-bad'}`}>{r.status}</span>{r.attemptCount > 1 && <span className="ml-2"><Tag tone="warn">{r.attemptCount} tries</Tag></span>}</td>
            <td className="font-medium whitespace-nowrap">{r.keyName}</td><td><Mono className="block whitespace-nowrap">{r.requestedModel}</Mono>{r.requestedModel !== `${r.providerId}/${r.model}` && <span className="block text-[13px] whitespace-nowrap text-soft">{r.cache ? <span className="text-ok">{r.cache} cache</span> : r.model ? <Mono>{r.providerId}/{r.model}</Mono> : 'No model answered'}</span>}</td>
            <td className="whitespace-nowrap text-soft">{r.category}{r.redactions > 0 && `, ${r.redactions} masked`}</td>
            <td className="text-right font-mono text-[13px]">{r.tokensEstimated && '~'}{count(r.inputTokens + r.outputTokens)}</td><td className="text-right font-mono text-[13px] whitespace-nowrap">{ms(r.latencyMs)}</td>
            <td className="!py-1 text-right"><Button variant="quiet" aria-label={`Details for request at ${when(r.time)}`} onClick={() => setOpen(r)}>Details</Button></td></tr>)}</tbody></table></Scroll>
        {last && rows.length >= 50 && <div className="border-t border-line p-3 text-center"><Button onClick={() => run(async () => { const more = await api<RequestRow[]>(`${path}&before=${last.time}&cursor=${encodeURIComponent(last.id)}`); setOlder([...rows, ...more]); return more.length === 0 ? 'No older requests.' : undefined })}>Load older</Button></div>}
      </Panel>}
      {open && <Details row={open} close={() => setOpen(null)} />}
    </>
}

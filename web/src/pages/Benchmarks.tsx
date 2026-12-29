import { Check as CheckIcon, Minus, X } from 'lucide-react'
import { useState } from 'react'
import { api, type BenchmarkResult, type BenchmarkRun, type BenchmarkTest, type Benchmarks as Data } from '../api'
import { ms } from '../format'
import { usePoll, useStore } from '../store'
import { Button, Dialog, Empty, Field, FormDialog, Input, Mono, Page, Panel, Scroll, Select, Skeleton, Tag, TextArea } from '../ui'
import { ModelPicker } from './Playground'

const icons = { passed: [CheckIcon, 'text-ok', 'Passed'], failed: [X, 'text-bad', 'Failed'], skipped: [Minus, 'text-soft', 'Skipped'] } as const
const running = (r?: BenchmarkRun) => r?.status === 'running' || r?.status === 'queued'

function score(results: BenchmarkResult[]) {
  const scored = results.filter((r) => r.outcome !== 'skipped')
  return { passed: scored.filter((r) => r.outcome === 'passed').length, total: scored.length, latency: scored.length ? scored.reduce((n, r) => n + r.latencyMs, 0) / scored.length : null }
}

function Results({ run, previous }: { run: BenchmarkRun; previous?: BenchmarkRun }) {
  const [open, setOpen] = useState<BenchmarkResult | null>(null)
  const tests = [...new Set(run.results.map((r) => r.test))]
  const models = [...new Set(run.results.map((r) => r.model))].map((m) => ({ model: m, ...score(run.results.filter((r) => r.model === m)) })).sort((a, b) => b.passed / (b.total || 1) - a.passed / (a.total || 1) || (a.latency ?? 0) - (b.latency ?? 0))
  if (models.length === 0) return <p className="p-4 text-sm text-soft">{running(run) ? 'Waiting for the first answers…' : 'This run has no results.'}</p>
  return <>
    <Scroll><table className="text-sm"><thead><tr><th>Model</th><th className="!text-right">Score</th><th className="!text-right">Average time</th>{tests.map((t) => <th key={t} className="min-w-16 !px-1.5 !text-center leading-tight !whitespace-normal">{t}</th>)}</tr></thead>
      <tbody>{models.map((m) => { const before = previous && score(previous.results.filter((r) => r.model === m.model)); const change = before?.total ? Math.round(100 * (m.passed / (m.total || 1) - before.passed / before.total)) : 0
        return <tr key={m.model}><td><Mono className="whitespace-nowrap">{m.model}</Mono></td>
          <td className="text-right whitespace-nowrap"><span className="font-mono font-semibold">{m.total ? `${m.passed}/${m.total}` : '–'}</span>{change !== 0 && m.total > 0 && <span className={`ml-2 text-[13px] ${change > 0 ? 'text-ok' : 'text-bad'}`}>{change > 0 ? 'up' : 'down'} {Math.abs(change)} pts</span>}</td>
          <td className="text-right font-mono text-[13px] whitespace-nowrap">{ms(m.latency)}</td>
          {tests.map((t, i) => { const r = run.results.find((x) => x.model === m.model && x.test === t); if (!r) return <td key={t} />; const [Icon, color, label] = icons[r.outcome]
            return <td key={t} className="!px-2 !py-1 text-center"><button type="button" className={`pop inline-grid size-8 place-items-center rounded-md hover:bg-sunk ${color}`} aria-label={`${t}: ${label}. Show answer`} style={{ animationDelay: `${i * 45}ms` }} onClick={() => setOpen(r)}><Icon aria-hidden className="size-4" /></button></td> })}</tr> })}</tbody></table></Scroll>
    {open && <Dialog side title={open.test} onClose={() => setOpen(null)}><p className="mb-1"><Mono className="break-all">{open.model}</Mono></p><p className={`mb-4 text-sm ${icons[open.outcome][1]}`}>{icons[open.outcome][2]}{open.latencyMs > 0 && ` in ${ms(open.latencyMs)}`}</p>
      <h3 className="mb-1 text-sm font-medium">{open.outcome === 'skipped' ? 'Why it was skipped' : 'Answer'}</h3><pre className="rounded-md bg-page p-3 font-mono text-[13px] break-words whitespace-pre-wrap">{open.output || 'Empty answer'}</pre></Dialog>}
  </>
}

function TestForm({ close }: { close: () => void }) {
  const [t, setT] = useState({ name: '', category: 'custom', prompt: '', check: 'contains', expected: '' })
  const set = (patch: Partial<typeof t>) => setT({ ...t, ...patch })
  return <FormDialog title="Add a test" onClose={close} onSubmit={async () => { await api('benchmark-tests', 'POST', t); close() }}>
    <Field label="Name"><Input required value={t.name} onChange={(e) => set({ name: e.target.value })} /></Field>
    <Field label="Prompt" hint="Ask for a short answer that can be checked automatically."><TextArea required rows={5} value={t.prompt} onChange={(e) => set({ prompt: e.target.value })} /></Field>
    <Field label="How to check the answer"><Select value={t.check} onChange={(e) => set({ check: e.target.value })}><option value="contains">Contains this text</option><option value="exact">Is exactly this text</option><option value="regex">Matches this pattern (regex)</option><option value="json">Is this JSON</option></Select></Field>
    <Field label="Expected answer" hint={t.check === 'json' ? 'Leave empty to accept any valid JSON.' : undefined}><TextArea required={t.check !== 'json'} rows={2} value={t.expected} onChange={(e) => set({ expected: e.target.value })} /></Field>
  </FormDialog>
}

export function Benchmarks() {
  const { run: act, confirm } = useStore()
  const { data, error, reload } = usePoll<Data>('benchmarks', 3)
  const [selected, setSelected] = useState<number | null>(null)
  const [dialog, setDialog] = useState<'run' | 'test' | null>(null)
  const [models, setModels] = useState<number[]>([])
  if (!data) return <Page title="Benchmarks">{error ? <p role="alert" className="text-sm text-bad">{error}</p> : <Skeleton className="h-96" />}</Page>
  const index = Math.max(0, data.runs.findIndex((r) => r.id === selected))
  const run = data.runs[index] as BenchmarkRun | undefined
  const tests: (BenchmarkTest & { custom?: boolean })[] = [...data.builtIn, ...data.custom.map((t) => ({ ...t, custom: true }))]
  return (
    <Page title="Benchmarks" intro="The same short, automatically checked tests for every model. A quick comparison, not a full evaluation." actions={<><Button onClick={() => setDialog('test')}>Add test</Button><Button variant="primary" disabled={running(data.runs[0])} onClick={() => setDialog('run')}>Run benchmark</Button></>}>
      {!run ? <Empty title="No benchmark runs yet" action={<Button variant="primary" onClick={() => setDialog('run')}>Run benchmark</Button>}>Each model answers {tests.length} prompts, which counts toward its quota.</Empty> :
        <Panel flush title="Results" note={running(run) ? `${run.results.length} of ${run.total} answers in` : run.status === 'finished' ? 'Select a mark to read the answer' : `This run was ${run.status}`} actions={<>
          {running(run) && <Button onClick={() => act(async () => { await api(`benchmarks/${run.id}/cancel`, 'POST'); reload() })}>Cancel run</Button>}
          <Select aria-label="Run" className="!w-60" value={run.id} onChange={(e) => setSelected(Number(e.target.value))}>{data.runs.map((r) => <option key={r.id} value={r.id}>{new Date(r.time).toLocaleString('en', { dateStyle: 'medium', timeStyle: 'short' })}</option>)}</Select></>}>
          {running(run) && <div role="progressbar" aria-label="Benchmark progress" aria-valuenow={run.results.length} aria-valuemax={run.total} className="h-1 bg-sunk"><div className="h-full bg-accent transition-[width] duration-500" style={{ width: `${(100 * run.results.length) / run.total}%` }} /></div>}
          <Results run={run} previous={data.runs[index + 1]} /></Panel>}
      <Panel flush title="Tests"><Scroll><table className="text-sm"><thead><tr><th>Test</th><th>Kind</th><th>Prompt</th><th><span className="sr-only">Actions</span></th></tr></thead><tbody>{tests.map((t) => <tr key={`${t.custom}${t.id}${t.name}`}><td className="font-medium whitespace-nowrap">{t.name}</td><td><Tag>{t.category}</Tag></td><td className="min-w-80 text-soft"><span className="line-clamp-2">{t.prompt}</span></td>
        <td className="!py-1 text-right">{t.custom && <Button variant="danger" onClick={() => confirm({ title: `Remove ${t.name}?`, body: 'Past results stay in the history.', action: 'Remove test', work: async () => { await api(`benchmark-tests/${t.id}`, 'DELETE'); reload() } })}>Remove</Button>}</td></tr>)}</tbody></table></Scroll></Panel>
      {dialog === 'test' && <TestForm close={() => { setDialog(null); reload() }} />}
      {dialog === 'run' && <FormDialog title="Run benchmark" submit={models.length ? `Test ${models.length} model${models.length > 1 ? 's' : ''}` : 'Choose a model'} onClose={() => setDialog(null)} onSubmit={async () => { await api('benchmarks', 'POST', { models }); setSelected(null); reload(); setDialog(null) }}>
        <p className="text-sm text-soft">Uses {tests.length} requests per model from its quota. Tests wait when a per-minute limit is reached, and are skipped if a daily one is.</p><ModelPicker value={models} onChange={setModels} /></FormDialog>}
    </Page>
  )
}

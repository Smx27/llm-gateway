import { useState } from 'react'
import { api, type Alias, type CacheMode, type Explanation, type Strategy } from '../api'
import { ms, until } from '../format'
import { useSection, useSpotlight, useStore } from '../store'
import { Button, Check, Field, FormDialog, Input, NumberInput, Page, Panel, Mono, Scroll, Select, Status, Tabs, Tag } from '../ui'

function RouteForm({ value, close }: { value: Alias | null; close: () => void }) {
  const { state, refresh } = useStore()
  const [a, setA] = useState<Alias>(value ?? { name: '', description: '', strategy: null, providerId: null, tag: null, tier: 'any', targets: [], classify: false, cacheMode: null })
  const [manual, setManual] = useState(a.targets.length > 0)
  const models = state.providers.flatMap((p) => p.models.map((m) => m.config)).filter((m) => !m.embedding)
  const tags = [...new Set(models.flatMap((m) => m.tags))].sort()
  const set = (patch: Partial<Alias>) => setA({ ...a, ...patch })
  const move = (i: number, by: number) => { const t = [...a.targets]; [t[i], t[i + by]] = [t[i + by], t[i]]; set({ targets: t }) }
  return (
    <FormDialog wide title={value ? `Edit ${value.name}` : 'Add a route'} onClose={close} onSubmit={async () => {
      if (manual && a.targets.length === 0) throw new Error('Add at least one model to the list.')
      await api(`aliases/${encodeURIComponent(a.name)}`, 'PUT', { ...a, targets: manual ? a.targets : [] })
      await refresh(); close()
    }}>
      <Field label="Name" hint="Clients send this as the model."><Input required disabled={!!value} pattern="[A-Za-z0-9._:\-]+" value={a.name} onChange={(e) => set({ name: e.target.value })} /></Field>
      <Field label="Description"><Input value={a.description} onChange={(e) => set({ description: e.target.value })} /></Field>
      <Field label="Strategy"><Select value={a.strategy ?? ''} onChange={(e) => set({ strategy: e.target.value || null })}><option value="">Use the global strategy ({state.settings.strategy})</option>{state.strategies.map((s) => <option key={s}>{s}</option>)}</Select></Field>
      <Field label="Choose models"><Select value={manual ? 'list' : 'rule'} onChange={(e) => setManual(e.target.value === 'list')}><option value="rule">By rule, so new matching models join</option><option value="list">From an ordered list</option></Select></Field>
      {manual ? <div className="space-y-2">
        {a.targets.map((id, i) => { const m = models.find((x) => x.id === id); return (
          <div key={id} className="flex items-center gap-2 rounded-md bg-sunk px-3 py-1.5"><span className="min-w-0 flex-1 font-mono text-[13px] break-all">{m ? `${m.providerId}/${m.model}` : 'Removed model'}</span>
            <Button variant="quiet" disabled={i === 0} onClick={() => move(i, -1)}>Up</Button><Button variant="quiet" disabled={i === a.targets.length - 1} onClick={() => move(i, 1)}>Down</Button>
            <Button variant="danger" onClick={() => set({ targets: a.targets.filter((t) => t !== id) })}>Remove</Button></div>) })}
        <Select aria-label="Add a model" value="" onChange={(e) => e.target.value && set({ targets: [...a.targets, Number(e.target.value)] })}><option value="">Add a model…</option>{models.filter((m) => !a.targets.includes(m.id)).map((m) => <option key={m.id} value={m.id}>{m.providerId}/{m.model}</option>)}</Select>
      </div> : <div className="grid gap-4 sm:grid-cols-2">
        <Field label="Tag"><Select value={a.tag ?? ''} onChange={(e) => set({ tag: e.target.value || null })}><option value="">Any tag</option>{tags.map((t) => <option key={t}>{t}</option>)}</Select></Field>
        <Field label="Provider"><Select value={a.providerId ?? ''} onChange={(e) => set({ providerId: e.target.value || null })}><option value="">Any provider</option>{state.providers.map((p) => <option key={p.config.id} value={p.config.id}>{p.config.name}</option>)}</Select></Field>
      </div>}
      <Field label="Price tier" hint="Paid means the client is asking for paid models on purpose. Policy and key limits still apply."><Select value={a.tier} onChange={(e) => set({ tier: e.target.value as Alias['tier'] })}><option value="any">Any</option><option value="free">Free only</option><option value="paid">Paid only</option></Select></Field>
      <Check label="Match the model to the request" hint="The gateway sorts each prompt into coding, reasoning, summarization, extraction, or chat, and tries models with the matching tag first. No tokens are used." checked={a.classify} onChange={(classify) => set({ classify })} />
      <Field label="Cache"><Select value={a.cacheMode ?? ''} onChange={(e) => set({ cacheMode: (e.target.value || null) as CacheMode | null })}><option value="">Use the global setting ({state.settings.cacheMode})</option><option value="off">Off</option><option value="exact">Exact matches</option><option value="semantic">Exact and similar prompts</option></Select></Field>
    </FormDialog>
  )
}

const weights = [['quota', 'Quota left'], ['speed', 'Speed'], ['cost', 'Low cost'], ['reliability', 'Reliability'], ['priority', 'Provider priority']] as const

function StrategyForm({ value, close }: { value: Strategy | null; close: () => void }) {
  const { refresh } = useStore()
  const [s, setS] = useState<Strategy>(value ?? { name: '', quota: 5, speed: 5, cost: 5, reliability: 5, priority: 0 })
  return (
    <FormDialog title={value ? `Edit ${value.name}` : 'Add a strategy'} onClose={close} onSubmit={async () => { await api(`strategies/${encodeURIComponent(s.name)}`, 'PUT', s); await refresh(); close() }}>
      <Field label="Name" hint="Lowercase letters, digits, and dashes."><Input required disabled={!!value} pattern="[a-z0-9\-]{2,40}" value={s.name} onChange={(e) => setS({ ...s, name: e.target.value })} /></Field>
      <fieldset className="space-y-4"><legend className="mb-2 text-sm text-soft">How much each factor counts, from 0 to 10. The model with the highest score goes first.</legend>
        {weights.map(([k, label]) => <label key={k} className="grid grid-cols-[8rem_1fr_2rem] items-center gap-3 text-sm font-medium">{label}<input type="range" min={0} max={10} step={1} value={s[k]} onChange={(e) => setS({ ...s, [k]: Number(e.target.value) })} className="accent-(--accent)" /><span className="text-right font-mono">{s[k]}</span></label>)}
      </fieldset>
    </FormDialog>
  )
}

function Tester() {
  const { state } = useStore()
  const [form, setForm] = useState({ model: 'auto', keyId: state.keys[0]?.config.id ?? 0, inputTokens: 1000 as number | null, stream: true, tools: false, vision: false, json: false, category: 'chat' })
  const [plan, setPlan] = useState<Explanation | null>(null)
  const [error, setError] = useState('')
  const set = (patch: Partial<typeof form>) => { setForm({ ...form, ...patch }); setPlan(null) }
  if (state.keys.length === 0) return <Panel title="Preview a routing decision"><p className="text-soft">Create a client key first. Its policy is part of the decision.</p></Panel>
  return (
    <Panel title="Preview a routing decision">
      <form className="space-y-4" onSubmit={async (e) => { e.preventDefault(); setError(''); try { setPlan(await api<Explanation>('explain', 'POST', { ...form, inputTokens: form.inputTokens ?? 0 })) } catch (x) { setError((x as Error).message) } }}>
        <div className="grid gap-4 sm:grid-cols-2 xl:grid-cols-4">
          <Field label="Route"><Select value={form.model} onChange={(e) => set({ model: e.target.value })}>{state.aliases.map((a) => <option key={a.config.name}>{a.config.name}</option>)}</Select></Field>
          <Field label="Client key"><Select value={form.keyId} onChange={(e) => set({ keyId: Number(e.target.value) })}>{state.keys.map((k) => <option key={k.config.id} value={k.config.id}>{k.config.name}</option>)}</Select></Field>
          <Field label="Prompt size, tokens"><NumberInput min={0} value={form.inputTokens} onValue={(inputTokens) => set({ inputTokens })} /></Field>
          <Field label="Kind of request"><Select value={form.category} onChange={(e) => set({ category: e.target.value })}>{Object.keys(state.categories).map((c) => <option key={c}>{c}</option>)}</Select></Field>
        </div>
        <div className="flex flex-wrap items-center gap-x-6 gap-y-3">
          <Check label="Streaming" checked={form.stream} onChange={(stream) => set({ stream })} /><Check label="Tools" checked={form.tools} onChange={(tools) => set({ tools })} />
          <Check label="Images" checked={form.vision} onChange={(vision) => set({ vision })} /><Check label="JSON output" checked={form.json} onChange={(json) => set({ json })} />
          <Button type="submit" variant="primary">Preview</Button><span className="text-sm text-soft">Nothing is sent to a provider.</span>
        </div>
      </form>
      {error && <p role="alert" className="mt-3 text-sm text-bad">{error}</p>}
      {plan && <div className="mt-5"><p className="mb-2 text-sm">{plan.candidates.length > 0 ? <>Order under <strong>{plan.strategy}</strong>:</> : 'No model can take this request right now.'}</p>
        <Scroll><table className="min-w-[36rem]"><thead><tr><th>Order</th><th>Model</th><th>Decision</th></tr></thead><tbody className="text-sm">
          {plan.candidates.map((c, i) => <tr key={c.provider + c.model}><td className="font-semibold">{i + 1}</td><td><span className="font-mono text-[13px]">{c.model}</span><br /><span className="text-soft">{c.provider}</span></td>
            <td><Status state={c.health} /> <span className="text-soft">{c.isFree ? 'free' : 'paid'}{c.quotaRemaining != null && `, ${Math.round(c.quotaRemaining * 100)}% quota left`}{c.ttftMs != null && `, ${ms(c.ttftMs)} to first token`}</span></td></tr>)}
          {plan.rejected.map((r) => <tr key={r.provider + r.model} className="text-soft"><td>Skip</td><td><span className="font-mono text-[13px]">{r.model}</span><br />{r.provider}</td><td>{r.detail || r.reason}{r.retryAt && `, back in ${until(r.retryAt)}`}</td></tr>)}
        </tbody></table></Scroll></div>}
    </Panel>
  )
}

const tabs = { list: 'Routes', preview: 'Preview a decision', strategies: 'Strategies' }

export function Routes() {
  const { state, confirm } = useStore()
  const [dialog, setDialog] = useState<{ value: Alias | null } | null>(null)
  const [strategy, setStrategy] = useState<{ value: Strategy | null } | null>(null)
  const [section, go] = useSection('routes')
  useSpotlight(section.startsWith('find/') ? `route-${section.slice(5)}` : '')
  const tab = section in tabs ? (section as keyof typeof tabs) : 'list'
  const models = new Map(state.providers.flatMap((p) => p.models.map((m) => [m.config.id, m.config])))
  return (
    <Page title="Routes" intro="The model names your apps use, and the real models behind each one."
      actions={tab === 'strategies' ? <Button variant="primary" onClick={() => setStrategy({ value: null })}>Add strategy</Button> : tab === 'list' && <Button variant="primary" onClick={() => setDialog({ value: null })}>Add route</Button>}>
      <Tabs label="Routing" value={tab} options={tabs} onChange={(t) => go(t === 'list' ? '' : t)} />
      {tab === 'preview' && <Tester />}
      {tab === 'list' && <Panel flush><Scroll><table className="min-w-[52rem] text-sm"><thead><tr><th>Route</th><th>Strategy</th><th>Models</th><th><span className="sr-only">Actions</span></th></tr></thead>
        <tbody>{state.aliases.map(({ config: a, members }) => <tr id={`route-${a.name}`} key={a.name}>
          <td className="w-64"><Mono className="font-semibold">{a.name}</Mono><p className="text-[13px] text-soft">{a.description}</p></td>
          <td className="whitespace-nowrap">{a.strategy ?? <span className="text-soft">{state.settings.strategy} (global)</span>}{a.classify && <p className="text-[13px] text-soft">Matches model to request</p>}{a.cacheMode && <p className="text-[13px] text-soft">Cache: {a.cacheMode}</p>}</td>
          <td><div className="flex flex-wrap gap-1">{members.length === 0 ? <span className="text-warn">No matching models</span> : members.slice(0, 4).map((id) => <Tag key={id}>{models.get(id)?.model}</Tag>)}{members.length > 4 && <span className="text-[13px] text-soft">and {members.length - 4} more</span>}</div></td>
          <td className="!py-1"><div className="flex justify-end"><Button variant="quiet" onClick={() => setDialog({ value: a })}>Edit</Button><Button variant="danger" onClick={() => confirm({ title: `Remove ${a.name}?`, body: 'Apps that ask for this route will get an error.', action: 'Remove route', work: () => api(`aliases/${encodeURIComponent(a.name)}`, 'DELETE') })}>Remove</Button></div></td></tr>)}
        </tbody></table></Scroll></Panel>}
      {tab === 'strategies' && <Panel flush title="Your strategies" note={`Built in: ${state.strategies.filter((n) => !state.customStrategies.some((c) => c.name === n)).join(', ')}`}>
        {state.customStrategies.length === 0 ? <p className="p-4 text-sm text-soft">None yet. Add one to weigh quota, speed, cost, and reliability your way.</p> :
          <Scroll><table className="text-sm"><thead><tr><th>Name</th>{weights.map(([k, l]) => <th key={k} className="!text-right">{l}</th>)}<th><span className="sr-only">Actions</span></th></tr></thead><tbody>{state.customStrategies.map((s) => <tr key={s.name}><td><Mono className="font-semibold">{s.name}</Mono></td>{weights.map(([k]) => <td key={k} className="text-right font-mono">{s[k]}</td>)}
            <td className="!py-1"><div className="flex justify-end"><Button variant="quiet" onClick={() => setStrategy({ value: s })}>Edit</Button><Button variant="danger" onClick={() => confirm({ title: `Remove ${s.name}?`, body: 'It must not be in use by a route or the default policy.', action: 'Remove strategy', work: () => api(`strategies/${s.name}`, 'DELETE') })}>Remove</Button></div></td></tr>)}</tbody></table></Scroll>}</Panel>}
      {dialog && <RouteForm value={dialog.value} close={() => setDialog(null)} />}
      {strategy && <StrategyForm value={strategy.value} close={() => setStrategy(null)} />}
    </Page>
  )
}

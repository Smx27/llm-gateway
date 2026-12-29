import { useState } from 'react'
import { api, type Model, type Provider, type ProviderConfig, type Quota } from '../api'
import { count, ms, until } from '../format'
import { useSection, useSpotlight, useStore } from '../store'
import { Button, Check, Field, FormDialog, Input, LimitsEditor, NumberInput, Page, Mono, Panel, QuotaBar, Select, Status, Tag } from '../ui'
import { providerState } from './Overview'

type Open = { kind: 'provider'; value: ProviderConfig | null } | { kind: 'secret'; value: ProviderConfig } | { kind: 'model'; value: Model } | { kind: 'quota'; value: Quota }

const newProvider: ProviderConfig = { id: '', name: '', adapter: 'openai', baseUrl: '', enabled: true, priority: 50, weight: 1, resetTimeZone: 'UTC', limits: [], keyHint: null }
const newModel = (providerId: string): Model => ({
  id: 0, providerId, model: '', enabled: true, isFree: false, inputPrice: 0, outputPrice: 0, contextWindow: 131072, maxOutput: null,
  tools: true, vision: false, json: true, reasoning: false, streaming: true, embedding: false, tags: [], limits: [],
})

function ProviderForm({ value, close }: { value: ProviderConfig | null; close: () => void }) {
  const { state, refresh } = useStore()
  const [p, setP] = useState(value ?? newProvider)
  const set = (patch: Partial<ProviderConfig>) => setP({ ...p, ...patch })
  return (
    <FormDialog wide title={value ? `Edit ${value.name}` : 'Add a provider'} onClose={close} onSubmit={async () => {
      await api(value ? `providers/${value.id}` : 'providers', value ? 'PUT' : 'POST', p)
      await refresh(); close()
    }}>
      <div className="grid gap-4 sm:grid-cols-2">
        <Field label="Name"><Input required value={p.name} onChange={(e) => set({ name: e.target.value })} /></Field>
        <Field label="ID" hint="Used in model names, such as groq/model."><Input required disabled={!!value} value={p.id} onChange={(e) => set({ id: e.target.value })} /></Field>
      </div>
      <Field label="Base URL" hint={value ? 'Changing the host removes the saved API key.' : 'The part before /chat/completions.'}><Input required type="url" value={p.baseUrl} onChange={(e) => set({ baseUrl: e.target.value })} /></Field>
      <div className="grid gap-4 sm:grid-cols-2">
        <Field label="Adapter" hint="Use openai for any compatible API."><Select value={p.adapter} onChange={(e) => set({ adapter: e.target.value })}>{state.adapters.map((a) => <option key={a}>{a}</option>)}</Select></Field>
        <Field label="Daily reset time zone"><Input required value={p.resetTimeZone} onChange={(e) => set({ resetTimeZone: e.target.value })} /></Field>
        <Field label="Priority" hint="Lower numbers go first."><NumberInput required value={p.priority} onValue={(n) => set({ priority: n ?? 0 })} /></Field>
        <Field label="Weight" hint="Share of traffic with weighted routing."><NumberInput required min={1} value={p.weight} onValue={(n) => set({ weight: n ?? 1 })} /></Field>
      </div>
      <LimitsEditor freeOption limits={p.limits} onChange={(limits) => set({ limits })} />
      <Check label="Send traffic to this provider" checked={p.enabled} onChange={(enabled) => set({ enabled })} />
    </FormDialog>
  )
}

function SecretForm({ value, close }: { value: ProviderConfig; close: () => void }) {
  const { refresh, notify } = useStore()
  const [key, setKey] = useState('')
  return (
    <FormDialog title={`${value.name} API key`} submit="Save and check" onClose={close} onSubmit={async () => {
      await api(`providers/${value.id}/key`, 'PUT', { apiKey: key })
      const result = await api<{ ok: boolean; detail: string }>(`providers/${value.id}/check`, 'POST')
      notify(result.ok ? `Saved. ${result.detail}.` : `Saved, but the check failed: ${result.detail}`)
      await refresh(); close()
    }}>
      <Field label="API key" hint="Encrypted before it is stored. It cannot be read back here."><Input required autoFocus type="password" autoComplete="off" value={key} onChange={(e) => setKey(e.target.value)} /></Field>
    </FormDialog>
  )
}

const capabilities = [['tools', 'Tool calling'], ['vision', 'Image input'], ['json', 'JSON output'], ['reasoning', 'Reasoning'], ['streaming', 'Streaming'], ['embedding', 'Embeddings only']] as const

function ModelForm({ value, close }: { value: Model; close: () => void }) {
  const { refresh, state } = useStore()
  const [m, setM] = useState(value)
  const [tags, setTags] = useState(value.tags.join(', '))
  const [catalog, setCatalog] = useState<string[]>([])
  const [catalogError, setCatalogError] = useState('')
  const set = (patch: Partial<Model>) => setM({ ...m, ...patch })
  const hasKey = state.providers.find((p) => p.config.id === value.providerId)?.hasKey
  return (
    <FormDialog wide title={value.id ? 'Edit model' : 'Add a model'} onClose={close} onSubmit={async () => {
      await api(value.id ? `models/${value.id}` : 'models', value.id ? 'PUT' : 'POST', { ...m, tags: tags.split(',').map((t) => t.trim()).filter(Boolean) })
      await refresh(); close()
    }}>
      <Field label="Provider model ID"><Input required list="catalog" value={m.model} onChange={(e) => set({ model: e.target.value })} /></Field>
      <datalist id="catalog">{catalog.map((id) => <option key={id} value={id} />)}</datalist>
      {hasKey && <div className="flex items-center gap-3"><Button onClick={() => api<string[]>(`providers/${value.providerId}/catalog`).then(setCatalog, (e: Error) => setCatalogError(e.message))}>Load the provider's model list</Button>
        <span className="text-sm text-soft">{catalogError || (catalog.length > 0 && `${catalog.length} models, type to search`)}</span></div>}
      <Check label="Free on my account" hint="Free-only mode trusts this setting. Turn it off if your provider account bills for this model." checked={m.isFree} onChange={(isFree) => set({ isFree })} />
      <div className="grid gap-4 sm:grid-cols-2">
        <Field label="Input price, USD per 1M tokens" hint={m.isFree ? 'Used to work out savings.' : undefined}><NumberInput required min={0} value={m.inputPrice} onValue={(n) => set({ inputPrice: n ?? 0 })} /></Field>
        <Field label="Output price, USD per 1M tokens"><NumberInput required min={0} value={m.outputPrice} onValue={(n) => set({ outputPrice: n ?? 0 })} /></Field>
        <Field label="Context window, tokens"><NumberInput required min={1} value={m.contextWindow} onValue={(n) => set({ contextWindow: n ?? 1 })} /></Field>
        <Field label="Maximum output, tokens"><NumberInput min={1} value={m.maxOutput} onValue={(maxOutput) => set({ maxOutput })} /></Field>
      </div>
      <fieldset><legend className="mb-2 text-sm font-medium">Supports</legend><div className="grid grid-cols-2 gap-2 sm:grid-cols-3">{capabilities.map(([k, label]) => <Check key={k} label={label} checked={m[k]} onChange={(v) => set({ [k]: v })} />)}</div></fieldset>
      <Field label="Tags" hint="Comma separated. Routes can pick models by tag."><Input value={tags} onChange={(e) => setTags(e.target.value)} /></Field>
      <LimitsEditor limits={m.limits} onChange={(limits) => set({ limits })} />
      <Check label="Send traffic to this model" checked={m.enabled} onChange={(enabled) => set({ enabled })} />
    </FormDialog>
  )
}

function QuotaForm({ value, close }: { value: Quota; close: () => void }) {
  const { refresh } = useStore()
  const [used, setUsed] = useState<number | null>(Math.round(value.used * 100) / 100)
  return (
    <FormDialog title="Correct recorded usage" onClose={close} onSubmit={async () => {
      await api('quota/override', 'POST', { ...value, used: used ?? 0 })
      await refresh(); close()
    }}>
      <Field label={`${value.metric === 'usd' ? 'USD' : value.metric} used this ${value.window}`} hint="Use the figure from your provider's console, for example after using the key outside the gateway."><NumberInput required min={0} value={used} onValue={setUsed} /></Field>
    </FormDialog>
  )
}

function Detail({ provider, open }: { provider: Provider; open: (o: Open) => void }) {
  const { run, confirm } = useStore()
  const { config: p, models } = provider
  const quotas = [...provider.quota, ...provider.freeQuota].filter((q) => q.limit != null)
  const probes = provider.probes.slice(-30)
  return (
    <div className="min-w-0 space-y-4">
      <Panel title={p.name} note={<Mono className="break-all">{p.baseUrl}</Mono>} actions={<><Button variant={provider.hasKey ? 'plain' : 'primary'} onClick={() => open({ kind: 'secret', value: p })}>{provider.hasKey ? 'Replace key' : 'Add API key'}</Button><Button onClick={() => open({ kind: 'provider', value: p })}>Edit</Button></>}>
        {provider.blocked && <p role="alert" className="mb-4 rounded-md bg-bad-bg px-3 py-2 text-sm text-bad">{provider.blocked}. Replace the key or check again.</p>}
        <dl className="grid gap-x-6 gap-y-4 text-sm sm:grid-cols-2 xl:grid-cols-4">
          <div><dt className="text-soft">State</dt><dd><Status state={providerState(provider)} detail={provider.blocked} /></dd></div>
          <div><dt className="text-soft">API key</dt><dd>{provider.hasKey ? <>Ends in <Mono>{p.keyHint?.slice(1)}</Mono></> : 'Not saved'}</dd></div>
          <div><dt className="text-soft">Priority</dt><dd>{p.priority}, weight {p.weight}</dd></div>
          <div><dt className="text-soft">Recent checks</dt><dd className="flex items-center gap-3">{probes.length === 0 ? 'None yet' : <><span aria-hidden className="flex gap-0.5">{probes.slice(-12).map((x) => <span key={x.at} title={`${new Date(x.at).toLocaleTimeString()}: ${x.detail}`} className={`h-4 w-1 rounded-sm ${x.ok ? 'bg-ok' : 'bg-bad'}`} />)}</span>{probes.filter((x) => x.ok).length} of {probes.length} passed</>}
            {provider.hasKey && <button type="button" className="underline underline-offset-2" onClick={() => run(async () => { const r = await api<{ ok: boolean; detail: string }>(`providers/${p.id}/check`, 'POST'); return `${p.name}: ${r.detail}` })}>Check</button>}</dd></div>
        </dl>
        {quotas.length > 0 && <div className="mt-5 grid gap-4 border-t border-line pt-4 sm:grid-cols-2">{quotas.map((q) => <QuotaBar key={q.scope + q.metric + q.window} quota={q} onEdit={() => open({ kind: 'quota', value: q })} />)}</div>}
      </Panel>
      <Panel flush title="Models" actions={<Button onClick={() => open({ kind: 'model', value: newModel(p.id) })}>Add model</Button>}>
        <ul>{models.map(({ config: m, health, quota }) => { const long = quota.filter((q) => q.window !== 'minute' && q.limit != null); return (
          <li id={`model-${m.id}`} key={m.id} className="grid gap-x-6 gap-y-3 border-t border-line p-4 first:border-0 xl:grid-cols-[minmax(0,1fr)_minmax(16rem,22rem)_auto] xl:items-center">
            <div className="min-w-0"><div className="flex flex-wrap items-center gap-x-3 gap-y-1"><Mono className="font-semibold break-all">{m.model}</Mono><Status state={m.enabled ? health.state : 'Off'} detail={health.reason} /></div>
              <p className="mt-0.5 text-[13px] text-soft">{health.until ? `${health.reason}, ${until(health.until)} left. ` : health.successRate != null ? `${Math.round(health.successRate * 100)}% succeeded, ${ms(health.ttftMs ?? health.latencyMs)}. ` : ''}{m.isFree ? 'Free' : `$${m.inputPrice} in and $${m.outputPrice} out per 1M`}, {count(m.contextWindow)} context</p>
              <p className="mt-1.5 flex flex-wrap gap-1">{m.embedding && <Tag>embeddings</Tag>}{m.vision && <Tag>images</Tag>}{m.tags.map((t) => <Tag key={t}>{t}</Tag>)}</p></div>
            <div className="space-y-3">{long.length > 0 ? long.map((q) => <QuotaBar key={q.metric + q.window} quota={q} onEdit={() => open({ kind: 'quota', value: q })} />) : <p className="text-[13px] text-soft">No daily or monthly limit set</p>}</div>
            <div className="flex">
              {provider.hasKey && <Button variant="quiet" title="Sends one short request, which counts toward quota" onClick={() => run(async () => { const r = await api<{ ok: boolean; latencyMs: number; detail: string }>(`models/${m.id}/test`, 'POST'); return r.ok ? `${m.model} answered in ${ms(r.latencyMs)}` : `${m.model}: ${r.detail}` })}>Test</Button>}
              <Button variant="quiet" onClick={() => open({ kind: 'model', value: m })}>Edit</Button>
              <Button variant="danger" onClick={() => confirm({ title: 'Remove this model?', body: `${m.model} will leave every route that uses it.`, action: 'Remove model', work: () => api(`models/${m.id}`, 'DELETE') })}>Remove</Button></div>
          </li>) })}</ul>
        {models.length === 0 && <p className="p-4 text-sm text-soft">No models yet. Add one to send traffic here.</p>}
      </Panel>
      <div className="flex justify-end"><Button variant="danger" onClick={() => confirm({ title: `Remove ${p.name}?`, body: 'Its saved key, models, and limits will be deleted.', action: 'Remove provider', work: () => api(`providers/${p.id}`, 'DELETE') })}>Remove provider</Button></div>
    </div>
  )
}

export function Providers() {
  const { state } = useStore()
  const [dialog, setDialog] = useState<Open | null>(null)
  const [section, go] = useSection('providers')
  const close = () => setDialog(null)
  const [providerId, modelId] = section.split('/')
  const selected = state.providers.find((p) => p.config.id === providerId) ?? state.providers[0]
  useSpotlight(modelId && `model-${modelId}`)
  return (
    <Page title="Providers" intro="Accounts the gateway can use, and the models each one serves." actions={<Button variant="primary" onClick={() => setDialog({ kind: 'provider', value: null })}>Add provider</Button>}>
      <div className="grid items-start gap-4 lg:grid-cols-[15rem_minmax(0,1fr)]">
        <ul className="flex gap-2 overflow-x-auto lg:flex-col">{state.providers.map((p) => { const on = p === selected; return (
          <li key={p.config.id} className="shrink-0"><button type="button" aria-pressed={on} onClick={() => go(p.config.id)} className={`w-full rounded-lg border px-3 py-2.5 text-left ${on ? 'border-accent bg-panel' : 'border-line bg-panel hover:bg-sunk'}`}>
            <span className="block text-sm font-semibold whitespace-nowrap">{p.config.name}</span><Status state={providerState(p)} /></button></li>) })}</ul>
        {selected && <Detail provider={selected} open={setDialog} />}
      </div>
      {dialog?.kind === 'provider' && <ProviderForm value={dialog.value} close={close} />}
      {dialog?.kind === 'secret' && <SecretForm value={dialog.value} close={close} />}
      {dialog?.kind === 'model' && <ModelForm value={dialog.value} close={close} />}
      {dialog?.kind === 'quota' && <QuotaForm value={dialog.value} close={close} />}
    </Page>
  )
}

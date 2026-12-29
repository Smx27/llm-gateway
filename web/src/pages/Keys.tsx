import { useState } from 'react'
import { api, type ClientKey } from '../api'
import { useStore } from '../store'
import { Button, Check, Copy, Dialog, Empty, Field, FormDialog, Input, LimitsEditor, Page, Panel, Mono, QuotaBar, Scroll, Tag } from '../ui'

const blank: ClientKey = { id: 0, name: '', prefix: '', enabled: true, createdAt: 0, expiresAt: null, allowPaid: false, allowedModels: [], allowedProviders: [], limits: [] }

function Choices({ legend, hint, options, value, onChange }: { legend: string; hint: string; options: string[]; value: string[]; onChange: (v: string[]) => void }) {
  return (
    <fieldset><legend className="text-sm font-medium">{legend}</legend><p className="mb-2 text-[13px] text-soft">{hint}</p>
      <div className="grid grid-cols-2 gap-2 sm:grid-cols-3">{options.map((o) => <Check key={o} label={o} checked={value.includes(o)} onChange={(on) => onChange(on ? [...value, o] : value.filter((x) => x !== o))} />)}</div>
    </fieldset>
  )
}

function KeyForm({ value, close, created }: { value: ClientKey; close: () => void; created: (token: string) => void }) {
  const { state, refresh } = useStore()
  const [k, setK] = useState(value)
  const set = (patch: Partial<ClientKey>) => setK({ ...k, ...patch })
  const local = k.expiresAt ? new Date(k.expiresAt - new Date(k.expiresAt).getTimezoneOffset() * 60000).toISOString().slice(0, 16) : ''
  return (
    <FormDialog wide title={value.id ? `Edit ${value.name}` : 'Create a client key'} submit={value.id ? 'Save' : 'Create key'} onClose={close} onSubmit={async () => {
      const result = await api<{ token: string } | undefined>(value.id ? `keys/${value.id}` : 'keys', value.id ? 'PUT' : 'POST', k)
      await refresh(); close()
      if (result?.token) created(result.token)
    }}>
      <Field label="Name" hint="One key per app keeps its usage and limits separate."><Input required autoFocus value={k.name} onChange={(e) => set({ name: e.target.value })} /></Field>
      <Choices legend="Routes" hint="Leave empty to allow every route and direct model names." options={state.aliases.map((a) => a.config.name)} value={k.allowedModels} onChange={(allowedModels) => set({ allowedModels })} />
      <Choices legend="Providers" hint="Leave empty to allow every provider." options={state.providers.map((p) => p.config.id)} value={k.allowedProviders} onChange={(allowedProviders) => set({ allowedProviders })} />
      <LimitsEditor limits={k.limits} onChange={(limits) => set({ limits })} />
      <Field label="Expires"><Input type="datetime-local" value={local} onChange={(e) => set({ expiresAt: e.target.value ? new Date(e.target.value).getTime() : null })} /></Field>
      <Check label="May use paid models" hint="Only matters when free-only mode is off." checked={k.allowPaid} onChange={(allowPaid) => set({ allowPaid })} />
      {value.id > 0 && <Check label="Key is active" checked={k.enabled} onChange={(enabled) => set({ enabled })} />}
    </FormDialog>
  )
}

export function Keys() {
  const { state, confirm } = useStore()
  const [editing, setEditing] = useState<ClientKey | null>(null)
  const [token, setToken] = useState('')
  const base = `${location.origin}/v1`
  return (
    <Page title="Client keys" intro={<>Give each app its own key and point it at <Mono className="text-ink">{base}</Mono>.</>} actions={<Button variant="primary" onClick={() => setEditing(blank)}>Create key</Button>}>
      {state.keys.length === 0 ? <Empty title="No client keys yet" action={<Button variant="primary" onClick={() => setEditing(blank)}>Create key</Button>}>Each app that uses the gateway needs one.</Empty> :
        <Panel flush><Scroll><table className="min-w-[48rem]"><thead><tr><th>Name</th><th>Access</th><th className="w-2/5">Limits</th><th><span className="sr-only">Actions</span></th></tr></thead><tbody>
          {state.keys.map(({ config: k, quota }) => {
            const expired = k.expiresAt != null && k.expiresAt < Date.now()
            const limited = quota.filter((q) => q.limit != null)
            return <tr key={k.id}><td><p className="font-medium">{k.name}</p><p className="font-mono text-[13px] text-soft">{k.prefix}…</p>{(!k.enabled || expired) && <p className="text-sm text-bad">{expired ? 'Expired' : 'Revoked'}</p>}</td>
              <td><div className="flex max-w-64 flex-wrap gap-1"><Tag>{k.allowPaid ? 'paid allowed' : 'free only'}</Tag>{k.allowedModels.length === 0 ? <Tag>all routes</Tag> : k.allowedModels.map((m) => <Tag key={m}>{m}</Tag>)}{k.allowedProviders.map((m) => <Tag key={m}>{m}</Tag>)}</div></td>
              <td>{limited.length > 0 ? <div className="space-y-2">{limited.map((q) => <QuotaBar key={q.metric + q.window} quota={q} />)}</div> : <span className="text-sm text-soft">No limits</span>}</td>
              <td><div className="flex justify-end"><Button variant="quiet" onClick={() => setEditing(k)}>Edit</Button><Button variant="danger" onClick={() => confirm({ title: `Delete ${k.name}?`, body: 'Apps using this key stop working immediately.', action: 'Delete key', work: () => api(`keys/${k.id}`, 'DELETE') })}>Delete</Button></div></td></tr>
          })}</tbody></table></Scroll></Panel>}
      {editing && <KeyForm value={editing} close={() => setEditing(null)} created={setToken} />}
      {token && <Dialog title="Copy your key now" onClose={() => setToken('')} wide>
        <p className="mb-3 text-soft">The gateway stores only a hash, so this is the one time you can see it.</p>
        <p className="mb-3 rounded-md bg-page p-3 font-mono text-[13px] break-all">{token}</p>
        <pre className="mb-4 overflow-x-auto rounded-md bg-page p-3 font-mono text-[13px]">{`OPENAI_BASE_URL=${base}\nOPENAI_API_KEY=${token}`}</pre>
        <div className="flex justify-end gap-2"><Copy value={token} label="Copy key" /><Button variant="primary" onClick={() => setToken('')}>Done</Button></div>
      </Dialog>}
    </Page>
  )
}

import { ChevronDown, X } from 'lucide-react'
import { useEffect, useRef, useState, type ButtonHTMLAttributes, type InputHTMLAttributes, type ReactNode, type SelectHTMLAttributes, type TextareaHTMLAttributes } from 'react'
import type { HealthState, Limit, Metric, Quota, Window } from './api'
import { amount, until } from './format'
import { usePill } from './motion'

const variants = {
  primary: 'bg-accent text-on-accent font-semibold hover:opacity-85',
  plain: 'border border-edge bg-panel hover:bg-sunk',
  quiet: 'text-soft hover:bg-sunk hover:text-ink',
  danger: 'text-bad hover:bg-bad-bg',
  destroy: 'bg-bad text-page font-semibold hover:opacity-85',
}

export function Button({ variant = 'plain', className = '', ...props }: ButtonHTMLAttributes<HTMLButtonElement> & { variant?: keyof typeof variants }) {
  return <button type="button" {...props} className={`inline-flex min-h-9 items-center justify-center gap-2 rounded-md px-3 text-sm font-medium whitespace-nowrap enabled:active:scale-[0.97] ${variants[variant]} ${className}`} />
}

const field = 'w-full min-h-9 rounded-md border border-edge bg-page px-3 py-1.5 text-sm text-ink disabled:opacity-60'

export function Field({ label, hint, children }: { label: string; hint?: string; children: ReactNode }) {
  return (
    <label className="block">
      <span className="mb-1 block text-sm font-medium">{label}</span>
      {children}
      {hint && <span className="mt-1 block text-[13px] text-soft">{hint}</span>}
    </label>
  )
}

export const Input = ({ className = '', ...props }: React.ComponentPropsWithRef<'input'>) => <input {...props} className={`${field} ${className}`} />
export const TextArea = ({ className = '', ...props }: TextareaHTMLAttributes<HTMLTextAreaElement>) => <textarea {...props} className={`${field} ${className}`} />

export function NumberInput({ value, onValue, ...props }: Omit<InputHTMLAttributes<HTMLInputElement>, 'value'> & { value: number | null; onValue: (n: number | null) => void }) {
  return <Input type="number" step="any" {...props} value={value ?? ''} onChange={(e) => onValue(e.target.value === '' ? null : Number(e.target.value))} />
}

export function Select({ className = '', ...props }: SelectHTMLAttributes<HTMLSelectElement>) {
  return (
    <span className={`relative inline-block w-full ${className}`}>
      <select {...props} className={`${field} appearance-none !pr-8`} />
      <ChevronDown aria-hidden className="pointer-events-none absolute top-1/2 right-2.5 size-4 -translate-y-1/2 text-soft" />
    </span>
  )
}

export function Check({ label, hint, checked, onChange, disabled }: { label: string; hint?: string; checked: boolean; onChange: (v: boolean) => void; disabled?: boolean }) {
  return (
    <label className={`flex items-start gap-2.5 ${disabled ? 'opacity-50' : ''}`}>
      <input type="checkbox" disabled={disabled} checked={checked} onChange={(e) => onChange(e.target.checked)} className="mt-0.5 size-4 shrink-0 accent-(--accent)" />
      <span className="min-w-0">
        <span className="block text-sm font-medium break-words">{label}</span>
        {hint && <span className="block text-[13px] text-soft">{hint}</span>}
      </span>
    </label>
  )
}

export function Dialog({ title, onClose, children, side, wide }: { title: string; onClose: () => void; children: ReactNode; side?: boolean; wide?: boolean }) {
  const ref = useRef<HTMLDialogElement>(null)
  useEffect(() => { ref.current?.showModal() }, [])
  const place = side
    ? `mr-0 ml-auto h-dvh max-h-none w-full rounded-none border-l ${wide ? 'max-w-2xl' : 'max-w-lg'}`
    : `m-auto max-h-[90dvh] w-[calc(100vw-2rem)] rounded-lg border ${wide ? 'max-w-2xl' : 'max-w-md'}`
  return (
    <dialog ref={ref} onClose={onClose} aria-label={title} onClick={(e) => e.target === ref.current && !ref.current.querySelector('form') && onClose()} className={`overflow-y-auto border-edge bg-panel ${place}`}>
      <div className="flex min-h-full flex-col">
        <div className="sticky top-0 z-10 flex items-center justify-between gap-4 border-b border-line bg-panel px-5 py-3">
          <h2 className="min-w-0 font-mono font-semibold break-words">{title}</h2>
          <Button variant="quiet" aria-label="Close" className="!px-2" onClick={onClose}><X aria-hidden className="size-4" /></Button>
        </div>
        <div className="flex-1 p-5">{children}</div>
      </div>
    </dialog>
  )
}

export function FormDialog({ title, submit = 'Save', onClose, onSubmit, children, wide }: { title: string; submit?: string; onClose: () => void; onSubmit: () => Promise<void>; children: ReactNode; wide?: boolean }) {
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)
  return (
    <Dialog side title={title} onClose={onClose} wide={wide}>
      <form className="space-y-5" onSubmit={async (e) => {
        e.preventDefault()
        setBusy(true)
        setError('')
        try { await onSubmit() } catch (x) { setError((x as Error).message) } finally { setBusy(false) }
      }}>
        {children}
        {error && <p role="alert" className="rounded-md bg-bad-bg px-3 py-2 text-sm text-bad">{error}</p>}
        <div className="flex justify-end gap-2 border-t border-line pt-4">
          <Button onClick={onClose}>Cancel</Button>
          <Button type="submit" variant="primary" disabled={busy}>{busy ? 'Working…' : submit}</Button>
        </div>
      </form>
    </Dialog>
  )
}

export function Page({ title, intro, actions, children }: { title: string; intro?: ReactNode; actions?: ReactNode; children: ReactNode }) {
  return (
    <>
      <header className="mb-5 flex flex-wrap items-center justify-between gap-x-6 gap-y-3">
        <div className="min-w-0">
          <h1 className="font-mono text-xl font-semibold">{title}</h1>
          {intro && <p className="mt-0.5 max-w-2xl text-sm text-soft">{intro}</p>}
        </div>
        {actions && <div className="flex max-w-full min-w-0 flex-wrap items-center gap-2">{actions}</div>}
      </header>
      <div className="space-y-4">{children}</div>
    </>
  )
}

export function Panel({ title, note, actions, children, flush, className = '' }: { title?: string; note?: ReactNode; actions?: ReactNode; children: ReactNode; flush?: boolean; className?: string }) {
  return (
    <section className={`min-w-0 rounded-lg border border-line bg-panel ${className}`}>
      {(title || actions) && (
        <div className="flex min-h-13 flex-wrap items-center justify-between gap-x-4 gap-y-2 border-b border-line px-4 py-2">
          <div><h2 className="text-[15px] font-semibold">{title}</h2>{note && <p className="text-[13px] text-soft">{note}</p>}</div>
          {actions && <div className="flex max-w-full min-w-0 flex-wrap items-center gap-2">{actions}</div>}
        </div>
      )}
      <div className={flush ? '' : 'p-4'}>{children}</div>
    </section>
  )
}

export const Scroll = ({ children }: { children: ReactNode }) => <div className="relative overflow-x-auto">{children}</div>

const reveal = (el: HTMLElement | null) => { const box = el?.parentElement; if (el && box) box.scrollLeft = el.offsetLeft - 16 }

export function Tabs<T extends string>({ value, options, onChange, label }: { value: T; options: Record<T, string>; onChange: (v: T) => void; label: string }) {
  const { box, pill } = usePill([value])
  return (
    <div ref={(el) => { box.current = el }} role="group" aria-label={label} className="relative flex w-fit max-w-full gap-1 overflow-x-auto rounded-md border border-line bg-panel p-1">
      <span ref={pill} aria-hidden className="pill absolute rounded bg-sunk" />
      {(Object.entries(options) as [T, string][]).map(([id, text]) => (
        <button key={id} ref={value === id ? reveal : undefined} type="button" data-on={value === id || undefined} aria-pressed={value === id} onClick={() => onChange(id)} className={`relative min-h-8 rounded px-3 text-sm font-medium whitespace-nowrap ${value === id ? 'text-ink' : 'text-soft hover:text-ink'}`}>{text}</button>
      ))}
    </div>
  )
}

export function Empty({ title, children, action }: { title: string; children?: ReactNode; action?: ReactNode }) {
  return <div className="rounded-lg border border-dashed border-edge px-6 py-12 text-center"><p className="font-medium">{title}</p>{children && <p className="mx-auto mt-1 max-w-md text-sm text-soft">{children}</p>}{action && <div className="mt-4">{action}</div>}</div>
}

export const Skeleton = ({ className = 'h-40' }: { className?: string }) => <div aria-busy="true" aria-label="Loading" className={`animate-pulse rounded-lg bg-panel ${className}`} />

const states: Record<HealthState | 'NoKey' | 'Off', [string, string]> = {
  Healthy: ['Healthy', 'text-ok'], Degraded: ['Degraded', 'text-warn'], CoolingDown: ['Cooling down', 'text-warn'], Down: ['Down', 'text-bad'],
  Unknown: ['No traffic yet', 'text-soft'], NoKey: ['No key', 'text-soft'], Off: ['Off', 'text-soft'],
}

export function Status({ state, detail }: { state: keyof typeof states; detail?: string | null }) {
  const [label, color] = states[state]
  return (
    <span className={`inline-flex items-center gap-1.5 text-sm whitespace-nowrap ${color}`} title={detail ?? undefined}>
      <span aria-hidden className={`size-2 rounded-full ${state === 'NoKey' || state === 'Off' || state === 'Unknown' ? 'border border-current' : 'bg-current'}`} />{label}
    </span>
  )
}

export const Tag = ({ children, tone = 'plain' }: { children: ReactNode; tone?: 'plain' | 'good' | 'warn' }) =>
  <span className={`inline-block rounded px-1.5 py-0.5 text-[13px] leading-tight whitespace-nowrap ${tone === 'good' ? 'bg-accent-wash text-ok' : tone === 'warn' ? 'bg-warn-bg text-warn' : 'bg-sunk text-soft'}`}>{children}</span>

export const Mono = ({ children, className = '' }: { children: ReactNode; className?: string }) => <span className={`font-mono text-[13px] ${className}`}>{children}</span>

const periods = { minute: 'this minute', day: 'today', month: 'this month' }
const sources = { reported: 'Reported', estimated: 'Estimated', unknown: 'Unknown' }

export function Meter({ share }: { share: number }) {
  const color = share < 0.1 ? 'var(--bad)' : share < 0.3 ? 'var(--warn)' : 'var(--accent)'
  return <div className="meter h-2.5 overflow-hidden bg-edge/60"><div className="h-full grow-x origin-left transition-transform duration-500" style={{ transform: `scaleX(${share})`, background: color }} /></div>
}

export function QuotaBar({ quota, onEdit }: { quota: Quota; onEdit?: () => void }) {
  const share = quota.limit && quota.remaining != null ? Math.min(1, Math.max(0, quota.remaining / quota.limit)) : null
  return (
    <div>
      <div className="mb-1 flex flex-wrap items-baseline justify-between gap-x-3 text-[13px]">
        {quota.limit == null ? <span>{amount(quota.metric, quota.used)} {quota.metric} {periods[quota.window]}</span>
          : <span><span className="font-mono font-semibold">{amount(quota.metric, quota.remaining ?? 0)}</span> <span className="text-soft">of {amount(quota.metric, quota.limit)} {quota.metric === 'usd' ? '' : quota.metric} left {periods[quota.window]}</span></span>}
        <span className="text-soft">
          {sources[quota.source]}{quota.limit != null && `, resets in ${until(quota.resetAt)}`}
          {onEdit && quota.window !== 'minute' && <button type="button" className="ml-2 text-ink underline underline-offset-2" onClick={onEdit}>Correct</button>}
        </span>
      </div>
      {share != null && <Meter share={share} />}
    </div>
  )
}

export function LimitsEditor({ limits, onChange, freeOption }: { limits: Limit[]; onChange: (l: Limit[]) => void; freeOption?: boolean }) {
  const set = (i: number, patch: Partial<Limit>) => onChange(limits.map((l, n) => (n === i ? { ...l, ...patch } : l)))
  return (
    <fieldset>
      <legend className="mb-1 text-sm font-medium">Limits</legend>
      <div className="space-y-2">
        {limits.length === 0 && <p className="text-sm text-soft">No limits set.</p>}
        {limits.map((l, i) => (
          <div key={i} className="flex flex-wrap items-center gap-2">
            <NumberInput aria-label="Limit" min={0} required className="!w-28" value={l.limit} onValue={(n) => set(i, { limit: n ?? 0 })} />
            <Select aria-label="Unit" className="!w-32" value={l.metric} onChange={(e) => set(i, { metric: e.target.value as Metric })}>
              <option value="requests">requests</option><option value="tokens">tokens</option><option value="usd">USD</option>
            </Select>
            <Select aria-label="Period" className="!w-32" value={l.window} onChange={(e) => set(i, { window: e.target.value as Window })}>
              <option value="minute">per minute</option><option value="day">per day</option><option value="month">per month</option>
            </Select>
            {freeOption && <Check label="Free models only" checked={!!l.freeModelsOnly} onChange={(freeModelsOnly) => set(i, { freeModelsOnly })} />}
            <Button variant="danger" onClick={() => onChange(limits.filter((_, n) => n !== i))}>Remove</Button>
          </div>
        ))}
        <Button onClick={() => onChange([...limits, { metric: 'requests', window: 'day', limit: 100 }])}>Add limit</Button>
      </div>
    </fieldset>
  )
}

export function Copy({ value, label = 'Copy' }: { value: string; label?: string }) {
  const [done, setDone] = useState(false)
  return <Button onClick={async () => {
    try { await navigator.clipboard.writeText(value); setDone(true); setTimeout(() => setDone(false), 1500) } catch { window.prompt('Copy this value', value) }
  }}>{done ? 'Copied' : label}</Button>
}

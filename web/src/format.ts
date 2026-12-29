import type { Quota } from './api'

const compact = new Intl.NumberFormat('en', { notation: 'compact', maximumFractionDigits: 1 })
export const count = (n: number) => (n < 10_000 ? Math.round(n).toLocaleString('en') : compact.format(n))
export const usd = (n: number) => (n > 0 && n < 0.01 ? '<$0.01' : `$${n.toFixed(2)}`)
export const ms = (n: number | null | undefined) => (n == null ? '–' : n < 1000 ? `${Math.round(n)} ms` : `${(n / 1000).toFixed(1)} s`)
export const amount = (metric: string, n: number) => (metric === 'usd' ? usd(n) : count(n))

export function until(iso: string) {
  const seconds = Math.max(0, (new Date(iso).getTime() - Date.now()) / 1000)
  if (seconds < 60) return `${Math.ceil(seconds)}s`
  if (seconds < 3600) return `${Math.round(seconds / 60)}m`
  if (seconds < 86400) return `${Math.floor(seconds / 3600)}h ${Math.round((seconds % 3600) / 60)}m`
  return `${Math.round(seconds / 86400)}d`
}

export const clock = (iso: string) => {
  const d = new Date(iso)
  return d.toLocaleString('en', d.toDateString() === new Date().toDateString() ? { hour: 'numeric', minute: '2-digit' } : { month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit' })
}

export const tightest = (quotas: Quota[]) => quotas
  .filter((q) => q.limit != null && q.limit > 0 && q.remaining != null && q.window !== 'minute')
  .sort((a, b) => a.remaining! / a.limit! - b.remaining! / b.limit!)[0]

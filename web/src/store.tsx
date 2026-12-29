import { createContext, useCallback, useContext, useEffect, useState, type ReactNode } from 'react'
import { api, ApiError, token, type State } from './api'
import { Button, Dialog, Skeleton } from './ui'

type Question = { title: string; body: string; action: string; work: () => Promise<unknown> }
type Store = { state: State; refresh: () => Promise<void>; notify: (text: string) => void; run: (work: () => Promise<string | void>) => Promise<void>; confirm: (q: Question) => void }
const Context = createContext<Store | null>(null)
export const useStore = () => useContext(Context)!

export function usePoll<T>(path: string, seconds: number) {
  const [result, setResult] = useState<{ path: string; data: T } | null>(null)
  const [error, setError] = useState('')
  const [version, setVersion] = useState(0)
  useEffect(() => {
    let live = true
    const load = () => api<T>(path).then((data) => { if (live) { setResult({ path, data }); setError('') } }, (e: Error) => { if (live) setError(e.message) })
    load()
    const timer = setInterval(() => { if (!document.hidden) load() }, seconds * 1000)
    return () => { live = false; clearInterval(timer) }
  }, [path, seconds, version])
  return { data: result?.path === path ? result.data : null, error, reload: () => setVersion((v) => v + 1) }
}

export function useSpotlight(id: string) {
  useEffect(() => {
    if (!id) return
    const target = document.getElementById(id)
    target?.scrollIntoView({block:'center',behavior:'instant'})
    target?.classList.add('bg-accent-wash')
    return () => target?.classList.remove('bg-accent-wash')
  }, [id])
}

export function useSection(page: string) {
  const read = () => { const [id, ...rest] = location.hash.slice(1).split('/'); return id === page ? decodeURIComponent(rest.join('/')) : '' }
  const [section, setSection] = useState(read)
  useEffect(() => {
    const change = () => setSection(read())
    addEventListener('hashchange', change)
    return () => removeEventListener('hashchange', change)
  })
  return [section, (id: string) => { location.hash = id ? `${page}/${encodeURIComponent(id)}` : page }] as const
}

export function StoreProvider({ children, onSignOut }: { children: ReactNode; onSignOut: () => void }) {
  const [state, setState] = useState<State | null>(null)
  const [offline, setOffline] = useState('')
  const [notice, setNotice] = useState('')
  const [question, setQuestion] = useState<Question | null>(null)

  const refresh = useCallback(async () => {
    try {
      setState(await api<State>('state'))
      setOffline('')
    } catch (e) {
      if (e instanceof ApiError && e.status === 401) { token.clear(); onSignOut() } else setOffline((e as Error).message)
    }
  }, [onSignOut])

  useEffect(() => {
    refresh()
    const timer = setInterval(() => { if (!document.hidden) refresh() }, 5000)
    return () => clearInterval(timer)
  }, [refresh])

  useEffect(() => {
    if (!notice) return
    const timer = setTimeout(() => setNotice(''), 6000)
    return () => clearTimeout(timer)
  }, [notice])

  const run = async (work: () => Promise<string | void>) => {
    try {
      const text = await work()
      if (text) setNotice(text)
      await refresh()
    } catch (e) { setNotice((e as Error).message) }
  }

  if (!state) return offline ? <p role="alert" className="p-10 text-bad">{offline}</p> : <div className="space-y-4 p-6"><Skeleton className="h-14" /><Skeleton className="h-28" /><Skeleton className="h-80" /></div>
  return (
    <Context value={{ state, refresh, notify: setNotice, run, confirm: setQuestion }}>
      {offline && <p role="alert" className="bg-bad-bg px-6 py-2 text-sm text-bad">{offline} Showing the last known state.</p>}
      {children}
      {question && <Dialog title={question.title} onClose={() => setQuestion(null)}>
        <p className="text-sm text-soft">{question.body}</p>
        <div className="mt-6 flex justify-end gap-2"><Button autoFocus onClick={() => setQuestion(null)}>Cancel</Button>
          <Button variant="destroy" onClick={() => { const { work } = question; setQuestion(null); run(async () => { await work() }) }}>{question.action}</Button></div>
      </Dialog>}
      <div aria-live="polite" className="fixed right-4 bottom-4 z-50 max-w-sm">
        {notice && <p className="rounded-md border border-edge bg-sunk px-4 py-3 text-sm shadow-xl">{notice}</p>}
      </div>
    </Context>
  )
}

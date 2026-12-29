import { Activity, FlaskConical, Gauge, KeyRound, LogOut, Menu, Moon, PlugZap, Route, SlidersHorizontal, Sun, TerminalSquare, X } from 'lucide-react'
import { useCallback, useEffect, useRef, useState, type MouseEvent } from 'react'
import { createRoot } from 'react-dom/client'
import { Search } from 'lucide-react'
import { Finder } from './Finder'
import './index.css'
import { api, token } from './api'
import { transition, usePill } from './motion'
import { Benchmarks } from './pages/Benchmarks'
import { Keys } from './pages/Keys'
import { Overview, providerState } from './pages/Overview'
import { Playground } from './pages/Playground'
import { Policy } from './pages/Policy'
import { Providers } from './pages/Providers'
import { Requests } from './pages/Requests'
import { Routes } from './pages/Routes'
import { StoreProvider, useStore } from './store'
import { Button, Field, Input } from './ui'

const groups = [
  { name: 'Monitor', items: [['overview', 'Overview', Gauge, Overview], ['requests', 'Requests', Activity, Requests]] },
  { name: 'Try models', items: [['playground', 'Playground', TerminalSquare, Playground], ['benchmarks', 'Benchmarks', FlaskConical, Benchmarks]] },
  { name: 'Configure', items: [['providers', 'Providers', PlugZap, Providers], ['routes', 'Routes', Route, Routes], ['keys', 'Client keys', KeyRound, Keys], ['policy', 'Policy', SlidersHorizontal, Policy]] },
] as const
const items = groups.flatMap((g) => [...g.items])
const current = () => { const id = location.hash.slice(1).split('/')[0]; return items.find((i) => i[0] === id) ?? items[0] }

const THEME = 'gateway-theme'
const stored = localStorage.getItem(THEME)
document.documentElement.dataset.theme = stored === 'light' ? 'light' : 'dark'

function ThemeButton() {
  const [theme, setTheme] = useState(document.documentElement.dataset.theme)
  const next = theme === 'light' ? 'dark' : 'light'
  const change = (e: MouseEvent<HTMLElement>) => {
    const { left, top, width, height } = e.currentTarget.getBoundingClientRect()
    const [x, y] = [left + width / 2, top + height / 2]
    localStorage.setItem(THEME, next)
    transition(() => { document.documentElement.dataset.theme = next; setTheme(next) }, 'theming')?.ready.then(() => {
      const reach = Math.hypot(Math.max(x, innerWidth - x), Math.max(y, innerHeight - y))
      document.documentElement.animate({ clipPath: [`circle(0 at ${x}px ${y}px)`, `circle(${reach}px at ${x}px ${y}px)`] }, { duration: 520, easing: 'ease-in-out', pseudoElement: '::view-transition-new(root)' })
    }).catch(() => {})
  }
  return <Button variant="quiet" className="!px-2" aria-label={`Switch to ${next} theme`} onClick={change}>
    {theme === 'light' ? <Moon aria-hidden className="size-4" /> : <Sun aria-hidden className="size-4" />}</Button>
}

const Brand = () => (
  <span className="flex items-center gap-2.5 text-lg font-semibold tracking-tight">
    <svg aria-hidden viewBox="0 0 32 32" className="size-8"><path fill="#734ae2" d="M0 21 16 12 32 21 16 30Z"/><path fill="#a084ff" d="M0 16 16 7 32 16 16 25Z"/><path fill="#d3c4ff" d="M0 11 16 2 32 11 16 20Z"/></svg>LLM Gateway
  </span>
)

function SignIn({ onDone }: { onDone: () => void }) {
  const [value, setValue] = useState('')
  const [error, setError] = useState('')
  return (
    <main className="grid min-h-dvh place-items-center p-6">
      <form className="rise w-full max-w-sm space-y-5 rounded-lg border border-line bg-panel p-6" onSubmit={async (e) => {
        e.preventDefault()
        token.set(value.trim())
        try { await api('state'); onDone() } catch (x) { token.clear(); setError((x as Error).message) }
      }}>
        <h1 className="text-lg"><Brand /></h1>
        <Field label="Admin token" hint="Set by ADMIN_TOKEN, or generated in data/admin-token on first start.">
          <Input type="password" autoFocus required autoComplete="current-password" value={value} onChange={(e) => setValue(e.target.value)} />
        </Field>
        {error && <p role="alert" className="text-sm text-bad">{error}</p>}
        <Button type="submit" variant="primary" className="w-full">Sign in</Button>
      </form>
    </main>
  )
}

function Shell({ onSignOut }: { onSignOut: () => void }) {
  const { state } = useStore()
  const [page, setPage] = useState(current)
  const [menu, setMenu] = useState(false)
  const [finding, setFinding] = useState(false)
  useEffect(() => {
    const find = (e: KeyboardEvent) => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k' && !document.querySelector('dialog[open]')) {
        e.preventDefault()
        setFinding(true)
      }
    }
    addEventListener('keydown', find)
    return () => removeEventListener('keydown', find)
  }, [])
  const shown = useRef<string>(page[0])
  const { box, pill } = usePill([page, menu])
  useEffect(() => {
    const change = () => {
      const update = () => { setPage(current()); setMenu(false) }
      if (shown.current === current()[0]) return update()
      shown.current = current()[0]
      transition(() => { update(); window.scrollTo({top:0,behavior:'instant'}) })
    }
    addEventListener('hashchange', change)
    return () => removeEventListener('hashchange', change)
  }, [])
  const Body = page[3]
  const live = state.providers.filter((p) => ['Healthy', 'Degraded', 'Unknown'].includes(providerState(p))).length
  return (
    <div className="lg:grid lg:min-h-dvh lg:grid-cols-[14.5rem_minmax(0,1fr)]">
      <aside className="sticky top-0 z-20 border-b border-line bg-panel lg:flex lg:h-dvh lg:flex-col lg:border-r lg:border-b-0">
        <div className="flex h-14 items-center justify-between px-5 lg:h-20"><Brand />
          <Button variant="quiet" className="!px-2 lg:hidden" aria-expanded={menu} aria-label="Menu" onClick={() => setMenu(!menu)}>{menu ? <X aria-hidden className="size-5" /> : <Menu aria-hidden className="size-5" />}</Button></div>
        <div className={`${menu ? 'block' : 'hidden'} max-h-[calc(100dvh-3.5rem)] overflow-y-auto px-3 pb-4 lg:flex lg:max-h-none lg:flex-1 lg:flex-col`}>
          <button onClick={() => setFinding(true)} className="mb-4 flex w-full items-center gap-2 rounded-xl border border-line bg-page px-3 py-2 text-sm text-soft hover:border-edge"><Search className="size-4"/>Quick find<kbd className="ml-auto text-xs">{navigator.platform.includes('Mac') ? '⌘ K' : 'Ctrl K'}</kbd></button>
          <nav ref={(el) => { box.current = el }} aria-label="Main" className="relative space-y-5 lg:mt-3">
            <span ref={pill} aria-hidden className="pill absolute !m-0 rounded-md bg-sunk" />
            {groups.map((g) => <div key={g.name}><p className="mb-1 px-2.5 text-[13px] text-soft">{g.name}</p>
              {g.items.map(([id, label, Icon]) => (
                <a key={id} href={`#${id}`} data-on={page[0] === id || undefined} aria-current={page[0] === id ? 'page' : undefined}
                  className={`relative flex min-h-9 items-center gap-2.5 rounded-md px-2.5 text-sm font-medium ${page[0] === id ? 'text-ink' : 'text-soft hover:text-ink'}`}>
                  <Icon aria-hidden className={`size-4 ${page[0] === id ? 'text-accent' : ''}`} strokeWidth={2} />{label}</a>
              ))}</div>)}
          </nav>
          <div className="mt-6 space-y-3 border-t border-line pt-4 text-sm lg:mt-auto">
            <dl className="space-y-2 rounded-xl border border-line bg-panel p-3 text-[13px]">
              <div className="flex justify-between"><dt className="text-soft">Providers up</dt><dd className="font-mono">{live}/{state.providers.length}</dd></div>
              <div className="flex justify-between"><dt className="text-soft">Paid models</dt><dd className={state.settings.freeOnly ? 'text-ok' : 'text-warn'}>{state.settings.freeOnly ? 'Blocked' : 'Allowed'}</dd></div>
              <div className="flex justify-between"><dt className="text-soft">Cache</dt><dd>{state.settings.cacheMode === 'off' ? 'Off' : `${state.cacheEntries} saved`}</dd></div>
            </dl>
            <div className="flex justify-between"><Button variant="quiet" className="!px-2.5" onClick={onSignOut}><LogOut aria-hidden className="size-4" />Sign out</Button><ThemeButton /></div>
          </div>
        </div>
      </aside>
      {finding && <Finder pages={items.map(([id,name]) => [id,name])} close={() => {setFinding(false); setMenu(false)}}/>}
      <main className="page mx-auto w-full max-w-[96rem] min-w-0 px-4 lg:px-7"><Body /></main>
    </div>
  )
}

function App() {
  const [signedIn, setSignedIn] = useState(!!token.get())
  const signOut = useCallback(() => { token.clear(); setSignedIn(false) }, [])
  return signedIn ? <StoreProvider onSignOut={signOut}><Shell onSignOut={signOut} /></StoreProvider> : <SignIn onDone={() => setSignedIn(true)} />
}

createRoot(document.getElementById('root')!).render(<App />)

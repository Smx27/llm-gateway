import { ArrowUpRight, Search } from 'lucide-react'
import { useEffect, useRef, useState } from 'react'
import { useStore } from './store'
import { Dialog, Input } from './ui'

export function Finder({ pages, close }: { pages: [string, string][]; close: () => void }) {
  const { state } = useStore()
  const [query, setQuery] = useState('')
  const [index, setIndex] = useState(0)
  const list = useRef<HTMLDivElement>(null)
  const search = useRef<HTMLInputElement>(null)
  useEffect(() => { search.current?.focus() }, [])
  const entries = [
    ...pages.map(([path, name]) => ({ path, name, kind: 'Page' })),
    ...state.providers.map(({config: p}) => ({path: `providers/${p.id}`, name: p.name, kind: 'Provider'})),
    ...state.aliases.map(({config: a}) => ({path: `routes/find/${encodeURIComponent(a.name)}`, name: a.name, kind: 'Route'})),
    ...state.providers.flatMap(p => p.models.map(({config: m}) => ({
      path: `providers/${p.config.id}/${m.id}`, name: m.model, kind: `${p.config.name} · Model`
    }))),
  ]
  const term = query.trim().toLowerCase()
  const matches = entries.filter(e => `${e.name} ${e.kind}`.toLowerCase().includes(term))
  useEffect(() => { list.current?.children[index]?.scrollIntoView({block:'nearest', behavior:'instant'}) }, [index, query])
  return <Dialog title="Quick find" wide onClose={close}>
    <div className="relative">
      <Search aria-hidden className="absolute top-3 left-3 size-4 text-soft"/>
      <Input ref={search} className="!pl-10" placeholder="Search pages, providers, models and routes" aria-label="Search gateway"
        role="combobox" aria-expanded aria-controls="results" aria-activedescendant={matches[index] ? `result-${index}` : undefined}
        value={query} onChange={e => { setQuery(e.target.value); setIndex(0) }}
        onKeyDown={e => {
          if (!matches.length || e.nativeEvent.isComposing) return
          if (e.key === 'Enter' && matches[index]) { location.hash = matches[index].path; close() }
          if (e.key === 'ArrowUp' || e.key === 'ArrowDown') {
            e.preventDefault()
            setIndex((index + (e.key === 'ArrowUp' ? -1 : 1) + matches.length) % matches.length)
          }
        }}/>
    </div>
    <div ref={list} role="listbox" aria-label="Search results" id="results" className="mt-3 max-h-[45dvh] overflow-y-auto">
      {matches.map(({path,name,kind},i) => <a key={path} role="option" id={`result-${i}`} aria-selected={i===index}
        tabIndex={-1} href={`#${path}`} onClick={close} onPointerMove={() => setIndex(i)}
        className="flex items-center gap-3 rounded-lg px-3 py-3 text-sm aria-selected:bg-accent-wash">
        <span className="min-w-0 flex-1 break-all">{name}</span><span className="max-w-[42%] truncate text-xs text-soft">{kind}</span><ArrowUpRight className="size-4 shrink-0 text-accent"/>
      </a>)}
    </div>
    {!matches.length && <p className="p-5 text-center text-soft">No matches. Try a shorter name.</p>}
    <p className="mt-3 text-xs text-soft">↑ ↓ Navigate · Enter to open · Esc to close</p>
  </Dialog>
}

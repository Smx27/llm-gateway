import { useEffect, useLayoutEffect, useRef, useState, type DependencyList, type PointerEvent, type ReactNode } from 'react'
import { flushSync } from 'react-dom'

const query = matchMedia('(prefers-reduced-motion: reduce)')
export const calm = () => query.matches

export function transition(update: () => void, kind = '') {
  if (calm() || !document.startViewTransition || document.hidden) { update(); return null }
  const root = document.documentElement
  if (kind) root.classList.add(kind)
  const run = document.startViewTransition(() => flushSync(update))
  run.finished.finally(() => { if (kind) root.classList.remove(kind) })
  return run
}

export function Ticker({ value, format }: { value: number; format: (n: number) => string }) {
  const [shown, setShown] = useState(() => (calm() ? value : 0))
  const at = useRef(shown)
  useEffect(() => {
    if (calm() || document.hidden) { at.current = value; setShown(value); return }
    const from = at.current
    const start = performance.now()
    let frame = 0
    const step = (now: number) => {
      const t = Math.min(1, Math.max(0, (now - start) / 900))
      at.current = t === 1 ? value : from + (value - from) * (1 - (1 - t) ** 4)
      setShown(at.current)
      if (t < 1) frame = requestAnimationFrame(step)
    }
    frame = requestAnimationFrame(step)
    return () => cancelAnimationFrame(frame)
  }, [value])
  return <><span aria-hidden>{format(shown)}</span><span className="sr-only">{format(value)}</span></>
}

export function usePill(deps: DependencyList) {
  const box = useRef<HTMLElement | null>(null)
  const pill = useRef<HTMLSpanElement>(null)
  useLayoutEffect(() => {
    const place = () => {
      const on = box.current?.querySelector<HTMLElement>('[data-on]')
      if (!on || !pill.current) return
      Object.assign(pill.current.style, { left: `${on.offsetLeft}px`, top: `${on.offsetTop}px`, width: `${on.offsetWidth}px`, height: `${on.offsetHeight}px` })
    }
    place()
    const watch = new ResizeObserver(place)
    if (box.current) { watch.observe(box.current); for (const child of box.current.children) watch.observe(child) }
    return () => watch.disconnect()
  }, deps)
  return { box, pill }
}

export function Glow({ children, className = '', index = 0 }: { children: ReactNode; className?: string; index?: number }) {
  const follow = (e: PointerEvent<HTMLElement>) => {
    const r = e.currentTarget.getBoundingClientRect()
    e.currentTarget.style.setProperty('--mx', `${e.clientX - r.left}px`)
    e.currentTarget.style.setProperty('--my', `${e.clientY - r.top}px`)
  }
  return <div onPointerMove={follow} style={{ animationDelay: `${index * 55}ms` }} className={`glow rise relative overflow-hidden rounded-lg border border-line bg-panel ${className}`}>{children}</div>
}

export function Spark({ values, color, className = 'h-12' }: { values: number[]; color: string; className?: string }) {
  if (values.length < 2) return <div className={className} />
  const max = Math.max(...values)
  const min = Math.min(...values)
  const spread = max - min || 1
  const y = (v: number) => (max === min ? 50 : 92 - (84 * (v - min)) / spread)
  const points = values.map((v, i) => `${((100 * i) / (values.length - 1)).toFixed(2)},${y(v).toFixed(2)}`)
  const path = points.reduce((d, point, i) => {
    if (!i) return `M${point}`
    const [x, y] = points[i - 1].split(',')
    const mid = (+x + parseFloat(point)) / 2
    return `${d} C${mid} ${y} ${mid} ${point.split(',')[1]} ${point}`
  }, '')
  const id = `spark-${color.replace(/\W/g, '')}`
  return (
    <div aria-hidden className={`relative ${className}`}>
      <svg viewBox="0 0 100 100" preserveAspectRatio="none" className="reveal absolute inset-0 size-full overflow-visible">
        <defs><linearGradient id={id} x1="0" y1="0" x2="0" y2="1"><stop offset="0" stopColor={color} stopOpacity="0.32" /><stop offset="1" stopColor={color} stopOpacity="0" /></linearGradient></defs>
        <path d={`${path} L100 100H0Z`} fill={`url(#${id})`} />
        <path d={path} fill="none" stroke={color} strokeWidth="2" strokeLinejoin="round" vectorEffect="non-scaling-stroke" />
      </svg>
      <span className="tip absolute size-2 -translate-1/2 rounded-full" style={{ left: '100%', top: `${y(values.at(-1)!)}%`, background: color }} />
    </div>
  )
}

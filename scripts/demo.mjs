import { DatabaseSync } from 'node:sqlite'
import { spawn } from 'node:child_process'
import { rmSync } from 'node:fs'
import { fileURLToPath } from 'node:url'

const root = fileURLToPath(new URL('..', import.meta.url))
const mock = 'http://127.0.0.1:5199'
const port = process.env.PORT ?? '8080'
const gateway = `http://127.0.0.1:${port}`
const admin = 'demo-admin'
const dataDir = `${root}.demo-data`
rmSync(dataDir, { recursive: true, force: true })

const start = (project, args, env = {}) => spawn('dotnet', ['run', '--no-launch-profile', '-c', 'Release', '--project', project, '--', ...args],
  { cwd: root, stdio: 'inherit', env: { ...process.env, ...env } })
const children = [start('tools/MockUpstream', [mock])]
const stop = () => { children.forEach((c) => c.kill()); process.exit() }
process.on('SIGINT', stop)
process.on('SIGTERM', stop)

const sleep = (ms) => new Promise((r) => setTimeout(r, ms))
const waitFor = async (url) => { for (let i = 0; i < 240; i++) { try { if ((await fetch(url)).ok) return } catch {} await sleep(500) } throw new Error(`${url} did not start`) }
await waitFor(`${mock}/groq/models`)
children.push(start('src/Gateway', [], { DataDir: dataDir, ADMIN_TOKEN: admin, MASTER_KEY: 'demo', ASPNETCORE_URLS: `http://0.0.0.0:${port}` }))
await waitFor(`${gateway}/healthz`)

const call = async (path, method = 'GET', body) => {
  const r = await fetch(`${gateway}/admin/api/${path}`, { method, headers: { Authorization: `Bearer ${admin}`, 'Content-Type': 'application/json' }, body: body && JSON.stringify(body) })
  if (!r.ok) throw new Error(`${path}: ${r.status} ${await r.text()}`)
  return r.status === 204 ? null : r.json()
}
const { providers } = await call('state')
for (const { config: p, models } of providers) {
  await call(`providers/${p.id}`, 'PUT', { ...p, name: `${p.name} (mock)`, baseUrl: `${mock}/${p.id}` })
  await call(`providers/${p.id}/key`, 'PUT', { apiKey: `mock-key-${p.id}` })
  for (const { config: m } of models) if (p.id === 'gemini' && m.isFree) await call(`models/${m.id}`, 'PUT', { ...m, limits: [{ metric: 'requests', window: 'day', limit: 250 }] })
  for (const { config: m } of models) if (m.model === 'gemini-embedding-001') var embedder = m.id
}
const { settings } = await call('state')
await call('settings', 'PUT', { ...settings, cacheMode: 'semantic', embeddingModelId: embedder, semanticThreshold: 0.9, secretAction: 'mask', personalDataAction: 'mask', captureMode: 'all' })
const prompts = ['Refactor this TypeScript function and fix the bug in the retry loop', 'Implement a unit test for the date parser in Python', 'Why does this SQL query throw an exception', 'Summarize the key points of the release notes',
  'Extract every invoice number into JSON', 'Solve this logic puzzle step by step', 'Suggest a name for a small bakery', 'Draft a short reply to asha@example.com about the meeting', 'Good morning, what should I cook tonight', 'Recap this meeting in two lines']
const key = async (name, extra = {}) => ({ name, token: (await call('keys', 'POST', { name, enabled: true, allowPaid: false, allowedModels: [], allowedProviders: [], limits: [], ...extra })).token })
const clients = [
  [await key('opencode'), ['coding', 'smart', 'auto']],
  [await key('personal-projects', { limits: [{ metric: 'requests', window: 'day', limit: 500 }] }), ['balanced', 'free-reasoning', 'gemini']],
  [await key('mobile-agent', { allowedModels: ['free-fast', 'gpt-4o-mini'], limits: [{ metric: 'tokens', window: 'day', limit: 200000 }] }), ['free-fast', 'gpt-4o-mini']],
]
const past = clients.flatMap(([client, routes], i) => routes.map((route) => ({ client: client.name, keyId: i + 1, route })))
function backfill() {
  const served = [['gemini', 'gemini-helium', 5], ['groq', 'openai/gpt-oss-120b', 4], ['nvidia', 'nvidia/nemotron-3-ultra-550b-a55b', 3], ['openrouter', 'z-ai/glm-5.3:free', 1]].flatMap(([p, m, n]) => Array(n).fill([p, m]))
  const db = new DatabaseSync(`${dataDir}/gateway.db`, { timeout: 10000 })
  const row = db.prepare(`INSERT INTO Requests (Id, Time, KeyId, KeyName, RequestedModel, ProviderId, Model, Stream, IsFree, Status, Error, InputTokens, OutputTokens, TokensEstimated, CostUsd, SavedUsd, LatencyMs, TtftMs, AttemptCount, Attempts, Category, Cache, Redactions, Captured)
    VALUES (?, ?, ?, ?, ?, ?, ?, 1, 1, ?, ?, ?, ?, 0, 0, ?, ?, ?, ?, ?, ?, ?, 0, 0)`)
  const hour = 3600000
  db.exec('BEGIN')
  for (let h = 62 * 24; h > 0; h--) {
    const at = Date.now() - h * hour
    const local = new Date(at)
    const busy = 0.25 + Math.max(0, Math.sin(((local.getHours() - 7) / 16) * Math.PI))
    const total = Math.round((h < 4 ? 26 : 44) * busy * (1.25 - h / 3000) * (local.getDay() % 6 ? 1 : 0.6) * (0.7 + Math.random() * 0.6))
    for (let i = 0; i < total; i++) {
      const { client, keyId, route } = pick(past)
      const [provider, model] = pick(served)
      const cache = Math.random() < 0.12 + 0.1 * (1 - h / 1500) ? pick(['exact', 'exact', 'semantic']) : null
      const failed = !cache && Math.random() < 0.02
      const retried = !cache && !failed && Math.random() < 0.05
      const latency = cache ? 2 : Math.round(350 + Math.random() * 900 + h / 5)
      const [input, output] = cache || failed ? [0, 0] : [200 + Math.random() * 3000, 80 + Math.random() * 900].map(Math.round)
      const attempts = cache ? [] : [...(retried ? [{ provider: 'openrouter', model: 'z-ai/glm-5.3:free', outcome: 'ServerError', status: 503, detail: 'Upstream busy', ms: 120 }] : []),
        { provider, model, outcome: failed ? 'ServerError' : 'ok', status: failed ? 503 : 200, detail: failed ? 'Upstream busy' : null, ms: latency }]
      row.run(`history-${h}-${i}`, at + Math.floor(Math.random() * hour), keyId, client, route, cache ? null : provider, cache ? null : model, failed ? 502 : 200, failed ? 'upstream_failed' : null, input, output,
        (input * 0.3 + output * 1.2) / 1e6, latency, cache ? null : Math.round(latency * 0.4), attempts.length, JSON.stringify(attempts), pick(['coding', 'coding', 'coding', 'summarization', 'chat', 'reasoning', 'extraction']), cache)
    }
  }
  db.exec('COMMIT')
  db.close()
}
const pick = (list) => list[Math.floor(Math.random() * list.length)]
const send = async () => {
  const ready = clients.filter(([c]) => !(c.restUntil > Date.now()))
  if (ready.length === 0) return
  const [client, models] = pick(ready)
  try {
    const r = await fetch(`${gateway}/v1/chat/completions`, { method: 'POST', headers: { Authorization: `Bearer ${client.token}`, 'Content-Type': 'application/json' },
      body: JSON.stringify({ model: pick(models), stream: Math.random() < 0.7, messages: [{ role: 'user', content: Math.random() < 0.45 ? pick(prompts.slice(0, 4)) : `${pick(prompts)}. Item ${Math.floor(Math.random() * 9000)}. ${'More detail follows here. '.repeat(Math.floor(Math.random() * 60))}` }] }) })
    await r.text()
    if (r.status === 429) client.restUntil = Date.now() + 1800000
  } catch {}
}
backfill()
const mode = (provider, value) => fetch(`${mock}/control/${provider}/${value}`, { method: 'POST' })
for (let i = 0; i < 24; i++) await Promise.all([send(), send(), send()])
await mode('gemini', 'server-error')
for (let i = 0; i < 4; i++) await Promise.all([send(), send()])
await mode('gemini', 'ok')
await mode('nvidia', 'rate-limited')
for (let i = 0; i < 6; i++) await Promise.all([send(), send()])
await mode('nvidia', 'ok')
const chosen = (await call('state')).providers.flatMap((p) => p.models.map((m) => m.config)).filter((m) => m.isFree && !m.embedding && ['gemini-helium', 'openai/gpt-oss-120b', 'nvidia/nemotron-3-ultra-550b-a55b', 'z-ai/glm-5.3:free'].includes(m.model))
await call('benchmarks', 'POST', { models: chosen.map((m) => m.id) })
console.log(`\nDemo dashboard: ${gateway}  admin token: ${admin}\n`)
for (;;) {
  await sleep(1500 + Math.random() * 6000)
  const fault = Math.random() < 0.06 ? pick(['gemini', 'groq']) : null
  if (fault) await mode(fault, 'server-error')
  await send()
  if (fault) await mode(fault, 'ok')
}

import { test, beforeEach, after } from 'node:test'
import assert from 'node:assert/strict'
import { mkdtemp, readFile, rm, writeFile } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { resolve } from 'node:path'
import { pathToFileURL } from 'node:url'
import { createRequire } from 'node:module'
import ts from 'typescript'

// Jalankan sumber TypeScript asli tanpa bundler browser atau database sungguhan.
const require = createRequire(import.meta.url)
const vueUrl = pathToFileURL(require.resolve('vue/dist/vue.runtime.esm-bundler.js')).href
const temp = await mkdtemp(resolve(tmpdir(), 'agv-ui-test-'))
for (const name of ['observability', 'api']) {
  const source = await readFile(new URL(`../src/services/${name}.ts`, import.meta.url), 'utf8')
  const output = ts.transpileModule(source, { compilerOptions: { module: ts.ModuleKind.ES2022, target: ts.ScriptTarget.ES2022 } }).outputText
    .replace("from 'vue'", `from '${vueUrl}'`).replace("from './observability'", "from './observability.mjs'")
  await writeFile(resolve(temp, `${name}.mjs`), output)
}
const memory = new Map()
globalThis.localStorage = { getItem: key => memory.get(key) ?? null, setItem: (key,value) => memory.set(key,value), removeItem: key => memory.delete(key) }
globalThis.window = { location: { protocol: 'http:', host: 'agv.test' } }
class TestSocket {
  static OPEN = 1
  static CONNECTING = 0
  static instances = []
  readyState = 0
  constructor(url) { this.url = url; TestSocket.instances.push(this) }
  close() { this.readyState = 3; this.onclose?.() }
  open() { this.readyState = 1; this.onopen?.() }
  message(type,data) { this.onmessage?.({ data: JSON.stringify({ type, data }) }) }
}
globalThis.WebSocket = TestSocket
const obs = await import(pathToFileURL(resolve(temp,'observability.mjs')).href)
const api = await import(pathToFileURL(resolve(temp,'api.mjs')).href)
const { appStore } = api
beforeEach(() => {
  obs.clearAgvLogs('real'); obs.clearAgvLogs('sim')
  obs.observability.samples.real.splice(0); obs.observability.samples.sim.splice(0)
  appStore.source = 'real'; appStore.token = 'isolated-test-token'; appStore.agv.state = 'UNKNOWN'; appStore.agv.ready = false
})
after(async () => { await rm(temp, { recursive:true, force:true }) })

test('Pesan simulator tidak masuk console dan grafik AGV nyata', () => {
  obs.recordAgvEnvelope('event', { source:'sim', event:'rfid_read', data:{node:'E'} }, 'real')
  obs.recordAgvEnvelope('telemetry', { source:'sim', vel:{v_mms:120} }, 'real')
  assert.equal(obs.observability.logs.real.length,0)
  assert.equal(obs.observability.samples.real.length,0)
})
test('Alarm kritis dan penolakan perintah dipetakan ke ERROR', () => {
  obs.recordAgvEnvelope('alarm', { source:'real', code:'BUMPER', severity:'CRITICAL', data:{side:'LEFT'} }, 'real')
  obs.recordAgvEnvelope('cmd_ack', { source:'real', cmd_id:'C-1', result:'rejected', reason:'NOT_READY' }, 'real')
  assert.deepEqual(obs.observability.logs.real.map(entry=>entry.level), ['ERROR','ERROR'])
  assert.match(obs.observability.logs.real[0].message,/LEFT/)
  assert.match(obs.observability.logs.real[1].message,/NOT_READY/)
})
test('Buffer membuang pesan tertua pada batas 1000 per sumber', () => {
  for(let i=0;i<1005;i++) obs.appendAgvLog('sim','event','INFO',String(i))
  assert.equal(obs.observability.logs.sim.length,1000)
  assert.equal(obs.observability.logs.sim[0].message,'5')
  assert.equal(obs.observability.logs.real.length,0)
})
test('Karakter kontrol AGV tidak menjadi escape terminal', () => {
  const text = obs.cleanLogText('\x1b[2Jhello\r\n\x00world\x1b[31m')
  assert.equal(/[\x00-\x1f\x7f-\x9f]/.test(text),false)
  assert.match(text,/hello.*world/)
  assert.equal(obs.cleanLogText('x'.repeat(20000)).length,12000)
})
test('Grafik menyimpan nilai null sebagai belum terukur dan dibatasi 180 sampel', () => {
  for(let i=0;i<190;i++) obs.recordAgvEnvelope('telemetry',{source:'real',ts:i,vel:{v_mms:i===189?null:i}},'real')
  assert.equal(obs.observability.samples.real.length,180)
  assert.equal(obs.observability.samples.real[0].speed,10)
  assert.equal(obs.observability.samples.real[179].speed,null)
})
test('Socket lama tidak dapat menyuntikkan snapshot setelah ganti koneksi', () => {
  api.connectRealtimeWebSocket()
  const old = TestSocket.instances.at(-1); old.open()
  api.reconnectRealtimeWebSocket()
  const current = TestSocket.instances.at(-1); current.open()
  old.message('status',{source:'real',state:'MOVING'})
  assert.equal(appStore.agv.state,'UNKNOWN')
  current.message('status',{source:'real',state:'IDLE'})
  assert.equal(appStore.agv.state,'IDLE')
})
test('Respons pending tidak mengubah state AGV; deadman nol tetap dikirim ke sumber asal', async () => {
  let requestedUrl
  globalThis.fetch = async url => { requestedUrl=url; return {ok:true,json:async()=>({status:'pending'})} }
  appStore.source='sim'
  await api.sendAgvCommand('manual_vel',{v_mms:0,w_mrads:0},'real')
  assert.match(requestedUrl,/source=real/)
  assert.equal(appStore.agv.state,'UNKNOWN')
  assert.equal(appStore.agv.ready,false)
  assert.equal(obs.observability.logs.real[0].channel,'command')
  assert.equal(obs.observability.logs.sim.length,0)
})
test('Fetch sumber lama yang terlambat tidak menimpa sumber baru', async () => {
  let release
  const gate = new Promise(resolve => {release=resolve})
  globalThis.fetch = async url => { await gate; return {ok:true,json:async()=> url.startsWith('/api/agv/1') ? {state:'MOVING',source:'real'} : []} }
  const request = api.fetchAllInitialData()
  appStore.source='sim'
  release()
  await request
  assert.equal(appStore.agv.state,'UNKNOWN')
})

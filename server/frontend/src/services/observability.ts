import { reactive } from 'vue'
import type { DataSource } from '../types/agv'

export type LogLevel = 'DEBUG' | 'INFO' | 'WARN' | 'ERROR'
export interface AgvLogEntry {
  id: number
  ts: number
  source: DataSource
  channel: string
  origin: string
  level: LogLevel
  message: string
  payload?: unknown
}
export interface TelemetrySample { ts: number; speed: number | null; battery: number | null; current: number | null }
export const MAX_LOG_ENTRIES = 1000
export const observability = reactive({
  logs: { real: [] as AgvLogEntry[], sim: [] as AgvLogEntry[] },
  samples: { real: [] as TelemetrySample[], sim: [] as TelemetrySample[] },
})
let nextLogId = 0
const lastTelemetryLog: Record<DataSource, number> = { real: 0, sim: 0 }

// Hapus karakter kontrol agar payload AGV tidak menjadi perintah terminal.
export function cleanLogText(value: unknown): string {
  return String(value ?? '').replace(/\x1b\[[0-?]*[ -/]*[@-~]/g, '').replace(/[\x00-\x1f\x7f-\x9f]/g, ' ').slice(0, 12000)
}
export function appendAgvLog(source: DataSource, channel: string, level: LogLevel, message: string, origin = 'AGV', ts = Date.now(), payload?: unknown) {
  const entries = observability.logs[source]
  entries.push({ id: ++nextLogId, ts: Number.isFinite(ts) ? ts : Date.now(), source, channel, level, origin: cleanLogText(origin), message: cleanLogText(message), payload })
  if (entries.length > MAX_LOG_ENTRIES) entries.splice(0, entries.length - MAX_LOG_ENTRIES)
}
export function clearAgvLogs(source: DataSource) { observability.logs[source].splice(0) }
function finite(value: unknown): number | null { return typeof value === 'number' && Number.isFinite(value) ? value : null }

export function recordAgvEnvelope(type: string, data: Record<string, any>, selectedSource: DataSource) {
  const source: DataSource = data.source === 'sim' ? 'sim' : data.source === 'real' ? 'real' : selectedSource
  if (source !== selectedSource) return
  const ts = finite(data.ts) ?? Date.now()
  const origin = String(data.origin || data.src || (type === 'cmd_ack' ? 'AGV' : 'HP'))
  if (type === 'telemetry') {
    const samples = observability.samples[source]
    samples.push({ ts, speed: finite(data.vel?.v_mms), battery: finite(data.battery?.v), current: finite(data.battery?.i_a) })
    if (samples.length > 180) samples.splice(0, samples.length - 180)
    // Ringkasan console dibatasi 1 Hz; grafik tetap mengikuti telemetri yang diterima.
    const receivedAt = Date.now()
    if (receivedAt - lastTelemetryLog[source] < 1000) return
    lastTelemetryLog[source] = receivedAt
    appendAgvLog(source, type, 'DEBUG', `state=${data.state ?? '—'}  v=${data.vel?.v_mms ?? '—'} mm/s  VBAT=${data.battery?.v ?? '—'} V  node=${data.pose?.node ?? '—'}`, origin, ts, data)
    return
  }
  if (type === 'snapshot') {
    appendAgvLog(source, 'snapshot', 'INFO', `Snapshot diterima · state=${data.agv?.state ?? 'UNKNOWN'} · peta v${data.agv?.map_version ?? '—'}`, 'SERVER', ts)
  } else if (type === 'alarm') {
    const level = data.severity === 'CRITICAL' ? 'ERROR' : data.severity === 'WARNING' ? 'WARN' : 'INFO'
    appendAgvLog(source, type, level, `${data.code ?? 'ALARM'} · ${data.active === false ? 'selesai' : 'aktif'}${data.data?.side ? ` · sisi ${data.data.side}` : ''}`, origin, ts, data)
  } else if (type === 'event') {
    appendAgvLog(source, type, 'INFO', `${data.event ?? 'event'}  ${JSON.stringify(data.data ?? {})}`, origin, ts, data)
  } else if (type === 'cmd_ack') {
    appendAgvLog(source, type, ['rejected', 'failed', 'error'].includes(data.result) ? 'ERROR' : 'INFO', `${data.cmd_id ?? 'command'} · ${data.result ?? 'ack'}${data.reason ? ` · ${data.reason}` : ''}`, origin, ts, data)
  } else if (['status', 'conn', 'supervisor'].includes(type)) {
    appendAgvLog(source, type, 'INFO', type === 'conn' ? `${data.endpoint ?? 'perangkat'} ${data.status ?? ''}` : `state=${data.state ?? '—'} · mode=${data.mode ?? '—'} · ready=${data.ready ?? '—'}`, origin, ts, data)
  } else if (['mission', 'work_order', 'unit'].includes(type)) {
    appendAgvLog(source, type, 'INFO', `${data.mission_id ?? data.wo_id ?? data.unit_id ?? type} · ${data.status ?? 'diperbarui'}`, 'MES', ts, data)
  } else if (type === 'log') {
    const rawLevel = String(data.level || 'INFO').toUpperCase()
    const level: LogLevel = rawLevel === 'WARNING' ? 'WARN' : ['DEBUG', 'INFO', 'WARN', 'ERROR'].includes(rawLevel) ? rawLevel as LogLevel : 'INFO'
    appendAgvLog(source, type, level, data.message || data.msg || '', origin, ts, data)
  }
}

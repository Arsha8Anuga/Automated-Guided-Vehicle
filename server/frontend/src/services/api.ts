import { reactive } from 'vue'
import { appendAgvLog, recordAgvEnvelope } from './observability'
import type {
  ActiveMapDoc,
  AGVSnapshot,
  AlarmItem,
  DataSource,
  KpiMetrics,
  MapEdge,
  MissionItem,
  ParamItem,
  UserRole,
  WorkOrder,
} from '../types/agv'

const DEFAULT_MAP_V1: ActiveMapDoc = {
  map_version: 1,
  sha256: 'canonical-map-v1',
  state: 'ACTIVE',
  map: {
    map_version: 1,
    units: 'cm',
    origin: 'kiri-bawah',
    nodes: [
      { id: 'A', x: 40, y: 40, type: 'station', role: 'gudang_bahan', rfid_uid: '04A10001' },
      { id: 'B', x: 140, y: 40, type: 'tee', role: null, rfid_uid: '04A10002' },
      { id: 'C', x: 240, y: 40, type: 'station', role: 'proses_1', rfid_uid: '04A10003' },
      { id: 'D', x: 40, y: 140, type: 'tee', role: null, rfid_uid: '04A10004' },
      { id: 'E', x: 140, y: 140, type: 'cross', role: null, rfid_uid: '04A10005' },
      { id: 'F', x: 240, y: 140, type: 'tee', role: null, rfid_uid: '04A10006' },
      { id: 'G', x: 40, y: 240, type: 'station', role: 'proses_2', rfid_uid: '04A10007' },
      { id: 'H', x: 140, y: 240, type: 'tee', role: null, rfid_uid: '04A10008' },
      { id: 'I', x: 240, y: 240, type: 'station', role: 'gudang_jadi', rfid_uid: '04A10009' },
    ],
    edges: [
      { id: 'A-B', a: 'A', b: 'B', length_cm: 100, heading_deg: 0 },
      { id: 'B-C', a: 'B', b: 'C', length_cm: 100, heading_deg: 0 },
      { id: 'D-E', a: 'D', b: 'E', length_cm: 100, heading_deg: 0 },
      { id: 'E-F', a: 'E', b: 'F', length_cm: 100, heading_deg: 0 },
      { id: 'G-H', a: 'G', b: 'H', length_cm: 100, heading_deg: 0 },
      { id: 'H-I', a: 'H', b: 'I', length_cm: 100, heading_deg: 0 },
      { id: 'A-D', a: 'A', b: 'D', length_cm: 100, heading_deg: 90 },
      { id: 'D-G', a: 'D', b: 'G', length_cm: 100, heading_deg: 90 },
      { id: 'B-E', a: 'B', b: 'E', length_cm: 100, heading_deg: 90 },
      { id: 'E-H', a: 'E', b: 'H', length_cm: 100, heading_deg: 90 },
      { id: 'C-F', a: 'C', b: 'F', length_cm: 100, heading_deg: 90 },
      { id: 'F-I', a: 'F', b: 'I', length_cm: 100, heading_deg: 90 },
    ],
  },
}

// Snapshot awal sebelum ada data dari server/AGV: offline & UNKNOWN (bukan AGV IDLE dengan baterai 95 %)
function makeOfflineAgv(source: DataSource = 'real'): AGVSnapshot {
  return {
    agv_id: 1,
    source,
    state: 'UNKNOWN',
    substate: null,
    stm_state: null,
    esp_state: null,
    mode: 'UNKNOWN',
    ready: false,
    pose_valid: false,
    map_version: null,
    mission_id: null,
    step: null,
    pose: {
      node: null,
      facing_edge: null,
      edge: null,
      s_cm: null,
      x_cm: null,
      y_cm: null,
      theta_deg: null,
    },
    vel: { v_mms: null, w_mrads: null },
    battery: { soc: null, v: null, i_a: null, level: null },
    power: null,
    payload: { present: false, weight_g: null, stable: null },
    temp_c: { driver: null, battery: null },
    route: [],
    semi_auto_queue: [],
    active_alarms: [],
    conn: { hp: 'offline', esp: 'offline' },
    supervisor: {
      esp_state: null,
      hp_alive: false,
      stm_alive: false,
      safe_ok: false,
      v_baterai: null,
    },
    fw: { stm: null, esp: null, hp: null },
    rssi_dbm: null,
    ts: null,
  }
}

// KPI awal: belum ada data (null), bukan 100 %
function makeEmptyKpi(source: DataSource = 'real'): KpiMetrics {
  return {
    source,
    from_ts: Date.now() - 3600000,
    to_ts: Date.now(),
    period_s: 3600,
    ct_m_s: 0,
    cycle_time_s: 0,
    total_cycle_time_s: 0,
    lt_u_s: 0,
    lead_time_s: 0,
    q_m_s: 0,
    queue_time_s: 0,
    r_p_unit_per_hour: 0,
    production_rate_uph: 0,
    utilization: null,
    u: null,
    availability: null,
    a: null,
    performance: null,
    p: null,
    quality: null,
    q: null,
    oee: null,
    counts: {
      missions_completed: 0,
      missions_failed: 0,
      missions_without_incident: 0,
      units_completed: 0,
    },
    t_available_s: 0,
    t_downtime_s: 0,
  }
}

const storedSource: DataSource = localStorage.getItem('agv_data_source') === 'sim' ? 'sim' : 'real'

export const appStore = reactive({
  // Autentikasi JWT
  token: localStorage.getItem('agv_jwt_token') || '',
  username: localStorage.getItem('agv_username') || '',
  role: (localStorage.getItem('agv_role') as UserRole) || 'operator',
  showLoginModal: false,

  // Sumber data yang sedang dilihat: 'real' (AGV nyata) atau 'sim' (simulator Unity)
  source: storedSource as DataSource,

  // Status WebSocket (/ws)
  wsConnected: false,
  lastWsMessageTs: 0,

  // State SCADA & MES
  agv: makeOfflineAgv(storedSource) as AGVSnapshot,
  activeMap: { ...DEFAULT_MAP_V1 } as ActiveMapDoc,
  mapSync: {
    synced: false,
    backend_map_version: 1,
    server_map_version: 1,
    agv_map_version: null as number | null,
    sha256: 'canonical-map-v1',
  },
  edges: [...DEFAULT_MAP_V1.map.edges] as MapEdge[],
  activeAlarms: [] as AlarmItem[],
  alarmHistory: [] as AlarmItem[],
  params: [] as ParamItem[],
  workOrders: [] as WorkOrder[],
  missions: [] as MissionItem[],
  kpi: makeEmptyKpi(storedSource) as KpiMetrics,

  // Mode Auto-Station (3s)
  autoStationMode: false,
  autoStationLoading: false,

  recentlyDiscoveredNodes: {} as Record<string, number>,
  recentlyDiscoveredEdges: {} as Record<string, number>,

  // Notifikasi UI singkat
  toastMessage: '',
  toastType: 'info' as 'info' | 'success' | 'error',
})

let toastTimeout: ReturnType<typeof setTimeout> | null = null
export function showToast(message: string, type: 'info' | 'success' | 'error' = 'info') {
  appStore.toastMessage = message
  appStore.toastType = type
  if (toastTimeout) clearTimeout(toastTimeout)
  toastTimeout = setTimeout(() => {
    appStore.toastMessage = ''
  }, 3800)
}

// ============================================================================
// HTTP REST Client dengan Header JWT
// ============================================================================

// Menambahkan `?source=real|sim` sesuai sumber data yang sedang dilihat
function withSource(path: string, source: DataSource = appStore.source): string {
  return `${path}${path.includes('?') ? '&' : '?'}source=${source}`
}

export async function apiRequest<T>(path: string, options: RequestInit = {}): Promise<T> {
  const headers = new Headers(options.headers || {})
  if (!headers.has('Content-Type') && options.body) {
    headers.set('Content-Type', 'application/json')
  }
  if (appStore.token) {
    headers.set('Authorization', `Bearer ${appStore.token}`)
  }

  const response = await fetch(path, {
    ...options,
    headers,
  })

  if (!response.ok) {
    let errText = `HTTP ${response.status}`
    try {
      const errJson = await response.json()
      errText = errJson.detail || errJson.message || errText
    } catch {
      // Abaikan parse error
    }
    throw new Error(errText)
  }

  return (await response.json()) as T
}

export async function loginUser(username: string, password: string) {
  const res = await apiRequest<{
    access_token: string
    username: string
    role: UserRole
  }>('/api/auth/login', {
    method: 'POST',
    body: JSON.stringify({ username, password }),
  })

  appStore.token = res.access_token
  appStore.username = res.username
  appStore.role = res.role
  localStorage.setItem('agv_jwt_token', res.access_token)
  localStorage.setItem('agv_username', res.username)
  localStorage.setItem('agv_role', res.role)
  appStore.showLoginModal = false
  showToast(`Login berhasil sebagai ${res.username} (${res.role.toUpperCase()})`, 'success')

  // WebSocket /ws mewajibkan token: sambung ulang dengan token baru
  reconnectRealtimeWebSocket()
  await fetchAllInitialData()
  return res
}

export function logoutUser() {
  appStore.token = ''
  appStore.username = ''
  localStorage.removeItem('agv_jwt_token')
  localStorage.removeItem('agv_username')
  localStorage.removeItem('agv_role')
  appStore.showLoginModal = true
  reconnectRealtimeWebSocket()
}

// Ganti sumber data yang dilihat (AGV nyata <-> simulator). Data dua sumber tidak pernah digabung:
// state lama dikosongkan dulu, lalu diisi ulang dari server untuk sumber yang baru.
export async function setDataSource(source: DataSource) {
  if (appStore.source === source) return
  appStore.source = source
  localStorage.setItem('agv_data_source', source)
  appStore.agv = makeOfflineAgv(source)
  appStore.kpi = makeEmptyKpi(source)
  appStore.activeAlarms = []
  appStore.alarmHistory = []
  appStore.workOrders = []
  appStore.missions = []
  reconnectRealtimeWebSocket()
  await fetchAllInitialData()
}

export async function ensureAuthenticatedDefault() {
  if (!appStore.token) {
    try {
      await loginUser('operator1', 'operator123')
      return
    } catch {
      appStore.showLoginModal = true
      return
    }
  }
  try {
    await fetchAllInitialData()
  } catch {
    try {
      await loginUser('operator1', 'operator123')
    } catch {
      appStore.showLoginModal = true
    }
  }
}

export async function fetchAllInitialData() {
  if (!appStore.token) return
  const requestSource = appStore.source
  try {
    const [agv, edges, activeAlarms, allAlarms, mapDoc, mapSync, params, wos, missions, kpi, autoStation] =
      await Promise.all([
        apiRequest<AGVSnapshot>(withSource('/api/agv/1')),
        apiRequest<MapEdge[]>('/api/edges'),
        apiRequest<AlarmItem[]>(withSource('/api/alarms?active=true')),
        apiRequest<AlarmItem[]>(withSource('/api/alarms')),
        apiRequest<ActiveMapDoc>('/api/map'),
        apiRequest<{
          synced: boolean
          backend_map_version?: number
          server_map_version: number
          agv_map_version: number | null
          sha256: string
        }>(withSource('/api/map/sync-status')),
        apiRequest<ParamItem[]>('/api/params'),
        apiRequest<WorkOrder[]>(withSource('/api/mes/work-orders')),
        apiRequest<MissionItem[]>(withSource('/api/mes/missions')),
        apiRequest<KpiMetrics>(withSource('/api/mes/kpi')),
        apiRequest<{ enabled: boolean; delay_s?: number }>('/api/mes/auto-station'),
      ])

    if (requestSource !== appStore.source) return
    if (agv) appStore.agv = agv
    if (edges && edges.length > 0) appStore.edges = edges
    if (activeAlarms) appStore.activeAlarms = activeAlarms
    if (allAlarms) appStore.alarmHistory = allAlarms
    if (mapDoc && mapDoc.map) appStore.activeMap = mapDoc
    if (mapSync) {
      appStore.mapSync = {
        ...mapSync,
        backend_map_version: mapSync.backend_map_version ?? mapSync.server_map_version ?? 1,
        server_map_version: mapSync.server_map_version ?? mapSync.backend_map_version ?? 1,
      }
    }
    if (params) appStore.params = params
    if (wos) appStore.workOrders = wos
    if (missions) appStore.missions = missions
    if (kpi) appStore.kpi = kpi
    if (autoStation && typeof autoStation.enabled === 'boolean') {
      appStore.autoStationMode = autoStation.enabled
    }
  } catch (err) {
    // Jika gagal ambil sebagian data, biarkan snapshot WS mengisi
    console.warn('[API] Sebagian fetch awal gagal:', err)
  }
}

export async function refreshMesData() {
  if (!appStore.token) return
  const requestSource = appStore.source
  try {
    const [wos, missions, kpi] = await Promise.all([
      apiRequest<WorkOrder[]>(withSource('/api/mes/work-orders')),
      apiRequest<MissionItem[]>(withSource('/api/mes/missions')),
      apiRequest<KpiMetrics>(withSource('/api/mes/kpi')),
    ])
    if (requestSource !== appStore.source) return
    appStore.workOrders = wos
    appStore.missions = missions
    appStore.kpi = kpi
  } catch {
    // Abaikan
  }
}

export async function refreshAlarmsData() {
  if (!appStore.token) return
  const requestSource = appStore.source
  try {
    const [activeAlarms, allAlarms] = await Promise.all([
      apiRequest<AlarmItem[]>(withSource('/api/alarms?active=true')),
      apiRequest<AlarmItem[]>(withSource('/api/alarms')),
    ])
    if (requestSource !== appStore.source) return
    appStore.activeAlarms = activeAlarms
    appStore.alarmHistory = allAlarms
  } catch {
    // Abaikan
  }
}

// ============================================================================
// Aksi SCADA & MES via REST API
// ============================================================================

export async function sendAgvCommand(type: string, args: Record<string, unknown> = {}, source: DataSource = appStore.source) {
  const cmdId = `C-${Date.now().toString(36).toUpperCase()}-${Math.random().toString(36).substring(2, 5).toUpperCase()}`
  // Balasan berstatus `pending`: state AGV baru berubah setelah AGV sendiri melaporkannya
  const res = await apiRequest<Record<string, unknown>>(withSource('/api/agv/1/commands', source), {
    method: 'POST',
    body: JSON.stringify({
      cmd_id: cmdId,
      type,
      args,
    }),
  })
  appendAgvLog(source, 'command', 'INFO', `${type} · ${String(res.status || 'pending')} · ${cmdId}`, 'SCADA')
  return res
}

export async function setEdgeBlockStatus(edgeId: string, blocked: boolean, urgent = false) {
  const res = await apiRequest<MapEdge>(`/api/edges/${encodeURIComponent(edgeId)}`, {
    method: 'PUT',
    body: JSON.stringify({ blocked, urgent }),
  })
  const idx = appStore.edges.findIndex((e) => e.id === edgeId)
  if (idx >= 0) {
    appStore.edges[idx] = { ...appStore.edges[idx], ...res }
  }
  showToast(
    blocked
      ? `Edge ${edgeId} diblokir (${urgent ? 'MENDESAK' : 'Biasa'})`
      : `Blokir edge ${edgeId} dibuka`,
    'success',
  )
  return res
}

export async function acknowledgeAlarm(alarmId: string) {
  const res = await apiRequest<AlarmItem>(withSource(`/api/alarms/${encodeURIComponent(alarmId)}/ack`), {
    method: 'POST',
  })
  await refreshAlarmsData()
  showToast(`Alarm ${alarmId} telah di-acknowledge`, 'success')
  return res
}

export async function updateBehaviorParam(key: string, value: number) {
  const res = await apiRequest<ParamItem>(`/api/params/${encodeURIComponent(key)}`, {
    method: 'PUT',
    body: JSON.stringify({ value }),
  })
  const idx = appStore.params.findIndex((p) => p.key === key)
  if (idx >= 0) {
    appStore.params[idx] = { ...appStore.params[idx], ...res }
  }
  showToast(`Parameter ${key} diperbarui menjadi ${value}`, 'success')
  return res
}

// Batas payload default 1000 g (usulan OPEN-18, belum final)
export const PAYLOAD_MAX_G = 1000

export async function createAndReleaseWorkOrder(template: string, qty: number, autoRelease = true) {
  const created = await apiRequest<WorkOrder>('/api/mes/work-orders', {
    method: 'POST',
    body: JSON.stringify({
      template,
      qty,
      payload_max_g: PAYLOAD_MAX_G,
      source: appStore.source,
    }),
  })
  if (autoRelease) {
    await apiRequest(`/api/mes/work-orders/${encodeURIComponent(created.wo_id)}/release`, {
      method: 'POST',
    })
    showToast(`Work Order ${created.wo_id} (${qty} unit) dibuat & di-release!`, 'success')
  } else {
    showToast(`Draft Work Order ${created.wo_id} dibuat`, 'success')
  }
  await refreshMesData()
  return created
}

export async function releaseExistingWorkOrder(woId: string) {
  await apiRequest(`/api/mes/work-orders/${encodeURIComponent(woId)}/release`, {
    method: 'POST',
  })
  showToast(`Work Order ${woId} berhasil di-release!`, 'success')
  await refreshMesData()
}

export async function cancelExistingWorkOrder(woId: string) {
  await apiRequest(`/api/mes/work-orders/${encodeURIComponent(woId)}/cancel`, {
    method: 'POST',
  })
  showToast(`Work Order ${woId} dibatalkan`, 'info')
  await refreshMesData()
}

export async function completeStationProcessStep(stepId: string) {
  const res = await apiRequest(`/api/mes/steps/${encodeURIComponent(stepId)}/complete`, {
    method: 'POST',
  })
  showToast(`Langkah proses ${stepId} selesai! Transport berikutnya diantrekan.`, 'success')
  await refreshMesData()
  return res
}

export async function createAdhocMission(fromNode: string, toNode: string, payloadMaxG = PAYLOAD_MAX_G) {
  const res = await apiRequest<MissionItem>('/api/mes/missions', {
    method: 'POST',
    body: JSON.stringify({
      from: fromNode,
      to: toNode,
      payload_max_g: payloadMaxG,
      source: appStore.source,
    }),
  })
  showToast(`Mission ${res.mission_id} (${fromNode} -> ${toNode}) ditambahkan ke antrean`, 'success')
  await refreshMesData()
  return res
}

export async function cancelMissionById(missionId: string, followUp = 'NEAREST_NODE') {
  await apiRequest(`/api/mes/missions/${encodeURIComponent(missionId)}/cancel`, {
    method: 'POST',
    body: JSON.stringify({ follow_up: followUp }),
  })
  showToast(`Mission ${missionId} dibatalkan (${followUp})`, 'info')
  await refreshMesData()
}

export async function toggleAutoStationMode(enabled?: boolean) {
  const target = enabled !== undefined ? enabled : !appStore.autoStationMode
  appStore.autoStationLoading = true
  try {
    const res = await apiRequest<{ enabled: boolean; delay_s?: number }>('/api/mes/auto-station', {
      method: 'POST',
      body: JSON.stringify({ enabled: target }),
    })
    appStore.autoStationMode = Boolean(res.enabled)
    showToast(
      appStore.autoStationMode
        ? 'Mode Auto-Station (3s) AKTIF — Loading/Unloading & Proses C/G otomatis!'
        : 'Mode Auto-Station (3s) NONAKTIF (Konfirmasi Manual)',
      appStore.autoStationMode ? 'success' : 'info',
    )
    return res
  } finally {
    appStore.autoStationLoading = false
  }
}

// ============================================================================
// Koneksi Tunggal WebSocket Real-Time (/ws) — Tanpa Koneksi MQTT Langsung
// ============================================================================

let wsInstance: WebSocket | null = null
let wsReconnectTimer: ReturnType<typeof setTimeout> | null = null

export function connectRealtimeWebSocket() {
  if (wsInstance && (wsInstance.readyState === WebSocket.OPEN || wsInstance.readyState === WebSocket.CONNECTING)) {
    return
  }
  // /ws mewajibkan ?token=<jwt>; tanpa token tidak perlu mencoba (akan disambung setelah login)
  if (!appStore.token) {
    return
  }

  const protocol = window.location.protocol === 'https:' ? 'wss:' : 'ws:'
  const wsUrl =
    `${protocol}//${window.location.host}/ws` +
    `?token=${encodeURIComponent(appStore.token)}&source=${appStore.source}`

  try {
    wsInstance = new WebSocket(wsUrl)
  } catch {
    scheduleWsReconnect()
    return
  }

  const thisWs = wsInstance
  const connectionSource = appStore.source

  thisWs.onopen = () => {
    if (wsInstance !== thisWs) return
    appendAgvLog(connectionSource, 'connection', 'INFO', 'WebSocket terhubung · menunggu laporan AGV', 'SERVER')
    appStore.wsConnected = true
    appStore.lastWsMessageTs = Date.now()
  }

  thisWs.onmessage = (event) => {
    if (wsInstance !== thisWs) return
    appStore.lastWsMessageTs = Date.now()
    try {
      const msg = JSON.parse(event.data)
      handleIncomingWsEnvelope(msg.type, msg.data)
    } catch {
      // Abaikan pesan non-JSON
    }
  }

  thisWs.onclose = () => {
    // Abaikan penutupan soket lama yang sudah diganti (ganti token / ganti sumber data)
    if (wsInstance !== thisWs) return
    appStore.wsConnected = false
    appendAgvLog(connectionSource, 'connection', 'WARN', 'WebSocket terputus · mencoba menghubungkan kembali', 'SERVER')
    scheduleWsReconnect()
  }

  thisWs.onerror = () => {
    if (wsInstance !== thisWs) return
    appStore.wsConnected = false
  }
}

// Menutup koneksi lama lalu menyambung ulang (dipakai setelah login dan saat ganti sumber data)
export function reconnectRealtimeWebSocket() {
  const old = wsInstance
  wsInstance = null
  appStore.wsConnected = false
  if (old) {
    try {
      old.close()
    } catch {
      // Abaikan
    }
  }
  connectRealtimeWebSocket()
}

function scheduleWsReconnect() {
  if (wsReconnectTimer) clearTimeout(wsReconnectTimer)
  wsReconnectTimer = setTimeout(() => {
    connectRealtimeWebSocket()
  }, 2000)
}

// eslint-disable-next-line @typescript-eslint/no-explicit-any
function handleIncomingWsEnvelope(type: string, data: any) {
  if (!data) return

  // Pesan ber-`source` lain (mis. data simulator saat melihat AGV nyata) diabaikan: tidak pernah dicampur.
  // Pesan tanpa `source` (edges, params, map) dipakai bersama.
  if (!Array.isArray(data) && data.source && data.source !== appStore.source) return
  if (type === 'snapshot' && data.agv?.source && data.agv.source !== appStore.source) return
  if (!Array.isArray(data)) recordAgvEnvelope(type, data, appStore.source)

  switch (type) {
    case 'snapshot':
      if (data.agv) appStore.agv = data.agv
      if (data.edges && data.edges.length > 0) appStore.edges = data.edges
      if (data.alarms) appStore.activeAlarms = data.alarms
      if (data.map && data.map.map) appStore.activeMap = data.map
      if (data.map_sync) appStore.mapSync = data.map_sync
      if (data.params) appStore.params = data.params
      if (data.work_orders) appStore.workOrders = data.work_orders
      if (data.missions) appStore.missions = data.missions
      if (data.kpi) appStore.kpi = data.kpi
      if (typeof data.auto_station_mode === 'boolean') {
        appStore.autoStationMode = data.auto_station_mode
      }
      break

    case 'telemetry':
    case 'status':
    case 'supervisor':
    case 'conn':
      appStore.agv = { ...appStore.agv, ...data }
      break

    case 'edges':
      if (Array.isArray(data)) {
        appStore.edges = data
      }
      break

    case 'alarm':
      refreshAlarmsData()
      break

    case 'mission':
    case 'work_order':
    case 'unit':
      refreshMesData()
      break

    case 'kpi':
      appStore.kpi = data
      break

    case 'params':
      if (Array.isArray(data)) {
        appStore.params = data
      }
      break

    case 'map':
      if (data.map) {
        appStore.activeMap = data
      }
      break

    case 'auto_station':
      if (typeof data.enabled === 'boolean') {
        appStore.autoStationMode = data.enabled
      }
      break
  }
}

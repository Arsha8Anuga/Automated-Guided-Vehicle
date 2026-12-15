<script setup lang="ts">
import { computed, h, onBeforeUnmount, onMounted, reactive, ref, watch } from 'vue'
import { NAlert, NButton, NCard, NCollapse, NCollapseItem, NDataTable, NDrawer, NDrawerContent, NEmpty, NInput, NInputNumber, NProgress, NSelect, NTabPane, NTabs, NTag, type DataTableColumns } from 'naive-ui'
import { Activity, ArrowDown, ArrowLeft, ArrowRight, ArrowUp, Battery, Box, Check, CirclePause, Cpu, Gauge, MapPin, Navigation, Play, Radio, RotateCcw, Settings2, Shield, Square, TriangleAlert, Zap } from '@lucide/vue'
import AgvConsole from '../components/AgvConsole.vue'
import IntelligencePanel from '../components/IntelligencePanel.vue'
import TerrainPanel from '../components/TerrainPanel.vue'
import MetricCard from '../components/MetricCard.vue'
import TrendChart from '../components/TrendChart.vue'
import { observability } from '../services/observability'
import ArenaMapSvg from '../components/ArenaMapSvg.vue'
import AutoStationToggle from '../components/AutoStationToggle.vue'
import {
  PAYLOAD_MAX_G,
  acknowledgeAlarm,
  appStore,
  sendAgvCommand,
  showToast,
  updateBehaviorParam,
} from '../services/api'
import type { AGVMode, AlarmItem, ParamItem } from '../types/agv'
import {
  formatAgvModeLabel,
  formatAgvStateLabel,
  formatAgvSubstateLabel,
  formatStationName,
  isAgvErrorOrStoppedState,
} from '../utils/agvLabels'

const ALL_NODES = ['A', 'B', 'C', 'D', 'E', 'F', 'G', 'H', 'I']
const ALL_EDGES = [
  'A-B',
  'B-C',
  'D-E',
  'E-F',
  'G-H',
  'H-I',
  'A-D',
  'D-G',
  'B-E',
  'E-H',
  'C-F',
  'F-I',
]

const PRIMARY_MODES: { value: AGVMode; label: string; desc: string }[] = [
  { value: 'AUTO', label: 'Otomatis', desc: 'Menjalankan pesanan produksi secara otomatis' },
  { value: 'SEMI_AUTO', label: 'Semi-Otomatis', desc: 'Bergerak sesuai daftar titik tujuan' },
  { value: 'MANUAL', label: 'Manual', desc: 'Dikendalikan langsung lewat tombol / keyboard' },
]

// Panel lipat Pengaturan Teknis & Kalibrasi (tertutup secara default)
const showTechnicalSettings = ref(false)

// Form Set Pose
const poseNode = ref('A')
const poseFacingEdge = ref('A-B')

// Editor Antrean Semi-Otomatis
const semiNodeToAdd = ref('C')
const semiQueuePreset = ref('A,B,C,F,I')

// Tab Alarm
const alarmTab = ref<'active' | 'history'>('active')

// Editor Parameter Perilaku (Kelas O, S, A - FR-28)
const editedParams = reactive<Record<string, number>>({})

// Deadman Manual Drive (10 Hz saat tombol ditahan, 0 saat dilepas)
const activeManualDir = ref<string | null>(null)
let deadmanInterval: ReturnType<typeof setInterval> | null = null
let manualSource = appStore.source

const isMovingLocked = computed(() => appStore.agv.state === 'MOVING')
const canOperate = computed(() => appStore.role === 'operator' || appStore.role === 'engineer')
const isEngineer = computed(() => appStore.role === 'engineer')
const showResetButton = computed(() => isAgvErrorOrStoppedState(appStore.agv.state))

// AGV dianggap offline bila belum ada laporan state (UNKNOWN) atau HP & ESP32 sama-sama offline
const isOffline = computed(
  () =>
    appStore.agv.state === 'UNKNOWN' ||
    (appStore.agv.conn?.hp !== 'online' && appStore.agv.conn?.esp !== 'online'),
)

// Batas kecepatan manual dari parameter `v_manual_max` (v1.2: 0.10 m/s)
const manualMaxMs = computed(() => {
  const p = appStore.params.find((x) => x.key === 'v_manual_max')
  return typeof p?.value === 'number' && p.value > 0 ? p.value : 0.1
})

// Nilai yang belum dilaporkan AGV ditampilkan "—", bukan angka karangan
function fmt(val: number | null | undefined, digits = 1): string {
  return typeof val === 'number' && Number.isFinite(val) ? val.toFixed(digits) : '—'
}

const batterySocNum = computed<number | null>(() => {
  const raw = appStore.agv.battery?.soc
  if (typeof raw !== 'number' || !Number.isFinite(raw)) return null
  const pct = raw <= 1.05 ? raw * 100 : raw
  return Math.round(pct * 10) / 10
})

const batterySocPct = computed(() => (batterySocNum.value == null ? '—' : String(batterySocNum.value)))

const batteryCondition = computed(() => {
  switch (appStore.agv.battery?.level) {
    case 'OK':
      return { label: 'Normal', badge: 'bg-emerald-100 text-emerald-800 border border-emerald-200' }
    case 'WARNING':
      return { label: 'Perhatian', badge: 'bg-amber-100 text-amber-800 border border-amber-200' }
    case 'LOW':
      return { label: 'Rendah', badge: 'bg-orange-100 text-orange-800 border border-orange-200' }
    case 'CRITICAL':
      return { label: 'Kritis', badge: 'bg-rose-100 text-rose-800 border border-rose-200' }
    default:
      return { label: '—', badge: 'bg-slate-100 text-slate-600 border border-slate-200' }
  }
})

const payloadStatus = computed(() => {
  const rawWeight = appStore.agv.payload?.weight_g
  if (typeof rawWeight !== 'number' || !Number.isFinite(rawWeight)) {
    return {
      label: '—',
      weightText: '— gram',
      cardClass: 'border-slate-200 bg-slate-50',
      badgeClass: 'bg-slate-100 text-slate-600 border border-slate-200',
      textClass: 'text-slate-500',
    }
  }
  const weight = Math.round(rawWeight)
  const present = Boolean(appStore.agv.payload?.present)
  if (weight > PAYLOAD_MAX_G) {
    return {
      label: 'Melebihi Batas',
      weightText: `${weight} gram`,
      cardClass: 'border-rose-200 bg-rose-50',
      badgeClass: 'bg-rose-100 text-rose-800 border border-rose-200',
      textClass: 'text-rose-700',
    }
  }
  if (present) {
    return {
      label: 'Terisi',
      weightText: `${weight} gram`,
      cardClass: 'border-amber-200 bg-amber-50/70',
      badgeClass: 'bg-amber-100 text-amber-800 border border-amber-200',
      textClass: 'text-amber-800',
    }
  }
  return {
    label: 'Kosong',
    weightText: `${weight} gram`,
    cardClass: 'border-slate-200 bg-slate-50',
    badgeClass: 'bg-white text-slate-600 border border-slate-200',
    textClass: 'text-slate-800',
  }
})

// Panduan singkat 1 baris dalam bahasa sehari-hari sesuai kondisi robot
const guidanceBanner = computed(() => {
  if (isOffline.value) {
    return {
      badge: 'MENUNGGU KONEKSI',
      message:
        'Robot belum terhubung ke server. Nyalakan AGV atau simulator Unity agar telemetri dan peta tampil langsung.',
      wrapClass: 'border-slate-200 bg-white text-slate-700',
      badgeClass: 'bg-slate-100 text-slate-700 border border-slate-200',
    }
  }
  if (showResetButton.value) {
    return {
      badge: 'PERLU RESET',
      message:
        'Robot sedang berhenti demi keamanan atau terjadi gangguan. Pastikan area sekitar aman lalu klik tombol Reset di bawah.',
      wrapClass: 'border-rose-200 bg-rose-50 text-rose-900',
      badgeClass: 'bg-rose-600 text-white',
    }
  }
  if (appStore.agv.state === 'WAIT_DECISION') {
    return {
      badge: 'BUTUH KEPUTUSAN',
      message:
        'Semua jalur ke stasiun tujuan terhalang. Pilih tindakan lanjut pada banner peringatan atau buka akses jalur dari peta.',
      wrapClass: 'border-amber-300 bg-amber-50 text-amber-900',
      badgeClass: 'bg-amber-500 text-white',
    }
  }
  if (appStore.agv.state === 'WAIT_OBSTACLE') {
    return {
      badge: 'ADA HALANGAN',
      message:
        'Sensor mendeteksi halangan di depan robot. Robot menunggu jalur terbuka atau mencari rute memutar otomatis.',
      wrapClass: 'border-amber-200 bg-amber-50 text-amber-900',
      badgeClass: 'bg-amber-500 text-white',
    }
  }
  if (appStore.agv.state === 'AT_STATION') {
    return {
      badge: 'DI STASIUN',
      message: appStore.autoStationMode
        ? 'Robot sedang memproses bongkar/muat di stasiun — Auto-Station (3s) akan melanjutkan otomatis.'
        : 'Robot tiba di stasiun. Selesaikan muat/bongkar barang lalu tekan Konfirmasi di Pengaturan Teknis.',
      wrapClass: 'border-blue-200 bg-blue-50 text-blue-900',
      badgeClass: 'bg-blue-600 text-white',
    }
  }
  if (appStore.agv.state === 'MOVING') {
    return {
      badge: 'SEDANG BERJALAN',
      message: 'Robot sedang bergerak mengikuti garis lintasan menuju titik tujuan.',
      wrapClass: 'border-blue-200 bg-blue-50 text-blue-900',
      badgeClass: 'bg-blue-600 text-white',
    }
  }
  if (appStore.agv.state === 'PAUSED') {
    return {
      badge: 'DIJEDA',
      message: 'Perjalanan robot dijeda sementara. Klik tombol ▶ Mulai untuk melanjutkan kembali.',
      wrapClass: 'border-amber-200 bg-amber-50 text-amber-900',
      badgeClass: 'bg-amber-500 text-white',
    }
  }
  if (!appStore.agv.pose_valid) {
    return {
      badge: 'KALIBRASI POSISI',
      message:
        'Posisi robot belum diketahui. Buka ⚙️ Pengaturan Teknis & Kalibrasi untuk mengatur posisi awal (Set Pose).',
      wrapClass: 'border-amber-200 bg-amber-50 text-amber-900',
      badgeClass: 'bg-amber-500 text-white',
    }
  }
  return {
    badge: 'SIAP BEROPERASI',
    message: 'Robot siap beroperasi. Buka tab Produksi & Laporan untuk memulai pengiriman otomatis.',
    wrapClass: 'border-blue-200 bg-blue-50/80 text-blue-900',
    badgeClass: 'bg-emerald-600 text-white',
  }
})

// Arus per rail dari blok `power` (v1.1/v1.2); shunt R005 bermakna sampai 0,01 A
const powerRails = computed(() => {
  const rails = appStore.agv.power?.rails_a
  if (!rails) return []
  return Object.entries(rails).map(([name, amp]) => ({ name, text: fmt(amp, 2) }))
})

const currentLocationLabel = computed(() => {
  const node = appStore.agv.pose?.node
  if (node) return formatStationName(node)
  const edge = appStore.agv.pose?.edge
  if (edge && edge.length >= 2) return `Jalur ${edge[0]} → ${edge[1]}`
  return '—'
})

const robotActivitySummary = computed(() => {
  if (appStore.agv.mission_id) {
    return `Tugas ${appStore.agv.mission_id}`
  }
  const subLabel = formatAgvSubstateLabel(appStore.agv.substate)
  if (subLabel) return subLabel
  if (isOffline.value) return 'Menunggu koneksi robot'
  return appStore.agv.ready ? 'Siap menerima perintah' : 'Menunggu kondisi siap'
})

const groupedParams = computed(() => {
  const classO: ParamItem[] = []
  const classS: ParamItem[] = []
  const classA: ParamItem[] = []

  for (const p of appStore.params) {
    if (editedParams[p.key] === undefined) {
      editedParams[p.key] = p.value
    }
    if (p.class === 'O') classO.push(p)
    else if (p.class === 'S') classS.push(p)
    else classA.push(p)
  }
  return { O: classO, S: classS, A: classA }
})

function formatNodeOptionLabel(nodeId: string): string {
  return formatStationName(nodeId)
}

async function dispatchCmd(type: string, args: Record<string, unknown> = {}, label?: string) {
  if (!canOperate.value) {
    showToast('Akun viewer hanya dapat memantau (Mode Baca)', 'error')
    return
  }
  try {
    await sendAgvCommand(type, args)
    // Server meneruskan perintah (status `pending`); status UI diperbarui setelah AGV melapor
    if (label) {
      showToast(`Perintah '${label}' dikirim — menunggu konfirmasi AGV`, 'success')
    }
  } catch (err: unknown) {
    showToast(err instanceof Error ? err.message : `Gagal mengirim perintah ${type}`, 'error')
  }
}

async function handlePrimaryStart() {
  if (appStore.agv.state === 'PAUSED') {
    await dispatchCmd('resume', {}, 'Lanjutkan Robot')
    return
  }
  await dispatchCmd('start', {}, 'Mulai')
}

async function handleModeChange(targetMode: AGVMode) {
  if (isMovingLocked.value) {
    showToast('Mode terkunci saat robot sedang berjalan (FR-40)', 'error')
    return
  }
  await dispatchCmd('set_mode', { mode: targetMode }, `Mode ${formatAgvModeLabel(targetMode)}`)
}

async function handleSetPose() {
  await dispatchCmd(
    'set_pose',
    { node: poseNode.value, facing_edge: poseFacingEdge.value },
    `Set Pose ${poseNode.value} (${poseFacingEdge.value})`,
  )
}

// ============================================================================
// Kontrol Manual Deadman 10 Hz (Maju / Mundur / Putar Kiri / Putar Kanan)
// ============================================================================

function startManualDeadman(dir: 'FORWARD' | 'BACKWARD' | 'LEFT' | 'RIGHT') {
  if (!manualAllowed.value) return
  stopManualDeadman(false)
  manualSource = appStore.source
  activeManualDir.value = dir

  const getVel = () => {
    // Kecepatan manual tidak boleh melebihi v_manual_max (SR-35)
    const vMax = manualMaxMs.value
    const vMms = Math.round(vMax * 1000)
    switch (dir) {
      case 'FORWARD':
        return { v_mms: vMms, w_mrads: 0, v: vMax, w: 0.0 }
      case 'BACKWARD':
        return { v_mms: -vMms, w_mrads: 0, v: -vMax, w: 0.0 }
      case 'LEFT':
        return { v_mms: 0, w_mrads: 850, v: 0.0, w: 0.85 }
      case 'RIGHT':
        return { v_mms: 0, w_mrads: -850, v: 0.0, w: -0.85 }
    }
  }

  const sendTick = () => {
    const velPayload = getVel()
    sendAgvCommand('manual_vel', velPayload, manualSource).catch(() => {})
  }

  sendTick()
  deadmanInterval = setInterval(sendTick, 100) // 10 Hz (setiap 100 ms)
}

function stopManualDeadman(sendZero = true) {
  if (deadmanInterval) {
    clearInterval(deadmanInterval)
    deadmanInterval = null
  }
  if (activeManualDir.value && sendZero && canOperate.value) {
    sendAgvCommand('manual_vel', { v_mms: 0, w_mrads: 0, v: 0.0, w: 0.0 }, manualSource).catch(() => {})
  }
  activeManualDir.value = null
}

function handleKeyDown(e: KeyboardEvent) {
  if (appStore.agv.mode !== 'MANUAL') return
  if (['INPUT', 'SELECT', 'TEXTAREA'].includes((e.target as HTMLElement)?.tagName) || (e.target as HTMLElement)?.isContentEditable || (e.target as HTMLElement)?.closest('.xterm, [role=dialog], .n-base-selection, .n-base-select-menu, button')) return
  if (e.repeat) return

  const key = e.key.toLowerCase()
  if (['w', 'a', 's', 'd', 'arrowup', 'arrowdown', 'arrowleft', 'arrowright'].includes(key)) e.preventDefault()
  if (key === 'w' || e.key === 'ArrowUp') startManualDeadman('FORWARD')
  else if (key === 's' || e.key === 'ArrowDown') startManualDeadman('BACKWARD')
  else if (key === 'a' || e.key === 'ArrowLeft') startManualDeadman('LEFT')
  else if (key === 'd' || e.key === 'ArrowRight') startManualDeadman('RIGHT')
}

function handleKeyUp(e: KeyboardEvent) {
  if (appStore.agv.mode !== 'MANUAL') return
  const key = e.key.toLowerCase()
  if (['w', 'a', 's', 'd', 'arrowup', 'arrowdown', 'arrowleft', 'arrowright'].includes(key)) {
    stopManualDeadman(true)
  }
}

onMounted(() => {
  window.addEventListener('keydown', handleKeyDown)
  window.addEventListener('keyup', handleKeyUp)
  window.addEventListener('blur', releaseManual)
  window.addEventListener('pointerup', releaseManual)
  window.addEventListener('pointercancel', releaseManual)
  document.addEventListener('visibilitychange', handleVisibility)
})

onBeforeUnmount(() => {
  stopManualDeadman(true)
  window.removeEventListener('keydown', handleKeyDown)
  window.removeEventListener('keyup', handleKeyUp)
  window.removeEventListener('blur', releaseManual)
  window.removeEventListener('pointerup', releaseManual)
  window.removeEventListener('pointercancel', releaseManual)
  document.removeEventListener('visibilitychange', handleVisibility)
})

// ============================================================================
// Antrean Semi-Otomatis & Parameter Maintenance
// ============================================================================

async function handleQueueSet() {
  const nodes = semiQueuePreset.value
    .split(',')
    .map((s) => s.trim().toUpperCase())
    .filter((s) => ALL_NODES.includes(s))
  if (nodes.length === 0) {
    showToast('Masukkan daftar titik tujuan yang valid (contoh: A,B,C)', 'error')
    return
  }
  await dispatchCmd('queue_set', { nodes }, `Rute diatur [${nodes.join(' → ')}]`)
}

async function handleQueueAppend() {
  await dispatchCmd('queue_append', { nodes: [semiNodeToAdd.value] }, `Tambah tujuan ${semiNodeToAdd.value}`)
}

async function handleQueueClear() {
  await dispatchCmd('queue_clear', {}, 'Antrean rute dikosongkan')
}

async function handleSaveParam(param: ParamItem) {
  const val = Number(editedParams[param.key])
  if (Number.isNaN(val)) return
  try {
    await updateBehaviorParam(param.key, val)
  } catch (err: unknown) {
    showToast(err instanceof Error ? err.message : 'Gagal mengubah parameter', 'error')
  }
}

async function handleAckAlarm(alarmId: string) {
  try {
    await acknowledgeAlarm(alarmId)
  } catch (err: unknown) {
    showToast(err instanceof Error ? err.message : 'Gagal menandai alarm', 'error')
  }
}

function formatTs(ts?: number | null): string {
  if (!ts) return '-'
  return new Date(ts).toLocaleTimeString('id-ID', {
    hour: '2-digit',
    minute: '2-digit',
    second: '2-digit',
  })
}

function releaseManual() { stopManualDeadman(true) }
function handleVisibility() { if (document.hidden) releaseManual() }
const manualAllowed = computed(() => canOperate.value && !isOffline.value && appStore.agv.pose_valid && ['MANUAL', 'MAINTENANCE'].includes(appStore.agv.mode) && !['E_STOP', 'FAULT', 'SAFE_STOP', 'LOW_BATTERY', 'CHARGING', 'POSE_UNKNOWN'].includes(appStore.agv.state))
watch(() => [appStore.source, manualAllowed.value], releaseManual)
const modeOptions = computed(() => [
  ...PRIMARY_MODES.map(mode => ({ label: mode.label, value: mode.value })),
  ...(isEngineer.value ? [{ label: 'Maintenance', value: 'MAINTENANCE' }] : []),
])
const nodeOptions = ALL_NODES.map(value => ({ label: formatStationName(value), value }))
const facingEdgeOptions = computed(() => ALL_EDGES.filter(edge => edge.split('-').includes(poseNode.value)).map(value => ({ label: value, value })))
watch(poseNode, () => { if (!facingEdgeOptions.value.some(option => option.value === poseFacingEdge.value)) poseFacingEdge.value = facingEdgeOptions.value[0]?.value || '' })
const speedSamples = computed(() => observability.samples[appStore.source])
const speedLabels = computed(() => speedSamples.value.map(sample => new Date(sample.ts).toLocaleTimeString('id-ID', { hour12: false, timeZone: 'Asia/Jakarta' }).replace(/\./g, ':')))
const alarmRows = computed(() => alarmTab.value === 'active' ? appStore.activeAlarms : appStore.alarmHistory)
const alarmColumns: DataTableColumns<AlarmItem> = [
  { title: 'Kejadian', key: 'code', minWidth: 180, render: alarm => h('div', [h('span', { style: { fontWeight: 500 } }, alarm.code), alarm.data?.side ? h('span', { class: 'muted', style: { fontSize: '12px', marginLeft: '7px' } }, String(alarm.data.side)) : null]) },
  { title: 'Tingkat', key: 'severity', width: 115, render: alarm => h(NTag, { size: 'small', bordered: false, type: alarm.severity === 'CRITICAL' ? 'error' : alarm.severity === 'WARNING' ? 'warning' : 'info' }, () => alarm.severity) },
  { title: 'Perangkat', key: 'origin', width: 100, render: alarm => alarm.origin || '—' },
  { title: 'Waktu', key: 'ts', width: 100, render: alarm => h('span', { class: 'mono muted', style: { fontSize: '12px' } }, formatTs(alarm.ts || alarm.raised_at)) },
  { title: 'Status', key: 'active', width: 100, render: alarm => h(NTag, { size: 'small', bordered: false, type: alarm.active ? 'warning' : 'default' }, () => alarm.active ? 'Aktif' : 'Selesai') },
  { title: '', key: 'actions', width: 130, render: alarm => alarm.acked || alarm.ack_by || alarm.acked_by ? h('span', { class: 'muted', style: { fontSize: '12px' } }, 'Sudah dibaca') : h(NButton, { size: 'small', secondary: true, disabled: !canOperate.value, onClick: () => handleAckAlarm(alarm.alarm_id) }, () => 'Tandai dibaca') },
]
const statusType = computed(() => isOffline.value ? 'default' as const : showResetButton.value ? 'error' as const : appStore.agv.ready ? 'success' as const : 'info' as const)
const manualDirections = [
  { dir: 'FORWARD' as const, icon: ArrowUp, label: 'Maju', grid: '1 / 2' },
  { dir: 'LEFT' as const, icon: ArrowLeft, label: 'Putar kiri', grid: '2 / 1' },
  { dir: 'RIGHT' as const, icon: ArrowRight, label: 'Putar kanan', grid: '2 / 3' },
  { dir: 'BACKWARD' as const, icon: ArrowDown, label: 'Mundur', grid: '3 / 2' },
]

</script>

<template>
  <div>
    <div class="page-heading"><div><div class="eyebrow">OPERASI / SCADA</div><h1>Pusat kendali<span class="blue">.</span></h1><p>Setiap pergerakan, dalam satu pandangan.</p></div><div class="heading-actions"><NTag :type="statusType" :bordered="false" round>{{ isOffline ? 'AGV offline' : formatAgvStateLabel(appStore.agv.state) }}</NTag><NButton secondary @click="showTechnicalSettings = true"><template #icon><Settings2 :size="16" /></template>Pengaturan</NButton></div></div>
    <div class="metrics-grid">
      <MetricCard label="Kecepatan robot" :value="typeof appStore.agv.vel?.v_mms === 'number' ? (appStore.agv.vel.v_mms / 1000).toFixed(2) : '—'" unit="m/s" :foot="formatAgvSubstateLabel(appStore.agv.substate) || 'Menunggu telemetri'" featured><template #icon><Gauge :size="17" /></template></MetricCard>
      <MetricCard label="Kapasitas baterai" :value="batterySocPct" unit="%" :index="1"><template #icon><Battery :size="17" /></template><template #foot><span>{{ fmt(appStore.agv.battery?.v, 2) }} V</span><span>·</span><span :class="batterySocNum != null && batterySocNum < 20 ? 'danger' : ''">{{ batteryCondition.label === '—' ? 'Belum ada data' : batteryCondition.label }}</span></template></MetricCard>
      <MetricCard label="Muatan saat ini" :value="typeof appStore.agv.payload?.weight_g === 'number' ? Math.round(appStore.agv.payload.weight_g) : '—'" unit="g" :index="2"><template #icon><Box :size="17" /></template><template #foot>{{ payloadStatus.label }}<span>· Maks. {{ PAYLOAD_MAX_G.toLocaleString('id-ID') }} g</span></template></MetricCard>
      <MetricCard label="Alarm aktif" :value="appStore.activeAlarms.length" :index="3"><template #icon><TriangleAlert :size="17" /></template><template #foot><span :class="appStore.activeAlarms.length ? 'danger' : 'muted'">{{ isOffline ? 'Menunggu laporan AGV' : appStore.activeAlarms.length ? 'Perlu perhatian operator' : 'Tidak ada alarm aktif' }}</span></template></MetricCard>
    </div>
    <NAlert v-if="showResetButton || appStore.agv.state === 'WAIT_OBSTACLE'" :type="showResetButton ? 'error' : 'warning'" :bordered="false" style="margin-bottom:20px">{{ guidanceBanner.message }}</NAlert>
    <NAlert v-if="appStore.agv.state === 'WAIT_DECISION'" type="warning" title="Semua jalur terhalang" style="margin-bottom:20px"><p class="panel-subtitle">Pilih tindak lanjut untuk misi {{ appStore.agv.mission_id }}.</p><div style="display:flex;flex-wrap:wrap;gap:8px;margin-top:12px"><NButton v-for="action in [{ choice: 'WAIT', label: 'Tunggu jalur' }, { choice: 'RETURN_ORIGIN', label: 'Kembali ke asal' }, { choice: 'CANCEL_STAY', label: 'Batalkan di tempat' }, { choice: 'MANUAL', label: 'Ambil alih manual' }]" :key="action.choice" size="small" :disabled="!canOperate" @click="dispatchCmd('decision', { choice: action.choice }, action.label)">{{ action.label }}</NButton></div></NAlert>
    <TerrainPanel />
    <div class="scada-main-grid">
      <div class="scada-map-column"><ArenaMapSvg /></div>
      <NCard class="panel control-panel"><template #header><div class="panel-title"><Navigation :size="17" />Kontrol robot</div></template>
        <div class="control-status"><span class="eyebrow">AGV / 01</span><div class="control-state"><strong style="font-size:20px;font-weight:500;letter-spacing:-.5px">{{ isOffline ? 'Belum terhubung' : formatAgvStateLabel(appStore.agv.state) }}</strong><span class="status-dot" :class="{ online: !isOffline && appStore.agv.ready }" /></div><div class="panel-subtitle">{{ robotActivitySummary }}</div></div>
        <label class="eyebrow" for="robot-mode">Mode operasi</label><NSelect id="robot-mode" class="mode-selector" aria-label="Mode operasi robot" :value="appStore.agv.mode === 'UNKNOWN' ? null : appStore.agv.mode" :options="modeOptions" :disabled="!canOperate || isMovingLocked || isOffline" placeholder="Menunggu mode AGV" @update:value="handleModeChange" />
        <div class="control-actions"><NButton class="main-start" type="primary" :disabled="!canOperate || isOffline || (!appStore.agv.ready && appStore.agv.state !== 'PAUSED')" @click="handlePrimaryStart"><template #icon><Play :size="15" /></template>{{ appStore.agv.state === 'PAUSED' ? 'Lanjutkan' : 'Mulai robot' }}</NButton><NButton secondary :disabled="!canOperate || isOffline" @click="dispatchCmd('pause', {}, 'Jeda')"><template #icon><CirclePause :size="15" /></template>Jeda</NButton><NButton type="error" secondary :disabled="!canOperate || isOffline" @click="dispatchCmd('stop', {}, 'Hentikan')"><template #icon><Square :size="13" /></template>Hentikan</NButton></div>
        <NButton v-if="showResetButton" type="warning" secondary block :disabled="!canOperate" @click="dispatchCmd('reset', {}, 'Reset')"><template #icon><RotateCcw :size="15" /></template>Reset kondisi robot</NButton>
        <div v-if="appStore.agv.mode === 'MANUAL'" class="manual-pad"><NButton v-for="control in manualDirections" :key="control.dir" :style="{ gridArea: control.grid }" :type="activeManualDir === control.dir ? 'primary' : 'default'" :disabled="!manualAllowed" :aria-label="control.label" @pointerdown.prevent="startManualDeadman(control.dir)" @pointerup="releaseManual" @pointercancel="releaseManual" @pointerleave="releaseManual"><template #icon><component :is="control.icon" :size="17" /></template></NButton><NButton style="grid-area:2/2" type="error" secondary aria-label="Berhenti manual" @click="releaseManual"><template #icon><Square :size="12" /></template></NButton></div>
        <div class="control-divider" /><div class="control-info-row"><span>Posisi</span><strong>{{ currentLocationLabel }}</strong></div><div class="control-info-row"><span>Arah</span><strong class="mono">{{ fmt(appStore.agv.pose?.theta_deg, 1) }}°</strong></div><div class="control-info-row"><span>Validitas pose</span><NTag :type="appStore.agv.pose_valid ? 'success' : 'default'" size="small" :bordered="false">{{ appStore.agv.pose_valid ? 'Tervalidasi' : 'Belum valid' }}</NTag></div><div class="control-info-row"><span>Sinkronisasi peta</span><strong>{{ appStore.mapSync.synced ? 'Tersinkron' : 'Menunggu' }}</strong></div>
        <div v-if="appStore.agv.substate === 'LOADING' || appStore.agv.step === 'LOADING'" style="margin:10px 0"><NButton type="primary" block secondary :disabled="!canOperate" @click="dispatchCmd('confirm_loaded', {}, 'Konfirmasi muatan')">Konfirmasi muatan masuk</NButton></div><div v-if="appStore.agv.substate === 'UNLOADING' || appStore.agv.step === 'UNLOADING'" style="margin:10px 0"><NButton type="primary" block secondary :disabled="!canOperate" @click="dispatchCmd('confirm_unloaded', {}, 'Konfirmasi bongkar')">Konfirmasi muatan turun</NButton></div>
        <AutoStationToggle />
      </NCard>
    </div>
    <div class="telemetry-grid">
      <NCard class="panel"><template #header><div class="panel-title"><Activity :size="17" />Telemetri kecepatan</div></template><template #header-extra><span class="mono muted" style="font-size:10px">mm/s · {{ speedSamples.length }} sampel</span></template><TrendChart :labels="speedLabels" :values="speedSamples.map(sample => sample.speed)" label="Kecepatan" unit="mm/s" :height="204" /></NCard>
      <NCard class="panel"><template #header><div class="panel-title"><Cpu :size="17" />Kondisi perangkat</div></template><div class="sensor-list"><div><div class="eyebrow">Arus baterai</div><div class="sensor-value">{{ fmt(appStore.agv.battery?.i_a, 2) }}<small>A</small></div></div><div><div class="eyebrow">Suhu driver</div><div class="sensor-value">{{ fmt(appStore.agv.temp_c?.driver) }}<small>°C</small></div></div><div><div class="eyebrow">Suhu baterai</div><div class="sensor-value">{{ fmt(appStore.agv.temp_c?.battery) }}<small>°C</small></div></div><div><div class="eyebrow">Sinyal Wi-Fi</div><div class="sensor-value">{{ fmt(appStore.agv.rssi_dbm, 0) }}<small>dBm</small></div></div></div><div class="control-info-row" style="margin-top:22px;padding-top:15px;border-top:1px solid var(--border)"><span>Interlock supervisor</span><NTag :type="!isOffline && appStore.agv.supervisor?.safe_ok ? 'success' : 'default'" size="small" :bordered="false">{{ isOffline ? 'Belum ada data' : appStore.agv.supervisor?.safe_ok ? 'SAFE_OK' : 'Tidak aktif' }}</NTag></div></NCard>
    </div>
    <IntelligencePanel mode="scada" />
    <AgvConsole />
    <NCard id="alarms" class="panel section-gap"><template #header><div class="panel-title"><TriangleAlert :size="17" />Alarm &amp; kejadian</div></template><template #header-extra><NTabs v-model:value="alarmTab" type="segment" size="small" :style="{ width: '220px' }"><NTabPane name="active"><template #tab>Aktif ({{ appStore.activeAlarms.length }})</template></NTabPane><NTabPane name="history"><template #tab>Riwayat</template></NTabPane></NTabs></template><NDataTable :columns="alarmColumns" :data="alarmRows" :row-key="row => row.alarm_id" :bordered="false" :scroll-x="760" :pagination="alarmRows.length > 6 ? { pageSize: 6 } : false"><template #empty><NEmpty description="Tidak ada kejadian pada daftar ini" size="small" /></template></NDataTable></NCard>
    <NDrawer v-model:show="showTechnicalSettings" :width="560" :close-on-esc="true"><NDrawerContent title="Pengaturan & diagnostik" closable><p class="panel-subtitle" style="margin-bottom:18px">Perintah menunggu konfirmasi AGV. Perubahan parameter mengikuti hak akses akun.</p><NTabs type="line" animated>
      <NTabPane name="setup"><template #tab>Posisi & rute</template><div class="form-field"><label>Node awal</label><NSelect v-model:value="poseNode" :options="nodeOptions" /></div><div class="form-field"><label>Arah hadap</label><NSelect v-model:value="poseFacingEdge" :options="facingEdgeOptions" /></div><NButton type="primary" :disabled="!canOperate || isMovingLocked" @click="handleSetPose"><template #icon><MapPin :size="15" /></template>Tetapkan posisi</NButton><div class="control-divider" /><div class="eyebrow">Rute semi-otomatis</div><div class="queue-tags"><NTag v-for="(node,i) in appStore.agv.semi_auto_queue || []" :key="i" size="small">{{ node }}</NTag><span v-if="!appStore.agv.semi_auto_queue?.length" class="muted" style="font-size:12px">Antrean masih kosong</span></div><div class="form-field"><label>Daftar tujuan, dipisahkan koma</label><NInput v-model:value="semiQueuePreset" placeholder="A,B,C,F,I" /></div><div style="display:flex;gap:9px"><NButton :disabled="!canOperate" @click="handleQueueSet">Terapkan rute</NButton><NButton :disabled="!canOperate" secondary @click="handleQueueClear">Kosongkan</NButton></div><div class="inline-form" style="margin-top:18px"><div class="form-field"><label>Tambah satu tujuan</label><NSelect v-model:value="semiNodeToAdd" :options="nodeOptions" /></div><NButton style="margin-bottom:15px" :disabled="!canOperate" @click="handleQueueAppend">Tambah</NButton></div><div class="control-divider" /><NButton :disabled="!isEngineer || isMovingLocked" secondary @click="handleModeChange(appStore.agv.mode === 'MAINTENANCE' ? 'MANUAL' : 'MAINTENANCE')">{{ appStore.agv.mode === 'MAINTENANCE' ? 'Keluar maintenance' : 'Aktifkan maintenance' }}</NButton></NTabPane>
      <NTabPane name="params"><template #tab>Parameter</template><NCollapse :default-expanded-names="['O']"><NCollapseItem v-for="group in ['O', 'S', 'A'] as const" :key="group" :name="group" :title="group === 'O' ? 'Operasional' : group === 'S' ? 'Keselamatan · Engineer' : 'Batas absolut · Baca saja'"><div v-for="param in groupedParams[group]" :key="param.key" class="param-row"><div><div class="mono">{{ param.key }}</div><div class="param-description">{{ param.unit }} · {{ param.description }}</div></div><NInputNumber v-model:value="editedParams[param.key]" size="small" :show-button="false" :disabled="group === 'A' || !canOperate || (group === 'S' && (!isEngineer || appStore.agv.mode !== 'MAINTENANCE'))" /><NButton size="small" :disabled="group === 'A' || !canOperate || (group === 'S' && (!isEngineer || appStore.agv.mode !== 'MAINTENANCE'))" @click="handleSaveParam(param)">Simpan</NButton></div></NCollapseItem></NCollapse></NTabPane>
      <NTabPane name="hardware"><template #tab>Perangkat</template><div class="control-info-row"><span>STM32</span><strong>{{ appStore.agv.stm_state || '—' }}</strong></div><div class="control-info-row"><span>ESP32</span><strong>{{ appStore.agv.esp_state || '—' }}</strong></div><div class="control-info-row"><span>IR array</span><strong>{{ appStore.agv.line?.status || '—' }} / {{ fmt(appStore.agv.line?.pos_mm, 2) }} mm</strong></div><div class="control-info-row"><span>IMU yaw</span><strong>{{ fmt(appStore.agv.imu?.yaw_deg) }}°</strong></div><div class="control-info-row"><span>Encoder kiri / kanan</span><strong class="mono">{{ appStore.agv.enc?.ticks_l ?? '—' }} / {{ appStore.agv.enc?.ticks_r ?? '—' }}</strong></div><div class="control-divider" /><div class="eyebrow">Tegangan sel</div><div v-for="(voltage,i) in appStore.agv.power?.cells_v || []" :key="i" class="control-info-row"><span>Sel {{ i+1 }}</span><strong class="mono">{{ fmt(voltage, 3) }} V</strong></div><div v-if="!appStore.agv.power?.cells_v?.length" class="panel-subtitle">Belum ada laporan tegangan sel.</div><div class="control-divider" /><div class="eyebrow">Arus rail</div><div v-for="rail in powerRails" :key="rail.name" class="control-info-row"><span>{{ rail.name }}</span><strong class="mono">{{ rail.text }} A</strong></div><div class="control-divider" /><div class="control-info-row" v-for="(fw,name) in appStore.agv.fw" :key="name"><span>Firmware {{ name }}</span><strong>{{ fw || '—' }}</strong></div></NTabPane>
    </NTabs></NDrawerContent></NDrawer>
  </div>
</template>

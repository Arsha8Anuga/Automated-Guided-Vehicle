<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, reactive, ref } from 'vue'
import ArenaMapSvg from '../components/ArenaMapSvg.vue'
import {
  acknowledgeAlarm,
  appStore,
  sendAgvCommand,
  showToast,
  updateBehaviorParam,
} from '../services/api'
import type { AGVMode, ParamItem } from '../types/agv'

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
const MODES: AGVMode[] = ['AUTO', 'SEMI_AUTO', 'MANUAL', 'MAINTENANCE']

// Form Set Pose
const poseNode = ref('A')
const poseFacingEdge = ref('A-B')

// Editor Antrean SEMI_AUTO
const semiNodeToAdd = ref('C')
const semiQueuePreset = ref('A,B,C,F,I')

// Tab Alarm
const alarmTab = ref<'active' | 'history'>('active')

// Editor Parameter Perilaku (Kelas O, S, A - FR-28)
const editedParams = reactive<Record<string, number>>({})

// Deadman Manual Drive (10 Hz saat tombol ditahan, 0 saat dilepas)
const activeManualDir = ref<string | null>(null)
let deadmanInterval: ReturnType<typeof setInterval> | null = null

const isMovingLocked = computed(() => appStore.agv.state === 'MOVING')
const canOperate = computed(() => appStore.role === 'operator' || appStore.role === 'engineer')
const isEngineer = computed(() => appStore.role === 'engineer')

// AGV dianggap offline bila belum ada laporan state (UNKNOWN) atau HP & ESP32 sama-sama offline
const isOffline = computed(
  () =>
    appStore.agv.state === 'UNKNOWN' ||
    (appStore.agv.conn?.hp !== 'online' && appStore.agv.conn?.esp !== 'online'),
)

// Batas payload (usulan OPEN-18): di atas 1000 g = OVERWEIGHT
const PAYLOAD_MAX_G = 1000

// Batas kecepatan manual dari parameter `v_manual_max` (v1.1: 0.10 m/s)
const manualMaxMs = computed(() => {
  const p = appStore.params.find((x) => x.key === 'v_manual_max')
  return typeof p?.value === 'number' && p.value > 0 ? p.value : 0.1
})

// Nilai yang belum dilaporkan AGV ditampilkan "—", bukan angka karangan
function fmt(val: number | null | undefined, digits = 1): string {
  return typeof val === 'number' && Number.isFinite(val) ? val.toFixed(digits) : '—'
}

const batterySocPct = computed(() => {
  const raw = appStore.agv.battery?.soc
  if (typeof raw !== 'number') return '—'
  const pct = raw <= 1.05 ? raw * 100 : raw
  return String(Math.round(pct * 10) / 10)
})

// Arus per rail dari blok `power` (v1.1); shunt R005 hanya bermakna sampai 0,01 A
const powerRails = computed(() => {
  const rails = appStore.agv.power?.rails_a
  if (!rails) return []
  return Object.entries(rails).map(([name, amp]) => ({ name, text: fmt(amp, 2) }))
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

async function dispatchCmd(type: string, args: Record<string, unknown> = {}, label?: string) {
  if (!canOperate.value) {
    showToast('Peran viewer hanya memiliki akses baca (Read-Only)', 'error')
    return
  }
  try {
    await sendAgvCommand(type, args)
    // Server hanya meneruskan perintah (status `pending`); tampilan berubah setelah AGV melapor sendiri
    if (label) {
      showToast(`Perintah '${label}' dikirim — menunggu konfirmasi AGV`, 'success')
    }
  } catch (err: unknown) {
    showToast(err instanceof Error ? err.message : `Gagal mengirim perintah ${type}`, 'error')
  }
}

async function handleModeChange(targetMode: AGVMode) {
  if (isMovingLocked.value) {
    showToast('Mode terkunci saat AGV sedang bergerak (FR-40)', 'error')
    return
  }
  await dispatchCmd('set_mode', { mode: targetMode }, `Set Mode ${targetMode}`)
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
  if (!canOperate.value) return
  stopManualDeadman(false)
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
    sendAgvCommand('manual_vel', velPayload).catch(() => {})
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
    sendAgvCommand('manual_vel', { v_mms: 0, w_mrads: 0, v: 0.0, w: 0.0 }).catch(() => {})
  }
  activeManualDir.value = null
}

function handleKeyDown(e: KeyboardEvent) {
  if (appStore.agv.mode !== 'MANUAL') return
  if (['INPUT', 'SELECT', 'TEXTAREA'].includes((e.target as HTMLElement)?.tagName)) return
  if (e.repeat) return

  const key = e.key.toLowerCase()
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
})

onBeforeUnmount(() => {
  stopManualDeadman(false)
  window.removeEventListener('keydown', handleKeyDown)
  window.removeEventListener('keyup', handleKeyUp)
})

// ============================================================================
// Antrean SEMI_AUTO & Parameter MAINTENANCE
// ============================================================================

async function handleQueueSet() {
  const nodes = semiQueuePreset.value
    .split(',')
    .map((s) => s.trim().toUpperCase())
    .filter((s) => ALL_NODES.includes(s))
  if (nodes.length === 0) {
    showToast('Masukkan daftar node valid (mis. A,B,C)', 'error')
    return
  }
  await dispatchCmd('queue_set', { nodes }, `Queue Set [${nodes.join(' -> ')}]`)
}

async function handleQueueAppend() {
  await dispatchCmd('queue_append', { nodes: [semiNodeToAdd.value] }, `Tambah Node ${semiNodeToAdd.value}`)
}

async function handleQueueClear() {
  await dispatchCmd('queue_clear', {}, 'Bersihkan Antrean Semi-Auto')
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
    showToast(err instanceof Error ? err.message : 'Gagal acknowledge alarm', 'error')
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
</script>

<template>
  <div class="space-y-4">
    <!-- Banner Keputusan Operator Saat State WAIT_DECISION (FR-27) -->
    <div
      v-if="appStore.agv.state === 'WAIT_DECISION'"
      class="flex flex-wrap items-center justify-between gap-4 rounded-xl border-2 border-amber-500 bg-amber-950/60 p-4 shadow-xl"
    >
      <div>
        <div class="flex items-center gap-2">
          <span class="rounded bg-amber-500 px-2 py-0.5 text-xs font-extrabold text-slate-950">
            WAIT_DECISION (FR-27)
          </span>
          <h3 class="text-base font-bold text-amber-200">
            Tidak Ada Rute Tersedia (NO_ROUTE) — Menunggu Keputusan Operator
          </h3>
        </div>
        <p class="mt-1 text-xs text-amber-100/80">
          AGV tertahan di Node <b>{{ appStore.agv.pose?.node || 'Aktif' }}</b> pada Mission
          <b>{{ appStore.agv.mission_id || '-' }}</b> karena seluruh jalur menuju tujuan terblokir.
        </p>
      </div>

      <div class="flex flex-wrap items-center gap-2">
        <button
          type="button"
          :disabled="!canOperate"
          class="rounded-lg bg-sky-600 px-3 py-2 text-xs font-bold text-white hover:bg-sky-500 disabled:opacity-40"
          @click="dispatchCmd('decision', { choice: 'WAIT' }, 'Keputusan: WAIT')"
        >
          1. WAIT (Tunggu Jalur Buka)
        </button>
        <button
          type="button"
          :disabled="!canOperate"
          class="rounded-lg bg-amber-600 px-3 py-2 text-xs font-bold text-white hover:bg-amber-500 disabled:opacity-40"
          @click="dispatchCmd('decision', { choice: 'RETURN_ORIGIN' }, 'Keputusan: RETURN_ORIGIN')"
        >
          2. RETURN_ORIGIN (Kembali Asal)
        </button>
        <button
          type="button"
          :disabled="!canOperate"
          class="rounded-lg bg-rose-600 px-3 py-2 text-xs font-bold text-white hover:bg-rose-500 disabled:opacity-40"
          @click="dispatchCmd('decision', { choice: 'CANCEL_STAY' }, 'Keputusan: CANCEL_STAY')"
        >
          3. CANCEL_STAY (Batalkan di Tempat)
        </button>
        <button
          type="button"
          :disabled="!canOperate"
          class="rounded-lg bg-purple-600 px-3 py-2 text-xs font-bold text-white hover:bg-purple-500 disabled:opacity-40"
          @click="dispatchCmd('decision', { choice: 'MANUAL' }, 'Keputusan: Mode MANUAL')"
        >
          4. MANUAL (Ambil Alih)
        </button>
      </div>
    </div>

    <!-- Grid Utama SCADA: Kiri = Peta Arena Live SVG, Kanan = Telemetri & Kontrol -->
    <div class="grid grid-cols-1 gap-4 lg:grid-cols-12">
      <!-- Kolom Kiri (5/12): Peta Arena Live SVG -->
      <div class="lg:col-span-5">
        <ArenaMapSvg />
      </div>

      <!-- Kolom Kanan (7/12): Telemetri Real-Time & Kontrol Supervisory -->
      <div class="space-y-4 lg:col-span-7">
        <!-- 1. Panel Telemetri & Status AGV Real-Time -->
        <div class="rounded-xl border border-slate-800 bg-slate-900/90 p-4 shadow-lg">
          <div class="mb-3 flex flex-wrap items-center justify-between gap-2 border-b border-slate-800 pb-2.5">
            <div class="flex items-center gap-2">
              <h2 class="text-sm font-bold uppercase tracking-wider text-slate-200">
                Telemetri &amp; Status AGV-1
              </h2>
              <span
                class="rounded-full px-2.5 py-0.5 text-xs font-bold"
                :class="
                  isOffline
                    ? 'bg-slate-800 text-slate-300 border border-slate-600'
                    : appStore.agv.ready
                      ? 'bg-emerald-950 text-emerald-300 border border-emerald-700'
                      : 'bg-amber-950 text-amber-300 border border-amber-700'
                "
              >
                {{ isOffline ? 'OFFLINE / BELUM ADA DATA' : appStore.agv.ready ? 'READY FOR MISSION' : 'BUSY / NOT READY' }}
              </span>
              <span
                v-if="appStore.source === 'sim'"
                class="rounded-full border border-fuchsia-500 bg-fuchsia-950 px-2.5 py-0.5 text-xs font-extrabold text-fuchsia-200"
              >
                DATA SIMULASI
              </span>
            </div>

            <!-- Indikator Koneksi HP, ESP32, & Sinkronisasi Peta -->
            <div class="flex flex-wrap items-center gap-2 text-xs">
              <span
                class="rounded px-2 py-0.5 font-semibold"
                :class="
                  appStore.agv.conn?.hp === 'online'
                    ? 'bg-emerald-950/80 text-emerald-300 border border-emerald-700/60'
                    : 'bg-rose-950/80 text-rose-300 border border-rose-700/60'
                "
              >
                HP: {{ (appStore.agv.conn?.hp || 'offline').toUpperCase() }}
              </span>
              <span
                class="rounded px-2 py-0.5 font-semibold"
                :class="
                  appStore.agv.conn?.esp === 'online'
                    ? 'bg-emerald-950/80 text-emerald-300 border border-emerald-700/60'
                    : 'bg-rose-950/80 text-rose-300 border border-rose-700/60'
                "
              >
                ESP32: {{ (appStore.agv.conn?.esp || 'offline').toUpperCase() }}
              </span>
              <span
                class="rounded px-2 py-0.5 font-semibold"
                :class="
                  appStore.mapSync.synced
                    ? 'bg-sky-950/80 text-sky-300 border border-sky-700/60'
                    : 'bg-amber-950/80 text-amber-300 border border-amber-700/60'
                "
              >
                Map v{{ appStore.agv.map_version ?? '?' }} ({{ appStore.mapSync.synced ? 'SYNCED' : appStore.agv.map_version == null ? 'BELUM DILAPORKAN' : 'MISMATCH' }})
              </span>
            </div>
          </div>

          <!-- Kartu Metrik Telemetri -->
          <div class="grid grid-cols-2 gap-3 sm:grid-cols-4">
            <!-- State & Substate -->
            <div class="rounded-lg border border-slate-800 bg-slate-950/80 p-3">
              <div class="text-[11px] font-medium text-slate-400">State / Substate</div>
              <div class="mt-1 text-base font-extrabold text-cyan-400">
                {{ appStore.agv.state }}
              </div>
              <div class="text-xs font-semibold text-slate-300">
                Sub: {{ appStore.agv.substate || '-' }} | STM: {{ appStore.agv.stm_state || '—' }}
              </div>
            </div>

            <!-- Mode & Mission Aktif -->
            <div class="rounded-lg border border-slate-800 bg-slate-950/80 p-3">
              <div class="text-[11px] font-medium text-slate-400">Mode &amp; Mission Aktif</div>
              <div class="mt-1 text-base font-extrabold text-emerald-400">
                {{ appStore.agv.mode === 'UNKNOWN' ? '—' : appStore.agv.mode }}
              </div>
              <div class="truncate text-xs text-slate-300">
                {{ appStore.agv.mission_id ? `${appStore.agv.mission_id} (${appStore.agv.step || '-'})` : 'Tidak ada mission' }}
              </div>
            </div>

            <!-- Pose & Kecepatan -->
            <div class="rounded-lg border border-slate-800 bg-slate-950/80 p-3">
              <div class="text-[11px] font-medium text-slate-400">Pose &amp; Kecepatan</div>
              <div class="mt-1 text-sm font-bold text-white">
                Node: {{ appStore.agv.pose?.node || (appStore.agv.pose?.edge ? appStore.agv.pose.edge.join('→') : '-') }}
                <span class="text-xs font-normal text-slate-400">(s={{ fmt(appStore.agv.pose?.s_cm, 1) }}cm)</span>
              </div>
              <div class="text-xs text-slate-300">
                ({{ fmt(appStore.agv.pose?.x_cm, 0) }}, {{ fmt(appStore.agv.pose?.y_cm, 0) }}) cm |
                θ={{ fmt(appStore.agv.pose?.theta_deg, 0) }}° | {{ appStore.agv.vel?.v_mms ?? '—' }} mm/s
              </div>
            </div>

            <!-- Baterai 4S LiFePO4 -->
            <div class="rounded-lg border border-slate-800 bg-slate-950/80 p-3">
              <div class="flex items-center justify-between">
                <span class="text-[11px] font-medium text-slate-400">Baterai</span>
                <span
                  class="rounded px-1.5 py-0.5 text-[10px] font-bold"
                  :class="{
                    'bg-emerald-950 text-emerald-300': appStore.agv.battery?.level === 'OK',
                    'bg-amber-950 text-amber-300': appStore.agv.battery?.level === 'WARNING',
                    'bg-orange-950 text-orange-300': appStore.agv.battery?.level === 'LOW',
                    'bg-rose-950 text-rose-300': appStore.agv.battery?.level === 'CRITICAL',
                  }"
                >
                  {{ appStore.agv.battery?.level || '—' }}
                </span>
              </div>
              <div class="mt-1 text-base font-extrabold text-white">{{ batterySocPct }}%</div>
              <div class="text-xs text-slate-300">
                {{ fmt(appStore.agv.battery?.v, 2) }} V | {{ fmt(appStore.agv.battery?.i_a, 2) }} A
              </div>
            </div>
          </div>

          <!-- Blok `power` telemetry v1.1 (tampil hanya bila AGV mengirimnya) -->
          <div
            v-if="appStore.agv.power"
            class="mt-3 rounded-lg border border-slate-800 bg-slate-950/60 px-3 py-2 text-xs text-slate-300"
          >
            <span class="text-[11px] text-slate-400">Daya (INA226/INA3221, shunt R005):</span>
            VBAT {{ fmt(appStore.agv.power.vbat_v, 2) }} V | IBAT {{ fmt(appStore.agv.power.ibat_a, 2) }} A
            <span v-if="appStore.agv.power.cells_v?.length">
              | Sel: {{ appStore.agv.power.cells_v.map((c) => fmt(c, 2)).join(' / ') }} V
            </span>
            <span v-for="r in powerRails" :key="r.name"> | {{ r.name }} {{ r.text }} A</span>
          </div>

          <!-- Baris Kedua: Payload, Suhu, Rute Aktif, & Validitas Pose -->
          <div class="mt-3 grid grid-cols-1 gap-3 sm:grid-cols-3">
            <div class="flex items-center justify-between rounded-lg border border-slate-800 bg-slate-950/60 px-3 py-2">
              <div>
                <div class="text-[11px] text-slate-400">Muatan Tray (Load Cell)</div>
                <div class="text-sm font-bold text-white">{{ appStore.agv.payload?.weight_g ?? '—' }} g</div>
              </div>
              <span
                class="rounded px-2 py-0.5 text-[10px] font-bold"
                :class="
                  (appStore.agv.payload?.weight_g ?? 0) > PAYLOAD_MAX_G
                    ? 'bg-rose-950 text-rose-300 border border-rose-700'
                    : appStore.agv.payload?.present
                      ? 'bg-sky-950 text-sky-300 border border-sky-700'
                      : 'bg-slate-800 text-slate-400'
                "
              >
                {{
                  (appStore.agv.payload?.weight_g ?? 0) > PAYLOAD_MAX_G
                    ? 'OVERWEIGHT!'
                    : appStore.agv.payload?.present
                      ? 'ADA MUATAN'
                      : 'KOSONG'
                }}
              </span>
            </div>

            <div class="flex items-center justify-between rounded-lg border border-slate-800 bg-slate-950/60 px-3 py-2">
              <div>
                <div class="text-[11px] text-slate-400">Suhu Driver / Baterai</div>
                <div class="text-sm font-bold text-white">
                  {{ fmt(appStore.agv.temp_c?.driver, 1) }}°C /
                  {{ fmt(appStore.agv.temp_c?.battery, 1) }}°C
                </div>
              </div>
              <span class="text-xs text-slate-400">RSSI {{ appStore.agv.rssi_dbm ?? '—' }} dBm</span>
            </div>

            <div class="flex items-center justify-between rounded-lg border border-slate-800 bg-slate-950/60 px-3 py-2">
              <div class="truncate">
                <div class="text-[11px] text-slate-400">Rute Aktif</div>
                <div class="truncate text-xs font-bold text-cyan-300">
                  {{ appStore.agv.route?.length ? appStore.agv.route.join(' → ') : 'Standby' }}
                </div>
              </div>
              <span
                class="rounded px-2 py-0.5 text-[10px] font-bold"
                :class="
                  appStore.agv.pose_valid
                    ? 'bg-emerald-950 text-emerald-300'
                    : 'bg-rose-950 text-rose-300'
                "
              >
                {{ appStore.agv.pose_valid ? 'POSE VALID' : 'POSE UNKNOWN' }}
              </span>
            </div>
          </div>
        </div>

        <!-- 2. Panel Kontrol Supervisory & Pemilihan Mode -->
        <div class="rounded-xl border border-slate-800 bg-slate-900/90 p-4 shadow-lg space-y-4">
          <div class="flex flex-wrap items-center justify-between gap-2 border-b border-slate-800 pb-2.5">
            <h2 class="text-sm font-bold uppercase tracking-wider text-slate-200">
              Kontrol Supervisory &amp; Operasi Stasiun
            </h2>
            <span class="text-xs text-slate-400">
              Peran Aktif: <b class="uppercase text-emerald-400">{{ appStore.role }}</b>
            </span>
          </div>

          <!-- Tombol Aksi Utama: Start, Pause, Resume, Stop, Reset Fault -->
          <div class="flex flex-wrap items-center gap-2">
            <button
              type="button"
              :disabled="!canOperate"
              class="rounded-lg bg-emerald-600 px-3.5 py-2 text-xs font-bold text-white transition hover:bg-emerald-500 disabled:opacity-40"
              @click="dispatchCmd('start', {}, 'Start')"
            >
              ▶ Start
            </button>
            <button
              type="button"
              :disabled="!canOperate"
              class="rounded-lg bg-amber-600 px-3.5 py-2 text-xs font-bold text-white transition hover:bg-amber-500 disabled:opacity-40"
              @click="dispatchCmd('pause', {}, 'Pause')"
            >
              ⏸ Pause
            </button>
            <button
              type="button"
              :disabled="!canOperate"
              class="rounded-lg bg-sky-600 px-3.5 py-2 text-xs font-bold text-white transition hover:bg-sky-500 disabled:opacity-40"
              @click="dispatchCmd('resume', {}, 'Resume')"
            >
              ⏯ Resume
            </button>
            <button
              type="button"
              :disabled="!canOperate"
              class="rounded-lg bg-rose-600 px-3.5 py-2 text-xs font-bold text-white transition hover:bg-rose-500 disabled:opacity-40"
              @click="dispatchCmd('stop', {}, 'Safe Stop')"
            >
              ⏹ Stop
            </button>
            <button
              type="button"
              :disabled="!canOperate"
              class="rounded-lg border border-emerald-500/60 bg-emerald-950/60 px-3.5 py-2 text-xs font-bold text-emerald-300 transition hover:bg-emerald-900/60 disabled:opacity-40"
              @click="dispatchCmd('reset_fault', {}, 'Reset Fault')"
            >
              ↻ Reset Fault
            </button>

            <!-- Tombol Konfirmasi Stasiun (LOADING / UNLOADING) -->
            <button
              type="button"
              :disabled="!canOperate"
              class="ml-auto rounded-lg px-3.5 py-2 text-xs font-bold transition disabled:opacity-40"
              :class="
                appStore.agv.substate === 'LOADING' || appStore.agv.step === 'LOADING'
                  ? 'bg-cyan-500 text-slate-950 animate-pulse shadow-lg shadow-cyan-500/30'
                  : 'bg-slate-800 text-cyan-300 hover:bg-slate-700'
              "
              @click="dispatchCmd('confirm_loaded', {}, 'Konfirmasi Loaded')"
            >
              📦 Konfirmasi Loaded
            </button>
            <button
              type="button"
              :disabled="!canOperate"
              class="rounded-lg px-3.5 py-2 text-xs font-bold transition disabled:opacity-40"
              :class="
                appStore.agv.substate === 'UNLOADING' || appStore.agv.step === 'UNLOADING'
                  ? 'bg-teal-400 text-slate-950 animate-pulse shadow-lg shadow-teal-400/30'
                  : 'bg-slate-800 text-teal-300 hover:bg-slate-700'
              "
              @click="dispatchCmd('confirm_unloaded', {}, 'Konfirmasi Unloaded')"
            >
              📤 Konfirmasi Unloaded
            </button>
          </div>

          <!-- Pemilih Mode Operasi (Terkunci Saat AGV Bergerak - FR-40) & Form Set Pose -->
          <div class="grid grid-cols-1 gap-3 pt-1 md:grid-cols-2">
            <!-- Selector Mode -->
            <div class="rounded-lg border border-slate-800 bg-slate-950/70 p-3">
              <div class="mb-2 flex items-center justify-between">
                <span class="text-xs font-semibold text-slate-300">Mode Operasi AGV</span>
                <span v-if="isMovingLocked" class="text-[10px] font-bold text-amber-400">
                  🔒 Terkunci saat MOVING (FR-40)
                </span>
              </div>
              <div class="grid grid-cols-4 gap-1.5">
                <button
                  v-for="m in MODES"
                  :key="m"
                  type="button"
                  :disabled="!canOperate || isMovingLocked"
                  class="rounded-md px-2 py-1.5 text-[11px] font-bold transition disabled:opacity-40"
                  :class="
                    appStore.agv.mode === m
                      ? 'bg-emerald-600 text-white shadow'
                      : 'bg-slate-800 text-slate-300 hover:bg-slate-700'
                  "
                  @click="handleModeChange(m)"
                >
                  {{ m }}
                </button>
              </div>
            </div>

            <!-- Form Set Pose (FR-32..FR-34) -->
            <div class="rounded-lg border border-slate-800 bg-slate-950/70 p-3">
              <div class="mb-2 text-xs font-semibold text-slate-300">
                Inisialisasi Pose (`set_pose` — Node &amp; Arah Edge)
              </div>
              <div class="flex items-center gap-2">
                <select
                  v-model="poseNode"
                  class="rounded-lg border border-slate-700 bg-slate-900 px-2.5 py-1.5 text-xs text-white"
                >
                  <option v-for="n in ALL_NODES" :key="n" :value="n">Node {{ n }}</option>
                </select>
                <select
                  v-model="poseFacingEdge"
                  class="rounded-lg border border-slate-700 bg-slate-900 px-2.5 py-1.5 text-xs text-white"
                >
                  <option v-for="e in ALL_EDGES" :key="e" :value="e">Edge {{ e }}</option>
                </select>
                <button
                  type="button"
                  :disabled="!canOperate"
                  class="rounded-lg bg-sky-600 px-3 py-1.5 text-xs font-bold text-white hover:bg-sky-500 disabled:opacity-40"
                  @click="handleSetPose"
                >
                  Set Pose
                </button>
              </div>
            </div>
          </div>

          <!-- 3. Panel Kontekstual Berdasarkan Mode Aktif -->
          <!-- Mode MANUAL: D-Pad Deadman 10 Hz -->
          <div
            v-if="appStore.agv.mode === 'MANUAL'"
            class="rounded-lg border border-purple-500/40 bg-purple-950/20 p-3"
          >
            <div class="mb-2 flex items-center justify-between">
              <span class="text-xs font-bold text-purple-300">
                🕹 Kontrol Manual Deadman (10 Hz saat ditahan, 0 saat dilepas — Maks {{ manualMaxMs.toFixed(2) }} m/s)
              </span>
              <span class="text-[11px] text-purple-200/80">
                Tahan tombol layar atau W/A/S/D
              </span>
            </div>
            <div class="flex flex-wrap items-center justify-center gap-3 py-1">
              <button
                type="button"
                class=" select-none rounded-lg border border-purple-500/50 bg-slate-900 px-4 py-2.5 text-xs font-bold text-white active:bg-purple-600"
                @mousedown="startManualDeadman('LEFT')"
                @mouseup="stopManualDeadman(true)"
                @mouseleave="stopManualDeadman(true)"
                @touchstart.prevent="startManualDeadman('LEFT')"
                @touchend.prevent="stopManualDeadman(true)"
              >
                ↺ Putar Kiri (A)
              </button>
              <button
                type="button"
                class="select-none rounded-lg border border-purple-500/50 bg-slate-900 px-5 py-2.5 text-xs font-bold text-white active:bg-purple-600"
                @mousedown="startManualDeadman('FORWARD')"
                @mouseup="stopManualDeadman(true)"
                @mouseleave="stopManualDeadman(true)"
                @touchstart.prevent="startManualDeadman('FORWARD')"
                @touchend.prevent="stopManualDeadman(true)"
              >
                ▲ Maju {{ manualMaxMs.toFixed(2) }} m/s (W)
              </button>
              <button
                type="button"
                class="select-none rounded-lg border border-purple-500/50 bg-slate-900 px-4 py-2.5 text-xs font-bold text-white active:bg-purple-600"
                @mousedown="startManualDeadman('BACKWARD')"
                @mouseup="stopManualDeadman(true)"
                @mouseleave="stopManualDeadman(true)"
                @touchstart.prevent="startManualDeadman('BACKWARD')"
                @touchend.prevent="stopManualDeadman(true)"
              >
                ▼ Mundur Maks 5cm (S)
              </button>
              <button
                type="button"
                class="select-none rounded-lg border border-purple-500/50 bg-slate-900 px-4 py-2.5 text-xs font-bold text-white active:bg-purple-600"
                @mousedown="startManualDeadman('RIGHT')"
                @mouseup="stopManualDeadman(true)"
                @mouseleave="stopManualDeadman(true)"
                @touchstart.prevent="startManualDeadman('RIGHT')"
                @touchend.prevent="stopManualDeadman(true)"
              >
                ↻ Putar Kanan (D)
              </button>
            </div>
          </div>

          <!-- Mode SEMI_AUTO: Editor Antrean Node (FR-52 s/d FR-57) -->
          <div
            v-if="appStore.agv.mode === 'SEMI_AUTO'"
            class="rounded-lg border border-sky-500/40 bg-sky-950/20 p-3 space-y-2"
          >
            <div class="flex items-center justify-between">
              <span class="text-xs font-bold text-sky-300">
                📋 Editor Antrean Node Mode SEMI_AUTO (FR-52..FR-57)
              </span>
              <span class="text-xs text-slate-300">
                Antrean Aktif:
                <b class="text-sky-300">
                  {{ appStore.agv.semi_auto_queue?.length ? appStore.agv.semi_auto_queue.join(' → ') : '(Kosong)' }}
                </b>
              </span>
            </div>

            <div class="flex flex-wrap items-center gap-2">
              <input
                v-model="semiQueuePreset"
                type="text"
                placeholder="A,B,C,F,I"
                class="rounded-lg border border-slate-700 bg-slate-950 px-3 py-1.5 text-xs text-white"
              />
              <button
                type="button"
                :disabled="!canOperate"
                class="rounded-lg bg-sky-600 px-3 py-1.5 text-xs font-bold text-white hover:bg-sky-500 disabled:opacity-40"
                @click="handleQueueSet"
              >
                Set Antrean (`queue_set`)
              </button>

              <select
                v-model="semiNodeToAdd"
                class="rounded-lg border border-slate-700 bg-slate-950 px-2.5 py-1.5 text-xs text-white"
              >
                <option v-for="n in ALL_NODES" :key="n" :value="n">Node {{ n }}</option>
              </select>
              <button
                type="button"
                :disabled="!canOperate"
                class="rounded-lg bg-emerald-600 px-3 py-1.5 text-xs font-bold text-white hover:bg-emerald-500 disabled:opacity-40"
                @click="handleQueueAppend"
              >
                + Append (`queue_append`)
              </button>
              <button
                type="button"
                :disabled="!canOperate"
                class="rounded-lg bg-rose-600 px-3 py-1.5 text-xs font-bold text-white hover:bg-rose-500 disabled:opacity-40"
                @click="handleQueueClear"
              >
                Clear (`queue_clear`)
              </button>
            </div>
          </div>
        </div>
      </div>
    </div>

    <!-- Panel Editor Parameter Perilaku (Tampil Otomatis di Mode MAINTENANCE atau dapat dibuka - FR-28) -->
    <div
      v-if="appStore.agv.mode === 'MAINTENANCE'"
      class="rounded-xl border border-amber-500/40 bg-slate-900/95 p-4 shadow-lg space-y-4"
    >
      <div class="flex flex-wrap items-center justify-between gap-2 border-b border-slate-800 pb-2.5">
        <div>
          <h2 class="text-sm font-bold uppercase tracking-wider text-amber-300">
            🔧 Editor Parameter Perilaku AGV — Mode MAINTENANCE (FR-28)
          </h2>
          <p class="text-xs text-slate-400">
            Kelas O (Operasional: Operator/Engineer), Kelas S (Safety: Hanya Engineer di mode MAINTENANCE), Kelas A (Batas Absolut Firmware: Read-Only)
          </p>
        </div>
      </div>

      <div class="grid grid-cols-1 gap-4 lg:grid-cols-3">
        <!-- Kelas O (Operasional) -->
        <div class="rounded-lg border border-slate-800 bg-slate-950/70 p-3">
          <h3 class="mb-2 text-xs font-bold uppercase text-emerald-400">
            Kelas O — Parameter Operasional ({{ groupedParams.O.length }})
          </h3>
          <div class="space-y-2 max-h-64 overflow-y-auto pr-1">
            <div
              v-for="p in groupedParams.O"
              :key="p.key"
              class="flex items-center justify-between gap-2 rounded border border-slate-800/80 bg-slate-900/70 px-2.5 py-1.5 text-xs"
            >
              <div>
                <div class="font-semibold text-slate-200">{{ p.key }}</div>
                <div class="text-[10px] text-slate-400">Min: {{ p.min }} {{ p.unit }}</div>
              </div>
              <div class="flex items-center gap-1.5">
                <input
                  v-model.number="editedParams[p.key]"
                  type="number"
                  step="any"
                  class="w-20 rounded border border-slate-700 bg-slate-950 px-2 py-1 text-right text-xs text-white"
                />
                <button
                  type="button"
                  :disabled="!canOperate"
                  class="rounded bg-emerald-600 px-2 py-1 text-[11px] font-bold text-white hover:bg-emerald-500 disabled:opacity-40"
                  @click="handleSaveParam(p)"
                >
                  Simpan
                </button>
              </div>
            </div>
          </div>
        </div>

        <!-- Kelas S (Safety) -->
        <div class="rounded-lg border border-slate-800 bg-slate-950/70 p-3">
          <h3 class="mb-2 text-xs font-bold uppercase text-amber-400">
            Kelas S — Parameter Safety (Hanya Engineer) ({{ groupedParams.S.length }})
          </h3>
          <div class="space-y-2 max-h-64 overflow-y-auto pr-1">
            <div
              v-for="p in groupedParams.S"
              :key="p.key"
              class="flex items-center justify-between gap-2 rounded border border-slate-800/80 bg-slate-900/70 px-2.5 py-1.5 text-xs"
            >
              <div>
                <div class="font-semibold text-slate-200">{{ p.key }}</div>
                <div class="text-[10px] text-slate-400">Min: {{ p.min }} {{ p.unit }}</div>
              </div>
              <div class="flex items-center gap-1.5">
                <input
                  v-model.number="editedParams[p.key]"
                  type="number"
                  step="any"
                  :disabled="!isEngineer"
                  class="w-20 rounded border border-slate-700 bg-slate-950 px-2 py-1 text-right text-xs text-white disabled:opacity-50"
                />
                <button
                  type="button"
                  :disabled="!isEngineer"
                  class="rounded bg-amber-600 px-2 py-1 text-[11px] font-bold text-white hover:bg-amber-500 disabled:opacity-40"
                  @click="handleSaveParam(p)"
                >
                  Simpan
                </button>
              </div>
            </div>
          </div>
        </div>

        <!-- Kelas A (Batas Absolut Firmware - Read Only) -->
        <div class="rounded-lg border border-slate-800 bg-slate-950/70 p-3">
          <h3 class="mb-2 text-xs font-bold uppercase text-rose-400">
            Kelas A — Batas Absolut Firmware (Read-Only) ({{ groupedParams.A.length }})
          </h3>
          <div class="space-y-2 max-h-64 overflow-y-auto pr-1">
            <div
              v-for="p in groupedParams.A"
              :key="p.key"
              class="flex items-center justify-between gap-2 rounded border border-slate-800/80 bg-slate-900/40 px-2.5 py-1.5 text-xs"
            >
              <div>
                <div class="font-semibold text-slate-300">{{ p.key }}</div>
                <div class="text-[10px] text-slate-500">{{ p.description || 'Konstanta Firmware' }}</div>
              </div>
              <span class="rounded bg-slate-800 px-2.5 py-1 font-mono text-xs text-slate-300">
                {{ p.value }} {{ p.unit }}
              </span>
            </div>
          </div>
        </div>
      </div>
    </div>

    <!-- 4. Panel Alarm Aktif & Riwayat Alarm -->
    <div class="rounded-xl border border-slate-800 bg-slate-900/90 p-4 shadow-lg">
      <div class="mb-3 flex flex-wrap items-center justify-between gap-2 border-b border-slate-800 pb-2.5">
        <div class="flex items-center gap-3">
          <h2 class="text-sm font-bold uppercase tracking-wider text-slate-200">
            Manajemen Alarm SCADA
          </h2>
          <span
            class="rounded-full px-2.5 py-0.5 text-xs font-bold"
            :class="
              appStore.activeAlarms.length > 0
                ? 'bg-rose-950 text-rose-300 border border-rose-700'
                : 'bg-emerald-950 text-emerald-300 border border-emerald-700'
            "
          >
            {{ appStore.activeAlarms.length }} Alarm Aktif
          </span>
        </div>

        <div class="flex gap-1.5">
          <button
            type="button"
            class="rounded-lg px-3 py-1 text-xs font-semibold transition"
            :class="
              alarmTab === 'active'
                ? 'bg-slate-800 text-white border border-slate-700'
                : 'text-slate-400 hover:text-white'
            "
            @click="alarmTab = 'active'"
          >
            Alarm Aktif ({{ appStore.activeAlarms.length }})
          </button>
          <button
            type="button"
            class="rounded-lg px-3 py-1 text-xs font-semibold transition"
            :class="
              alarmTab === 'history'
                ? 'bg-slate-800 text-white border border-slate-700'
                : 'text-slate-400 hover:text-white'
            "
            @click="alarmTab = 'history'"
          >
            Riwayat Alarm ({{ appStore.alarmHistory.length }})
          </button>
        </div>
      </div>

      <div class="overflow-x-auto">
        <table class="w-full text-left text-xs">
          <thead class="border-b border-slate-800 text-[11px] uppercase text-slate-400">
            <tr>
              <th class="py-2 px-3">ID Alarm</th>
              <th class="py-2 px-3">Kode</th>
              <th class="py-2 px-3">Severity</th>
              <th class="py-2 px-3">Sumber</th>
              <th class="py-2 px-3">Waktu</th>
              <th class="py-2 px-3">Status</th>
              <th class="py-2 px-3 text-right">Aksi</th>
            </tr>
          </thead>
          <tbody class="divide-y divide-slate-800/60">
            <tr
              v-for="al in alarmTab === 'active' ? appStore.activeAlarms : appStore.alarmHistory"
              :key="al.alarm_id"
              class="hover:bg-slate-800/40"
            >
              <td class="py-2 px-3 font-mono font-semibold text-slate-200">{{ al.alarm_id }}</td>
              <td class="py-2 px-3 font-bold text-white">
                {{ al.code }}
                <span v-if="al.code === 'BUMPER' && al.data?.side" class="font-normal text-slate-300">
                  (sisi: {{ al.data.side }})
                </span>
              </td>
              <td class="py-2 px-3">
                <span
                  class="rounded px-2 py-0.5 text-[10px] font-bold uppercase"
                  :class="{
                    'bg-rose-950 text-rose-300 border border-rose-700': al.severity === 'CRITICAL',
                    'bg-amber-950 text-amber-300 border border-amber-700': al.severity === 'WARNING',
                    'bg-sky-950 text-sky-300 border border-sky-700': al.severity === 'INFO',
                  }"
                >
                  {{ al.severity }}
                </span>
              </td>
              <td class="py-2 px-3 uppercase text-slate-300">{{ al.origin || 'STM32' }}</td>
              <td class="py-2 px-3 text-slate-400">{{ formatTs(al.ts || al.raised_at) }}</td>
              <td class="py-2 px-3">
                <span
                  class="rounded px-2 py-0.5 text-[10px] font-semibold"
                  :class="
                    al.active
                      ? 'bg-rose-950/70 text-rose-300'
                      : 'bg-slate-800 text-slate-400'
                  "
                >
                  {{ al.active ? 'ACTIVE' : 'CLEARED' }}
                </span>
                <span v-if="al.acked || al.ack_by || al.acked_by" class="ml-1 text-[10px] text-emerald-400">
                  (Acked by {{ al.ack_by || al.acked_by }})
                </span>
              </td>
              <td class="py-2 px-3 text-right">
                <button
                  v-if="!(al.acked || al.ack_by || al.acked_by)"
                  type="button"
                  :disabled="!canOperate"
                  class="rounded bg-sky-600 px-2.5 py-1 text-[11px] font-semibold text-white hover:bg-sky-500 disabled:opacity-40"
                  @click="handleAckAlarm(al.alarm_id)"
                >
                  Acknowledge
                </button>
                <span v-else class="text-[11px] text-slate-500">Selesai</span>
              </td>
            </tr>
            <tr
              v-if="(alarmTab === 'active' ? appStore.activeAlarms : appStore.alarmHistory).length === 0"
            >
              <td colspan="7" class="py-6 text-center text-xs text-slate-500">
                Tidak ada data alarm pada tab ini.
              </td>
            </tr>
          </tbody>
        </table>
      </div>
    </div>
  </div>
</template>

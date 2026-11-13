<script setup lang="ts">
import { computed, ref } from 'vue'
import {
  appStore,
  cancelExistingWorkOrder,
  cancelMissionById,
  completeStationProcessStep,
  createAdhocMission,
  createAndReleaseWorkOrder,
  refreshMesData,
  releaseExistingWorkOrder,
  showToast,
} from '../services/api'
import type { ProductionUnit, UnitStepItem } from '../types/agv'

const woTemplate = ref('PRODUK-STD')
const woQty = ref(2)
const creatingWo = ref(false)

// Form Mission Transport Ad-Hoc
const adhocFrom = ref('A')
const adhocTo = ref('C')

const canOperate = computed(() => appStore.role === 'operator' || appStore.role === 'engineer')

// Cari seluruh langkah proses di Stasiun C (Proses 1) dan Stasiun G (Proses 2) yang sedang menunggu penyelesaian
interface StationWipEntry {
  woId: string
  unitId: string
  unitIndex: number
  step: UnitStepItem
}

const stationCWip = computed<StationWipEntry[]>(() => {
  return collectStationWip('C')
})

const stationGWip = computed<StationWipEntry[]>(() => {
  return collectStationWip('G')
})

function collectStationWip(stationId: string): StationWipEntry[] {
  const list: StationWipEntry[] = []
  for (const wo of appStore.workOrders) {
    if (!wo.units) continue
    for (const u of wo.units) {
      if (!u.steps) continue
      for (const s of u.steps) {
        if (
          s.type === 'process' &&
          s.station === stationId &&
          (s.status === 'WAITING_PROCESS' || s.status === 'IN_PROGRESS')
        ) {
          list.push({
            woId: wo.wo_id,
            unitId: u.unit_id,
            unitIndex: u.unit_index || u.index,
            step: s,
          })
        }
      }
    }
  }
  return list
}

const activeQueueMissions = computed(() => {
  return appStore.missions.filter(
    (m) => m.status !== 'COMPLETED' && m.status !== 'FAILED' && m.status !== 'CANCELLED',
  )
})

const completedOrHistoryMissions = computed(() => {
  return [...appStore.missions].sort((a, b) => (b.created_at || 0) - (a.created_at || 0))
})

function unitProgressPct(unit: ProductionUnit): number {
  if (!unit.steps || unit.steps.length === 0) return 0
  const doneCount = unit.steps.filter((s) => s.status === 'COMPLETED').length
  return Math.round((doneCount / unit.steps.length) * 100)
}

async function handleCreateAndReleaseWo(autoRelease: boolean) {
  if (!canOperate.value) {
    showToast('Peran viewer tidak diizinkan membuat Work Order', 'error')
    return
  }
  creatingWo.value = true
  try {
    await createAndReleaseWorkOrder(woTemplate.value, Math.max(1, woQty.value), autoRelease)
  } catch (err: unknown) {
    showToast(err instanceof Error ? err.message : 'Gagal membuat Work Order', 'error')
  } finally {
    creatingWo.value = false
  }
}

async function handleCompleteProcessStep(stepId: string) {
  if (!canOperate.value) return
  try {
    await completeStationProcessStep(stepId)
  } catch (err: unknown) {
    showToast(err instanceof Error ? err.message : 'Gagal menyelesaikan proses stasiun', 'error')
  }
}

async function handleCreateAdhocMission() {
  if (!canOperate.value) return
  if (adhocFrom.value === adhocTo.value) {
    showToast('Node asal dan tujuan tidak boleh sama', 'error')
    return
  }
  try {
    await createAdhocMission(adhocFrom.value, adhocTo.value)
  } catch (err: unknown) {
    showToast(err instanceof Error ? err.message : 'Gagal membuat mission', 'error')
  }
}

// KPI bernilai null bila belum ada data: tampilkan "—", jangan 0 % atau 100 %
function pct(val?: number | null): string {
  if (typeof val !== 'number' || !Number.isFinite(val)) return '—'
  return `${(val * 100).toFixed(1)}%`
}
</script>

<template>
  <div class="space-y-5">
    <!-- 1. Dashboard KPI & OEE AGV (Bagian 11 Kontrak Protokol) -->
    <div class="rounded-xl border border-slate-800 bg-slate-900/90 p-4 shadow-lg">
      <div class="mb-3 flex flex-wrap items-center justify-between gap-2 border-b border-slate-800 pb-2.5">
        <div>
          <h2 class="text-sm font-bold uppercase tracking-wider text-slate-200">
            Dashboard KPI &amp; OEE AGV (Bagian 11 Kontrak Protokol)
            <span
              v-if="appStore.source === 'sim'"
              class="ml-2 rounded-full border border-fuchsia-500 bg-fuchsia-950 px-2.5 py-0.5 text-xs font-extrabold normal-case text-fuchsia-200"
            >
              DATA SIMULASI
            </span>
          </h2>
          <p class="text-xs text-slate-400">
            OEE = Availability (A) × Performance (P) × Quality (Q) beserta metrik waktu siklus &amp; throughput.
            Sumber data: <b>{{ appStore.source === 'sim' ? 'simulator Unity' : 'AGV nyata' }}</b> (tidak pernah dicampur).
            Acuan Performance: ETA teori tetap.
          </p>
        </div>

        <button
          type="button"
          class="rounded-lg border border-slate-700 bg-slate-800 px-3 py-1.5 text-xs font-semibold text-slate-200 hover:bg-slate-700"
          @click="refreshMesData()"
        >
          ↻ Refresh KPI
        </button>
      </div>

      <div class="grid grid-cols-2 gap-3 sm:grid-cols-3 lg:grid-cols-6">
        <!-- Kartu Utama OEE (A x P x Q) -->
        <div class="rounded-lg border border-emerald-500/40 bg-emerald-950/20 p-3">
          <div class="text-[11px] font-bold uppercase text-emerald-300">OEE AGV (A × P × Q)</div>
          <div class="mt-1 text-2xl font-extrabold text-white">
            {{ pct(appStore.kpi.oee) }}
          </div>
          <div class="mt-1 text-[11px] text-emerald-200/90">
            A:{{ pct(appStore.kpi.availability) }} · P:{{ pct(appStore.kpi.performance) }} · Q:{{ pct(appStore.kpi.quality) }}
          </div>
          <div v-if="appStore.kpi.oee == null" class="mt-1 text-[11px] font-semibold text-amber-300">
            belum ada data
          </div>
        </div>

        <!-- Cycle Time (CT_m) -->
        <div class="rounded-lg border border-slate-800 bg-slate-950/80 p-3">
          <div class="text-[11px] font-medium text-slate-400">Cycle Time Rata-rata (CTₘ)</div>
          <div class="mt-1 text-xl font-extrabold text-cyan-400">
            {{ (appStore.kpi.ct_m_s ?? 0).toFixed(1) }} s
          </div>
          <div class="mt-1 text-[11px] text-slate-400">
            {{ appStore.kpi.counts?.missions_completed ?? 0 }} mission selesai
          </div>
        </div>

        <!-- Lead Time Unit (LT_u) -->
        <div class="rounded-lg border border-slate-800 bg-slate-950/80 p-3">
          <div class="text-[11px] font-medium text-slate-400">Lead Time Unit (LTᵤ)</div>
          <div class="mt-1 text-xl font-extrabold text-sky-400">
            {{ (appStore.kpi.lt_u_s ?? 0).toFixed(1) }} s
          </div>
          <div class="mt-1 text-[11px] text-slate-400">
            {{ appStore.kpi.counts?.units_completed ?? 0 }} unit selesai penuh
          </div>
        </div>

        <!-- Queue Time (Q_m) -->
        <div class="rounded-lg border border-slate-800 bg-slate-950/80 p-3">
          <div class="text-[11px] font-medium text-slate-400">Queue Time (Qₘ)</div>
          <div class="mt-1 text-xl font-extrabold text-amber-400">
            {{ (appStore.kpi.q_m_s ?? 0).toFixed(1) }} s
          </div>
          <div class="mt-1 text-[11px] text-slate-400">Waktu tunggu di antrean FIFO</div>
        </div>

        <!-- Throughput (R_p) -->
        <div class="rounded-lg border border-slate-800 bg-slate-950/80 p-3">
          <div class="text-[11px] font-medium text-slate-400">Throughput (Rₚ)</div>
          <div class="mt-1 text-xl font-extrabold text-purple-400">
            {{ (appStore.kpi.r_p_unit_per_hour ?? 0).toFixed(2) }}
            <span class="text-xs font-normal text-slate-400">unit/jam</span>
          </div>
          <div class="mt-1 text-[11px] text-slate-400">Laju produksi aktual</div>
        </div>

        <!-- Utilisasi (U) -->
        <div class="rounded-lg border border-slate-800 bg-slate-950/80 p-3">
          <div class="text-[11px] font-medium text-slate-400">Utilisasi AGV (U)</div>
          <div class="mt-1 text-xl font-extrabold text-teal-400">
            {{ pct(appStore.kpi.utilization) }}
          </div>
          <div class="mt-1 text-[11px] text-slate-400">
            Downtime: {{ (appStore.kpi.t_downtime_s ?? 0).toFixed(1) }} s
          </div>
        </div>
      </div>
    </div>

    <!-- 2. Grid Tengah: Work Order Manager (Kiri) & Station WIP + Mission Queue (Kanan) -->
    <div class="grid grid-cols-1 gap-4 lg:grid-cols-12">
      <!-- Kolom Kiri (6/12): Work Order Manager -->
      <div class="rounded-xl border border-slate-800 bg-slate-900/90 p-4 shadow-lg lg:col-span-6 space-y-4">
        <div class="border-b border-slate-800 pb-2.5">
          <h2 class="text-sm font-bold uppercase tracking-wider text-slate-200">
            Work Order Manager (`PRODUK-STD`)
          </h2>
          <p class="text-xs text-slate-400">
            Alur: 1. Transport A→C · 2. Proses C · 3. Transport C→G · 4. Proses G · 5. Transport G→I
          </p>
        </div>

        <!-- Form Buat & Release Work Order Baru -->
        <div class="flex flex-wrap items-end gap-3 rounded-lg border border-slate-800 bg-slate-950/70 p-3">
          <div>
            <label class="block text-[11px] font-medium text-slate-400">Template Proses</label>
            <select
              v-model="woTemplate"
              class="mt-1 rounded-lg border border-slate-700 bg-slate-900 px-3 py-1.5 text-xs text-white"
            >
              <option value="PRODUK-STD">PRODUK-STD (A → C → G → I)</option>
            </select>
          </div>

          <div>
            <label class="block text-[11px] font-medium text-slate-400">Jumlah Unit (Qty)</label>
            <input
              v-model.number="woQty"
              type="number"
              min="1"
              max="20"
              class="mt-1 w-20 rounded-lg border border-slate-700 bg-slate-900 px-3 py-1.5 text-xs text-white"
            />
          </div>

          <button
            type="button"
            :disabled="!canOperate || creatingWo"
            class="rounded-lg bg-emerald-600 px-4 py-1.5 text-xs font-bold text-white transition hover:bg-emerald-500 disabled:opacity-40"
            @click="handleCreateAndReleaseWo(true)"
          >
            🚀 Buat &amp; Release WO
          </button>

          <button
            type="button"
            :disabled="!canOperate || creatingWo"
            class="rounded-lg border border-slate-700 bg-slate-800 px-3 py-1.5 text-xs font-semibold text-slate-200 hover:bg-slate-700 disabled:opacity-40"
            @click="handleCreateAndReleaseWo(false)"
          >
            Simpan Draft
          </button>
        </div>

        <!-- Daftar Work Order & Progress Bar Setiap Unit -->
        <div class="space-y-3 max-h-[420px] overflow-y-auto pr-1">
          <div
            v-for="wo in appStore.workOrders"
            :key="wo.wo_id"
            class="rounded-lg border border-slate-800 bg-slate-950/80 p-3 space-y-2.5"
          >
            <div class="flex flex-wrap items-center justify-between gap-2">
              <div class="flex items-center gap-2">
                <span class="text-sm font-extrabold text-white">{{ wo.wo_id }}</span>
                <span class="rounded bg-slate-800 px-2 py-0.5 text-[11px] text-slate-300">
                  {{ wo.template }} ({{ wo.qty }} Unit)
                </span>
                <span
                  class="rounded px-2 py-0.5 text-[10px] font-bold uppercase"
                  :class="{
                    'bg-slate-800 text-slate-300': wo.status === 'DRAFT',
                    'bg-sky-950 text-sky-300 border border-sky-700':
                      wo.status === 'RELEASED' || wo.status === 'IN_PROGRESS',
                    'bg-emerald-950 text-emerald-300 border border-emerald-700': wo.status === 'COMPLETED',
                    'bg-rose-950 text-rose-300 border border-rose-700': wo.status === 'CANCELLED',
                  }"
                >
                  {{ wo.status }}
                </span>
              </div>

              <div class="flex items-center gap-1.5">
                <button
                  v-if="wo.status === 'DRAFT'"
                  type="button"
                  :disabled="!canOperate"
                  class="rounded bg-emerald-600 px-2.5 py-1 text-[11px] font-bold text-white hover:bg-emerald-500 disabled:opacity-40"
                  @click="releaseExistingWorkOrder(wo.wo_id)"
                >
                  Release WO
                </button>
                <button
                  v-if="wo.status !== 'COMPLETED' && wo.status !== 'CANCELLED'"
                  type="button"
                  :disabled="!canOperate"
                  class="rounded bg-rose-700/80 px-2.5 py-1 text-[11px] font-semibold text-white hover:bg-rose-600 disabled:opacity-40"
                  @click="cancelExistingWorkOrder(wo.wo_id)"
                >
                  Cancel
                </button>
              </div>
            </div>

            <!-- Progress Setiap Unit di dalam WO -->
            <div v-if="wo.units && wo.units.length > 0" class="space-y-2 pt-1">
              <div
                v-for="u in wo.units"
                :key="u.unit_id"
                class="rounded border border-slate-800/90 bg-slate-900/70 p-2"
              >
                <div class="mb-1 flex items-center justify-between text-xs">
                  <span class="font-bold text-slate-200">{{ u.unit_id }}</span>
                  <span class="text-[11px] text-slate-400">
                    Status: <b class="text-cyan-300">{{ u.status }}</b> ({{ unitProgressPct(u) }}%)
                  </span>
                </div>

                <!-- Progress Bar -->
                <div class="h-2 w-full overflow-hidden rounded-full bg-slate-800">
                  <div
                    class="h-full bg-gradient-to-r from-sky-500 to-emerald-500 transition-all duration-300"
                    :style="{ width: `${unitProgressPct(u)}%` }"
                  ></div>
                </div>

                <!-- 5 Tahap Unit -->
                <div class="mt-2 grid grid-cols-5 gap-1 text-center text-[10px]">
                  <div
                    v-for="st in u.steps"
                    :key="st.step_id"
                    class="rounded px-1 py-1 font-medium"
                    :class="{
                      'bg-emerald-950/90 text-emerald-300 border border-emerald-700/60':
                        st.status === 'COMPLETED',
                      'bg-amber-950/90 text-amber-300 border border-amber-600 animate-pulse':
                        st.status === 'WAITING_PROCESS' || st.status === 'IN_TRANSIT' || st.status === 'QUEUED',
                      'bg-slate-800/70 text-slate-500': st.status === 'PENDING',
                    }"
                  >
                    <div>
                      {{ st.type === 'transport' ? `${st.from}→${st.to}` : `Proses ${st.station}` }}
                    </div>
                    <div class="text-[9px] opacity-80">{{ st.status }}</div>
                  </div>
                </div>
              </div>
            </div>
          </div>

          <div
            v-if="appStore.workOrders.length === 0"
            class="py-8 text-center text-xs text-slate-500"
          >
            Belum ada Work Order. Buat &amp; Release Work Order baru di atas untuk memulai siklus produksi.
          </div>
        </div>
      </div>

      <!-- Kolom Kanan (6/12): Panel Stasiun Proses (WIP) & Antrean Mission FIFO -->
      <div class="space-y-4 lg:col-span-6">
        <!-- Panel Stasiun Proses C & G (WIP) -->
        <div class="rounded-xl border border-slate-800 bg-slate-900/90 p-4 shadow-lg space-y-3">
          <div class="border-b border-slate-800 pb-2">
            <h2 class="text-sm font-bold uppercase tracking-wider text-slate-200">
              Stasiun Proses WIP — Konfirmasi Penyelesaian Proses
            </h2>
            <p class="text-xs text-slate-400">
              Klik <b>"Proses Selesai"</b> setelah unit diproses di Stasiun C atau Stasiun G untuk memicu mission transport berikutnya
            </p>
          </div>

          <div class="grid grid-cols-1 gap-3 sm:grid-cols-2">
            <!-- Stasiun C (Proses 1) -->
            <div class="rounded-lg border border-slate-800 bg-slate-950/80 p-3">
              <div class="mb-2 flex items-center justify-between">
                <span class="text-xs font-bold text-sky-400">Node C — Stasiun Proses 1</span>
                <span class="rounded bg-slate-800 px-2 py-0.5 text-[10px] font-bold text-slate-300">
                  {{ stationCWip.length }} WIP
                </span>
              </div>

              <div v-if="stationCWip.length > 0" class="space-y-2">
                <div
                  v-for="item in stationCWip"
                  :key="item.step.step_id"
                  class="flex items-center justify-between rounded border border-sky-500/40 bg-sky-950/30 p-2 text-xs"
                >
                  <div>
                    <div class="font-bold text-white">{{ item.unitId }}</div>
                    <div class="text-[10px] text-sky-300">Step: {{ item.step.step_id }}</div>
                  </div>
                  <button
                    type="button"
                    :disabled="!canOperate"
                    class="rounded-lg bg-emerald-600 px-3 py-1.5 text-xs font-bold text-white hover:bg-emerald-500 disabled:opacity-40"
                    @click="handleCompleteProcessStep(item.step.step_id)"
                  >
                    ✓ Proses Selesai
                  </button>
                </div>
              </div>
              <p v-else class="py-4 text-center text-xs text-slate-500">
                Tidak ada unit yang sedang diproses di Stasiun C.
              </p>
            </div>

            <!-- Stasiun G (Proses 2) -->
            <div class="rounded-lg border border-slate-800 bg-slate-950/80 p-3">
              <div class="mb-2 flex items-center justify-between">
                <span class="text-xs font-bold text-amber-400">Node G — Stasiun Proses 2</span>
                <span class="rounded bg-slate-800 px-2 py-0.5 text-[10px] font-bold text-slate-300">
                  {{ stationGWip.length }} WIP
                </span>
              </div>

              <div v-if="stationGWip.length > 0" class="space-y-2">
                <div
                  v-for="item in stationGWip"
                  :key="item.step.step_id"
                  class="flex items-center justify-between rounded border border-amber-500/40 bg-amber-950/30 p-2 text-xs"
                >
                  <div>
                    <div class="font-bold text-white">{{ item.unitId }}</div>
                    <div class="text-[10px] text-amber-300">Step: {{ item.step.step_id }}</div>
                  </div>
                  <button
                    type="button"
                    :disabled="!canOperate"
                    class="rounded-lg bg-emerald-600 px-3 py-1.5 text-xs font-bold text-white hover:bg-emerald-500 disabled:opacity-40"
                    @click="handleCompleteProcessStep(item.step.step_id)"
                  >
                    ✓ Proses Selesai
                  </button>
                </div>
              </div>
              <p v-else class="py-4 text-center text-xs text-slate-500">
                Tidak ada unit yang sedang diproses di Stasiun G.
              </p>
            </div>
          </div>
        </div>

        <!-- Tabel Antrean Mission FIFO Aktif -->
        <div class="rounded-xl border border-slate-800 bg-slate-900/90 p-4 shadow-lg space-y-3">
          <div class="flex flex-wrap items-center justify-between gap-2 border-b border-slate-800 pb-2">
            <div>
              <h2 class="text-sm font-bold uppercase tracking-wider text-slate-200">
                Antrean Mission FIFO ({{ activeQueueMissions.length }} Aktif/Queued)
              </h2>
            </div>

            <!-- Form Cepat Mission Transport Ad-Hoc -->
            <div class="flex items-center gap-1.5 text-xs">
              <select
                v-model="adhocFrom"
                class="rounded border border-slate-700 bg-slate-950 px-2 py-1 text-xs text-white"
              >
                <option v-for="n in ['A', 'C', 'G', 'I']" :key="n" :value="n">Dari {{ n }}</option>
              </select>
              <span class="text-slate-400">→</span>
              <select
                v-model="adhocTo"
                class="rounded border border-slate-700 bg-slate-950 px-2 py-1 text-xs text-white"
              >
                <option v-for="n in ['A', 'C', 'G', 'I']" :key="n" :value="n">Ke {{ n }}</option>
              </select>
              <button
                type="button"
                :disabled="!canOperate"
                class="rounded bg-sky-600 px-2.5 py-1 text-xs font-bold text-white hover:bg-sky-500 disabled:opacity-40"
                @click="handleCreateAdhocMission"
              >
                + Mission
              </button>
            </div>
          </div>

          <div class="overflow-x-auto max-h-60">
            <table class="w-full text-left text-xs">
              <thead class="border-b border-slate-800 text-[11px] uppercase text-slate-400">
                <tr>
                  <th class="py-2 px-2.5">Mission</th>
                  <th class="py-2 px-2.5">WO / Unit</th>
                  <th class="py-2 px-2.5">Asal → Tujuan</th>
                  <th class="py-2 px-2.5">Rute &amp; ETA</th>
                  <th class="py-2 px-2.5">Status</th>
                  <th class="py-2 px-2.5 text-right">Aksi</th>
                </tr>
              </thead>
              <tbody class="divide-y divide-slate-800/60">
                <tr v-for="m in activeQueueMissions" :key="m.mission_id" class="hover:bg-slate-800/40">
                  <td class="py-2 px-2.5 font-mono font-bold text-white">{{ m.mission_id }}</td>
                  <td class="py-2 px-2.5 text-slate-300">
                    {{ m.wo_id || 'AD-HOC' }} <span v-if="m.unit">#{{ m.unit }}</span>
                  </td>
                  <td class="py-2 px-2.5 font-bold text-cyan-300">{{ m.from }} → {{ m.to }}</td>
                  <td class="py-2 px-2.5 text-slate-300">
                    <div>{{ m.route?.join('→') || '-' }}</div>
                    <div class="text-[10px] text-slate-400">
                      ETA: {{ (m.eta_s ?? 0).toFixed(1) }}s ({{ m.eta_detail?.method || 'THEORY' }})
                    </div>
                  </td>
                  <td class="py-2 px-2.5">
                    <span
                      class="rounded px-2 py-0.5 text-[10px] font-bold uppercase"
                      :class="
                        m.status === 'QUEUED'
                          ? 'bg-slate-800 text-slate-300'
                          : 'bg-emerald-950 text-emerald-300 border border-emerald-700'
                      "
                    >
                      {{ m.status }}
                    </span>
                  </td>
                  <td class="py-2 px-2.5 text-right">
                    <button
                      type="button"
                      :disabled="!canOperate"
                      class="rounded bg-rose-700/80 px-2 py-1 text-[10px] font-semibold text-white hover:bg-rose-600 disabled:opacity-40"
                      @click="cancelMissionById(m.mission_id)"
                    >
                      Batalkan
                    </button>
                  </td>
                </tr>
                <tr v-if="activeQueueMissions.length === 0">
                  <td colspan="6" class="py-6 text-center text-xs text-slate-500">
                    Antrean mission FIFO kosong.
                  </td>
                </tr>
              </tbody>
            </table>
          </div>
        </div>
      </div>
    </div>

    <!-- 3. Tabel Riwayat Mission Lengkap & Agregat Operasional (FR-42 & FR-64) -->
    <div class="rounded-xl border border-slate-800 bg-slate-900/90 p-4 shadow-lg">
      <div class="mb-3 border-b border-slate-800 pb-2.5">
        <h2 class="text-sm font-bold uppercase tracking-wider text-slate-200">
          Riwayat Mission &amp; Agregat Operasional (FR-42 &amp; FR-64)
        </h2>
        <p class="text-xs text-slate-400">
          Mencatat waktu setiap tahap, berat muatan, jumlah halangan/reroute, arus rata-rata/puncak, dan konsumsi energi (Wh)
        </p>
      </div>

      <div class="overflow-x-auto">
        <table class="w-full text-left text-xs">
          <thead class="border-b border-slate-800 text-[11px] uppercase text-slate-400">
            <tr>
              <th class="py-2 px-3">Mission ID</th>
              <th class="py-2 px-3">WO / Unit</th>
              <th class="py-2 px-3">Jalur (Rute)</th>
              <th class="py-2 px-3">Status</th>
              <th class="py-2 px-3">ETA vs Aktual (CTₘ)</th>
              <th class="py-2 px-3">Queue (Qₘ)</th>
              <th class="py-2 px-3">Berat Load/Unload</th>
              <th class="py-2 px-3">Halangan / Reroute</th>
              <th class="py-2 px-3">Agregat Listrik &amp; Suhu</th>
            </tr>
          </thead>
          <tbody class="divide-y divide-slate-800/60">
            <tr
              v-for="m in completedOrHistoryMissions"
              :key="m.mission_id"
              class="hover:bg-slate-800/40"
            >
              <td class="py-2 px-3 font-mono font-bold text-white">{{ m.mission_id }}</td>
              <td class="py-2 px-3 text-slate-300">
                {{ m.wo_id || '-' }} <span v-if="m.unit">#{{ m.unit }}</span>
              </td>
              <td class="py-2 px-3">
                <div class="font-bold text-cyan-300">{{ m.from }} → {{ m.to }}</div>
                <div class="text-[10px] text-slate-400">{{ m.route?.join(' → ') || '-' }}</div>
              </td>
              <td class="py-2 px-3">
                <span
                  class="rounded px-2 py-0.5 text-[10px] font-bold uppercase"
                  :class="{
                    'bg-emerald-950 text-emerald-300 border border-emerald-700': m.status === 'COMPLETED',
                    'bg-rose-950 text-rose-300 border border-rose-700':
                      m.status === 'FAILED' || m.status === 'CANCELLED',
                    'bg-sky-950 text-sky-300 border border-sky-700':
                      m.status !== 'COMPLETED' && m.status !== 'FAILED' && m.status !== 'CANCELLED',
                  }"
                >
                  {{ m.status }}
                </span>
              </td>
              <td class="py-2 px-3 text-slate-200">
                <div>ETA: {{ (m.eta_s ?? 0).toFixed(1) }} s</div>
                <div class="text-[11px] font-semibold text-emerald-400">
                  Aktual: {{ m.cycle_time_s != null ? `${m.cycle_time_s.toFixed(1)} s` : '-' }}
                </div>
              </td>
              <td class="py-2 px-3 text-slate-300">
                {{ m.queue_time_s != null ? `${m.queue_time_s.toFixed(1)} s` : '-' }}
              </td>
              <td class="py-2 px-3 text-slate-300">
                {{ m.loading_weight_g ?? '-' }}g / {{ m.unloading_weight_g ?? '-' }}g
              </td>
              <td class="py-2 px-3 text-slate-300">
                Obs: <b>{{ m.obstacle_count ?? 0 }}</b> | Reroute: <b>{{ m.reroute_count ?? 0 }}</b>
              </td>
              <td class="py-2 px-3 text-[11px] text-slate-300">
                <div>
                  I_avg: {{ (m.operational_stats?.current_avg_a ?? 0).toFixed(2) }}A |
                  E: {{ (m.operational_stats?.energy_wh ?? 0).toFixed(3) }}Wh
                </div>
                <div class="text-slate-400">
                  T_max: {{ (m.operational_stats?.temp_driver_max_c ?? 0).toFixed(1) }}°C
                </div>
              </td>
            </tr>
            <tr v-if="completedOrHistoryMissions.length === 0">
              <td colspan="9" class="py-6 text-center text-xs text-slate-500">
                Belum ada riwayat mission.
              </td>
            </tr>
          </tbody>
        </table>
      </div>
    </div>
  </div>
</template>

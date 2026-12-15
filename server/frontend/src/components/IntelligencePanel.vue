<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { NAlert, NButton, NCard, NDataTable, NEmpty, NInputNumber, NPopconfirm, NSelect, NSpace, NTag } from 'naive-ui'
import { Motion } from 'motion-v'
import DiscoveredMap from './DiscoveredMap.vue'
import ExplorationMapReview from './ExplorationMapReview.vue'
import { apiRequest, appStore, sendAgvCommand, showToast } from '../services/api'

const props = defineProps<{ mode: 'mes' | 'scada' }>()
interface Forecast { mission_id: string; eta_s: number; baseline_s: number; method: string; range_s: number[] | null }
interface OrderForecast { wo_id: string; remaining_s: number | null; estimated_finish_ts: number | null; reason: string }
interface Report {
  source: string
  model: { scope?: string; eta?: { active: boolean; samples: number; mae_s?: number; baseline_mae_s?: number; reason?: string }; health?: { reason: string; samples: number } }
  missions: Forecast[]; work_orders: OrderForecast[]
  health: { status: string; anomaly_score: number | null; reasons: string[] }
  exploration: { status: string; verified_nodes: string[]; verified_edges: string[]; total_edges: number; frontier_count?: number; graph_json?: string; graph_sha256?: string; review_targets?: {id: string; role?: string | null; rfid_uid: string}[]; reason?: string } | null
}
const report = ref<Report | null>(null)
const error = ref('')
const busy = ref(false)
const normalMinutes = ref(5)
const fromNode = ref('A'), toNode = ref('I')
const routes = ref<{ route: string[]; eta_s: number; method: string }[]>([])
const engineer = computed(() => appStore.role === 'engineer')
const options = computed(() => appStore.activeMap.map.nodes.map(n => ({ label: n.id, value: n.id })))
let generation = 0
let stopped = false
async function load() {
  const src = appStore.source, token = appStore.token, id = ++generation
  if (!token) { report.value = null; return }
  try {
    const data = await apiRequest<Report>(`/api/intelligence?source=${src}`)
    if (!stopped && id === generation && token === appStore.token && src === appStore.source) { report.value = data; error.value = '' }
  } catch (e) { if (!stopped && id === generation) error.value = e instanceof Error ? e.message : 'Gagal memuat prediksi' }
}
watch(() => [appStore.source, appStore.token], () => { report.value = null; routes.value = []; load() }, { immediate: true })
const interval = setInterval(load, 5000)
onBeforeUnmount(() => { stopped = true; generation++; clearInterval(interval) })
async function train() {
  busy.value = true
  const source = appStore.source
  try { await apiRequest(`/api/intelligence/train?source=${source}`, { method: 'POST' }); if (source === appStore.source) await load(); showToast('Pelatihan dan evaluasi model selesai', 'success') }
  catch (e) { showToast(e instanceof Error ? e.message : 'Pelatihan gagal', 'error') }
  finally { busy.value = false }
}
async function labelNormal() {
  const end = Date.now(), src = appStore.source
  try {
    const result = await apiRequest<{ labeled: number }>(`/api/intelligence/label-normal?source=${src}`, { method: 'POST', body: JSON.stringify({ from_ts: end - normalMinutes.value * 60000, to_ts: end }) })
    showToast(`${result.labeled} sampel ditandai normal`, 'success')
  } catch (e) { showToast(e instanceof Error ? e.message : 'Gagal memberi label', 'error') }
}
function exportMap() {
  const graph = report.value?.exploration?.graph_json
  if (!graph) return
  const url = URL.createObjectURL(new Blob([graph], { type: 'application/json' }))
  const a = document.createElement('a'); a.href = url; a.download = `peta-hasil-eksplorasi-${appStore.source}.json`; a.click(); URL.revokeObjectURL(url)
}
async function exportData(kind: string) {
  const source = appStore.source
  try {
    const data = await apiRequest(`/api/intelligence/dataset?source=${source}&kind=${kind}&limit=10000`)
    const url = URL.createObjectURL(new Blob([JSON.stringify(data, null, 2)], { type: 'application/json' }))
    const a = document.createElement('a'); a.href = url; a.download = `agv-${source}-${kind}-${Date.now()}.json`; a.click(); URL.revokeObjectURL(url)
  } catch (e) { showToast(e instanceof Error ? e.message : 'Ekspor gagal', 'error') }
}
async function findRoutes() {
  const src = appStore.source
  try {
    const data = await apiRequest<{ candidates: typeof routes.value }>(`/api/intelligence/routes?source=${src}&from=${encodeURIComponent(fromNode.value)}&to=${encodeURIComponent(toNode.value)}`)
    if (src === appStore.source && !stopped) routes.value = data.candidates
  } catch (e) { showToast(e instanceof Error ? e.message : 'Pencarian gagal', 'error') }
}
async function explore(type: string) {
  try { await sendAgvCommand(type); showToast('Perintah dikirim; menunggu laporan AGV') }
  catch (e) { showToast(e instanceof Error ? e.message : 'Perintah ditolak', 'error') }
}
const duration = (v: number | null | undefined) => v == null ? 'Belum tersedia' : `${v.toFixed(1)} s`
const missionColumns = [
  { title: 'Misi', key: 'mission_id' }, { title: 'Prediksi siklus', key: 'eta_s', render: (r: Forecast) => duration(r.eta_s) },
  { title: 'Baseline', key: 'baseline_s', render: (r: Forecast) => duration(r.baseline_s) }, { title: 'Metode', key: 'method' },
]
const orderColumns = [
  { title: 'Work order', key: 'wo_id' }, { title: 'Sisa waktu', key: 'remaining_s', render: (r: OrderForecast) => duration(r.remaining_s) },
  { title: 'Perkiraan selesai', key: 'estimated_finish_ts', render: (r: OrderForecast) => r.estimated_finish_ts ? new Date(r.estimated_finish_ts).toLocaleTimeString('id-ID') : r.reason },
]
</script>

<template>
  <Motion :initial="{ opacity: 0, y: 8 }" :animate="{ opacity: 1, y: 0 }">
    <NCard class="panel section-gap">
      <template #header><div class="panel-title">{{ mode === 'mes' ? 'Prediksi produksi' : 'Eksplorasi & kondisi robot' }}</div></template>
      <template #header-extra><NTag :bordered="false" size="small">{{ appStore.source === 'sim' ? 'HANYA SIMULASI' : 'AGV FISIK' }}</NTag></template>
      <NAlert v-if="error" type="warning" :bordered="false">{{ error }}</NAlert>
      <template v-else-if="report">
        <template v-if="mode === 'mes'">
          <NSpace style="margin-bottom:14px"><NTag :type="report.model.eta?.active ? 'success' : 'info'">{{ report.model.eta?.active ? 'Regresi aktif' : 'Baseline aktif' }}</NTag><span class="muted">{{ report.model.eta?.samples || 0 }} sampel pelatihan · MAE regresi {{ duration(report.model.eta?.mae_s) }} · MAE baseline {{ duration(report.model.eta?.baseline_mae_s) }}</span></NSpace>
          <p class="panel-subtitle">{{ report.model.eta?.reason || 'Rekam minimal 30 misi selesai untuk mengevaluasi regresi. Prediksi siklus mencakup seluruh misi, bukan hitung mundur posisi saat ini.' }}</p>
          <NDataTable :columns="missionColumns" :data="report.missions" :bordered="false" :scroll-x="650" :pagination="{ pageSize: 5 }" />
          <div class="panel-title" style="margin-top:20px">Proyeksi work order</div>
          <p class="panel-subtitle">Asumsi satu AGV, proses per stasiun berurutan, tanpa gangguan baru. Durasi proses yang belum tercatat ditampilkan sebagai belum tersedia.</p>
          <NDataTable :columns="orderColumns" :data="report.work_orders" :bordered="false" :scroll-x="650" />
          <NSpace style="margin-top:18px"><NSelect v-model:value="fromNode" :options="options" style="width:85px" aria-label="Asal rekomendasi" /><NSelect v-model:value="toNode" :options="options" style="width:85px" aria-label="Tujuan rekomendasi" /><NButton @click="findRoutes">Bandingkan rute</NButton></NSpace>
          <p v-for="r in routes" :key="r.route.join('-')" class="panel-subtitle"><strong>{{ r.route.join(' → ') }}</strong> · {{ duration(r.eta_s) }} · {{ r.method }}</p>
          <p v-if="routes.length === 0" class="panel-subtitle">Rekomendasi menghindari jalur terblokir. Misi baru memakai model hanya setelah lolos evaluasi.</p>
        </template>
        <template v-else>
          <NSpace><NTag :type="report.health.status === 'PERIKSA' ? 'warning' : 'info'">{{ report.health.status.replace(/_/g, ' ') }}</NTag><span>Skor penyimpangan: {{ report.health.anomaly_score ?? '—' }}</span></NSpace>
          <p class="panel-subtitle">{{ report.model.health?.reason || 'Model kondisi menunggu data gerak normal yang sudah ditinjau engineer.' }}</p>
          <p v-if="report.health.reasons.length" class="panel-subtitle">Fitur menyimpang: {{ report.health.reasons.join(', ') }}</p>
          <div class="panel-title" style="margin-top:18px">Eksplorasi dari peta kosong</div>
          <p class="panel-subtitle">Menemukan cabang melalui IR dan node melalui RFID; peta hasil belajar disimpan untuk ditinjau. Gunakan mode Semi-Otomatis, pose valid, dan tray kosong.</p>
          <NSpace><NButton type="primary" secondary :disabled="!engineer || (appStore.agv.conn?.hp !== 'online' && appStore.agv.conn?.esp !== 'online') || appStore.source !== 'sim' || appStore.agv.mode !== 'SEMI_AUTO' || appStore.agv.state !== 'IDLE' || !appStore.agv.pose_valid" @click="explore('explore_start')">Mulai eksplorasi</NButton><NButton secondary :disabled="!engineer || appStore.source !== 'sim'" @click="explore('explore_stop')">Hentikan di node berikut</NButton></NSpace>
          <p v-if="report.exploration" class="panel-subtitle">{{ report.exploration.status }} · {{ report.exploration.verified_nodes?.length || 0 }} node · {{ report.exploration.verified_edges?.length || 0 }} jalur ditemukan · {{ report.exploration.frontier_count ?? 0 }} cabang belum dijelajahi · {{ report.exploration.reason }}</p>
          <DiscoveredMap v-if="report.exploration?.graph_json" :json="report.exploration.graph_json" />
          <NButton v-if="engineer && report.exploration?.graph_json" size="small" style="margin-top:12px" @click="exportMap">Unduh peta hasil belajar</NButton>
          <ExplorationMapReview v-if="report.exploration?.graph_json" :report="report.exploration" />
        </template>
        <NSpace v-if="engineer" style="margin-top:20px"><NButton size="small" @click="exportData('missions')">Ekspor misi</NButton><NButton size="small" @click="exportData('telemetry')">Ekspor telemetri</NButton><NButton size="small" :loading="busy" @click="train">Latih &amp; evaluasi model</NButton></NSpace>
        <NSpace v-if="engineer && mode === 'scada'" align="center" style="margin-top:12px"><NInputNumber :value="normalMinutes" :min="1" :max="60" style="width:90px" @update:value="v => normalMinutes = v ?? 5" /><span class="muted">menit terakhir</span><NPopconfirm @positive-click="labelNormal"><template #trigger><NButton size="small">Tandai data normal</NButton></template>Pastikan rentang ini sudah diperiksa dan robot bergerak normal. Label ini menjadi acuan pelatihan kondisi.</NPopconfirm></NSpace>
      </template>
      <NEmpty v-else description="Menunggu data prediksi" size="small" />
    </NCard>
  </Motion>
</template>

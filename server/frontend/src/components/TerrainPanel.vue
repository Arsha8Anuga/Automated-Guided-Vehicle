<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { NAlert, NButton, NCard, NCollapse, NCollapseItem, NInput, NInputNumber, NSelect, NSpace, NTag } from 'naive-ui'
import { apiRequest, appStore, sendAgvCommand, showToast } from '../services/api'
import DiscoveredMap from './DiscoveredMap.vue'
interface Preset {map_id: string; name: string}
interface Session {request_id: string; status: string; name: string; map_version: number; start_node: string; reason?: string; definition: {nodes: {id: string; x: number; y: number; rfid_uid: string}[]; edges: {id: string; a: string; b: string; length_cm: number}[]}}
const presets = ref<Preset[]>([]), session = ref<Session | null>(null)
const preset = ref('medan_baru_cabang'), name = ref(''), nodes = ref(8), stations = ref(4)
const facing = ref<string | null>(null), busy = ref(false), error = ref('')
const engineer = computed(() => appStore.role === 'engineer')
const options = computed(() => [...presets.value.map(p => ({label:p.name, value:p.map_id})), {label:'Buat arena custom', value:'custom'}])
const facingOptions = computed(() => (session.value?.definition.edges || []).filter(e => e.a === session.value?.start_node || e.b === session.value?.start_node).map(e => ({label:`Menghadap ${e.a === session.value?.start_node ? e.b : e.a}`, value:`${session.value?.start_node}-${e.a === session.value?.start_node ? e.b : e.a}`})))
const canConfigure = computed(() => engineer.value && ['UNKNOWN','IDLE','POSE_UNKNOWN','BOOT'].includes(appStore.agv.state) && !appStore.agv.mission_id && !(appStore.agv.semi_auto_queue?.length))
const loaded = computed(() => session.value && ['LOADED','REVIEWED'].includes(session.value.status))
let stopped = false, generation = 0
async function refresh() {
  const source = appStore.source, id = ++generation
  if (!appStore.token || source !== 'sim') {session.value = null; return}
  try {
    const [list, current] = await Promise.all([apiRequest<Preset[]>('/api/map/presets'), apiRequest<Session | null>(`/api/map/terrain?source=${source}`)])
    if (stopped || id !== generation || source !== appStore.source) return
    presets.value = list; session.value = current; error.value = ''
    if (!facingOptions.value.some(o => o.value === facing.value)) facing.value = facingOptions.value[0]?.value || null
  } catch (e) {if (!stopped && id === generation) error.value = e instanceof Error ? e.message : 'Gagal memuat arena'}
}
watch([() => appStore.source, () => appStore.token], () => {session.value = null; error.value = ''; refresh()}, {immediate:true})
const timer = setInterval(refresh, 5000)
onBeforeUnmount(() => {stopped = true; generation++; clearInterval(timer)})
async function generate() {
  busy.value = true; error.value = ''; const source = appStore.source
  try {
    const current = await apiRequest<Session>(`/api/map/generate?source=${source}`, {method:'POST', body:JSON.stringify({preset:preset.value, node_count:nodes.value, station_count:stations.value, name:name.value || undefined})})
    if (!stopped && source === appStore.source) {session.value = current; facing.value = facingOptions.value[0]?.value || null}
    showToast('Rancangan arena dikirim; menunggu laporan pemuatan dari Unity.')
  } catch (e) {error.value = e instanceof Error ? e.message : 'Arena belum dapat disiapkan'}
  finally {busy.value = false}
}
async function anchor() {
  if (!session.value || !facing.value || appStore.source !== 'sim') return
  try {await sendAgvCommand('set_pose', {node:session.value.start_node, facing_edge:facing.value}, 'sim'); showToast('Penetapan posisi dikirim; menunggu laporan AGV.')}
  catch(e) {error.value = e instanceof Error ? e.message : 'Penetapan posisi ditolak'}
}
async function semiAuto() {
  if (appStore.source !== 'sim') return
  try {await sendAgvCommand('set_mode', {mode:'SEMI_AUTO'}, 'sim')}
  catch(e) {error.value = e instanceof Error ? e.message : 'Mode belum dapat diubah'}
}
</script>
<template>
  <NCard v-if="appStore.source === 'sim'" class="panel section-gap">
    <template #header><div class="panel-title">Arena simulator</div></template>
    <template #header-extra><NTag size="small" :bordered="false">{{ session?.status || 'Arena scene saat ini' }}</NTag></template>
    <NCollapse><NCollapseItem title="Siapkan preset atau arena custom" name="world">
      <NAlert v-if="error" type="warning" :bordered="false" style="margin-bottom:12px">{{ error }}</NAlert>
      <p class="panel-subtitle">Pemilihan arena menyiapkan dunia simulasi. Setelah RFID awal ditetapkan, jalankan eksplorasi lalu tinjau identitas stasiun sebelum menerbitkan peta produksi.</p>
      <NSpace align="center"><NSelect v-model:value="preset" :options="options" style="width:260px" aria-label="Preset arena" :disabled="!canConfigure || busy" /><NButton type="primary" secondary :loading="busy" :disabled="!canConfigure" @click="generate">Siapkan arena</NButton></NSpace>
      <NSpace v-if="preset === 'custom'" align="center" style="margin-top:12px"><NInput v-model:value="name" placeholder="Nama arena" style="width:220px" /><span>Node</span><NInputNumber v-model:value="nodes" :min="4" :max="16" style="width:90px" /><span>Stasiun</span><NInputNumber v-model:value="stations" :min="3" :max="Math.min(nodes || 4,6)" style="width:90px" /></NSpace>
      <template v-if="session"><p class="panel-subtitle">{{ session.name }} · Dunia v{{ session.map_version }} · {{ session.reason }}</p><p class="eyebrow">Pratinjau rancangan dunia simulasi</p><DiscoveredMap :json="JSON.stringify(session.definition)" /></template>
      <NSpace v-if="loaded" align="center" style="margin-top:14px"><NSelect v-model:value="facing" :options="facingOptions" style="width:220px" aria-label="Arah RFID awal" /><NButton :disabled="!canConfigure || !facing" @click="anchor">Tetapkan RFID awal {{ session?.start_node }}</NButton><NButton :disabled="!canConfigure" @click="semiAuto">Mode Semi-Otomatis</NButton></NSpace>
    </NCollapseItem></NCollapse>
  </NCard>
</template>

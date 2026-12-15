<script setup lang="ts">
import { computed, h, ref, watch } from 'vue'
import { NAlert, NButton, NDataTable, NPopconfirm, NSelect, NSpace, NTag } from 'naive-ui'
import { apiRequest, appStore, fetchAllInitialData, showToast } from '../services/api'

const props = defineProps<{ report: { status: string; graph_json?: string; graph_sha256?: string; review_targets?: {id: string; role?: string | null; rfid_uid: string}[] } }>()
interface LearnedNode { id: string; rfid_uid: string }
interface Draft { draft_id: string; map_version: number; sha256: string; state: string }
const assignments = ref<Record<string, string | null>>({})
const draft = ref<Draft | null>(null)
const busy = ref(false)
const error = ref('')
const learned = computed<LearnedNode[]>(() => {
  try { const map = JSON.parse(props.report.graph_json || '{}'); return Array.isArray(map.nodes) ? map.nodes : [] }
  catch { return [] }
})
const targets = computed(() => props.report.review_targets || appStore.activeMap.map.nodes)
const options = computed(() => targets.value.map(n => ({ value: n.id, label: `${n.id}${n.role ? ` · ${n.role}` : ''}` })))
const complete = computed(() => learned.value.length > 0 && learned.value.length === targets.value.length && learned.value.every(n => targets.value.some(t => t.id === assignments.value[n.id])) && new Set(Object.values(assignments.value)).size === learned.value.length)
const engineer = computed(() => appStore.role === 'engineer' && appStore.source === 'sim')
const online = computed(() => appStore.agv.conn?.hp === 'online' || appStore.agv.conn?.esp === 'online')
watch([() => props.report.graph_sha256, () => appStore.activeMap.map_version, () => appStore.source,
  () => targets.value.map(n => `${n.id}:${n.rfid_uid}:${n.role}`).join('|')], () => {
  draft.value = null; error.value = ''
  assignments.value = Object.fromEntries(learned.value.map(n => [n.id, targets.value.find(a => a.rfid_uid !== 'TBD' && a.rfid_uid === n.rfid_uid)?.id || null]))
}, { immediate: true })
const columns = [
  { title: 'Hasil', key: 'id' }, { title: 'UID RFID', key: 'rfid_uid' },
  { title: 'Identitas & peran stasiun', key: 'assignment', render: (n: LearnedNode) => h(NSelect, {
    value: assignments.value[n.id], options: options.value, placeholder: 'Pilih identitas', disabled: !engineer.value || busy.value || !!draft.value,
    'aria-label': `Identitas untuk ${n.id}`, 'onUpdate:value': (v: string | null) => { assignments.value = { ...assignments.value, [n.id]: v } },
  }) },
]
async function saveDraft() {
  busy.value = true; error.value = ''
  const source = appStore.source, hash = props.report.graph_sha256
  try {
    const result = await apiRequest<Draft>(`/api/intelligence/exploration/draft?source=${source}`, { method: 'POST', body: JSON.stringify({
      graph_sha256: hash, base_map_version: appStore.activeMap.map_version, assignments: assignments.value,
    }) })
    if (source === appStore.source && hash === props.report.graph_sha256) draft.value = result
    showToast('Draf hasil peninjauan tersimpan. Peta aktif belum diganti.', 'success')
  } catch (e) { error.value = e instanceof Error ? e.message : 'Gagal menyimpan draf' }
  finally { busy.value = false }
}
async function publish() {
  if (!draft.value) return
  busy.value = true; error.value = ''
  const current = draft.value
  try {
    const result = await apiRequest<Draft>(`/api/map/drafts/${encodeURIComponent(current.draft_id)}/publish`, { method: 'POST' })
    if (draft.value?.draft_id === current.draft_id) draft.value = result
    await fetchAllInitialData()
    showToast('Peta diterbitkan; menunggu konfirmasi pemuatan dari AGV.')
  } catch (e) { error.value = e instanceof Error ? e.message : 'Gagal menerbitkan peta' }
  finally { busy.value = false }
}
</script>
<template>
  <div v-if="engineer && ['COMPLETED', 'SAVED'].includes(report.status)" style="margin-top:20px">
    <div class="panel-title">Tinjau identitas dan peran node</div>
    <p class="panel-subtitle">Pasangkan UID yang ditemukan ke identitas arena. Peran stasiun mengikuti identitas yang dipilih; setiap identitas harus dipakai tepat satu kali.</p>
    <NAlert v-if="error" type="warning" :bordered="false" style="margin-bottom:12px">{{ error }}</NAlert>
    <NDataTable :columns="columns" :data="learned" :row-key="n => n.id" :bordered="false" :scroll-x="580" :pagination="learned.length > 9 ? {pageSize:9} : false" />
    <NSpace style="margin-top:12px" align="center">
      <NButton :disabled="!complete || !!draft" :loading="busy" @click="saveDraft">Simpan draf hasil peninjauan</NButton>
      <NTag v-if="draft" :type="draft.state === 'PENDING' ? 'warning' : 'info'">v{{ draft.map_version }} · {{ draft.state }}</NTag>
      <NPopconfirm v-if="draft?.state === 'DRAFT'" @positive-click="publish">
        <template #trigger><NButton type="primary" :disabled="busy || !online">Terbitkan peta arena</NButton></template>
        Peta ini berlaku untuk arena bersama. Pastikan semua UID dan peran sudah benar. Penerbitan ditolak saat robot bergerak atau AGV fisik online.
      </NPopconfirm>
    </NSpace>
    <p v-if="draft?.state === 'PENDING'" class="panel-subtitle">Menunggu konfirmasi AGV dengan versi dan hash yang cocok. Misi menggunakan peta aktif setelah sinkronisasi selesai.</p>
  </div>
</template>

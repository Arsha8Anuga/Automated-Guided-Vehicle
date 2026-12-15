<script setup lang="ts">
import { computed, h, ref, watch } from 'vue'
import {
  NAlert,
  NButton,
  NCard,
  NDataTable,
  NEmpty,
  NForm,
  NFormItem,
  NInput,
  NInputNumber,
  NModal,
  NPopconfirm,
  NProgress,
  NSelect,
  NTabPane,
  NTabs,
  NTag,
  type DataTableColumns,
} from 'naive-ui'
import {
  Activity,
  BarChart3,
  ClipboardList,
  Clock3,
  Download,
  Factory,
  Gauge,
  PackageCheck,
  Plus,
  RefreshCw,
  Search,
  Send,
  Warehouse,
} from '@lucide/vue'
import IntelligencePanel from '../components/IntelligencePanel.vue'
import MetricCard from '../components/MetricCard.vue'
import TrendChart from '../components/TrendChart.vue'
import AutoStationToggle from '../components/AutoStationToggle.vue'
import { useTheme } from '../composables/useTheme'
import {
  PAYLOAD_MAX_G,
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
import type { MissionItem, ProductionUnit, UnitStepItem, WorkOrder } from '../types/agv'
import {
  formatRoleName,
  formatStationName,
  formatStepLabel,
  formatStepStatusLabel,
} from '../utils/agvLabels'

const { isDark } = useTheme()
const woTemplate = ref('PRODUK-STD')
const woQty = ref(2)
const creatingWo = ref(false)
const showManualStationControls = ref(false)

const activeMapNodes = computed(() => appStore.activeMap.map.nodes || [])

// Susun daftar stasiun produksi secara dinamis dari hasil pemetaan medan aktif
interface StationWipEntry {
  woId: string
  unitId: string
  unitIndex: number
  step: UnitStepItem
}

interface DynamicStationCard {
  id: string
  name: string
  kind: 'origin' | 'process' | 'finish'
  icon: typeof Warehouse
  desc: string
  wip: StationWipEntry[]
}

const activeStations = computed<DynamicStationCard[]>(() => {
  const nodes = activeMapNodes.value
  const stationNodes = nodes.filter(
    (n) =>
      n.type === 'station' ||
      Boolean(n.role && !['junction', 'tee', 'cross'].includes(n.role)) ||
      Boolean(n.station_role && !['junction', 'tee', 'cross'].includes(n.station_role)),
  )

  if (!stationNodes.length) {
    return [
      { id: 'A', name: 'Gudang Bahan', kind: 'origin', icon: Warehouse, desc: 'Titik awal pengiriman', wip: [] },
      { id: 'C', name: 'Proses 1', kind: 'process', icon: Factory, desc: 'Stasiun pemrosesan pertama', wip: collectStationWip('C') },
      { id: 'G', name: 'Proses 2', kind: 'process', icon: Factory, desc: 'Stasiun pemrosesan kedua', wip: collectStationWip('G') },
      { id: 'I', name: 'Gudang Jadi', kind: 'finish', icon: PackageCheck, desc: 'Tujuan akhir produksi', wip: [] },
    ]
  }

  const getRole = (n: (typeof stationNodes)[number]) =>
    String(n.role || n.station_role || '').trim().toLowerCase()

  const originNode = stationNodes.find((n) => getRole(n) === 'gudang_bahan')
  const finishNode = stationNodes.find((n) => getRole(n) === 'gudang_jadi')
  const procNodes = stationNodes
    .filter((n) => n !== originNode && n !== finishNode)
    .sort((a, b) => {
      const ra = getRole(a)
      const rb = getRole(b)
      const na = ra.startsWith('proses_') ? Number(ra.slice(7)) || 99 : 99
      const nb = rb.startsWith('proses_') ? Number(rb.slice(7)) || 99 : 99
      return na !== nb ? na - nb : a.id.localeCompare(b.id)
    })

  const ordered = [
    ...(originNode ? [originNode] : []),
    ...procNodes,
    ...(finishNode && finishNode !== originNode ? [finishNode] : []),
  ]

  return ordered.map((n, idx) => {
    const r = getRole(n)
    const isOrigin = r === 'gudang_bahan' || (!originNode && idx === 0)
    const isFinish =
      !isOrigin && (r === 'gudang_jadi' || (!finishNode && idx === ordered.length - 1 && ordered.length > 1))
    const kind: 'origin' | 'process' | 'finish' = isOrigin
      ? 'origin'
      : isFinish
        ? 'finish'
        : 'process'
    const roleLabel = formatRoleName(r) || (isOrigin ? 'Gudang Bahan' : isFinish ? 'Gudang Jadi' : `Proses ${idx}`)
    return {
      id: n.id,
      name: roleLabel,
      kind,
      icon: isOrigin ? Warehouse : isFinish ? PackageCheck : Factory,
      desc: isOrigin
        ? 'Titik awal bahan baku'
        : isFinish
          ? 'Tujuan akhir barang jadi'
          : `Stasiun pemrosesan (${n.id})`,
      wip: kind === 'process' ? collectStationWip(n.id) : [],
    }
  })
})

const isTerrainReadyForWo = computed(() => {
  const expStatus = appStore.activeMap.exploration_status || 'COMPLETED'
  if (expStatus === 'UNEXPLORED' || expStatus === 'EXPLORING') {
    return activeStations.value.length >= 2 && (appStore.activeMap.map.edges?.length || 0) > 0
  }
  return activeStations.value.length >= 2
})

const activeFlowSummary = computed(() =>
  activeStations.value.map((s) => `${s.id} (${s.name})`).join(' → '),
)

// Form Mission Transport Ad-Hoc
const adhocFrom = ref('A')
const adhocTo = ref('C')

watch(
  activeStations,
  (list) => {
    const ids = list.map((s) => s.id)
    if (ids.length >= 1 && !ids.includes(adhocFrom.value)) {
      adhocFrom.value = ids[0]
    }
    if (ids.length >= 2 && (!ids.includes(adhocTo.value) || adhocTo.value === adhocFrom.value)) {
      adhocTo.value = ids[1]
    }
  },
  { immediate: true },
)

const canOperate = computed(() => appStore.role === 'operator' || appStore.role === 'engineer')
const stationPanelsExpanded = computed(
  () => !appStore.autoStationMode || showManualStationControls.value,
)

const totalWipCount = computed(() =>
  activeStations.value.reduce((sum, st) => sum + st.wip.length, 0),
)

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

function formatWoStatus(status: string): string {
  switch (status) {
    case 'DRAFT':
      return 'Draft'
    case 'RELEASED':
    case 'IN_PROGRESS':
      return 'Berjalan'
    case 'COMPLETED':
      return 'Selesai'
    case 'CANCELLED':
      return 'Dibatalkan'
    default:
      return status
  }
}

const showWoModal = ref(false)
const showAdhocModal = ref(false)
const tableTab = ref('orders')
const search = ref('')
const chartMetric = ref<'cycle' | 'energy'>('cycle')
const chartLimit = ref(10)
const refreshing = ref(false)

async function handleCreateAndReleaseWo(autoRelease: boolean) {
  if (!canOperate.value) {
    showToast('Akun viewer tidak diizinkan membuat pesanan produksi', 'error')
    return
  }
  creatingWo.value = true
  try {
    await createAndReleaseWorkOrder(woTemplate.value, Math.max(1, woQty.value), autoRelease)
    showWoModal.value = false
  } catch (err: unknown) {
    showToast(err instanceof Error ? err.message : 'Gagal membuat pesanan produksi', 'error')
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
    showToast('Stasiun asal dan tujuan tidak boleh sama', 'error')
    return
  }
  try {
    await createAdhocMission(adhocFrom.value, adhocTo.value, PAYLOAD_MAX_G)
    showAdhocModal.value = false
  } catch (err: unknown) {
    showToast(err instanceof Error ? err.message : 'Gagal membuat pengiriman', 'error')
  }
}

// KPI bernilai null bila belum ada data: tampilkan "—", jangan 0% atau 100%
function pct(val?: number | null): string {
  if (typeof val !== 'number' || !Number.isFinite(val)) return '—'
  return `${(val * 100).toFixed(1)}%`
}

const activeWoCount = computed(
  () => appStore.workOrders.filter((wo) => ['RELEASED', 'IN_PROGRESS'].includes(wo.status)).length,
)
const completedMissions = computed(() =>
  appStore.missions
    .filter((mission) => mission.status === 'COMPLETED')
    .sort((a, b) => (a.completed_at || a.created_at) - (b.completed_at || b.created_at))
    .slice(-chartLimit.value),
)
const chartLabels = computed(() =>
  completedMissions.value.map((mission) => mission.mission_id.slice(-6)),
)
const chartValues = computed(() =>
  completedMissions.value.map((mission) =>
    chartMetric.value === 'cycle'
      ? (mission.cycle_time_s ?? null)
      : (mission.operational_stats?.energy_wh ?? null),
  ),
)
const chartComparison = computed(() =>
  chartMetric.value === 'cycle'
    ? completedMissions.value.map((mission) => mission.theory_eta_s ?? null)
    : undefined,
)
const filteredWorkOrders = computed(() =>
  appStore.workOrders.filter((wo) =>
    `${wo.wo_id} ${wo.template} ${wo.status}`.toLowerCase().includes(search.value.toLowerCase()),
  ),
)
const filteredMissions = computed(() =>
  completedOrHistoryMissions.value.filter((mission) =>
    `${mission.mission_id} ${mission.wo_id} ${mission.from} ${mission.to} ${mission.status}`
      .toLowerCase()
      .includes(search.value.toLowerCase()),
  ),
)
const stationOptions = computed(() =>
  activeStations.value.map((st) => ({
    label: formatStationName(st.id, false, activeMapNodes.value),
    value: st.id,
  })),
)
const factors = computed(() => [
  { label: 'Availability', value: appStore.kpi.availability },
  { label: 'Performance', value: appStore.kpi.performance },
  { label: 'Quality', value: appStore.kpi.quality },
])
const periodLabel = computed(() => {
  const time = (value: number) =>
    new Date(value)
      .toLocaleTimeString('id-ID', {
        hour: '2-digit',
        minute: '2-digit',
        timeZone: 'Asia/Jakarta',
      })
      .replace(/\./g, ':')
  return `${time(appStore.kpi.from_ts)} – ${time(appStore.kpi.to_ts)} WIB`
})

const progressBarColor = computed(() => (isDark.value ? '#38bdf8' : '#2563eb'))
const progressRailColor = computed(() => (isDark.value ? '#162238' : '#e2e8f0'))

function metricNumber(value?: number | null, digits = 1) {
  return typeof value === 'number' && Number.isFinite(value) ? value.toFixed(digits) : '—'
}

function statusType(status: string): 'success' | 'error' | 'info' | 'default' {
  return status === 'COMPLETED'
    ? 'success'
    : ['CANCELLED', 'FAILED'].includes(status)
      ? 'error'
      : status === 'DRAFT' || status === 'CREATED'
        ? 'default'
        : 'info'
}

function statusTag(status: string, label = status) {
  return h(NTag, { size: 'small', bordered: false, type: statusType(status) }, () => label)
}

async function action(run: () => Promise<unknown>) {
  try {
    await run()
  } catch (error) {
    showToast(error instanceof Error ? error.message : 'Aksi gagal diproses', 'error')
  }
}

async function refresh() {
  refreshing.value = true
  try {
    await refreshMesData()
  } finally {
    refreshing.value = false
  }
}

function woPercent(wo: WorkOrder) {
  return wo.units?.length
    ? Math.round(
        (wo.units.filter((unit) => unit.status === 'COMPLETED').length / wo.units.length) * 100,
      )
    : 0
}

const workOrderColumns: DataTableColumns<WorkOrder> = [
  {
    type: 'expand',
    expandable: (wo) => Boolean(wo.units?.length),
    renderExpand: (wo) =>
      h(
        'div',
        { style: { padding: '2px 8px' } },
        (wo.units || []).map((unit) =>
          h('div', [
            h('div', { class: 'control-info-row' }, [
              h('span', { class: 'mono font-semibold' }, unit.unit_id),
              h('span', `${unitProgressPct(unit)}% selesai`),
            ]),
            h(
              'div',
              { class: 'unit-steps' },
              (unit.steps || []).map((step) =>
                h(
                  'span',
                  {
                    class: [
                      'step-chip',
                      step.status === 'COMPLETED'
                        ? 'done'
                        : ['WAITING_PROCESS', 'IN_TRANSIT', 'IN_PROGRESS', 'QUEUED'].includes(
                              step.status,
                            )
                          ? 'current'
                          : '',
                    ],
                    title: formatStepStatusLabel(step.status),
                  },
                  formatStepLabel(step, activeMapNodes.value),
                ),
              ),
            ),
          ]),
        ),
      ),
  },
  {
    title: 'Work order',
    key: 'wo_id',
    minWidth: 180,
    render: (wo) =>
      h('div', [
        h('div', { class: 'mono', style: { fontSize: '12px', fontWeight: 600 } }, wo.wo_id),
        h('div', { class: 'muted', style: { marginTop: '5px', fontSize: '11px' } }, wo.template),
      ]),
  },
  { title: 'Kuantitas', key: 'qty', width: 100, render: (wo) => `${wo.qty} unit` },
  {
    title: 'Status',
    key: 'status',
    width: 120,
    render: (wo) => statusTag(wo.status, formatWoStatus(wo.status)),
  },
  {
    title: 'Progres produksi',
    key: 'progress',
    minWidth: 170,
    render: (wo) =>
      h('div', { class: 'wo-progress' }, [
        h('div', { class: 'wo-progress-label' }, [
          h(
            'span',
            `${wo.units?.filter((unit) => unit.status === 'COMPLETED').length || 0} / ${wo.qty} unit`,
          ),
          h('span', `${woPercent(wo)}%`),
        ]),
        h(NProgress, {
          type: 'line',
          percentage: woPercent(wo),
          showIndicator: false,
          height: 5,
          color: progressBarColor.value,
          railColor: progressRailColor.value,
        }),
      ]),
  },
  {
    title: 'Dibuat',
    key: 'created_at',
    width: 125,
    render: (wo) =>
      h(
        'span',
        { class: 'muted', style: { fontSize: '12px' } },
        new Date(wo.created_at).toLocaleDateString('id-ID', {
          day: '2-digit',
          month: 'short',
          timeZone: 'Asia/Jakarta',
        }),
      ),
  },
  {
    title: 'Aksi',
    key: 'actions',
    width: 150,
    render: (wo) =>
      h('div', { style: { display: 'flex', gap: '6px' } }, [
        wo.status === 'DRAFT'
          ? h(
              NButton,
              {
                size: 'tiny',
                type: 'primary',
                secondary: true,
                disabled: !canOperate.value,
                onClick: () => action(() => releaseExistingWorkOrder(wo.wo_id)),
              },
              () => 'Release',
            )
          : null,
        !['COMPLETED', 'CANCELLED'].includes(wo.status)
          ? h(
              NPopconfirm,
              {
                onPositiveClick: () => action(() => cancelExistingWorkOrder(wo.wo_id)),
                positiveText: 'Batalkan WO',
                negativeText: 'Kembali',
              },
              {
                trigger: () =>
                  h(
                    NButton,
                    { size: 'tiny', quaternary: true, disabled: !canOperate.value },
                    () => 'Batalkan',
                  ),
                default: () => `Batalkan ${wo.wo_id}?`,
              },
            )
          : h('span', { class: 'muted' }, '—'),
      ]),
  },
]

const missionColumns: DataTableColumns<MissionItem> = [
  {
    title: 'Misi / Work order',
    key: 'mission_id',
    minWidth: 190,
    render: (mission) =>
      h('div', [
        h('div', { class: 'mono', style: { fontSize: '12px', fontWeight: 600 } }, mission.mission_id),
        h(
          'div',
          { class: 'muted', style: { marginTop: '5px', fontSize: '11px' } },
          mission.wo_id || 'Pengiriman langsung',
        ),
      ]),
  },
  {
    title: 'Rute',
    key: 'route',
    width: 120,
    render: (mission) =>
      h('div', [
        h('span', { class: 'blue font-semibold' }, `${mission.from} → ${mission.to}`),
        h(
          'div',
          { class: 'muted', style: { fontSize: '10px', marginTop: '5px' } },
          mission.route?.join(' · ') || '—',
        ),
      ]),
  },
  { title: 'Status', key: 'status', width: 140, render: (mission) => statusTag(mission.status) },
  {
    title: 'Teori / Aktual',
    key: 'cycle_time_s',
    width: 150,
    render: (mission) =>
      `${metricNumber(mission.theory_eta_s)} / ${metricNumber(mission.cycle_time_s)} s`,
  },
  {
    title: 'Antrean',
    key: 'queue_time_s',
    width: 100,
    render: (mission) => `${metricNumber(mission.queue_time_s)} s`,
  },
  {
    title: 'Muatan masuk / turun',
    key: 'loading_weight_g',
    width: 160,
    render: (mission) =>
      `${metricNumber(mission.loading_weight_g, 0)} / ${metricNumber(mission.unloading_weight_g, 0)} g`,
  },
  {
    title: 'Halangan / Reroute',
    key: 'obstacle_count',
    width: 145,
    render: (mission) => `${mission.obstacle_count ?? '—'} / ${mission.reroute_count ?? '—'}`,
  },
  {
    title: 'Energi / Suhu maks.',
    key: 'energy',
    width: 160,
    render: (mission) =>
      `${metricNumber(mission.operational_stats?.energy_wh, 3)} Wh / ${metricNumber(mission.operational_stats?.temp_driver_max_c)} °C`,
  },
  {
    title: 'Aksi',
    key: 'actions',
    width: 95,
    fixed: 'right',
    render: (mission) =>
      !['COMPLETED', 'FAILED', 'CANCELLED'].includes(mission.status)
        ? h(
            NPopconfirm,
            {
              onPositiveClick: () => action(() => cancelMissionById(mission.mission_id)),
              positiveText: 'Batalkan misi',
              negativeText: 'Kembali',
            },
            {
              trigger: () =>
                h(
                  NButton,
                  { size: 'tiny', secondary: true, disabled: !canOperate.value },
                  () => 'Batalkan',
                ),
              default: () => `Batalkan ${mission.mission_id}?`,
            },
          )
        : h('span', { class: 'muted' }, '—'),
  },
]

function exportCsv() {
  const headers =
    tableTab.value === 'orders'
      ? ['Sumber', 'Work order', 'Template', 'Kuantitas', 'Status', 'Selesai']
      : [
          'Sumber',
          'Misi',
          'Work order',
          'Asal',
          'Tujuan',
          'Status',
          'Teori (s)',
          'Aktual (s)',
          'Energi (Wh)',
        ]
  const rows =
    tableTab.value === 'orders'
      ? filteredWorkOrders.value.map((wo) => [
          appStore.source,
          wo.wo_id,
          wo.template,
          wo.qty,
          wo.status,
          wo.units?.filter((unit) => unit.status === 'COMPLETED').length || 0,
        ])
      : filteredMissions.value.map((mission) => [
          appStore.source,
          mission.mission_id,
          mission.wo_id,
          mission.from,
          mission.to,
          mission.status,
          mission.theory_eta_s,
          mission.cycle_time_s,
          mission.operational_stats?.energy_wh,
        ])
  const escape = (value: unknown) => {
    const text = String(value ?? '')
    return '"' + (/^[=+@-]/.test(text) ? "'" + text : text).replace(/"/g, '""') + '"'
  }
  const csv = '\uFEFF' + [headers, ...rows].map((row) => row.map(escape).join(',')).join('\r\n')
  const url = URL.createObjectURL(new Blob([csv], { type: 'text/csv;charset=utf-8' }))
  const link = document.createElement('a')
  link.href = url
  link.download = `mes-${appStore.source}-${tableTab.value}.csv`
  link.click()
  setTimeout(() => URL.revokeObjectURL(url), 1000)
}
</script>

<template>
  <div>
    <div class="page-heading">
      <div>
        <div class="eyebrow">WORKSPACE / MES</div>
        <h1 class="text-slate-900 dark:text-white">
          Ikhtisar produksi<span class="text-blue-600 dark:text-sky-400">.</span>
        </h1>
        <p class="text-slate-500 dark:text-slate-400">
          Alur yang terukur. Produksi yang terkendali.
        </p>
      </div>
      <div class="heading-actions">
        <NButton
          quaternary
          circle
          aria-label="Muat ulang data produksi"
          :loading="refreshing"
          @click="refresh"
        >
          <template #icon><RefreshCw :size="16" /></template>
        </NButton>
        <NButton
          type="primary"
          class="!bg-blue-600 hover:!bg-blue-700 !text-white"
          :disabled="!canOperate"
          @click="showWoModal = true"
        >
          <template #icon><Plus :size="16" /></template>
          Work order baru
        </NButton>
      </div>
    </div>

    <div class="metrics-grid">
      <MetricCard
        label="Efektivitas keseluruhan"
        :value="appStore.kpi.oee == null ? '—' : (appStore.kpi.oee * 100).toFixed(1)"
        unit="% OEE"
        featured
        :foot="
          appStore.kpi.oee == null
            ? 'Menunggu data produksi'
            : 'Availability × Performance × Quality'
        "
      >
        <template #icon><Gauge :size="17" /></template>
      </MetricCard>

      <MetricCard
        label="Unit selesai"
        :value="appStore.kpi.counts?.units_completed ?? 0"
        unit="unit"
        :index="1"
        :foot="`${metricNumber(appStore.kpi.lt_u_s)} detik / lead time`"
      >
        <template #icon><PackageCheck :size="17" /></template>
      </MetricCard>

      <MetricCard
        label="Work order aktif"
        :value="activeWoCount"
        unit="order"
        :index="2"
        :foot="`${totalWipCount} unit menunggu proses stasiun`"
      >
        <template #icon><ClipboardList :size="17" /></template>
      </MetricCard>

      <MetricCard
        label="Laju produksi"
        :value="metricNumber(appStore.kpi.r_p_unit_per_hour, 2)"
        unit="unit/jam"
        :index="3"
        :foot="`Utilisasi ${pct(appStore.kpi.utilization)}`"
      >
        <template #icon><BarChart3 :size="17" /></template>
      </MetricCard>
    </div>

    <IntelligencePanel mode="mes" />
    <div class="mes-analysis-grid">
      <NCard
        class="panel border border-slate-200 bg-white text-slate-800 shadow-sm transition-colors dark:border-slate-800 dark:bg-[#0e1729] dark:text-slate-100"
      >
        <template #header>
          <div class="panel-title text-blue-700 dark:text-sky-400">
            <Activity :size="17" />
            <span>Kinerja pengiriman</span>
          </div>
          <div class="panel-subtitle">Realisasi dibandingkan acuan teori tetap.</div>
        </template>
        <template #header-extra>
          <NSelect
            v-model:value="chartLimit"
            size="small"
            :options="[10, 20, 50].map((value) => ({ label: `${value} misi terakhir`, value }))"
            aria-label="Jumlah misi pada grafik"
            style="width: 158px"
          />
        </template>

        <NTabs v-model:value="chartMetric" type="line" size="small">
          <NTabPane name="cycle"><template #tab>Waktu siklus</template></NTabPane>
          <NTabPane name="energy"><template #tab>Konsumsi energi</template></NTabPane>
        </NTabs>

        <TrendChart
          :labels="chartLabels"
          :values="chartValues"
          :comparison="chartComparison"
          :label="chartMetric === 'cycle' ? 'Waktu siklus' : 'Energi'"
          compare-label="Acuan teori"
          :unit="chartMetric === 'cycle' ? 's' : 'Wh'"
          :type="chartMetric === 'cycle' ? 'line' : 'bar'"
          :height="233"
        />

        <div class="control-info-row mb-0 mt-3">
          <span>
            <Clock3 :size="12" style="display:inline;vertical-align:middle;margin-right:6px" />
            Rata-rata siklus <strong>{{ metricNumber(appStore.kpi.ct_m_s) }} s</strong>
          </span>
          <span>
            Waktu antre <strong>{{ metricNumber(appStore.kpi.q_m_s) }} s</strong>
          </span>
        </div>
      </NCard>

      <NCard
        class="panel border border-slate-200 bg-white text-slate-800 shadow-sm transition-colors dark:border-slate-800 dark:bg-[#0e1729] dark:text-slate-100"
      >
        <template #header>
          <div class="panel-title text-blue-700 dark:text-sky-400">
            <Gauge :size="17" />
            <span>Indeks efektivitas</span>
          </div>
        </template>
        <template #header-extra>
          <NTag size="small" :bordered="false">OEE</NTag>
        </template>

        <div class="my-3 flex justify-center">
          <NProgress
            type="dashboard"
            :percentage="Math.max(0, Math.min(100, (appStore.kpi.oee || 0) * 100))"
            :stroke-width="7"
            :gap-degree="80"
            :color="progressBarColor"
            :rail-color="progressRailColor"
            style="width: 168px"
          >
            <div class="text-center">
              <div class="text-3xl font-bold tracking-tight text-blue-600 dark:text-sky-400">
                {{ pct(appStore.kpi.oee) }}
              </div>
              <div class="mt-1 text-[11px] text-slate-500 dark:text-slate-400">
                {{ appStore.kpi.oee == null ? 'Belum ada data' : 'Efektivitas produksi' }}
              </div>
            </div>
          </NProgress>
        </div>

        <div v-for="factor in factors" :key="factor.label" class="factor-row">
          <span>{{ factor.label }}</span>
          <NProgress
            type="line"
            :percentage="Math.max(0, Math.min(100, (factor.value || 0) * 100))"
            :show-indicator="false"
            :height="5"
            :color="progressBarColor"
            :rail-color="progressRailColor"
          />
          <strong>{{ pct(factor.value) }}</strong>
        </div>

        <div class="panel-subtitle border-t border-slate-200 pt-3 dark:border-slate-800">
          Periode KPI <span class="mono">{{ periodLabel }}</span>
        </div>
      </NCard>
    </div>

    <NCard
      class="panel section-gap border border-slate-200 bg-white text-slate-800 shadow-sm transition-colors dark:border-slate-800 dark:bg-[#0e1729] dark:text-slate-100"
    >
      <template #header>
        <div class="panel-title text-blue-700 dark:text-sky-400">
          <Factory :size="17" />
          <span>Alur produksi ({{ appStore.activeMap.name || 'Arena Aktif' }})</span>
        </div>
      </template>
      <template #header-extra>
        <AutoStationToggle />
      </template>

      <NAlert
        v-if="!isTerrainReadyForWo"
        type="warning"
        title="Medan aktif belum selesai dipetakan"
        class="mb-3"
      >
        Buka halaman <strong>Monitoring SCADA</strong> lalu jalankan
        <strong>🧭 Mulai Eksplorasi Medan</strong> agar seluruh stasiun dan jalur pada medan baru
        dikenali AGV sebelum memulai Work Order.
      </NAlert>

      <div class="stations-grid">
        <div
          v-for="station in activeStations"
          :key="station.id"
          class="station-card border-slate-200 bg-slate-50 transition-colors dark:border-slate-800 dark:bg-[#0A1120]"
        >
          <div class="station-icon text-blue-600 dark:text-sky-400">
            <component :is="station.icon" :size="20" :stroke-width="1.6" />
            <NTag size="small" :bordered="false" round>{{ station.id }}</NTag>
          </div>
          <div class="station-title text-slate-900 dark:text-white">{{ station.name }}</div>
          <div class="station-description text-slate-500 dark:text-slate-400">
            {{ station.desc }}
          </div>
          <div
            v-if="station.kind === 'process'"
            class="station-count text-slate-900 dark:text-white"
          >
            {{ station.wip.length }}
            <span>unit dalam proses</span>
          </div>
          <div v-else class="station-count text-slate-900 dark:text-white">
            {{
              station.kind === 'origin'
                ? activeQueueMissions.length
                : appStore.kpi.counts?.units_completed || 0
            }}
            <span>
              {{ station.kind === 'origin' ? 'misi dalam antrean / aktif' : 'unit selesai' }}
            </span>
          </div>

          <div v-if="stationPanelsExpanded && station.kind === 'process'">
            <div
              v-for="item in station.wip"
              :key="item.step.step_id"
              class="wip-task border-slate-200 dark:border-slate-800"
            >
              <span class="mono font-semibold text-slate-800 dark:text-slate-200">
                {{ item.unitId }}
              </span>
              <NButton
                size="tiny"
                type="primary"
                secondary
                :disabled="!canOperate"
                @click="handleCompleteProcessStep(item.step.step_id)"
              >
                Selesaikan
              </NButton>
            </div>
          </div>
        </div>
      </div>

      <div
        v-if="appStore.autoStationMode"
        class="mt-3 flex flex-wrap items-center justify-between gap-2 rounded-xl border border-emerald-200 bg-emerald-50 px-3.5 py-2.5 text-xs text-emerald-900 dark:border-emerald-500/50 dark:bg-emerald-950/25 dark:text-emerald-200"
      >
        <span>Auto-Station aktif · Konfirmasi otomatis setelah 3 detik.</span>
        <NButton
          size="tiny"
          secondary
          @click="showManualStationControls = !showManualStationControls"
        >
          {{ showManualStationControls ? 'Sembunyikan kontrol' : 'Kontrol manual' }}
        </NButton>
      </div>
    </NCard>

    <NCard
      class="panel section-gap border border-slate-200 bg-white text-slate-800 shadow-sm transition-colors dark:border-slate-800 dark:bg-[#0e1729] dark:text-slate-100"
    >
      <template #header>
        <div class="panel-title text-blue-700 dark:text-sky-400">
          <ClipboardList :size="17" />
          <span>Manajemen produksi</span>
        </div>
      </template>
      <template #header-extra>
        <NButton size="small" secondary :disabled="!canOperate" @click="showAdhocModal = true">
          <template #icon><Send :size="14" /></template>
          Pengiriman langsung
        </NButton>
      </template>

      <div class="production-toolbar">
        <NTabs v-model:value="tableTab" type="line" size="small" style="width: auto">
          <NTabPane name="orders">
            <template #tab>Work order ({{ appStore.workOrders.length }})</template>
          </NTabPane>
          <NTabPane name="missions">
            <template #tab>Misi ({{ appStore.missions.length }})</template>
          </NTabPane>
        </NTabs>

        <NButton
          size="small"
          quaternary
          :disabled="tableTab === 'orders' ? !filteredWorkOrders.length : !filteredMissions.length"
          @click="exportCsv"
        >
          <template #icon><Download :size="14" /></template>
          Ekspor CSV
        </NButton>
      </div>

      <div class="mb-4 max-w-[320px]">
        <NInput
          v-model:value="search"
          size="small"
          placeholder="Cari ID, status, atau rute…"
          clearable
          aria-label="Cari data produksi"
        >
          <template #prefix><Search :size="14" /></template>
        </NInput>
      </div>

      <NDataTable
        v-if="tableTab === 'orders'"
        :columns="workOrderColumns"
        :data="filteredWorkOrders"
        :row-key="(row) => row.wo_id"
        :bordered="false"
        :scroll-x="850"
        :pagination="filteredWorkOrders.length > 6 ? { pageSize: 6 } : false"
      >
        <template #empty>
          <NEmpty description="Belum ada work order" size="small">
            <template #extra>
              <NButton v-if="canOperate" size="small" secondary @click="showWoModal = true">
                Buat work order pertama
              </NButton>
            </template>
          </NEmpty>
        </template>
      </NDataTable>

      <NDataTable
        v-else
        :columns="missionColumns"
        :data="filteredMissions"
        :row-key="(row) => row.mission_id"
        :bordered="false"
        :scroll-x="1260"
        :pagination="filteredMissions.length > 8 ? { pageSize: 8 } : false"
      >
        <template #empty>
          <NEmpty description="Belum ada misi pengiriman" size="small" />
        </template>
      </NDataTable>
    </NCard>

    <NModal
      v-model:show="showWoModal"
      preset="card"
      title="Work order baru"
      class="border border-slate-200 bg-white text-slate-800 dark:border-slate-800 dark:bg-[#0e1729] dark:text-slate-100"
      :style="{ width: '460px', maxWidth: 'calc(100vw - 32px)' }"
    >
      <p class="panel-subtitle">
        Alur medan aktif: <strong>{{ activeFlowSummary }}</strong>.
      </p>
      <NAlert v-if="!isTerrainReadyForWo" type="warning" class="mt-2" size="small">
        Medan aktif belum selesai dieksplorasi. Anda dapat menyimpan Draft terlebih dahulu, lalu
        me-release setelah eksplorasi medan selesai.
      </NAlert>
      <NForm class="modal-form" @submit.prevent="handleCreateAndReleaseWo(true)">
        <NFormItem label="Template produksi">
          <NSelect
            v-model:value="woTemplate"
            :options="[{ label: 'PRODUK-STD · Produksi standar', value: 'PRODUK-STD' }]"
          />
        </NFormItem>
        <NFormItem label="Jumlah unit">
          <NInputNumber
            :value="woQty"
            :min="1"
            :max="1000"
            :precision="0"
            style="width: 100%"
            @update:value="(value) => (woQty = value ?? 1)"
          />
        </NFormItem>
        <div class="panel-subtitle">
          Batas muatan setiap pengiriman {{ PAYLOAD_MAX_G.toLocaleString('id-ID') }} g.
        </div>
        <div class="modal-actions">
          <NButton
            :loading="creatingWo"
            :disabled="!canOperate"
            @click="handleCreateAndReleaseWo(false)"
          >
            Simpan draft
          </NButton>
          <NButton
            type="primary"
            attr-type="submit"
            class="!bg-blue-600 hover:!bg-blue-700 !text-white"
            :loading="creatingWo"
            :disabled="!canOperate || !isTerrainReadyForWo"
          >
            Buat &amp; release
          </NButton>
        </div>
      </NForm>
    </NModal>

    <NModal
      v-model:show="showAdhocModal"
      preset="card"
      title="Pengiriman langsung"
      class="border border-slate-200 bg-white text-slate-800 dark:border-slate-800 dark:bg-[#0e1729] dark:text-slate-100"
      :style="{ width: '460px', maxWidth: 'calc(100vw - 32px)' }"
    >
      <p class="panel-subtitle">Tambahkan satu misi transport ke antrean AGV.</p>
      <NForm class="modal-form" @submit.prevent="handleCreateAdhocMission">
        <NFormItem label="Stasiun asal">
          <NSelect v-model:value="adhocFrom" :options="stationOptions" />
        </NFormItem>
        <NFormItem label="Stasiun tujuan">
          <NSelect v-model:value="adhocTo" :options="stationOptions" />
        </NFormItem>
        <NButton
          attr-type="submit"
          type="primary"
          block
          class="!bg-blue-600 hover:!bg-blue-700 !text-white"
          :disabled="!canOperate || adhocFrom === adhocTo"
        >
          Tambahkan pengiriman
        </NButton>
      </NForm>
    </NModal>
  </div>
</template>

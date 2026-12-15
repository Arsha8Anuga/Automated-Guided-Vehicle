<script setup lang="ts">
import { computed, nextTick, ref, watch } from 'vue'
import { NButton, NCard, NPopover, NTag } from 'naive-ui'
import { Compass, Layers, Route, Sparkles, X } from '@lucide/vue'
import {
  ConnectionMode,
  Handle,
  Position,
  VueFlow,
  useVueFlow,
  type Edge,
  type Node,
} from '@vue-flow/core'
import { Background } from '@vue-flow/background'
import { Controls } from '@vue-flow/controls'
import '@vue-flow/core/dist/style.css'
import '@vue-flow/core/dist/theme-default.css'
import '@vue-flow/controls/dist/style.css'
import { appStore, setEdgeBlockStatus, showToast } from '../services/api'
import { formatStationName } from '../utils/agvLabels'
import { useReducedMotion } from 'motion-v'
import { useTheme } from '../composables/useTheme'

const { isDark } = useTheme()
const { fitView } = useVueFlow('agv-arena')
const selectedEdgeId = ref<string | null>(null)
const actionLoading = ref(false)
const reduceMotion = useReducedMotion()

const mapNodes = computed(() => appStore.activeMap.map.nodes || [])

const hasPose = computed(
  () =>
    appStore.agv.pose_valid &&
    typeof appStore.agv.pose?.x_cm === 'number' &&
    typeof appStore.agv.pose?.y_cm === 'number',
)

// Hitung batas koordinat dinamis dari seluruh node aktif (+ posisi live AGV saat eksplorasi)
// agar bentuk 3x3, L-Cabang, Loop, maupun Custom selalu proporsional di tengah layar.
const extents = computed(() => {
  const xs = mapNodes.value.map((n) => Number(n.x_cm ?? n.x ?? 40))
  const ys = mapNodes.value.map((n) => Number(n.y_cm ?? n.y ?? 40))
  if (hasPose.value) {
    xs.push(Number(appStore.agv.pose.x_cm))
    ys.push(Number(appStore.agv.pose.y_cm))
  }
  const minX = xs.length ? Math.min(40, ...xs) : 40
  const maxX = xs.length ? Math.max(240, ...xs) : 240
  const minY = ys.length ? Math.min(40, ...ys) : 40
  const maxY = ys.length ? Math.max(240, ...ys) : 240
  const span = Math.max(160, maxX - minX, maxY - minY)
  const scale = Math.max(1.45, Math.min(2.2, 420 / span))
  return { minX, maxX, minY, maxY, scale }
})

function xy(x: number, y: number) {
  const { minX, maxY, scale } = extents.value
  return {
    x: (x - minX) * scale,
    y: (maxY - y) * scale,
  }
}

const mergedEdges = computed(() =>
  (appStore.activeMap.map.edges || []).map((edge) => ({
    ...edge,
    ...appStore.edges.find((item) => item.id === edge.id),
  })),
)

// Auto-fit proporsional setiap kali medan diganti atau node/edge baru ditemukan selama eksplorasi
watch(
  [() => appStore.activeMap.map_id, () => appStore.activeMap.map_version, () => mapNodes.value.length, () => mergedEdges.value.length],
  async () => {
    await nextTick()
    setTimeout(() => {
      try {
        fitView({
          padding: mapNodes.value.length <= 2 ? 0.45 : 0.28,
          maxZoom: mapNodes.value.length <= 2 ? 0.95 : 0.78,
          duration: reduceMotion.value ? 0 : 260,
        })
      } catch {
        // Abaikan bila kanvas belum siap
      }
    }, 35)
  },
)

const routeEdges = computed(() => {
  const route = appStore.agv.route || []
  return new Set(route.slice(1).map((node, i) => [route[i], node].sort().join('-')))
})

const selectedEdge = computed(() =>
  mergedEdges.value.find((edge) => edge.id === selectedEdgeId.value),
)

// Palet warna peta adaptif: Mode Terang (Putih–Biru) & Mode Gelap (Navy–Biru)
const mapPalette = computed(() =>
  isDark.value
    ? {
        grid: '#1e293b',
        road: '#334155',
        route: '#22d3ee',
        routeShadow: 'drop-shadow(0 0 6px rgba(34, 211, 238, 0.45))',
        discoveredEdge: '#34d399',
        discoveredShadow: 'drop-shadow(0 0 8px rgba(52, 211, 153, 0.65))',
        blockedOp: '#f43f5e',
        blockedDet: '#f59e0b',
        labelText: '#e2e8f0',
        labelBg: '#0f172a',
        agvFill: '#38bdf8',
        agvStroke: '#e0f2fe',
      }
    : {
        grid: '#cbd5e1',
        road: '#94a3b8',
        route: '#2563eb',
        routeShadow: 'drop-shadow(0 0 5px rgba(37, 99, 235, 0.32))',
        discoveredEdge: '#059669',
        discoveredShadow: 'drop-shadow(0 0 7px rgba(16, 185, 129, 0.48))',
        blockedOp: '#e11d48',
        blockedDet: '#d97706',
        labelText: '#1e293b',
        labelBg: '#ffffff',
        agvFill: '#2563eb',
        agvStroke: '#ffffff',
      },
)

const agvIndicatorColor = computed(() => {
  const st = appStore.agv?.state
  if (st === 'E_STOP' || st === 'FAULT' || st === 'LOW_BATTERY') return '#ef4444'
  if (st === 'EXPLORING') return isDark.value ? '#34d399' : '#059669'
  if (
    st === 'AT_STATION' ||
    st === 'WAIT_OBSTACLE' ||
    st === 'WAIT_DECISION' ||
    st === 'PAUSED' ||
    st === 'SAFE_STOP' ||
    st === 'POSE_UNKNOWN'
  ) {
    return '#f59e0b'
  }
  return mapPalette.value.agvFill
})

const explorationBadge = computed(() => {
  const status = appStore.activeMap.exploration_status || 'COMPLETED'
  const discN = appStore.activeMap.discovered_nodes ?? mapNodes.value.length
  const totN = appStore.activeMap.total_nodes ?? discN
  const pct = Math.round(appStore.activeMap.progress_pct ?? 100)
  if (status === 'EXPLORING' || appStore.agv.state === 'EXPLORING') {
    return {
      show: true,
      text: `MENJELAJAHI MEDAN · ${discN}/${totN} Titik (${pct}%)`,
      cls: 'border-emerald-300 bg-emerald-50/95 text-emerald-800 dark:border-emerald-500/60 dark:bg-emerald-950/85 dark:text-emerald-200',
    }
  }
  if (status === 'UNEXPLORED') {
    return {
      show: true,
      text: `BELUM DIPETAKAN · Mulai dari titik ${appStore.activeMap.start_node || mapNodes.value[0]?.id || 'awal'}`,
      cls: 'border-amber-300 bg-amber-50/95 text-amber-800 dark:border-amber-500/60 dark:bg-amber-950/85 dark:text-amber-200',
    }
  }
  return { show: false, text: '', cls: '' }
})

const nodes = computed<Node[]>(() => {
  const rows: Node[] = mapNodes.value.map((node) => {
    const nx = Number(node.x_cm ?? node.x ?? 40)
    const ny = Number(node.y_cm ?? node.y ?? 40)
    const isStation =
      node.type === 'station' ||
      Boolean(node.role && !['junction', 'tee', 'cross'].includes(node.role))
    const rawLabel = isStation
      ? formatStationName(node.id, false, mapNodes.value).replace(/\s*\([^)]+\)$/, '')
      : ''
    return {
      id: node.id,
      type: 'station',
      position: xy(nx, ny),
      draggable: false,
      selectable: false,
      connectable: false,
      data: {
        ...node,
        station: isStation,
        active: appStore.agv.pose?.node === node.id && hasPose.value,
        newlyDiscovered: Boolean(appStore.recentlyDiscoveredNodes[node.id]),
        label: rawLabel.startsWith('Titik ') ? '' : rawLabel,
      },
    }
  })
  if (hasPose.value) {
    const p = appStore.agv.pose
    const pos = xy(p.x_cm!, p.y_cm!)
    rows.push({
      id: '__agv__',
      type: 'agv',
      position: pos,
      data: {
        theta: -(p.theta_deg || 0),
        moving: appStore.agv.state === 'MOVING' || appStore.agv.state === 'EXPLORING',
        exploring: appStore.agv.state === 'EXPLORING',
      },
      selectable: false,
      draggable: false,
      connectable: false,
      zIndex: 20,
    })
  }
  return rows
})

const edges = computed<Edge[]>(() =>
  mergedEdges.value.map((edge) => {
    const srcId = edge.a || edge.from || ''
    const dstId = edge.b || edge.to || ''
    const a = mapNodes.value.find((n) => n.id === srcId)
    const b = mapNodes.value.find((n) => n.id === dstId)
    const ax = Number(a?.x_cm ?? a?.x ?? 0)
    const ay = Number(a?.y_cm ?? a?.y ?? 0)
    const bx = Number(b?.x_cm ?? b?.x ?? 0)
    const by = Number(b?.y_cm ?? b?.y ?? 0)
    const horizontal = Boolean(a && b && Math.abs(ay - by) <= Math.abs(ax - bx))
    const right = ax <= bx
    const up = ay <= by
    const canonicalId = [srcId, dstId].sort().join('-')
    const active = routeEdges.value.has(canonicalId)
    const isNewlyDiscovered = Boolean(appStore.recentlyDiscoveredEdges[edge.id])
    const pal = mapPalette.value

    const strokeColor = edge.blocked
      ? edge.source === 'OPERATOR'
        ? pal.blockedOp
        : pal.blockedDet
      : isNewlyDiscovered
        ? pal.discoveredEdge
        : active
          ? pal.route
          : pal.road

    return {
      id: edge.id,
      source: srcId,
      target: dstId,
      type: 'straight',
      sourceHandle: horizontal ? (right ? 'right' : 'left') : up ? 'top' : 'bottom',
      targetHandle: horizontal ? (right ? 'left' : 'right') : up ? 'bottom' : 'top',
      selectable: true,
      animated: (active || isNewlyDiscovered) && !edge.blocked && !reduceMotion.value,
      style: {
        stroke: strokeColor,
        strokeWidth:
          selectedEdgeId.value === edge.id ? 7 : isNewlyDiscovered ? 5.5 : active ? 5 : 3.5,
        opacity: edge.blocked || active || isNewlyDiscovered ? 1 : 0.86,
        strokeDasharray: edge.blocked ? '7 5' : undefined,
        filter:
          !edge.blocked && isNewlyDiscovered
            ? pal.discoveredShadow
            : active && !edge.blocked
              ? pal.routeShadow
              : undefined,
      },
      interactionWidth: 25,
      label:
        selectedEdgeId.value === edge.id || edge.blocked
          ? `${edge.id}${edge.blocked ? (edge.source === 'OPERATOR' ? ' · OP-BLOCK' : ` · DET(#${edge.repeat_count || 1})`) : ''}`
          : isNewlyDiscovered
            ? `BARU · ${edge.length_cm} cm`
            : undefined,
      labelStyle: {
        fill: pal.labelText,
        fontSize: '11px',
        fontWeight: 600,
        fontFamily: 'Inter Variable, Inter, sans-serif',
      },
      labelBgStyle: { fill: pal.labelBg, stroke: pal.grid, strokeWidth: 1 },
      labelBgPadding: [8, 5] as [number, number],
      labelBgBorderRadius: 5,
    }
  }),
)

const destination = computed(() =>
  appStore.agv.route?.length ? appStore.agv.route[appStore.agv.route.length - 1] : null,
)

const routeLength = computed(() => {
  const route = appStore.agv.route || []
  if (route.length < 2) return null
  return (
    route.slice(1).reduce((total, node, i) => {
      const edge = mergedEdges.value.find(
        (e) => (e.a === route[i] && e.b === node) || (e.b === route[i] && e.a === node),
      )
      return total + (edge?.length_cm || 0)
    }, 0) / 100
  )
})

async function handleBlockAction(blocked: boolean, urgent = false) {
  if (!selectedEdge.value) return
  if (appStore.role === 'viewer') {
    showToast('Peran viewer tidak diizinkan mengubah status blokir edge', 'error')
    return
  }
  actionLoading.value = true
  try {
    await setEdgeBlockStatus(selectedEdge.value.id, blocked, urgent)
    selectedEdgeId.value = null
  } catch (error) {
    showToast(error instanceof Error ? error.message : 'Gagal mengubah jalur', 'error')
  } finally {
    actionLoading.value = false
  }
}
</script>

<template>
  <NCard
    class="panel arena-card border border-slate-200 bg-white text-slate-800 shadow-sm transition-colors dark:border-slate-800 dark:bg-[#0e1729] dark:text-slate-100"
    :content-style="{ padding: '0' }"
  >
    <template #header>
      <div class="panel-title text-blue-700 dark:text-sky-400">
        <Route :size="17" />
        <span>{{ appStore.activeMap.name || 'Navigasi arena' }}</span>
        <NTag size="small" :bordered="false" round>
          {{ hasPose ? 'Posisi dilaporkan' : 'Menunggu posisi' }}
        </NTag>
      </div>
    </template>
    <template #header-extra>
      <NPopover trigger="hover">
        <template #trigger>
          <span
            class="mono flex items-center gap-1.5 text-[11px] text-slate-500 dark:text-slate-400"
          >
            <Layers :size="14" />
            MAP v{{ appStore.activeMap.map_version }}
          </span>
        </template>
        {{ appStore.mapSync.synced ? 'Peta tersinkron dengan AGV' : 'Peta belum dikonfirmasi AGV' }}
        · Skala otomatis dinamis (cm)
      </NPopover>
    </template>

    <div class="arena-canvas bg-slate-50 dark:bg-[#0A1120]">
      <div class="map-coordinate top-left">
        <span class="text-slate-500 dark:text-slate-400">POSISI SAAT INI</span>
        <b class="mono text-blue-700 dark:text-sky-400">
          {{
            hasPose
              ? `${appStore.agv.pose.x_cm?.toFixed(1)}, ${appStore.agv.pose.y_cm?.toFixed(1)}`
              : '—, —'
          }}
          <small class="text-slate-500 dark:text-slate-400">cm</small>
        </b>
      </div>

      <div
        v-if="explorationBadge.show"
        class="map-explore-pill border px-3 py-1 text-[11px] font-bold shadow-sm"
        :class="explorationBadge.cls"
      >
        <Compass :size="13" class="inline-block mr-1 -mt-0.5" />
        {{ explorationBadge.text }}
      </div>

      <div class="map-coordinate top-right">
        <span class="text-slate-500 dark:text-slate-400">TUJUAN</span>
        <b class="text-blue-700 dark:text-sky-400">
          {{
            appStore.agv.state === 'EXPLORING'
              ? 'Eksplorasi Otonom'
              : destination
                ? formatStationName(destination, false, mapNodes)
                : 'Belum ada rute'
          }}
        </b>
      </div>

      <VueFlow
        id="agv-arena"
        :nodes="nodes"
        :edges="edges"
        :connection-mode="ConnectionMode.Loose"
        :nodes-draggable="false"
        :nodes-connectable="false"
        :elements-selectable="true"
        :delete-key-code="null"
        :zoom-on-scroll="false"
        :prevent-scrolling="false"
        :min-zoom="0.3"
        :max-zoom="2.5"
        :fit-view-options="{ padding: 0.3, maxZoom: 0.76 }"
        fit-view-on-init
        @edge-click="({ edge }) => (selectedEdgeId = selectedEdgeId === edge.id ? null : edge.id)"
        @pane-click="selectedEdgeId = null"
      >
        <Background :gap="24" :size="1" :pattern-color="mapPalette.grid" />

        <template #node-station="{ data }">
          <div
            class="map-node"
            :class="{
              station: data.station,
              active: data.active,
              'newly-discovered': data.newlyDiscovered,
            }"
          >
            <span v-if="data.newlyDiscovered" class="discovery-ring" />
            <Handle
              v-for="(position, index) in [
                Position.Top,
                Position.Right,
                Position.Bottom,
                Position.Left,
              ]"
              :id="['top', 'right', 'bottom', 'left'][index]"
              :key="position"
              type="source"
              :position="position"
              :connectable="false"
            />
            <span class="map-node-id">{{ data.id }}</span>
            <span v-if="data.label" class="map-node-label">{{ data.label }}</span>
          </div>
        </template>

        <template #node-agv="{ data }">
          <div class="map-agv" :class="{ moving: data.moving, exploring: data.exploring }">
            <span class="agv-radar" />
            <svg
              viewBox="-23 -23 46 46"
              width="46"
              height="46"
              :style="{ transform: `rotate(${data.theta}deg)` }"
              aria-label="Posisi dan arah AGV"
            >
              <path
                d="M18 0 L-13 12 L-6 0 L-13 -12 Z"
                :fill="agvIndicatorColor"
                :stroke="mapPalette.agvStroke"
                stroke-width="2"
              />
            </svg>
          </div>
        </template>

        <Controls position="bottom-right" :show-interactive="false" />
      </VueFlow>

      <div
        v-if="selectedEdge"
        class="map-edge-panel border-slate-200 bg-white text-slate-800 shadow-lg dark:border-slate-700 dark:bg-[#0e1729] dark:text-slate-100"
      >
        <div class="flex items-center justify-between gap-4">
          <strong class="text-slate-900 dark:text-white">Jalur {{ selectedEdge.id }}</strong>
          <NButton
            size="tiny"
            quaternary
            circle
            aria-label="Tutup detail jalur"
            @click="selectedEdgeId = null"
          >
            <template #icon><X :size="13" /></template>
          </NButton>
        </div>
        <p class="text-slate-600 dark:text-slate-300">
          {{ selectedEdge.length_cm }} cm ·
          {{
            selectedEdge.blocked
              ? `Terblokir (${selectedEdge.source || 'DETECTED'})`
              : 'Terbuka (Normal)'
          }}
        </p>
        <div class="flex flex-wrap gap-1.5">
          <NButton
            v-if="selectedEdge.blocked"
            size="small"
            type="primary"
            :loading="actionLoading"
            :disabled="appStore.role === 'viewer'"
            @click="handleBlockAction(false)"
          >
            Buka jalur
          </NButton>
          <template v-else>
            <NButton
              size="small"
              secondary
              :loading="actionLoading"
              :disabled="appStore.role === 'viewer'"
              @click="handleBlockAction(true)"
            >
              Blokir
            </NButton>
            <NButton
              size="small"
              type="error"
              secondary
              :loading="actionLoading"
              :disabled="appStore.role === 'viewer'"
              @click="handleBlockAction(true, true)"
            >
              Mendesak
            </NButton>
          </template>
        </div>
        <small class="text-slate-500 dark:text-slate-400">
          Perubahan jalur berlaku untuk arena bersama.
        </small>
      </div>

      <div class="map-floor-label">
        <span class="mono text-slate-600 dark:text-slate-300">
          {{ (appStore.activeMap.map_id || 'ARENA / 01').toUpperCase() }}
        </span>
        <span class="text-slate-500 dark:text-slate-400">
          {{ mapNodes.length }} titik · {{ mergedEdges.length }} jalur dipahami
        </span>
      </div>
    </div>

    <div class="map-bottom text-slate-600 dark:text-slate-300">
      <div class="map-legend">
        <span><i class="legend-dot bg-blue-600 dark:bg-sky-400" />Stasiun</span>
        <span>
          <Sparkles :size="12" class="text-emerald-600 dark:text-emerald-400" />
          Baru ditemukan
        </span>
        <span><i class="legend-line route" />Rute aktif</span>
        <span><i class="legend-line detected" />Blokir deteksi</span>
        <span><i class="legend-line blocked" />Blokir operator</span>
      </div>
      <span class="mono text-[11px] text-slate-500 dark:text-slate-400">
        {{ routeLength != null ? routeLength.toFixed(2) + ' m / rute' : 'Klik jalur untuk detail' }}
      </span>
    </div>
  </NCard>
</template>

<style scoped>
.arena-card { height: 100%; overflow: hidden; }
.arena-canvas {
  height: 420px;
  position: relative;
  overflow: hidden;
  border-top: 1px solid var(--border);
  border-bottom: 1px solid var(--border);
  background-image:
    linear-gradient(90deg, transparent 49.6%, var(--map-grid) 49.8%, var(--map-grid) 50%, transparent 50.2%),
    linear-gradient(transparent 49.6%, var(--map-grid) 49.8%, var(--map-grid) 50%, transparent 50.2%);
  background-size: 192px 192px;
}
.arena-canvas::after {
  content: '';
  position: absolute;
  inset: 0;
  box-shadow: inset 0 0 64px color-mix(in srgb, var(--map-bg) 65%, transparent);
  pointer-events: none;
}
.map-coordinate { position: absolute; top: 19px; z-index: 5; display: flex; flex-direction: column; gap: 6px; pointer-events: none; }
.map-coordinate span { font-size: 9px; font-weight: 600; letter-spacing: .12em; }
.map-coordinate b { font-size: 12px; font-weight: 700; }
.map-coordinate small { font-size: 10px; font-weight: 500; }
.top-left { left: 21px; }
.top-right { right: 21px; text-align: right; }
.map-explore-pill {
  position: absolute;
  top: 16px;
  left: 50%;
  transform: translateX(-50%);
  z-index: 6;
  border-radius: 9999px;
  white-space: nowrap;
  pointer-events: none;
}
.map-node {
  width: 38px;
  height: 38px;
  display: grid;
  place-items: center;
  border: 2px solid var(--map-road);
  background: var(--panel);
  border-radius: 50%;
  color: var(--secondary);
  font-size: 13px;
  font-weight: 700;
  position: relative;
  transition: transform 0.25s ease, box-shadow 0.3s ease, border-color 0.3s ease;
}
.map-node.station {
  border-color: var(--blue);
  color: var(--blue);
  box-shadow: 0 0 0 6px color-mix(in srgb, var(--blue) 12%, transparent);
  background: var(--blue-soft);
}
.map-node.active {
  box-shadow: 0 0 0 8px rgb(37 99 235 / 0.18), 0 0 22px rgb(56 189 248 / 0.28);
}
.map-node.newly-discovered {
  border-color: #10b981;
  color: #059669;
  transform: scale(1.1);
  box-shadow: 0 0 0 7px rgb(16 185 129 / 0.22), 0 0 24px rgb(16 185 129 / 0.45);
  animation: nodePopIn 0.45s cubic-bezier(0.16, 1, 0.3, 1);
}
:global(.dark) .map-node.newly-discovered {
  border-color: #34d399;
  color: #6ee7b7;
  box-shadow: 0 0 0 7px rgb(52 211 153 / 0.24), 0 0 26px rgb(56 189 248 / 0.45);
}
.discovery-ring {
  position: absolute;
  inset: -8px;
  border-radius: 50%;
  border: 2px solid #10b981;
  animation: discoveryPulse 1.6s ease-out infinite;
  pointer-events: none;
}
:global(.dark) .discovery-ring {
  border-color: #34d399;
}
.map-node-label {
  position: absolute;
  top: 46px;
  left: 50%;
  transform: translateX(-50%);
  white-space: nowrap;
  color: var(--text);
  font-size: 11.5px;
  font-weight: 600;
}
.map-agv { width: 38px; height: 38px; display: grid; place-items: center; position: relative; }
.map-agv svg { z-index: 2; filter: drop-shadow(0 2px 6px rgb(37 99 235 / 0.42)); }
.agv-radar {
  position: absolute;
  inset: -12px;
  border: 1.5px solid color-mix(in srgb, var(--blue) 45%, transparent);
  border-radius: 50%;
  box-shadow: 0 0 0 12px color-mix(in srgb, var(--blue) 7%, transparent);
}
.map-agv.exploring .agv-radar {
  border-color: rgb(16 185 129 / 0.65);
  box-shadow: 0 0 0 14px rgb(16 185 129 / 0.14);
}
.map-agv.moving .agv-radar { animation: radar 2.4s ease-out infinite; }
.map-floor-label { position: absolute; bottom: 20px; left: 22px; z-index: 4; pointer-events: none; display: flex; flex-direction: column; gap: 4px; font-size: 10px; }
.map-floor-label .mono { letter-spacing: .14em; font-size: 11px; font-weight: 600; }
.map-bottom { display: flex; align-items: center; justify-content: space-between; gap: 12px; padding: 14px 21px; flex-wrap: wrap; }
.map-legend { display: flex; flex-wrap: wrap; gap: 14px; font-size: 11px; font-weight: 500; }
.map-legend > span { display: flex; align-items: center; gap: 6px; }
.legend-dot { width: 9px; height: 9px; border-radius: 9999px; display: inline-block; }
.legend-line { width: 17px; height: 3px; border-radius: 9999px; background: var(--map-road); display: block; }
.legend-line.route { background: var(--map-route); }
.legend-line.detected { background: var(--orange); }
.legend-line.blocked { background: var(--red); }
.map-edge-panel { position: absolute; z-index: 10; bottom: 19px; left: 20px; padding: 13px; border-width: 1px; border-style: solid; border-radius: 11px; font-size: 12px; }
.map-edge-panel p { margin: 6px 0 11px; }
.map-edge-panel small { display: block; font-size: 10px; margin-top: 9px; }
:deep(.vue-flow__node) { border: none; background: transparent; }
:deep(.vue-flow__handle) { opacity: 0; width: 1px; height: 1px; min-width: 1px; min-height: 1px; border: none; }
:deep(.vue-flow__edge.selected .vue-flow__edge-path) { stroke: var(--blue); }
:deep(.vue-flow__controls) { bottom: 19px; right: 18px; border: 1px solid var(--border); border-radius: 8px; overflow: hidden; box-shadow: none; z-index: 8; }
:deep(.vue-flow__controls-button) { background: var(--panel); border-bottom: 1px solid var(--border); fill: var(--secondary); width: 28px; height: 27px; }
:deep(.vue-flow__controls-button:last-child) { border-bottom: none; }
:deep(.vue-flow__controls-button:hover) { background: var(--panel-soft); }
@keyframes radar { 0% { opacity: .85; transform: scale(.82); } 100% { opacity: 0; transform: scale(1.3); } }
@keyframes discoveryPulse { 0% { opacity: 0.9; transform: scale(0.85); } 100% { opacity: 0; transform: scale(1.55); } }
@keyframes nodePopIn { 0% { opacity: 0.3; transform: scale(0.5); } 100% { opacity: 1; transform: scale(1.1); } }
@media (max-width:800px) { .arena-canvas { height: 370px; } }
</style>

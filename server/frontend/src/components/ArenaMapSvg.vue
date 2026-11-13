<script setup lang="ts">
import { computed, ref } from 'vue'
import { appStore, setEdgeBlockStatus, showToast } from '../services/api'
import type { MapEdge, MapNode } from '../types/agv'

const selectedEdgeId = ref<string | null>(null)
const actionLoading = ref(false)

const nodes = computed<MapNode[]>(() => {
  return appStore.activeMap?.map?.nodes || []
})

const nodeById = computed<Record<string, MapNode>>(() => {
  const dict: Record<string, MapNode> = {}
  for (const n of nodes.value) {
    dict[n.id] = n
  }
  return dict
})

// Gabungkan definisi edge dari peta aktif dengan status runtime dari appStore.edges
const mergedEdges = computed<MapEdge[]>(() => {
  const mapEdges = appStore.activeMap?.map?.edges || []
  const statusById: Record<string, MapEdge> = {}
  for (const e of appStore.edges) {
    statusById[e.id] = e
  }
  return mapEdges.map((me) => ({
    ...me,
    ...(statusById[me.id] || {}),
  }))
})

const selectedEdge = computed<MapEdge | null>(() => {
  if (!selectedEdgeId.value) return null
  return mergedEdges.value.find((e) => e.id === selectedEdgeId.value) || null
})

// Set ID edge yang termasuk dalam rute aktif AGV
const activeRouteEdgeSet = computed<Set<string>>(() => {
  const set = new Set<string>()
  const route = appStore.agv?.route || []
  for (let i = 0; i < route.length - 1; i++) {
    const a = route[i]
    const b = route[i + 1]
    const cid = a < b ? `${a}-${b}` : `${b}-${a}`
    set.add(cid)
  }
  return set
})

// Konversi koordinat arena (x_cm, y_cm) [asal kiri-bawah] -> SVG viewBox 0..280
function toSvgX(xCm: number): number {
  return xCm
}

function toSvgY(yCm: number): number {
  return 280 - yCm
}

// Posisi AGV hanya digambar bila AGV sudah melaporkan pose (x_cm, y_cm); sebelum itu ikon disembunyikan
const agvHasPose = computed(
  () => typeof appStore.agv?.pose?.x_cm === 'number' && typeof appStore.agv?.pose?.y_cm === 'number',
)
const agvSvgX = computed(() => toSvgX(appStore.agv?.pose?.x_cm ?? 0))
const agvSvgY = computed(() => toSvgY(appStore.agv?.pose?.y_cm ?? 0))
// Di arena: 0° = +X (kanan), +90° = +Y (atas). Di SVG: rotasi positif searah jarum jam, sehingga -theta_deg
const agvSvgRotation = computed(() => -(appStore.agv?.pose?.theta_deg ?? 0))

const agvLedColor = computed(() => {
  const st = appStore.agv?.state
  if (st === 'E_STOP' || st === 'FAULT' || st === 'LOW_BATTERY') return '#ef4444'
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
  return '#10b981'
})

function selectEdge(edgeId: string) {
  selectedEdgeId.value = selectedEdgeId.value === edgeId ? null : edgeId
}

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
  } catch (err: unknown) {
    showToast(err instanceof Error ? err.message : 'Gagal mengubah blokir edge', 'error')
  } finally {
    actionLoading.value = false
  }
}

function formatRoleLabel(role: string | null): string {
  switch (role) {
    case 'gudang_bahan':
      return 'Gudang Bahan'
    case 'proses_1':
      return 'Proses 1'
    case 'proses_2':
      return 'Proses 2'
    case 'gudang_jadi':
      return 'Gudang Jadi'
    default:
      return ''
  }
}
</script>

<template>
  <div class="relative flex flex-col rounded-xl border border-slate-800 bg-slate-900/90 p-4 shadow-lg">
    <div class="mb-3 flex flex-wrap items-center justify-between gap-2">
      <div>
        <h2 class="text-sm font-bold uppercase tracking-wider text-slate-200">
          Peta Arena Live (Grid 3×3 — 280×280 cm)
        </h2>
        <p class="text-xs text-slate-400">
          Klik pada garis edge untuk memblokir (Biasa / Mendesak) atau membuka jalur
        </p>
      </div>

      <!-- Legenda Warna -->
      <div class="flex flex-wrap items-center gap-3 text-[11px] text-slate-300">
        <span class="flex items-center gap-1.5">
          <span class="inline-block h-2.5 w-2.5 rounded-full bg-sky-500"></span> Stasiun (A/C/G/I)
        </span>
        <span class="flex items-center gap-1.5">
          <span class="inline-block h-2.5 w-5 rounded bg-cyan-400"></span> Rute Aktif
        </span>
        <span class="flex items-center gap-1.5">
          <span class="inline-block h-2.5 w-5 rounded bg-amber-500"></span> Blokir Deteksi
        </span>
        <span class="flex items-center gap-1.5">
          <span class="inline-block h-2.5 w-5 rounded bg-rose-500"></span> Blokir Operator
        </span>
      </div>
    </div>

    <!-- Kanvas SVG Interaktif -->
    <div class="relative mx-auto w-full max-w-[520px] aspect-square rounded-lg border border-slate-800 bg-slate-950 p-2">
      <svg viewBox="0 0 280 280" class="h-full w-full select-none">
        <!-- Permukaan Lantai Arena 280x280 cm -->
        <rect x="2" y="2" width="276" height="276" rx="6" fill="#0f172a" stroke="#1e293b" stroke-width="2" />

        <!-- Batas Margin Aman 40 cm (Area Jalur 200x200 cm dari 40 s/d 240) -->
        <rect
          x="40"
          y="40"
          width="200"
          height="200"
          fill="none"
          stroke="#334155"
          stroke-width="1"
          stroke-dasharray="4 4"
        />

        <!-- 12 Edge (Garis Lakban & Indikator Blokir / Rute) -->
        <g v-for="edge in mergedEdges" :key="edge.id">
          <template v-if="nodeById[edge.a] && nodeById[edge.b]">
            <!-- Area Klik Lebar Transparan -->
            <line
              :x1="toSvgX(nodeById[edge.a].x)"
              :y1="toSvgY(nodeById[edge.a].y)"
              :x2="toSvgX(nodeById[edge.b].x)"
              :y2="toSvgY(nodeById[edge.b].y)"
              stroke="transparent"
              stroke-width="18"
              class="cursor-pointer"
              @click="selectEdge(edge.id)"
            />

            <!-- Sorotan Rute Aktif -->
            <line
              v-if="activeRouteEdgeSet.has(edge.id) && !edge.blocked"
              :x1="toSvgX(nodeById[edge.a].x)"
              :y1="toSvgY(nodeById[edge.a].y)"
              :x2="toSvgX(nodeById[edge.b].x)"
              :y2="toSvgY(nodeById[edge.b].y)"
              stroke="#22d3ee"
              stroke-width="9"
              stroke-opacity="0.28"
              stroke-linecap="round"
              class="pointer-events-none"
            />

            <!-- Garis Utama Edge -->
            <line
              :x1="toSvgX(nodeById[edge.a].x)"
              :y1="toSvgY(nodeById[edge.a].y)"
              :x2="toSvgX(nodeById[edge.b].x)"
              :y2="toSvgY(nodeById[edge.b].y)"
              :stroke="
                edge.blocked
                  ? edge.source === 'OPERATOR'
                    ? '#f43f5e'
                    : '#f59e0b'
                  : activeRouteEdgeSet.has(edge.id)
                    ? '#22d3ee'
                    : '#475569'
              "
              :stroke-width="selectedEdgeId === edge.id ? 6 : 4"
              :stroke-dasharray="edge.blocked ? '6 4' : 'none'"
              class="cursor-pointer transition-all duration-200"
              @click="selectEdge(edge.id)"
            />

            <!-- Label ID Edge & Status Blokir di Titik Tengah Edge -->
            <g
              :transform="`translate(${(toSvgX(nodeById[edge.a].x) + toSvgX(nodeById[edge.b].x)) / 2}, ${(toSvgY(nodeById[edge.a].y) + toSvgY(nodeById[edge.b].y)) / 2})`"
              class="cursor-pointer"
              @click="selectEdge(edge.id)"
            >
              <rect
                x="-16"
                y="-8"
                width="32"
                height="16"
                rx="3"
                :fill="
                  edge.blocked
                    ? edge.source === 'OPERATOR'
                      ? '#881337'
                      : '#78350f'
                    : '#1e293b'
                "
                :stroke="
                  selectedEdgeId === edge.id
                    ? '#38bdf8'
                    : edge.blocked
                      ? edge.source === 'OPERATOR'
                        ? '#f43f5e'
                        : '#f59e0b'
                      : '#334155'
                "
                stroke-width="1"
              />
              <text
                x="0"
                y="3"
                text-anchor="middle"
                font-size="7.5"
                font-weight="bold"
                :fill="edge.blocked ? '#ffffff' : '#cbd5e1'"
              >
                {{ edge.id }}
              </text>
              <text
                v-if="edge.blocked"
                x="0"
                y="14"
                text-anchor="middle"
                font-size="6"
                font-weight="bold"
                :fill="edge.source === 'OPERATOR' ? '#fda4af' : '#fcd34d'"
              >
                {{ edge.source === 'OPERATOR' ? (edge.urgent ? 'OP-URGENT' : 'OP-BLOCK') : `DET(#${edge.repeat_count || 1})` }}
              </text>
            </g>
          </template>
        </g>

        <!-- 9 Node (A-I) -->
        <g v-for="node in nodes" :key="node.id" :transform="`translate(${toSvgX(node.x)}, ${toSvgY(node.y)})`">
          <!-- Lingkaran Luar Stasiun -->
          <circle
            v-if="node.type === 'station'"
            r="14"
            fill="#0284c7"
            fill-opacity="0.18"
            stroke="#38bdf8"
            stroke-width="1.2"
          />
          <!-- Lingkaran Inti Node -->
          <circle
            :r="node.type === 'station' ? 10 : 8"
            :fill="
              node.type === 'station'
                ? '#0284c7'
                : node.type === 'cross'
                  ? '#ea580c'
                  : '#334155'
            "
            stroke="#f8fafc"
            stroke-width="1.5"
          />
          <text x="0" y="3.5" text-anchor="middle" font-size="9.5" font-weight="bold" fill="#ffffff">
            {{ node.id }}
          </text>
          <!-- Nama Peran Stasiun di Luar Margin -->
          <text
            v-if="node.role"
            x="0"
            :y="node.y < 140 ? 23 : -17"
            text-anchor="middle"
            font-size="7"
            font-weight="600"
            fill="#7dd3fc"
          >
            {{ formatRoleLabel(node.role) }}
          </text>
        </g>

        <!-- Ikon Robot AGV 1 (30 x 30 cm) dengan Transisi Halus & Arah Hadap theta_deg -->
        <g
          v-if="agvHasPose"
          :transform="`translate(${agvSvgX}, ${agvSvgY}) rotate(${agvSvgRotation})`"
          style="transition: transform 180ms linear"
        >
          <!-- Bodi AGV 30 x 30 cm (-15..15) -->
          <rect
            x="-15"
            y="-15"
            width="30"
            height="30"
            rx="4"
            fill="#0f172a"
            :stroke="agvLedColor"
            stroke-width="2.5"
          />
          <!-- Roda Penggerak Kiri & Kanan -->
          <rect x="-4" y="-17" width="8" height="3" rx="1" fill="#94a3b8" />
          <rect x="-4" y="14" width="8" height="3" rx="1" fill="#94a3b8" />
          <!-- Indikator Muatan di Atas Tray -->
          <rect
            v-if="appStore.agv.payload?.present"
            x="-8"
            y="-8"
            width="16"
            height="16"
            rx="2"
            fill="#38bdf8"
            fill-opacity="0.85"
          />
          <!-- Panah Arah Depan AGV (+X lokal) -->
          <polygon points="14,0 6,-5 6,5" :fill="agvLedColor" />
        </g>
      </svg>
    </div>

    <!-- Panel Interaksi Klik Edge (Blokir Biasa / Mendesak / Buka Blokir - FR-20 & FR-26) -->
    <div
      v-if="selectedEdge"
      class="mt-3 flex flex-wrap items-center justify-between gap-2 rounded-lg border border-sky-500/40 bg-slate-950/90 p-3"
    >
      <div>
        <div class="flex items-center gap-2">
          <span class="text-sm font-bold text-white">Edge {{ selectedEdge.id }}</span>
          <span
            class="rounded px-2 py-0.5 text-[10px] font-bold uppercase"
            :class="
              selectedEdge.blocked
                ? selectedEdge.source === 'OPERATOR'
                  ? 'bg-rose-950 text-rose-300 border border-rose-700'
                  : 'bg-amber-950 text-amber-300 border border-amber-700'
                : 'bg-emerald-950 text-emerald-300 border border-emerald-700'
            "
          >
            {{
              selectedEdge.blocked
                ? `TERBLOKIR (${selectedEdge.source || 'DETECTED'})`
                : 'TERBUKA (NORMAL)'
            }}
          </span>
        </div>
        <p class="mt-0.5 text-xs text-slate-400">
          Panjang: {{ selectedEdge.length_cm }} cm | EWMA:
          {{ selectedEdge.ewma_time_s ? `${selectedEdge.ewma_time_s.toFixed(2)}s` : selectedEdge.theory_time_s ? `${selectedEdge.theory_time_s.toFixed(2)}s (Teori)` : '—' }}
          (Sampel: {{ selectedEdge.sample_count || 0 }})
        </p>
      </div>

      <div class="flex flex-wrap items-center gap-2">
        <button
          v-if="!selectedEdge.blocked"
          type="button"
          :disabled="actionLoading || appStore.role === 'viewer'"
          class="rounded-lg bg-amber-600 px-3 py-1.5 text-xs font-semibold text-white hover:bg-amber-500 disabled:opacity-40"
          @click="handleBlockAction(true, false)"
        >
          Blokir Biasa
        </button>
        <button
          v-if="!selectedEdge.blocked"
          type="button"
          :disabled="actionLoading || appStore.role === 'viewer'"
          class="rounded-lg bg-rose-600 px-3 py-1.5 text-xs font-semibold text-white hover:bg-rose-500 disabled:opacity-40"
          @click="handleBlockAction(true, true)"
        >
          Blokir Mendesak (Urgent)
        </button>
        <button
          v-if="selectedEdge.blocked"
          type="button"
          :disabled="actionLoading || appStore.role === 'viewer'"
          class="rounded-lg bg-emerald-600 px-3 py-1.5 text-xs font-semibold text-white hover:bg-emerald-500 disabled:opacity-40"
          @click="handleBlockAction(false, false)"
        >
          Buka Blokir Edge
        </button>
        <button
          type="button"
          class="rounded-lg border border-slate-700 px-2.5 py-1.5 text-xs text-slate-300 hover:bg-slate-800"
          @click="selectedEdgeId = null"
        >
          Batal
        </button>
      </div>
    </div>
  </div>
</template>

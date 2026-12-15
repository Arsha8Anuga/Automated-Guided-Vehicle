import type { MapNode, UnitStepItem } from '../types/agv'

const STATE_LABELS: Record<string, string> = {
  BOOT: 'Memulai Sistem',
  POSE_UNKNOWN: 'Posisi Belum Diketahui',
  VERIFY_POSE: 'Memeriksa Posisi',
  IDLE: 'Siap',
  MOVING: 'Berjalan',
  EXPLORING: 'Menjelajahi Medan',
  AT_STATION: 'Di Stasiun',
  WAIT_OBSTACLE: 'Tertahan Halangan',
  WAIT_DECISION: 'Butuh Keputusan',
  PAUSED: 'Dijeda',
  SAFE_STOP: 'Berhenti',
  E_STOP: 'Berhenti Darurat',
  FAULT: 'Gangguan Sistem',
  LOW_BATTERY: 'Baterai Lemah',
  CHARGING: 'Mengisi Daya',
  UNKNOWN: 'Offline / Tidak Diketahui',
}

const SUBSTATE_LABELS: Record<string, string> = {
  EDGE_CHECK: 'Memeriksa jalur',
  FOLLOW_LINE: 'Mengikuti jalur',
  APPROACH_NODE: 'Mendekati titik stasiun',
  AT_NODE: 'Tiba di titik stasiun',
  TURNING: 'Sedang berputar arah',
  RETURNING: 'Kembali ke titik sebelumnya',
  MANUAL_DRIVE: 'Kendali manual aktif',
  LOADING: 'Mengambil barang (Loading)',
  UNLOADING: 'Menurunkan barang (Unloading)',
  EXPLORE_SCAN: 'Memindai cabang garis (0°/±90°/180°)',
  EXPLORE_LINE: 'Menyusuri jalur baru (Odometri + IR)',
  EXPLORE_BACKTRACK: 'Backtrack menuju frontier terdekat',
}

const MODE_LABELS: Record<string, string> = {
  AUTO: 'Otomatis',
  SEMI_AUTO: 'Semi-Otomatis',
  MANUAL: 'Manual',
  MAINTENANCE: 'Maintenance',
  UNKNOWN: 'Mode belum diketahui',
}

const STATION_NAMES: Record<string, string> = {
  A: 'Gudang Bahan',
  C: 'Proses 1',
  G: 'Proses 2',
  I: 'Gudang Jadi',
}

const ROLE_LABELS: Record<string, string> = {
  gudang_bahan: 'Gudang Bahan',
  proses: 'Stasiun Proses',
  proses_1: 'Proses 1',
  proses_2: 'Proses 2',
  proses_3: 'Proses 3',
  proses_4: 'Proses 4',
  gudang_jadi: 'Gudang Jadi',
}

const STEP_STATUS_LABELS: Record<string, string> = {
  PENDING: 'Menunggu',
  QUEUED: 'Dalam Antrean',
  IN_TRANSIT: 'Sedang Dikirim',
  WAITING_PROCESS: 'Sedang Diproses',
  IN_PROGRESS: 'Sedang Diproses',
  COMPLETED: 'Selesai',
}

export function formatRoleName(role?: string | null): string {
  if (!role) return ''
  const key = role.trim().toLowerCase()
  if (ROLE_LABELS[key]) return ROLE_LABELS[key]
  if (key.startsWith('proses_')) {
    return `Proses ${key.slice('proses_'.length)}`
  }
  if (key === 'junction' || key === 'tee' || key === 'cross') return ''
  return role
}

export function formatAgvStateLabel(state?: string | null): string {
  if (!state) return 'Tidak Diketahui'
  return STATE_LABELS[state] || state
}

export function formatAgvSubstateLabel(substate?: string | null): string {
  if (!substate) return ''
  return SUBSTATE_LABELS[substate] || substate
}

export function formatAgvModeLabel(mode?: string | null): string {
  if (!mode) return 'Mode belum diketahui'
  return MODE_LABELS[mode] || mode
}

export function formatStationName(
  nodeId?: string | null,
  includeNumber = false,
  activeNodes?: MapNode[],
): string {
  if (!nodeId) return '-'

  let dynamicName = ''
  if (activeNodes && activeNodes.length > 0) {
    const found = activeNodes.find((n) => n.id === nodeId)
    if (found) {
      dynamicName = formatRoleName(found.role || found.station_role)
    }
  }

  const name = dynamicName || STATION_NAMES[nodeId]
  if (!name) return `Titik ${nodeId}`
  if (!includeNumber) return `${name} (${nodeId})`

  const orderMap: Record<string, number> = { A: 1, C: 2, G: 3, I: 4 }
  const num = orderMap[nodeId]
  return num ? `${num}. ${name}` : name
}

export function formatStepLabel(step: UnitStepItem, activeNodes?: MapNode[]): string {
  const resolveShort = (id?: string | null) => {
    if (!id) return '?'
    if (activeNodes && activeNodes.length > 0) {
      const n = activeNodes.find((item) => item.id === id)
      const rName = formatRoleName(n?.role || n?.station_role)
      if (rName) return `${rName} (${id})`
    }
    return STATION_NAMES[id] ? `${STATION_NAMES[id]} (${id})` : id
  }

  if (step.type === 'transport') {
    return `${resolveShort(step.from)} → ${resolveShort(step.to)}`
  }
  const stId = step.station || '?'
  return resolveShort(stId)
}

export function formatStepStatusLabel(status?: string | null): string {
  if (!status) return '-'
  return STEP_STATUS_LABELS[status] || status
}

export function isAgvErrorOrStoppedState(state?: string | null): boolean {
  return (
    state === 'SAFE_STOP' ||
    state === 'E_STOP' ||
    state === 'FAULT' ||
    state === 'POSE_UNKNOWN' ||
    state === 'LOW_BATTERY'
  )
}

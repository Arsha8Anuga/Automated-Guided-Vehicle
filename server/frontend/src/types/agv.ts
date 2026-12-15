export type UserRole = 'viewer' | 'operator' | 'engineer'

export type AGVMode = 'AUTO' | 'SEMI_AUTO' | 'MANUAL' | 'MAINTENANCE'

// Sumber data (kontrak v1.1): AGV nyata atau simulator Unity. Tidak pernah dicampur.
export type DataSource = 'real' | 'sim'

export type AGVState =
  | 'BOOT'
  | 'POSE_UNKNOWN'
  | 'VERIFY_POSE'
  | 'IDLE'
  | 'MOVING'
  | 'EXPLORING'
  | 'AT_STATION'
  | 'WAIT_OBSTACLE'
  | 'WAIT_DECISION'
  | 'PAUSED'
  | 'SAFE_STOP'
  | 'E_STOP'
  | 'FAULT'
  | 'LOW_BATTERY'
  | 'CHARGING' // v1.1: charger tercolok, motor dikunci firmware
  | 'UNKNOWN' // hanya di sisi server/UI: belum ada laporan dari AGV (offline)

export type AGVSubstate =
  | 'EDGE_CHECK'
  | 'FOLLOW_LINE'
  | 'APPROACH_NODE'
  | 'AT_NODE'
  | 'TURNING'
  | 'RETURNING'
  | 'MANUAL_DRIVE'
  | 'LOADING'
  | 'UNLOADING'
  | 'EXPLORE_SCAN'
  | 'EXPLORE_LINE'
  | 'EXPLORE_BACKTRACK'
  | null

export type BatteryLevel = 'OK' | 'WARNING' | 'LOW' | 'CRITICAL'

// Nilai terukur bernilai null sampai AGV benar-benar mengirim data (snapshot awal = offline/UNKNOWN)
export interface AGVPose {
  node: string | null
  facing_edge?: string | null
  edge: [string, string] | string[] | null
  s_cm: number | null
  x_cm: number | null
  y_cm: number | null
  theta_deg: number | null
}

// Blok `power` telemetry v1.1 (arus rail dari shunt R005, resolusi 0,01 A)
export interface PowerBlock {
  vbat_v?: number | null
  ibat_a?: number | null
  cells_v?: number[] | null
  rails_a?: Record<string, number | null> | null
}

export interface AGVSnapshot {
  agv_id: number
  source?: DataSource
  state: AGVState
  substate: AGVSubstate
  stm_state: string | null
  esp_state: string | null
  mode: AGVMode | 'UNKNOWN'
  ready: boolean
  pose_valid: boolean
  map_version: number | null
  mission_id: string | null
  step: string | null
  pose: AGVPose
  vel: {
    v_mms: number | null
    w_mrads: number | null
  }
  battery: {
    soc: number | null
    v: number | null
    i_a: number | null
    level: BatteryLevel | null
  }
  power?: PowerBlock | null
  line?: { status?: string; pos_mm?: number | null } | null
  enc?: { ticks_l?: number; ticks_r?: number; cpr?: number } | null
  imu?: { yaw_deg?: number; bias_est_dps?: number } | null
  ml?: { anomaly_score?: number | null } | null
  payload: {
    present: boolean
    weight_g: number | null
    stable?: boolean | null
  }
  temp_c: {
    driver: number | null
    battery: number | null
  }
  route: string[]
  semi_auto_queue?: string[]
  active_alarms: string[]
  conn: {
    hp: 'online' | 'offline' | string
    esp: 'online' | 'offline' | string
  }
  supervisor: {
    esp_state: string | null
    hp_alive: boolean
    stm_alive: boolean
    safe_ok: boolean
    v_baterai: number | null
  }
  fw: {
    stm: string | null
    esp: string | null
    hp: string | null
  }
  rssi_dbm: number | null
  ts: number | null
}

export interface MapNode {
  id: string
  x: number
  y: number
  x_cm?: number
  y_cm?: number
  type: 'station' | 'tee' | 'cross' | string
  role: string | null
  station_role?: string | null
  rfid_uid: string
  mag_heading_deg?: number | null
}

export interface MapEdge {
  id: string
  a: string
  b: string
  from?: string
  to?: string
  length_cm: number
  heading_deg: number
  blocked?: boolean
  source?: 'OPERATOR' | 'DETECTED' | null
  urgent?: boolean
  repeat_count?: number
  reopen_at_ts?: number | null
  sample_count?: number
  ewma_time_s?: number | null
  theory_time_s?: number
  // Waktu tempuh rata-rata simulator (acuan teoretis), terpisah dari data nyata
  sim_sample_count?: number
  sim_avg_time_s?: number | null
}

export interface DiscoveredStationsSummary {
  gudang_bahan?: string | null
  proses?: string[]
  gudang_jadi?: string | null
  all_stations?: string[]
}

export interface WorkflowTemplateStep {
  step_no: number
  type: 'transport' | 'process'
  from?: string
  to?: string
  station?: string
}

export interface ActiveMapDoc {
  map_id?: string
  name?: string
  description?: string
  map_version: number
  sha256: string
  state: string
  exploration_status?: 'UNEXPLORED' | 'EXPLORING' | 'STOPPED' | 'COMPLETED' | string
  explored?: boolean
  progress_pct?: number
  discovered_nodes?: number
  total_nodes?: number
  discovered_edges?: number
  total_edges?: number
  start_node?: string
  stations_workflow?: WorkflowTemplateStep[]
  discovered_stations?: DiscoveredStationsSummary
  map: {
    map_id?: string
    name?: string
    map_version: number
    units: string
    origin: string
    nodes: MapNode[]
    edges: MapEdge[]
  }
}

export interface TerrainPresetItem {
  map_id: string
  name: string
  description: string
  start_node: string
  default_explored: boolean
  node_count: number
  edge_count: number
  station_count: number
}

export interface AlarmItem {
  alarm_id: string
  code: string
  severity: 'INFO' | 'WARNING' | 'CRITICAL' | string
  // `source` = sumber data (real/sim); `origin` = komponen pengirim (stm/esp/hp/backend)
  source?: DataSource | string
  origin?: string
  active: boolean
  acked?: boolean
  ack_by?: string | null
  acked_by?: string | null
  acked_at?: number | null
  ts?: number
  raised_at?: number
  cleared_at?: number | null
  data?: Record<string, unknown>
}

export interface ParamItem {
  key: string
  value: number
  default: number
  min: number
  unit: string
  class: 'O' | 'S' | 'A' | string
  symbol?: string
  description?: string
  requirement?: string[]
}

export interface UnitStepItem {
  step_id: string
  step_no: number
  type: 'transport' | 'process'
  from?: string | null
  to?: string | null
  station?: string | null
  status: 'PENDING' | 'QUEUED' | 'IN_TRANSIT' | 'WAITING_PROCESS' | 'COMPLETED' | string
  mission_id?: string | null
  started_at?: number | null
  completed_at?: number | null
}

export interface ProductionUnit {
  unit_id: string
  wo_id: string
  index: number
  unit_index: number
  status: 'IN_PROGRESS' | 'COMPLETED' | 'CANCELLED' | string
  current_step_index: number
  steps: UnitStepItem[]
  created_at: number
  wo_released_at?: number
  completed_at?: number | null
  lead_time_s?: number | null
}

export interface WorkOrder {
  wo_id: string
  template: string
  qty: number
  payload_max_g: number
  source?: DataSource
  status: 'DRAFT' | 'RELEASED' | 'IN_PROGRESS' | 'COMPLETED' | 'CANCELLED' | string
  created_at: number
  released_at?: number | null
  completed_at?: number | null
  created_by?: string
  units?: ProductionUnit[]
}

export interface MissionItem {
  mission_id: string
  source?: DataSource
  seq_no?: number
  wo_id?: string | null
  unit?: number
  unit_id?: string | null
  step_id?: string | null
  step_no?: number | null
  from: string
  to: string
  payload_max_g: number
  map_version: number
  status:
    | 'CREATED'
    | 'QUEUED'
    | 'DISPATCHED'
    | 'ACCEPTED'
    | 'TO_PICKUP'
    | 'LOADING'
    | 'TO_DROPOFF'
    | 'UNLOADING'
    | 'WAIT_DECISION'
    | 'COMPLETED'
    | 'FAILED'
    | 'CANCELLED'
    | string
  route: string[]
  eta_s: number
  // Acuan tetap Performance (ETA teori parameter kontrak, bukan EWMA)
  theory_eta_s?: number | null
  eta_detail?: {
    eta_s: number
    theory_eta_s: number
    method: 'THEORY' | 'EWMA' | string
  }
  reason?: string | null
  created_at: number
  queued_at?: number | null
  dispatched_at?: number | null
  accepted_at?: number | null
  completed_at?: number | null
  cycle_time_s?: number | null
  queue_time_s?: number | null
  timeline?: Record<string, number>
  loading_weight_g?: number | null
  unloading_weight_g?: number | null
  obstacle_count?: number
  reroute_count?: number
  alarms?: string[]
  had_incident?: boolean
  operational_stats?: {
    current_avg_a?: number
    current_peak_a?: number
    temp_driver_max_c?: number
    temp_battery_max_c?: number
    energy_wh?: number
    telemetry_samples?: number
  }
}

// A, P, Q, OEE, dan utilisasi bernilai null bila belum ada data (jangan ditampilkan sebagai 100 %)
export interface KpiMetrics {
  source?: DataSource
  from_ts: number
  to_ts: number
  period_s: number
  ct_m_s: number
  cycle_time_s: number
  total_cycle_time_s: number
  lt_u_s: number
  lead_time_s: number
  q_m_s: number
  queue_time_s: number
  r_p_unit_per_hour: number
  production_rate_uph: number
  utilization: number | null
  u: number | null
  availability: number | null
  a: number | null
  performance: number | null
  p: number | null
  quality: number | null
  q: number | null
  oee: number | null
  performance_reference?: string
  counts: {
    missions_completed: number
    missions_failed: number
    missions_without_incident: number
    units_completed: number
  }
  t_available_s: number
  t_downtime_s: number
}

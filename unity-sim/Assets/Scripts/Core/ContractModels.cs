using System;
using System.Collections.Generic;
using UnityEngine;

namespace AGV.Core
{
    // =========================================================================
    // 1. Enum Resmi Kontrak Protokol AGV (contracts/enums/enums.json)
    // =========================================================================

    public enum AGVMode
    {
        AUTO,
        SEMI_AUTO,
        MANUAL,
        MAINTENANCE
    }

    public enum AlarmSeverity
    {
        INFO,
        WARNING,
        CRITICAL
    }

    public enum AGVState
    {
        BOOT,
        POSE_UNKNOWN,
        VERIFY_POSE,
        IDLE,
        MOVING,
        AT_STATION,
        WAIT_OBSTACLE,
        WAIT_DECISION,
        PAUSED,
        SAFE_STOP,
        E_STOP,
        FAULT,
        LOW_BATTERY,
        CHARGING // Kontrak v1.1: charger tercolok, motor dikunci firmware (belum disimulasikan di Unity)
    }

    public enum AGVSubstate
    {
        NONE,
        EDGE_CHECK,
        FOLLOW_LINE,
        APPROACH_NODE,
        AT_NODE,
        TURNING,
        RETURNING,
        MANUAL_DRIVE,
        LOADING,
        UNLOADING
    }

    public enum STMState
    {
        INIT,
        DISABLED,
        RUN,
        RAMP_STOP,
        LOCKED,
        FAULT,
        ESTOP
    }

    public enum ESPState
    {
        STARTUP,
        NORMAL,
        HP_LOST,
        STM_LOST,
        HP_RESTART
    }

    public enum MissionStatus
    {
        CREATED,
        QUEUED,
        DISPATCHED,
        ACCEPTED,
        TO_PICKUP,
        LOADING,
        TO_DROPOFF,
        UNLOADING,
        WAIT_DECISION,
        COMPLETED,
        FAILED,
        CANCELLED
    }

    public enum BatteryLevel
    {
        OK,
        WARNING,
        LOW,
        CRITICAL
    }

    /// <summary>
    /// Warna indikator lampu status keliling AGV (IF-32).
    /// Hijau = siap/berjalan, Kuning = menunggu/loading/peringatan, Merah = fault/E-stop.
    /// </summary>
    public enum LEDStatusColor
    {
        GREEN = 0,
        YELLOW = 1,
        RED = 2,
        Green = 0,
        Yellow = 1,
        Red = 2
    }

    // =========================================================================
    // 2. Model Peta Arena Grid 3x3 (contracts/maps/map_v1.json)
    // =========================================================================

    [Serializable]
    public class MapContract
    {
        public string map_id = "default_3x3";
        public string name = "Arena Default 3×3";
        public int map_version = 1;
        public bool explored = true;
        public string units = "cm";
        public string origin = "kiri-bawah";
        public List<MapNodeData> nodes = new List<MapNodeData>();
        public List<MapEdgeData> edges = new List<MapEdgeData>();

        public void NormalizeV2()
        {
            if (nodes != null)
            {
                for (int i = 0; i < nodes.Count; i++)
                {
                    nodes[i]?.SyncV2Fields();
                }
            }
            if (edges != null)
            {
                for (int i = 0; i < edges.Count; i++)
                {
                    edges[i]?.SyncV2Fields();
                }
            }
        }
    }

    [Serializable]
    public class MapNodeData
    {
        public string id;
        public float x;
        public float y;
        public float x_cm;
        public float y_cm;
        public string type;
        public string role;
        public string station_role;
        public string rfid_uid;
        public float mag_heading_deg;

        public bool IsStation => string.Equals(type, "station", StringComparison.OrdinalIgnoreCase);

        public void SyncV2Fields()
        {
            if (Mathf.Abs(x) < 0.001f && Mathf.Abs(x_cm) >= 0.001f) x = x_cm;
            else x_cm = x;

            if (Mathf.Abs(y) < 0.001f && Mathf.Abs(y_cm) >= 0.001f) y = y_cm;
            else y_cm = y;

            if (string.IsNullOrEmpty(role) && !string.IsNullOrEmpty(station_role) &&
                !string.Equals(station_role, "junction", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(station_role, "tee", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(station_role, "cross", StringComparison.OrdinalIgnoreCase))
            {
                role = station_role;
            }
            if (string.IsNullOrEmpty(station_role))
            {
                station_role = string.IsNullOrEmpty(role) ? "junction" : role;
            }
            if (!string.IsNullOrEmpty(role) && string.IsNullOrEmpty(type))
            {
                type = "station";
            }
            else if (string.IsNullOrEmpty(type))
            {
                type = "tee";
            }
        }

        public MapNodeData Clone()
        {
            SyncV2Fields();
            return new MapNodeData
            {
                id = id,
                x = x,
                y = y,
                x_cm = x_cm,
                y_cm = y_cm,
                type = type,
                role = role,
                station_role = station_role,
                rfid_uid = rfid_uid,
                mag_heading_deg = mag_heading_deg
            };
        }

        public Vector3 ToWorldPosition(float yHeight = 0f)
        {
            return new Vector3(x * 0.01f, yHeight, y * 0.01f);
        }
    }

    [Serializable]
    public class MapEdgeData
    {
        public string id;
        public string a;
        public string b;
        public string from;
        public string to;
        public float length_cm = 100f;
        public float heading_deg = 0f;

        // Status runtime dari arena/edges
        public bool blocked = false;
        public string source = null;
        public bool urgent = false;
        public int repeat_count = 0;
        public long reopen_at_ts = 0;

        public void SyncV2Fields()
        {
            if (string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(from)) a = from;
            if (string.IsNullOrEmpty(b) && !string.IsNullOrEmpty(to)) b = to;
            if (string.IsNullOrEmpty(from)) from = a;
            if (string.IsNullOrEmpty(to)) to = b;
            if (string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b))
            {
                id = string.CompareOrdinal(a, b) <= 0 ? $"{a}-{b}" : $"{b}-{a}";
            }
        }

        public MapEdgeData Clone()
        {
            SyncV2Fields();
            return new MapEdgeData
            {
                id = id,
                a = a,
                b = b,
                from = from,
                to = to,
                length_cm = length_cm,
                heading_deg = heading_deg,
                blocked = blocked,
                source = source,
                urgent = urgent,
                repeat_count = repeat_count,
                reopen_at_ts = reopen_at_ts
            };
        }
    }

    // =========================================================================
    // 3. Model Enum Bersama (contracts/enums/enums.json)
    // =========================================================================

    [Serializable]
    public class EnumsContract
    {
        public string contract_version = "1.4.0";
        public List<string> modes = new List<string>();
        public List<string> severities = new List<string>();
        public List<string> agv_states = new List<string>();
        public List<string> agv_substates = new List<string>();
        public List<string> stm_states = new List<string>();
        public List<string> esp_states = new List<string>();
        public List<string> mission_statuses = new List<string>();
        public List<string> wo_statuses = new List<string>();
        public List<string> cmd_types = new List<string>();
        public List<string> decision_choices = new List<string>();
        public List<string> cancel_follow_ups = new List<string>();
        public List<string> cmd_ack_results = new List<string>();
        public List<string> map_ack_results = new List<string>();
        public List<string> event_types = new List<string>();
        public List<string> user_roles = new List<string>();
        public List<string> param_classes = new List<string>();
    }

    // =========================================================================
    // 4. Model Parameter Perilaku (contracts/params/default_params.json)
    // =========================================================================

    [Serializable]
    public class ParamEntryFloat
    {
        public float @default;
        public float min;
        public string unit;
        public string @class;
        public string symbol;
        public List<string> requirement;
        public string description;
    }

    [Serializable]
    public class ParamClassesDefinition
    {
        public string O;
        public string S;
        public string A;
    }

    [Serializable]
    public class DefaultParamsMap
    {
        public ParamEntryFloat obstacle_wait_s;
        public ParamEntryFloat edge_reopen_base_s;
        public ParamEntryFloat edge_reopen_max_s;
        public ParamEntryFloat edge_block_repeat_limit;
        public ParamEntryFloat heading_tolerance_deg;
        public ParamEntryFloat approach_distance_cm;
        public ParamEntryFloat v_edge;
        public ParamEntryFloat v_approach;
        public ParamEntryFloat v_max;
        public ParamEntryFloat v_manual_max;
        public ParamEntryFloat obstacle_zone_cm;
        public ParamEntryFloat line_lost_cm;
        public ParamEntryFloat scada_link_timeout_s;
        public ParamEntryFloat cmd_timeout_ms;
        public ParamEntryFloat hp_heartbeat_timeout_ms;
        public ParamEntryFloat decel_emergency;
        public ParamEntryFloat reverse_max_cm;
        public ParamEntryFloat ir_offset_cm;
        public ParamEntryFloat ir_spot_d_mm;
        public ParamEntryFloat ir_adc_white;
        public ParamEntryFloat ir_adc_black;
        public ParamEntryFloat node_marker_cm;
        public ParamEntryFloat node_creep_margin_cm;
        public ParamEntryFloat pid_kp;
        public ParamEntryFloat pid_ki;
        public ParamEntryFloat pid_kd;
        public ParamEntryFloat pid_w_max;
        public ParamEntryFloat encoder_cpr;
        public ParamEntryFloat rfid_read_radius_mm;
        public ParamEntryFloat rfid_search_mm;
        public ParamEntryFloat psi_align_max_deg;
        public ParamEntryFloat gyro_bias_gain;
        public ParamEntryFloat node_overhead_s;
        public ParamEntryFloat t_turn_90_s;
        public ParamEntryFloat t_turn_180_s;
    }

    [Serializable]
    public class DefaultParamsContract
    {
        public string contract_version = "1.4.0";
        public ParamClassesDefinition classes;
        public DefaultParamsMap @params;
    }

    /// <summary>
    /// Nilai runtime parameter perilaku AGV yang telah diekstrak dari default_params.json.
    /// </summary>
    [Serializable]
    public class AGVRuntimeParams
    {
        [Header("Kelas O - Operasional")]
        public float obstacle_wait_s = 12f;
        public float edge_reopen_base_s = 30f;
        public float edge_reopen_max_s = 240f;
        public int edge_block_repeat_limit = 3;
        public float heading_tolerance_deg = 12f;
        public float approach_distance_cm = 15f;
        public float v_edge = 0.12f;     // Kontrak v1.1 (motor N20 6 V 71 rpm, roda 60 mm)
        public float v_approach = 0.06f;

        [Header("Kelas S - Safety")]
        public float v_max = 0.15f;
        public float v_manual_max = 0.10f;
        public float obstacle_zone_cm = 35f;
        public float obstacle_zone_min_cm = 20f;
        public float obstacle_zone_approach_cm = 20f;
        public float line_lost_cm = 5f;
        public float scada_link_timeout_s = 3f;

        [Header("Kelas A - Batas Absolut Firmware")]
        public float cmd_timeout_ms = 200f;
        public float hp_heartbeat_timeout_ms = 500f;
        public float decel_emergency = 1.0f;
        public float reverse_max_cm = 5f;

        [Header("Parameter Kontrak v1.2 - Keyakinan Firmware")]
        public float ir_offset_cm = 10f;
        public float ir_spot_d_mm = 6f;
        public float ir_adc_white = 300f;
        public float ir_adc_black = 3800f;
        public float node_marker_cm = 12f;
        public float node_creep_margin_cm = 2f;
        public float pid_kp = 0.02f;
        public float pid_ki = 0f;
        public float pid_kd = 0.001f;
        public float pid_w_max = 0.5f;
        public int encoder_cpr = 5880;
        public float rfid_read_radius_mm = 20f;
        public float rfid_search_mm = 80f;
        public float psi_align_max_deg = 0.05f;
        public float gyro_bias_gain = 0.5f;
        public float node_overhead_s = 0.1f;
        public float t_turn_90_s = 3.99f;
        public float t_turn_180_s = 7.13f;

        [Header("Konstanta Kinematika & Baterai Bagian 4")]
        public float accel_normal = 0.50f;
        public float decel_normal = 0.50f;
        public float omega_turn_rads = 0.50f; // FR-50: putar di tempat 0,5 rad/s
        public float max_payload_g = 1000f;   // Usulan OPEN-18 (belum final): OVERWEIGHT bila > 1000 g
        public float battery_warn_pct = 30f;
        public float battery_low_pct = 20f;
        public float battery_crit_pct = 10f;

        public static AGVRuntimeParams FromContract(DefaultParamsContract contract)
        {
            var p = new AGVRuntimeParams();
            if (contract == null || contract.@params == null)
            {
                return p;
            }

            var m = contract.@params;
            if (m.obstacle_wait_s != null && m.obstacle_wait_s.@default > 0) p.obstacle_wait_s = m.obstacle_wait_s.@default;
            if (m.edge_reopen_base_s != null && m.edge_reopen_base_s.@default > 0) p.edge_reopen_base_s = m.edge_reopen_base_s.@default;
            if (m.edge_reopen_max_s != null && m.edge_reopen_max_s.@default > 0) p.edge_reopen_max_s = m.edge_reopen_max_s.@default;
            if (m.edge_block_repeat_limit != null && m.edge_block_repeat_limit.@default > 0) p.edge_block_repeat_limit = Mathf.RoundToInt(m.edge_block_repeat_limit.@default);
            if (m.heading_tolerance_deg != null && m.heading_tolerance_deg.@default > 0) p.heading_tolerance_deg = m.heading_tolerance_deg.@default;
            if (m.approach_distance_cm != null && m.approach_distance_cm.@default > 0) p.approach_distance_cm = m.approach_distance_cm.@default;
            if (m.v_edge != null && m.v_edge.@default > 0) p.v_edge = m.v_edge.@default;
            if (m.v_approach != null && m.v_approach.@default > 0) p.v_approach = m.v_approach.@default;
            if (m.v_max != null && m.v_max.@default > 0) p.v_max = m.v_max.@default;
            if (m.v_manual_max != null && m.v_manual_max.@default > 0) p.v_manual_max = m.v_manual_max.@default;
            if (m.obstacle_zone_cm != null && m.obstacle_zone_cm.@default > 0)
            {
                p.obstacle_zone_cm = m.obstacle_zone_cm.@default;
                if (m.obstacle_zone_cm.min > 0)
                {
                    p.obstacle_zone_min_cm = m.obstacle_zone_cm.min;
                    p.obstacle_zone_approach_cm = m.obstacle_zone_cm.min;
                }
            }
            if (m.line_lost_cm != null && m.line_lost_cm.@default > 0) p.line_lost_cm = m.line_lost_cm.@default;
            if (m.scada_link_timeout_s != null && m.scada_link_timeout_s.@default > 0) p.scada_link_timeout_s = m.scada_link_timeout_s.@default;
            if (m.cmd_timeout_ms != null && m.cmd_timeout_ms.@default > 0) p.cmd_timeout_ms = m.cmd_timeout_ms.@default;
            if (m.hp_heartbeat_timeout_ms != null && m.hp_heartbeat_timeout_ms.@default > 0) p.hp_heartbeat_timeout_ms = m.hp_heartbeat_timeout_ms.@default;
            if (m.decel_emergency != null && m.decel_emergency.@default > 0) p.decel_emergency = m.decel_emergency.@default;
            if (m.reverse_max_cm != null && m.reverse_max_cm.@default > 0) p.reverse_max_cm = m.reverse_max_cm.@default;

            if (m.ir_offset_cm != null && m.ir_offset_cm.@default > 0) p.ir_offset_cm = m.ir_offset_cm.@default;
            if (m.ir_spot_d_mm != null && m.ir_spot_d_mm.@default > 0) p.ir_spot_d_mm = m.ir_spot_d_mm.@default;
            if (m.ir_adc_white != null && m.ir_adc_white.@default >= 0) p.ir_adc_white = m.ir_adc_white.@default;
            if (m.ir_adc_black != null && m.ir_adc_black.@default > 0) p.ir_adc_black = m.ir_adc_black.@default;
            if (m.node_marker_cm != null && m.node_marker_cm.@default > 0) p.node_marker_cm = m.node_marker_cm.@default;
            if (m.node_creep_margin_cm != null && m.node_creep_margin_cm.@default >= 0) p.node_creep_margin_cm = m.node_creep_margin_cm.@default;
            if (m.pid_kp != null && m.pid_kp.@default >= 0) p.pid_kp = m.pid_kp.@default;
            if (m.pid_ki != null && m.pid_ki.@default >= 0) p.pid_ki = m.pid_ki.@default;
            if (m.pid_kd != null && m.pid_kd.@default >= 0) p.pid_kd = m.pid_kd.@default;
            if (m.pid_w_max != null && m.pid_w_max.@default > 0) p.pid_w_max = m.pid_w_max.@default;
            if (m.encoder_cpr != null && m.encoder_cpr.@default > 0) p.encoder_cpr = Mathf.RoundToInt(m.encoder_cpr.@default);
            if (m.rfid_read_radius_mm != null && m.rfid_read_radius_mm.@default > 0) p.rfid_read_radius_mm = m.rfid_read_radius_mm.@default;
            if (m.rfid_search_mm != null && m.rfid_search_mm.@default > 0) p.rfid_search_mm = m.rfid_search_mm.@default;
            if (m.psi_align_max_deg != null && m.psi_align_max_deg.@default > 0) p.psi_align_max_deg = m.psi_align_max_deg.@default;
            if (m.gyro_bias_gain != null && m.gyro_bias_gain.@default >= 0) p.gyro_bias_gain = m.gyro_bias_gain.@default;
            if (m.node_overhead_s != null && m.node_overhead_s.@default >= 0) p.node_overhead_s = m.node_overhead_s.@default;
            if (m.t_turn_90_s != null && m.t_turn_90_s.@default > 0) p.t_turn_90_s = m.t_turn_90_s.@default;
            if (m.t_turn_180_s != null && m.t_turn_180_s.@default > 0) p.t_turn_180_s = m.t_turn_180_s.@default;

            return p;
        }
    }
}

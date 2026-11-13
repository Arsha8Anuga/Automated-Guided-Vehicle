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
        public int map_version = 1;
        public string units = "cm";
        public string origin = "kiri-bawah";
        public List<MapNodeData> nodes = new List<MapNodeData>();
        public List<MapEdgeData> edges = new List<MapEdgeData>();
    }

    [Serializable]
    public class MapNodeData
    {
        public string id;
        public float x;
        public float y;
        public string type;
        public string role;
        public string rfid_uid;
        public float mag_heading_deg;

        public bool IsStation => string.Equals(type, "station", StringComparison.OrdinalIgnoreCase);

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
        public float length_cm = 100f;
        public float heading_deg = 0f;

        // Status runtime dari arena/edges
        public bool blocked = false;
        public string source = null;
        public bool urgent = false;
        public int repeat_count = 0;
        public long reopen_at_ts = 0;
    }

    // =========================================================================
    // 3. Model Enum Bersama (contracts/enums/enums.json)
    // =========================================================================

    [Serializable]
    public class EnumsContract
    {
        public string contract_version = "1.1.0";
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
    }

    [Serializable]
    public class DefaultParamsContract
    {
        public string contract_version = "1.1.0";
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

            return p;
        }
    }
}

#if UNITY_EDITOR
using System;
using AGV.Controller;
using AGV.Core;
using UnityEngine;
namespace AGV.Diagnostics
{
    [DefaultExecutionOrder(400)]
    public sealed class ExplorationProbe : MonoBehaviour
    {
        public bool Running, Done;
        public int Ticks;
        public string Outcome, Reason;
        private AGVStateMachine _sm;
        private AGVExploration _explorer;
        private bool _started;
        public void Begin(string node = "A", string facing = "A-B")
        {
            _sm=GetComponent<AGVStateMachine>();_explorer=GetComponent<AGVExploration>();
            // Probe geometri offline: hanya diagnostik; interlock MQTT produksi tetap aktif.
            GetComponent<AGV.Network.AGVMqttBridge>().enabled=false;
            _sm.NotifyMqttConnectionState(true,0);
            _sm.kinematics.ResetFault();_sm.sensors.SetPayloadWeight(0);
            _sm.SetPose(node,facing,"exploration-probe");
            Ticks=0;Done=false;Running=true;_started=false;
        }
        private void FixedUpdate()
        {
            if(!Running)return;
            Ticks++;
            if(Ticks==200)
            {
                string why;
                _sm.SetMode("SEMI_AUTO",out why);
                _started=_explorer.Begin(out why);
                if(!_started){Outcome="REJECTED";Reason=why;Running=false;Done=true;}
            }
            if(_started && !_explorer.Running)
            {Outcome=_explorer.Status;Reason=_explorer.Reason;Running=false;Done=true;}
            if(Ticks>300000){Outcome="TIMEOUT";Running=false;Done=true;}
        }
    }
}
#endif

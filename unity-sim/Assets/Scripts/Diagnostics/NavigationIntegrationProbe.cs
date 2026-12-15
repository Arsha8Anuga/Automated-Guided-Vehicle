#if UNITY_EDITOR
using AGV.Controller;
using AGV.Core;
using UnityEngine;
namespace AGV.Diagnostics
{
    [DefaultExecutionOrder(400)]
    public sealed class NavigationIntegrationProbe : MonoBehaviour
    {
        public bool Running,Done;
        public int Ticks,MotionTicks,MaxSpeedMms;
        public string Outcome,Destination;
        // Navigasi langsung sampai IDLE; tidak mencakup dua tick penutup siklus misi S6b.
        public const string Measurement = "NAVIGATION_ONLY";
        private AGVStateMachine _sm;
        private bool _started;
        public void Begin(string destination)
        {
            _sm=GetComponent<AGVStateMachine>();Destination=destination;
            GetComponent<AGV.Network.AGVMqttBridge>().enabled=false;
            _sm.NotifyMqttConnectionState(true,0);
            _sm.kinematics.ResetFault();_sm.sensors.SetPayloadWeight(0);
            _sm.SetPose("A","A-B","navigation-integration-probe");
            Ticks=MotionTicks=MaxSpeedMms=0;Done=false;Running=true;_started=false;
        }
        private void FixedUpdate()
        {
            if(!Running)return;Ticks++;
            if(Ticks==200)
            {
                string reason;_sm.SetMode("AUTO",out reason);_started=_sm.StartPointToPointNavigation(Destination);
                if(!_started){Outcome="REJECTED";Running=false;Done=true;}
            }
            else if(_started)
            {
                MotionTicks++;MaxSpeedMms=Mathf.Max(MaxSpeedMms,_sm.kinematics.vMms);
                if(_sm.currentState==AGVState.IDLE && _sm.currentNode==Destination)
                {Outcome="COMPLETED";Running=false;Done=true;}
                if(_sm.currentState==AGVState.FAULT || Ticks>20000)
                {Outcome="FAILED";Running=false;Done=true;}
            }
        }
    }
}
#endif

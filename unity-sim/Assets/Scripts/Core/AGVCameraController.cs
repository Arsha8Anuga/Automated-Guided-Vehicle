using AGV.Controller;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AGV.Core
{
    /// <summary>
    /// Mode sudut pandang kamera simulasi AGV Digital Twin.
    /// </summary>
    public enum CameraViewMode
    {
        Overview = 0,
        TopDown = 1,
        FollowAgv = 2,
        SensorPov = 3
    }

    /// <summary>
    /// Pengontrol 4 mode kamera secara 100% runtime pada <c>Camera.main</c> tanpa memodifikasi
    /// isi file scene <c>Assets/Coba.unity</c> maupun merusak serialisasi build Standalone <c>.exe</c>.
    /// </summary>
    public class AGVCameraController : MonoBehaviour
    {
        public static AGVCameraController Instance { get; private set; }

        private static bool _sceneHookRegistered = false;

        [Header("Mode & Target AGV")]
        public CameraViewMode viewMode = CameraViewMode.Overview;
        public Transform targetAgv;

        [Header("Titik Acuan & Offset 4 Mode Kamera")]
        public Vector3 overviewPivot = new Vector3(1.40f, 0.05f, 1.35f);
        public Vector3 topDownPosition = new Vector3(1.40f, 3.85f, 1.40f);
        public Vector3 followLocalOffset = new Vector3(0f, 0.72f, -0.95f);
        public Vector3 followLookAheadOffset = new Vector3(0f, 0.14f, 0.35f);
        public Vector3 povLocalOffset = new Vector3(0f, 0.22f, 0.18f);
        public float povPitchDeg = 10f;

        [Header("Kehalusan Transisi & Orbit Mode Overview")]
        public float positionLerpSpeed = 8f;
        public float rotationSlerpSpeed = 10f;
        public float orbitSensitivity = 0.32f;
        public float zoomSensitivity = 0.45f;
        public float minOrbitDistance = 1.2f;
        public float maxOrbitDistance = 9.0f;

        private Vector3 _initialPosition;
        private Quaternion _initialRotation;
        private bool _initialPoseCaptured = false;

        private float _defaultOrbitYawDeg;
        private float _defaultOrbitPitchDeg;
        private float _defaultOrbitDistance;

        private float _orbitYawDeg;
        private float _orbitPitchDeg;
        private float _orbitDistance;
        private bool _isOrbitModified = false;
        private bool _customBoundsActive = false;
        private Vector3 _defaultOverviewPivot;
        private Vector3 _defaultTopDownPosition;
        private Vector3 _lastMousePos;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void InitializeRuntimeCameraController()
        {
            if (!_sceneHookRegistered)
            {
                SceneManager.sceneLoaded += OnSceneLoaded;
                _sceneHookRegistered = true;
            }

            AttachToMainCamera();
        }

        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            AttachToMainCamera();
        }

        private static void AttachToMainCamera()
        {
            Camera mainCam = Camera.main;
            if (mainCam == null)
            {
                mainCam = FindFirstObjectByType<Camera>();
            }
            if (mainCam == null) return;

            AGVCameraController controller = mainCam.GetComponent<AGVCameraController>();
            if (controller == null)
            {
                controller = mainCam.gameObject.AddComponent<AGVCameraController>();
            }
            Instance = controller;
        }

        private void Awake()
        {
            Instance = this;
            CaptureInitialCameraPose();
        }

        private void Start()
        {
            ResolveTargetAgv();
        }

        private void OnDestroy()
        {
            if (Instance == this)
            {
                Instance = null;
            }
        }

        private void CaptureInitialCameraPose()
        {
            _initialPosition = transform.position;
            _initialRotation = transform.rotation;
            _defaultOverviewPivot = overviewPivot;
            _defaultTopDownPosition = topDownPosition;
            _initialPoseCaptured = true;

            Vector3 toPivot = overviewPivot - _initialPosition;
            float dist = toPivot.magnitude;
            _defaultOrbitDistance = Mathf.Clamp(dist > 0.1f ? dist : 3.2f, minOrbitDistance, maxOrbitDistance);

            Vector3 dir = dist > 0.001f ? (toPivot / dist) : transform.forward;
            Vector3 euler = Quaternion.LookRotation(dir, Vector3.up).eulerAngles;
            float pitch = euler.x > 180f ? euler.x - 360f : euler.x;
            _defaultOrbitPitchDeg = Mathf.Clamp(pitch, 12f, 85f);
            _defaultOrbitYawDeg = euler.y;

            _orbitYawDeg = _defaultOrbitYawDeg;
            _orbitPitchDeg = _defaultOrbitPitchDeg;
            _orbitDistance = _defaultOrbitDistance;
        }

        private void ResolveTargetAgv()
        {
            if (targetAgv != null) return;

            AGVStateMachine fsm = FindFirstObjectByType<AGVStateMachine>();
            if (fsm != null)
            {
                targetAgv = fsm.transform;
                return;
            }

            GameObject agvObj = GameObject.Find("AGV_Robot");
            if (agvObj != null)
            {
                targetAgv = agvObj.transform;
            }
        }

        /// <summary>
        /// Mengganti mode kamera simulasi (dipanggil oleh tombol HUD maupun pintasan 1–4).
        /// Memilih <see cref="CameraViewMode.Overview"/> mereset sudut orbit bebas ke pose awal scene.
        /// </summary>
        public void SetViewMode(CameraViewMode mode)
        {
            viewMode = mode;

            if (mode == CameraViewMode.Overview)
            {
                _isOrbitModified = _customBoundsActive;
                _orbitYawDeg = _defaultOrbitYawDeg;
                _orbitPitchDeg = _defaultOrbitPitchDeg;
                if (!_customBoundsActive)
                {
                    _orbitDistance = _defaultOrbitDistance;
                }
            }
            else if ((mode == CameraViewMode.FollowAgv || mode == CameraViewMode.SensorPov) && targetAgv == null)
            {
                ResolveTargetAgv();
            }
        }

        /// <summary>
        /// Menyesuaikan titik tengah kamera Overview & Top-Down secara non-destruktif saat medan baru dimuat,
        /// serta memulihkan persis pose awal scene saat kembali ke <c>default_3x3</c>.
        /// </summary>
        public void ApplyTerrainBounds(float minXCm, float maxXCm, float minYCm, float maxYCm, bool isDefault3x3)
        {
            if (!_initialPoseCaptured)
            {
                CaptureInitialCameraPose();
            }

            if (isDefault3x3)
            {
                _customBoundsActive = false;
                overviewPivot = _defaultOverviewPivot;
                topDownPosition = _defaultTopDownPosition;
                _orbitDistance = _defaultOrbitDistance;
                if (viewMode == CameraViewMode.Overview)
                {
                    _isOrbitModified = false;
                }
                return;
            }

            float centerXM = ((minXCm + maxXCm) * 0.5f) * 0.01f;
            float centerZM = ((minYCm + maxYCm) * 0.5f) * 0.01f;
            float spanXM = Mathf.Max(2.0f, (maxXCm - minXCm + 80f) * 0.01f);
            float spanZM = Mathf.Max(2.0f, (maxYCm - minYCm + 80f) * 0.01f);
            float maxSpanM = Mathf.Max(spanXM, spanZM);

            _customBoundsActive = true;
            overviewPivot = new Vector3(centerXM, 0.05f, centerZM);
            topDownPosition = new Vector3(centerXM, Mathf.Clamp(maxSpanM * 1.38f, 3.85f, 7.5f), centerZM);
            _orbitDistance = Mathf.Clamp(_defaultOrbitDistance * (maxSpanM / 2.80f), minOrbitDistance, maxOrbitDistance);
            if (viewMode == CameraViewMode.Overview)
            {
                _isOrbitModified = true;
            }
        }

        private void Update()
        {
            // Abaikan pintasan angka bila fokus sedang berada pada input teks IMGUI
            if (GUIUtility.keyboardControl == 0)
            {
                if (Input.GetKeyDown(KeyCode.Alpha1) || Input.GetKeyDown(KeyCode.Keypad1))
                {
                    SetViewMode(CameraViewMode.Overview);
                }
                else if (Input.GetKeyDown(KeyCode.Alpha2) || Input.GetKeyDown(KeyCode.Keypad2))
                {
                    SetViewMode(CameraViewMode.TopDown);
                }
                else if (Input.GetKeyDown(KeyCode.Alpha3) || Input.GetKeyDown(KeyCode.Keypad3))
                {
                    SetViewMode(CameraViewMode.FollowAgv);
                }
                else if (Input.GetKeyDown(KeyCode.Alpha4) || Input.GetKeyDown(KeyCode.Keypad4))
                {
                    SetViewMode(CameraViewMode.SensorPov);
                }
            }

            if (viewMode == CameraViewMode.Overview)
            {
                HandleOverviewOrbitAndZoom();
            }
        }

        private void HandleOverviewOrbitAndZoom()
        {
            if (GUIUtility.hotControl != 0) return;

            if (Input.GetMouseButtonDown(1))
            {
                _lastMousePos = Input.mousePosition;
            }

            if (Input.GetMouseButton(1))
            {
                Vector3 delta = Input.mousePosition - _lastMousePos;
                _lastMousePos = Input.mousePosition;

                if (delta.sqrMagnitude > 0.0001f)
                {
                    _isOrbitModified = true;
                    _orbitYawDeg += delta.x * orbitSensitivity;
                    _orbitPitchDeg = Mathf.Clamp(_orbitPitchDeg - delta.y * orbitSensitivity, 12f, 85f);
                }
            }

            float scroll = Input.mouseScrollDelta.y;
            if (Mathf.Abs(scroll) > 0.001f)
            {
                _isOrbitModified = true;
                _orbitDistance = Mathf.Clamp(_orbitDistance - scroll * zoomSensitivity, minOrbitDistance, maxOrbitDistance);
            }
        }

        private void LateUpdate()
        {
            if (!_initialPoseCaptured)
            {
                CaptureInitialCameraPose();
            }

            Vector3 targetPos;
            Quaternion targetRot;

            switch (viewMode)
            {
                case CameraViewMode.TopDown:
                    targetPos = topDownPosition;
                    targetRot = Quaternion.Euler(90f, 0f, 0f);
                    break;

                case CameraViewMode.FollowAgv:
                    if (targetAgv == null) ResolveTargetAgv();
                    if (targetAgv != null)
                    {
                        targetPos = targetAgv.TransformPoint(followLocalOffset);
                        Vector3 lookTarget = targetAgv.TransformPoint(followLookAheadOffset);
                        Vector3 lookDir = lookTarget - targetPos;
                        targetRot = lookDir.sqrMagnitude > 0.0001f
                            ? Quaternion.LookRotation(lookDir.normalized, Vector3.up)
                            : targetAgv.rotation;
                    }
                    else
                    {
                        targetPos = _initialPosition;
                        targetRot = _initialRotation;
                    }
                    break;

                case CameraViewMode.SensorPov:
                    if (targetAgv == null) ResolveTargetAgv();
                    if (targetAgv != null)
                    {
                        targetPos = targetAgv.TransformPoint(povLocalOffset);
                        targetRot = targetAgv.rotation * Quaternion.Euler(povPitchDeg, 0f, 0f);
                    }
                    else
                    {
                        targetPos = _initialPosition;
                        targetRot = _initialRotation;
                    }
                    break;

                case CameraViewMode.Overview:
                default:
                    if (!_isOrbitModified)
                    {
                        targetPos = _initialPosition;
                        targetRot = _initialRotation;
                    }
                    else
                    {
                        Quaternion orbitRot = Quaternion.Euler(_orbitPitchDeg, _orbitYawDeg, 0f);
                        targetPos = overviewPivot - (orbitRot * Vector3.forward) * _orbitDistance;
                        targetRot = orbitRot;
                    }
                    break;
            }

            float dt = Time.unscaledDeltaTime > 0f ? Time.unscaledDeltaTime : Time.deltaTime;
            float tPos = 1f - Mathf.Exp(-positionLerpSpeed * dt);
            float tRot = 1f - Mathf.Exp(-rotationSlerpSpeed * dt);

            transform.position = Vector3.Lerp(transform.position, targetPos, tPos);
            transform.rotation = Quaternion.Slerp(transform.rotation, targetRot, tRot);
        }
    }
}

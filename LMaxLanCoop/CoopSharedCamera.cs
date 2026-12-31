using flanne.Core;
using UnityEngine;

namespace LMaxLanCoop
{
    // 联机共享镜头：在晚于原版 CameraRig.Update 的 LateUpdate 中，把 Camera.main 移到两名玩家的中点，
    // 按两人间距自适应放大 orthographicSize，并保留原版相机震屏/跟随产生的偏移量。
    // 关闭共享镜头、会话结束或代理体不存在时不接管，下一帧自然回到原版单人镜头。
    [DefaultExecutionOrder(10000)]
    internal sealed class CoopSharedCamera : MonoBehaviour
    {
        private Camera _camera;
        private CameraRig _rig;
        private MonoBehaviour _pixelPerfect;
        private bool _pixelPerfectWasEnabled;
        private float _baseOrthoSize = -1f;
        private bool _zoomApplied;

        private void LateUpdate()
        {
            CoopSession s = CoopSession.Instance;
            if (s == null || !s.IsActive || !LanCoopPlugin.SharedCamera)
            {
                RestoreCamera();
                return;
            }
            if (!s.TryGetSharedCameraPlayers(out Vector3 a, out Vector3 b))
            {
                RestoreCamera();
                return;
            }

            Camera cam = _camera != null ? _camera : (_camera = Camera.main);
            if (cam == null) return;
            if (_baseOrthoSize <= 0f || _rig == null)
            {
                Initialize(cam);
            }

            // 只移动 CameraRig 的世界锚点，不直接改 Camera.main 的 localPosition：
            // Camera.main 是 CameraRig 的子物体，直接改它的世界坐标会写坏其 localPosition 并在后续帧累积漂移。
            Vector2 center = (new Vector2(a.x, a.y) + new Vector2(b.x, b.y)) * 0.5f;
            if (_rig != null)
            {
                Vector3 rigPos = _rig.transform.position;
                _rig.transform.position = new Vector3(center.x, center.y, rigPos.z);
            }
            else
            {
                Vector3 camPos = cam.transform.position;
                cam.transform.position = new Vector3(center.x, center.y, camPos.z);
            }

            float aspect = cam.aspect > 0.01f ? cam.aspect : 16f / 9f;
            float dx = Mathf.Abs(a.x - b.x);
            float dy = Mathf.Abs(a.y - b.y);
            float pad = Mathf.Max(0f, LanCoopPlugin.SharedCameraPadding);
            float needHalfHeight = dy * 0.5f + pad;
            float needHalfWidth = dx * 0.5f + pad;
            float desiredSize = Mathf.Max(_baseOrthoSize, Mathf.Max(needHalfHeight, needHalfWidth / aspect));
            desiredSize = Mathf.Min(desiredSize, _baseOrthoSize * Mathf.Max(1f, LanCoopPlugin.SharedCameraMaxZoom));
            cam.orthographicSize = desiredSize;

            // PixelPerfectCamera 会按像素网格强制重算 orthographicSize/位置；拉远镜头时临时让它让位。
            bool needZoom = desiredSize > _baseOrthoSize + 0.01f;
            _zoomApplied = needZoom;
            if (_pixelPerfect != null)
            {
                bool wantEnabled = _pixelPerfectWasEnabled && !needZoom;
                if (_pixelPerfect.enabled != wantEnabled) _pixelPerfect.enabled = wantEnabled;
            }
        }

        private void Initialize(Camera cam)
        {
            _camera = cam;
            _rig = cam.GetComponentInParent<CameraRig>();
            _baseOrthoSize = cam.orthographicSize > 0.01f ? cam.orthographicSize : 7.03125f;
            _pixelPerfect = null;
            _pixelPerfectWasEnabled = false;
            MonoBehaviour[] behaviours = cam.GetComponents<MonoBehaviour>();
            for (int i = 0; i < behaviours.Length; i++)
            {
                MonoBehaviour mb = behaviours[i];
                if (mb != null && mb.GetType().Name.IndexOf("PixelPerfectCamera", System.StringComparison.Ordinal) >= 0)
                {
                    _pixelPerfect = mb;
                    _pixelPerfectWasEnabled = mb.enabled;
                    break;
                }
            }
            LanCoopPlugin.Log.LogInfo("[LMaxLanCoop] shared camera init ortho=" + _baseOrthoSize.ToString("F3")
                + " rig=" + (_rig != null ? _rig.name : "null")
                + " pixelPerfect=" + (_pixelPerfect != null ? _pixelPerfect.GetType().Name : "none"));
        }

        private void RestoreCamera()
        {
            if (_camera != null && _baseOrthoSize > 0f && (_zoomApplied || Mathf.Abs(_camera.orthographicSize - _baseOrthoSize) > 0.001f))
            {
                _camera.orthographicSize = _baseOrthoSize;
            }
            _zoomApplied = false;
            if (_pixelPerfect != null && _pixelPerfectWasEnabled && !_pixelPerfect.enabled)
            {
                _pixelPerfect.enabled = true;
            }
        }

        private void OnDisable()
        {
            RestoreCamera();
        }
    }
}

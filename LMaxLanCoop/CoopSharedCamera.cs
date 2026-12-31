using System.Collections.Generic;
using flanne.Core;
using UnityEngine;

namespace LMaxLanCoop
{
    // 联机共享镜头：在晚于原版 CameraRig.Update 的 LateUpdate 中，把 Camera.main 移到所有在线玩家的包围盒中心，
    // 按包围盒尺寸自适应放大 orthographicSize，并保留原版相机震屏/跟随产生的偏移量。
    // 关闭共享镜头、会话结束或不足两名玩家时不接管，下一帧自然回到原版单人镜头。
    [DefaultExecutionOrder(10000)]
    internal sealed class CoopSharedCamera : MonoBehaviour
    {
        private Camera _camera;
        private CameraRig _rig;
        private MonoBehaviour _pixelPerfect;
        private bool _pixelPerfectWasEnabled;
        private float _baseOrthoSize = -1f;
        private bool _zoomApplied;
        private readonly List<Vector3> _anchors = new List<Vector3>();

        private void LateUpdate()
        {
            CoopSession s = CoopSession.Instance;
            if (s == null || !s.IsActive || !LanCoopPlugin.SharedCamera)
            {
                RestoreCamera();
                return;
            }
            _anchors.Clear();
            if (!s.CollectSharedCameraAnchors(_anchors))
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

            // 计算所有在线玩家锚点的包围盒：中心用于移动镜头，半宽/半高用于拉远镜头。
            float minX = float.MaxValue, maxX = float.MinValue;
            float minY = float.MaxValue, maxY = float.MinValue;
            for (int i = 0; i < _anchors.Count; i++)
            {
                Vector3 a = _anchors[i];
                if (a.x < minX) minX = a.x;
                if (a.x > maxX) maxX = a.x;
                if (a.y < minY) minY = a.y;
                if (a.y > maxY) maxY = a.y;
            }
            Vector2 center = new Vector2((minX + maxX) * 0.5f, (minY + maxY) * 0.5f);

            // 只移动 CameraRig 的世界锚点，不直接改 Camera.main 的 localPosition：
            // Camera.main 是 CameraRig 的子物体，直接改它的世界坐标会写坏其 localPosition 并在后续帧累积漂移。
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
            float dx = maxX - minX;
            float dy = maxY - minY;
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

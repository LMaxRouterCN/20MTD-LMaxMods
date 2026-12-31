using System.Collections.Generic;
using flanne;
using UnityEngine;

namespace LMaxLanCoop
{
    /// <summary>
    /// 0.4.3：本地玩家倒地视觉。
    /// 原版倒地只是把 hp 打成 0，不会停被动/守护特效，也不会把人物染灰；
    /// 这里统一把身体与枪械精灵染成灰度，并隐藏玩家根下除身体/枪/功能节点以外的所有视觉对象（护盾、光环、被动召唤物等），
    /// 复活时原样恢复。每 0.15 秒复查一次，确保倒地期间新生成的特效也会被隐藏。
    /// </summary>
    internal sealed class CoopDownedVisual : MonoBehaviour
    {
        private sealed class TintEntry
        {
            public SpriteRenderer Renderer;
            public Color Original;
        }

        private PlayerController _player;
        private Gun _gun;
        private bool _downed;
        private float _nextRefreshAt;
        private readonly List<TintEntry> _tinted = new List<TintEntry>();
        private readonly Dictionary<int, Color> _originalColors = new Dictionary<int, Color>();
        private readonly List<GameObject> _hidden = new List<GameObject>();
        private readonly HashSet<int> _hiddenIds = new HashSet<int>();
        // 0.4.3：递归压暗/隐藏时单独记录 Renderer 与 Canvas，只关显示组件而不停脚本，
        // 这样挂在 Perks/PlayerBuffs、PlayerTransform 下的守护/护盾/光环特效也能在倒地时隐藏且复活后原样恢复。
        private readonly List<Renderer> _hiddenRenderers = new List<Renderer>();
        private readonly HashSet<int> _hiddenRendererIds = new HashSet<int>();
        private readonly List<Canvas> _hiddenCanvases = new List<Canvas>();

        public static CoopDownedVisual Ensure(PlayerController player)
        {
            if (player == null) return null;
            CoopDownedVisual v = player.GetComponent<CoopDownedVisual>();
            if (v == null) v = player.gameObject.AddComponent<CoopDownedVisual>();
            return v;
        }

        public void SetDowned(bool downed)
        {
            if (_downed == downed) return;
            _downed = downed;
            if (downed)
            {
                ApplyDowned();
                _nextRefreshAt = Time.unscaledTime + 0.15f;
            }
            else
            {
                RestoreAll();
            }
        }

        private void OnDisable()
        {
            // 场景卸载/组件被禁用时恢复现场，避免任何情况下把玩家留在灰屏/缺零件状态
            if (_downed)
            {
                RestoreAll();
                _downed = false;
            }
        }

        private void Update()
        {
            if (!_downed) return;
            if (Time.unscaledTime < _nextRefreshAt) return;
            _nextRefreshAt = Time.unscaledTime + 0.15f;
            ApplyDowned();
        }

        private void ApplyDowned()
        {
            if (_player == null) _player = PlayerController.Instance;
            if (_player == null) return;
            if (_gun == null) _gun = _player.GetComponentInChildren<Gun>(true);

            // 1. 身体与枪械精灵染灰（保留原色表，复活时精确还原）
            if (_player.playerSprite != null) TintGray(_player.playerSprite);
            if (_gun != null && _gun.gunSprites != null)
            {
                for (int i = 0; i < _gun.gunSprites.Count; i++) TintGray(_gun.gunSprites[i]);
            }

            // 2. 隐藏玩家根节点下除身体/枪械/功能节点外的视觉对象（护盾、光环、被动召唤物等）
            Transform gunRoot = _gun != null && _gun.gunObj != null ? _gun.gunObj.transform : null;
            Transform bodyRoot = _player.playerSprite != null ? _player.playerSprite.transform : null;
            for (int i = 0; i < _player.transform.childCount; i++)
            {
                Transform child = _player.transform.GetChild(i);
                if (child == null) continue;
                if (IsFunctionalChild(child, bodyRoot, gunRoot)) continue;
                GameObject go = child.gameObject;
                if (!go.activeSelf) continue;
                if (!HasVisualComponent(go)) continue;
                int id = go.GetInstanceID();
                if (!_hiddenIds.Add(id)) continue;
                go.SetActive(false);
                _hidden.Add(go);
            }

            // 3. 递归隐藏挂在功能性节点（PlayerTransform / Perks 等）下面的特效渲染器，
            //    但保留身体精灵与枪械精灵（它们只染灰），以及相机/迷雾/拾取范围等功能节点。
            SuppressNestedVisuals();
        }

        private void SuppressNestedVisuals()
        {
            if (_player == null) return;
            SpriteRenderer body = _player.playerSprite;
            Renderer[] all = _player.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < all.Length; i++)
            {
                Renderer r = all[i];
                if (r == null || r == body) continue;
                if (IsGunSprite(r)) continue;
                if (IsInSkippedOverlay(r.transform)) continue;
                if (HasHiddenAncestor(r.transform)) continue;
                int id = r.GetInstanceID();
                if (_hiddenRendererIds.Contains(id)) continue;
                if (!r.enabled) continue;
                _hiddenRendererIds.Add(id);
                _hiddenRenderers.Add(r);
                r.enabled = false;
            }
            Canvas[] allCanvases = _player.GetComponentsInChildren<Canvas>(true);
            for (int i = 0; i < allCanvases.Length; i++)
            {
                Canvas c = allCanvases[i];
                if (c == null) continue;
                if (IsInSkippedOverlay(c.transform)) continue;
                if (HasHiddenAncestor(c.transform)) continue;
                if (!c.enabled) continue;
                c.enabled = false;
                _hiddenCanvases.Add(c);
            }
        }

        private bool IsGunSprite(Renderer r)
        {
            if (_gun == null || _gun.gunSprites == null) return false;
            for (int i = 0; i < _gun.gunSprites.Count; i++)
            {
                if (ReferenceEquals(_gun.gunSprites[i], r)) return true;
            }
            return false;
        }

        // 当前 Transform 是否位于之前被整节点隐藏（SetActive(false)）的直接子节点之下
        private bool HasHiddenAncestor(Transform t)
        {
            while (t != null && _player != null && t != _player.transform)
            {
                if (_hiddenIds.Contains(t.GetInstanceID())) return true;
                t = t.parent;
            }
            return false;
        }

        // 相机 / 迷雾 / 拾取范围 / 刷怪消失范围等功能节点不做渲染压制，避免影响画面裁切和联机判定
        private bool IsInSkippedOverlay(Transform t)
        {
            while (t != null && _player != null && t != _player.transform)
            {
                string n = t.name;
                if (n == "--CAMERA--" || n == "--FOG--" || n == "PickupRange" || n == "DespawnRange") return true;
                if (n.StartsWith("FogOfWar", System.StringComparison.Ordinal)) return true;
                if (n.StartsWith("FogCircle", System.StringComparison.Ordinal)) return true;
                if (n.StartsWith("Camera", System.StringComparison.Ordinal)) return true;
                t = t.parent;
            }
            return false;
        }

        private void TintGray(SpriteRenderer sr)
        {
            if (sr == null) return;
            int id = sr.GetInstanceID();
            Color orig;
            if (!_originalColors.TryGetValue(id, out orig))
            {
                orig = sr.color;
                _originalColors[id] = orig;
                _tinted.Add(new TintEntry { Renderer = sr, Original = orig });
            }
            // 灰度 = 原色亮度 * 0.72，保留透明度；每次刷新重涂，防止受击闪白脚本把颜色改回去
            float lum = orig.r * 0.299f + orig.g * 0.587f + orig.b * 0.114f;
            float g = Mathf.Clamp01(lum * 0.72f);
            Color gray = new Color(g, g, g, orig.a);
            if (sr.color != gray) sr.color = gray;
        }

        // 功能性/非特效子节点：保留它们继续工作，不参与倒地隐藏
        private static bool IsFunctionalChild(Transform child, Transform bodyRoot, Transform gunRoot)
        {
            if (bodyRoot != null && (child == bodyRoot || bodyRoot.IsChildOf(child) || child.IsChildOf(bodyRoot))) return true;
            if (gunRoot != null && (child == gunRoot || gunRoot.IsChildOf(child) || child.IsChildOf(gunRoot))) return true;
            string n = child.name;
            if (n == "PlayerTransform" || n == "Perks" || n == "Stats" || n == "PlayerXP") return true;
            if (n == "PickupRange" || n == "DespawnRange") return true;
            if (n == "--CAMERA--" || n == "--FOG--" || n.StartsWith("FogOfWar", System.StringComparison.Ordinal)) return true;
            if (n.StartsWith("Camera", System.StringComparison.Ordinal)) return true;
            return false;
        }

        private static bool HasVisualComponent(GameObject go)
        {
            if (go.GetComponentInChildren<SpriteRenderer>(true) != null) return true;
            if (go.GetComponentInChildren<TrailRenderer>(true) != null) return true;
            if (go.GetComponentInChildren<ParticleSystem>(true) != null) return true;
            if (go.GetComponentInChildren<Canvas>(true) != null) return true;
            return false;
        }

        private void RestoreAll()
        {
            for (int i = 0; i < _tinted.Count; i++)
            {
                TintEntry e = _tinted[i];
                if (e != null && e.Renderer != null) e.Renderer.color = e.Original;
            }
            _tinted.Clear();
            _originalColors.Clear();
            for (int i = 0; i < _hiddenRenderers.Count; i++)
            {
                if (_hiddenRenderers[i] != null) _hiddenRenderers[i].enabled = true;
            }
            _hiddenRenderers.Clear();
            _hiddenRendererIds.Clear();
            for (int i = 0; i < _hiddenCanvases.Count; i++)
            {
                if (_hiddenCanvases[i] != null) _hiddenCanvases[i].enabled = true;
            }
            _hiddenCanvases.Clear();
            for (int i = 0; i < _hidden.Count; i++)
            {
                if (_hidden[i] != null) _hidden[i].SetActive(true);
            }
            _hidden.Clear();
            _hiddenIds.Clear();
        }
    }
}

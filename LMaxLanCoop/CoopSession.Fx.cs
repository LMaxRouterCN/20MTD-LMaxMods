using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Reflection;
using flanne;
using flanne.Pickups;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LMaxLanCoop
{
    // 联机会话特效同步（0.4.1 引入 / 协议 v5 沿用，FxEvent 自协议 v4，partial）：
    // 主机权威世界产生的池化特效（命中、死亡、爆炸、伤害数字等）广播给房客回放；
    // 房客本地触发的池化特效（开火枪口、本地升级等）也上报给主机回放，并由主机转发给其他房客。
    internal sealed partial class CoopSession
    {
        private sealed class FxWatchEntry
        {
            public GameObject Go;
            public string Tag;
            public string PrefabName;
            public int RequestedFrame;
            public bool Reported;
        }

        private readonly Dictionary<int, FxWatchEntry> _fxWatch = new Dictionary<int, FxWatchEntry>();
        private readonly Dictionary<string, bool> _fxTagCache = new Dictionary<string, bool>();
        private readonly List<int> _fxRemoveScratch = new List<int>();
        // 诊断计数：每局只打印前若干条发射/接收日志，便于回归验证且不会刷屏
        private int _fxEmitCount, _fxRecvCount, _fxEmitLogged, _fxRecvLogged;

        // Harmony 补丁在 ObjectPooler.GetPooledObject 返回后调用；仅在联机对局 Active 中观察特效
        internal void OnLocalPoolObjectAcquired(string tag, GameObject go)
        {
            if (go == null || string.IsNullOrEmpty(tag)) return;
            if (_role == CoopRole.None || _phase != CoopPhase.Active) return;
            if (SceneManager.GetActiveScene().name != "Battle") return;

            ObjectPooler op = ObjectPooler.SharedInstance;
            bool isFx;
            if (!_fxTagCache.TryGetValue(tag, out isFx))
            {
                isFx = ClassifyFxTag(op, tag, go);
                _fxTagCache[tag] = isFx;
            }
            if (!isFx) return;

            string prefabName = tag;
            if (op != null && op.itemDictionary != null)
            {
                ObjectPoolItem item;
                if (op.itemDictionary.TryGetValue(tag, out item) && item != null && item.objectToPool != null)
                    prefabName = item.objectToPool.name;
            }

            int id = go.GetInstanceID();
            FxWatchEntry e;
            if (!_fxWatch.TryGetValue(id, out e))
            {
                e = new FxWatchEntry();
                _fxWatch[id] = e;
            }
            e.Go = go;
            e.Tag = tag;
            e.PrefabName = prefabName;
            e.RequestedFrame = Time.frameCount;
            e.Reported = false;
        }

        // 分类：排除有战斗语义的池对象（怪物 AI、生命、弹体、拾取物、移动组件），剩下的视为纯特效
        private static bool ClassifyFxTag(ObjectPooler op, string tag, GameObject instance)
        {
            GameObject tpl = instance;
            if (op != null && op.itemDictionary != null)
            {
                ObjectPoolItem item;
                if (op.itemDictionary.TryGetValue(tag, out item) && item != null && item.objectToPool != null)
                    tpl = item.objectToPool;
            }
            if (tpl == null) return false;
            if (tpl.GetComponentInChildren<AIComponent>(true) != null) return false;
            if (tpl.GetComponentInChildren<Health>(true) != null) return false;
            if (tpl.GetComponentInChildren<Projectile>(true) != null) return false;
            if (tpl.GetComponentInChildren<Pickup>(true) != null) return false;
            if (tpl.GetComponentInChildren<MoveComponent2D>(true) != null) return false;
            // 0.4.4：AreaProjectile 等“按轨迹飞行的弹体类池对象”（如 PF_SporeFlowerProjectile）没有 Projectile/MoveComponent2D，
            // 之前会被误判成纯特效：房客收到后只在原地按静态特效回放，看起来就是原地留了一团火/孢子光球。
            // 这类对象由快照里的弹体木偶按轨迹同步（_projectileTags 按 tag 含 Projectile 收录），绝不能再按静态特效广播。
            if (tpl.GetComponentInChildren<AreaProjectile>(true) != null) return false;
            if (!string.IsNullOrEmpty(tag) && tag.IndexOf("Projectile", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            bool visual = tpl.GetComponentInChildren<Renderer>(true) != null
                || tpl.GetComponentInChildren<ParticleSystem>(true) != null
                || tpl.GetComponentInChildren<TMP_Text>(true) != null;
            return visual;
        }

        // 每帧扫描：池对象被调用方在 GetPooledObject 后激活，下一帧捕获最终位置/缩放/文本/翻转并发送
        private void UpdateLocalFxWatch(float now)
        {
            if (_fxWatch.Count == 0) return;
            if (_role == CoopRole.None || _phase != CoopPhase.Active)
            {
                _fxWatch.Clear();
                return;
            }
            int frame = Time.frameCount;
            _fxRemoveScratch.Clear();
            foreach (KeyValuePair<int, FxWatchEntry> kv in _fxWatch)
            {
                FxWatchEntry e = kv.Value;
                if (e == null || e.Go == null)
                {
                    _fxRemoveScratch.Add(kv.Key);
                    continue;
                }
                if (e.Go.activeInHierarchy)
                {
                    if (!e.Reported && frame > e.RequestedFrame)
                    {
                        e.Reported = true;
                        EmitFxForWatch(e);
                    }
                }
                else if (e.Reported || frame - e.RequestedFrame > 30)
                {
                    _fxRemoveScratch.Add(kv.Key);
                }
            }
            for (int i = 0; i < _fxRemoveScratch.Count; i++) _fxWatch.Remove(_fxRemoveScratch[i]);
        }

        private void EmitFxForWatch(FxWatchEntry e)
        {
            GameObject go = e.Go;
            if (go == null) return;

            string text = "";
            Color32 color = new Color32(255, 255, 255, 255);
            TMP_Text tmp = go.GetComponentInChildren<TMP_Text>(true);
            if (tmp != null)
            {
                text = tmp.text ?? "";
                if (text.Length > 40) text = text.Substring(0, 40);
                color = tmp.color;
            }

            byte flags = 0;
            SpriteRenderer sr = go.GetComponentInChildren<SpriteRenderer>(true);
            if (sr != null)
            {
                if (sr.flipX) flags |= 1;
                if (sr.flipY) flags |= 2;
            }

            Transform tr = go.transform;
            Vector3 p = tr.position;
            Vector3 sc = tr.lossyScale;
            float rot = tr.eulerAngles.z;
            float life = ReadFxLife(go);

            byte[] payload = BuildFxPayload(LocalPlayerId, e.Tag, e.PrefabName, p.x, p.y, rot, sc.x, sc.y, life, flags, text, color);
            if (_role == CoopRole.Host)
            {
                BroadcastFxToClients(payload, null);
            }
            else if (_role == CoopRole.Client)
            {
                SendToHostFast(MsgType.FxEvent, payload);
            }
            _fxEmitCount++;
            if (_fxEmitLogged < 12)
            {
                _fxEmitLogged++;
                LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop][Fx] emit role=" + _role + " tag=" + e.Tag + " prefab=" + e.PrefabName + " text=" + text + " life=" + life.ToString("F2"));
            }
        }

        private static float ReadFxLife(GameObject go)
        {
            MonoBehaviour[] mbs = go.GetComponentsInChildren<MonoBehaviour>(true);
            for (int i = 0; i < mbs.Length; i++)
            {
                MonoBehaviour mb = mbs[i];
                if (mb == null) continue;
                Type t = mb.GetType();
                if (t.Name != "TimeToLive") continue;
                FieldInfo fi = t.GetField("lifetime", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (fi == null) continue;
                object v = fi.GetValue(mb);
                if (v is float)
                {
                    float f = (float)v;
                    if (f > 0f) return Mathf.Clamp(f + 0.25f, 0.15f, 10f);
                }
            }
            // 没有 TimeToLive 的特效（纯 SpriteFX / 粒子 / 飘字）给一个足够覆盖动画时长的默认生命
            if (go.GetComponentInChildren<TMP_Text>(true) != null) return 1.6f;
            return 2.0f;
        }

        private static byte[] BuildFxPayload(uint originId, string tag, string prefabName,
            float x, float y, float rotZ, float sx, float sy, float life, byte flags, string text, Color32 color)
        {
            using (MemoryStream ms = new MemoryStream(128))
            using (BinaryWriter w = new BinaryWriter(ms))
            {
                w.Write(originId);
                w.Write(tag ?? "");
                w.Write(prefabName ?? "");
                w.Write(x); w.Write(y); w.Write(rotZ);
                w.Write(sx); w.Write(sy);
                w.Write(life);
                w.Write(flags);
                w.Write(text ?? "");
                w.Write(color.r); w.Write(color.g); w.Write(color.b); w.Write(color.a);
                w.Flush();
                return ms.ToArray();
            }
        }

        private void BroadcastFxToClients(byte[] payload, LobbyMember except)
        {
            if (_peer == null || payload == null) return;
            for (int i = 0; i < _members.Count; i++)
            {
                LobbyMember m = _members[i];
                if (m == null || m.IsHost || m.EndPoint == null) continue;
                if (m == except || !m.InBattleConnected) continue;
                _peer.SendFast(m.EndPoint, MsgType.FxEvent, payload);
            }
        }

        private void HandleFxEvent(byte[] payload, IPEndPoint from)
        {
            if (payload == null || payload.Length == 0 || payload.Length > 1024) return;
            try
            {
                uint originId;
                string tag, prefabName, text;
                float x, y, rotZ, sx, sy, life;
                byte flags;
                Color32 color;
                using (MemoryStream ms = new MemoryStream(payload, false))
                using (BinaryReader r = new BinaryReader(ms))
                {
                    originId = r.ReadUInt32();
                    tag = r.ReadString();
                    prefabName = r.ReadString();
                    x = r.ReadSingle(); y = r.ReadSingle(); rotZ = r.ReadSingle();
                    sx = r.ReadSingle(); sy = r.ReadSingle();
                    life = r.ReadSingle();
                    flags = r.ReadByte();
                    text = r.ReadString();
                    color = new Color32(r.ReadByte(), r.ReadByte(), r.ReadByte(), r.ReadByte());
                }
                if (string.IsNullOrEmpty(tag) || tag.Length > 64 || prefabName.Length > 128) return;
                if (text.Length > 64) text = text.Substring(0, 64);
                _fxRecvCount++;
                if (_fxRecvLogged < 12)
                {
                    _fxRecvLogged++;
                    LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop][Fx] recv role=" + _role + " from=" + (from != null ? from.ToString() : "?") + " origin=" + originId + " tag=" + tag + " prefab=" + prefabName + " text=" + text);
                }

                if (_role == CoopRole.Host)
                {
                    // 只接收已连接房客发来的事件，并在主机本地回放后转发给其他房客
                    LobbyMember member = FindMemberByEndPoint(from);
                    if (member == null || member.IsHost) return;
                    CoopFx.Play(tag, prefabName, new Vector3(x, y, 0f), rotZ, new Vector2(sx, sy), life, flags, text, color);
                    BroadcastFxToClients(payload, member);
                }
                else if (_role == CoopRole.Client)
                {
                    if (_phase != CoopPhase.Active) return;
                    CoopFx.Play(tag, prefabName, new Vector3(x, y, 0f), rotZ, new Vector2(sx, sy), life, flags, text, color);
                }
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] 解析特效事件失败: " + ex.Message);
            }
        }

        private void ResetFxRuntimeForNewBattle()
        {
            _fxWatch.Clear();
            _fxRemoveScratch.Clear();
            _fxTagCache.Clear();
            _fxEmitCount = 0; _fxRecvCount = 0; _fxEmitLogged = 0; _fxRecvLogged = 0;
            CoopFx.ResetAll();
        }
    }
}

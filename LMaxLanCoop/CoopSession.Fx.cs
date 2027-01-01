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
            // 0.4.5：附着目标与实例标识，用于持续特效跟随目标并在源对象停用时发送 FxStop
            public int FxId;
            public byte AttachKind;
            public int AttachNetId;
            public Vector2 AttachOffset;
        }

        private readonly Dictionary<int, FxWatchEntry> _fxWatch = new Dictionary<int, FxWatchEntry>();
        private readonly Dictionary<string, bool> _fxTagCache = new Dictionary<string, bool>();
        private readonly List<int> _fxRemoveScratch = new List<int>();
        // 诊断计数：每局只打印前若干条发射/接收日志，便于回归验证且不会刷屏
        private int _fxEmitCount, _fxRecvCount, _fxEmitLogged, _fxRecvLogged;
        private int _fxStopSent, _fxStopRecv, _fxStopLogged;

        // 0.8.1：范围弹体（EnemyAreaProjectile）指示圈 / 爆炸回放使用的合成 fxId（负数，避免与对象实例 ID 冲突）
        private int _nextSyntheticHostFxId = -1;
        private static readonly FieldInfo EnemyAreaIndicatorPrefabField =
            typeof(EnemyAreaProjectile).GetField("indicatorPrefab", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo EnemyAreaDamagePrefabField =
            typeof(EnemyAreaProjectile).GetField("damagePrefab", BindingFlags.Instance | BindingFlags.NonPublic);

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
                if (e == null)
                {
                    _fxRemoveScratch.Add(kv.Key);
                    continue;
                }
                if (e.Go == null)
                {
                    if (e.Reported && e.AttachKind != 0) SendFxStop(e);
                    _fxRemoveScratch.Add(kv.Key);
                    continue;
                }
                if (e.Go.activeInHierarchy)
                {
                    if (!e.Reported && frame > e.RequestedFrame)
                    {
                        e.Reported = true;
                        EmitFxForWatch(e);
                        // 只有附着型持续特效需要继续盯到停用发 FxStop；普通瞬时特效发完即可移出观察表
                        if (e.AttachKind == 0) { _fxRemoveScratch.Add(kv.Key); continue; }
                    }
                }
                else
                {
                    if (e.Reported)
                    {
                        if (e.AttachKind != 0) SendFxStop(e);
                        _fxRemoveScratch.Add(kv.Key);
                    }
                    else if (frame - e.RequestedFrame > 30)
                    {
                        _fxRemoveScratch.Add(kv.Key);
                    }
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

            // 0.4.5：识别该特效是否挂在某个敌方单位下（例如 BurnFX 被原版 BurnSystem 设为敌人子物体）。
            // 附着型特效带上敌方 netId 与相对偏移广播，对端回放时逐帧跟随木偶；源对象停用时再发 FxStop 精确结束。
            int attachNetId;
            Vector2 attachOffset;
            byte attachKind = (byte)ResolveFxAttachTarget(go, p, out attachNetId, out attachOffset);
            int fxId = go.GetInstanceID();
            e.FxId = fxId;
            e.AttachKind = attachKind;
            e.AttachNetId = attachNetId;
            e.AttachOffset = attachOffset;
            if (attachKind != 0)
            {
                // 附着型持续特效的兜底生命放宽到 6 秒（正常结束由 FxStop 精确通知），避免默认 2 秒提前熄灭
                if (life < 6f) life = 6f;
            }

            byte[] payload = BuildFxPayload(LocalPlayerId, fxId, attachKind, attachNetId, attachOffset.x, attachOffset.y,
                e.Tag, e.PrefabName, p.x, p.y, rot, sc.x, sc.y, life, flags, text, color);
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
                LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop][Fx] emit role=" + _role + " tag=" + e.Tag + " prefab=" + e.PrefabName + " text=" + text + " life=" + life.ToString("F2")
                    + " fxId=" + fxId + " attach=" + attachKind + ":" + attachNetId);
            }
        }

        // 0.4.5：判断池化特效是否被挂到敌方单位下；返回 1 并输出敌方 netId 与相对目标的世界偏移，否则返回 0（静态特效）。
        // 只沿父链向上找，避免误把对象池根节点或玩家自身当作附着目标。
        private byte ResolveFxAttachTarget(GameObject go, Vector3 worldPos, out int attachNetId, out Vector2 attachOffset)
        {
            attachNetId = 0;
            attachOffset = Vector2.zero;
            if (_role != CoopRole.Host || go == null) return 0;
            Transform t = go.transform.parent;
            while (t != null)
            {
                int netId;
                if (_enemyNetIds.TryGetValue(t.gameObject.GetInstanceID(), out netId))
                {
                    attachNetId = netId;
                    Vector3 d = worldPos - t.position;
                    attachOffset = new Vector2(d.x, d.y);
                    return 1;
                }
                AIComponent ai = t.GetComponent<AIComponent>();
                if (ai != null)
                {
                    attachNetId = GetNetId(ai.gameObject, _enemyNetIds);
                    Vector3 d = worldPos - ai.transform.position;
                    attachOffset = new Vector2(d.x, d.y);
                    return 1;
                }
                t = t.parent;
            }
            return 0;
        }

        // 0.4.5：源端附着型特效被停用/回收时发送结束通知（主机广播可靠包，房客发可靠包给主机转播）
        private void SendFxStop(FxWatchEntry e)
        {
            if (e == null || e.FxId == 0) return;
            byte[] payload = BuildFxStopPayload(LocalPlayerId, e.FxId);
            try
            {
                if (_role == CoopRole.Host)
                {
                    BroadcastFxStopToClients(payload, null);
                }
                else if (_role == CoopRole.Client)
                {
                    SendToHostReliable(MsgType.FxStop, payload);
                }
                _fxStopSent++;
                if (_fxStopLogged < 8)
                {
                    _fxStopLogged++;
                    LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop][Fx] stop sent role=" + _role + " tag=" + e.Tag + " fxId=" + e.FxId);
                }
            }
            catch { }
        }

        private static byte[] BuildFxStopPayload(uint originId, int fxId)
        {
            using (MemoryStream ms = new MemoryStream(8))
            using (BinaryWriter w = new BinaryWriter(ms))
            {
                w.Write(originId);
                w.Write(fxId);
                w.Flush();
                return ms.ToArray();
            }
        }

        private void BroadcastFxStopToClients(byte[] payload, LobbyMember except)
        {
            if (_peer == null || payload == null) return;
            for (int i = 0; i < _members.Count; i++)
            {
                LobbyMember m = _members[i];
                if (m == null || m.IsHost || m.EndPoint == null) continue;
                if (m == except || !m.InBattleConnected) continue;
                _peer.SendReliable(m.EndPoint, MsgType.FxStop, payload);
            }
        }

        private void HandleFxStop(byte[] payload, IPEndPoint from)
        {
            if (payload == null || payload.Length < 8) return;
            uint originId;
            int fxId;
            try
            {
                using (MemoryStream ms = new MemoryStream(payload, false))
                using (BinaryReader r = new BinaryReader(ms))
                {
                    originId = r.ReadUInt32();
                    fxId = r.ReadInt32();
                }
            }
            catch { return; }
            if (_role == CoopRole.Host)
            {
                LobbyMember member = FindMemberByEndPoint(from);
                if (member == null || member.IsHost) return;
                CoopFx.Stop(originId, fxId);
                BroadcastFxStopToClients(payload, member);
            }
            else if (_role == CoopRole.Client)
            {
                CoopFx.Stop(originId, fxId);
            }
            _fxStopRecv++;
            if (_fxStopLogged < 8)
            {
                LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop][Fx] stop recv role=" + _role + " origin=" + originId + " fxId=" + fxId);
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

        private static byte[] BuildFxPayload(uint originId, int fxId, byte attachKind, int attachNetId, float offX, float offY,
            string tag, string prefabName,
            float x, float y, float rotZ, float sx, float sy, float life, byte flags, string text, Color32 color)
        {
            using (MemoryStream ms = new MemoryStream(144))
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
                // 0.4.5 / 协议 v7：实例标识与附着信息（追加在旧字段尾部）
                w.Write(fxId);
                w.Write(attachKind);
                w.Write(attachNetId);
                w.Write(offX); w.Write(offY);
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
                int fxId, attachNetId;
                byte attachKind;
                float offX, offY;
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
                    // 0.4.5 / 协议 v7：实例标识与附着信息
                    fxId = r.ReadInt32();
                    attachKind = r.ReadByte();
                    attachNetId = r.ReadInt32();
                    offX = r.ReadSingle(); offY = r.ReadSingle();
                }
                if (string.IsNullOrEmpty(tag) || tag.Length > 64 || prefabName.Length > 128) return;
                if (text.Length > 64) text = text.Substring(0, 64);
                _fxRecvCount++;
                if (_fxRecvLogged < 12)
                {
                    _fxRecvLogged++;
                    LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop][Fx] recv role=" + _role + " from=" + (from != null ? from.ToString() : "?") + " origin=" + originId + " tag=" + tag + " prefab=" + prefabName + " text=" + text
                        + " fxId=" + fxId + " attach=" + attachKind + ":" + attachNetId);
                }

                if (_role == CoopRole.Host)
                {
                    // 只接收已连接房客发来的事件，并在主机本地回放后转发给其他房客
                    LobbyMember member = FindMemberByEndPoint(from);
                    if (member == null || member.IsHost) return;
                    CoopFx.Play(originId, fxId, attachKind, attachNetId, new Vector2(offX, offY), tag, prefabName, new Vector3(x, y, 0f), rotZ, new Vector2(sx, sy), life, flags, text, color);
                    BroadcastFxToClients(payload, member);
                }
                else if (_role == CoopRole.Client)
                {
                    if (_phase != CoopPhase.Active) return;
                    CoopFx.Play(originId, fxId, attachKind, attachNetId, new Vector2(offX, offY), tag, prefabName, new Vector3(x, y, 0f), rotZ, new Vector2(sx, sy), life, flags, text, color);
                }
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] 解析特效事件失败: " + ex.Message);
            }
        }

        // 0.4.5：CoopFx 逐帧驱赶附着型特效时调用；kind=1 表示敌方单位 netId。
        // 客户端在敌方木偶表里找，主机在真实敌人反向索引里找；找不到说明目标已死亡/离场，回放侧应立即结束特效。
        public static bool TryResolveFxAttachPosition(int kind, int netId, out Vector3 pos)
        {
            pos = Vector3.zero;
            CoopSession s = Instance;
            if (s == null || s._phase != CoopPhase.Active) return false;
            if (kind != 1) return false;
            if (s._role == CoopRole.Client)
            {
                NetPuppet p;
                if (s._enemyPuppets.TryGetValue(netId, out p) && p != null && p.gameObject.activeInHierarchy)
                {
                    pos = p.transform.position;
                    return true;
                }
                return false;
            }
            if (s._role == CoopRole.Host)
            {
                AIComponent ai;
                if (s._hostEnemyByNetId.TryGetValue(netId, out ai) && ai != null && ai.gameObject.activeInHierarchy)
                {
                    pos = ai.transform.position;
                    return true;
                }
                return false;
            }
            return false;
        }

        // 0.8.1：主机范围弹体开始飞行时调用。原版 EnemyAreaProjectile 会直接 Instantiate 落点指示圈且不入对象池，
        // 房客端看不到红圈；这里把指示圈作为纯视觉 FxEvent 广播到房客，持续到落点到达（duration + 少量余量）。
        internal void OnHostEnemyAreaProjectileStarted(EnemyAreaProjectile projectile, Vector2 targetPos, float duration)
        {
            if (projectile == null || _role != CoopRole.Host || _phase != CoopPhase.Active) return;
            try
            {
                GameObject indicator = EnemyAreaIndicatorPrefabField != null ? EnemyAreaIndicatorPrefabField.GetValue(projectile) as GameObject : null;
                GameObject damage = EnemyAreaDamagePrefabField != null ? EnemyAreaDamagePrefabField.GetValue(projectile) as GameObject : null;
                if (indicator == null || damage == null) return;

                CoopAreaProjectileSync sync = projectile.GetComponent<CoopAreaProjectileSync>();
                if (sync == null) sync = projectile.gameObject.AddComponent<CoopAreaProjectileSync>();
                sync.IndicatorPrefabName = indicator.name;
                sync.DamagePrefabName = damage.name;
                sync.TargetPos = targetPos;
                sync.IndicatorFxId = NextSyntheticHostFxId();
                sync.DamageFxId = NextSyntheticHostFxId();
                sync.ImpactSent = false;

                float life = Mathf.Clamp(duration + 0.08f, 0.1f, 10f);
                BroadcastHostSyntheticFx(sync.IndicatorFxId, sync.IndicatorPrefabName, targetPos, life);
                LogAreaFxBroadcast("indicator", sync.IndicatorPrefabName, targetPos, life);
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop][AreaFx] 广播范围指示圈失败: " + ex.Message);
            }
        }

        // 0.8.1：主机范围弹体到达落点时调用（原版生成伤害预制体前）。结束指示圈并广播爆炸视觉回放；
        // 房客端回放的只是剥掉碰撞/伤害脚本的纯视觉克隆，实际伤害仍由主机对代理受击盒判定。
        internal void OnHostEnemyAreaProjectileImpact(EnemyAreaProjectile projectile)
        {
            if (projectile == null || _role != CoopRole.Host || _phase != CoopPhase.Active) return;
            try
            {
                CoopAreaProjectileSync sync = projectile.GetComponent<CoopAreaProjectileSync>();
                if (sync == null || sync.ImpactSent) return;
                sync.ImpactSent = true;

                // 指示圈到达落点后立即消失（可靠 FxStop；即使先到也会由 indicator 的 life 兜底过期）
                if (!string.IsNullOrEmpty(sync.IndicatorPrefabName))
                {
                    try
                    {
                        BroadcastFxStopToClients(BuildFxStopPayload(LocalPlayerId, sync.IndicatorFxId), null);
                    }
                    catch (Exception) { }
                }

                GameObject damage = EnemyAreaDamagePrefabField != null ? EnemyAreaDamagePrefabField.GetValue(projectile) as GameObject : null;
                if (damage == null || string.IsNullOrEmpty(sync.DamagePrefabName)) return;
                float life = Mathf.Clamp(ReadFxLife(damage), 0.25f, 5f);
                BroadcastHostSyntheticFx(sync.DamageFxId, sync.DamagePrefabName, sync.TargetPos, life);
                LogAreaFxBroadcast("explosion", sync.DamagePrefabName, sync.TargetPos, life);
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop][AreaFx] 广播范围爆炸失败: " + ex.Message);
            }
        }

        private int NextSyntheticHostFxId()
        {
            int id = _nextSyntheticHostFxId;
            _nextSyntheticHostFxId--;
            return id;
        }

        private void BroadcastHostSyntheticFx(int fxId, string prefabName, Vector2 position, float life)
        {
            if (string.IsNullOrEmpty(prefabName) || prefabName.Length > 64) return;
            Color32 color = new Color32(255, 255, 255, 255);
            // 合成特效的 tag 直接使用预制体名：CoopFx 按名字从已加载资源里取模板并剥成纯视觉克隆
            byte[] payload = BuildFxPayload(LocalPlayerId, fxId, 0, 0, 0f, 0f,
                prefabName, prefabName, position.x, position.y, 0f, 1f, 1f, life, 0, "", color);
            BroadcastFxToClients(payload, null);
            _fxEmitCount++;
        }

        private int _fxAreaLogged;
        private void LogAreaFxBroadcast(string kind, string prefabName, Vector2 position, float life)
        {
            if (_fxAreaLogged >= 8) return;
            _fxAreaLogged++;
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop][AreaFx] emit host " + kind + " prefab=" + prefabName
                + " pos=" + position.ToString("F2") + " life=" + life.ToString("F2"));
        }

        private void ResetFxRuntimeForNewBattle()
        {
            _fxWatch.Clear();
            _fxRemoveScratch.Clear();
            _fxTagCache.Clear();
            _fxEmitCount = 0; _fxRecvCount = 0; _fxEmitLogged = 0; _fxRecvLogged = 0;
            _fxStopSent = 0; _fxStopRecv = 0; _fxStopLogged = 0;
            _nextSyntheticHostFxId = -1;
            _fxAreaLogged = 0;
            CoopFx.ResetAll();
        }
    }
}

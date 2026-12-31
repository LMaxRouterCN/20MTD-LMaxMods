using System.Collections.Generic;
using flanne;
using UnityEngine;

namespace LMaxLanCoop
{
    // 联机会话核心（0.4.2 / 协议 v5，partial：延迟优化）
    // 主机快照附带速度与可外推标志，客户端在两帧快照之间按速度预测位置，消除插值/追赶造成的显示延迟；
    // 客户端开火时立刻生成一条“预测弹道”(幽灵弹)，主机权威弹体随快照回来后按 shotId 接管同一个木偶，避免双影。
    internal sealed partial class CoopSession
    {
        // 主机侧同一 netId 上一次快照的位置与时间：组件速度缺失（或与位置变化严重不符）时用位置差兜底。
        private sealed class HostMotionTrack
        {
            public Vector3 Pos;
            public float Time;
        }

        private readonly Dictionary<int, HostMotionTrack> _enemyMotionTracks = new Dictionary<int, HostMotionTrack>();
        private readonly Dictionary<int, HostMotionTrack> _bulletMotionTracks = new Dictionary<int, HostMotionTrack>();

        // 主机侧：客户端开火请求的 (发起玩家, shotId) 绑定到由该请求生成的权威弹体 netId。
        // 必须带发起玩家：不同房客的 shotId 各自从 1 递增，快照又是广播给所有人的，不带玩家会串弹。
        // 绑定只在本次生成有效：ProjectileFactory.SpawnProjectile 的 Postfix 会先清掉池复用对象的旧绑定。
        private struct ClientShotBinding
        {
            public uint ShotId;
            public uint OwnerPid;
        }
        private readonly Dictionary<int, ClientShotBinding> _clientShotBindings = new Dictionary<int, ClientShotBinding>();

        // 客户端侧：本地开火后立即显示的预测弹道（还没被主机权威弹体接管）。
        private sealed class PredictedClientShot
        {
            public uint ShotId;
            public NetPuppet Puppet;
            public float ExpireAt;
            public string Tag;
        }

        private readonly Dictionary<uint, PredictedClientShot> _predictedClientShots = new Dictionary<uint, PredictedClientShot>();
        private readonly List<uint> _stalePredictedShotIds = new List<uint>();
        private uint _nextClientShotId = 1;
        private int _predictedSpawned;
        private int _predictedMatched;
        private int _predictedExpired;

        // 供自动测试/诊断读取：当前未匹配的预测弹体数，以及本局累计生成/接管/超时数量。
        public int PredictedShotsActive => _predictedClientShots.Count;
        public int PredictedShotsSpawned => _predictedSpawned;
        public int PredictedShotsMatched => _predictedMatched;
        public int PredictedShotsExpired => _predictedExpired;

        // 主机快照采样实体速度（0.4.3 调整顺序）：弹体优先读 Projectile.vector；
        // 怪物等非弹体优先读 MoveComponent2D.vector——原版用 Rb.MovePosition 移动，Rigidbody2D.velocity 经常为 0，
        // 击退则由 Knockback 直接写入 MoveComponent2D.vector，只有优先采样它才能把击退冲量带给房客。
        // 最后用相邻两次快照位置差兜底。
        private Vector3 SampleHostVelocity(GameObject go, int netId, bool bullet, float now)
        {
            Vector3 primary = Vector3.zero;
            if (bullet)
            {
                Projectile proj = go.GetComponent<Projectile>();
                if (proj != null)
                {
                    Vector2 pv = proj.vector;
                    if (pv.sqrMagnitude > 0.0004f) primary = new Vector3(pv.x, pv.y, 0f);
                }
            }
            else
            {
                MoveComponent2D mc = go.GetComponent<MoveComponent2D>();
                if (mc != null)
                {
                    Vector2 mv = mc.vector;
                    if (mv.sqrMagnitude > 0.0004f) primary = new Vector3(mv.x, mv.y, 0f);
                }
            }
            if (primary.sqrMagnitude <= 0.0004f)
            {
                Rigidbody2D rb = go.GetComponent<Rigidbody2D>();
                if (rb != null)
                {
                    Vector2 rv = rb.velocity;
                    if (rv.sqrMagnitude > 0.0004f) primary = new Vector3(rv.x, rv.y, 0f);
                }
            }
            if (primary.sqrMagnitude <= 0.0004f && bullet)
            {
                MoveComponent2D mc = go.GetComponent<MoveComponent2D>();
                if (mc != null)
                {
                    Vector2 mv = mc.vector;
                    if (mv.sqrMagnitude > 0.0004f) primary = new Vector3(mv.x, mv.y, 0f);
                }
            }

            Dictionary<int, HostMotionTrack> tracks = bullet ? _bulletMotionTracks : _enemyMotionTracks;
            HostMotionTrack track;
            if (tracks.TryGetValue(netId, out track) && track != null)
            {
                float dt = now - track.Time;
                if (dt > 0.004f && dt < 0.3f)
                {
                    Vector3 tracked = (go.transform.position - track.Pos) / dt;
                    // 位置差超过 80 单位/秒大概率是对象池复用/传送，丢弃这次差分
                    if (tracked.magnitude <= 80f)
                    {
                        if (primary.sqrMagnitude <= 0.0004f) primary = tracked;
                        else if (tracked.sqrMagnitude > 0.0004f && (tracked - primary).sqrMagnitude > 225f)
                        {
                            // 与组件速度偏差超过 15 单位/秒（例如被击退/弹射后刚体尚未刷新），以实际位置变化为准
                            primary = tracked;
                        }
                    }
                }
                track.Pos = go.transform.position;
                track.Time = now;
            }
            else
            {
                tracks[netId] = new HostMotionTrack { Pos = go.transform.position, Time = now };
            }
            if (primary.magnitude > 80f) primary = Vector3.ClampMagnitude(primary, 80f);
            return primary;
        }

        // 主机每次 SpawnProjectile 成功返回后由 Harmony Postfix 调用：先清掉这个（可能被对象池复用的）弹体 netId 上的旧 shotId 绑定。
        internal void OnHostProjectileSpawned(GameObject projectileGo)
        {
            if (projectileGo == null || _role != CoopRole.Host || _phase != CoopPhase.Active) return;
            int netId = GetNetId(projectileGo, _bulletNetIds);
            _clientShotBindings.Remove(netId);
        }

        // 主机处理客户端开火请求、生成权威弹体后调用：把 (发起玩家, shotId) 绑定到新弹体，随快照回传做接管匹配。
        private void BindHostClientShot(GameObject projectileGo, uint shotId, uint ownerPid)
        {
            if (projectileGo == null || shotId == 0) return;
            int netId = GetNetId(projectileGo, _bulletNetIds);
            _clientShotBindings[netId] = new ClientShotBinding { ShotId = shotId, OwnerPid = ownerPid };
        }

        private uint GetHostBulletShotBinding(int netId, out uint ownerPid)
        {
            ownerPid = 0;
            if (_clientShotBindings.Count == 0) return 0;
            ClientShotBinding binding;
            if (!_clientShotBindings.TryGetValue(netId, out binding)) return 0;
            ownerPid = binding.OwnerPid;
            return binding.ShotId;
        }

        // 客户端每次开火请求分配一个非 0 的递增 shotId。
        private uint AllocateClientShotId()
        {
            _nextClientShotId++;
            if (_nextClientShotId == 0) _nextClientShotId = 1;
            return _nextClientShotId;
        }

        // 客户端开火请求发出后立即在本地生成一条预测弹道（纯视觉木偶，不参与任何碰撞/伤害判定）。
        private void SpawnPredictedClientShot(uint shotId, ProjectileRecipe recipe, Vector2 direction, Vector3 position)
        {
            if (!IsClientActive || recipe == null || !LanCoopPlugin.LocalFirePrediction) return;
            if (string.IsNullOrEmpty(recipe.objectPoolTag)) return;
            if (_bulletPool == null) return;
            if (direction.sqrMagnitude < 0.0001f) direction = Vector2.right;
            float size = Mathf.Max(0.05f, recipe.size);
            float angle = Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg;
            Vector2 n = direction.normalized;
            Vector3 vel = new Vector3(n.x, n.y, 0f) * Mathf.Max(0f, recipe.projectileSpeed);
            float timeout = Mathf.Max(0.1f, LanCoopPlugin.LocalFirePredictionTimeoutMs / 1000f);

            NetPuppet puppet = _bulletPool.Acquire(recipe.objectPoolTag);
            puppet.SetState(position, angle, size, size, true, vel, true, timeout);
            _predictedClientShots[shotId] = new PredictedClientShot
            {
                ShotId = shotId,
                Puppet = puppet,
                ExpireAt = Time.time + timeout,
                Tag = recipe.objectPoolTag
            };
            _predictedSpawned++;
            if (_predictedSpawned <= 6)
            {
                LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] predict spawn shot=" + shotId + " tag=" + recipe.objectPoolTag
                    + " speed=" + recipe.projectileSpeed.ToString("F1") + " timeout=" + timeout.ToString("F2"));
            }
        }

        // 客户端收到主机弹体快照：若 shotId 命中本地预测弹道，则直接把预测木偶接管为权威木偶并平滑纠正位置。
        private bool TryConsumePredictedClientShot(uint shotOwnerPid, uint shotId, int netId, Vector3 pos, float rot, float scaleX, float scaleY,
            Vector3 vel, bool allowExtrapolation, float maxExtrapolateSeconds)
        {
            if (shotOwnerPid != LocalPlayerId) return false;
            if (shotId == 0 || _predictedClientShots.Count == 0) return false;
            PredictedClientShot ps;
            if (!_predictedClientShots.TryGetValue(shotId, out ps)) return false;
            _predictedClientShots.Remove(shotId);
            if (ps == null || ps.Puppet == null) return false;
            if (_bulletPuppets.ContainsKey(netId))
            {
                // 理论上不会发生（预测弹体还没有 netId）；保险起见释放预测木偶，让调用方正常创建权威木偶。
                _bulletPool?.Release(ps.Puppet);
                return false;
            }
            NetPuppet puppet = ps.Puppet;
            _bulletPuppets[netId] = puppet;
            puppet.SetState(pos, rot, scaleX, scaleY, false, vel, allowExtrapolation, maxExtrapolateSeconds);
            _predictedMatched++;
            if (_predictedMatched <= 6)
            {
                LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] predict matched shot=" + shotId + " netId=" + netId
                    + " tag=" + ps.Tag + " delta=" + Vector3.Distance(puppet.transform.position, pos).ToString("F2"));
            }
            return true;
        }

        // 客户端每帧维护预测弹道：主机迟迟没回对应弹体（请求被拒/丢包）时超时回收，避免幽灵弹永久留在画面上。
        private void UpdatePredictedClientShots()
        {
            if (_predictedClientShots.Count == 0) return;
            if (!IsClientActive)
            {
                ReleaseAllPredictedClientShots();
                return;
            }
            float now = Time.time;
            _stalePredictedShotIds.Clear();
            foreach (var kv in _predictedClientShots)
            {
                PredictedClientShot ps = kv.Value;
                if (ps == null || ps.Puppet == null || now >= ps.ExpireAt) _stalePredictedShotIds.Add(kv.Key);
            }
            for (int i = 0; i < _stalePredictedShotIds.Count; i++)
            {
                uint id = _stalePredictedShotIds[i];
                PredictedClientShot ps;
                if (!_predictedClientShots.TryGetValue(id, out ps)) continue;
                _predictedClientShots.Remove(id);
                if (ps != null && ps.Puppet != null) _bulletPool?.Release(ps.Puppet);
                _predictedExpired++;
                if (_predictedExpired <= 6)
                {
                    LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] predict expire shot=" + id + " (主机未回匹配弹体)");
                }
            }
            _stalePredictedShotIds.Clear();
        }

        private void ReleaseAllPredictedClientShots()
        {
            foreach (var kv in _predictedClientShots)
            {
                if (kv.Value != null && kv.Value.Puppet != null) _bulletPool?.Release(kv.Value.Puppet);
            }
            _predictedClientShots.Clear();
            _stalePredictedShotIds.Clear();
        }

        // 每局/每场场景重建时清空预测状态与主机速度采样历史，避免跨局残留。
        private void ResetPredictionRuntime()
        {
            ReleaseAllPredictedClientShots();
            _enemyMotionTracks.Clear();
            _bulletMotionTracks.Clear();
            _clientShotBindings.Clear();
            // 注意：_nextClientShotId 不随每局/重连归零，保持进程内单调递增，避免旧快照里的历史绑定与新开火 shotId 撞号。
            _predictedSpawned = 0;
            _predictedMatched = 0;
            _predictedExpired = 0;
        }
    }
}

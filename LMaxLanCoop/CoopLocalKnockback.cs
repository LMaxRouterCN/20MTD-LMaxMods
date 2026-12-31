using UnityEngine;

namespace LMaxLanCoop
{
    /// <summary>
    /// 0.4.3：房客本地角色的受击击退。
    /// 客户端本地玩家没有原版 MoveComponent2D，主机通过 Knockback 消息下发方向与力度，
    /// 这里以指数衰减速度直接位移玩家根节点（PlayerController.SetPosition 每帧仍按输入移动，二者叠加不会互相覆盖）。
    /// </summary>
    internal sealed class CoopLocalKnockback : MonoBehaviour
    {
        private Vector2 _velocity;

        // 主机下发的击退冲量：dir 为怪物→玩家的单位方向，force 为初速度（世界单位/秒）
        public void Push(Vector2 direction, float force)
        {
            if (direction.sqrMagnitude < 0.0001f || force <= 0f) return;
            _velocity += direction.normalized * force;
            // 限制叠加后的最大速度，避免被怪群围住时一瞬间飞出屏幕
            float maxSpeed = Mathf.Max(1f, LanCoopPlugin.EnemyKnockbackForce) * 3f;
            if (_velocity.magnitude > maxSpeed) _velocity = _velocity.normalized * maxSpeed;
        }

        public void ClearVelocity()
        {
            _velocity = Vector2.zero;
        }

        private void Update()
        {
            if (_velocity.sqrMagnitude < 0.0001f)
            {
                _velocity = Vector2.zero;
                return;
            }
            float dt = Mathf.Min(Time.deltaTime, 0.1f);
            float k = Mathf.Max(0.5f, LanCoopPlugin.KnockbackDamping);
            float decay = Mathf.Exp(-k * dt);
            // 对 v(t)=v0*e^(-kt) 在 [0,dt] 上积分得到本帧位移，帧率变化时击退总距离保持一致
            Vector3 delta = (Vector3)(_velocity * ((1f - decay) / k));
            transform.position += delta;
            _velocity *= decay;
        }
    }
}

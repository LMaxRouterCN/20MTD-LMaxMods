using flanne;
using flanne.Pickups;
using UnityEngine;

namespace LMaxLanCoop
{
    /// <summary>
    /// 0.8.5：解析原版拾取范围的真实世界半径。
    /// 原版拾取判定是 Pickup 自身的 Trigger 碰撞体与玩家子对象 PickupRange（Tag=Pickupper）碰撞，
    /// 该子对象的 localScale 会随「拾取范围」属性实时缩放；因此联机不能再用固定半径，
    /// 必须读取每个玩家实际 Pickupper 碰撞体的世界半径（并加上拾取物自身碰撞半径）。
    /// </summary>
    internal static class CoopPickupRange
    {
        /// <summary>在玩家层级中找原版 Pickupper 碰撞体；找不到时再按子对象名 PickupRange 兜底。</summary>
        public static Collider2D FindPickupper(PlayerController player)
        {
            if (player == null) return null;
            Collider2D[] cols = player.GetComponentsInChildren<Collider2D>(true);
            for (int i = 0; i < cols.Length; i++)
            {
                Collider2D c = cols[i];
                if (c != null && c.gameObject.CompareTag("Pickupper")) return c;
            }
            // 兜底：某些替换角色/模组可能改动 tag，但原版子对象名固定为 PickupRange
            Transform t = player.transform.Find("PickupRange");
            return t != null ? t.GetComponent<Collider2D>() : null;
        }

        /// <summary>碰撞体当前缩放下的世界有效半径（世界单位）；为空返回 0。</summary>
        public static float WorldRadius(Collider2D collider)
        {
            if (collider == null) return 0f;
            // 原版 Pickupper 是 CircleCollider2D：直接用局部半径 × 世界缩放，实时反映属性升级造成的缩放
            CircleCollider2D circle = collider as CircleCollider2D;
            if (circle != null)
            {
                Vector3 ls = collider.transform.lossyScale;
                float scale = Mathf.Max(Mathf.Abs(ls.x), Mathf.Abs(ls.y));
                return Mathf.Max(0f, circle.radius * scale);
            }
            // 非圆形碰撞体按世界包围盒最大半轴估算
            Bounds b = collider.bounds;
            return Mathf.Max(Mathf.Abs(b.extents.x), Mathf.Abs(b.extents.y));
        }

        /// <summary>碰撞体的基础半径（未乘所属 Transform 缩放），用于没有拾取范围属性的人机兜底。</summary>
        public static float BaseRadius(Collider2D collider)
        {
            if (collider == null) return 0f;
            CircleCollider2D circle = collider as CircleCollider2D;
            if (circle != null) return Mathf.Max(0f, circle.radius);
            Vector3 ls = collider.transform.lossyScale;
            float scale = Mathf.Max(Mathf.Abs(ls.x), Mathf.Abs(ls.y));
            if (scale <= 0.0001f) return 0f;
            return WorldRadius(collider) / scale;
        }

        /// <summary>拾取物自身触发器碰撞体的世界半径；原版触发条件是两者碰撞体重叠，判定距离应相加。</summary>
        public static float PickupColliderRadius(Pickup pickup)
        {
            if (pickup == null) return 0f;
            Collider2D[] cols = pickup.GetComponentsInChildren<Collider2D>(true);
            float best = 0f;
            for (int i = 0; i < cols.Length; i++)
            {
                Collider2D c = cols[i];
                if (c == null || !c.enabled || !c.gameObject.activeInHierarchy) continue;
                float r = WorldRadius(c);
                if (r > best) best = r;
            }
            return best;
        }
    }
}

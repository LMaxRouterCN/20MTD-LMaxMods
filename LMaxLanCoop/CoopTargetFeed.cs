using System.Collections.Generic;
using UnityEngine;

namespace LMaxLanCoop
{
    // 面向其他模组的只读目标桥：只暴露 BCL 集合类型（List<Vector3>/List<float>），
    // LMaxAutoGame 可通过可选反射绑定本静态方法，从而不在两个模组之间形成编译期硬依赖。
    public static class CoopTargetFeed
    {
        // 追加当前客户端同步到的敌人木偶中心与世界近似半径，返回写入数量。
        public static int CollectClientEnemyTargets(List<Vector3> centers, List<float> radii)
        {
            CoopSession session = CoopSession.Instance;
            if (session == null) return 0;
            return session.CollectClientEnemyTargets(centers, radii);
        }
    }
}

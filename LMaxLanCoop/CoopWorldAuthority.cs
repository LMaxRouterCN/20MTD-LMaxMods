using UnityEngine.SceneManagement;

namespace LMaxLanCoop
{
    /// <summary>
    /// 0.8.1 跨模组只读运行态桥（供 LMaxMonstersAndSpawning 等独立模组通过可选反射接入，不互相引用程序集）。
    /// 语义：当前这台机器的战斗世界是否由远端主机权威驱动。
    /// 只有“本地是联机房客且处于 Battle 场景”返回 true；单机与房主始终 false。
    /// 被调方据此跳过本地刷怪 / 树系统 / Boss 排期等权威模拟，避免把主机同步禁用的本地场景对象误判成击杀。
    /// </summary>
    public static class CoopWorldAuthority
    {
        /// <summary>本地是否为联机房客且处于战斗场景（加载中 / 已连接 / 结算 / 断线等待都算，房客都不该跑本地权威刷怪）。</summary>
        public static bool IsClientDriven()
        {
            CoopSession session = CoopSession.Instance;
            if (session == null) return false;
            if (session.Role != CoopRole.Client) return false;
            return SceneManager.GetActiveScene().name == "Battle";
        }
    }
}

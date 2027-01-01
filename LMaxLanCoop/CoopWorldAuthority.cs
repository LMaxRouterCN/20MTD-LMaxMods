namespace LMaxLanCoop
{
    /// <summary>
    /// 跨模组只读运行态桥（供独立模组通过可选反射查询，不互相引用程序集）。
    /// 语义：当前这台机器的战斗世界是否由远端主机权威驱动（RemoteReplica）。
    /// 0.8.2 起改由 CoopSession 的“房客 Battle 世界副本标记”驱动：
    /// 从房客开始加载 Battle 前切为 true，一直保持到该局 Battle 场景卸载（涵盖加载中、战斗、结算、断线重连等待阶段）；
    /// 单机、房主以及离开 Battle 后始终为 false。模拟作用域应通过 LanCoopPlugin.RegisterWorldRoleListener 事件驱动切换，
    /// 本方法仅保留为只读查询入口。
    /// </summary>
    public static class CoopWorldAuthority
    {
        /// <summary>本地当前是否运行在远端权威的副本战斗世界（房客）。</summary>
        public static bool IsClientDriven()
        {
            CoopSession session = CoopSession.Instance;
            return session != null && session.IsLocalWorldReplica;
        }
    }
}

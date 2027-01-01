using System.Net;
using UnityEngine;

namespace LMaxLanCoop
{
    internal enum CoopRole { None, Host, Client }

    /// <summary>
    /// 0.4.0 会话阶段：
    /// Idle 空闲；Lobby 多人游戏大厅；LoadingBattle 正在加载/等待战斗场景就绪；
    /// Connecting 客户端连接中（大厅加入/战斗重连握手）；Active 对局同步中；
    /// Ended 结算已广播、短暂保留套接字等待可靠消息送达；Failed 启动失败。
    /// </summary>
    internal enum CoopPhase { Idle, Lobby, LoadingBattle, Connecting, Active, Ended, Failed }

    internal enum CoopLifeState : byte { Alive = 0, Downed = 1, Offline = 2 }

    /// <summary>主机侧维护的一名玩家（含主机自己）在大厅与对局中的全部权威数据。</summary>
    internal sealed class LobbyMember
    {
        public uint PlayerId;
        public string Name = "";
        public string CharName = "";
        public string GunName = "";
        public string GunTag = "unknown";
        public bool Ready = true;
        public bool IsHost;
        // 0.8.0：主机在本机创建的人机成员（无网络端点，由 CoopBots 驱动代理体）
        public bool IsBot;
        public IPEndPoint EndPoint;
        public float LastPacketAt;
        // 结算后各自回房间：记录该成员是否已经点过“重玩”回到大厅；房主先回时未返回的成员置为未准备，防止提前开局
        public bool ReturnedToLobby = true;

        // 对局状态
        public bool InBattleConnected;
        public CoopLifeState LifeState = CoopLifeState.Alive;
        public int Hp = 3;
        public int MaxHp = 3;
        public int Shp = 0;
        public int MaxShp = 3;
        public Vector3 Pos;
        public float Facing = 1f;
        public Vector2 Aim = Vector2.right;
        public float ReviveProgress;
        // 0.8.5（协议 v12）：房客上报的真实拾取范围世界半径（0=未上报，主机使用兜底半径）
        public float PickupRadius;
        public CoopProxyAvatar Avatar;
        public bool LocalPaused;
        // 客户端最近一次开火请求的时间（0.4.0：用于远端武器开火特效同步，不需要精确弹道）
        public float NetFiringUntil;
        // 掉线/主动退出时保存的“退出前状态”，重连回来后原地恢复
        public bool HasSavedRecord;
        public CoopLifeState SavedLifeState = CoopLifeState.Alive;
        public int SavedHp = 3, SavedMaxHp = 3, SavedShp = 0, SavedMaxShp = 3;
        public float SavedReviveProgress;
        public Vector3 SavedPos;
        public float SavedFacing = 1f;
        public Vector2 SavedAim = Vector2.right;
        // 战斗场景加载期间先到的 BattleJoin 数据暂存
        public bool PendingBattleJoin;
        public Vector3 PendingPos;
        public float PendingFacing = 1f;
        public Vector2 PendingAim = Vector2.right;
        public int PendingHp = 3, PendingMaxHp = 3, PendingShp = 0, PendingMaxShp = 3;
        public int PendingLevel = 1;
        // 0.8.5：BattleJoin 暂存的房客真实拾取范围世界半径
        public float PendingPickupRadius;
    }

    /// <summary>大厅列表/游戏内玩家表的只读视图（既可发给客户端，也可给 UGUI 渲染）。</summary>
    internal sealed class LobbyPlayerView
    {
        public uint PlayerId;
        public string Name = "";
        public string CharName = "";
        public string GunName = "";
        public bool Ready;
        public bool IsHost;
        // 0.8.0：大厅列表标记人机行（显示 [人机] 与主机侧移除按钮）
        public bool IsBot;
        public CoopLifeState LifeState = CoopLifeState.Alive;
    }

    /// <summary>世界内倒地救援条显示数据（HUD OnGUI 用）。</summary>
    internal sealed class ReviveBarInfo
    {
        public Vector3 WorldPos;
        public float Progress; // 0..1
        public bool IsLocal;
        public string Name = "";
    }

    /// <summary>客户端从快照解析出的单个玩家状态。</summary>
    internal sealed class SnapshotPlayer
    {
        public uint PlayerId;
        public bool IsHost;
        public Vector3 Pos;
        public float Facing;
        public Vector2 Aim;
        public int Hp, MaxHp, Shp, MaxShp;
        public CoopLifeState LifeState;
        public float ReviveProgress;
        public string Name = "";
        public string CharName = "";
        public string GunName = "";
        // 0.4.0：远端玩家这一刻是否在开火（驱动代理武器开火动画/枪口特效）
        public bool Firing;
    }

    /// <summary>战斗中显示在玩家头顶的名字标签（HUD OnGUI 用）。</summary>
    internal sealed class NameTagInfo
    {
        public Vector3 WorldPos;
        public string Name = "";
        public bool IsLocal;
    }

    /// <summary>
    /// 0.4.3：队友出屏时屏幕边缘圆形头像标记的数据。
    /// 主机从成员/代理体收集，客户端从快照玩家与客户端代理体收集；WorldPos 为瞄准的身体位置。
    /// </summary>
    internal struct TeammateMarkerInfo
    {
        public uint PlayerId;
        public Vector3 WorldPos;
        public string Name;
        public string CharName;
        public CoopLifeState LifeState;
    }
}

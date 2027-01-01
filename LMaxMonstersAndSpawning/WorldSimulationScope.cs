using System;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using UnityEngine;

namespace LMaxMonstersAndSpawning
{
    // 2.0.3：世界模拟作用域（仅本地权威运行）。
    // 联机模组（LMaxLanCoop）是唯一的世界角色写入者：通过插件公开的 RegisterWorldRoleListener 一次性事件订阅，
    // 角色变化时整体 SetActive 本模组的“环境模拟作用域”子节点（各导演与树/Boss/莎布子系统），
    // 让房客副本世界根本不执行环境模拟代码；单机/房主保持本地权威正常运行。
    // 不引用联机程序集：通过 BepInEx PluginInfos 按 GUID 找到联机插件实例，再反射调用一次注册入口。
    public sealed class WorldSimulationScope : MonoBehaviour
    {
        private const string LanCoopPluginGuid = "com.lmaxrouter.mtd.lancoop";
        private const string LanCoopRegisterMethodName = "RegisterWorldRoleListener";

        // 当前本地世界是否由远端主机权威驱动（true=房客副本世界，false=单机/房主本地权威）。
        // 由联机模组世界角色事件驱动更新；供本模组原版边界 Harmony 补丁（EndlessSpawnPatches）读取，
        // 避免房客端继续修改原版权威刷怪表。
        internal static bool IsReplicaWorld { get; private set; }

        private GameObject _simulationRoot;
        private bool _listenerRegistered;
        private bool _pluginMissingOrUnsupported;
        private Action<bool> _roleListener;
        private float _nextRegisterAttemptAt;

        // 由插件入口创建模拟作用域子节点后绑定
        internal void Bind(GameObject simulationRoot)
        {
            _simulationRoot = simulationRoot;
            ApplyWorldRole(IsReplicaWorld);
        }

        private void Start()
        {
            TryRegisterRoleListener();
        }

        private void Update()
        {
            // 仅在联机插件存在但注册入口尚未就绪时低频重试（通常 Start 一次就注册完成；未安装联机模组时不再重试）
            if (_listenerRegistered || _pluginMissingOrUnsupported) return;
            if (Time.unscaledTime < _nextRegisterAttemptAt) return;
            TryRegisterRoleListener();
        }

        private void TryRegisterRoleListener()
        {
            _nextRegisterAttemptAt = Time.unscaledTime + 0.5f;
            try
            {
                if (!Chainloader.PluginInfos.TryGetValue(LanCoopPluginGuid, out PluginInfo pluginInfo) || pluginInfo == null)
                {
                    // 没安装联机模组：永远保持本地权威（单机行为不变）
                    _pluginMissingOrUnsupported = true;
                    return;
                }
                BaseUnityPlugin plugin = pluginInfo.Instance;
                if (plugin == null) return; // 联机插件实例尚未创建完成，稍后重试
                MethodInfo register = plugin.GetType().GetMethod(
                    LanCoopRegisterMethodName,
                    BindingFlags.Public | BindingFlags.Instance,
                    null,
                    new[] { typeof(Action<bool>) },
                    null);
                if (register == null || register.ReturnType != typeof(bool))
                {
                    _pluginMissingOrUnsupported = true;
                    Debug.LogWarning("[LMax的怪物和出怪] 联机模组未提供 RegisterWorldRoleListener，无法接入世界角色监听（请更新 LMaxLanCoop）");
                    return;
                }
                _roleListener = OnWorldRoleChanged;
                register.Invoke(plugin, new object[] { _roleListener });
                _listenerRegistered = true;
                Debug.Log("[LMax的怪物和出怪] 已接入联机世界角色监听（环境模拟作用域仅本地权威运行）");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMax的怪物和出怪] 接入联机世界角色监听失败（稍后重试）: " + e.Message);
            }
        }

        private void OnWorldRoleChanged(bool isReplica)
        {
            ApplyWorldRole(isReplica);
        }

        private void ApplyWorldRole(bool isReplica)
        {
            IsReplicaWorld = isReplica;
            // 目标状态：Replica 时关闭模拟作用域，本地权威时开启。
            // SetActive(false) 会自然停掉子节点上的 Update 与协程，并触发各导演 OnDisable 做状态收尾，无需在各导演里重复判断联机身份。
            if (_simulationRoot != null && _simulationRoot.activeSelf == isReplica)
            {
                _simulationRoot.SetActive(!isReplica);
                Debug.Log("[LMax的怪物和出怪] 世界角色 -> " + (isReplica ? "RemoteReplica（关闭本地环境模拟作用域）" : "LocalAuthority（开启本地环境模拟作用域）"));
            }
        }

        private void OnDestroy()
        {
            // 作用域随插件常驻根销毁（游戏退出/插件卸载）时复位只读状态
            if (_simulationRoot != null)
            {
                IsReplicaWorld = false;
            }
            _simulationRoot = null;
        }
    }
}

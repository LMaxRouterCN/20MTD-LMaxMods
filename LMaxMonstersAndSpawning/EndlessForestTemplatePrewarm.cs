using System;
using flanne;
using UnityEngine;

namespace LMaxMonstersAndSpawning
{
    // 2.0.3：环境资产预热从 EndlessForestDirector 拆出，挂到插件常驻根上，单机/房主/房客都始终运行。
    // 这里只做“表现层资源准备”：克隆原版/扩展怪物的预制体模板、补齐缺失怪对象池，供本模组刷怪以及联机房客的木偶/特效回放使用；
    // 它不推进任何环境状态，因此不属于可被联机副本关闭的环境模拟作用域。
    public sealed class EndlessForestTemplatePrewarm : MonoBehaviour
    {
        private float _nextWarmupUnscaled;
        private bool _coreWarmDone;
        private bool _brainWarmDone;
        private ObjectPooler _prewarmedPooler;

        private void Update()
        {
            WarmupIfNeeded();
            PrewarmMissingMonsterPoolsIfNeeded();
        }

        // 预热不依赖 GameTimer/PlayerController：主菜单阶段就开始找 MapData / 预制体并克隆常驻模板
        private void WarmupIfNeeded()
        {
            if (_coreWarmDone && _brainWarmDone)
            {
                return;
            }
            if (Time.unscaledTime < _nextWarmupUnscaled)
            {
                return;
            }
            _nextWarmupUnscaled = Time.unscaledTime + 0.5f;
            try
            {
                if (!_brainWarmDone)
                {
                    _brainWarmDone = BrainPrefabCatalog.HasTemplate || BrainPrefabCatalog.TryAcquire();
                }
                if (!_coreWarmDone)
                {
                    _coreWarmDone = EndlessForestCatalog.TryAcquireCore();
                }
                // 孢子花模板优先级低：顺手尝试，拿不到会在罗戈格奖励 / 下一帧继续重试
                if (_coreWarmDone)
                {
                    EndlessForestCatalog.GetSporeFlowerTemplate();
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMax的怪物和出怪] 预热模板失败: " + e.Message);
            }
        }

        // 2.0.3：从 EndlessSpawnPatches 移入的缺失怪对象池预热。
        // 原版 HordeSpawner.LoadSpawners 的 Harmony 补丁在房客副本世界不再执行刷怪表注入，
        // 而对象池模板属于表现层准备，改由这里在每次进入 Battle 拿到新的 ObjectPooler 后统一补齐（单机/房主/房客一致）。
        // 提前用少量对象建立缺失怪的对象池，避免原版 SpawnerLifeCycleCR 首次调用 AddObject(..., 1000) 时同帧克隆上千对象造成卡顿；
        // 后续原版 AddObject 会因为 key 已存在而自动跳过 1000 只的初始化，不够时由 shouldExpand=true 按需扩容。
        private void PrewarmMissingMonsterPoolsIfNeeded()
        {
            if (!_coreWarmDone)
            {
                return;
            }
            ObjectPooler pooler = ObjectPooler.SharedInstance;
            if (pooler == null || ReferenceEquals(pooler, _prewarmedPooler))
            {
                return;
            }
            _prewarmedPooler = pooler;
            try
            {
                int amount = Mathf.Clamp(SpawningSettings.MissingMonsterPoolPrewarm, 2, 1000);
                for (int i = 0; i < EndlessForestCatalog.MissingMonsterPrefabNames.Length; i++)
                {
                    string name = EndlessForestCatalog.MissingMonsterPrefabNames[i];
                    GameObject template = EndlessForestCatalog.GetTemplate(name);
                    if (template != null)
                    {
                        pooler.AddObject(name, template, amount, true);
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMax的怪物和出怪] 预热缺失怪物对象池失败: " + e.Message);
            }
        }
    }
}

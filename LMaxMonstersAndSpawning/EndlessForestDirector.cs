using System;
using flanne;
using flanne.Core;
using UnityEngine;

namespace LMaxMonstersAndSpawning
{
    // 森林·无尽扩展总导演：常驻 DontDestroyOnLoad 根对象，负责：
    //   1. 主菜单阶段低频预热原版预制体模板（来自南瓜田 / 神殿 / 森林地图预制体）；
    //   2. 检测新一局（GameTimer / PlayerController 实例变化或计时回退）并统一重置各子系统；
    //   3. 仅在 Endless_Forest 运行期间、非暂停时按固定顺序驱动树系统 / Boss 排期 / 莎布逃逸游走。
    // 原有的 BrainTreeSpawnDirector 继续独立 Update 管理 5 分钟后的树后脑怪定时生成。
    public sealed class EndlessForestDirector : MonoBehaviour
    {
        internal static EndlessForestDirector Instance;

        internal BrainTreeSpawnDirector BrainDirector { get; private set; }

        private EndlessTreeSystem _treeSystem;
        private EndlessBossDirector _bossDirector;
        private ShubEscapeSystem _shubSystem;

        private GameTimer _trackedTimer;
        private PlayerController _trackedPlayer;
        private float _lastTimerTime;
        private bool _runActive;

        private float _nextWarmupUnscaled;
        private bool _coreWarmDone;
        private bool _brainWarmDone;
        // 0.8.1：联机房客端跳过本地怪物导演时只打一次日志，避免每帧刷屏
        private bool _loggedCoopClientSkip;

        private void Awake()
        {
            Instance = this;
            BrainDirector = GetComponent<BrainTreeSpawnDirector>();
            if (BrainDirector == null)
            {
                BrainDirector = gameObject.AddComponent<BrainTreeSpawnDirector>();
            }
            _treeSystem = GetComponent<EndlessTreeSystem>();
            if (_treeSystem == null)
            {
                _treeSystem = gameObject.AddComponent<EndlessTreeSystem>();
            }
            _bossDirector = GetComponent<EndlessBossDirector>();
            if (_bossDirector == null)
            {
                _bossDirector = gameObject.AddComponent<EndlessBossDirector>();
            }
            _shubSystem = GetComponent<ShubEscapeSystem>();
            if (_shubSystem == null)
            {
                _shubSystem = gameObject.AddComponent<ShubEscapeSystem>();
            }
        }

        private void OnDestroy()
        {
            if (Instance == this)
            {
                Instance = null;
            }
        }

        private void Update()
        {
            WarmupIfNeeded();

            try
            {
                // 0.8.1：联机房客端的战斗世界由主机权威驱动，本地不跑树系统 / Boss 排期 / 莎布系统；
                // 否则房客本地被联机模组禁用的 36 棵场景树会被树系统当成“已砍死”，提前刷出只存在于房客端的罗戈格。
                if (EndlessRunContext.IsCoopClientDriven())
                {
                    if (_runActive)
                    {
                        StopRun();
                    }
                    if (!_loggedCoopClientSkip)
                    {
                        _loggedCoopClientSkip = true;
                        Debug.Log("[LMax的怪物和出怪] 检测到联机房客端：跳过本地无尽导演（树/Boss/莎布由主机权威驱动）");
                    }
                    return;
                }
                _loggedCoopClientSkip = false;

                GameTimer timer = GameTimer.SharedInstance;
                PlayerController player = PlayerController.Instance;
                if (timer == null || player == null)
                {
                    if (_runActive)
                    {
                        StopRun();
                    }
                    return;
                }

                bool endlessForest = EndlessRunContext.IsEndlessForestRun(timer);
                bool testMap = EndlessRunContext.IsTestMapRun(timer);
                if (!endlessForest && !testMap)
                {
                    if (_runActive)
                    {
                        StopRun();
                    }
                    return;
                }

                // 新开一局 / 换场景 / 重开：立即统一重置所有子系统
                if (!_runActive
                    || !ReferenceEquals(timer, _trackedTimer)
                    || !ReferenceEquals(player, _trackedPlayer)
                    || timer.timer + 1f < _lastTimerTime)
                {
                    StartRun(timer, player);
                }

                _lastTimerTime = timer.timer;

                if (PauseController.isPaused || Time.timeScale <= 0f)
                {
                    return;
                }
                if (player.playerHealth != null && player.playerHealth.hp <= 0)
                {
                    return;
                }

                float now = timer.timer;
                if (testMap)
                {
                    // LMax的测试地图：只驱动莎布半血逃逸游走与撞自爆虫，不启动行走树 / 罗戈格 / 死神 / 犹格 / 哈斯塔排期。
                    _shubSystem.Tick(now, player);
                    return;
                }
                _treeSystem.Tick(now);
                _bossDirector.Tick(now, player);
                _shubSystem.Tick(now, player);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMax的怪物和出怪] EndlessForestDirector.Update 失败: " + e);
            }
        }

        private void StartRun(GameTimer timer, PlayerController player)
        {
            // 先清空旧局状态，再写新局初始状态
            _treeSystem.ResetRun();
            _bossDirector.ResetRun(timer.timer);
            _shubSystem.ResetRun();
            BrainDirector.ResetRun();

            _trackedTimer = timer;
            _trackedPlayer = player;
            _lastTimerTime = timer.timer;
            _runActive = true;
            Debug.Log("[LMax的怪物和出怪] 森林·无尽扩展已启动新一局");
        }

        private void StopRun()
        {
            _runActive = false;
            _treeSystem.ResetRun();
            _bossDirector.StopRun();
            _shubSystem.ResetRun();
            BrainDirector.ResetRun();
            _trackedTimer = null;
            _trackedPlayer = null;
            _lastTimerTime = 0f;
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
    }
}
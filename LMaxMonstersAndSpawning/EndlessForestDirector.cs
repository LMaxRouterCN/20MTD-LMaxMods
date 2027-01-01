using System;
using flanne;
using flanne.Core;
using UnityEngine;

namespace LMaxMonstersAndSpawning
{
    // 森林·无尽扩展总导演：挂在“环境模拟作用域”子节点上（仅单机/房主本地权威运行；房客副本世界整个作用域不激活）：
    //   1. 检测新一局（GameTimer / PlayerController 实例变化或计时回退）并统一重置各子系统；
    //   2. 仅在 Endless_Forest 运行期间、非暂停时按固定顺序驱动树系统 / Boss 排期 / 莎布逃逸游走。
    // 2.0.3：模板预热已拆到常驻根上的 EndlessForestTemplatePrewarm；房客端联机判断已删除，由 WorldSimulationScope 整体关闭本组件。
    // 原有的 BrainTreeSpawnDirector 继续独立 Update 管理 5 分钟后的树后脑怪定时生成（同在模拟作用域内）。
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

        // 2.0.3：模拟作用域被关闭（房客副本世界）时收尾当前局状态；重新启用后由 Update 从干净状态开始
        private void OnDisable()
        {
            if (_treeSystem == null || _bossDirector == null || _shubSystem == null || BrainDirector == null)
            {
                return;
            }
            StopRun();
        }

        private void Update()
        {
            try
            {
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
    }
}
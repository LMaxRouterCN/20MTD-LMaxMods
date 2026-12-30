using System;
using System.Collections.Generic;
using System.Reflection;
using flanne;
using flanne.Player;
using UnityEngine;

namespace LMaxMonstersAndSpawning
{
    // 森林·无尽特殊 Boss / 击杀里程碑导演：
    //   - 死神：累计击杀 5000 个敌方单位（含小怪、精英、召唤物、行走的树、Boss、罗戈格；不含静止树）刷 1 只；
    //           登场直接对玩家造成 1–2 点伤害（可被信仰守护的一次保护挡掉）。
    //   - 犹格：开局随机 10–20 分钟首次出现，每次出现后立刻重新独立随机；每次登场携带 5 只巨型自爆虫从同侧出现。
    //   - 哈斯塔：27:00 首次出现；之后每升到 10 的倍数出现 1 次并重置 27 分钟计时；
    //           27 分钟到点事件会清空所有非 Boss 敌人并把场上除罗戈格外的 Boss 全部变成哈斯塔（继承当前血量比例）；
    //           事件后计时暂停，直到场上没有任何哈斯塔（含之后升级刷出的）才从 0 重新计 27 分钟。
    // 所有数值来自 SpawningSettings（BepInEx 配置自播种）。
    public sealed class EndlessBossDirector : MonoBehaviour
    {
        private bool _activeRun;
        private BossSpawner _bossSpawner;
        private HordeSpawner _hordeSpawner;

        private float _yogNextTime;
        private bool _hasturUnlocked;
        private float _nextHasturTime = -1f;
        private bool _waitingHasturClear;
        private int _lastPlayerLevel = 1;

        private int _killCount;
        private int _reaperSpawnedCount;

        private float _nextHasturCountScanTime;
        private int _cachedHasturCount;
        private bool _loggedReaper;
        private bool _loggedYog;
        private bool _loggedHastur;
        private bool _loggedKillFirst;

        private static PropertyInfo _healthHpProperty;
        private static MethodInfo _playerTakeDamageMethod;

        private void OnEnable()
        {
            try
            {
                // 监听任意 Health 死亡事件；用 _activeRun 过滤掉主菜单 / 换局 / 非无尽场景
                this.AddObserver(OnHealthDeath, Health.DeathEvent);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMax的怪物和出怪] 注册死亡监听失败: " + e.Message);
            }
        }

        private void OnDisable()
        {
            try
            {
                this.RemoveObserver(OnHealthDeath, Health.DeathEvent);
            }
            catch (Exception)
            {
                // 忽略销毁阶段的移除异常
            }
        }

        internal void ResetRun(float now)
        {
            _activeRun = true;
            _bossSpawner = UnityEngine.Object.FindObjectOfType<BossSpawner>();
            _hordeSpawner = UnityEngine.Object.FindObjectOfType<HordeSpawner>();

            _yogNextTime = now + RollYogInterval();
            _hasturUnlocked = false;
            _nextHasturTime = -1f;
            _waitingHasturClear = false;
            _lastPlayerLevel = ReadPlayerLevel();
            _killCount = 0;
            _reaperSpawnedCount = 0;
            _nextHasturCountScanTime = 0f;
            _cachedHasturCount = 0;
        }

        internal void StopRun()
        {
            _activeRun = false;
            _bossSpawner = null;
            _hordeSpawner = null;
            _nextHasturTime = -1f;
            _waitingHasturClear = false;
            _cachedHasturCount = 0;
        }

        private void OnHealthDeath(object sender, object args)
        {
            if (!_activeRun)
            {
                return;
            }
            try
            {
                Health health = sender as Health;
                if (health == null)
                {
                    return;
                }
                string tag = health.gameObject.tag;
                // 只统计真正敌方单位：Enemy（小怪/精英/召唤物/行走的树）与 EnemyChampion（Boss/罗戈格/哈斯塔）；
                // 静止树是 EnemyPassive，不计入。
                if (tag == "Enemy" || tag == "EnemyChampion")
                {
                    _killCount++;
                    if (!_loggedKillFirst && _killCount == 1)
                    {
                        _loggedKillFirst = true;
                        Debug.Log("[LMax的怪物和出怪] 击杀计数开始工作（首个计数目标=" + health.gameObject.name + "，tag=" + tag + "）");
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMax的怪物和出怪] 击杀计数回调失败: " + e.Message);
            }
        }

        internal void Tick(float now, PlayerController player)
        {
            if (!_activeRun || player == null)
            {
                return;
            }
            try
            {
                if (player.playerHealth != null && player.playerHealth.hp <= 0)
                {
                    return; // 玩家已死，不再安排新事件
                }
                if (_bossSpawner == null)
                {
                    _bossSpawner = UnityEngine.Object.FindObjectOfType<BossSpawner>();
                }
                if (_hordeSpawner == null)
                {
                    _hordeSpawner = UnityEngine.Object.FindObjectOfType<HordeSpawner>();
                }

                TickYog(now, player);
                TickReaper(now, player);
                TickHastur(now, player);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMax的怪物和出怪] EndlessBossDirector.Tick 失败: " + e);
            }
        }

        // ---------- 犹格 ----------

        private float RollYogInterval()
        {
            float min = Mathf.Max(0f, SpawningSettings.YogIntervalMinSeconds);
            float max = Mathf.Max(min, SpawningSettings.YogIntervalMaxSeconds);
            return max > min ? UnityEngine.Random.Range(min, max) : min;
        }

        private void TickYog(float now, PlayerController player)
        {
            if (_yogNextTime <= 0f)
            {
                _yogNextTime = now + RollYogInterval();
                return;
            }
            if (now < _yogNextTime)
            {
                return;
            }

            bool spawned = SpawnYog(now, player);
            // 每刷完一只立刻重新独立随机 10–20 分钟；模板未就绪时由 SpawnYog 自己安排短重试
            if (spawned)
            {
                _yogNextTime = now + RollYogInterval();
            }
        }

        private bool SpawnYog(float now, PlayerController player)
        {
            Vector3 spawnPos = player.transform.position + new Vector3(16f, 0f, 0f); // 原版 PF_Yog 源位置 (16,0,0)
            GameObject template = EndlessForestCatalog.GetTemplate("PF_Yog");
            if (template == null)
            {
                EndlessForestCatalog.TryAcquireCore();
                template = EndlessForestCatalog.GetTemplate("PF_Yog");
            }
            if (template == null)
            {
                EndlessForestCatalog.WarnMissingOnce("PF_Yog");
                _yogNextTime = now + 1f; // 模板未就绪，1 秒后重试
                return false;
            }

            int baseHP = EndlessForestCatalog.GetBossBaseHP("PF_Yog");
            if (SpawnConfiguredBoss(template, "PF_Yog", spawnPos, baseHP, 1f) == null)
            {
                _yogNextTime = now + 1f;
                return false;
            }

            // 携带 5 只巨型自爆虫，从与犹格相同的一侧（玩家右侧）簇拥出现
            SpawnYogEscorts(spawnPos);

            if (!_loggedYog)
            {
                _loggedYog = true;
                Debug.Log("[LMax的怪物和出怪] 犹格首次登场，时间=" + now.ToString("0.0") + "s，随从巨型自爆虫="
                    + SpawningSettings.YogEscortCount);
            }
            return true;
        }

        private void SpawnYogEscorts(Vector3 center)
        {
            int count = Mathf.Max(0, SpawningSettings.YogEscortCount);
            if (count <= 0)
            {
                return;
            }
            GameObject template = EndlessForestCatalog.GetTemplate("BigBoomer");
            ObjectPooler pooler = ObjectPooler.SharedInstance;
            if (template == null || pooler == null)
            {
                EndlessForestCatalog.WarnMissingOnce("BigBoomer");
                return;
            }
            pooler.AddObject("BigBoomer", template, Mathf.Max(2, count + 1), true);

            HordeSpawner horde = _hordeSpawner;
            int baseHP = EndlessForestCatalog.GetBigBoomerHP(); // 原版无尽循环的 BigBoomer HP=20000
            int maxHP = Mathf.Max(1, Mathf.RoundToInt(baseHP * (horde != null ? horde.healthMultiplier : 1f)));
            int damage = horde != null ? horde.enemyDamage : 1;
            float speedMul = horde != null ? horde.speedMultiplier : 1f;
            float accelMul = horde != null ? horde.speedMultiplier : 1f;

            for (int i = 0; i < count; i++)
            {
                GameObject go = pooler.GetPooledObject("BigBoomer");
                if (go == null)
                {
                    break;
                }
                float vertical = count > 1 ? Mathf.Lerp(-1.4f, 1.4f, (float)i / (count - 1)) : 0f;
                Vector3 pos = center + new Vector3(UnityEngine.Random.Range(-0.5f, 0.5f), vertical, 0f);
                ConfigureHordeEnemy(go, template, pos, maxHP, damage, speedMul, accelMul);
            }
        }

        // ---------- 死神 ----------

        private void TickReaper(float now, PlayerController player)
        {
            int interval = Mathf.Max(1, SpawningSettings.ReaperKillInterval);
            if (_killCount <= 0)
            {
                return;
            }
            int due = _killCount / interval;
            if (_reaperSpawnedCount < due)
            {
                // 每帧最多补刷 1 只：如果一次清场跨过多个 5000 阈值，就会连续多帧快速刷出多只（设计允许连刷）
                if (SpawnReaper(now, player))
                {
                    _reaperSpawnedCount++;
                }
            }
        }

        private bool SpawnReaper(float now, PlayerController player)
        {
            Vector3 spawnPos = player.transform.position + new Vector3(0f, 10f, 0f); // 原版 PF_Reaper 源位置 (0,10,0)
            GameObject template = EndlessForestCatalog.GetTemplate("PF_Reaper");
            if (template == null)
            {
                EndlessForestCatalog.TryAcquireCore();
                template = EndlessForestCatalog.GetTemplate("PF_Reaper");
            }
            if (template == null)
            {
                EndlessForestCatalog.WarnMissingOnce("PF_Reaper");
                return false; // 模板未就绪：不增加已刷计数，下一帧再试
            }

            int baseHP = EndlessForestCatalog.GetBossBaseHP("PF_Reaper");
            GameObject go = SpawnConfiguredBoss(template, "PF_Reaper", spawnPos, baseHP, 1f);
            if (go == null)
            {
                return false;
            }
            ApplyReaperEntryDamage(player);
            if (!_loggedReaper)
            {
                _loggedReaper = true;
                Debug.Log("[LMax的怪物和出怪] 死神首次登场，累计击杀=" + _killCount + "，时间=" + now.ToString("0.0") + "s");
            }
            return true;
        }

        // 死神登场直接对玩家造成 1–2 点伤害：先看无敌，再消耗「信仰守护」（isProtected 一次挡掉），
        // 最后按原版 PlayerHealth.TakeDamage 的扣血逻辑（先扣护盾 SHP 再扣 HP）执行，不经过闪避骰。
        private void ApplyReaperEntryDamage(PlayerController player)
        {
            PlayerHealth ph = player != null ? player.playerHealth : null;
            if (ph == null || ph.hp <= 0)
            {
                return;
            }
            if (ph.isInvincible != null && ph.isInvincible.value)
            {
                return;
            }
            if (ph.isProtected)
            {
                ph.isProtected = false;
                if (ph.onDamagePrevented != null)
                {
                    ph.onDamagePrevented.Invoke();
                }
                return;
            }
            int damage = UnityEngine.Random.Range(1, 3); // 1 或 2
            if (_playerTakeDamageMethod == null)
            {
                _playerTakeDamageMethod = typeof(PlayerHealth).GetMethod(
                    "TakeDamage",
                    BindingFlags.Instance | BindingFlags.NonPublic,
                    null,
                    new[] { typeof(int) },
                    null);
            }
            if (_playerTakeDamageMethod != null)
            {
                _playerTakeDamageMethod.Invoke(ph, new object[] { damage });
            }
            else
            {
                Debug.LogWarning("[LMax的怪物和出怪] 未找到 PlayerHealth.TakeDamage(int)，死神登场伤害未能生效");
            }
        }

        // ---------- 哈斯塔 ----------

        private void TickHastur(float now, PlayerController player)
        {
            int level = ReadPlayerLevel();

            if (!_hasturUnlocked)
            {
                if (now >= SpawningSettings.HasturFirstSpawnSeconds)
                {
                    SpawnTimedHastur(now, player, true);
                    _hasturUnlocked = true;
                    _lastPlayerLevel = level; // 不追溯 27 分钟前已经达到的等级
                    _waitingHasturClear = true;
                    _nextHasturTime = -1f;
                }
                return;
            }

            // 每升到 10 的倍数（从首次哈斯塔之后开始监听）刷 1 只并重置 27 分钟计时
            if (level > _lastPlayerLevel)
            {
                int step = Mathf.Max(1, SpawningSettings.HasturLevelStep);
                int firstMultiple = (Mathf.FloorToInt((float)_lastPlayerLevel / step) + 1) * step;
                int oldLevel = _lastPlayerLevel;
                _lastPlayerLevel = level;
                for (int lv = firstMultiple; lv <= level; lv += step)
                {
                    if (lv <= oldLevel)
                    {
                        continue;
                    }
                    SpawnLevelHastur(now, player);
                    // 升级触发的哈斯塔会重置 27 分钟计时（并且解除「等全体哈斯塔死光才计时」的暂停态）
                    _nextHasturTime = now + SpawningSettings.HasturTimerSeconds;
                    _waitingHasturClear = false;
                }
            }

            if (_waitingHasturClear)
            {
                RefreshHasturCount();
                if (_cachedHasturCount <= 0)
                {
                    _waitingHasturClear = false;
                    _nextHasturTime = now + SpawningSettings.HasturTimerSeconds;
                    Debug.Log("[LMax的怪物和出怪] 场上哈斯塔已全部死亡，27 分钟计时重新开始");
                }
                return;
            }

            if (_nextHasturTime > 0f && now >= _nextHasturTime)
            {
                SpawnTimedHastur(now, player, true);
                _waitingHasturClear = true;
                _nextHasturTime = -1f;
            }
        }

        private void SpawnTimedHastur(float now, PlayerController player, bool convertChampions)
        {
            // 1) 清空所有非 Boss 敌人（含召唤物、脑怪、行走的树；静止树是 EnemyPassive，不在此列）
            ClearSmallEnemies();

            // 2) 把当时场上除罗戈格 / 已有哈斯塔外的 Boss 单位全部变成哈斯塔，并继承原血量百分比
            int converted = 0;
            if (convertChampions)
            {
                GameObject[] champions = FindActiveChampions();
                for (int i = 0; i < champions.Length; i++)
                {
                    GameObject old = champions[i];
                    if (old == null || !old.activeInHierarchy)
                    {
                        continue;
                    }
                    string oldName = old.name;
                    if (oldName.StartsWith("Rhogog", StringComparison.Ordinal))
                    {
                        continue; // 罗戈格不转换
                    }
                    if (oldName.StartsWith("PF_HasturBoss", StringComparison.Ordinal))
                    {
                        continue; // 已经是哈斯塔
                    }
                    Health oldHealth = old.GetComponent<Health>();
                    if (oldHealth == null || oldHealth.HP <= 0)
                    {
                        continue;
                    }
                    float ratio = oldHealth.maxHP > 0 ? (float)oldHealth.HP / oldHealth.maxHP : 1f;
                    Vector3 oldPos = old.transform.position;

                    // 静默停用旧 Boss，不触发 onDeath / 击杀计数
                    old.SetActive(false);

                    GameObject hasturTemplate = EndlessForestCatalog.GetTemplate("PF_HasturBoss");
                    if (hasturTemplate == null)
                    {
                        EndlessForestCatalog.TryAcquireCore();
                        hasturTemplate = EndlessForestCatalog.GetTemplate("PF_HasturBoss");
                    }
                    if (hasturTemplate != null)
                    {
                        int baseHP = EndlessForestCatalog.GetBossBaseHP("PF_HasturBoss");
                        if (SpawnConfiguredBoss(hasturTemplate, "PF_HasturBoss", oldPos, baseHP, Mathf.Clamp01(ratio)) != null)
                        {
                            converted++;
                        }
                    }
                }
            }

            // 3) 固定刷出的那一只哈斯塔：原版源位置 (0,10,0)
            Vector3 fixedPos = player.transform.position + new Vector3(0f, 10f, 0f);
            GameObject fixedTemplate = EndlessForestCatalog.GetTemplate("PF_HasturBoss");
            if (fixedTemplate == null)
            {
                EndlessForestCatalog.TryAcquireCore();
                fixedTemplate = EndlessForestCatalog.GetTemplate("PF_HasturBoss");
            }
            if (fixedTemplate != null)
            {
                int baseHP = EndlessForestCatalog.GetBossBaseHP("PF_HasturBoss");
                SpawnConfiguredBoss(fixedTemplate, "PF_HasturBoss", fixedPos, baseHP, 1f);
            }
            else
            {
                EndlessForestCatalog.WarnMissingOnce("PF_HasturBoss");
            }

            _nextHasturCountScanTime = 0f;
            if (!_loggedHastur)
            {
                _loggedHastur = true;
                Debug.Log("[LMax的怪物和出怪] 哈斯塔首次（27:00）登场，时间=" + now.ToString("0.0")
                    + "s，转换 Boss 数=" + converted);
            }
            else
            {
                Debug.Log("[LMax的怪物和出怪] 哈斯塔定时登场，时间=" + now.ToString("0.0") + "s，转换 Boss 数=" + converted);
            }
        }

        private void SpawnLevelHastur(float now, PlayerController player)
        {
            // 升级触发的哈斯塔也清空小怪，但不做 Boss 转换
            ClearSmallEnemies();
            GameObject template = EndlessForestCatalog.GetTemplate("PF_HasturBoss");
            if (template == null)
            {
                EndlessForestCatalog.TryAcquireCore();
                template = EndlessForestCatalog.GetTemplate("PF_HasturBoss");
            }
            if (template != null)
            {
                int baseHP = EndlessForestCatalog.GetBossBaseHP("PF_HasturBoss");
                SpawnConfiguredBoss(template, "PF_HasturBoss", player.transform.position + new Vector3(0f, 10f, 0f), baseHP, 1f);
            }
            else
            {
                EndlessForestCatalog.WarnMissingOnce("PF_HasturBoss");
            }
            _nextHasturCountScanTime = 0f;
            Debug.Log("[LMax的怪物和出怪] 升级触发哈斯塔登场（等级=" + ReadPlayerLevel() + "），时间=" + now.ToString("0.0") + "s");
        }

        // 清空所有非 Boss 敌人：先按 Enemy 标签清，再兜底扫描钻树动画期间临时 Untagged 的脑怪（不误伤其他未打标签对象）
        private void ClearSmallEnemies()
        {
            HashSet<int> killed = new HashSet<int>();
            GameObject[] tagged = GameObject.FindGameObjectsWithTag("Enemy");
            for (int i = 0; i < tagged.Length; i++)
            {
                GameObject go = tagged[i];
                if (go == null)
                {
                    continue;
                }
                Health h = go.GetComponent<Health>();
                if (h != null && h.HP > 0 && killed.Add(go.GetInstanceID()))
                {
                    h.AutoKill();
                }
            }

            AIComponent[] allAi = UnityEngine.Object.FindObjectsOfType<AIComponent>();
            for (int i = 0; i < allAi.Length; i++)
            {
                AIComponent ai = allAi[i];
                if (ai == null)
                {
                    continue;
                }
                GameObject go = ai.gameObject;
                if (go == null || !go.activeInHierarchy)
                {
                    continue;
                }
                string tag = go.tag;
                if (tag == "EnemyChampion" || tag == "EnemyPassive")
                {
                    continue;
                }
                // 只补杀「正在钻树、标签临时 Untagged」的脑怪；其他对象若属于敌人应已有 Enemy 标签并在上面清掉
                if (tag != "Enemy" && !go.name.StartsWith("BrainMonster", StringComparison.Ordinal))
                {
                    continue;
                }
                Health h = go.GetComponent<Health>();
                if (h != null && h.HP > 0 && killed.Add(go.GetInstanceID()))
                {
                    h.AutoKill();
                }
            }
        }

        private GameObject[] FindActiveChampions()
        {
            try
            {
                return GameObject.FindGameObjectsWithTag("EnemyChampion");
            }
            catch (Exception)
            {
                return new GameObject[0];
            }
        }

        private void RefreshHasturCount()
        {
            if (Time.unscaledTime < _nextHasturCountScanTime)
            {
                return;
            }
            _nextHasturCountScanTime = Time.unscaledTime + 0.2f;
            GameObject[] champions = FindActiveChampions();
            int count = 0;
            for (int i = 0; i < champions.Length; i++)
            {
                GameObject go = champions[i];
                if (go != null && go.activeInHierarchy && go.name.StartsWith("PF_HasturBoss", StringComparison.Ordinal))
                {
                    Health h = go.GetComponent<Health>();
                    if (h != null && h.HP > 0)
                    {
                        count++;
                    }
                }
            }
            _cachedHasturCount = count;
        }

        // ---------- 通用生成 / 配置 ----------

        // 按 Boss 源代码表规格生成：HP = 源 BossSpawn.maxHP × 当前 BossSpawner.healthMultiplier，
        // 伤害 = BossSpawner.enemyDamage，specialCooldown = 模板基础值 / BossSpawner.cooldownRate。
        // healthFraction < 1 时用于「继承原 Boss 当前血量百分比」的哈斯塔转换。
        private GameObject SpawnConfiguredBoss(GameObject template, string prefabName, Vector3 pos, int baseHP, float healthFraction)
        {
            ObjectPooler pooler = ObjectPooler.SharedInstance;
            if (template == null || pooler == null)
            {
                return null;
            }
            pooler.AddObject(prefabName, template, 2, true);
            GameObject go = pooler.GetPooledObject(prefabName);
            if (go == null)
            {
                return null;
            }

            BossSpawner boss = _bossSpawner;
            float hpMul = boss != null && boss.healthMultiplier > 0f ? boss.healthMultiplier : 1f;
            int targetMaxHP = Mathf.Max(1, Mathf.FloorToInt(baseHP * hpMul));
            int damage = boss != null ? boss.enemyDamage : 1;
            float cooldownRate = boss != null && boss.cooldownRate > 0f ? boss.cooldownRate : 1f;
            float baseCooldown = EndlessForestCatalog.GetBaseSpecialCooldown(prefabName);

            go.SetActive(false);
            go.transform.position = pos;
            go.transform.rotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;

            Health health = go.GetComponent<Health>();
            if (health != null)
            {
                health.maxHP = targetMaxHP;
            }
            AIComponent ai = go.GetComponent<AIComponent>();
            if (ai != null)
            {
                ai.frozen = false;
                ai.damageToPlayer = damage;
                ai.specialCooldown = baseCooldown / cooldownRate;
            }
            MoveComponent2D move = go.GetComponent<MoveComponent2D>();
            if (move != null)
            {
                move.vector = Vector2.zero;
            }
            Rigidbody2D rb = go.GetComponent<Rigidbody2D>();
            if (rb != null)
            {
                rb.position = pos;
                rb.velocity = Vector2.zero;
                rb.angularVelocity = 0f;
            }

            go.SetActive(true);

            // 激活后再写一次，防止池对象首次激活时原版 Awake/OnEnable 覆盖了伤害或冷却
            health = go.GetComponent<Health>();
            if (health != null)
            {
                health.maxHP = targetMaxHP;
            }
            ai = go.GetComponent<AIComponent>();
            if (ai != null)
            {
                ai.frozen = false;
                ai.damageToPlayer = damage;
                ai.specialCooldown = baseCooldown / cooldownRate;
            }
            move = go.GetComponent<MoveComponent2D>();
            if (move != null)
            {
                move.vector = Vector2.zero;
            }
            if (rb != null)
            {
                rb.velocity = Vector2.zero;
                rb.angularVelocity = 0f;
            }

            if (health != null && healthFraction < 0.999f)
            {
                SetHealthFraction(health, healthFraction);
            }
            return go;
        }

        private static void SetHealthFraction(Health health, float fraction)
        {
            if (health == null || health.maxHP <= 0)
            {
                return;
            }
            int target = Mathf.Clamp(Mathf.RoundToInt(health.maxHP * Mathf.Clamp01(fraction)), 1, health.maxHP);
            if (_healthHpProperty == null)
            {
                _healthHpProperty = typeof(Health).GetProperty(
                    "HP",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            }
            if (_healthHpProperty != null && _healthHpProperty.CanWrite)
            {
                _healthHpProperty.SetValue(health, target, null);
                if (health.onHealthChange != null)
                {
                    health.onHealthChange.Invoke(target);
                }
            }
        }

        private static void ConfigureHordeEnemy(GameObject go, GameObject template, Vector3 pos, int maxHP, int damage, float speedMul, float accelMul)
        {
            go.SetActive(false);
            go.transform.position = pos;
            go.transform.rotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;

            Health health = go.GetComponent<Health>();
            if (health != null)
            {
                health.maxHP = maxHP;
            }
            AIComponent ai = go.GetComponent<AIComponent>();
            if (ai != null)
            {
                ai.frozen = false;
                ai.damageToPlayer = damage;
                ai.maxMoveSpeed = ai.baseMaxMoveSpeed * speedMul;
                ai.acceleration = ai.baseAcceleration * accelMul;
            }
            MoveComponent2D move = go.GetComponent<MoveComponent2D>();
            if (move != null)
            {
                move.vector = Vector2.zero;
            }
            Rigidbody2D rb = go.GetComponent<Rigidbody2D>();
            if (rb != null)
            {
                rb.position = pos;
                rb.velocity = Vector2.zero;
                rb.angularVelocity = 0f;
            }

            go.SetActive(true);

            // 激活后再写一次，防止首次激活时 Awake 把速度重置为 prefab 基础值
            health = go.GetComponent<Health>();
            if (health != null)
            {
                health.maxHP = maxHP;
            }
            ai = go.GetComponent<AIComponent>();
            if (ai != null)
            {
                ai.frozen = false;
                ai.damageToPlayer = damage;
                ai.maxMoveSpeed = ai.baseMaxMoveSpeed * speedMul;
                ai.acceleration = ai.baseAcceleration * accelMul;
            }
            move = go.GetComponent<MoveComponent2D>();
            if (move != null)
            {
                move.vector = Vector2.zero;
            }
            if (rb != null)
            {
                rb.velocity = Vector2.zero;
                rb.angularVelocity = 0f;
            }
        }

        private int ReadPlayerLevel()
        {
            PlayerController player = PlayerController.Instance;
            if (player == null)
            {
                return _lastPlayerLevel;
            }
            PlayerXP xp = player.GetComponentInChildren<PlayerXP>(true);
            return xp != null ? xp.level : _lastPlayerLevel;
        }
    }
}
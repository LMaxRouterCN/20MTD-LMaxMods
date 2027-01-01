using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Logging;
using flanne;
using flanne.Core;
using flanne.PowerupSystem;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace LMaxOptimizationsAndFixes
{
    /// <summary>
    /// 性能补丁专用日志：走 BepInEx 日志源，默认配置下也会写进 LogOutput.log（Unity 的 Debug.Log 默认不进磁盘日志）。
    /// </summary>
    internal static class PerfLog
    {
        private static readonly ManualLogSource s_log = BepInEx.Logging.Logger.CreateLogSource("LMax Optimizations and Fixes");

        public static void Info(string message) => s_log.LogInfo(message);
        public static void Warn(string message) => s_log.LogWarning(message);
        public static void Error(string message) => s_log.LogError(message);
    }

    /// <summary>
    /// 性能优化补丁集（1.2.0）：
    ///   1. EnemyFinder / AIController：不再每帧复制 AI 列表，不再用 FindGameObjectsWithTag 扫描全场；
    ///      AIController 的群聚邻居物理查询按固定帧错峰刷新，跳过 ignoreFlock / 非 Enemy 层的无效查询。
    ///   2. SoundEffectSO.Play：用常驻 AudioSource 池替代每声 new GameObject + Destroy，并用时间轮询替代
    ///      每次播放 new Task.Delay 的 async 状态机；保留原版每个音效最多同时 10 声的限制。
    ///   3. Health.TakeDamage / IntExtensions.NotifyModifiers / FloatExtensions.NotifyModifiers：
    ///      预缓存伤害通知名与击杀通知名，通知修改器列表复用缓冲，无监听者时直接跳过，避免每次伤害分配字符串和 List。
    ///   4. ObjectPooler.GetPooledObject：一次取出列表与游标，减少重复字典查找，并修复原版漏检当前游标槽位的问题。
    ///   5. MoveSystem2D / MoveComponent2D：活跃注册表——OnDisable 时移出、OnEnable 时登记，不再每帧遍历所有失活池对象。
    ///   6. 零散 GC：PersistentHarmBasedOnGunDamage / SporeFlower / BurnOnWalk / ThunderGenerator / DamagePopupSpawner /
    ///      PlayerController.UpdateAnimation 的临时集合、数组、字符串和动画哈希。
    ///   7. 屏幕外敌人 Animator 剔除：AIComponent.Start 后把敌人 Animator 的 cullingMode 设为 CullCompletely，
    ///      屏幕外不再求值动画状态机与变换，回到屏幕内自动恢复；由配置项 EnemyAnimatorOffscreenCulling 控制。
    ///   8. 高速弹体扫掠防穿透（1.5.0，SweptMotionSystem.cs）：MoveSystem2D 在 MovePosition 前对非 AI 实心移动体做
    ///      Rigidbody2D.Cast 形状扫掠并把目标夹到最早接触点，修复高弹速/擦边时离散步进跳过 OnCollisionEnter2D 的原版缺陷；
    ///      由配置项 ProjectileSweptCollision / ProjectileSweepSkin 控制。
    ///
    /// 除第 8 项是修复原版漏判碰撞的缺陷外，其余改动都只优化执行路径与内存分配，结算公式和玩法数值保持原版；可调参数均由 BepInEx 配置自播种。
    /// </summary>
    internal static class PerformancePatches
    {
        public static void Install(Harmony harmony)
        {
            try
            {
                EnemyAndAIPatches.Apply(harmony);
            }
            catch (Exception e)
            {
                PerfLog.Error("[LMaxOptimizationsAndFixes][Perf] 敌人与 AI 优化补丁安装失败: " + e);
            }

            try
            {
                SoundEffectPatches.Apply(harmony);
            }
            catch (Exception e)
            {
                PerfLog.Error("[LMaxOptimizationsAndFixes][Perf] 音效播放优化补丁安装失败: " + e);
            }

            try
            {
                DamageNotificationPatches.Apply(harmony);
            }
            catch (Exception e)
            {
                PerfLog.Error("[LMaxOptimizationsAndFixes][Perf] 伤害通知优化补丁安装失败: " + e);
            }

            try
            {
                ObjectPoolPatches.Apply(harmony);
            }
            catch (Exception e)
            {
                PerfLog.Error("[LMaxOptimizationsAndFixes][Perf] 对象池优化补丁安装失败: " + e);
            }

            try
            {
                MoveSystemPatches.Apply(harmony);
            }
            catch (Exception e)
            {
                PerfLog.Error("[LMaxOptimizationsAndFixes][Perf] 移动系统活跃注册表补丁安装失败: " + e);
            }

            try
            {
                MiscGcPatches.Apply(harmony);
            }
            catch (Exception e)
            {
                PerfLog.Error("[LMaxOptimizationsAndFixes][Perf] 零散 GC 优化补丁安装失败: " + e);
            }

            try
            {
                AnimatorCullingPatches.Apply(harmony);
            }
            catch (Exception e)
            {
                PerfLog.Error("[LMaxOptimizationsAndFixes][Perf] 屏幕外敌人 Animator 剔除补丁安装失败: " + e);
            }

            try
            {
                SweptMotionPatches.Apply(harmony);
            }
            catch (Exception e)
            {
                PerfLog.Error("[LMaxOptimizationsAndFixes][Sweep] 高速弹体扫掠防穿透补丁安装失败: " + e);
            }
        }
    }

    // ============================================================================================
    // 7. 屏幕外敌人 Animator 剔除
    // ============================================================================================
    internal static class AnimatorCullingPatches
    {
        public static void Apply(Harmony harmony)
        {
            // AIComponent.Start 是每个敌人第一次注册进 AI 表时执行一次；池化复用不会再执行 Start，
            // cullingMode 会一直保留，因此只需在这里设置一次，不用每帧遍历敌人。
            MethodInfo start = AccessTools.Method(typeof(AIComponent), "Start", Type.EmptyTypes);
            if (start == null)
            {
                PerfLog.Warn("[LMaxOptimizationsAndFixes][Perf] 找不到 AIComponent.Start，屏幕外 Animator 剔除未启用");
                return;
            }
            harmony.Patch(start, postfix: new HarmonyMethod(typeof(AnimatorCullingPatches), nameof(AIComponentStartPostfix)));
        }

        private static void AIComponentStartPostfix(AIComponent __instance)
        {
            if (!OptimizationsAndFixesPlugin.PerfEnemyAnimatorOffscreenCulling || __instance == null)
            {
                return;
            }
            Animator animator = __instance.animator;
            if (animator == null)
            {
                animator = __instance.GetComponentInChildren<Animator>();
            }
            if (animator == null)
            {
                return;
            }
            // CullCompletely：相机看不见时 Unity 完全跳过这个 Animator 的状态机与变换求值，
            // 回到视野后自动恢复；不改移动、血量、冷却等任何脚本逻辑。
            if (animator.cullingMode != AnimatorCullingMode.CullCompletely)
            {
                animator.cullingMode = AnimatorCullingMode.CullCompletely;
            }
        }
    }

    // ============================================================================================
    // 可复用物理查询缓冲池：主线程同步调用，Rent/Return 避免每次 OverlapCircle 都 new 数组
    // ============================================================================================
    internal static class ColliderBufferPool
    {
        private static readonly Dictionary<int, Stack<Collider2D[]>> s_pools = new Dictionary<int, Stack<Collider2D[]>>();

        public static Collider2D[] Rent(int size)
        {
            if (size < 1)
            {
                size = 1;
            }
            if (!s_pools.TryGetValue(size, out Stack<Collider2D[]> stack))
            {
                stack = new Stack<Collider2D[]>(4);
                s_pools[size] = stack;
            }
            return stack.Count > 0 ? stack.Pop() : new Collider2D[size];
        }

        public static void Return(Collider2D[] buffer)
        {
            if (buffer == null)
            {
                return;
            }
            int size = buffer.Length;
            if (!s_pools.TryGetValue(size, out Stack<Collider2D[]> stack))
            {
                stack = new Stack<Collider2D[]>(4);
                s_pools[size] = stack;
            }
            if (stack.Count < 16)
            {
                stack.Push(buffer);
            }
        }
    }

    // ============================================================================================
    // 1. EnemyFinder / AIController / ThunderOverTime
    // ============================================================================================
    internal static class EnemyAndAIPatches
    {
        // AIController.aiComponents 是 private static List<AIComponent>；用 Harmony 字段委托直接读写字段引用
        private static readonly FieldInfo s_aiComponentsField = AccessTools.Field(typeof(AIController), "aiComponents");
        private static readonly AccessTools.FieldRef<List<AIComponent>> s_getAIComponents =
            AccessTools.StaticFieldRefAccess<List<AIComponent>>(s_aiComponentsField);

        // 群聚邻居缓存：key 为敌人 AIComponent，value 为上一次物理查询得到的最近邻居（可能为 null）。
        // 仅在 AIController 实例重建（AIController.Awake）时清空，避免跨场景残留。
        private static readonly Dictionary<AIComponent, Transform> s_flockCache = new Dictionary<AIComponent, Transform>(256);
        private static int s_fixedTick;

        // AIComponent 的 ignoreFlock 是 public 字段（见反编译），但为了不依赖字段具体可见性，仍用字段委托缓存
        private static readonly AccessTools.FieldRef<AIComponent, bool> s_getIgnoreFlock =
            AccessTools.FieldRefAccess<AIComponent, bool>("ignoreFlock");

        public static void Apply(Harmony harmony)
        {
            Patch(harmony, typeof(EnemyFinder), "GetClosestEnemy", new[] { typeof(Vector2), typeof(AIComponent) },
                prefix: nameof(GetClosestEnemyPrefix));
            Patch(harmony, typeof(EnemyFinder), "GetRandomEnemy", new[] { typeof(Vector2), typeof(Vector2) },
                prefix: nameof(GetRandomEnemyPrefix));

            // AIController：每次 FixedUpdate 先递增自己的固定帧计数，再给 GetClosestAI 挂错峰缓存前缀
            Patch(harmony, typeof(AIController), "FixedUpdate", Type.EmptyTypes,
                prefix: nameof(AIControllerFixedUpdatePrefix));
            Patch(harmony, typeof(AIController), "Awake", Type.EmptyTypes,
                postfix: nameof(AIControllerAwakePostfix));
            Patch(harmony, typeof(AIController), "GetClosestAI", new[] { typeof(AIComponent) },
                prefix: nameof(GetClosestAIPrefix), postfix: nameof(GetClosestAIPostfix));

            // ThunderOverTime.GetNewTarget 原来每次雷击都 FindGameObjectsWithTag + new List + new GameObject[]；
            // 改为遍历 AIController 注册表，并修正原版最后却从未过滤数组 random 取值的问题。
            Patch(harmony, typeof(ThunderOverTime), "GetNewTarget", Type.EmptyTypes,
                prefix: nameof(ThunderOverTimeGetNewTargetPrefix));
        }

        private static void Patch(Harmony harmony, Type type, string methodName, Type[] args,
            string prefix = null, string postfix = null)
        {
            MethodInfo method = AccessTools.Method(type, methodName, args);
            if (method == null)
            {
                PerfLog.Warn("[LMaxOptimizationsAndFixes][Perf] 找不到 " + type.Name + "." + methodName + "，跳过该优化");
                return;
            }
            harmony.Patch(method,
                prefix: prefix == null ? null : new HarmonyMethod(AccessTools.Method(typeof(EnemyAndAIPatches), prefix)),
                postfix: postfix == null ? null : new HarmonyMethod(AccessTools.Method(typeof(EnemyAndAIPatches), postfix)));
        }

        // ---- EnemyFinder.GetClosestEnemy(Vector2 center, AIComponent exclude) ----
        private static bool GetClosestEnemyPrefix(Vector2 center, AIComponent exclude, ref GameObject __result)
        {
            List<AIComponent> list = s_getAIComponents();
            if (list == null)
            {
                __result = null;
                return false;
            }

            GameObject result = null;
            float bestSqr = float.PositiveInfinity;
            for (int i = 0; i < list.Count; i++)
            {
                AIComponent ai = list[i];
                if (ai == null || ai == exclude)
                {
                    continue;
                }
                GameObject go = ai.gameObject;
                if (!go.activeInHierarchy)
                {
                    continue;
                }
                Vector3 p = ai.transform.position;
                float dx = center.x - p.x;
                float dy = center.y - p.y;
                float sqr = dx * dx + dy * dy;
                if (sqr < bestSqr)
                {
                    bestSqr = sqr;
                    result = go;
                }
            }
            __result = result;
            return false;
        }

        // ---- EnemyFinder.GetRandomEnemy(Vector2 center, Vector2 range) ----
        // 原版：FindGameObjectsWithTag("Enemy") + FindGameObjectsWithTag("EnemyChampion") 各 new 一次数组和 List，
        // 然后随机 Remove 拒绝采样。这里对 AIController 注册表做一次蓄水池采样，结果概率分布一致（范围内均匀随机），
        // 但只遍历一次且零分配。
        private static bool GetRandomEnemyPrefix(Vector2 center, Vector2 range, ref GameObject __result)
        {
            List<AIComponent> list = s_getAIComponents();
            if (list == null)
            {
                __result = null;
                return false;
            }

            GameObject chosen = null;
            int validCount = 0;
            for (int i = 0; i < list.Count; i++)
            {
                AIComponent ai = list[i];
                if (ai == null)
                {
                    continue;
                }
                GameObject go = ai.gameObject;
                if (!go.activeInHierarchy)
                {
                    continue;
                }
                // 只认原版 FindGameObjectsWithTag("Enemy"/"EnemyChampion") 能找到的敌人
                if (!go.CompareTag("Enemy") && !go.CompareTag("EnemyChampion"))
                {
                    continue;
                }
                Vector3 p = ai.transform.position;
                if (Mathf.Abs(p.x - center.x) < range.x && Mathf.Abs(p.y - center.y) < range.y)
                {
                    validCount++;
                    if (UnityEngine.Random.Range(0, validCount) == 0)
                    {
                        chosen = go;
                    }
                }
            }
            __result = chosen;
            return false;
        }

        // ---- AIController ----
        private static void AIControllerAwakePostfix()
        {
            s_flockCache.Clear();
            s_fixedTick = 0;
        }

        private static bool AIControllerFixedUpdatePrefix()
        {
            s_fixedTick++;
            return true;
        }

        private static bool GetClosestAIPrefix(AIComponent ai, ref Transform __result)
        {
            if (ai == null)
            {
                return true;
            }
            // 原版 GetClosestAI 的前两个提前返回条件：速度 <= 0 或不在 Enemy 层时直接 null。
            // 错峰缓存不能绕过它们，否则数值/图层变化时会返回上一帧缓存的旧邻居。
            if (ai.maxMoveSpeed <= 0f || ai.gameObject.layer != (int)TagLayerUtil.Enemy)
            {
                __result = null;
                return false;
            }
            // 原版调用方在 ignoreFlock 为 true 时会忽略最近邻居结果；这里直接返回 null，省一次物理查询
            if (s_getIgnoreFlock(ai))
            {
                __result = null;
                return false;
            }

            int frames = OptimizationsAndFixesPlugin.PerfFlockRefreshFrames;
            if (frames <= 1 || ai == null)
            {
                return true; // 1 = 关闭错峰，走原版每次物理查询
            }

            // 用 InstanceID 给每个敌人在 frames 个物理帧里错开一个刷新槽位
            int slot = (ai.GetInstanceID() & 0x7fffffff) % frames;
            if (s_fixedTick % frames != slot && s_flockCache.TryGetValue(ai, out Transform cached))
            {
                // 缓存 Transform 可能随敌人销毁变成 Unity 假空，保留原版可空语义
                __result = cached;
                return false;
            }
            return true; // 轮到刷新槽位，或首次没有缓存：执行原版查询，再由 Postfix 写入缓存
        }

        private static void GetClosestAIPostfix(AIComponent ai, Transform __result)
        {
            if (ai == null)
            {
                return;
            }
            s_flockCache[ai] = __result;
        }

        // ---- ThunderOverTime.GetNewTarget ----
        private static readonly AccessTools.FieldRef<ThunderOverTime, Transform> s_getPlayer =
            AccessTools.FieldRefAccess<ThunderOverTime, Transform>("player");
        private static readonly AccessTools.FieldRef<ThunderOverTime, float> s_getRangeX =
            AccessTools.FieldRefAccess<ThunderOverTime, float>("rangeX");
        private static readonly AccessTools.FieldRef<ThunderOverTime, float> s_getRangeY =
            AccessTools.FieldRefAccess<ThunderOverTime, float>("rangeY");

        private static bool ThunderOverTimeGetNewTargetPrefix(ThunderOverTime __instance, ref GameObject __result)
        {
            Transform player = s_getPlayer(__instance);
            if (player == null)
            {
                __result = null;
                return false;
            }
            List<AIComponent> list = s_getAIComponents();
            if (list == null)
            {
                __result = null;
                return false;
            }

            float rangeX = s_getRangeX(__instance);
            float rangeY = s_getRangeY(__instance);
            Vector3 pp = player.position;
            GameObject chosen = null;
            int validCount = 0;
            for (int i = 0; i < list.Count; i++)
            {
                AIComponent ai = list[i];
                if (ai == null)
                {
                    continue;
                }
                GameObject go = ai.gameObject;
                // 原版 FindGameObjectsWithTag("Enemy") 只查 Enemy（不查 EnemyChampion），且只返回激活对象
                if (!go.activeInHierarchy || !go.CompareTag("Enemy"))
                {
                    continue;
                }
                Vector3 p = ai.transform.position;
                if (Mathf.Abs(pp.x - p.x) < rangeX && Mathf.Abs(pp.y - p.y) < rangeY)
                {
                    validCount++;
                    if (UnityEngine.Random.Range(0, validCount) == 0)
                    {
                        chosen = go;
                    }
                }
            }
            __result = chosen;
            return false;
        }
    }

    // ============================================================================================
    // 2. SoundEffectSO 音效池
    // ============================================================================================
    internal static class SoundEffectRuntime
    {
        private sealed class ActiveVoice
        {
            public AudioSource source;
            public string key;
            public float releaseTime;
            public bool pooled;
            public bool inUse;
        }

        // 0.8.5/1.6.2：同一音效并发上限改为可配置（默认 32，原版 10），高攻速时不再丢弃新开火音效
        private static int s_maxConcurrentPerEffect = 32;
        private static readonly Dictionary<string, int> s_playing = new Dictionary<string, int>(64);
        private static readonly List<ActiveVoice> s_active = new List<ActiveVoice>(32);
        private static readonly Stack<AudioSource> s_freeSources = new Stack<AudioSource>(16);
        private static readonly Stack<ActiveVoice> s_freeVoices = new Stack<ActiveVoice>(32);
        private static Transform s_poolRoot;
        private static int s_createdSources;

        // 原版 GetAudioClip 是 private 且会推进 playOrder/playIndex；用开放实例委托直接调用，避免反射 Invoke
        private static readonly MethodInfo s_getAudioClipMethod = AccessTools.Method(typeof(SoundEffectSO), "GetAudioClip");
        private static readonly Func<SoundEffectSO, AudioClip> s_getAudioClip =
            (Func<SoundEffectSO, AudioClip>)Delegate.CreateDelegate(typeof(Func<SoundEffectSO, AudioClip>), s_getAudioClipMethod);

        public static void Configure(Transform root, int initialCapacity, int maxConcurrentPerEffect)
        {
            s_poolRoot = root;
            s_maxConcurrentPerEffect = Mathf.Max(1, maxConcurrentPerEffect);
            for (int i = 0; i < initialCapacity; i++)
            {
                s_freeSources.Push(CreatePooledSource());
            }
        }

        private static AudioSource CreatePooledSource()
        {
            GameObject go = new GameObject("LMaxSFX_" + s_createdSources++);
            go.transform.SetParent(s_poolRoot, false);
            AudioSource source = go.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.enabled = false; // GO 保持激活，只开关 AudioSource，省去 SetActive 的层级刷新
            return source;
        }

        private static AudioSource BorrowSource()
        {
            if (s_freeSources.Count > 0)
            {
                AudioSource source = s_freeSources.Pop();
                if (source != null)
                {
                    return source;
                }
            }
            return CreatePooledSource();
        }

        private static ActiveVoice BorrowVoice()
        {
            if (s_freeVoices.Count > 0)
            {
                ActiveVoice voice = s_freeVoices.Pop();
                voice.inUse = true;
                return voice;
            }
            return new ActiveVoice { inUse = true };
        }

        /// <summary>
        /// 替代原版 SoundEffectSO.Play：逻辑逐行对应原版，唯一差别是 null 参数时候选 AudioSource 来自池，
        /// 以及释放计时由驱动组件 Update 用 unscaledTime 处理，不再每次播放创建 Task.Delay 状态机。
        /// </summary>
        public static AudioSource Play(SoundEffectSO so, AudioSource audioSourceParam)
        {
            if (so == null)
            {
                return null;
            }
            if (so.clips == null || so.clips.Length == 0)
            {
                Debug.LogError("Missing sound clips for " + so.name);
                return null;
            }

            string key = so.name ?? string.Empty;
            s_playing.TryGetValue(key, out int playing);

            AudioSource audioSource;
            bool pooled;
            if (audioSourceParam != null)
            {
                // 外部传入的 AudioSource 保持原版并发上限语义，不抢占别人的源
                if (playing >= s_maxConcurrentPerEffect)
                {
                    return null;
                }
                audioSource = audioSourceParam;
                pooled = false;
                s_playing[key] = playing + 1;
            }
            else
            {
                if (playing >= s_maxConcurrentPerEffect)
                {
                    // 0.8.5/1.6.2：达到上限时抢占该音效最早的一路并复用它的池化 AudioSource，
                    // 让新声音照常播放；避免高攻速下新开火音效被直接丢弃造成断断续续
                    if (!TryStealOldestPooledVoice(key, out audioSource))
                    {
                        return null;
                    }
                    s_playing.TryGetValue(key, out playing);
                }
                else
                {
                    audioSource = BorrowSource();
                }
                pooled = true;
                s_playing[key] = playing + 1;
            }

            AudioClip clip = s_getAudioClip(so);
            audioSource.clip = clip;
            AudioManager instance = AudioManager.Instance;
            float volume = UnityEngine.Random.Range(so.volume.x, so.volume.y);
            if (instance != null)
            {
                volume *= instance.SFXVolume;
            }
            audioSource.volume = volume;
            float pitch = so.useSemitones
                ? Mathf.Pow(1.05946f, UnityEngine.Random.Range(so.semitones.x, so.semitones.y))
                : UnityEngine.Random.Range(so.pitch.x, so.pitch.y);
            audioSource.pitch = pitch;

            if (pooled)
            {
                audioSource.enabled = true;
            }
            audioSource.Play();

            float delay = clip.length / pitch;
            if (!pooled)
            {
                // 保持原版语义：即使外部传入了 AudioSource，原版也会延迟 Destroy 它所在的 GameObject
                UnityEngine.Object.Destroy(audioSource.gameObject, delay);
            }

            ActiveVoice voice = BorrowVoice();
            voice.source = audioSource;
            voice.key = key;
            voice.releaseTime = Time.unscaledTime + Mathf.Max(0f, delay);
            voice.pooled = pooled;
            s_active.Add(voice);
            return audioSource;
        }

        /// <summary>扣减某个音效的当前并发计数；归零时移除键。</summary>
        private static void DecrementPlaying(string key)
        {
            if (key == null) return;
            if (!s_playing.TryGetValue(key, out int count)) return;
            if (count <= 1)
            {
                s_playing.Remove(key);
            }
            else
            {
                s_playing[key] = count - 1;
            }
        }

        /// <summary>
        /// 达到单音效并发上限时，抢占该音效最早结束（最早开始）的一路池化声音：
        /// 停掉旧声音并把它正在使用的 AudioSource 交给新声音复用，不丢新声音。
        /// </summary>
        private static bool TryStealOldestPooledVoice(string key, out AudioSource stolenSource)
        {
            stolenSource = null;
            int bestIndex = -1;
            float bestRelease = float.MaxValue;
            for (int i = 0; i < s_active.Count; i++)
            {
                ActiveVoice v = s_active[i];
                if (!v.pooled || v.source == null) continue;
                if (!string.Equals(v.key, key, StringComparison.Ordinal)) continue;
                if (v.releaseTime < bestRelease)
                {
                    bestRelease = v.releaseTime;
                    bestIndex = i;
                }
            }
            if (bestIndex < 0)
            {
                return false;
            }
            ActiveVoice voice = s_active[bestIndex];
            stolenSource = voice.source;
            stolenSource.Stop();
            DecrementPlaying(voice.key);
            voice.source = null;
            voice.key = null;
            voice.inUse = false;
            s_freeVoices.Push(voice);
            int last = s_active.Count - 1;
            s_active[bestIndex] = s_active[last];
            s_active.RemoveAt(last);
            return true;
        }

        public static void Tick()
        {
            if (s_active.Count == 0)
            {
                return;
            }
            float now = Time.unscaledTime;
            for (int i = s_active.Count - 1; i >= 0; i--)
            {
                ActiveVoice voice = s_active[i];
                if (now < voice.releaseTime)
                {
                    continue;
                }
                // 池化音源等它真正播完再回收，避免音频调度晚一两帧时截掉尾音；
                // 最多额外等 1 秒兜底，防止异常情况下某路永远占着音源不释放
                if (voice.pooled && voice.source != null && voice.source.isPlaying && now < voice.releaseTime + 1f)
                {
                    continue;
                }

                DecrementPlaying(voice.key);

                if (voice.pooled && voice.source != null)
                {
                    voice.source.Stop();
                    voice.source.clip = null;
                    voice.source.enabled = false;
                    s_freeSources.Push(voice.source);
                }

                voice.source = null;
                voice.key = null;
                voice.inUse = false;
                s_freeVoices.Push(voice);

                int last = s_active.Count - 1;
                s_active[i] = s_active[last];
                s_active.RemoveAt(last);
            }
        }
    }

    /// <summary>常驻驱动组件：挂在模组根对象上，每帧回收播放完毕的池化 AudioSource。</summary>
    public sealed class SoundEffectPoolDriver : MonoBehaviour
    {
        private void Update()
        {
            SoundEffectRuntime.Tick();
        }
    }

    internal static class SoundEffectPatches
    {
        public static void Apply(Harmony harmony)
        {
            MethodInfo play = AccessTools.Method(typeof(SoundEffectSO), "Play", new[] { typeof(AudioSource) });
            if (play == null)
            {
                PerfLog.Warn("[LMaxOptimizationsAndFixes][Perf] 找不到 SoundEffectSO.Play(AudioSource)，音效池未启用");
                return;
            }
            harmony.Patch(play, prefix: new HarmonyMethod(typeof(SoundEffectPatches), nameof(PlayPrefix)));
        }

        private static bool PlayPrefix(SoundEffectSO __instance, AudioSource audioSourceParam, ref AudioSource __result)
        {
            __result = SoundEffectRuntime.Play(__instance, audioSourceParam);
            return false;
        }
    }

    // ============================================================================================
    // 3. Health / NotifyModifiers 零分配
    // ============================================================================================
    internal static class FastModifierNotify
    {
        private sealed class Buffer { public List<ValueModifier> list = new List<ValueModifier>(8); }

        private static readonly FieldInfo s_tableField = AccessTools.Field(typeof(NotificationCenter), "_table");
        private static readonly AccessTools.FieldRef<NotificationCenter, Dictionary<string, Dictionary<object, List<Action<object, object>>>>> s_getTable =
            AccessTools.FieldRefAccess<NotificationCenter, Dictionary<string, Dictionary<object, List<Action<object, object>>>>>(s_tableField);

        private static readonly Comparison<ValueModifier> s_compare = (x, y) => x.sortOrder.CompareTo(y.sortOrder);
        private static readonly Stack<Buffer> s_bufferPool = new Stack<Buffer>(8);

        public static int NotifyInt(int value, string notification, object notifier)
        {
            if (!HasObservers(notification, notifier))
            {
                return value;
            }

            Buffer buffer = s_bufferPool.Count > 0 ? s_bufferPool.Pop() : new Buffer();
            List<ValueModifier> list = buffer.list;
            list.Clear();
            try
            {
                // 复用原版 PostNotification 的事件派发（包含 _invoking 防修改保护），只是把新 List 换成复用 List
                NotificationCenter.instance.PostNotification(notification, notifier, list);
                if (list.Count == 0)
                {
                    return value;
                }
                if (list.Count > 1)
                {
                    list.Sort(s_compare);
                }
                float num = value;
                for (int i = 0; i < list.Count; i++)
                {
                    num = list[i].Modify(value, num);
                }
                return Mathf.FloorToInt(num);
            }
            finally
            {
                list.Clear();
                s_bufferPool.Push(buffer);
            }
        }

        public static float NotifyFloat(float value, string notification, object notifier)
        {
            if (!HasObservers(notification, notifier))
            {
                return value;
            }

            Buffer buffer = s_bufferPool.Count > 0 ? s_bufferPool.Pop() : new Buffer();
            List<ValueModifier> list = buffer.list;
            list.Clear();
            try
            {
                NotificationCenter.instance.PostNotification(notification, notifier, list);
                if (list.Count == 0)
                {
                    return value;
                }
                if (list.Count > 1)
                {
                    list.Sort(s_compare);
                }
                float num = value;
                for (int i = 0; i < list.Count; i++)
                {
                    num = list[i].Modify(value, num);
                }
                return num;
            }
            finally
            {
                list.Clear();
                s_bufferPool.Push(buffer);
            }
        }

        private static bool HasObservers(string notification, object notifier)
        {
            NotificationCenter center = NotificationCenter.instance;
            Dictionary<string, Dictionary<object, List<Action<object, object>>>> table = s_getTable(center);
            if (table == null || !table.TryGetValue(notification, out Dictionary<object, List<Action<object, object>>> dict) || dict == null)
            {
                return false;
            }
            if (notifier != null && dict.TryGetValue(notifier, out List<Action<object, object>> senderList) && senderList != null && senderList.Count > 0)
            {
                return true;
            }
            if (dict.TryGetValue(center, out List<Action<object, object>> globalList) && globalList != null && globalList.Count > 0)
            {
                return true;
            }
            return false;
        }
    }

    internal static class DamageNotificationPatches
    {
        private static readonly string[] s_tweakNames;
        private static readonly string[] s_killNames;

        // Health.HP 是 public get / private set 的自动属性；直接拿编译器生成的私有 backing field 引用，避免反射 SetValue
        private static readonly AccessTools.FieldRef<Health, int> s_getHP =
            AccessTools.FieldRefAccess<Health, int>("<HP>k__BackingField");

        static DamageNotificationPatches()
        {
            Array values = Enum.GetValues(typeof(DamageType));
            int max = 0;
            foreach (DamageType dt in values)
            {
                int index = (int)dt;
                if (index > max) max = index;
            }
            s_tweakNames = new string[max + 1];
            s_killNames = new string[max + 1];
            foreach (DamageType dt in values)
            {
                int index = (int)dt;
                string name = dt.ToString();
                s_tweakNames[index] = "Health.Tweak" + name + "Damage";
                s_killNames[index] = "Health." + name + "DamageKill";
            }
        }

        public static void Apply(Harmony harmony)
        {
            MethodInfo takeDamage = AccessTools.Method(typeof(Health), "TakeDamage", new[] { typeof(DamageType), typeof(int), typeof(float) });
            if (takeDamage != null)
            {
                harmony.Patch(takeDamage, prefix: new HarmonyMethod(typeof(DamageNotificationPatches), nameof(TakeDamagePrefix)));
            }
            else
            {
                PerfLog.Warn("[LMaxOptimizationsAndFixes][Perf] 找不到 Health.TakeDamage，伤害通知零分配未启用");
            }

            MethodInfo intNotify = AccessTools.Method(typeof(IntExtensions), "NotifyModifiers", new[] { typeof(int), typeof(string), typeof(object) });
            if (intNotify != null)
            {
                harmony.Patch(intNotify, prefix: new HarmonyMethod(typeof(DamageNotificationPatches), nameof(IntNotifyPrefix)));
            }
            else
            {
                PerfLog.Warn("[LMaxOptimizationsAndFixes][Perf] 找不到 IntExtensions.NotifyModifiers(int,string,object)，整数通知缓冲复用未启用");
            }

            MethodInfo floatNotify = AccessTools.Method(typeof(FloatExtensions), "NotifyModifiers", new[] { typeof(float), typeof(string), typeof(object) });
            if (floatNotify != null)
            {
                harmony.Patch(floatNotify, prefix: new HarmonyMethod(typeof(DamageNotificationPatches), nameof(FloatNotifyPrefix)));
            }
            else
            {
                PerfLog.Warn("[LMaxOptimizationsAndFixes][Perf] 找不到 FloatExtensions.NotifyModifiers(float,string,object)，浮点通知缓冲复用未启用");
            }
        }

        // 逐行对应 Health.TakeDamage 原版实现，只把字符串插值换成静态预缓存、把 NotifyModifiers 换成复用缓冲版本
        private static bool TakeDamagePrefix(Health __instance, DamageType damageType, int damage, float finalMultiplier)
        {
            if (__instance.HP <= 0)
            {
                return false;
            }
            if (damage < 0)
            {
                Debug.LogWarning("Cannot take negative damage.");
                return false;
            }
            if (__instance.isInvincible.value)
            {
                __instance.onDamagePrevented.Invoke();
                return false;
            }

            int typeIndex = (int)damageType;
            string tweakName = (typeIndex >= 0 && typeIndex < s_tweakNames.Length && s_tweakNames[typeIndex] != null)
                ? s_tweakNames[typeIndex]
                : "Health.Tweak" + damageType + "Damage";
            int value = FastModifierNotify.NotifyInt(damage, tweakName, __instance);
            value = FastModifierNotify.NotifyInt(value, Health.TweakDamageEvent, __instance);
            value = Mathf.FloorToInt((float)value * finalMultiplier);

            int oldHp = __instance.HP;
            int newHp = Mathf.Clamp(oldHp - value, 0, __instance.maxHP);
            s_getHP(__instance) = newHp;

            if (oldHp != 0 && newHp == 0)
            {
                __instance.onDeath.Invoke();
                string killName = (typeIndex >= 0 && typeIndex < s_killNames.Length && s_killNames[typeIndex] != null)
                    ? s_killNames[typeIndex]
                    : "Health." + damageType + "DamageKill";
                NotificationCenter.instance.PostNotification(killName, __instance, null);
                NotificationCenter.instance.PostNotification(Health.DeathEvent, __instance, null);
            }
            NotificationCenter.instance.PostNotification(Health.TookDamageEvent, __instance, value);
            __instance.onHealthChange.Invoke(newHp);
            __instance.onHurt.Invoke(value);
            return false;
        }

        private static bool IntNotifyPrefix(int value, string notification, object notifier, ref int __result)
        {
            __result = FastModifierNotify.NotifyInt(value, notification, notifier);
            return false;
        }

        private static bool FloatNotifyPrefix(float value, string notification, object notifier, ref float __result)
        {
            __result = FastModifierNotify.NotifyFloat(value, notification, notifier);
            return false;
        }
    }

    // ============================================================================================
    // 4. ObjectPooler.GetPooledObject 索引优化 + 爆炸模板转换挂点
    // ============================================================================================
    internal static class ObjectPoolPatches
    {
        private static readonly FieldInfo s_positionsField = AccessTools.Field(typeof(ObjectPooler), "positions");
        private static readonly AccessTools.FieldRef<ObjectPooler, Dictionary<string, int>> s_getPositions =
            AccessTools.FieldRefAccess<ObjectPooler, Dictionary<string, int>>(s_positionsField);

        public static void Apply(Harmony harmony)
        {
            MethodInfo getPooled = AccessTools.Method(typeof(ObjectPooler), "GetPooledObject", new[] { typeof(string) });
            if (getPooled != null)
            {
                harmony.Patch(getPooled, prefix: new HarmonyMethod(typeof(ObjectPoolPatches), nameof(GetPooledObjectPrefix)));
            }
            else
            {
                PerfLog.Warn("[LMaxOptimizationsAndFixes][Perf] 找不到 ObjectPooler.GetPooledObject，对象池索引优化未启用");
            }

            // 所有对象池条目（含场景里预配置的 itemsToPool 和运行时 AddObject 新增的）都会经过这个私有方法，
            // 在这里把静态爆炸模板替换成已 Trigger 化的克隆，后续实例化/扩容全部自动继承。
            MethodInfo toPooled = AccessTools.Method(typeof(ObjectPooler), "ObjectPoolItemToPooledObject", new[] { typeof(int) });
            if (toPooled != null)
            {
                harmony.Patch(toPooled, prefix: new HarmonyMethod(typeof(ObjectPoolPatches), nameof(ObjectPoolItemToPooledObjectPrefix)));
            }
            else
            {
                PerfLog.Warn("[LMaxOptimizationsAndFixes][Perf] 找不到 ObjectPooler.ObjectPoolItemToPooledObject，原版爆炸 Trigger 化挂点未启用");
            }
        }

        private static bool GetPooledObjectPrefix(ObjectPooler __instance, string tag, ref GameObject __result)
        {
            // 与原版一致的键缺失异常行为：直接走字典索引器
            List<GameObject> list = __instance.pooledObjectsDictionary[tag];
            Dictionary<string, int> positions = s_getPositions(__instance);
            int position = positions[tag];
            int count = list.Count;

            // 从当前游标的下一个槽位开始，绕一圈检查全部 count 个槽位（原版 i < pos+count 会漏掉游标本身那个槽位）
            for (int offset = 1; offset <= count; offset++)
            {
                int index = (position + offset) % count;
                GameObject candidate = list[index];
                if (!candidate.activeInHierarchy)
                {
                    positions[tag] = index;
                    __result = candidate;
                    return false;
                }
            }

            ObjectPoolItem item = __instance.itemDictionary[tag];
            if (item.shouldExpand)
            {
                GameObject gameObject = UnityEngine.Object.Instantiate(item.objectToPool);
                gameObject.SetActive(false);
                gameObject.transform.SetParent(__instance.transform);
                list.Add(gameObject);
                __result = gameObject;
                return false;
            }
            __result = null;
            return false;
        }

        private static void ObjectPoolItemToPooledObjectPrefix(ObjectPooler __instance, int index)
        {
            try
            {
                List<ObjectPoolItem> items = __instance.itemsToPool;
                if (items == null || index < 0 || index >= items.Count)
                {
                    return;
                }
                ObjectPoolItem item = items[index];
                if (item == null || item.objectToPool == null)
                {
                    return;
                }
                GameObject converted = ExplosionTriggerConverter.CreateConvertedTemplateIfNeeded(item.objectToPool, __instance.transform);
                if (converted != null)
                {
                    item.objectToPool = converted;
                }
            }
            catch (Exception e)
            {
                PerfLog.Warn("[LMaxOptimizationsAndFixes][Perf] 转换对象池爆炸模板失败: " + e);
            }
        }
    }

    // ============================================================================================
    // 5. MoveSystem2D / MoveComponent2D 活跃注册表
    // ============================================================================================
    internal static class MoveSystemPatches
    {
        public static void Apply(Harmony harmony)
        {
            MethodInfo register = AccessTools.Method(typeof(MoveSystem2D), "Register", new[] { typeof(MoveComponent2D) });
            if (register != null)
            {
                harmony.Patch(register, prefix: new HarmonyMethod(typeof(MoveSystemPatches), nameof(RegisterPrefix)));
            }
            else
            {
                PerfLog.Warn("[LMaxOptimizationsAndFixes][Perf] 找不到 MoveSystem2D.Register");
            }

            // 原版 MoveComponent2D 没有 OnEnable（只依赖 Start 登记 + OnDestroy 注销）。
            // 对象池复用会通过 SetActive(false/true) 开关物体，并不会再次执行 Start；
            // 所以这里在 Start 后挂一个随物体一起启停的观察器：失活时从移动表移除，重新激活时补回。
            MethodInfo start = AccessTools.Method(typeof(MoveComponent2D), "Start", Type.EmptyTypes);
            if (start != null)
            {
                harmony.Patch(start, postfix: new HarmonyMethod(typeof(MoveSystemPatches), nameof(MoveStartPostfix)));
            }
            else
            {
                PerfLog.Warn("[LMaxOptimizationsAndFixes][Perf] 找不到 MoveComponent2D.Start，无法挂载移动组件启停观察器");
            }

            MethodInfo onDisable = AccessTools.Method(typeof(MoveComponent2D), "OnDisable", Type.EmptyTypes);
            if (onDisable != null)
            {
                harmony.Patch(onDisable, postfix: new HarmonyMethod(typeof(MoveSystemPatches), nameof(MoveOnDisablePostfix)));
            }
            else
            {
                PerfLog.Warn("[LMaxOptimizationsAndFixes][Perf] 找不到 MoveComponent2D.OnDisable，失活对象仍会留在移动表里");
            }
        }

        private static void MoveStartPostfix(MoveComponent2D __instance)
        {
            if (__instance == null)
            {
                return;
            }
            // 挂载启停观察器；AddComponent 会立刻触发 OnEnable（此时 target 还未赋值），
            // 所以挂完后再显式确保一次登记，与原版 Start 的登记去重。
            MoveComponentActivationWatcher watcher = __instance.GetComponent<MoveComponentActivationWatcher>();
            if (watcher == null)
            {
                watcher = __instance.gameObject.AddComponent<MoveComponentActivationWatcher>();
            }
            watcher.target = __instance;
            RegisterUnique(__instance);

            // 1.5.0：Start 只执行一次（对象池复用不会重跑 Start），在这里判定一次是否纳入高速弹体扫掠登记。
            // 失活/回池不需要处理；MoveSystem2D 活跃注册表已保证失活对象不会进入 FixedUpdate 循环。
            SweptMotionSystem.TryRegister(__instance);
        }

        private static bool RegisterPrefix(MoveComponent2D m)
        {
            RegisterUnique(m);
            return false;
        }

        internal static void RegisterUnique(MoveComponent2D m)
        {
            if (m == null)
            {
                return;
            }
            List<MoveComponent2D> list = MoveSystem2D.moveComponents;
            if (list == null)
            {
                return;
            }
            // 原版 Start、观察器 OnEnable 和多条路径可能重复登记，这里统一去重
            if (!list.Contains(m))
            {
                list.Add(m);
            }
        }

        internal static void RemoveUnique(MoveComponent2D m)
        {
            if (m == null)
            {
                return;
            }
            List<MoveComponent2D> list = MoveSystem2D.moveComponents;
            if (list != null)
            {
                list.Remove(m);
            }
        }

        private static void MoveOnDisablePostfix(MoveComponent2D __instance)
        {
            // 物体失活时移出移动表，避免 FixedUpdate 每帧遍历所有池化失活子弹
            RemoveUnique(__instance);
            // 1.5.0：同步清理扫掠接触后的「下一物理步停留」标记，避免池对象复用时首帧被误停留
            SweptMotionSystem.ClearHold(__instance);
        }
    }

    /// <summary>
    /// 跟随 MoveComponent2D 所在 GameObject 启停的观察器：重新激活时把组件放回 MoveSystem2D 的移动表。
    /// 观察器只在 MoveComponent2D.Start 时挂一次，之后随对象池复用反复触发 OnEnable/OnDisable。
    /// </summary>
    public sealed class MoveComponentActivationWatcher : MonoBehaviour
    {
        public MoveComponent2D target;

        private void OnEnable()
        {
            MoveSystemPatches.RegisterUnique(target);
        }

        private void OnDisable()
        {
            MoveSystemPatches.RemoveUnique(target);
        }

        private void OnDestroy()
        {
            MoveSystemPatches.RemoveUnique(target);
        }
    }

    // ============================================================================================
    // 6. 零散 GC 小修
    // ============================================================================================
    internal static class MiscGcPatches
    {
        public static void Apply(Harmony harmony)
        {
            TryPatch(harmony, typeof(PersistentHarmBasedOnGunDamage), "DealDamage", Type.EmptyTypes,
                prefix: nameof(PersistentHarmDealDamagePrefix));

            TryPatch(harmony, typeof(SporeFlower), "Attack", Type.EmptyTypes,
                prefix: nameof(SporeFlowerAttackPrefix));
            TryPatch(harmony, typeof(SporeFlower), "SpraySpores", Type.EmptyTypes,
                prefix: nameof(SporeFlowerSprayPrefix));

            TryPatch(harmony, typeof(BurnOnWalk), "Update", Type.EmptyTypes,
                prefix: nameof(BurnOnWalkUpdatePrefix));

            TryPatch(harmony, typeof(ThunderGenerator), "GenerateAt", new[] { typeof(Vector3), typeof(int) },
                prefix: nameof(ThunderGeneratorGenerateAtPrefix));

            TryPatch(harmony, typeof(DamagePopupSpawner), "OnDamageTaken", new[] { typeof(int) },
                prefix: nameof(DamagePopupOnDamageTakenPrefix));

            TryPatch(harmony, typeof(PlayerController), "UpdateAnimation", Type.EmptyTypes,
                prefix: nameof(PlayerControllerUpdateAnimationPrefix));
        }

        private static void TryPatch(Harmony harmony, Type type, string methodName, Type[] args,
            string prefix = null, string postfix = null)
        {
            MethodInfo method = AccessTools.Method(type, methodName, args);
            if (method == null)
            {
                PerfLog.Warn("[LMaxOptimizationsAndFixes][Perf] 找不到 " + type.Name + "." + methodName + "，跳过该零散优化");
                return;
            }
            harmony.Patch(method,
                prefix: prefix == null ? null : new HarmonyMethod(typeof(MiscGcPatches), prefix),
                postfix: postfix == null ? null : new HarmonyMethod(typeof(MiscGcPatches), postfix));
        }

        // ---- PersistentHarmBasedOnGunDamage.DealDamage ----
        private sealed class HealthListBuffer { public List<Health> list = new List<Health>(16); }
        private static readonly Stack<HealthListBuffer> s_healthListPool = new Stack<HealthListBuffer>(4);
        private static readonly AccessTools.FieldRef<PersistentHarmBasedOnGunDamage, HashSet<Health>> s_getTargets =
            AccessTools.FieldRefAccess<PersistentHarmBasedOnGunDamage, HashSet<Health>>("_targets");
        private static readonly AccessTools.FieldRef<PersistentHarmBasedOnGunDamage, Gun> s_getPlayerGun =
            AccessTools.FieldRefAccess<PersistentHarmBasedOnGunDamage, Gun>("playerGun");

        private static bool PersistentHarmDealDamagePrefix(PersistentHarmBasedOnGunDamage __instance)
        {
            HashSet<Health> targets = s_getTargets(__instance);
            if (targets == null || targets.Count == 0)
            {
                return false;
            }

            // 原版每次 tick 都 new HashSet<Health>(_targets) 做快照（防止结算伤害时集合被 OnCollisionExit 改动）；
            // 这里改用可复用的 List 快照，语义相同且零分配。
            HealthListBuffer buffer = s_healthListPool.Count > 0 ? s_healthListPool.Pop() : new HealthListBuffer();
            List<Health> copy = buffer.list;
            copy.Clear();
            try
            {
                foreach (Health target in targets)
                {
                    copy.Add(target);
                }
                Gun gun = s_getPlayerGun(__instance);
                for (int i = 0; i < copy.Count; i++)
                {
                    Health item = copy[i];
                    if (item == null)
                    {
                        continue;
                    }
                    if (item.gameObject.activeSelf)
                    {
                        item.TakeDamage(__instance.damageType, Mathf.FloorToInt(__instance.multiplier * gun.damage));
                        if (__instance.triggerOnHit)
                        {
                            PlayerController.Instance.gameObject.PostNotification(Projectile.ImpactEvent, item.gameObject);
                        }
                    }
                }
            }
            finally
            {
                copy.Clear();
                s_healthListPool.Push(buffer);
            }
            return false;
        }

        // ---- SporeFlower.Attack / SpraySpores ----
        private static readonly Collider2D[] s_sporeAttackBuffer = new Collider2D[2];
        private static readonly AccessTools.FieldRef<SporeFlower, float> s_sporeRange =
            AccessTools.FieldRefAccess<SporeFlower, float>("range");
        private static readonly AccessTools.FieldRef<SporeFlower, int> s_sporeLayer =
            AccessTools.FieldRefAccess<SporeFlower, int>("_layer");
        private static readonly AccessTools.FieldRef<SporeFlower, int> s_sporeAmountTrack =
            AccessTools.FieldRefAccess<SporeFlower, int>("amountSporeTrack");
        private static readonly AccessTools.FieldRef<SporeFlower, int> s_sporeSprayAmount =
            AccessTools.FieldRefAccess<SporeFlower, int>("sprayAmount");
        private static readonly Action<SporeFlower, Vector2, float> s_launchSpore =
            (Action<SporeFlower, Vector2, float>)Delegate.CreateDelegate(
                typeof(Action<SporeFlower, Vector2, float>),
                AccessTools.Method(typeof(SporeFlower), "LaunchSpore", new[] { typeof(Vector2), typeof(float) }));

        private static bool SporeFlowerAttackPrefix(SporeFlower __instance, ref bool __result)
        {
            // 保持原版只取最多 2 个碰撞体、再从中随机选一个的分布
            int num;
            try
            {
                num = Physics2D.OverlapCircleNonAlloc(__instance.transform.position, s_sporeRange(__instance), s_sporeAttackBuffer, s_sporeLayer(__instance));
            }
            catch (Exception e)
            {
                // 字段初始化异常时回退原版
                PerfLog.Warn("[LMaxOptimizationsAndFixes][Perf] SporeFlower.Attack 优化失败，回退原版: " + e.Message);
                return true;
            }
            if (num == 0)
            {
                __result = false;
                return false;
            }
            s_launchSpore(__instance, s_sporeAttackBuffer[UnityEngine.Random.Range(0, num)].transform.position, 0.7f);
            __result = true;
            return false;
        }

        private static bool SporeFlowerSprayPrefix(SporeFlower __instance)
        {
            int count = s_sporeAmountTrack(__instance);
            if (count < 1)
            {
                return true;
            }
            Collider2D[] array = ColliderBufferPool.Rent(count);
            try
            {
                int num = Physics2D.OverlapCircleNonAlloc(__instance.transform.position, s_sporeRange(__instance), array, s_sporeLayer(__instance));
                int sprayAmount = s_sporeSprayAmount(__instance);
                int hitCount = Mathf.Min(sprayAmount, num);
                for (int i = 0; i < hitCount; i++)
                {
                    s_launchSpore(__instance, array[i].transform.position, 0.5f + UnityEngine.Random.Range(-0.2f, 0.2f));
                }
                Vector3 pos = __instance.transform.position;
                float range = s_sporeRange(__instance);
                for (int j = num; j < sprayAmount; j++)
                {
                    Vector2 dir = new Vector2(UnityEngine.Random.Range(-1f, 1f), UnityEngine.Random.Range(-1f, 1f)).normalized;
                    Vector2 targetPos = (Vector2)pos + dir * UnityEngine.Random.Range(1f, range);
                    s_launchSpore(__instance, targetPos, 0.7f + UnityEngine.Random.Range(-0.2f, 0.2f));
                }
            }
            catch (Exception e)
            {
                PerfLog.Warn("[LMaxOptimizationsAndFixes][Perf] SporeFlower.SpraySpores 优化失败: " + e.Message);
            }
            finally
            {
                ColliderBufferPool.Return(array);
            }
            return false;
        }

        // ---- BurnOnWalk.Update ----
        private static readonly AccessTools.FieldRef<BurnOnWalk, ParticleSystem> s_burnParticles =
            AccessTools.FieldRefAccess<BurnOnWalk, ParticleSystem>("particles");
        private static readonly AccessTools.FieldRef<BurnOnWalk, SoundEffectSO> s_burnSound =
            AccessTools.FieldRefAccess<BurnOnWalk, SoundEffectSO>("soundFX");
        private static readonly AccessTools.FieldRef<BurnOnWalk, float> s_burnRange =
            AccessTools.FieldRefAccess<BurnOnWalk, float>("range");
        private static readonly AccessTools.FieldRef<BurnOnWalk, float> s_burnDistanceToCast =
            AccessTools.FieldRefAccess<BurnOnWalk, float>("distanceToCast");
        private static readonly AccessTools.FieldRef<BurnOnWalk, int> s_burnDamage =
            AccessTools.FieldRefAccess<BurnOnWalk, int>("burnDamage");
        private static readonly AccessTools.FieldRef<BurnOnWalk, BurnSystem> s_burnSystem =
            AccessTools.FieldRefAccess<BurnOnWalk, BurnSystem>("BS");
        private static readonly AccessTools.FieldRef<BurnOnWalk, float> s_burnDistanceCtr =
            AccessTools.FieldRefAccess<BurnOnWalk, float>("_distanceCtr");
        private static readonly AccessTools.FieldRef<BurnOnWalk, Vector2> s_burnLastPos =
            AccessTools.FieldRefAccess<BurnOnWalk, Vector2>("_lastPos");
        private static readonly AccessTools.FieldRef<BurnOnWalk, Vector2> s_burnCurrPos =
            AccessTools.FieldRefAccess<BurnOnWalk, Vector2>("_currPos");

        private static bool BurnOnWalkUpdatePrefix(BurnOnWalk __instance)
        {
            Vector2 last = s_burnCurrPos(__instance);
            s_burnLastPos(__instance) = last;
            Vector2 curr = __instance.transform.position;
            s_burnCurrPos(__instance) = curr;
            float distance = s_burnDistanceCtr(__instance) + (last - curr).magnitude;
            s_burnDistanceCtr(__instance) = distance;
            float threshold = s_burnDistanceToCast(__instance);
            if (distance < threshold)
            {
                return false;
            }
            s_burnDistanceCtr(__instance) = distance - threshold;
            s_burnParticles(__instance).Play();
            s_burnSound(__instance).Play();

            float range = s_burnRange(__instance);
            Vector2 origin = __instance.transform.position;
            Collider2D[] buffer = ColliderBufferPool.Rent(OptimizationsAndFixesPlugin.PerfOverlapBufferSize);
            try
            {
                int num = Physics2D.OverlapCircleNonAlloc(origin, range, buffer);
                if (num >= buffer.Length)
                {
                    // 缓冲满时退回原版 All 版本，宁可多一次分配也不漏敌人
                    Collider2D[] all = Physics2D.OverlapCircleAll(origin, range);
                    BurnColliders(__instance, all, all.Length);
                }
                else
                {
                    BurnColliders(__instance, buffer, num);
                }
            }
            finally
            {
                ColliderBufferPool.Return(buffer);
            }
            return false;
        }

        private static void BurnColliders(BurnOnWalk instance, Collider2D[] colliders, int count)
        {
            BurnSystem bs = s_burnSystem(instance);
            int damage = s_burnDamage(instance);
            for (int i = 0; i < count; i++)
            {
                Collider2D col = colliders[i];
                if (col == null)
                {
                    continue;
                }
                GameObject go = col.gameObject;
                if (go.tag == "Enemy")
                {
                    bs.Burn(go, damage);
                    FlashSprite flash = go.GetComponentInChildren<FlashSprite>();
                    if (flash != null)
                    {
                        flash.Flash();
                    }
                }
            }
        }

        // ---- ThunderGenerator.GenerateAt(Vector3, int) ----
        private static readonly AccessTools.FieldRef<ThunderGenerator, GameObject> s_thunderPrefab =
            AccessTools.FieldRefAccess<ThunderGenerator, GameObject>("thunderPrefab");
        private static readonly AccessTools.FieldRef<ThunderGenerator, GameObject> s_thunderImpactPrefab =
            AccessTools.FieldRefAccess<ThunderGenerator, GameObject>("thunderImpactPrefab");
        private static readonly AccessTools.FieldRef<ThunderGenerator, SoundEffectSO> s_thunderSound =
            AccessTools.FieldRefAccess<ThunderGenerator, SoundEffectSO>("soundFX");
        private static readonly AccessTools.FieldRef<ThunderGenerator, float> s_thunderBaseAoE =
            AccessTools.FieldRefAccess<ThunderGenerator, float>("baseAoE");
        private static readonly AccessTools.FieldRef<ThunderGenerator, ObjectPooler> s_thunderOP =
            AccessTools.FieldRefAccess<ThunderGenerator, ObjectPooler>("OP");

        private static bool ThunderGeneratorGenerateAtPrefix(ThunderGenerator __instance, Vector3 position, int damage)
        {
            Vector3 position2 = position + new Vector3(UnityEngine.Random.Range(-0.05f, 0.05f), UnityEngine.Random.Range(-0.05f, 0.05f), 0f);
            ObjectPooler op = s_thunderOP(__instance);
            if (op == null)
            {
                op = ObjectPooler.SharedInstance;
            }
            GameObject pooledObject = op.GetPooledObject(s_thunderPrefab(__instance).name);
            pooledObject.transform.position = position2;
            pooledObject.transform.eulerAngles = new Vector3(0f, 0f, UnityEngine.Random.Range(-45f, 45f));
            pooledObject.SetActive(true);

            GameObject pooledObject2 = op.GetPooledObject(s_thunderImpactPrefab(__instance).name);
            pooledObject2.transform.localScale = Vector3.one * __instance.sizeMultiplier;
            pooledObject2.transform.position = position2;
            pooledObject2.SetActive(true);

            float radius = s_thunderBaseAoE(__instance) * __instance.sizeMultiplier;
            int layerMask = 1 << (int)TagLayerUtil.Enemy;
            int finalDamage = Mathf.FloorToInt(__instance.damageMod.Modify(damage));
            Collider2D[] buffer = ColliderBufferPool.Rent(OptimizationsAndFixesPlugin.PerfOverlapBufferSize);
            try
            {
                int num = Physics2D.OverlapCircleNonAlloc(position, radius, buffer, layerMask);
                if (num >= buffer.Length)
                {
                    Collider2D[] all = Physics2D.OverlapCircleAll(position, radius, layerMask);
                    ThunderDamageColliders(all, all.Length, finalDamage);
                }
                else
                {
                    ThunderDamageColliders(buffer, num, finalDamage);
                }
            }
            finally
            {
                ColliderBufferPool.Return(buffer);
            }

            pooledObject.GetComponent<SpriteRenderer>().flipX = UnityEngine.Random.Range(0, 1) == 0;
            s_thunderSound(__instance).Play();
            return false;
        }

        private static void ThunderDamageColliders(Collider2D[] colliders, int count, int damage)
        {
            for (int i = 0; i < count; i++)
            {
                Collider2D col = colliders[i];
                if (col == null)
                {
                    continue;
                }
                Health health = col.GetComponent<Health>();
                if (health != null)
                {
                    health.TakeDamage(DamageType.Thunder, damage);
                }
            }
        }

        // ---- DamagePopupSpawner.OnDamageTaken ----
        // 预生成 0..1023 的常用伤害数字字符串；更大的数字回退 ToString（不把无限范围缓存成内存黑洞）
        private const int DamageStringCacheMax = 1023;
        private static readonly string[] s_damageStrings = new string[DamageStringCacheMax + 1];
        private static readonly AccessTools.FieldRef<DamagePopupSpawner, string> s_popupTag =
            AccessTools.FieldRefAccess<DamagePopupSpawner, string>("popupOpTag");

        private static string GetDamageString(int value)
        {
            if ((uint)value <= (uint)DamageStringCacheMax)
            {
                string cached = s_damageStrings[value];
                if (cached == null)
                {
                    cached = value.ToString();
                    s_damageStrings[value] = cached;
                }
                return cached;
            }
            return value.ToString();
        }

        private static bool DamagePopupOnDamageTakenPrefix(DamagePopupSpawner __instance, int amount)
        {
            if (amount == 0)
            {
                return false;
            }
            GameObject pooledObject = ObjectPooler.SharedInstance.GetPooledObject(s_popupTag(__instance));
            pooledObject.transform.position = __instance.transform.position;
            pooledObject.SetActive(true);
            pooledObject.GetComponent<TextMeshPro>().text = GetDamageString(Mathf.Abs(amount));
            return false;
        }

        // ---- PlayerController.UpdateAnimation ----
        private static readonly int s_animIdle = Animator.StringToHash("Idle");
        private static readonly int s_animWalk = Animator.StringToHash("Walk");
        private static readonly int s_animRun = Animator.StringToHash("Run");
        private static readonly AccessTools.FieldRef<PlayerController, float> s_footstepTimer =
            AccessTools.FieldRefAccess<PlayerController, float>("timerFootStepSFX");
        private static readonly AccessTools.FieldRef<PlayerController, float> s_footstepCooldown =
            AccessTools.FieldRefAccess<PlayerController, float>("footstepSFXCooldown");
        private static readonly AccessTools.FieldRef<PlayerController, SoundEffectSO> s_footstepSound =
            AccessTools.FieldRefAccess<PlayerController, SoundEffectSO>("footstepSFX");

        private static bool PlayerControllerUpdateAnimationPrefix(PlayerController __instance)
        {
            if (__instance.disableAnimation.value)
            {
                return false;
            }
            Animator animator = __instance.playerAnimator;
            if (__instance.moveVec == Vector3.zero || __instance.disableMove.value)
            {
                animator.ResetTrigger(s_animRun);
                animator.ResetTrigger(s_animWalk);
                animator.SetTrigger(s_animIdle);
            }
            else if (__instance.moveSpeedMultiplier >= 1f)
            {
                animator.ResetTrigger(s_animIdle);
                animator.ResetTrigger(s_animWalk);
                animator.SetTrigger(s_animRun);
                float timer = s_footstepTimer(__instance) + Time.deltaTime;
                s_footstepTimer(__instance) = timer;
                float cooldown = s_footstepCooldown(__instance);
                if (timer > cooldown)
                {
                    timer -= cooldown;
                    s_footstepTimer(__instance) = timer;
                    s_footstepSound(__instance).Play();
                }
            }
            else
            {
                animator.ResetTrigger(s_animIdle);
                animator.ResetTrigger(s_animRun);
                animator.SetTrigger(s_animWalk);
            }
            return false;
        }
    }
}
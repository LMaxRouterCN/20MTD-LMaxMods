using System;
using System.Collections.Generic;
using System.Reflection;
using flanne;
using UnityEngine;

namespace LMaxTestMap
{
    internal sealed class TestUpgradeInfo
    {
        internal Powerup Powerup;
        internal string DisplayName;
        internal string AssetName;
    }

    // 自选升级目录：从当前已加载的升级资产与 PowerupGenerator 运行期池里动态收集所有可选项，不写死任何升级名。
    // 覆盖：通用池 / 恶魔交易池 / 角色专属池、运行期由升级效果临时加入池的条目（如夏娜光环碎片），
    // 以及任何已加载的 Powerup 资产（模组追加的升级只要被加载也会自动出现）。
    internal static class TestUpgradeCatalog
    {
        private static readonly List<TestUpgradeInfo> _entries = new List<TestUpgradeInfo>();
        private static readonly List<int> _entryIds = new List<int>();

        // 缓存 PowerupGenerator 的私有字段，避免每次打开面板都反射查找。
        private static readonly FieldInfo ProfileField = typeof(PowerupGenerator).GetField(
            "profile", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo DevilProfileField = typeof(PowerupGenerator).GetField(
            "devilDealProfile", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo PowerupPoolField = typeof(PowerupGenerator).GetField(
            "powerupPool", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo DevilPoolField = typeof(PowerupGenerator).GetField(
            "devilPool", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo CharacterPoolField = typeof(PowerupGenerator).GetField(
            "characterPool", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        internal static IReadOnlyList<TestUpgradeInfo> Entries
        {
            get { return _entries; }
        }

        // 目录版本：内容集合变化时递增，UI 据此决定是否需要重建按钮网格。
        internal static int Version { get; private set; }

        // 返回 true 表示目录内容（条目集合）发生了变化。
        internal static bool Rebuild(PlayerController player)
        {
            List<TestUpgradeInfo> built = new List<TestUpgradeInfo>();
            HashSet<int> seen = new HashSet<int>();

            try
            {
                // 1. 所有已加载的 PowerupPoolProfile（通用 / 恶魔 / 角色专属等配置资产）。
                PowerupPoolProfile[] profiles = Resources.FindObjectsOfTypeAll<PowerupPoolProfile>();
                for (int i = 0; i < profiles.Length; i++)
                {
                    PowerupPoolProfile profile = profiles[i];
                    if (profile != null && profile.powerupPool != null)
                    {
                        AddList(profile.powerupPool, built, seen);
                    }
                }

                // 2. 所有已加载的 CharacterData 的专属池（防止某些专属 profile 没有被单独反查到）。
                CharacterData[] characters = Resources.FindObjectsOfTypeAll<CharacterData>();
                for (int i = 0; i < characters.Length; i++)
                {
                    CharacterData ch = characters[i];
                    if (ch != null && ch.exclusivePowerups != null && ch.exclusivePowerups.powerupPool != null)
                    {
                        AddList(ch.exclusivePowerups.powerupPool, built, seen);
                    }
                }

                // 3. PowerupGenerator 的运行期池：包含序列化配置池与运行时动态 AddToPool 进来的条目。
                PowerupGenerator gen = PowerupGenerator.Instance;
                if (gen != null)
                {
                    AddProfile(ProfileField != null ? ProfileField.GetValue(gen) as PowerupPoolProfile : null, built, seen);
                    AddProfile(DevilProfileField != null ? DevilProfileField.GetValue(gen) as PowerupPoolProfile : null, built, seen);
                    AddRuntimePool(PowerupPoolField != null ? PowerupPoolField.GetValue(gen) : null, built, seen);
                    AddRuntimePool(DevilPoolField != null ? DevilPoolField.GetValue(gen) : null, built, seen);
                    AddRuntimePool(CharacterPoolField != null ? CharacterPoolField.GetValue(gen) : null, built, seen);
                }

                // 4. 当前角色专属池兜底（即使该 profile 资产未被 Resources 枚举到也补上）。
                if (player != null && player.loadedCharacter != null
                    && player.loadedCharacter.exclusivePowerups != null
                    && player.loadedCharacter.exclusivePowerups.powerupPool != null)
                {
                    AddList(player.loadedCharacter.exclusivePowerups.powerupPool, built, seen);
                }

                // 5. 兜底收集所有已加载的 Powerup 资产，保证模组追加或运行时临时加载的升级也能出现。
                Powerup[] loaded = Resources.FindObjectsOfTypeAll<Powerup>();
                for (int i = 0; i < loaded.Length; i++)
                {
                    AddPowerup(loaded[i], built, seen);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMax的测试地图] 扫描自选升级目录失败: " + e);
            }

            // 按中文显示名排序；同名时用资产名兜底，保证每次打开顺序稳定、不跳动。
            built.Sort((a, b) =>
            {
                int c = string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCulture);
                if (c != 0)
                {
                    return c;
                }
                return string.CompareOrdinal(a.AssetName, b.AssetName);
            });

            List<int> ids = new List<int>(built.Count);
            for (int i = 0; i < built.Count; i++)
            {
                ids.Add(built[i].Powerup.GetInstanceID());
            }

            bool changed = !SameIds(ids);
            if (changed)
            {
                _entries.Clear();
                _entries.AddRange(built);
                _entryIds.Clear();
                _entryIds.AddRange(ids);
                Version++;
                Debug.Log("[LMax的测试地图] 自选升级目录已刷新：共 " + _entries.Count + " 项");
            }
            return changed;
        }

        internal static void Reset()
        {
            if (_entries.Count > 0 || _entryIds.Count > 0)
            {
                _entries.Clear();
                _entryIds.Clear();
                Version++;
            }
        }

        private static bool SameIds(List<int> ids)
        {
            if (ids.Count != _entryIds.Count)
            {
                return false;
            }
            for (int i = 0; i < ids.Count; i++)
            {
                if (ids[i] != _entryIds[i])
                {
                    return false;
                }
            }
            return true;
        }

        private static void AddProfile(PowerupPoolProfile profile, List<TestUpgradeInfo> built, HashSet<int> seen)
        {
            if (profile != null && profile.powerupPool != null)
            {
                AddList(profile.powerupPool, built, seen);
            }
        }

        private static void AddList(List<Powerup> list, List<TestUpgradeInfo> built, HashSet<int> seen)
        {
            if (list == null)
            {
                return;
            }
            for (int i = 0; i < list.Count; i++)
            {
                AddPowerup(list[i], built, seen);
            }
        }

        // 运行期池是 List<PowerupPoolItem>，每个元素包含 powerup 引用与剩余次数。
        private static void AddRuntimePool(object poolObject, List<TestUpgradeInfo> built, HashSet<int> seen)
        {
            List<PowerupPoolItem> pool = poolObject as List<PowerupPoolItem>;
            if (pool == null)
            {
                return;
            }
            for (int i = 0; i < pool.Count; i++)
            {
                PowerupPoolItem item = pool[i];
                if (item != null)
                {
                    AddPowerup(item.powerup, built, seen);
                }
            }
        }

        private static void AddPowerup(Powerup powerup, List<TestUpgradeInfo> built, HashSet<int> seen)
        {
            if (powerup == null)
            {
                return;
            }
            int id = powerup.GetInstanceID();
            if (!seen.Add(id))
            {
                return;
            }

            string display = null;
            try
            {
                display = powerup.nameString;
            }
            catch (Exception)
            {
                // 本地化未就绪时退回资产名
            }
            if (string.IsNullOrEmpty(display))
            {
                display = string.IsNullOrEmpty(powerup.name) ? "未命名升级" : powerup.name;
            }

            built.Add(new TestUpgradeInfo
            {
                Powerup = powerup,
                DisplayName = display,
                AssetName = powerup.name ?? string.Empty,
            });
        }
    }
}

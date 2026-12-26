# 20MTD 1.0.3 升级图鉴·全量直读版
> 数据源：AssetRipper 全量资产导出（YAML 直解）＋ localization.csv（605 键 17 语言）——与游戏资产一字不差，非手抄表。覆盖：局内词条 167＝池内 163（通用 112／恶魔 12／角色专属 39）＋夏娜光环系 4 件（由「夏娜：飞升」在局内运行时注入升级池，静态导出不可见，见「夏娜光环系」节）＋符文 24＋点数解锁链 26＋武器 11×3 进化线＋角色 13。
> 术语：数值＝statChanges（属性总线加成）；前置＝解锁路线（先拿 A 才能刷到 B）；机制＝Trigger→Action 效果链。

## 一、局内升级词条
### 1. 通用池（DefaultPowerupProfile，112 条）
- **疾风之术**  / Aero Magic｜描述: 每2秒发射一阵龙卷风，每0.5秒对敌人造成20点伤害。｜机制: PeriodicTrigger(triggerIntervalSeconds=2) → ThrowProjectileTowardsCursorAction(numProjectiles=1, speed=3, inaccuracy=80) → PeriodicTrigger(triggerIntervalSeconds=2) → PlaySoundAction
- **御风大师**  / Aero Mastery｜描述: 龙卷风增加15点伤害。｜前置: 风掣雷行、风暴之眼（任一）｜机制: InstantTrigger → ApplyPlayerBuffAction
- **野蛮成长**  / Aged Dragon｜描述: 你的 龙 每 60 秒增加 15 攻击伤害。该技能在 龙 尚未孵化时亦生效。｜前置: 龙卵（全部）｜机制: PeriodicTrigger(triggerIntervalSeconds=60) → ModShootingSummonDamageAction(SummonTypeID=Dragon, baseDamageMod=15)
- **圣恩**  / Angelic｜描述: 每用惩戒杀死500个敌人，就会恢复1点血量。｜前置: 圣心、圣灵（任一）｜机制: OnKillTrigger(anyDamageType=0, damageType=2, killsToTrigger=500) → HealPlayerAction(healAmount=1)
- **暴怒**  / Anger Point｜描述: 受伤时，子弹伤害及射速 +75% 。效果持续30秒。｜前置: 生命力（全部）｜机制: OnPlayerHurtTrigger → ApplyPlayerBuffAction
- **整装待发**  / Armed and Ready｜数值: 换弹速度 +10%；弹匣容量 +2｜前置: 快速换弹（全部）
- **斩杀**  / Assassin｜描述: 血量低于 20% 的敌人会被处决。｜前置: 渗透、狙击手（任一）｜机制: OnHPBelowPercentTrigger(hpPrecentTheshold=0.2) → AutoKillAction(affectChampions=0)｜堆叠: OnHPBelowPercentTrigger(hpPrecentTheshold=0.25) → AutoKillAction(affectChampions=0)
- **挚友**  / Best Friends｜数值: 射速 +10%｜描述: 幽灵伙伴 的攻击速度也会受射速影响｜前置: 幽灵伙伴（全部）｜机制: InstantTrigger → ApplyPlayerBuffAction
- **大口径子弹**  / Big Shot｜数值: 子弹伤害 +45%；子弹大小 +40%｜前置: 强力射击（全部）
- **炽烈之焰**  / Blazing Speed｜数值: 移动速度 +10%｜描述: 奔跑时给予附近敌人 燃烧 效果。发动频率随角色移动速度上升而加快。｜前置: 疾走（全部）｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)
- **嗜血**  / Bloodsuckers｜数值: 召唤物伤害 +10%｜描述: 每个召唤物每杀死500个敌人，掉落一个治疗道具。｜前置: 野兽喂养、野兽律动（任一）｜机制: OnKillTrigger(anyDamageType=0, damageType=8, killsToTrigger=500) → SpawnPrefabAction(amountToSpawn=1, randomizeRotation=0, maxAngle=0)
- **蔑视**  / Culling｜数值: 召唤物攻击速度 +15%｜描述: 召唤物的攻击，有15%的几率直接秒杀一个敌人，对BOSS无效。｜前置: 火焰训练、雷电训练（任一）｜机制: SummonOnHitTrigger(triggerChance=0.15) → AutoKillAction(affectChampions=0)
- **邪道**  / Dark Arts｜描述: 你的子弹有35%的几率施加诅咒。诅咒造成的伤害等同于2倍子弹伤害。｜机制: OnHitTrigger(triggerChance=0.35, actionTargetPlayer=0) → ApplyCurse
- **死亡瘟疫**  / Death Plague｜描述: 当敌人死于诅咒，则会将诅咒扩散给附件的敌人。｜前置: 业力、死亡收割（全部）｜机制: OnKillTrigger(anyDamageType=0, damageType=5, killsToTrigger=1) → AreaTargetAction(range=1)
- **致命弹丸**  / Death Rounds｜描述: 你的子弹伤害增加 10 。｜前置: 死亡收割、轻型子弹（全部）｜机制: InstantTrigger → ApplyPlayerBuffAction
- **神之祝福**  / Divine Blessing｜描述: 拥有 信仰守护 效果时，换弹速度及移动速度 +25% 。｜前置: 信仰守护（全部）｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)
- **神圣冲击**  / Divine Wrath｜描述: 拥有 信仰守护 效果时，每秒召唤 闪电 攻击附近1名敌人，造成 22 点伤害。｜前置: 信仰守护（全部）｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)
- **厄运**  / Doom｜描述: 诅咒 伤害额外增加子弹伤害 100% 。｜前置: 邪道（全部）｜机制: InstantTrigger → ModCurseDamageAction(damageMultiMod=1)
- **双发**  / Double Shot｜数值: 每发弹丸数量 +1；扩散 +10；子弹伤害 -10%
- **龙之烙印**  / Dragon Bond｜描述: 你的子弹将造成额外伤害。额外伤害等同于你的 龙 的攻击伤害的 10% 。｜前置: 驯龙高手、野蛮成长（任一）｜机制: InstantTrigger → ApplyPlayerBuffAction
- **龙卵**  / Dragon Egg｜描述: 召唤龙卵，将会在 3 分钟后孵化成为一条 龙 。｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)
- **唤雷虫**  / Electro Bug｜描述: 召唤一只 唤雷虫 ，它将召唤 闪电 ，攻击附近随机2名敌人。｜前置: 雷电支配（全部）｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)
- **雷电支配**  / Electro Mage｜描述: 每第2次射击，召唤 闪电，攻击附近1名敌人，造成 22 点范围伤害。｜机制: OnShootTrigger(shotsToTrigger=2) → ThunderNearCursorAction(baseDamage=22)
- **雷电大师**  / Electro Mastery｜描述: 所有 闪电 +12 伤害，+75% 伤害范围。｜前置: 唤雷虫、电力充能（任一）｜机制: InstantTrigger → ApplyPlayerBuffAction → InstantTrigger → ModThunderAreaAction(thunderAOEMod=0.75)｜堆叠: InstantTrigger → ApplyPlayerBuffAction → InstantTrigger → ModThunderAreaAction(thunderAOEMod=0.25)
- **电力充能**  / Energized｜描述: 当 闪电 击中敌人，将有 20% 几率装填 3 发子弹。｜前置: 雷电支配（全部）｜机制: OnThunderTrigger(thunderHitsToTrigger=5, actionTargetPlayer=1) → RefillAmmoAction(refillAmount=3) → OnThunderTrigger(thunderHitsToTrigger=5, actionTargetPlayer=1) → SpawnPrefabAction(amountToSpawn=1, randomizeRotation=0, maxAngle=0) → OnThunderTrigger(thunderHitsToTrigger=5, actionTargetPlayer=1) → PlaySoundAction
- **闪避几率**  / Evasive｜数值: 闪避 +20%
- **容光焕发**  / Excitement｜数值: 拾取范围 +30%｜描述: 拾取经验值后，射速+50% ，持续1秒｜前置: 灵能补给、现学现用（任一）｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)
- **风暴之眼**  / Eye of the Storm｜描述: 每2秒对附近的敌人造成双倍龙卷风伤害。 龙卷风增加5点伤害。｜前置: 疾风之术（全部）｜机制: InstantTrigger → ApplyPlayerBuffAction → PeriodicTrigger(triggerIntervalSeconds=2) → AreaTargetAction(range=5) → PeriodicTrigger(triggerIntervalSeconds=2) → PlaySoundAction → PeriodicTrigger(triggerIntervalSeconds=2) → SpawnPrefabAction(amountToSpawn=1, randomizeRotation=0, maxAngle=0)
- **华丽谢幕**  / Fan Fire｜描述: 当你射出弹匣中最后一发子弹，你将同时以自身为圆心射出10 枚额外的子弹，造成 15% 伤害。｜前置: 双发（全部）｜机制: OnLastAmmoTrigger → RadiallyShootBulletAction(bulletSpawnOffset=0.35, delayBetweenShots=0.05, numOfBullets=10) → OnLastAmmoTrigger → RepeatAction(numOfActivations=10, delayBetweenActivations=0.05)
- **野兽喂养**  / Feed the Beasts｜描述: 每杀死15个敌人，增加1%召唤物伤害。｜前置: 驯化（全部）｜机制: OnKillTrigger(anyDamageType=0, damageType=8, killsToTrigger=15) → ModStatAction
- **火焰新星**  / Fire Starter｜描述: 每第4次射击，同时发射一个 火球 造成 40 点伤害。 火球 将同时造成大范围 燃烧 效果，对附近敌人造成每秒 3 点伤害。｜前置: 火焰附魔（全部）｜机制: OnShootTrigger(shotsToTrigger=4) → ThrowProjectileTowardsCursorAction(numProjectiles=1, speed=5, inaccuracy=45) → OnShootTrigger(shotsToTrigger=4) → PlaySoundAction｜堆叠: OnShootTrigger(shotsToTrigger=4) → ThrowProjectileTowardsCursorAction(numProjectiles=1, speed=5, inaccuracy=45)
- **聚焦**  / Focal Point｜描述: 所有魔晶的效果翻倍，但魔晶的大小只有原来一半。｜前置: 炎晶、棱镜（任一）｜机制: InstantTrigger → ModSummonScaleAction(SummonTypeID=MagicLens, scale=0.5) → InstantTrigger → ModMagicLensMultiplierAction(overallMultplierMod=1)｜堆叠: InstantTrigger → ModMagicLensMultiplierAction(overallMultplierMod=0.5)
- **狂暴**  / Frenzy｜数值: 召唤物攻击速度 +30%｜前置: 魔法镰刀、魔法长矛、幽灵伙伴、龙卵（任一）
- **焕然一新**  / Fresh Clip｜数值: 换弹速度 +5%｜描述: 更换弹匣后的1秒内，子弹伤害提升 30%。｜前置: 快速换弹（全部）｜机制: OnReloadTrigger → ApplyPlayerBuffAction
- **极冰烈焰**  / Frost Fire｜描述: 当你造成 冰冻 效果时，同时造成 燃烧 效果，每秒造成 6 点伤害。｜前置: 火焰精通、冰冷支配（全部）｜机制: OnFreezeTrigger → ApplyBurnAction(burnDamage=6)
- **冰霜附魔**  / Frost Mage｜描述: 你的子弹有35%的机会造成冰冻，持续1.5秒。BOSS受到的冰冻效果只持续0.3秒。｜机制: OnHitTrigger(triggerChance=0.35, actionTargetPlayer=0) → ApplyFreezeAction
- **冰冷支配**  / Frostbite｜描述: 当敌人被冰冻时，他们会失去25%的最大血量。BOSS只会失去1%的最大血量。｜前置: 冰霜附魔（全部）｜机制: OnFreezeTrigger → PercentDamageAction(damageType=0, percentDamage=0.15, championPercentDamage=0.01)｜堆叠: OnFreezeTrigger → PercentDamageAction(damageType=0, percentDamage=0.1, championPercentDamage=0.01)
- **枪林弹雨**  / Fusillade｜数值: 每发弹丸数量 +1；扩散 +15；子弹伤害 -25%｜描述: 基础弹丸数量翻倍。｜前置: 华丽谢幕、首尾相应（任一）｜机制: InstantTrigger → DoubleBaseNumProjectilesAction
- **士气大振**  / Generator｜描述: 当你获得子弹时，增加35%射速，持续2秒。｜前置: 灵能补给、电力充能（全部）｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)
- **幽灵伙伴**  / Ghost Friend｜描述: 召唤一只幽灵伙伴 ，快速向敌人射击，每次造成8 点伤害。｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)
- **幽灵巫师**  / Ghost Wizard｜描述: 幽灵伙伴的子弹将点燃敌人造成每秒6点伤害。它同时受子弹特效影响。｜前置: 幽灵伙伴（全部）｜机制: SummonOnHitTrigger(summonTypeID=GhostFriend, triggerChance=1) → TriggerOnHitAction → SummonOnHitTrigger(summonTypeID=GhostFriend, triggerChance=1) → ApplyBurnAction(burnDamage=6)
- **巨人**  / Giant｜数值: 最大血量 +2；角色体型 +25%｜前置: 生命力（任一）
- **怒眸**  / Glare｜数值: 可视范围 +25%｜描述: 每1秒对可视范围内的敌人造成15点伤害。｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)｜堆叠: InstantTrigger → ApplyPlayerBuffAction
- **神枪手**  / Gun Mastery｜数值: 子弹伤害 +30%；射速 +15%；换弹速度 +15%；弹匣容量 +1；穿透 +1｜前置: 整装待发、强力射击、快速射击（全部）
- **疾走**  / Haste｜数值: 移动速度 +20%；射速 +5%
- **火焰训练**  / Hellspawns｜数值: 召唤物攻击速度 +20%｜描述: 召唤物的攻击，会点燃敌人，造成每秒3点伤害。｜前置: 狂暴（全部）｜机制: SummonOnHitTrigger(triggerChance=1) → ApplyBurnAction(burnDamage=3)
- **圣道**  / Holy Arts｜描述: 射出最后一发子弹时，将会惩戒附近的敌人，造成20点伤害。｜机制: OnLastAmmoTrigger → DelayActivateAction(delayTime=0.3) → OnLastAmmoTrigger → PlaySoundAction → OnLastAmmoTrigger → DelayActivateAction(delayTime=0.2)｜堆叠: OnLastAmmoTrigger → DelayActivateAction(delayTime=0.5) → OnLastAmmoTrigger → DelayActivateAction(delayTime=0.4)
- **圣心**  / Holy Might｜描述: 每现有1颗心，惩戒将造成额外10点伤害。｜前置: 圣道（全部）｜机制: InstantTrigger → ApplyPlayerBuffAction
- **信仰守护**  / Holy Shield｜描述: 信仰守护 可吸收一次伤害。 信仰守护 失效后将在 2 分钟后重新生成。｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)｜堆叠: InstantTrigger → HolyShieldCDRAction(additionalCDR=1)
- **神圣之矛**  / Holy Spear｜描述: 每当你有1点生命上限，魔法长矛会造成额外10点伤害。｜前置: 魔法长矛（全部）｜机制: InstantTrigger → ApplyPlayerBuffAction
- **寒冰碎片**  / Ice Shard｜描述: 发射弹匣中最后1发子弹时，还可以发射3个额外的冰片，造成冰冻。｜前置: 冰霜附魔（全部）｜机制: OnLastAmmoTrigger → SpawnPrefabAction(amountToSpawn=3, randomizeRotation=0, maxAngle=0)
- **炎晶**  / Igniting Lens｜描述: 子弹通过魔晶后可点燃敌人。｜前置: 魔晶（全部）｜机制: InstantTrigger → ModMagicLensBurn(addBurnOnHit=1)
- **意气风发**  / In the Wind｜描述: 每 10 秒增加 10%子弹伤害及移动速度（上限 40% ）。角色受到伤害后效果重置。｜前置: 炽烈之焰、跑动射击（任一）｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)
- **火焰精通**  / Intense Burn｜描述: 燃烧造成的伤害增加 35% 。｜前置: 火焰附魔（全部）｜机制: InstantTrigger → ApplyPlayerBuffAction
- **凶光**  / Intense Glare｜数值: 可视范围 +25%｜描述: 怒眸的伤害翻倍。｜前置: 怒眸（全部）｜机制: InstantTrigger → ApplyPlayerBuffAction
- **圣灵**  / Justice｜描述: 每用惩戒杀死500个敌人，就会增加1血上限，最多可以获得3个。｜前置: 圣道（全部）｜机制: OnKillTrigger(anyDamageType=0, damageType=2, killsToTrigger=500) → ModStatAction
- **窃魂弹匣**  / Kill Clip｜描述: 每击杀一名敌人，换弹速度将提升 5%。换弹后效果重置。｜前置: 整装待发、焕然一新（任一）｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)
- **女忍**  / Kunoichi｜描述: 每10秒，增加10%射速，增加1穿透。该收益会在受伤后重置。｜前置: 意气风发、斩杀（全部）｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)
- **轻型子弹**  / Light Bullets｜数值: 射速 +15%；弹匣容量 +1；弹道速度 +15%｜前置: 快速射击（全部）
- **魔晶**  / Magic Lens｜描述: 召唤一颗魔晶，子弹通过后可增幅其30%伤害和大小，该能力受“召唤物伤害”影响。｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)
- **魔法镰刀**  / Magic Scythe｜描述: 召唤一把魔法镰刀 ，造成40点伤害。｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)
- **魔法长矛**  / Magic Spear｜描述: 召唤2把魔法长矛，每次造成20点伤害。｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=2)
- **磁场**  / Magnetism｜数值: 拾取范围 +50%
- **迷你弹匣**  / Mini Clip｜数值: 换弹速度 +75%；子弹伤害 +50%；弹匣容量 -5｜前置: 华丽谢幕、焕然一新（全部）
- **敏捷之术**  / Nimble｜数值: 闪避 +10%；移动速度 +10%｜前置: 闪避几率（全部）
- **超载**  / Overload｜描述: 当 闪电 击中带有 燃烧效果的敌人时，触发一次 爆炸，造成 25 点伤害。｜前置: 雷电大师、火焰新星（全部）｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)
- **渗透**  / Penetration｜数值: 弹道速度 +15%；穿透 +1｜前置: 瞄准（全部）
- **强力射击**  / Power Shot｜数值: 子弹伤害 +40%；击退 +20%
- **野兽律动**  / Pulsing Summons｜数值: 召唤物伤害 +20%｜描述: 召唤物每2秒，对附近的敌人造成50点伤害。｜前置: 驯化（全部）｜机制: PeriodicTrigger(triggerIntervalSeconds=2) → TargetSummonsAction → PeriodicTrigger(triggerIntervalSeconds=2) → TargetSummonsAction → PeriodicTrigger(triggerIntervalSeconds=2) → PlaySoundAction
- **火焰附魔**  / Pyro Mage｜描述: 你发射的子弹有 50% 几率给予敌人 燃烧 效果，造成每秒 3 点伤害。｜机制: OnHitTrigger(triggerChance=0.5, actionTargetPlayer=0) → ApplyBurnAction(burnDamage=3)
- **快速换弹**  / Quick Hands｜数值: 换弹速度 +20%；射速 +5%
- **快速射击**  / Rapid Fire｜数值: 射速 +25%
- **死亡收割**  / Reaper Rounds｜数值: 子弹伤害 +20%；穿透 +1｜描述: 子弹将穿透死亡的敌人。｜前置: 大口径子弹、碎片迸发（任一）｜机制: InstantTrigger → ApplyPlayerBuffAction
- **灵能补给**  / Recharge｜数值: 拾取范围 +20%｜描述: 每次拾取经验时，有 10% 几率装填 1 发子弹。｜前置: 磁场（全部）｜机制: OnXPPickupTrigger(chanceToActivate=0.1) → RefillAmmoAction(refillAmount=1)
- **反射之术**  / Reflex｜数值: 移动速度 +15%｜描述: 你的闪避几率会因移动速度的增加而增加。｜前置: 敏捷之术、薄技在身（任一）｜机制: InstantTrigger → ApplyPlayerBuffAction
- **棱镜**  / Refraction｜描述: 子弹通过魔晶后弹射+2。｜前置: 魔晶（全部）｜机制: InstantTrigger → ModMagicLensBounceAction(additionalBounces=2)
- **再生**  / Regeneration｜描述: 每 90 秒恢复 1 点血量。｜前置: 暴怒、巨人（任一）｜机制: InstantTrigger → SpawnPrefabAction(amountToSpawn=1, randomizeRotation=0, maxAngle=0) → PeriodicTrigger(triggerIntervalSeconds=90) → SpawnPrefabAction(amountToSpawn=1, randomizeRotation=0, maxAngle=0)
- **业力**  / Ritual｜描述: 诅咒每杀死10个敌人，将会增加1%的子弹伤害。｜前置: 厄运、凋零（任一）｜机制: OnKillTrigger(anyDamageType=0, damageType=5, killsToTrigger=10) → ModStatAction
- **橡胶子弹**  / Rubber Bullets｜数值: 子弹弹射 +1；射速 +10%｜前置: 快速射击（全部）
- **跑动射击**  / Run and Gun｜数值: 射击时移动速度 +100%｜前置: 疾走（任一）〔原厂瑕疵：数据层前置=[疾走, 跑动射击自身]（任一），第二条边自环指向本词条，功能等价于「疾走（任一）」——非笔误，资产原文如此〕
- **鹰视**  / Saccade｜数值: 可视范围 +25%｜描述: 怒眸的攻击频率翻倍。｜前置: 凶光、魔瞳（任一）｜机制: InstantTrigger → ModGlareTickRateAction(visionTickSpeedMultiplierBonus=1)｜堆叠: InstantTrigger → ModGlareTickRateAction(visionTickSpeedMultiplierBonus=0.5)
- **镰刀大师**  / Scythe Mastery｜数值: 子弹伤害 +10%｜描述: 魔法镰刀的伤害会受子弹伤害加成影响。｜前置: 影子之刃、风暴之镰（任一）｜机制: InstantTrigger → ApplyPlayerBuffAction
- **站姿射击**  / Siege｜描述: 站立状态下射击，有 40% 几率不消耗子弹。｜前置: 轻型子弹、橡胶子弹（任一）｜机制: InstantTrigger → ApplyPlayerBuffAction
- **影子之刃**  / Shadowblade｜描述: 魔法镰刀 会对敌人施加诅咒。增加15% 的诅咒伤害。｜前置: 魔法镰刀（全部）｜机制: SummonOnHitTrigger(summonTypeID=Scythe, triggerChance=1) → ApplyCurse → InstantTrigger → ApplyPlayerBuffAction
- **冰封爆**  / Shatter｜描述: 受冰冻影响的敌人，在被杀死后会爆炸，并对附近的敌人造成相当于最大血量的7%伤害。｜前置: 冰冷支配、寒冰碎片（任一）｜机制: OnKillTrigger(anyDamageType=1, damageType=0, killsToTrigger=1) → ShatterFrozenAction(shatterPercentDamage=0.07)｜堆叠: OnKillTrigger(anyDamageType=1, damageType=0, killsToTrigger=1) → ShatterFrozenAction(shatterPercentDamage=0.05)
- **魔瞳**  / Sight Magic｜数值: 可视范围 +15%｜描述: 怒眸将附带子弹特效。｜前置: 怒眸（全部）｜机制: InstantTrigger → SetGlareOnHitAction
- **狙击手**  / Sniper｜数值: 弹道速度 +25%；子弹伤害 +15%｜前置: 瞄准（全部）
- **暖流**  / Soothing Warmth｜描述: 当你给予敌人 燃烧 效果时，有 0.5% 几率恢复 1 点血量。｜前置: 火焰新星、火焰精通（任一）｜机制: OnBurnTrigger(chanceToTrigger=0.0005) → HealPlayerAction(healAmount=1)
- **灵魂汲取**  / Soul Drain｜描述: 每用一个召唤杀死500个敌人，掉落一颗灵魂之心。｜前置: 魔法长矛（全部）｜机制: OnKillTrigger(anyDamageType=0, damageType=8, killsToTrigger=500) → SpawnPrefabAction(amountToSpawn=1, randomizeRotation=0, maxAngle=0)
- **灵力突破**  / Soul Expand｜描述: 获得一个灵魂之心。灵魂之心上限+2。｜前置: 灵力守护（全部）｜机制: InstantTrigger → SpawnPrefabAction(amountToSpawn=1, randomizeRotation=0, maxAngle=0) → InstantTrigger → IncreaseSoulHeartMaxAction(shpIncrease=2)
- **魂之骑士**  / Soul Knight｜描述: 每当获得1颗灵魂之心，魔法长矛造成额外15点伤害。｜前置: 灵魂汲取、神圣之矛（任一）｜机制: OnSHPGainedTrigger → ApplyPlayerBuffAction → InstantTrigger → SpawnPrefabAction(amountToSpawn=1, randomizeRotation=0, maxAngle=0)
- **灵魂之链**  / Soul Link｜描述: 获得1颗灵魂之心。当你失去1颗灵魂之心，附近的敌人失去80%的血量。该效果对BOSS无效｜前置: 灵力突破、灵魂之力（任一）｜机制: InstantTrigger → SpawnPrefabAction(amountToSpawn=1, randomizeRotation=0, maxAngle=0) → OnSHPLostTrigger → AreaTargetAction(range=15) → OnSHPLostTrigger → PlaySoundAction｜堆叠: InstantTrigger → SpawnPrefabAction(amountToSpawn=1, randomizeRotation=0, maxAngle=0) → OnSHPLostTrigger → AreaTargetAction(range=15)
- **灵魂之力**  / Soul-Powered｜描述: 每增加一个灵魂之心，子弹伤害增加+10%。｜前置: 灵力守护（全部）｜机制: InstantTrigger → ApplyPlayerBuffAction
- **灵力守护**  / Soul Shield｜描述: 获得一个灵魂之心。每90秒获得一个灵魂之心，上限为3个｜机制: InstantTrigger → SpawnPrefabAction(amountToSpawn=1, randomizeRotation=0, maxAngle=0) → PeriodicTrigger(triggerIntervalSeconds=90) → SpawnPrefabAction(amountToSpawn=1, randomizeRotation=0, maxAngle=0)
- **碎片迸发**  / Splinter｜描述: 敌人在死亡时会向周围发射 3 枚子弹。每枚子弹造成 10% 伤害。｜前置: 强力射击（全部）｜机制: OnKillTrigger(anyDamageType=1, damageType=0, killsToTrigger=1) → RadiallyShootBulletAction(bulletSpawnOffset=1, delayBetweenShots=0, numOfBullets=3)
- **首尾相应**  / Split Fire｜描述: 从你的背后额外射出一枚子弹。｜前置: 双发（全部）｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)
- **神圣守护**  / Stalwart Shield｜描述: 信仰守护 失效后将在 1 分钟后重新生成。｜前置: 神之祝福、神圣冲击（任一）｜机制: InstantTrigger → HolyShieldCDRAction(additionalCDR=1)
- **坚守阵地**  / Stand Your Ground｜数值: 每发弹丸数量 +2；射速 +25%；移动速度 -25%｜前置: 站姿射击、枪林弹雨（全部）
- **召唤自如**  / Summon Mastery｜数值: 召唤物伤害 +35%；召唤物攻击速度 +35%；子弹伤害 -35%｜前置: 复仇之灵、镰刀大师（全部）
- **以心证道**  / Sword and Shield｜描述: 当信仰守护失效时，每用惩戒杀死敌人就能减少1秒再生时间。｜前置: 信仰守护、圣灵（全部）｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)
- **瞄准**  / Take Aim｜数值: 弹道速度 +30%；扩散 -15
- **雷电训练**  / Thunderspawns｜数值: 召唤物攻击速度 +20%｜描述: 召唤物的攻击，有15%的几率降下闪电，造成22点伤害。｜前置: 狂暴（全部）｜机制: SummonOnHitTrigger(triggerChance=0.3) → ApplyThunderAction(damage=22)
- **薄技在身**  / Tiny｜数值: 闪避 +5%；角色体型 -25%｜前置: 闪避几率（全部）
- **太阳神**  / Titan｜数值: 最大血量 +2；移动速度 +25%；角色体型 +25%｜前置: 巨人、圣恩（全部）
- **驯龙高手**  / Trained Dragon｜描述: 你的 龙 每 60 秒增加 10% 攻击速度。该技能在 龙 尚未孵化时亦生效。｜前置: 龙卵（全部）｜机制: PeriodicTrigger(triggerIntervalSeconds=60) → ModShootingSummonAttackSpeed(SummonTypeID=Dragon, attackSpeedMod=0.1)
- **驯化**  / Trainer｜数值: 召唤物伤害 +30%｜前置: 魔法镰刀、魔法长矛、幽灵伙伴、龙卵（任一）
- **复仇之灵**  / Vengeful Ghost｜描述: 幽灵伙伴 每发弹丸数量 +1 。｜前置: 挚友、幽灵巫师（任一）｜机制: InstantTrigger → ModShootingSummonNumProjectilesAction(SummonTypeID=GhostFriend, addNumProjectiles=1)
- **生命力**  / Vitality｜数值: 最大血量 +1
- **现学现用**  / Watch and Learn｜数值: 拾取范围 +30%；可视范围 +25%｜前置: 磁场（全部）
- **风暴之镰**  / Windcutter｜数值: 移动速度 +10%｜描述: 魔法镰刀的伤害会受移速加成影响。｜前置: 魔法镰刀（全部）｜机制: InstantTrigger → ApplyPlayerBuffAction
- **风掣雷行**  / Windborne｜数值: 移动速度 +15%｜描述: 龙卷风伤害随着移动速度增加而增加。｜前置: 疾风之术（全部）｜机制: InstantTrigger → ApplyPlayerBuffAction
- **凋零**  / Wither｜描述: 诅咒将造成额外30%的伤害。｜前置: 邪道（全部）｜机制: InstantTrigger → ApplyPlayerBuffAction

### 2. 恶魔交易池（DevilDealPowerupProfile，12 条）
- **弹射之书**  / Tome of Elasticity｜数值: 子弹弹射 +2；子弹伤害 -25%
- **闪电之书**  / Tome of Electro｜数值: 换弹速度 +25%；子弹伤害 -15%｜描述: 发射最后一颗弹药时，对附近的敌人召唤闪电，造成22 点伤害。｜机制: OnLastAmmoTrigger → AreaTargetAction(range=6)
- **元素之书**  / Tome of Elements｜描述: 燃烧 、 闪电 和 冰冻 造成的伤害增加 35% 。｜机制: InstantTrigger → ApplyPlayerBuffAction → InstantTrigger → ApplyPlayerBuffAction → InstantTrigger → ModFreezeDurationAction(freezeDurationMutli=0.35)
- **玻璃之书**  / Tome of Glass｜数值: DodgeCapMod -100%｜描述: 造成的所有伤害都是双倍。但受到任何伤害会立即死亡。｜机制: InstantTrigger → ApplyPlayerBuffAction → OnPlayerHurtTrigger → KillPlayerAction(affectChampions=0)
- **坚韧之书**  / Tome of Might｜数值: 最大血量 +1｜描述: 生命上限增加1，所有伤害增加 2。｜机制: InstantTrigger → ApplyPlayerBuffAction
- **力量之书**  / Tome of Power｜数值: 子弹伤害 +50%；子弹大小 +100%；穿透 +1；射速 -25%；最大血量 -1
- **狂热之书**  / Tome of Rage｜数值: 射速 +66%；扩散 +60；子弹伤害 -50%；击退 -95%｜描述: 3倍弹匣上限。｜机制: InstantTrigger → TripleBaseAmmoAction
- **敏捷之书**  / Tome of Speed｜数值: 移动速度 +50%；最大血量 -1
- **静止之书**  / Tome of Stillness｜数值: 射击时移动速度 -100%；子弹伤害 +100%；子弹大小 +100%；每发弹丸数量 +1
- **召唤之书**  / Tome of Summoning｜数值: 召唤物伤害 +50%；召唤物攻击速度 +50%；换弹速度 -50%
- **活力之书**  / Tome of Vitality｜数值: 最大血量 +4；闪避 -25%
- **疾风之书**  / Tome of Wind｜描述: 所有伤害随着移动速度的增加而增加。所有伤害会减少15%。｜机制: InstantTrigger → ApplyPlayerBuffAction → InstantTrigger → ApplyPlayerBuffAction

### 3. 角色专属池（13 角色 × 3 条）

**Abby 专属：**
- **艾比：子弹风暴**  / Abby: Bullet Storm｜数值: 每发弹丸数量 +2；射速 -30%；扩散 +40
- **艾比：倾泻**  / Abby: Make It Rain｜描述: 艾比的特殊技能发射速度翻倍。｜机制: InstantTrigger → AbbySpecialCDR(shotCDR=1)
- **风之力**  / Abby: Whirlwind｜描述: 换弹后，增加35% 移动速度和换弹速度，持续2 秒。｜机制: OnReloadTrigger → ApplyPlayerBuffAction

**Dasher 专属：**
- **黛雪儿：鹿之友**  / Dasher: Deer Friend｜描述: 召唤1只麋鹿，会造成50%鹿形态的伤害。｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1) → InstantTrigger → ApplyPlayerBuffAction｜堆叠: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)
- **黛雪儿：虐雪**  / Dasher: Hail Bringer｜描述: 鹿形态，会自动射击雪球，造成25%鹿形态的伤害。｜机制: InstantTrigger → DasherSpecialProjectileAction
- **自然祝福**  / Nature's Blessing｜数值: 角色体型 +50%；移动速度 +30%；召唤物伤害 +30%

**Diamond 专属：**
- **黛蒙德：狂怒**  / Diamond: Berserk｜描述: 受伤后，永久增加10% 射速和换弹速度。｜机制: OnPlayerHurtTrigger → ModStatAction
- **黛蒙德：倍化**  / Diamond: Bulk Up｜描述: 受到治疗后，永久增加15% 子弹伤害和子弹大小。｜机制: OnPlayerHealTrigger → ModStatAction
- **黛蒙德：不屈意志**  / Diamond: Strong Will｜描述: 当黛蒙德的血量低于等于半血时，子弹穿透+2 ，击退+25% 。｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)

**Hastur 专属：**
- **哈斯塔：深渊呼唤**  / Hastur: Call of the Abyss｜描述: 召唤触手数量是原来的 2倍｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)
- **哈斯塔：邪恶狂热**  / Hastur: Frenzy｜描述: 哈斯塔触手攻击频率是原来的2倍。｜机制: InstantTrigger → ModShootingSummonAttackSpeed(SummonTypeID=Tentacle, attackSpeedMod=1)
- **哈斯塔：粉碎重击**  / Hastur: Smash｜描述: 哈斯塔触手造成30点额外伤害。｜机制: InstantTrigger → ModHitboxSummonBaseDamageAction(SummonTypeID=Tentacle, baseDamageMod=30)

**Hina 专属：**
- **阳菜：影子强化**  / Hina: Enhanced Shadow｜描述: 影子会以3倍速度起舞。｜机制: InstantTrigger → ModShootingSummonAttackSpeed(SummonTypeID=ShadowClone, attackSpeedMod=2)
- **阳菜：暗影冲击**  / Hina: Hidden Blade｜描述: 阳菜在冲刺中获得无敌效果，并对冲刺路径上的敌人造成100%子弹伤害。｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)
- **阳菜：快速拔枪**  / Hina: Maneuver｜描述: 阳菜会在冲刺后自动换弹。｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)

**Katana 专属：**
- **卡坦娜：火焰之刃**  / Katana: Fire Edge｜描述: 50% 的几率造成每秒 6 点的 燃烧 伤害。魔法剑 可触发命中效果。｜机制: OnHitTrigger(triggerChance=0.5, actionTargetPlayer=0) → ApplyBurnAction(burnDamage=6) → SummonOnHitTrigger(summonTypeID=MagicSword, triggerChance=1) → TriggerOnHitAction
- **卡坦娜：剑术大师**  / Katana: Sword Mastery｜数值: 子弹伤害 +40%｜描述: 魔法剑的伤害随着子弹伤害加成而增加。｜机制: InstantTrigger → ApplyPlayerBuffAction
- **卡坦娜：千刃之舞**  / Katana: Thousand Blades｜描述: 换弹后，额外召唤一把魔法剑。｜机制: OnReloadTrigger → AttachPrefabToPlayerAction(amountToAttach=1)

**Lilith 专属：**
- **莉莉丝：双生巫术**  / Lilith: Necromancer｜描述: 敌人死后，莉莉丝会召唤一个额外的灵魂。｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)
- **莉莉丝：踏骸而行**  / Lilith: Necrophile｜描述: 杀死敌人后，移动速度+35%，持续1秒。｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)
- **莉莉丝：不死军团**  / Lilith: Undead Army｜数值: 召唤物伤害 +35%；召唤物攻击速度 +35%

**Luna 专属：**
- **核裂变**  / Cosmic Burst｜描述: 黑洞消失时，会迸发出3颗造成50%伤害的子弹。｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)
- **核聚变**  / Implosion｜描述: 黑洞消失时，会造成子弹伤害。｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)
- **双子星**  / Parallel Star｜描述: 会同时在你的身后创造一个额外的黑洞。｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)

**Raven 专属：**
- **瑞文：乌鸦群飞**  / Raven: Flock of Crows｜描述: 召唤额外一只乌鸦。 乌鸦造成的伤害等于子弹伤害。｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1) → SummonOnHitTrigger(summonTypeID=Crow, triggerChance=1) → DealBulletDamageAction(damageType=8, damageMulti=1)
- **瑞文：暗影相随**  / Raven: Shadow Affinity｜数值: 射速 -10%｜描述: 诅咒伤害+75%｜机制: InstantTrigger → ModCurseDamageAction(damageMultiMod=0.75)
- **瑞文：暗影烈焰**  / Raven: Shadow Flame｜描述: 释放 诅咒 同时燃烧 敌人，燃烧伤害等于诅咒的35%   。｜机制: OnCurseTrigger(chanceToTrigger=1) → ApplyBurnEqualToCurseDamageAction(damageMultiplier=0.35)

**Scarlett 专属：**
- **斯嘉丽：不灭烈焰**  / Scarlett: Lasting Flame｜描述: 燃烧的持续时间延长1倍。｜机制: InstantTrigger → ModBurnDurationAction(burnDurationMulti=1)
- **斯嘉丽：火焰亲和**  / Scarlett: Pyro Affinity｜数值: 子弹伤害 -25%｜描述: 燃烧伤害+67%.｜机制: InstantTrigger → ApplyPlayerBuffAction
- **斯嘉丽：致命灼伤**  / Scarlett: Pyromaniac｜描述: 每当斯嘉丽点燃敌人时，射速+10%，换弹将重置效果。｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)

**Shana 专属：**
- **夏娜：飞升**  / Shana: Ascension｜描述: 3个光环碎片会出现在升级选项里，收集3个碎片即可合成夏娜的光环。｜机制: InstantTrigger → AddPerksToPoolAction
- **夏娜：快速学习**  / Shana: Quick Learner｜描述: 经验获取+40%。｜机制: InstantTrigger → AddToXPMultiplierAction(xpMultiplier=0.4)
- **夏娜：专家**  / Shana: Specialize｜描述: 下一个升级能力获得3倍效果。｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)

**Spark 专属：**
- **花火：电力汲取**  / Spark: Charged Up｜描述: 每第三次闪电，将造成双倍伤害，并装填1发子弹。｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)
- **花火：离子火花**  / Spark: Electrical Fire｜描述: 闪电会同时点燃敌人，造成每秒3点伤害。｜机制: InstantTrigger → AttachPrefabToPlayerAction(amountToAttach=1)
- **花火：雷电亲和**  / Spark: Electro Affinity｜数值: 子弹伤害 -25%｜描述: 闪电伤害++50%.｜机制: InstantTrigger → ApplyPlayerBuffAction

**Yuki 专属：**
- **寒风刺骨**  / Brittle｜描述: 冰冻敌人造成额外30%伤害。｜机制: InstantTrigger → ApplyPlayerBuffAction
- **翩翩飞舞**  / Butterfly Dance｜描述: 冰霜蝴蝶的冰冻和攻击频率加倍｜机制: InstantTrigger → ProjectileOnShootModAction(tagName=FrostMothGenerator, additionalProjectiles=0, periodicDamageFrequencyRateIncrease=2)
- **成双成对**  / Pair Up｜描述: 射出额外一只冰霜蝴蝶｜机制: InstantTrigger → ProjectileOnShootModAction(tagName=FrostMothGenerator, additionalProjectiles=1, periodicDamageFrequencyRateIncrease=1)

### 4. 夏娜光环系（运行时注入，4 件）
不在任何静态池里——由专属词条「夏娜：飞升」（InstantTrigger → AddPerksToPoolAction）在局内临时加入升级池，集齐 3 碎片合成光环。
- **光环碎片 #1**  / Halo Piece #1｜描述: 收集3个光环碎片，来合成夏娜的光环。｜机制: InstantTrigger → IncrementHaloPieceAction
- **光环碎片 #2**  / Halo Piece #2｜描述: 收集3个光环碎片，来合成夏娜的光环。｜机制: InstantTrigger → IncrementHaloPieceAction
- **光环碎片 #3**  / Halo Piece #3｜描述: 收集3个光环碎片，来合成夏娜的光环。｜机制: InstantTrigger → IncrementHaloPieceAction
- **夏娜的光环**  / Shana's Halo｜数值: 射速 +50%；换弹速度 +50%；可视范围 +75%

## 二、符文树（RuneData，24 枚）
行解锁规则（RuneRow 门槛）：第 1 行 0 级起售；第 2 行需符文总级 5；第 3 行需 10；第 4 行需 15。每级花费一致，上限 5 级。
- **敏捷**｜每级 3150 点｜每级闪避几率 +2%。闪避几率上限为 60%。
- **迅捷**｜每级 1350 点｜射速和换弹速度将提升（+2%/阶）。
- **虔诚**｜每级 6300 点｜开局获得能力“信仰守护”，每阶将减少5秒“信仰守护”的再生时间.
- **魂身**｜每级 12800 点｜每300秒获得一颗灵魂之心，上限为3。每升1级，灵魂之心上限+1
- **韵律**｜每级 12800 点｜每第3发子弹，会发射一颗能穿透所有敌人的大号子弹，并造成额外的子弹伤害（+20%/阶）。
- **近战**｜每级 3150 点｜可视范围内的敌人受到更多伤害（+3%/阶）。
- **勇气**｜每级 1350 点｜换弹速度提升（+2%/阶），换弹后可击退敌人。
- **独宠**｜每级 12800 点｜当你只有1个召唤时，其伤害和攻速将提升（+10%/阶）。
- **元素射击**｜每级 3150 点｜造成50次燃烧或者冰冻后，射速和换弹速度将提升50%，持续1秒（+1秒/阶）
- **虚无**｜每级 12800 点｜每50杀，你的枪会进入“虚无”状态，射击不会消耗子弹，持续时间每阶增加2秒。
- **玻璃大炮**｜每级 6300 点｜半血开始游戏，子弹伤害和射速将提升（+5%/阶）。
- **成长**｜每级 12800 点｜对局中，每升5级，恢复1点生命值，经验获取提升（+4%/阶）。
- **枪之烙印**｜每级 6300 点｜每10秒召唤一个印记，几秒延迟后，会射出6枚子弹，伤害等同于10%子弹伤害，每阶减少1秒CD。
- **以战养战**｜每级 6300 点｜每击杀1500个敌人，掉落1颗心，每升1阶减少100阈值。
- **动力转换**｜每级 3150 点｜拾取经验后，获得1秒移速提升（+7%/阶）。
- **秘术**｜每级 1350 点｜你的子弹有几率点燃或者冰冻敌人（+2%/阶）。
- **力量**｜每级 1350 点｜子弹和召唤伤害将提升（+2%/阶）。
- **先知**｜每级 6300 点｜每级闪避几率上限 +3%。
- **冲击守卫**｜每级 3150 点｜召唤2个冲击守卫，每10秒会击退附近敌人，每阶减少1秒CD。
- **余震**｜每级 3150 点｜在射出最后一发子弹后，对周围敌人造成20%的子弹伤害（+20%/阶）。
- **坚毅**｜每级 1350 点｜当你的血量低于等于半血时，射速和击退距离将提升（+3%/阶）
- **警戒**｜每级 1350 点｜可视范围和拾取范围扩大（+3%/阶）。
- **蔓延**｜每级 6300 点｜当敌人死亡时处于点燃或者冰冻状态，有几率（+5%/阶）将状态传染给附近的敌人。
- **风盾**｜每级 12800 点｜获得一个可以阻挡敌方射弹的风盾。风盾在 10 秒后重新充电。每级充电时间减少 1 秒。

## 三、点数解锁链（TitleScreen 直读，26 项）
黑魂点数购买/自动解锁；0=初始免费。地图 Temple/PumkinPatch 随黑暗等级 1 自动解锁（UnlockAtDarkness，darknessReq=1）。
**初始免费：** Temple、PumkinPatch、Shana、SporeGun、Hastur、Raven、Revolver

**需购买：**
- GrenadeLauncher：3150 点
- MagicBow：3150 点
- FlameCannon：3150 点
- Abby：3150 点
- Yuki：3150 点
- BatGun：3150 点
- CycloneSword：3150 点
- Crossbow：3150 点
- Hina：3150 点
- Katana：3150 点
- Lilith：3150 点
- DualSMGs：3150 点
- Dasher：3150 点
- SalvoKnife：3150 点
- Spark：3150 点
- Luna：3150 点
- Scarlett：3150 点
- Diamond：1350 点
- Shotgun：1350 点

## 四、武器库（GunData，11 原型）＋进化线
- **BatGunData**：伤18，射CD0.5，弹容12，装填1.5，弹数1，散布60，击退2，弹速15，跳1，误10｜进化：狱火蝙蝠、暗影蝙蝠、嗜血蝙蝠
- **CrossbowData**：伤20，射CD0.15，弹容1，装填1，弹数1，击退5，弹速40，穿1｜进化：量子螺栓、快速换弹、疾风之箭
- **DualSMGsData**：伤8，射CD0.25，弹容24，装填2，弹数1，散布10，击退1，弹速10，误10｜进化：火力载荷、闪电弹匣、冰雹暴击
- **FlameCannon**：伤3，射CD0.15，弹容12，装填1.6，弹数1，散布15，击退2，弹速15，穿999，误30｜进化：燎原之火、火焰流星、超频效应
- **GrenadeLauncherData**：伤60，射CD0.35，弹容6，装填1.5，弹数1，击退2，弹速25，误10｜进化：防爆之盾、集束炸弹、汽油炸弹
- **MagicBowData**：伤16，射CD0.3，弹容4，装填1.2，弹数1，击退0.5，弹速15，穿1，误5｜进化：神箭召唤、炸弹魔箭、雷霆万钧
- **RevolverData**：伤20，射CD0.25，弹容6，装填1，弹数1，击退2，弹速15，误10｜进化：暴击之威、弹射强化、首尾齐射
- **SalvoKnivesData**：伤20，射CD0.6，弹容12，装填0.6，弹数1，散布-10，击退2，弹速25｜进化：千刀飞舞、花刀乱舞、疾风之刃
- **ShotgunData**：伤10，射CD0.2，弹容2，装填1，弹数4，散布45，击退1，弹速20，穿1，误10｜进化：近战射击、腹背御敌、蓄力爆射
- **SporeGunData**：伤18，射CD0.2，弹容10，装填0.8，弹数1，击退1，弹速15，误10｜进化：魔法喷雾、强力喷雾、喷射急流
- **SwordData**：伤20，射CD0.25，弹容8，装填1，弹数1，击退2，弹速20，穿999，误10｜进化：死神镰刀、神光之刃、风武之刃

### 进化详情（GunEvolution，33）
- **神箭召唤**｜魔羽 射出去的箭在撞击时不会造成伤害，但在返回时会造成 3 倍的伤害。｜枪体: ArrowCallerGun
- **防爆之盾**｜数值: 子弹大小 +25%｜对所有爆炸免疫。｜枪体: BlastShieldGun
- **炸弹魔箭**｜魔羽 射出去后不再返回，但在换弹时爆炸并造成 3 倍伤害。｜枪体: BombArrowGun
- **近战射击**｜数值: 子弹伤害 +200%；每发弹丸数量 +2；穿透 +2；子弹大小 +200%；扩散 +50｜增加伤害但减少子弹的射程。｜枪体: CloseQuartersGun
- **集束炸弹**｜榴弹爆炸分裂成 5 颗小型榴弹，各造成 20% 的子弹伤害。｜枪体: ClusterBombGun
- **燎原之火**｜每消灭3个敌人就会在地上留下燎原之火造成燃烧，每秒伤害为3。｜枪体: CombustionGun
- **腹背御敌**｜数值: 弹匣容量 +2｜额外获得一把 散弹枪 在身后射击。｜枪体: DualWieldGun
- **火力载荷**｜子弹有 20% 几率在小范围内造成 燃烧 ，每秒伤害为6 。｜枪体: FireyPayloadGun
- **闪电弹匣**｜每 10次射击发射一波雷电，各造成 22 点伤害。｜枪体: FlashMagGun
- **蓄力爆射**｜数值: 每发弹丸数量 -100%；子弹大小 +500%｜霰弹枪只能发射一发子弹，每增加一颗子弹，子弹伤害增加50% 。｜枪体: FocusedBlastGun
- **冰雹暴击**｜你的子弹有 10% 几率造成冰冻。子弹对冰冻 敌人造成额外的400%伤害。｜枪体: HailShotGun
- **暴击之威**｜子弹有 30% 的几率造成 3 倍伤害。｜枪体: HeadshotGun
- **狱火蝙蝠**｜你的子弹有 50% 几率造成 燃烧 ，每秒伤害为3 。 燃烧 伤害随召唤伤害增加而增加。｜枪体: HellfireGun
- **喷射急流**｜数值: 射速 +20%｜增加子弹射程。｜枪体: JetStreamGun
- **魔法喷雾**｜孢子花触发命中效果。｜枪体: MagicSprayerGun
- **火焰流星**｜火焰炮 射速降低，基础伤害增加至 30 。 燃烧伤害随子弹伤害增加而增加。｜枪体: MeteorGun
- **汽油炸弹**｜数值: 子弹大小 +30%；弹道速度 -30%｜子弹触发燃烧效果，每秒伤害为子弹伤害的 50% 。｜枪体: NapalmGun
- **超频效应**｜当不在射击状态且尚有余弹时，火焰炮将快速换弹。当弹药少于最大弹药的75%时，火焰炮的换弹速度将大幅度降低，燃烧伤害增加2倍｜枪体: OverheatGun
- **强力喷雾**｜孢子花的伤害随着子弹伤害的增加而增加。｜枪体: PowerSprayerGun
- **量子螺栓**｜当子弹到达屏幕边界时，将会从屏幕的对面直线射回来。｜枪体: QuantumBoltGun
- **快速换弹**｜十字弩充能速度大大提高。｜枪体: QuickLoadGun
- **暗影蝙蝠**｜你的子弹有 50% 造成诅咒。 诅咒伤害随召唤伤害增加而增加。｜枪体: ShadowBatGun
- **死神镰刀**｜换弹完成后，进行一次巨大的旋转攻击，造成 4 倍子弹伤害并施加诅咒。｜枪体: SwordOfDeathGun
- **神光之刃**｜数值: 最大血量 +1｜旋风神剑有50%的几率对击中的敌人造成20点惩戒伤害。｜枪体: SwordOfLightGun
- **风武之刃**｜数值: 移动速度 +30%｜旋风神剑的伤害随移动速度增加而增加。｜枪体: SwordOfWindGun
- **千刀飞舞**｜数值: 弹匣容量 +999；移动速度 +50%｜枪体: ThousandKnivesGun
- **雷霆万钧**｜魔羽 射出去的箭在返回时有 20% 几率召唤闪电 造成 22 点伤害。｜枪体: ThunderCallerGun
- **花刀乱舞**｜数值: 子弹弹射 +1｜子弹 穿透 切换为 弹射。｜枪体: TrickKnifeGun
- **弹射强化**｜数值: 子弹弹射 +1｜子弹在每次弹射后造成的伤害增加 20%。｜枪体: TrickshotGun
- **嗜血蝙蝠**｜数值: 最大血量 +1｜每消灭 200 个 个敌人，掉落一个治疗物品。｜枪体: VampiricGun
- **首尾齐射**｜第一个和最后一个子弹发射时会额外发射3 颗子弹。｜枪体: VolleyGun
- **疾风之箭**｜数值: 移动速度 +25%；射击时移动速度 +100%｜子弹的伤害随着移动速度的增加而增加。｜枪体: WindBoltGun
- **疾风之刃**｜数值: 移动速度 +30%｜齐射之刃的伤害随移动速度增加而增加。｜枪体: WindKnifeGun

## 五、角色（CharacterData，13）
- **艾比**：初始 HP 4｜专属池 AbbyPowerups：艾比：子弹风暴、艾比：倾泻、风之力
- **黛雪儿**：初始 HP 2｜专属池 DasherPowerups：黛雪儿：鹿之友、黛雪儿：虐雪、自然祝福
- **黛蒙德**：初始 HP 7｜专属池 DiamondPowerups：黛蒙德：狂怒、黛蒙德：倍化、黛蒙德：不屈意志
- **哈斯塔**：初始 HP 4｜专属池 HasturPowerups：哈斯塔：深渊呼唤、哈斯塔：邪恶狂热、哈斯塔：粉碎重击
- **阳菜**：初始 HP 3｜专属池 HinaPowerups：阳菜：影子强化、阳菜：暗影冲击、阳菜：快速拔枪
- **卡坦娜**：初始 HP 4｜专属池 KatanaPowerups：卡坦娜：火焰之刃、卡坦娜：剑术大师、卡坦娜：千刃之舞
- **莉莉丝**：初始 HP 4｜专属池 LilithPowerups：莉莉丝：双生巫术、莉莉丝：踏骸而行、莉莉丝：不死军团
- **露娜**：初始 HP 4｜专属池 LunaPowerups：核裂变、核聚变、双子星
- **瑞文**：初始 HP 3｜专属池 RavenPowerups：瑞文：乌鸦群飞、瑞文：暗影烈焰、瑞文：暗影相随
- **斯嘉丽**：初始 HP 3｜专属池 ScarlettPowerups：斯嘉丽：不灭烈焰、斯嘉丽：火焰亲和、斯嘉丽：致命灼伤
- **夏娜**：初始 HP 4｜专属池 ShanaPowerups：夏娜：飞升、夏娜：快速学习、夏娜：专家
- **花火**：初始 HP 3｜专属池 SparkPowerups：花火：电力汲取、花火：离子火花、花火：雷电亲和
- **有希**：初始 HP 3｜专属池 YukiPowerups：寒风刺骨、翩翩飞舞、成双成对

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Plugins;
using FarseerPhysics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace ProgrammableController
{
    /// <summary>
    /// 火控雷达：以自身为原点扫描半径内的目标，输出最近目标的方位角/距离/相对坐标。
    /// 角度和炮塔一致：0°=右，90°=下（世界坐标），可以直接接炮塔的 position_in。
    ///
    /// 直接控制炮塔（AimTag）时，瞄准和潜望镜（Controller）走同一套几何：
    ///   - 从炮塔的“炮管转轴”（GetTransformedBarrelWorldPosition）而不是物品中心计算方位；
    ///   - 每帧更新角度（目标搜索仍按 ScanInterval），炮管不再一秒跳 10 次；
    ///   - 按当前装填弹药的初速做提前量（和 Turret.CrewAIOperate 的预瞄一致）；
    ///   - 有人在用潜望镜操作这门炮时自动让开，不和手动瞄准打架；
    ///   - 目标切换带迟滞，避免两个目标距离接近时炮管来回甩。
    /// </summary>
    public sealed class RadarComponent : ItemComponent
    {
        private struct AimSlot
        {
            public Item Item;
            public Turret Turret;
            public Connection Port;
            public List<Controller> Controllers;
        }

        [Editable]
        [Serialize(1000f, IsPropertySaveable.Yes, "Detection radius (world units).")]
        public float Radius { get; set; }

        [Editable]
        [Serialize(true, IsPropertySaveable.Yes, "Detect monsters.")]
        public bool DetectMonsters { get; set; }

        [Editable]
        [Serialize(false, IsPropertySaveable.Yes, "Detect humans.")]
        public bool DetectHumans { get; set; }

        [Editable]
        [Serialize(0.1f, IsPropertySaveable.Yes, "Target scan interval in seconds. Aiming itself runs every frame.")]
        public float ScanInterval { get; set; }

        [Editable]
        [Serialize(0f, IsPropertySaveable.Yes, "Sector start angle (deg, 0=right, 90=down).")]
        public float MinAngle { get; set; }

        [Editable]
        [Serialize(360f, IsPropertySaveable.Yes, "Sector end angle (deg).")]
        public float MaxAngle { get; set; }

        [Editable]
        [Serialize(false, IsPropertySaveable.Yes, "Keep the current target until it dies or leaves the sector/radius.")]
        public bool KeepTarget { get; set; }

        [Editable]
        [Serialize(0.2f, IsPropertySaveable.Yes, "If a new target appears, only switch to it when it is at least this much closer (0 = always take the nearest).")]
        public float TargetSwitchMargin { get; set; }

        [Editable]
        [Serialize(true, IsPropertySaveable.Yes, "Use the submarine center as the origin instead of the item position.")]
        public bool UseSubCenter { get; set; }

        [Editable]
        [Serialize("turret", IsPropertySaveable.Yes, "Automatically aim all turrets with this tag on the same submarine (empty = off).")]
        public string AimTag { get; set; }

        [Editable]
        [Serialize(true, IsPropertySaveable.Yes, "Aim turrets every frame at the current target (smooth tracking).")]
        public bool AimEveryFrame { get; set; }

        [Editable]
        [Serialize(true, IsPropertySaveable.Yes, "Predict where the target will be when the projectile arrives (uses the loaded ammo's launch impulse).")]
        public bool LeadTargets { get; set; }

        [Editable]
        [Serialize(true, IsPropertySaveable.Yes, "Skip turrets that a player or AI is currently operating through a periscope (their own aiming wins).")]
        public bool IgnoreManuallyOperated { get; set; }

        [Editable]
        [Serialize(-1f, IsPropertySaveable.Yes, "Debug: send this fixed angle to every turret instead of the real bearing (-1 = off).")]
        public float AimTestAngle { get; set; }

        [Editable]
        [Serialize(false, IsPropertySaveable.Yes, "Debug: print aim targets to the console.")]
        public bool DebugAim { get; set; }

        /// <summary>Deprecated: the aim angle is world-space, like the periscope's. Kept so old saves still load.</summary>
        [Editable]
        [Serialize(0, IsPropertySaveable.Yes, "Deprecated (angle is world-space). 0 = world angle, 1 = subtract submarine heading. No longer used.")]
        public int AimFrame { get; set; }

        [Editable]
        [Serialize(0f, IsPropertySaveable.Yes, "Constant angle offset added to every turret aim (calibration).")]
        public float AimOffsetDegrees { get; set; }

        [Editable]
        [Serialize("", IsPropertySaveable.Yes, "Per-item-type angle offsets, e.g. doublecoilgunAFS:90,railgunAFS:90")]
        public string AimOffsetsByType { get; set; }

        [Editable]
        [Serialize(false, IsPropertySaveable.Yes, "Legacy option: same as turning on BlacklistInsideHulls with BlacklistOwnSubOnly.")]
        public bool IgnoreSameSub { get; set; }

        [Editable]
        [Serialize(true, IsPropertySaveable.Yes, "Blacklist targets that are inside a submarine hull. External turrets cannot hit them (the hull blocks the shot), but AoE warheads still damage them.")]
        public bool BlacklistInsideHulls { get; set; }

        [Editable]
        [Serialize(false, IsPropertySaveable.Yes, "Only blacklist targets inside our own submarine (off = inside any submarine).")]
        public bool BlacklistOwnSubOnly { get; set; }

        [Editable]
        [Serialize("", IsPropertySaveable.Yes, "Always blacklist these names/species/identifiers. Comma/semicolon separated substrings, case-insensitive, e.g. terminalcell,白细胞")]
        public string BlacklistNames { get; set; }

        [Editable]
        [Serialize(true, IsPropertySaveable.Yes, "Automatically refill the linked turret loaders (effectively infinite ammo).")]
        public bool InfiniteAmmo { get; set; }

        [Editable]
        [Serialize("railgun", IsPropertySaveable.Yes, "Only refill turrets whose prefab identifier contains one of these comma-separated strings (empty = all).")]
        public string InfiniteAmmoFilter { get; set; }

        private float timer;
        private float debugTimer;
        private bool enabled = true;
        private readonly List<Character> found = new List<Character>();
        private readonly List<AimSlot> aimSlots = new List<AimSlot>();
        private Character currentTarget;
        private readonly Dictionary<string, string> lastSent = new Dictionary<string, string>();
        private readonly Dictionary<Turret, float> projectileSpeeds = new Dictionary<Turret, float>();
        private readonly Dictionary<ItemContainer, ItemPrefab> ammoPrefabs = new Dictionary<ItemContainer, ItemPrefab>();
        private readonly HashSet<ItemComponent> configuredLineDrawers = new HashSet<ItemComponent>();
        private float ammoTimer;
        private Character signalSender;

        // ---- 黑名单 ----
        private struct BlacklistEntry
        {
            public string Name;
            public string Reason;
            public int Count;
        }

        private const string ReasonName = "名单";
        private const string ReasonTemp = "临时";
        private const string ReasonSameSub = "本艇";
        private const string ReasonInsideHull = "舱内";

        private readonly List<BlacklistEntry> blacklistSummary = new List<BlacklistEntry>();
        private readonly HashSet<Character> tempBlacklist = new HashSet<Character>();
        private readonly List<string> blacklistNameParts = new List<string>();
        private int blacklistCount;
        private float blacklistLogTimer;
        private float targetDistance;

        // ---- 界面 ----
        private GUIFrame builtFrame;
        private GUITextBlock statusText;
        private GUITextBox manualBox;
        private GUITickBox insideTick;
        private GUITickBox ownTick;
        private GUIButton blackTargetButton;

        public RadarComponent(Item item, ContentXElement element) : base(item, element)
        {
            IsActive = true;
            CanBeSelected = true;
        }

        public override void ReceiveSignal(Signal signal, Connection connection)
        {
            base.ReceiveSignal(signal, connection);
            if (connection.Name == "enable_in")
            {
                enabled = signal.value != "0";
            }
        }

        public override void Update(float deltaTime, Camera cam)
        {
            base.Update(deltaTime, cam);
            if (!enabled)
            {
                currentTarget = null;
                ClearOutputs();
                ClearBlacklistOutputs();
                return;
            }

            if (debugTimer > 0f) debugTimer -= deltaTime;
            if (blacklistLogTimer > 0f) blacklistLogTimer -= deltaTime;

            // 目标搜索按 ScanInterval 跑（不必每帧遍历所有角色）。
            timer -= deltaTime;
            if (timer <= 0f)
            {
                timer = Math.Max(0.02f, ScanInterval);
                ScanTargets();
            }

            // 瞄准则每帧都跑：炮塔拿到连续角度，而不是 10Hz 的台阶。
            UpdateAim();

            if (InfiniteAmmo) RefillAmmo(deltaTime);
        }

        /// <summary>刷新目标列表/炮塔列表，并选出当前目标（带迟滞）。</summary>
        private void ScanTargets()
        {
            found.Clear();
            projectileSpeeds.Clear();
            blacklistSummary.Clear();
            tempBlacklist.RemoveWhere(c => c == null || c.Removed || c.IsDead);
            ParseBlacklistNames();

            Submarine ownSub = ResolveSub();
            RefreshAimSlots(ownSub);
            signalSender = FindBestCrew(ownSub);

            Vector2 origin = GetOrigin(ownSub);
            float radiusSq = Radius * Radius;
            bool insideRule = BlacklistInsideHulls || IgnoreSameSub;
            bool ownSubOnly = BlacklistOwnSubOnly || IgnoreSameSub;

            foreach (Character c in Character.CharacterList)
            {
                if (c == null || c.Removed || c.IsDead) continue;
                if (c.IsHuman ? !DetectHumans : !DetectMonsters) continue;
                if (Vector2.DistanceSquared(origin, c.WorldPosition) > radiusSq) continue;
                if (!InSector(origin, c.WorldPosition)) continue;

                string reason = GetBlacklistReason(c, ownSub, insideRule, ownSubOnly);
                if (reason != null)
                {
                    AddBlacklistEntry(c, reason);
                    continue;
                }
                found.Add(c);
            }

            blacklistCount = 0;
            foreach (BlacklistEntry entry in blacklistSummary) blacklistCount += entry.Count;
            SortBlacklistSummary();
            SendBlacklistOutputs();
            LogBlacklist(ownSub);

            if (found.Count == 0)
            {
                currentTarget = null;
                ClearOutputs();
                return;
            }

            Character nearest = null;
            float bestDistSq = float.MaxValue;
            foreach (Character c in found)
            {
                float d = Vector2.DistanceSquared(origin, c.WorldPosition);
                if (d < bestDistSq) { bestDistSq = d; nearest = c; }
            }

            // 迟滞：当前目标还活着且没超出扇区/半径时，只有新目标明显更近才切换。
            if (KeepTarget && currentTarget != null && found.Contains(currentTarget))
            {
                nearest = currentTarget;
                bestDistSq = Vector2.DistanceSquared(origin, currentTarget.WorldPosition);
            }
            else if (currentTarget != null && found.Contains(currentTarget) && nearest != currentTarget)
            {
                float currentDistSq = Vector2.DistanceSquared(origin, currentTarget.WorldPosition);
                float margin = MathHelper.Clamp(TargetSwitchMargin, 0f, 0.9f);
                float threshold = currentDistSq * (1f - margin) * (1f - margin);
                if (bestDistSq > threshold) nearest = currentTarget;
            }

            currentTarget = nearest;
            bestDistSq = Vector2.DistanceSquared(origin, nearest.WorldPosition);

            Vector2 pos = nearest.WorldPosition;
            float dx = pos.X - origin.X;
            float dy = pos.Y - origin.Y;
            // 炮塔的 BarrelRotation 是“屏幕角度”（0=右，90=下），等于 -atan2(dy, dx)。
            // 直接用 atan2 会上下镜像——这是之前瞄准一直不对的根因。
            double angle = -Math.Atan2(dy, dx) * 180.0 / Math.PI;
            double distance = Math.Sqrt(bestDistSq);
            targetDistance = (float)distance;

            Send("angle_out", angle.ToString("0.##", CultureInfo.InvariantCulture));
            Send("distance_out", distance.ToString("0.##", CultureInfo.InvariantCulture));
            Send("x_out", dx.ToString("0.##", CultureInfo.InvariantCulture));
            Send("y_out", dy.ToString("0.##", CultureInfo.InvariantCulture));
            Send("count_out", found.Count.ToString(CultureInfo.InvariantCulture));
            Send("detected", "1");
            Send("name_out", nearest.Name ?? "");

            // 兼容旧行为：关闭 AimEveryFrame 时，仍只在扫描时更新一次角度。
            if (!AimEveryFrame) AimTurrets(nearest.WorldPosition, nearest, null);
        }

        /// <summary>每帧把当前目标的位置/提前量写给所有炮塔。</summary>
        private void UpdateAim()
        {
            if (AimTestAngle >= 0f)
            {
                AimTurrets(Vector2.Zero, null, AimTestAngle);
                return;
            }

            Character target = currentTarget;
            if (target == null) return;

            if (target.Removed || target.IsDead)
            {
                currentTarget = null;
                ClearOutputs();
                return;
            }

            Submarine ownSub = ResolveSub();
            Vector2 origin = GetOrigin(ownSub);
            if (Vector2.DistanceSquared(origin, target.WorldPosition) > Radius * Radius ||
                !InSector(origin, target.WorldPosition))
            {
                currentTarget = null;
                ClearOutputs();
                return;
            }

            // 目标在两次扫描之间钻进了船里（或被手动拉黑）时立刻松手，不再往船壳上打。
            if (GetBlacklistReason(target, ownSub, BlacklistInsideHulls || IgnoreSameSub, BlacklistOwnSubOnly || IgnoreSameSub) != null)
            {
                currentTarget = null;
                ClearOutputs();
                return;
            }

            if (!AimEveryFrame) return;

            AimTurrets(target.WorldPosition, target, null);
        }

        /// <summary>
        /// 无限弹药：每 0.5 秒把炮塔的装弹器补满（克隆装弹器里现有的同型炮弹）。
        /// 只有装弹器里原本有炮弹时才能知道型号；打空后再也不会补，所以默认给轨道炮用。
        /// </summary>
        private void RefillAmmo(float deltaTime)
        {
            if (GameMain.NetworkMember != null && GameMain.NetworkMember.IsClient) return;

            ammoTimer -= deltaTime;
            if (ammoTimer > 0f) return;
            ammoTimer = 0.5f;
            if (aimSlots.Count == 0) return;

            foreach (AimSlot slot in aimSlots)
            {
                if (slot.Turret == null || slot.Item == null) continue;
                if (!MatchesAmmoFilter(slot.Item)) continue;
                RefillContainer(slot.Item.GetComponent<ItemContainer>());
                foreach (Item loader in slot.Turret.GetLinkedLoaders())
                {
                    RefillContainer(loader.GetComponent<ItemContainer>());
                }
            }
        }

        private bool MatchesAmmoFilter(Item turretItem)
        {
            if (string.IsNullOrEmpty(InfiniteAmmoFilter)) return true;
            string id = turretItem.Prefab != null ? turretItem.Prefab.Identifier.Value : "";
            foreach (string part in InfiniteAmmoFilter.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (id.IndexOf(part.Trim(), StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        private void RefillContainer(ItemContainer container)
        {
            if (container == null || container.Inventory == null) return;
            int capacity = container.Inventory.Capacity;
            if (capacity <= 0) return;

            Item sample = null;
            for (int i = 0; i < capacity; i++)
            {
                Item existing = container.Inventory.GetItemAt(i);
                if (existing != null && existing.GetComponent<Projectile>() != null)
                {
                    sample = existing;
                    break;
                }
            }

            ItemPrefab prefab;
            if (sample != null)
            {
                prefab = sample.Prefab;
                ammoPrefabs[container] = prefab;
            }
            else if (!ammoPrefabs.TryGetValue(container, out prefab))
            {
                return;
            }

            for (int i = 0; i < capacity; i++)
            {
                if (container.Inventory.GetItemAt(i) != null) continue;
                Item clone = new Item(prefab, container.Item.WorldPosition, container.Item.Submarine, 0);
                if (!container.Inventory.TryPutItem(clone, i, allowSwapping: false, allowCombine: false, null, createNetworkEvent: true))
                {
                    clone.Remove();
                }
            }
        }

        /// <summary>
        /// 找一个同船的船员作为信号 sender。炮塔的 User 非空时，DLC 的 LineDrawer / 鱼雷才会持续跟踪目标。
        /// 优先武器技能最高的活人（玩家或 bot）。
        /// </summary>
        private static Character FindBestCrew(Submarine sub)
        {
            if (sub == null) return null;
            Character best = null;
            float bestSkill = -1f;
            foreach (Character c in Character.CharacterList)
            {
                if (c == null || c.Removed || c.IsDead || c.IsUnconscious) continue;
                if (c.Submarine != sub) continue;
                float skill = c.GetSkillLevel(Tags.WeaponsSkill);
                if (skill > bestSkill) { bestSkill = skill; best = c; }
            }
            return best;
        }

        /// <summary>
        /// swarmlauncher 的激光测距默认 StopAtCursor，靠使用者的光标决定距离；
        /// PLC/雷达没有光标，所以关掉它，让 LineDrawer 直接用炮管方向 + 最大射程。
        /// </summary>
        private static bool HasManualController(AimSlot slot)
        {
            if (slot.Controllers == null) return false;
            foreach (Controller controller in slot.Controllers)
            {
                if (controller != null && controller.User != null) return true;
            }
            return false;
        }

        private void ConfigureLineDrawer(Item turretItem)
        {
            if (turretItem == null || turretItem.Components == null) return;
            foreach (ItemComponent comp in turretItem.Components)
            {
                if (comp == null || configuredLineDrawers.Contains(comp)) continue;
                if (comp.GetType().Name != "LineDrawer") continue;
                try
                {
                    var prop = comp.GetType().GetProperty("StopAtCursor");
                    if (prop != null && prop.CanWrite) prop.SetValue(comp, false);
                }
                catch { }
                configuredLineDrawers.Add(comp);
            }
        }

        private Vector2 GetOrigin(Submarine ownSub)
        {
            return (UseSubCenter && ownSub != null) ? ownSub.WorldPosition : item.WorldPosition;
        }

        private void RefreshAimSlots(Submarine ownSub)
        {
            aimSlots.Clear();
            if (string.IsNullOrEmpty(AimTag) || ownSub == null) return;

            Identifier tag = AimTag.ToIdentifier();
            foreach (Item other in ownSub.GetItems(alsoFromConnectedSubs: false))
            {
                if (other == null || !other.HasTag(tag)) continue;
                Turret turret = other.GetComponent<Turret>();
                if (turret == null) continue;
                if (other.Condition <= 0f) continue;

                Connection port = null;
                List<Connection> connections = other.Connections;
                if (connections != null)
                {
                    foreach (Connection c in connections)
                    {
                        if (c.Name == "position_in") { port = c; break; }
                    }
                }
                if (port == null) continue;

                ConfigureLineDrawer(other);

                List<Controller> controllers = new List<Controller>();
                foreach (MapEntity linked in other.linkedTo)
                {
                    if (linked is Item linkedItem && linkedItem.GetComponent<Controller>() is Controller linkedController && !controllers.Contains(linkedController))
                    {
                        controllers.Add(linkedController);
                    }
                }
                foreach (Controller connected in other.GetConnectedComponents<Controller>())
                {
                    if (connected != null && !controllers.Contains(connected)) controllers.Add(connected);
                }

                aimSlots.Add(new AimSlot { Item = other, Turret = turret, Port = port, Controllers = controllers });
            }
        }

        private bool InSector(Vector2 origin, Vector2 target)
        {
            double angle = -Math.Atan2(target.Y - origin.Y, target.X - origin.X) * 180.0 / Math.PI;
            angle = (angle + 360.0) % 360.0;
            if (MinAngle <= MaxAngle) return angle >= MinAngle && angle <= MaxAngle;
            return angle >= MinAngle || angle <= MaxAngle;
        }

        private static string DebugLogPath
        {
            get
            {
                string dll = typeof(RadarComponent).Assembly.Location;
                string dir = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(dll) ?? ".", "..", ".."));
                return Path.Combine(dir, "aim_debug.txt");
            }
        }

        private float GetTypeOffset(Item turretItem)
        {
            if (string.IsNullOrEmpty(AimOffsetsByType) || turretItem?.Prefab == null) return 0f;
            string id = turretItem.Prefab.Identifier.Value;
            foreach (string part in AimOffsetsByType.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int idx = part.IndexOf(':');
                if (idx <= 0) continue;
                if (part.Substring(0, idx).Trim() != id) continue;
                if (float.TryParse(part.Substring(idx + 1).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float off)) return off;
            }
            return 0f;
        }

        private Submarine ResolveSub()
        {
            if (item.Submarine != null) return item.Submarine;
            Submarine best = null;
            float bestDist = float.MaxValue;
            foreach (Submarine sub in Submarine.Loaded)
            {
                if (sub == null) continue;
                float d = Vector2.DistanceSquared(sub.WorldPosition, item.WorldPosition);
                if (d < bestDist) { bestDist = d; best = sub; }
            }
            return best;
        }

        // ------------------------------------------------------------------
        // 黑名单
        // ------------------------------------------------------------------

        /// <summary>
        /// 目标该不该打；返回原因（null = 可以打）。
        /// 规则：临时名单 → 手动名单 → 本艇 → 舱内。
        /// </summary>
        private string GetBlacklistReason(Character c, Submarine ownSub, bool insideRule, bool ownSubOnly)
        {
            if (c == null) return null;
            if (tempBlacklist.Contains(c)) return ReasonTemp;
            if (MatchesNameBlacklist(c)) return ReasonName;
            if (IgnoreSameSub && ownSub != null && c.Submarine == ownSub) return ReasonSameSub;
            if (!insideRule) return null;

            Submarine hullSub = GetHullSub(c);
            if (hullSub == null) return null;
            if (ownSubOnly && hullSub != ownSub) return null;
            return ReasonInsideHull;
        }

        /// <summary>
        /// 目标所在舱室的潜艇。c.Submarine 由 Ragdoll.FindHull 每帧更新；
        /// 有些 mod 生物 canentersubmarine=false 时该字段永远是 null，再按位置查一次舱室兜底。
        /// </summary>
        private static Submarine GetHullSub(Character c)
        {
            if (c.Submarine != null) return c.Submarine;
            Hull hull = Hull.FindHull(c.WorldPosition);
            return hull?.Submarine;
        }

        /// <summary>每次扫描把 BlacklistNames 拆一次，避免每个目标都 Split。</summary>
        private void ParseBlacklistNames()
        {
            blacklistNameParts.Clear();
            if (string.IsNullOrEmpty(BlacklistNames)) return;
            foreach (string part in BlacklistNames.Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string key = part.Trim();
                if (key.Length > 0) blacklistNameParts.Add(key);
            }
        }

        private bool MatchesNameBlacklist(Character c)
        {
            if (blacklistNameParts.Count == 0) return false;

            string name = c.Name ?? "";
            string display = c.DisplayName ?? "";
            string species = c.SpeciesName.Value ?? "";
            string prefabId = c.Prefab != null ? c.Prefab.Identifier.Value : "";

            foreach (string key in blacklistNameParts)
            {
                if (Contains(name, key) || Contains(display, key) || Contains(species, key) || Contains(prefabId, key)) return true;
            }
            return false;
        }

        private static bool Contains(string text, string key)
        {
            return !string.IsNullOrEmpty(text) && text.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void AddBlacklistEntry(Character c, string reason)
        {
            string name = c.DisplayName;
            if (string.IsNullOrWhiteSpace(name)) name = c.Name ?? "";

            for (int i = 0; i < blacklistSummary.Count; i++)
            {
                BlacklistEntry entry = blacklistSummary[i];
                if (entry.Reason != reason || entry.Name != name) continue;
                entry.Count++;
                blacklistSummary[i] = entry;
                return;
            }
            blacklistSummary.Add(new BlacklistEntry { Name = name, Reason = reason, Count = 1 });
        }

        private void SortBlacklistSummary()
        {
            blacklistSummary.Sort((a, b) =>
            {
                int byCount = b.Count.CompareTo(a.Count);
                return byCount != 0 ? byCount : string.Compare(a.Name, b.Name, StringComparison.Ordinal);
            });
        }

        private void SendBlacklistOutputs()
        {
            Send("blacklist_out", blacklistCount.ToString(CultureInfo.InvariantCulture));

            StringBuilder names = new StringBuilder();
            int shown = 0;
            foreach (BlacklistEntry entry in blacklistSummary)
            {
                if (shown >= 4) break;
                if (names.Length > 0) names.Append('/');
                names.Append(entry.Name);
                if (entry.Count > 1) names.Append('×').Append(entry.Count.ToString(CultureInfo.InvariantCulture));
                shown++;
            }
            Send("blacklist_name_out", names.ToString());
        }

        private void ClearBlacklistOutputs()
        {
            Send("blacklist_out", "0");
            Send("blacklist_name_out", "");
        }

        /// <summary>DebugAim 打开时每秒往 aim_debug.txt 记一行黑名单，方便确认到底忽略了谁。</summary>
        private void LogBlacklist(Submarine ownSub)
        {
            if (!DebugAim || blacklistLogTimer > 0f) return;
            blacklistLogTimer = 1f;

            StringBuilder sb = new StringBuilder();
            foreach (BlacklistEntry entry in blacklistSummary)
            {
                if (sb.Length > 0) sb.Append(", ");
                sb.Append(entry.Name).Append('(').Append(entry.Count).Append(')');
            }
            string subLabel = (ownSub != null && ownSub.Info != null) ? ownSub.Info.Name.ToString() : "sub";
            try { File.AppendAllText(DebugLogPath, $"[Radar] {subLabel} blacklist={blacklistCount} [{sb}]" + Environment.NewLine); } catch { }
        }

        /// <summary>把当前目标单独拉黑（临时，不写进物品属性；目标死亡或离开后自动清掉）。</summary>
        private void BlacklistCurrentTarget()
        {
            Character target = currentTarget;
            if (target == null || target.Removed || target.IsDead) return;
            tempBlacklist.Add(target);
            currentTarget = null;
            ClearOutputs();
        }

        private static float NormalizeDegrees(double angle)
        {
            double a = angle % 360.0;
            if (a < 0.0) a += 360.0;
            return (float)a;
        }

        /// <summary>
        /// 用和潜望镜（Controller.SecondaryUse）一样的几何：从炮管转轴指向目标（或提前点）。
        /// </summary>
        private void AimTurrets(Vector2 target, Character targetCharacter, float? fixedAngle)
        {
            int count = 0;
            Submarine subForLabel = ResolveSub();
            string subLabel = (subForLabel != null && subForLabel.Info != null) ? subForLabel.Info.Name.ToString() : "sub";
            bool logThisScan = DebugAim && debugTimer <= 0f;
            if (logThisScan) debugTimer = 1f;
            double firstAngle = double.NaN;

            foreach (AimSlot slot in aimSlots)
            {
                Item other = slot.Item;
                Turret turret = slot.Turret;
                if (other == null || turret == null || other.Removed) continue;
                if (other.Condition <= 0f) continue;

                // 只有真的有人/有 AI 在用潜望镜时才让开。
                // 不能只看 turret.User：雷达自己会通过 sender 把 User 设成船员，否则第一帧后就会永远跳过自己。
                if (IgnoreManuallyOperated && HasManualController(slot)) continue;

                // 关键修正：炮塔的转轴不是物品中心。用和潜望镜一致的炮管转轴。
                Vector2 pivot = turret.GetTransformedBarrelWorldPosition();

                Vector2 aimPoint = target;
                double sendAngle;
                if (fixedAngle.HasValue)
                {
                    sendAngle = fixedAngle.Value;
                }
                else
                {
                    if (LeadTargets && targetCharacter != null)
                    {
                        aimPoint = GetLeadPoint(pivot, targetCharacter, GetProjectileSpeed(turret));
                    }
                    sendAngle = -Math.Atan2(aimPoint.Y - pivot.Y, aimPoint.X - pivot.X) * 180.0 / Math.PI;
                }

                // AimFrame 已废弃：角度本来就是世界角，减法只会引入潜艇朝向的误差。
                sendAngle += AimOffsetDegrees;
                sendAngle += GetTypeOffset(other);
                sendAngle = NormalizeDegrees(sendAngle);

                Signal signal = default;
                signal.value = sendAngle.ToString("0.##", CultureInfo.InvariantCulture);
                signal.sender = signalSender;
                turret.ReceiveSignal(signal, slot.Port);

                if (count == 0) firstAngle = sendAngle;

                if (logThisScan)
                {
                    string line = $"[Radar] {subLabel} turret={other.Name} pivot={pivot.X:0},{pivot.Y:0} target={target.X:0},{target.Y:0} aim={aimPoint.X:0},{aimPoint.Y:0} send={sendAngle:0.0} limit={turret.RotationLimits.X:0},{turret.RotationLimits.Y:0} barrel={MathHelper.ToDegrees(turret.BarrelRotation):0.0}";
                    try { File.AppendAllText(DebugLogPath, line + Environment.NewLine); } catch { }
                }
                count++;
            }

            Send("aim_count", count.ToString(CultureInfo.InvariantCulture));
            Send("aim_angle", double.IsNaN(firstAngle) ? "-1" : firstAngle.ToString("0.##", CultureInfo.InvariantCulture));
        }

        /// <summary>按当前装填弹药的初速算提前量（和 Turret 自己的 AI 预瞄同一套公式）。</summary>
        private Vector2 GetLeadPoint(Vector2 pivot, Character target, float projectileSpeed)
        {
            Vector2 targetPos = target.WorldPosition;
            if (projectileSpeed <= 1f) return targetPos;

            PhysicsBody body = target.AnimController?.Collider;
            if (body == null) return targetPos;

            Vector2 velocity = body.LinearVelocity; // 模拟单位/秒
            Vector2 aim = targetPos;
            for (int i = 0; i < 2; i++)
            {
                float time = Vector2.Distance(pivot, aim) / projectileSpeed;
                Vector2 lead = ConvertUnits.ToDisplayUnits(velocity * time);
                float len = lead.Length();
                if (len > 400f) lead *= 400f / len;
                aim = targetPos + lead;
            }
            return aim;
        }

        private float GetProjectileSpeed(Turret turret)
        {
            if (projectileSpeeds.TryGetValue(turret, out float cached)) return cached;

            float speed = 0f;
            try
            {
                foreach (Projectile projectile in turret.GetLoadedProjectiles())
                {
                    if (projectile == null || projectile.Hitscan) continue;
                    PhysicsBody body = projectile.Item?.body;
                    if (body == null || body.Mass <= 0.01f) continue;
                    float impulse = projectile.LaunchImpulse + turret.LaunchImpulse;
                    speed = ConvertUnits.ToDisplayUnits(MathHelper.Clamp(impulse / body.Mass, 20f, 64f));
                    break;
                }
            }
            catch { speed = 0f; }

            projectileSpeeds[turret] = speed;
            return speed;
        }

        private void ClearOutputs()
        {
            Send("detected", "0");
            Send("count_out", "0");
            Send("angle_out", "0");
            Send("distance_out", "0");
            Send("x_out", "0");
            Send("y_out", "0");
            Send("name_out", "");
        }

        private void Send(string connection, string value)
        {
            if (lastSent.TryGetValue(connection, out string prev) && prev == value) return;
            lastSent[connection] = value;

            Signal signal = default;
            signal.value = value;
            signal.sender = signalSender;
            item.SendSignal(signal, connection);
        }

        // ------------------------------------------------------------------
        // 界面：黑名单规则 + 列表 + 手动名单
        // ------------------------------------------------------------------

        protected override void CreateGUI()
        {
            builtFrame = null;
            EnsureGUI();
        }

        private void EnsureGUI()
        {
            if (GuiFrame == null || builtFrame == GuiFrame) return;
            builtFrame = GuiFrame;

            GUIFrame root = new GUIFrame(new RectTransform(Vector2.One, GuiFrame.RectTransform, Anchor.Center), null);

            new GUICustomComponent(new RectTransform(Vector2.One, root.RectTransform), (sb, c) =>
            {
                Rectangle r = c.Rect;
                GUI.DrawRectangle(sb, r, new Color(12, 18, 26, 245), isFilled: true);
                GUI.DrawRectangle(sb, r, new Color(80, 100, 120), isFilled: false, 0f, 1f);
            }) { CanBeFocused = false };

            GUILayoutGroup layout = new GUILayoutGroup(new RectTransform(new Vector2(0.94f, 0.94f), root.RectTransform, Anchor.TopCenter), isHorizontal: false, Anchor.TopCenter)
            {
                RelativeSpacing = 0.01f
            };

            GUIFrame dragStrip = new GUIFrame(new RectTransform(new Vector2(1f, 0.045f), layout.RectTransform), null);
            new GUITextBlock(new RectTransform(Vector2.One, dragStrip.RectTransform), "≡ 按住拖动窗口", null, null, Alignment.Center).TextColor = new Color(140, 150, 160);

            new GUITextBlock(new RectTransform(new Vector2(1f, 0.06f), layout.RectTransform), "火控雷达 · 目标黑名单", null, null, Alignment.Left).TextColor = Color.White;

            statusText = new GUITextBlock(new RectTransform(new Vector2(1f, 0.06f), layout.RectTransform), "", null, null, Alignment.Left);
            statusText.TextColor = new Color(200, 210, 220);

            new GUICustomComponent(new RectTransform(new Vector2(1f, 0.38f), layout.RectTransform), DrawBlacklist);

            GUILayoutGroup toggles = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.07f), layout.RectTransform), isHorizontal: true);
            insideTick = new GUITickBox(new RectTransform(new Vector2(0.56f, 1f), toggles.RectTransform), "拉黑舱内目标");
            insideTick.Selected = BlacklistInsideHulls;
            insideTick.OnSelected = box => { BlacklistInsideHulls = box.Selected; return true; };
            ownTick = new GUITickBox(new RectTransform(new Vector2(0.44f, 1f), toggles.RectTransform), "只拉黑本艇");
            ownTick.Selected = BlacklistOwnSubOnly;
            ownTick.OnSelected = box => { BlacklistOwnSubOnly = box.Selected; return true; };

            GUILayoutGroup manualRow = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.09f), layout.RectTransform), isHorizontal: true);
            manualBox = new GUITextBox(new RectTransform(new Vector2(0.7f, 1f), manualRow.RectTransform), BlacklistNames ?? "", null, null, Alignment.Left, wrap: false, "", null);
            GUIButton applyButton = new GUIButton(new RectTransform(new Vector2(0.3f, 1f), manualRow.RectTransform), "保存名单", Alignment.Center, "");
            applyButton.OnClicked = (b, o) => { BlacklistNames = (manualBox.Text ?? "").Trim(); return true; };

            GUILayoutGroup buttons = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.09f), layout.RectTransform), isHorizontal: true);
            blackTargetButton = new GUIButton(new RectTransform(new Vector2(0.5f, 1f), buttons.RectTransform), "拉黑当前目标", Alignment.Center, "");
            blackTargetButton.OnClicked = (b, o) => { BlacklistCurrentTarget(); return true; };
            GUIButton clearButton = new GUIButton(new RectTransform(new Vector2(0.5f, 1f), buttons.RectTransform), "清空临时名单", Alignment.Center, "");
            clearButton.OnClicked = (b, o) => { tempBlacklist.Clear(); return true; };

            GUITextBlock hint = new GUITextBlock(new RectTransform(new Vector2(1f, 0.12f), layout.RectTransform),
                "舱内目标会被船壳挡住，炮塔打不到，拉黑后不再浪费弹药；核弹/轨道炮的范围伤害仍然会命中它们。名单框用逗号分隔名字或种类（中英文都行）。",
                null, null, Alignment.Left, wrap: true);
            hint.TextColor = new Color(160, 172, 184);

            new GUIDragHandle(new RectTransform(new Vector2(0.5f, 0.045f), root.RectTransform, Anchor.TopCenter), GuiFrame.RectTransform, null)
            {
                CanBeFocused = true,
                Color = Color.Transparent
            };
        }

        public override void UpdateHUDComponentSpecific(Character character, float deltaTime, Camera cam)
        {
            if (GuiFrame == null) return;
            EnsureGUI();
            if (statusText == null) return;

            Character target = currentTarget;
            bool hasTarget = target != null && !target.Removed && !target.IsDead;
            string targetText = hasTarget
                ? target.DisplayName + "  " + targetDistance.ToString("0", CultureInfo.InvariantCulture) + "u"
                : "无";
            statusText.Text = "目标：" + targetText + "    黑名单：" + blacklistCount + "    炮塔：" + aimSlots.Count;
        }

        private void DrawBlacklist(SpriteBatch sb, GUICustomComponent comp)
        {
            Rectangle r = comp.Rect;
            GUI.DrawRectangle(sb, r, new Color(6, 10, 14, 230), isFilled: true);
            GUI.DrawRectangle(sb, r, new Color(70, 90, 110), isFilled: false, 0f, 1f);

            float lineHeight = 18f;
            float y = r.Y + 6f;
            GUI.DrawString(sb, new Vector2(r.X + 8f, y), "黑名单 " + blacklistCount + " 个", new Color(190, 200, 210));
            y += lineHeight;

            if (blacklistSummary.Count == 0)
            {
                GUI.DrawString(sb, new Vector2(r.X + 8f, y), "（没有目标被拉黑）", new Color(110, 120, 130));
                return;
            }

            int maxLines = Math.Max(1, (int)((r.Height - 30f) / lineHeight));
            int shown = 0;
            foreach (BlacklistEntry entry in blacklistSummary)
            {
                if (shown >= maxLines) break;
                Color color = entry.Reason == ReasonName
                    ? new Color(230, 190, 100)
                    : entry.Reason == ReasonTemp
                        ? new Color(200, 130, 220)
                        : new Color(130, 210, 140);
                string line = "[" + entry.Reason + "] " + entry.Name + (entry.Count > 1 ? " ×" + entry.Count : "");
                GUI.DrawString(sb, new Vector2(r.X + 8f, y), line, color);
                y += lineHeight;
                shown++;
            }
        }
    }
}

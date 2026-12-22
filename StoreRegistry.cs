using System;
using System.Collections.Generic;
using NuclearOption.Networking;
using NuclearOption.SavedMission;
using UnityEngine;

// Tracks spawned external hardpoints and returns their empty rack mass, drag and RCS.
namespace NoJettison
{
    /// <summary>
    /// Per-hardpoint record of a spawned external store. The stock game adds each mount's
    /// empty mass, drag and RCS once in <c>Hardpoint.SpawnMount</c>, and each round's share on
    /// top; when the last round is gone those empty values still sit on the airframe until the
    /// mount is removed. Jettisoning subtracts exactly those values and hides the rack.
    /// </summary>
    internal sealed class StoreState
    {
        /// <summary>Aircraft that owns the hardpoint.</summary>
        public Aircraft Aircraft;
        /// <summary>Hardpoint whose mount was spawned.</summary>
        public Hardpoint Hardpoint;
        /// <summary>Index of the owning hardpoint set in the aircraft's weapon manager, or -1.</summary>
        public int SetIndex = -1;
        /// <summary>Index of the hardpoint inside its hardpoint set, or -1.</summary>
        public int LocalIndex = -1;
        /// <summary>Mount definition that was spawned.</summary>
        public WeaponMount Mount;
        /// <summary>Instantiated mount prefab kept alive so the store can be rearmed.</summary>
        public GameObject Prefab;
        /// <summary>Weapon components spawned by the mount prefab.</summary>
        public Weapon[] Weapons;
        /// <summary>True when the hardpoint owns built-in airframe weapons and must not be hidden.</summary>
        public bool BuiltIn;
        /// <summary>True when the hardpoint is not an internal bay mount (or the config includes them).</summary>
        public bool External;
        /// <summary>True when the mount carries a gun.</summary>
        public bool Gun;
        /// <summary>True when the mount is a JATO bottle, whose stock accounting differs.</summary>
        public bool Jato;
        /// <summary>True when the mount is expendable ordnance that can be jettisoned when empty.</summary>
        public bool Expendable;
        /// <summary>Empty rack mass added by the mount, in kilograms.</summary>
        public float EmptyMass;
        /// <summary>Empty rack drag added by the mount.</summary>
        public float EmptyDrag;
        /// <summary>Empty rack radar cross section added by the mount.</summary>
        public float EmptyRcs;
        /// <summary>Cost of the empty rack itself, charged again when the dropped rack is replaced on rearm.</summary>
        public float EmptyCost;
        /// <summary>True once the store has carried at least one round since it spawned.</summary>
        public bool EverHadAmmo;
        /// <summary>Time at which the store was first seen empty, or a negative value while it has ammo.</summary>
        public float EmptySince = -1f;
        /// <summary>True while the empty rack has been jettisoned and its values subtracted.</summary>
        public bool Jettisoned;
        /// <summary>Renderers disabled while the rack is jettisoned.</summary>
        public List<Renderer> HiddenRenderers = new List<Renderer>();
        /// <summary>Colliders disabled while the rack is jettisoned.</summary>
        public List<Collider> HiddenColliders = new List<Collider>();
        /// <summary>Weapon station that owns this hardpoint's weapons, resolved lazily.</summary>
        public WeaponStation Station;
    }

    /// <summary>Owns the spawned store records and applies the empty-rack and rearm transitions.</summary>
    internal static class StoreRegistry
    {
        /// <summary>Records keyed by hardpoint; cleared when a mount is removed or the scene changes.</summary>
        private static readonly Dictionary<Hardpoint, StoreState> states = new Dictionary<Hardpoint, StoreState>();
        /// <summary>Replacement fees captured before a rearm request and charged only if it rearmed anything.</summary>
        private static readonly Dictionary<Unit, float> pendingRearmFees = new Dictionary<Unit, float>();

        /// <summary>Snapshot of spawn state taken after <c>Hardpoint.SpawnMount</c> finishes.</summary>
        internal static void OnSpawnMount(Hardpoint hardpoint, Aircraft aircraft, Loadout.Mount loadoutMount, HardpointSet hardpointSet, GameObject prefab)
        {
            if (hardpoint == null || aircraft == null || prefab == null)
            {
                return;
            }
            try
            {
                RemoveRecord(hardpoint);
                WeaponMount mount = loadoutMount.WeaponMount;
                if (mount == null)
                {
                    mount = hardpoint.GetMount().WeaponMount;
                }
                if (mount == null)
                {
                    return;
                }
                Weapon[] spawnedWeapons = prefab.GetComponentsInChildren<Weapon>(true);
                StoreState state = new StoreState
                {
                    Aircraft = aircraft,
                    Hardpoint = hardpoint,
                    Mount = mount,
                    Prefab = prefab,
                    Weapons = spawnedWeapons,
                    BuiltIn = hardpoint.BuiltInWeapons != null && hardpoint.BuiltInWeapons.Length > 0,
                    EmptyMass = mount.emptyMass,
                    EmptyDrag = mount.emptyDrag,
                    EmptyRcs = mount.emptyRCS,
                    EmptyCost = mount.emptyCost,
                };
                ResolveIdentity(state, aircraft, hardpointSet);
                state.External = Plugin.IncludeInternalBays.Value || !IsInternalBay(hardpoint, mount);
                state.Gun = HasGun(spawnedWeapons, mount.info);
                state.Jato = (mount.info != null && mount.info.jato) || HasWeaponOfType<MountedJATO>(spawnedWeapons);
                state.Expendable = IsExpendable(mount, spawnedWeapons);
                float initialAmmo = TotalAmmo(state);
                state.EverHadAmmo = initialAmmo > 0f;
                states[hardpoint] = state;
                if (Plugin.Diagnostics.Value)
                {
                    Plugin.Log.LogInfo("Captured store " + Describe(state) + " initialAmmo=" + initialAmmo.ToString("0.#")
                        + " emptyMass=" + Format(state.EmptyMass) + " emptyDrag=" + Format(state.EmptyDrag)
                        + " emptyRcs=" + Format(state.EmptyRcs));
                }
            }
            catch (Exception exception)
            {
                Plugin.Log.LogError("Failed to capture spawned store: " + exception);
            }
        }

        /// <summary>Makes sure a jettisoned hardpoint re-adds its empty rack values before the stock cleanup subtracts them.</summary>
        internal static void OnBeforeRemoveMount(Hardpoint hardpoint)
        {
            if (hardpoint == null)
            {
                return;
            }
            try
            {
                StoreState state;
                if (!states.TryGetValue(hardpoint, out state))
                {
                    return;
                }
                states.Remove(hardpoint);
                if (state.Jettisoned)
                {
                    ApplyDelta(hardpoint, state.EmptyMass, state.EmptyDrag, state.EmptyRcs);
                    if (Plugin.Diagnostics.Value)
                    {
                        Plugin.Log.LogInfo("Restored store before mount removal: " + Describe(state));
                    }
                }
            }
            catch (Exception exception)
            {
                Plugin.Log.LogError("Failed to handle mount removal: " + exception);
            }
        }

        /// <summary>Restores jettisoned hardpoints whose weapons received ammo again after a rearm.</summary>
        internal static void OnStationAmmoRestored(WeaponStation station)
        {
            if (station == null)
            {
                return;
            }
            try
            {
                List<StoreState> restore = null;
                foreach (StoreState state in states.Values)
                {
                    if (!state.Jettisoned || state.Aircraft != station.OwnerUnit)
                    {
                        continue;
                    }
                    if (!StationContains(state, station) || TotalAmmo(state) <= 0f)
                    {
                        continue;
                    }
                    if (restore == null)
                    {
                        restore = new List<StoreState>();
                    }
                    restore.Add(state);
                }
                if (restore == null)
                {
                    return;
                }
                for (int i = 0; i < restore.Count; i++)
                {
                    Restore(restore[i]);
                }
            }
            catch (Exception exception)
            {
                Plugin.Log.LogError("Failed to restore rearmed store: " + exception);
            }
        }

        /// <summary>
        /// Resolves the stable (hardpoint set index, hardpoint index) pair used to identify a
        /// hardpoint across peers; both indices come from the same instantiated prefab everywhere.
        /// </summary>
        private static void ResolveIdentity(StoreState state, Aircraft aircraft, HardpointSet hardpointSet)
        {
            HardpointSet[] sets = aircraft.weaponManager != null ? aircraft.weaponManager.hardpointSets : null;
            if (sets == null)
            {
                return;
            }
            int setIndex = -1;
            if (hardpointSet != null)
            {
                setIndex = Array.IndexOf(sets, hardpointSet);
            }
            if (setIndex < 0)
            {
                for (int i = 0; i < sets.Length; i++)
                {
                    if (sets[i] != null && sets[i].hardpoints != null && sets[i].hardpoints.Contains(state.Hardpoint))
                    {
                        hardpointSet = sets[i];
                        setIndex = i;
                        break;
                    }
                }
            }
            if (setIndex < 0 || hardpointSet == null || hardpointSet.hardpoints == null)
            {
                return;
            }
            int localIndex = hardpointSet.hardpoints.IndexOf(state.Hardpoint);
            if (localIndex < 0)
            {
                return;
            }
            state.SetIndex = setIndex;
            state.LocalIndex = localIndex;
        }

        /// <summary>
        /// Mirrors a jettison the server or another peer decided: hides the rack and subtracts its
        /// empty values. Returns true when this peer actually applied it.
        /// </summary>
        internal static bool ApplyRemoteJettison(Aircraft aircraft, int setIndex, int localIndex)
        {
            if (aircraft == null || setIndex < 0 || localIndex < 0)
            {
                return false;
            }
            PruneDestroyed();
            foreach (StoreState state in states.Values)
            {
                if (state == null || state.Aircraft != aircraft || state.SetIndex != setIndex || state.LocalIndex != localIndex)
                {
                    continue;
                }
                if (state.Jettisoned)
                {
                    return false;
                }
                Jettison(state, true);
                return true;
            }
            return false;
        }

        /// <summary>True when this peer is the player that decides for the aircraft (host or owner client).</summary>
        internal static bool IsLocallyControlled(Aircraft aircraft)
        {
            return aircraft != null && GameManager.IsLocalAircraft(aircraft);
        }

        /// <summary>Restores any jettisoned rack that received ammo without going through the rearm hook.</summary>
        private static void ReconcileRearmedStores()
        {
            List<StoreState> restore = null;
            foreach (StoreState state in states.Values)
            {
                if (state == null || !state.Jettisoned || state.Prefab == null || TotalAmmo(state) <= 0f)
                {
                    continue;
                }
                if (restore == null)
                {
                    restore = new List<StoreState>();
                }
                restore.Add(state);
            }
            if (restore == null)
            {
                return;
            }
            for (int i = 0; i < restore.Count; i++)
            {
                Restore(restore[i]);
            }
        }

        /// <summary>
        /// Captures the rack replacement fee for a rearm request before the stock code touches the
        /// stores. The stock rearm charges only rounds, never the mount's empty cost, so a dropped
        /// rack would otherwise be replaced for free.
        /// </summary>
        internal static void OnBeforeProcessRearmRequest(Unit unitToRearm)
        {
            if (unitToRearm == null)
            {
                return;
            }
            pendingRearmFees.Remove(unitToRearm);
            if (!Plugin.ChargeJettisonedStores.Value || !JettisonNet.ServerIsActive())
            {
                return;
            }
            Aircraft aircraft = unitToRearm as Aircraft;
            if (aircraft == null || !aircraft.IsServer)
            {
                return;
            }
            float scale = Plugin.JettisonedStoreCostScale.Value;
            if (scale <= 0f)
            {
                return;
            }
            PruneDestroyed();
            float fee = 0f;
            foreach (StoreState state in states.Values)
            {
                if (state == null || !state.Jettisoned || state.Aircraft != aircraft || state.EmptyCost <= 0f)
                {
                    continue;
                }
                WeaponStation station = ResolveStation(state);
                if (station == null || station.FullAmmo <= station.GetAmmoTotal())
                {
                    continue;
                }
                fee += state.EmptyCost * scale;
            }
            if (fee > 0f)
            {
                pendingRearmFees[unitToRearm] = fee;
            }
        }

        /// <summary>Charges the captured rack replacement fee when the rearm request actually rearmed something.</summary>
        internal static void OnAfterProcessRearmRequest(Unit unitToRearm, bool rearmed)
        {
            if (unitToRearm == null)
            {
                return;
            }
            float fee;
            if (!pendingRearmFees.TryGetValue(unitToRearm, out fee))
            {
                return;
            }
            pendingRearmFees.Remove(unitToRearm);
            if (!rearmed || fee <= 0f || !JettisonNet.ServerIsActive())
            {
                return;
            }
            Player player = unitToRearm.GetPlayer();
            if (player == null)
            {
                return;
            }
            float available = Mathf.Max(player.Allocation, 0f);
            float charge = Mathf.Min(fee, available);
            if (charge <= 0f)
            {
                return;
            }
            player.AddAllocation(0f - charge);
            if (Plugin.Diagnostics.Value)
            {
                Plugin.Log.LogInfo("Charged " + Format(charge) + " for replaced jettisoned racks on " + unitToRearm.unitName
                    + (charge < fee ? " (fee " + Format(fee) + " capped by allocation)" : ""));
            }
            StoreRegistry.Report(unitToRearm as Aircraft, "Jettisoned rack replacement: " + UnitConverter.ValueReading(charge));
        }

        /// <summary>Polls every tracked store, heals rearmed racks and jettisons those empty past the delay.</summary>
        internal static void Poll()
        {
            if (GameManager.gameState != GameState.SinglePlayer && GameManager.gameState != GameState.Multiplayer)
            {
                return;
            }
            PruneDestroyed();
            ReconcileRearmedStores();
            PruneGunRequestCooldown();
            if (!Plugin.AutoEnabled.Value)
            {
                return;
            }
            List<StoreState> jettison = null;
            List<StoreState> serverGuns = null;
            Aircraft clientGunAircraft = null;
            float now = Time.timeSinceLevelLoad;
            float delay = Plugin.AutoDelay.Value;
            foreach (StoreState state in states.Values)
            {
                if (state == null || state.Jettisoned || state.BuiltIn || !state.External || !state.Expendable || state.Jato)
                {
                    continue;
                }
                float ammo = TotalAmmo(state);
                if (ammo > 0f)
                {
                    state.EverHadAmmo = true;
                    state.EmptySince = -1f;
                    continue;
                }
                if (!state.EverHadAmmo)
                {
                    continue;
                }
                if (state.EmptySince < 0f)
                {
                    state.EmptySince = now;
                }
                if (now - state.EmptySince < delay)
                {
                    continue;
                }
                if (state.Gun)
                {
                    // Gun jettison is a per-client policy: only the peer flying the aircraft
                    // decides, and a client decision is mirrored through the server.
                    if (!Plugin.EmptyGuns.Value || !IsLocallyControlled(state.Aircraft))
                    {
                        continue;
                    }
                    if (state.Aircraft.IsServer)
                    {
                        if (serverGuns == null)
                        {
                            serverGuns = new List<StoreState>();
                        }
                        serverGuns.Add(state);
                    }
                    else
                    {
                        clientGunAircraft = state.Aircraft;
                    }
                    continue;
                }
                if (jettison == null)
                {
                    jettison = new List<StoreState>();
                }
                jettison.Add(state);
            }
            if (jettison != null)
            {
                for (int i = 0; i < jettison.Count; i++)
                {
                    Jettison(jettison[i], true);
                }
            }
            if (serverGuns != null)
            {
                for (int i = 0; i < serverGuns.Count; i++)
                {
                    Jettison(serverGuns[i], true);
                }
                JettisonNet.BroadcastJettison(serverGuns[0].Aircraft, serverGuns);
            }
            if (clientGunAircraft != null)
            {
                RequestClientGunJettison(clientGunAircraft, now);
            }
        }

        /// <summary>Aircraft the local client last asked the server to jettison empty guns on.</summary>
        private static Aircraft gunRequestAircraft;
        /// <summary>Earliest time the client may send another gun jettison request.</summary>
        private static float nextGunRequestTime;

        /// <summary>Sends one gun jettison request per cooldown window so a slow reply cannot spam the server.</summary>
        private static void RequestClientGunJettison(Aircraft aircraft, float now)
        {
            if (aircraft == null)
            {
                return;
            }
            if (gunRequestAircraft == aircraft && now < nextGunRequestTime)
            {
                return;
            }
            gunRequestAircraft = aircraft;
            nextGunRequestTime = now + 2f;
            JettisonNet.RequestGunJettison(aircraft);
        }

        /// <summary>Clears the gun request cooldown when the aircraft it referenced is gone.</summary>
        private static void PruneGunRequestCooldown()
        {
            if (gunRequestAircraft != null)
            {
                return;
            }
            gunRequestAircraft = null;
            nextGunRequestTime = 0f;
        }

        /// <summary>
        /// Server-side list of empty external expendable gun hardpoints on an aircraft, used to
        /// validate a client's gun jettison request and to build the mirrored notice.
        /// </summary>
        internal static List<StoreState> EmptyExternalGuns(Aircraft aircraft)
        {
            List<StoreState> result = new List<StoreState>();
            if (aircraft == null)
            {
                return result;
            }
            PruneDestroyed();
            foreach (StoreState state in states.Values)
            {
                if (state == null || state.Jettisoned || state.BuiltIn || !state.External || !state.Expendable)
                {
                    continue;
                }
                if (state.Aircraft != aircraft || !state.Gun || state.Jato)
                {
                    continue;
                }
                if (TotalAmmo(state) > 0f)
                {
                    continue;
                }
                result.Add(state);
            }
            return result;
        }

        /// <summary>Jettisons the empty rack: subtracts its remaining values, hides it and shows the plug.</summary>
        internal static void Jettison(StoreState state, bool spawnDebris)
        {
            if (state == null || state.Jettisoned || state.Prefab == null || state.Hardpoint == null
                || state.Hardpoint.part == null || state.Hardpoint.part.IsDetached())
            {
                return;
            }
            try
            {
                if (spawnDebris && Plugin.DebrisEnabled.Value)
                {
                    JettisonDebris.Spawn(state);
                }
                ApplyDelta(state.Hardpoint, -state.EmptyMass, -state.EmptyDrag, -state.EmptyRcs);
                HideVisuals(state);
                state.Hardpoint.ShowPylon(false);
                state.Jettisoned = true;
                state.EmptySince = -1f;
                if (Plugin.Diagnostics.Value)
                {
                    Plugin.Log.LogInfo("Jettisoned store " + Describe(state));
                }
                Report(state.Aircraft, "Jettisoned " + MountName(state));
            }
            catch (Exception exception)
            {
                Plugin.Log.LogError("Failed to jettison store: " + exception);
            }
        }

        /// <summary>Restores a jettisoned rack when it is rearmed, returning its empty values and visuals.</summary>
        private static void Restore(StoreState state)
        {
            if (state == null || !state.Jettisoned || state.Prefab == null)
            {
                return;
            }
            try
            {
                ApplyDelta(state.Hardpoint, state.EmptyMass, state.EmptyDrag, state.EmptyRcs);
                for (int i = 0; i < state.HiddenRenderers.Count; i++)
                {
                    Renderer renderer = state.HiddenRenderers[i];
                    if (renderer != null)
                    {
                        renderer.enabled = true;
                    }
                }
                for (int i = 0; i < state.HiddenColliders.Count; i++)
                {
                    Collider collider = state.HiddenColliders[i];
                    if (collider != null)
                    {
                        collider.enabled = true;
                    }
                }
                state.HiddenRenderers.Clear();
                state.HiddenColliders.Clear();
                state.Hardpoint.ShowPylon(true);
                state.Jettisoned = false;
                state.EmptySince = -1f;
                if (Plugin.Diagnostics.Value)
                {
                    Plugin.Log.LogInfo("Restored rearmed store " + Describe(state));
                }
            }
            catch (Exception exception)
            {
                LogErrorOnce("Failed to restore store: " + exception);
            }
        }

        /// <summary>All live store records belonging to an aircraft.</summary>
        internal static List<StoreState> StatesFor(Aircraft aircraft)
        {
            List<StoreState> result = new List<StoreState>();
            if (aircraft == null)
            {
                return result;
            }
            PruneDestroyed();
            foreach (StoreState state in states.Values)
            {
                if (state != null && state.Aircraft == aircraft)
                {
                    result.Add(state);
                }
            }
            return result;
        }

        /// <summary>True when the store is an external expendable store that may be jettisoned at all.</summary>
        internal static bool IsJettisonable(StoreState state)
        {
            return state != null && state.Expendable && state.External && !state.BuiltIn && state.Mount != null;
        }

        /// <summary>True when the store is an external expendable store that still has rounds.</summary>
        internal static bool HasAmmo(StoreState state)
        {
            return state != null && state.Mount != null && TotalAmmo(state) > 0f;
        }

        /// <summary>Station that owns this hardpoint's weapons, resolved lazily after station organization.</summary>
        internal static WeaponStation ResolveStation(StoreState state)
        {
            if (state == null || state.Aircraft == null)
            {
                return null;
            }
            if (state.Station != null && StationContains(state, state.Station))
            {
                return state.Station;
            }
            state.Station = null;
            List<WeaponStation> stations = state.Aircraft.weaponStations;
            if (stations == null)
            {
                return null;
            }
            for (int i = 0; i < stations.Count; i++)
            {
                if (StationContains(state, stations[i]))
                {
                    state.Station = stations[i];
                    break;
                }
            }
            return state.Station;
        }

        /// <summary>True when the store's weapons feed the given station.</summary>
        internal static bool StationContains(StoreState state, WeaponStation station)
        {
            if (state == null || station == null || state.Weapons == null || station.Weapons == null)
            {
                return false;
            }
            for (int i = 0; i < state.Weapons.Length; i++)
            {
                Weapon weapon = state.Weapons[i];
                if (weapon != null && station.Weapons.Contains(weapon))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>Drops records whose aircraft, hardpoint or prefab has been destroyed.</summary>
        private static void PruneDestroyed()
        {
            List<Hardpoint> stale = null;
            foreach (KeyValuePair<Hardpoint, StoreState> pair in states)
            {
                StoreState state = pair.Value;
                if (state == null || state.Aircraft == null || state.Prefab == null || pair.Key == null
                    || pair.Key.part == null || pair.Key.part.IsDetached())
                {
                    if (stale == null)
                    {
                        stale = new List<Hardpoint>();
                    }
                    stale.Add(pair.Key);
                }
            }
            if (stale == null)
            {
                return;
            }
            for (int i = 0; i < stale.Count; i++)
            {
                states.Remove(stale[i]);
            }
        }

        /// <summary>Clears all tracked stores, used when the plugin or scene unloads.</summary>
        internal static void Clear()
        {
            states.Clear();
            pendingRearmFees.Clear();
            gunRequestAircraft = null;
            nextGunRequestTime = 0f;
        }

        /// <summary>Total live rounds across the mount's spawned weapons.</summary>
        internal static float TotalAmmo(StoreState state)
        {
            if (state == null || state.Weapons == null)
            {
                return 0f;
            }
            float total = 0f;
            for (int i = 0; i < state.Weapons.Length; i++)
            {
                Weapon weapon = state.Weapons[i];
                if (weapon == null)
                {
                    continue;
                }
                try
                {
                    total += weapon.GetAmmoTotal();
                }
                catch (Exception)
                {
                    // A destroyed or half-initialized weapon must never make an empty rack look loaded.
                }
            }
            return total;
        }

        /// <summary>Applies a mass, drag and RCS delta through the hardpoint helpers.</summary>
        private static void ApplyDelta(Hardpoint hardpoint, float mass, float drag, float rcs)
        {
            if (hardpoint == null)
            {
                return;
            }
            if (rcs != 0f)
            {
                hardpoint.ModifyRCS(rcs);
            }
            if (drag != 0f)
            {
                hardpoint.ModifyDrag(drag);
            }
            if (mass != 0f)
            {
                hardpoint.ModifyMass(mass);
            }
        }

        /// <summary>Disables the mount's renderers and colliders while leaving the prefab alive for rearming.</summary>
        private static void HideVisuals(StoreState state)
        {
            if (state.Prefab == null)
            {
                return;
            }
            Renderer[] renderers = state.Prefab.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                if (renderer != null && renderer.enabled)
                {
                    renderer.enabled = false;
                    state.HiddenRenderers.Add(renderer);
                }
            }
            Collider[] colliders = state.Prefab.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < colliders.Length; i++)
            {
                Collider collider = colliders[i];
                if (collider != null && collider.enabled)
                {
                    collider.enabled = false;
                    state.HiddenColliders.Add(collider);
                }
            }
        }

        /// <summary>Drops the record for one hardpoint before a fresh capture.</summary>
        private static void RemoveRecord(Hardpoint hardpoint)
        {
            if (hardpoint != null)
            {
                states.Remove(hardpoint);
            }
        }

        /// <summary>True when the hardpoint is an internal bay mount rather than an external rack.</summary>
        private static bool IsInternalBay(Hardpoint hardpoint, WeaponMount mount)
        {
            if (hardpoint.bayDoors != null && hardpoint.bayDoors.Length > 0)
            {
                return true;
            }
            return mount != null && (mount.missileBay || mount.Cargo || mount.Troops);
        }

        /// <summary>True when the mount carries expendable ordnance that this mod understands.</summary>
        private static bool IsExpendable(WeaponMount mount, Weapon[] weapons)
        {
            if (mount == null || weapons == null || weapons.Length == 0)
            {
                return false;
            }
            if (mount.Cargo || mount.Troops || mount.radar || mount.countermeasure || mount.tailHook || mount.slingloadHook)
            {
                return false;
            }
            WeaponInfo info = mount.info;
            if (info == null)
            {
                return false;
            }
            if (info.cargo || info.troops || info.sling || info.jammer || info.energy || info.mountedUnit)
            {
                return false;
            }
            for (int i = 0; i < weapons.Length; i++)
            {
                Weapon weapon = weapons[i];
                if (weapon == null)
                {
                    continue;
                }
                if (weapon is UnitCargo || weapon is MountedTroops || weapon is SlingloadHook || weapon is JammingPod
                    || weapon is MountedRadar || weapon is MountedUnit || weapon is SpecialFlareEjector
                    || weapon is SpecialSmokeEjector || weapon is Laser)
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>True when any spawned weapon is a gun or the mount info is a gun.</summary>
        private static bool HasGun(Weapon[] weapons, WeaponInfo info)
        {
            if (info != null && info.gun)
            {
                return true;
            }
            return HasWeaponOfType<Gun>(weapons);
        }

        /// <summary>True when any spawned weapon is of the given type.</summary>
        private static bool HasWeaponOfType<T>(Weapon[] weapons) where T : Weapon
        {
            if (weapons == null)
            {
                return false;
            }
            for (int i = 0; i < weapons.Length; i++)
            {
                if (weapons[i] is T)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>Readable mount name for action reports and logs.</summary>
        private static string MountName(StoreState state)
        {
            if (state == null || state.Mount == null)
            {
                return "store";
            }
            if (!string.IsNullOrEmpty(state.Mount.mountName))
            {
                return state.Mount.mountName;
            }
            if (state.Mount.info != null && !string.IsNullOrEmpty(state.Mount.info.weaponName))
            {
                return state.Mount.info.weaponName;
            }
            return state.Mount.name;
        }

        /// <summary>Compact description used by diagnostics logging.</summary>
        private static string Describe(StoreState state)
        {
            if (state == null)
            {
                return "<null>";
            }
            return (state.Aircraft != null ? state.Aircraft.unitName : "?") + "/" + MountName(state)
                + " hardpoint=" + (state.Hardpoint != null ? state.Hardpoint.HardpointIndex.ToString() : "?");
        }

        /// <summary>Formats a float with invariant culture for diagnostics.</summary>
        internal static string Format(float value)
        {
            return value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>Posts a short message to the local aircraft action report, if it is ours.</summary>
        internal static void Report(Aircraft aircraft, string text)
        {
            if (aircraft == null || string.IsNullOrEmpty(text) || !GameManager.IsLocalAircraft(aircraft))
            {
                return;
            }
            AircraftActionsReport report = SceneSingleton<AircraftActionsReport>.i;
            if (report != null)
            {
                report.ReportText(text, 3f);
            }
        }

        /// <summary>Logs a warning at most once per unique message to avoid per-frame log spam.</summary>
        private static string lastWarning;

        /// <summary>Logs a restore failure once instead of every frame.</summary>
        private static void LogErrorOnce(string message)
        {
            if (message == lastWarning)
            {
                return;
            }
            lastWarning = message;
            if (Plugin.Log != null)
            {
                Plugin.Log.LogWarning(message);
            }
        }
    }
}

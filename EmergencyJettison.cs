using System.Collections.Generic;
using UnityEngine;

// Contains the A2G store predicate and the emergency jettison execution path.
namespace NoJettison
{
    /// <summary>
    /// Emergency "Jettison A2G": zeroes every eligible external air-to-ground station and jettisons
    /// its empty racks. Internal bays, cargo, troops, A2A, guns and JATO are never touched.
    /// </summary>
    internal static class EmergencyJettison
    {
        /// <summary>True when the local aircraft currently has an eligible external A2G store with rounds.</summary>
        internal static bool HasEligibleStores(Aircraft aircraft)
        {
            if (aircraft == null || !Plugin.EmergencyEnabled.Value)
            {
                return false;
            }
            List<StoreState> states = StoreRegistry.StatesFor(aircraft);
            for (int i = 0; i < states.Count; i++)
            {
                StoreState state = states[i];
                if (!IsEligibleEmergency(state) || !StoreRegistry.HasAmmo(state))
                {
                    continue;
                }
                return true;
            }
            return false;
        }

        /// <summary>Runs the emergency jettison for the local aircraft, replicating it through the server when needed.</summary>
        internal static void TriggerFromLocalMenu(Aircraft aircraft)
        {
            if (aircraft == null || !Plugin.EmergencyEnabled.Value)
            {
                return;
            }
            if (aircraft.IsServer)
            {
                ApplyOnServer(aircraft);
                return;
            }
            JettisonNet.RequestEmergency(aircraft);
            StoreRegistry.Report(aircraft, "Requesting A2G jettison");
        }

        /// <summary>
        /// Server-side execution: zeroes each eligible station (replicating the ammo level) and
        /// jettisons the empty external racks.
        /// </summary>
        internal static void ApplyOnServer(Aircraft aircraft)
        {
            if (aircraft == null || aircraft.disabled)
            {
                return;
            }
            try
            {
                List<StoreState> states = StoreRegistry.StatesFor(aircraft);
                List<StoreState> eligible = new List<StoreState>();
                bool anyLoaded = false;
                for (int i = 0; i < states.Count; i++)
                {
                    StoreState state = states[i];
                    if (!IsEligibleEmergency(state))
                    {
                        continue;
                    }
                    eligible.Add(state);
                    if (StoreRegistry.HasAmmo(state))
                    {
                        anyLoaded = true;
                    }
                }
                if (eligible.Count == 0 || !anyLoaded)
                {
                    StoreRegistry.Report(aircraft, "No A2G stores to jettison");
                    return;
                }
                // Snapshot falling copies before zeroing so still-loaded weapons are included.
                if (Plugin.DebrisEnabled.Value)
                {
                    for (int i = 0; i < eligible.Count; i++)
                    {
                        JettisonDebris.Spawn(eligible[i]);
                    }
                }
                List<WeaponStation> stations = aircraft.weaponStations;
                if (stations != null)
                {
                    for (int i = 0; i < stations.Count; i++)
                    {
                        WeaponStation station = stations[i];
                        if (!IsA2G(station) || !StationIsAllEligible(states, eligible, station))
                        {
                            continue;
                        }
                        ZeroStation(aircraft, (byte)i, station);
                    }
                }
                for (int i = 0; i < eligible.Count; i++)
                {
                    if (!eligible[i].Jettisoned)
                    {
                        StoreRegistry.Jettison(eligible[i], false);
                    }
                }
                JettisonNet.BroadcastJettison(aircraft, eligible);
                StoreRegistry.Report(aircraft, "Jettisoned A2G stores");
            }
            catch (System.Exception exception)
            {
                Plugin.Log.LogError("Emergency jettison failed: " + exception);
            }
        }

        /// <summary>True when the store is an external expendable A2G store that may be emergency-jettisoned.</summary>
        private static bool IsEligibleEmergency(StoreState state)
        {
            if (!StoreRegistry.IsJettisonable(state))
            {
                return false;
            }
            if (state.Gun || state.Jato)
            {
                return false;
            }
            WeaponStation station = StoreRegistry.ResolveStation(state);
            return IsA2G(station);
        }

        /// <summary>True when a station is an air-to-ground station by weapon info or cargo flags.</summary>
        internal static bool IsA2G(WeaponStation station)
        {
            if (station == null || station.Cargo)
            {
                return false;
            }
            return IsA2G(station.WeaponInfo);
        }

        /// <summary>True when a weapon info describes an expendable air-to-ground store.</summary>
        internal static bool IsA2G(WeaponInfo info)
        {
            if (info == null)
            {
                return false;
            }
            if (info.cargo || info.troops || info.sling || info.energy || info.jammer || info.gun || info.jato || info.mountedUnit)
            {
                return false;
            }
            if (info.bomb || info.glideBomb)
            {
                return true;
            }
            if (info.effectiveness.antiRadar > 0f)
            {
                return true;
            }
            return info.effectiveness.antiSurface > 0f && info.effectiveness.antiSurface > info.effectiveness.antiAir;
        }

        /// <summary>True when every tracked hardpoint sharing the station is eligible, and at least one is.</summary>
        private static bool StationIsAllEligible(List<StoreState> states, List<StoreState> eligible, WeaponStation station)
        {
            bool any = false;
            for (int i = 0; i < states.Count; i++)
            {
                StoreState state = states[i];
                if (!StoreRegistry.StationContains(state, station))
                {
                    continue;
                }
                if (!eligible.Contains(state))
                {
                    return false;
                }
                any = true;
            }
            return any;
        }

        /// <summary>Zeroes the station locally and replicates the ammo level to every client.</summary>
        private static void ZeroStation(Aircraft aircraft, byte index, WeaponStation station)
        {
            try
            {
                if (Plugin.Diagnostics.Value)
                {
                    Plugin.Log.LogInfo("Emergency zeroing station " + index + " on " + aircraft.unitName);
                }
                station.SetAmmoLevel(0f);
                if (aircraft.networked && JettisonNet.ServerIsActive())
                {
                    aircraft.RpcSetStationAmmoLevel(index, 0f);
                }
            }
            catch (System.Exception exception)
            {
                Plugin.Log.LogError("Failed to zero station " + index + ": " + exception);
            }
        }
    }
}

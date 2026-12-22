using System;
using HarmonyLib;
using NuclearOption.SavedMission;
using UnityEngine;

// Installs the Harmony hooks for store capture, rearm restore and the radial menu action.
namespace NoJettison
{
    /// <summary>Contains the Harmony patches and their static callbacks.</summary>
    internal static class JettisonPatches
    {
        /// <summary>Installs every patch, logging and skipping any hook the game no longer exposes.</summary>
        internal static void Install(Harmony harmony)
        {
            Patch(harmony, AccessTools.Method(typeof(Hardpoint), "SpawnMount"),
                postfix: nameof(AfterSpawnMount));
            Patch(harmony, AccessTools.Method(typeof(Hardpoint), "RemoveMount"),
                prefix: nameof(BeforeRemoveMount));
            Patch(harmony, AccessTools.Method(typeof(WeaponStation), "Rearm"),
                postfix: nameof(AfterStationAmmoRestored));
            Patch(harmony, AccessTools.Method(typeof(WeaponStation), "SetAmmoLevel"),
                postfix: nameof(AfterStationAmmoRestored));
            Patch(harmony, AccessTools.Method(typeof(Rearmer), "ProcessRearmRequest"),
                prefix: nameof(BeforeProcessRearmRequest),
                postfix: nameof(AfterProcessRearmRequest));
            Patch(harmony, AccessTools.Method(typeof(RadialMenuMain), "SetupMain"),
                prefix: nameof(BeforeRadialSetupMain));
            Patch(harmony, AccessTools.Method(typeof(RadialMenuMain), "OpenMenu"),
                postfix: nameof(AfterRadialOpenMenu));
            Patch(harmony, AccessTools.Method(typeof(RadialMenuAction), "AllowedOnAircraft"),
                prefix: nameof(BeforeAllowedOnAircraft));
            Patch(harmony, AccessTools.Method(typeof(RadialMenuAction), "TriggerAction"),
                prefix: nameof(BeforeTriggerAction));
        }

        /// <summary>Patches one method when it exists.</summary>
        private static void Patch(Harmony harmony, System.Reflection.MethodInfo target, string prefix = null, string postfix = null)
        {
            if (target == null)
            {
                Plugin.Log.LogWarning("A game method needed by NoJettison was not found; a hook is unavailable.");
                return;
            }
            try
            {
                HarmonyMethod prefixMethod = prefix != null ? new HarmonyMethod(typeof(JettisonPatches), prefix) : null;
                HarmonyMethod postfixMethod = postfix != null ? new HarmonyMethod(typeof(JettisonPatches), postfix) : null;
                harmony.Patch(target, prefix: prefixMethod, postfix: postfixMethod);
            }
            catch (Exception exception)
            {
                Plugin.Log.LogError("Failed to patch " + target.DeclaringType.Name + "." + target.Name + ": " + exception);
            }
        }

        /// <summary>Captures the spawned mount after the stock code has added its empty rack values.</summary>
        private static void AfterSpawnMount(Hardpoint __instance, Aircraft aircraft, HardpointSet hardpointSet, GameObject __result)
        {
            Loadout.Mount mount = __instance != null ? __instance.GetMount() : Loadout.Mount.Empty;
            StoreRegistry.OnSpawnMount(__instance, aircraft, mount, hardpointSet, __result);
        }

        /// <summary>Restores a jettisoned hardpoint before the stock mount cleanup subtracts its empty values.</summary>
        private static void BeforeRemoveMount(Hardpoint __instance)
        {
            StoreRegistry.OnBeforeRemoveMount(__instance);
        }

        /// <summary>Restores jettisoned hardpoints when a station gets rounds again.</summary>
        private static void AfterStationAmmoRestored(WeaponStation __instance)
        {
            StoreRegistry.OnStationAmmoRestored(__instance);
        }

        /// <summary>Captures the dropped-rack replacement fee before the stock rearm runs.</summary>
        private static void BeforeProcessRearmRequest(Unit unitToRearm)
        {
            StoreRegistry.OnBeforeProcessRearmRequest(unitToRearm);
        }

        /// <summary>Charges the captured replacement fee when the stock rearm actually rearmed the unit.</summary>
        private static void AfterProcessRearmRequest(Unit unitToRearm, bool __result)
        {
            StoreRegistry.OnAfterProcessRearmRequest(unitToRearm, __result);
        }

        /// <summary>Adds the synthetic A2G emergency jettison action to the radial menu action array.</summary>
        private static void BeforeRadialSetupMain(RadialMenuMain __instance)
        {
            EmergencyRadialAction.Inject(__instance);
            EmergencyRadialAction.NoteAvailability(__instance);
        }

        /// <summary>Rebuilds the wheel when the action's availability changed since the last build.</summary>
        private static void AfterRadialOpenMenu(RadialMenuMain __instance)
        {
            EmergencyRadialAction.RefreshIfChanged(__instance);
        }

        /// <summary>Gates the synthetic action on the aircraft having eligible external A2G stores.</summary>
        private static bool BeforeAllowedOnAircraft(RadialMenuAction __instance, Aircraft aircraft, ref bool __result)
        {
            if (!EmergencyRadialAction.IsSynthetic(__instance))
            {
                return true;
            }
            __result = Plugin.EmergencyEnabled.Value && EmergencyJettison.HasEligibleStores(aircraft);
            return false;
        }

        /// <summary>Runs the emergency jettison for the synthetic action and skips the stock switch.</summary>
        private static bool BeforeTriggerAction(RadialMenuAction __instance, Aircraft aircraft)
        {
            if (!EmergencyRadialAction.IsSynthetic(__instance))
            {
                return true;
            }
            if (Plugin.EmergencyEnabled.Value)
            {
                EmergencyJettison.TriggerFromLocalMenu(aircraft);
            }
            return false;
        }
    }
}

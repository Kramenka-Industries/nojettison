using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

// Injects the synthetic radial-menu action for the emergency A2G jettison.
namespace NoJettison
{
    /// <summary>
    /// Creates one runtime <see cref="RadialMenuAction"/> and appends it to
    /// <c>RadialMenuMain.actionsMain</c>. The action is matched by reference, so the stock
    /// <c>ActionType</c> enum is never modified and the original switch stays a no-op for it.
    /// </summary>
    internal static class EmergencyRadialAction
    {
        /// <summary>Serialized action array on <c>RadialMenuMain</c>.</summary>
        private static readonly FieldInfo ActionsMainField =
            AccessTools.Field(typeof(RadialMenuMain), "actionsMain");
        /// <summary>Private aircraft reference on <c>RadialMenuMain</c>.</summary>
        private static readonly FieldInfo MenuAircraftField =
            AccessTools.Field(typeof(RadialMenuMain), "aircraft");
        /// <summary>Private main-menu rebuild method; invoked when our eligibility changes mid-sortie.</summary>
        private static readonly MethodInfo SetupMainMethod =
            AccessTools.Method(typeof(RadialMenuMain), "SetupMain");
        /// <summary>Private serialized action type on <c>RadialMenuAction</c>.</summary>
        private static readonly FieldInfo ActionTypeField =
            AccessTools.Field(typeof(RadialMenuAction), "actionType");
        /// <summary>Private serialized icon sprite on <c>RadialMenuAction</c>.</summary>
        private static readonly FieldInfo IconSpriteField =
            AccessTools.Field(typeof(RadialMenuAction), "iconSprite");
        /// <summary>Private serialized background sprite on <c>RadialMenuAction</c>.</summary>
        private static readonly FieldInfo BackgroundSpriteField =
            AccessTools.Field(typeof(RadialMenuAction), "backgroundSprite");

        /// <summary>The single synthetic action instance, created lazily from stock sprites.</summary>
        private static RadialMenuAction synthetic;
        /// <summary>Whether the last main-menu rebuild included the synthetic action.</summary>
        private static bool lastIncluded;
        /// <summary>Whether the last main-menu rebuild was evaluated at all.</summary>
        private static bool lastEvaluated;

        /// <summary>True when the supplied action is the synthetic A2G jettison action.</summary>
        internal static bool IsSynthetic(RadialMenuAction action)
        {
            return action != null && ReferenceEquals(action, synthetic);
        }

        /// <summary>Records whether the current rebuild will include the synthetic action.</summary>
        internal static void NoteAvailability(RadialMenuMain menu)
        {
            Aircraft aircraft = menu != null && MenuAircraftField != null
                ? MenuAircraftField.GetValue(menu) as Aircraft
                : null;
            lastIncluded = IsAvailable(aircraft);
            lastEvaluated = true;
        }

        /// <summary>
        /// Rebuilds the main wheel when the client toggled the action or the aircraft's eligible
        /// A2G stores changed since the last build, since the stock menu only rebuilds on an
        /// aircraft change.
        /// </summary>
        internal static void RefreshIfChanged(RadialMenuMain menu)
        {
            if (menu == null || SetupMainMethod == null || MenuAircraftField == null)
            {
                return;
            }
            try
            {
                Aircraft aircraft = MenuAircraftField.GetValue(menu) as Aircraft;
                bool wanted = IsAvailable(aircraft);
                if (lastEvaluated && wanted == lastIncluded)
                {
                    return;
                }
                SetupMainMethod.Invoke(menu, null);
            }
            catch (Exception exception)
            {
                Plugin.Log.LogWarning("Failed to refresh the radial menu action: " + exception);
            }
        }

        /// <summary>Whether the synthetic action should be offered for the aircraft under the current config.</summary>
        private static bool IsAvailable(Aircraft aircraft)
        {
            return aircraft != null && Plugin.EmergencyEnabled.Value && EmergencyJettison.HasEligibleStores(aircraft);
        }

        /// <summary>Appends the synthetic action to the menu's main action array once.</summary>
        internal static void Inject(RadialMenuMain menu)
        {
            if (menu == null || ActionsMainField == null)
            {
                return;
            }
            try
            {
                RadialMenuAction[] actions = ActionsMainField.GetValue(menu) as RadialMenuAction[];
                if (actions == null)
                {
                    return;
                }
                for (int i = 0; i < actions.Length; i++)
                {
                    if (IsSynthetic(actions[i]))
                    {
                        return;
                    }
                }
                if (synthetic == null)
                {
                    synthetic = CreateAction(actions);
                    if (synthetic == null)
                    {
                        return;
                    }
                }
                RadialMenuAction[] extended = new RadialMenuAction[actions.Length + 1];
                Array.Copy(actions, extended, actions.Length);
                extended[actions.Length] = synthetic;
                ActionsMainField.SetValue(menu, extended);
                if (Plugin.Diagnostics.Value)
                {
                    Plugin.Log.LogInfo("Injected radial action 'Jettison A2G' (" + actions.Length + " -> " + extended.Length + " actions)");
                }
            }
            catch (Exception exception)
            {
                Plugin.Log.LogError("Failed to inject the radial menu action: " + exception);
            }
        }

        /// <summary>Builds the synthetic no-op action and borrows stock menu sprites for its look.</summary>
        private static RadialMenuAction CreateAction(RadialMenuAction[] actions)
        {
            if (ActionTypeField == null)
            {
                Plugin.Log.LogWarning("RadialMenuAction.actionType was not found; the emergency radial action is unavailable.");
                return null;
            }
            RadialMenuAction template = null;
            for (int i = 0; i < actions.Length; i++)
            {
                RadialMenuAction action = actions[i];
                if (action == null)
                {
                    continue;
                }
                if (action.GetActionType() == RadialMenuAction.ActionType.NavLights)
                {
                    template = action;
                    break;
                }
                if (template == null)
                {
                    template = action;
                }
            }
            if (template == null)
            {
                Plugin.Log.LogWarning("No stock radial action was available as a sprite template.");
                return null;
            }
            RadialMenuAction action2 = ScriptableObject.CreateInstance<RadialMenuAction>();
            action2.name = "NoJettison Emergency A2G";
            action2.DisplayName = "Jettison A2G";
            action2.Caution = true;
            action2.weapon_number = -1;
            ActionTypeField.SetValue(action2, RadialMenuAction.ActionType.NavLights);
            if (IconSpriteField != null)
            {
                IconSpriteField.SetValue(action2, IconSpriteField.GetValue(template));
            }
            if (BackgroundSpriteField != null)
            {
                BackgroundSpriteField.SetValue(action2, BackgroundSpriteField.GetValue(template));
            }
            return action2;
        }
    }
}

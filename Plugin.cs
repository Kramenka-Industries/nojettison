using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

// Contains the BepInEx plugin entry point, its configuration and the update tick.
namespace NoJettison
{
    /// <summary>
    /// NoJettison: automatically jettisons empty external stores and returns their empty rack
    /// radar cross section, drag and mass, plus a radial-menu emergency action that jettisons
    /// all external air-to-ground stores of the local aircraft.
    /// </summary>
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public sealed class Plugin : BaseUnityPlugin
    {
        /// <summary>Unique plugin identifier used by BepInEx and mod managers.</summary>
        public const string PluginGuid = "ki.nojettison";
        /// <summary>Human readable plugin name.</summary>
        public const string PluginName = "NoJettison";
        /// <summary>Plugin version; kept in sync with the csproj Version by `just build`.</summary>
        public const string PluginVersion = "0.3.0";

        /// <summary>Logger used by the static Harmony callbacks and store registry.</summary>
        internal static ManualLogSource Log;

        /// <summary>Whether empty external stores are jettisoned automatically.</summary>
        internal static ConfigEntry<bool> AutoEnabled;
        /// <summary>Seconds an external store must stay empty before it is jettisoned.</summary>
        internal static ConfigEntry<float> AutoDelay;
        /// <summary>Whether empty external gun pods are also jettisoned automatically; kept off by default.</summary>
        internal static ConfigEntry<bool> EmptyGuns;
        /// <summary>Whether internal bay hardpoints are included; off keeps stores external only.</summary>
        internal static ConfigEntry<bool> IncludeInternalBays;
        /// <summary>Whether the radial-menu emergency A2G jettison action is available.</summary>
        internal static ConfigEntry<bool> EmergencyEnabled;
        /// <summary>Whether jettisoned stores spawn a client-side cosmetic falling copy of their meshes.</summary>
        internal static ConfigEntry<bool> DebrisEnabled;
        /// <summary>Seconds a cosmetic falling store copy lives before it is destroyed.</summary>
        internal static ConfigEntry<float> DebrisLifetime;
        /// <summary>Whether rearming a jettisoned rack charges the mount's empty cost again.</summary>
        internal static ConfigEntry<bool> ChargeJettisonedStores;
        /// <summary>Multiplier on the mount empty cost charged when a jettisoned rack is rearmed.</summary>
        internal static ConfigEntry<float> JettisonedStoreCostScale;
        /// <summary>Whether store capture, jettison and restore events are written to the BepInEx log.</summary>
        internal static ConfigEntry<bool> Diagnostics;

        /// <summary>Owns the Harmony patches installed by this plugin.</summary>
        private Harmony harmony;
        /// <summary>Accumulated real time used to poll the store registry at a fixed interval.</summary>
        private float nextPollTime;

        /// <summary>Binds the configuration, registers the Mirage message and installs every Harmony hook.</summary>
        private void Awake()
        {
            Log = Logger;
            AutoEnabled = Config.Bind("AutoJettison", "Enabled", true,
                "Automatically jettison external stores once their last round is gone.");
            AutoDelay = Config.Bind("AutoJettison", "DelaySeconds", 1f,
                new ConfigDescription("Seconds an external store must stay empty before it is jettisoned.",
                    new AcceptableValueRange<float>(0f, 10f)));
            EmptyGuns = Config.Bind("AutoJettison", "EmptyGuns", false,
                "Also auto-jettison empty external gun pods on the aircraft you fly. Per-client setting; the server mirrors the decision and charges the gun's rack replacement on rearm.");
            IncludeInternalBays = Config.Bind("AutoJettison", "IncludeInternalBays", false,
                "Also treat internal bay mounts (bay doors or missileBay) as jettisonable. Off keeps stores external only.");
            EmergencyEnabled = Config.Bind("EmergencyJettison", "Enabled", false,
                "Offer the 'Jettison A2G' action in the aircraft radial menu.");
            DebrisEnabled = Config.Bind("Visuals", "Debris", true,
                "Spawn a client-side cosmetic falling copy of jettisoned store meshes. Purely visual.");
            DebrisLifetime = Config.Bind("Visuals", "DebrisLifetimeSeconds", 12f,
                new ConfigDescription("Seconds before a cosmetic falling store copy is destroyed.",
                    new AcceptableValueRange<float>(1f, 120f)));
            ChargeJettisonedStores = Config.Bind("Rearm", "ChargeJettisonedStores", true,
                "Charge the mount's emptyCost again when a jettisoned rack is rearmed, because the dropped rack has to be replaced.");
            JettisonedStoreCostScale = Config.Bind("Rearm", "JettisonedStoreCostScale", 1f,
                new ConfigDescription("Multiplier on the mount's emptyCost charged when a jettisoned rack is rearmed.",
                    new AcceptableValueRange<float>(0f, 5f)));
            Diagnostics = Config.Bind("Diagnostics", "LogEvents", false,
                "Log store capture, jettison and restore events to the BepInEx log.");

            harmony = new Harmony(PluginGuid);
            JettisonPatches.Install(harmony);
            JettisonNet.RegisterSerializers();
            Log.LogInfo("NoJettison hooks installed.");
        }

        /// <summary>Polls empty stores and keeps the Mirage message handlers registered for the active session.</summary>
        private void Update()
        {
            try
            {
                JettisonNet.Tick();
                if (Time.timeSinceLevelLoad < nextPollTime)
                {
                    return;
                }
                nextPollTime = Time.timeSinceLevelLoad + 0.25f;
                StoreRegistry.Poll();
            }
            catch (Exception exception)
            {
                Log.LogError("NoJettison update failed: " + exception);
            }
        }

        /// <summary>Removes the Harmony patches and clears the per-scene store state.</summary>
        private void OnDestroy()
        {
            if (harmony != null)
            {
                harmony.UnpatchSelf();
                harmony = null;
            }
            StoreRegistry.Clear();
        }
    }
}

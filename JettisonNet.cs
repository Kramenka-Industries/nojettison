using System;
using System.Collections.Generic;
using System.Reflection;
using Mirage;
using Mirage.Serialization;
using NuclearOption.Networking;
using UnityEngine;

// Replicates jettison decisions between the modded server and clients.
namespace NoJettison
{
    /// <summary>Sent by a client whose local aircraft should emergency-jettison its external A2G stores.</summary>
    internal struct EmergencyJettisonRequest
    {
        /// <summary>Mod network protocol version; mismatched versions are ignored.</summary>
        public byte Protocol;
        /// <summary>Persistent unit id of the aircraft that should drop its A2G stores.</summary>
        public uint AircraftId;
    }

    /// <summary>
    /// Sent by a client whose own aircraft should jettison its empty external gun pods. The
    /// setting is per-client; the server validates the request and mirrors the result.
    /// </summary>
    internal struct GunJettisonRequest
    {
        /// <summary>Mod network protocol version; mismatched versions are ignored.</summary>
        public byte Protocol;
        /// <summary>Persistent unit id of the aircraft whose empty external guns should be dropped.</summary>
        public uint AircraftId;
    }

    /// <summary>
    /// Sent by the server to every peer when it jettisons external racks on an aircraft, so
    /// all peers hide the same hardpoints and return the same empty-rack values and rearm fee.
    /// </summary>
    internal struct StoreJettisonNotice
    {
        /// <summary>Mod network protocol version; mismatched versions are ignored.</summary>
        public byte Protocol;
        /// <summary>Persistent unit id of the aircraft that lost its racks.</summary>
        public uint AircraftId;
        /// <summary>Encoded (hardpoint set index &lt;&lt; 16 | local hardpoint index) entries.</summary>
        public uint[] Entries;
    }

    /// <summary>
    /// Registers the custom Mirage messages and drives the emergency and gun jettison flows.
    /// Both the host/server and every client run this mod, so the server always has the
    /// request handlers and every peer has the notice handler.
    /// </summary>
    internal static class JettisonNet
    {
        /// <summary>Protocol version of the message layouts.</summary>
        private const byte Protocol = 1;

        /// <summary>Whether the Mirage writer and reader delegates have been installed.</summary>
        private static bool serializersRegistered;
        /// <summary>Whether the server-side handlers are installed for the current server session.</summary>
        private static bool serverHandlersRegistered;
        /// <summary>Whether the client-side notice handler is installed for the current client session.</summary>
        private static bool clientHandlersRegistered;
        /// <summary>Cached network manager, resolved lazily from the scene.</summary>
        private static NetworkManagerNuclearOption manager;

        /// <summary>Installs the Mirage writer and reader delegates for every message.</summary>
        internal static void RegisterSerializers()
        {
            if (serializersRegistered)
            {
                return;
            }
            try
            {
                SetWriter<EmergencyJettisonRequest>(delegate(NetworkWriter writer, EmergencyJettisonRequest message)
                {
                    writer.WriteByte(message.Protocol);
                    writer.WriteUInt32(message.AircraftId);
                });
                SetReader<EmergencyJettisonRequest>(delegate(NetworkReader reader)
                {
                    return new EmergencyJettisonRequest
                    {
                        Protocol = reader.ReadByte(),
                        AircraftId = reader.ReadUInt32(),
                    };
                });
                SetWriter<GunJettisonRequest>(delegate(NetworkWriter writer, GunJettisonRequest message)
                {
                    writer.WriteByte(message.Protocol);
                    writer.WriteUInt32(message.AircraftId);
                });
                SetReader<GunJettisonRequest>(delegate(NetworkReader reader)
                {
                    return new GunJettisonRequest
                    {
                        Protocol = reader.ReadByte(),
                        AircraftId = reader.ReadUInt32(),
                    };
                });
                SetWriter<StoreJettisonNotice>(delegate(NetworkWriter writer, StoreJettisonNotice message)
                {
                    writer.WriteByte(message.Protocol);
                    writer.WriteUInt32(message.AircraftId);
                    uint[] entries = message.Entries ?? new uint[0];
                    int count = Mathf.Min(entries.Length, 255);
                    writer.WriteByte((byte)count);
                    for (int i = 0; i < count; i++)
                    {
                        writer.WriteUInt32(entries[i]);
                    }
                });
                SetReader<StoreJettisonNotice>(delegate(NetworkReader reader)
                {
                    byte protocol = reader.ReadByte();
                    uint aircraftId = reader.ReadUInt32();
                    int count = reader.ReadByte();
                    uint[] entries = new uint[count];
                    for (int i = 0; i < count; i++)
                    {
                        entries[i] = reader.ReadUInt32();
                    }
                    return new StoreJettisonNotice
                    {
                        Protocol = protocol,
                        AircraftId = aircraftId,
                        Entries = entries,
                    };
                });
                serializersRegistered = true;
            }
            catch (Exception exception)
            {
                Plugin.Log.LogError("Failed to register the jettison message serializers: " + exception);
            }
        }

        /// <summary>Registers the server handlers and the client notice handler per active session.</summary>
        internal static void Tick()
        {
            NetworkManagerNuclearOption current = ResolveManager();
            if (current == null)
            {
                return;
            }
            if (current.Server != null)
            {
                if (current.Server.Active && !serverHandlersRegistered)
                {
                    try
                    {
                        MessageHandler handler = current.Server.MessageHandler;
                        if (handler != null)
                        {
                            handler.RegisterHandler<EmergencyJettisonRequest>(OnEmergencyRequest, false);
                            handler.RegisterHandler<GunJettisonRequest>(OnGunRequest, false);
                            serverHandlersRegistered = true;
                            if (Plugin.Diagnostics.Value)
                            {
                                Plugin.Log.LogInfo("Registered the emergency and gun jettison server handlers.");
                            }
                        }
                    }
                    catch (Exception exception)
                    {
                        Plugin.Log.LogError("Failed to register the jettison server handlers: " + exception);
                    }
                }
                else if (!current.Server.Active && serverHandlersRegistered)
                {
                    serverHandlersRegistered = false;
                }
            }
            if (current.Client != null)
            {
                if (current.Client.Active && !clientHandlersRegistered)
                {
                    try
                    {
                        MessageHandler handler = current.Client.MessageHandler;
                        if (handler != null)
                        {
                            handler.RegisterHandler<StoreJettisonNotice>(OnStoreJettisonNotice, false);
                            clientHandlersRegistered = true;
                            if (Plugin.Diagnostics.Value)
                            {
                                Plugin.Log.LogInfo("Registered the store jettison notice client handler.");
                            }
                        }
                    }
                    catch (Exception exception)
                    {
                        Plugin.Log.LogError("Failed to register the jettison notice client handler: " + exception);
                    }
                }
                else if (!current.Client.Active && clientHandlersRegistered)
                {
                    clientHandlersRegistered = false;
                }
            }
        }

        /// <summary>True when a server session is active and station ammo RPCs and notices can be sent.</summary>
        internal static bool ServerIsActive()
        {
            NetworkManagerNuclearOption current = ResolveManager();
            return current != null && current.Server != null && current.Server.Active;
        }

        /// <summary>Sends the emergency jettison request for the local aircraft to the host.</summary>
        internal static void RequestEmergency(Aircraft aircraft)
        {
            if (aircraft == null)
            {
                return;
            }
            SendRequest(new EmergencyJettisonRequest
            {
                Protocol = Protocol,
                AircraftId = aircraft.persistentID.Id,
            }, aircraft, "emergency jettison");
        }

        /// <summary>Sends the empty-gun jettison request for the local aircraft to the host.</summary>
        internal static void RequestGunJettison(Aircraft aircraft)
        {
            if (aircraft == null)
            {
                return;
            }
            SendRequest(new GunJettisonRequest
            {
                Protocol = Protocol,
                AircraftId = aircraft.persistentID.Id,
            }, aircraft, "gun jettison");
        }

        /// <summary>Broadcasts the given tracked stores' hardpoints so every peer mirrors their jettison.</summary>
        internal static void BroadcastJettison(Aircraft aircraft, List<StoreState> states)
        {
            if (aircraft == null || states == null || states.Count == 0)
            {
                return;
            }
            List<uint> entries = new List<uint>();
            for (int i = 0; i < states.Count; i++)
            {
                StoreState state = states[i];
                if (state == null || state.SetIndex < 0 || state.LocalIndex < 0)
                {
                    continue;
                }
                entries.Add(Encode(state.SetIndex, state.LocalIndex));
            }
            if (entries.Count == 0)
            {
                return;
            }
            Broadcast(aircraft, entries.ToArray());
        }

        /// <summary>Sends a notice to every authenticated client except the host's own local client.</summary>
        private static void Broadcast(Aircraft aircraft, uint[] entries)
        {
            NetworkManagerNuclearOption current = ResolveManager();
            if (current == null || current.Server == null || !current.Server.Active || entries == null || entries.Length == 0)
            {
                return;
            }
            try
            {
                current.Server.SendToAll(new StoreJettisonNotice
                {
                    Protocol = Protocol,
                    AircraftId = aircraft.persistentID.Id,
                    Entries = entries,
                }, authenticatedOnly: true, excludeLocalPlayer: true, Channel.Reliable);
                if (Plugin.Diagnostics.Value)
                {
                    Plugin.Log.LogInfo("Broadcast jettison notice for " + aircraft.unitName + " (" + entries.Length + " hardpoints)");
                }
            }
            catch (Exception exception)
            {
                Plugin.Log.LogError("Failed to broadcast the jettison notice: " + exception);
            }
        }

        /// <summary>Serialises one client request to the host and reports when no host is available.</summary>
        private static void SendRequest<T>(T message, Aircraft aircraft, string what) where T : struct
        {
            RegisterSerializers();
            NetworkManagerNuclearOption current = ResolveManager();
            if (current == null || current.Client == null || !current.Client.Active)
            {
                StoreRegistry.Report(aircraft, "Jettison needs a modded host");
                return;
            }
            INetworkPlayer local = current.Client.Player;
            if (local == null)
            {
                StoreRegistry.Report(aircraft, "Jettison unavailable");
                return;
            }
            try
            {
                local.Send(message, Channel.Reliable);
                if (Plugin.Diagnostics.Value)
                {
                    Plugin.Log.LogInfo("Sent " + what + " request for " + aircraft.unitName);
                }
            }
            catch (Exception exception)
            {
                Plugin.Log.LogError("Failed to send the " + what + " request: " + exception);
            }
        }

        /// <summary>Validates the emergency request and applies the emergency jettison on the server.</summary>
        private static void OnEmergencyRequest(INetworkPlayer player, EmergencyJettisonRequest message)
        {
            if (message.Protocol != Protocol)
            {
                Plugin.Log.LogWarning("Ignoring emergency jettison request with protocol " + message.Protocol + ".");
                return;
            }
            Aircraft aircraft = ResolveOwnedAircraft(player, message.AircraftId);

            if (aircraft == null)
            {
                return;
            }
            EmergencyJettison.ApplyOnServer(aircraft);
        }

        /// <summary>
        /// Validates a client's empty-gun jettison request against the server's own ammo state,
        /// jettisons those empty external guns on the server and mirrors the result to every peer.
        /// </summary>
        private static void OnGunRequest(INetworkPlayer player, GunJettisonRequest message)
        {
            if (message.Protocol != Protocol)
            {
                Plugin.Log.LogWarning("Ignoring gun jettison request with protocol " + message.Protocol + ".");
                return;
            }
            Aircraft aircraft = ResolveOwnedAircraft(player, message.AircraftId);
            if (aircraft == null)
            {
                return;
            }
            List<StoreState> guns = StoreRegistry.EmptyExternalGuns(aircraft);
            if (guns.Count == 0)
            {
                if (Plugin.Diagnostics.Value)
                {
                    Plugin.Log.LogInfo("Gun jettison request for " + aircraft.unitName + " had no empty external gun to jettison.");
                }
                return;
            }
            for (int i = 0; i < guns.Count; i++)
            {
                StoreRegistry.Jettison(guns[i], false);
            }
            BroadcastJettison(aircraft, guns);
        }

        /// <summary>Applies a server jettison notice to this peer's local copies of the racks.</summary>
        private static void OnStoreJettisonNotice(INetworkPlayer player, StoreJettisonNotice message)
        {
            if (message.Protocol != Protocol || message.Entries == null)
            {
                return;
            }
            Unit unit;
            if (!new PersistentID { Id = message.AircraftId }.TryGetUnit(out unit))
            {
                return;
            }
            Aircraft aircraft = unit as Aircraft;
            if (aircraft == null)
            {
                return;
            }
            for (int i = 0; i < message.Entries.Length; i++)
            {
                uint entry = message.Entries[i];
                int setIndex = (int)(entry >> 16);
                int localIndex = (int)(entry & 0xFFFF);
                if (StoreRegistry.ApplyRemoteJettison(aircraft, setIndex, localIndex) && Plugin.Diagnostics.Value)
                {
                    Plugin.Log.LogInfo("Mirrored jettison on " + aircraft.unitName + " set " + setIndex + " hardpoint " + localIndex);
                }
            }
        }

        /// <summary>Resolves a unit id to an aircraft the requesting client is allowed to command.</summary>
        private static Aircraft ResolveOwnedAircraft(INetworkPlayer player, uint aircraftId)
        {
            Unit unit;
            if (!new PersistentID { Id = aircraftId }.TryGetUnit(out unit))
            {
                return null;
            }
            Aircraft aircraft = unit as Aircraft;
            if (aircraft == null || aircraft.disabled || aircraft.Player == null)
            {
                return null;
            }
            if (aircraft.Owner != player)
            {
                Plugin.Log.LogWarning("Ignoring jettison request from a client that does not own " + aircraft.unitName + ".");
                return null;
            }
            return aircraft;
        }

        /// <summary>Encodes a hardpoint identity into one stable 32-bit value.</summary>
        private static uint Encode(int setIndex, int localIndex)
        {
            return ((uint)setIndex << 16) | (uint)localIndex;
        }

        /// <summary>Resolves and caches the active network manager without logging preload errors.</summary>
        private static NetworkManagerNuclearOption ResolveManager()
        {
            if (manager != null)
            {
                return manager;
            }
            manager = UnityEngine.Object.FindAnyObjectByType<NetworkManagerNuclearOption>();
            return manager;
        }

        /// <summary>Installs a Mirage serializer delegate, whose setter is internal to the Mirage assembly.</summary>
        private static void SetWriter<T>(Action<NetworkWriter, T> write)
        {
            MethodInfo setter = typeof(Writer<T>).GetProperty("Write", BindingFlags.Public | BindingFlags.Static).GetSetMethod(true);
            if (setter == null)
            {
                throw new MissingMethodException("Writer<" + typeof(T).Name + ">.Write setter was not found.");
            }
            setter.Invoke(null, new object[] { write });
        }

        /// <summary>Installs a Mirage deserializer delegate, whose setter is internal to the Mirage assembly.</summary>
        private static void SetReader<T>(Func<NetworkReader, T> read)
        {
            MethodInfo setter = typeof(Reader<T>).GetProperty("Read", BindingFlags.Public | BindingFlags.Static).GetSetMethod(true);
            if (setter == null)
            {
                throw new MissingMethodException("Reader<" + typeof(T).Name + ">.Read setter was not found.");
            }
            setter.Invoke(null, new object[] { read });
        }
    }
}

using System;
using UnityEngine;

// Spawns a cosmetic, collision-free falling copy of a jettisoned store's meshes.
namespace NoJettison
{
    /// <summary>
    /// Client-side cosmetic debris for a jettisoned rack or emergency-dropped store. It copies
    /// only mesh renderers onto a fresh scene-root rigidbody on the ignore-collisions layer, so
    /// it carries no game components and cannot affect damage, ammo or network state.
    /// </summary>
    internal static class JettisonDebris
    {
        /// <summary>Builds a falling visual copy at the mount's current world pose.</summary>
        internal static void Spawn(StoreState state)
        {
            if (state == null || state.Prefab == null || state.Aircraft == null)
            {
                return;
            }
            try
            {
                MeshRenderer[] renderers = state.Prefab.GetComponentsInChildren<MeshRenderer>(false);
                if (renderers.Length == 0)
                {
                    return;
                }
                Transform source = state.Prefab.transform;
                GameObject root = new GameObject("NoJettison Debris");
                root.layer = PhysicsLayers.IgnoreCollisions;
                root.transform.SetParent(null, true);
                root.transform.position = source.position;
                root.transform.rotation = source.rotation;
                int parts = 0;
                for (int i = 0; i < renderers.Length; i++)
                {
                    MeshRenderer renderer = renderers[i];
                    if (renderer == null || !renderer.enabled)
                    {
                        continue;
                    }
                    MeshFilter filter = renderer.GetComponent<MeshFilter>();
                    if (filter == null || filter.sharedMesh == null)
                    {
                        continue;
                    }
                    GameObject part = new GameObject(renderer.name);
                    part.layer = PhysicsLayers.IgnoreCollisions;
                    part.transform.SetParent(root.transform, false);
                    part.transform.position = renderer.transform.position;
                    part.transform.rotation = renderer.transform.rotation;
                    part.transform.localScale = renderer.transform.lossyScale;
                    part.AddComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
                    MeshRenderer copy = part.AddComponent<MeshRenderer>();
                    copy.sharedMaterials = renderer.sharedMaterials;
                    copy.shadowCastingMode = renderer.shadowCastingMode;
                    copy.receiveShadows = renderer.receiveShadows;
                    parts++;
                }
                if (parts == 0)
                {
                    UnityEngine.Object.Destroy(root);
                    return;
                }
                Rigidbody body = root.AddComponent<Rigidbody>();
                body.mass = Mathf.Max(state.EmptyMass, 20f);
                body.useGravity = true;
                body.linearDamping = 0.02f;
                body.angularDamping = 0.05f;
                Vector3 inherited = state.Aircraft.rb != null ? state.Aircraft.rb.linearVelocity : Vector3.zero;
                body.linearVelocity = inherited
                    - state.Aircraft.transform.forward * 1.5f
                    - state.Aircraft.transform.up * 1f
                    + UnityEngine.Random.insideUnitSphere * 0.4f;
                body.angularVelocity = UnityEngine.Random.insideUnitSphere * 2.5f;
                UnityEngine.Object.Destroy(root, Mathf.Max(1f, Plugin.DebrisLifetime.Value));
            }
            catch (Exception exception)
            {
                Plugin.Log.LogWarning("Failed to spawn jettison debris: " + exception);
            }
        }
    }
}

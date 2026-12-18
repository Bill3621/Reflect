using System;
using System.Collections.Generic;
using FlaxEngine;

namespace Reflect;

/// <summary>
/// Attach to the root Actor of any networked object.
/// </summary>
public class NetworkIdentity : Script
{

    [ShowInEditor]
    [ReadOnly]
    public uint NetId { get; internal set; }

    [ShowInEditor]
    [ReadOnly]
    public Guid SceneId { get; internal set; }

    public bool IsSceneObject => SceneId != Guid.Empty;

    [ReadOnly]
    public Guid AssetId;

    public static bool IsServer => NetworkManager.IsServer;
    public static bool IsClient => NetworkManager.IsClient;

    public NetworkConnection Owner { get; internal set; }

    public bool IsOwnedLocally { get; internal set; }

    private NetworkScript[] _scripts;
    public NetworkScript[] Scripts
    {
        get
        {
            if (_scripts != null) return _scripts;

            var found = new List<NetworkScript>();
            Collect(Actor, found);
            if (found.Count > byte.MaxValue + 1)
                throw new InvalidOperationException($"{Actor.Name} has {found.Count} NetworkScripts; at most {byte.MaxValue + 1} are supported per NetworkIdentity.");

            _scripts = [.. found];
            for (var i = 0; i < _scripts.Length; i++)
            {
                _scripts[i].Identity = this;
                _scripts[i].ComponentIndex = (byte)i;
            }
            return _scripts;
        }
    }

    private static void Collect(Actor actor, List<NetworkScript> found)
    {
        foreach (var script in actor.Scripts)
            if (script is NetworkScript ns)
                found.Add(ns);

        foreach (var child in actor.Children)
            if (child.GetScript<NetworkIdentity>() == null)
                Collect(child, found);
    }

    public T GetNetworkScript<T>() where T : NetworkScript
    {
        foreach (var script in Scripts)
            if (script is T match)
                return match;
        return null;
    }

    internal void NotifyDespawn()
    {
        foreach (var script in Scripts)
        {
            try { script.OnNetworkDespawn(); }
            catch (Exception ex) { Debug.LogException(ex); }
        }
    }

    internal void ResetNetworkState()
    {
        NetId = 0;
        Owner = null;
        IsOwnedLocally = false;
    }

    public bool AnyDirty()
    {
        var s = Scripts;
        for(int i = 0; i < s.Length; i++)
            if (s[i].AnyDirty())
                return true;
        return false;
    }
}

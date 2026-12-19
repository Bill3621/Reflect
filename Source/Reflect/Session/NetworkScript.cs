using System;
using FlaxEngine;

namespace Reflect;

[RequireScript(typeof(NetworkIdentity))]
public abstract class NetworkScript : Script
{
    public NetworkIdentity Identity { get; internal set; }
    public byte ComponentIndex { get; internal set; }

    public bool IsServer => Identity != null && NetworkIdentity.IsServer;
    public bool IsClient => Identity != null && NetworkIdentity.IsClient;
    public bool HasAuthority => Identity != null && (NetworkIdentity.IsServer || Identity.IsOwnedLocally);

    private ISyncVar[] _syncVars;
    public ISyncVar[] SyncVars => _syncVars ??= SyncFields.Discover(this, typeof(NetworkScript));

    public bool AnyDirty() => SyncFields.AnyDirty(SyncVars);
    public void SerializeFull(NetworkWriter w) => SyncFields.Write(SyncVars, w, true);
    public void Deserialize(NetworkReader r, bool initialState) => SyncFields.Read(SyncVars, r, initialState);

    public void SerializeDelta(NetworkWriter w)
    {
        SyncFields.Write(SyncVars, w, false);
        SyncFields.ClearDirty(SyncVars);
    }

    protected void SendCommand(string methodName, params object[] args)
    {
        var nm = NetworkManager.Instance;
        if (nm == null || !NetworkManager.IsClient)
        {
            Debug.LogError("SendCommand requires an active client.");
            return;
        }

        var info = RpcRegistry.GetByName(GetType(), methodName);

        var w = new NetworkWriter();
        w.BeginMessage(MsgType.Command);
        w.WriteUIntVar(Identity.NetId);
        w.WriteByte(ComponentIndex);
        w.WriteUIntVar(info.Id);
        RpcArgs.Write(w, info, args);
        w.FinishMessage();

        nm.Client.Send(w.ToSegment(), info.ChannelType);
    }

    protected void SendClientRpc(string methodName, params object[] args)
    {
        var nm = NetworkManager.Instance;
        if (nm == null || !NetworkManager.IsServer)
        {
            Debug.LogError("SendClientRpc requires an active server.");
            return;
        }

        var info = RpcRegistry.GetByName(GetType(), methodName);

        var w = new NetworkWriter();
        w.BeginMessage(MsgType.ClientRpc);
        w.WriteUIntVar(Identity.NetId);
        w.WriteByte(ComponentIndex);
        w.WriteUIntVar(info.Id);
        RpcArgs.Write(w, info, args);
        w.FinishMessage();

        nm.Server.SendToObservers(Identity, w.ToSegment(), info.ChannelType);
    }

    protected void SendTargetRpc(NetworkConnection target, string methodName, params object[] args)
    {
        var nm = NetworkManager.Instance;
        if (nm == null || !NetworkManager.IsServer)
        {
            Debug.LogError("SendClientRpc requires an active server.");
            return;
        }

        var info = RpcRegistry.GetByName(GetType(), methodName);

        var w = new NetworkWriter();
        w.BeginMessage(MsgType.TargetRpc);
        w.WriteUIntVar(Identity.NetId);
        w.WriteByte(ComponentIndex);
        w.WriteUIntVar(info.Id);
        RpcArgs.Write(w, info, args);
        w.FinishMessage();

        nm.Server.SendToConnection(target, w.ToSegment(), info.ChannelType);
    }

    internal void DispatchRpc(ushort rpcId, ArraySegment<byte> argSeg)
    {
        var map = RpcRegistry.Get(GetType());
        if (!map.TryGetValue(rpcId, out var info))
        {
            Debug.LogError($"{GetType().Name}: unknown rpcId {rpcId}");
            return;
        }
        var args = RpcArgs.Parse(argSeg, info);
        info.Method.Invoke(this, args);
    }

    public virtual void OnNetworkSpawn() {}
    public virtual void OnNetworkDespawn() {}
}

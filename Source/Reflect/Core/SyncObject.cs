using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Reflect;

/// <summary>A group of synchronized fields with its own dirty mask.</summary>
public abstract class SyncObject : ISyncVar
{
    private ISyncVar[] _fields;
    private ISyncVar[] Fields => _fields ??= SyncFields.Discover(this, typeof(SyncObject));

    public bool IsDirty => SyncFields.AnyDirty(Fields);
    public void ClearDirty() => SyncFields.ClearDirty(Fields);
    public void SerializeFull(NetworkWriter w) => SyncFields.Write(Fields, w, true);
    public void SerializeDelta(NetworkWriter w) => SyncFields.Write(Fields, w, false);
    public void DeserializeFull(NetworkReader r) => SyncFields.Read(Fields, r, true);
    public void DeserializeDelta(NetworkReader r) => SyncFields.Read(Fields, r, false);
}

internal static class SyncFields
{
    private static readonly Dictionary<Type, FieldInfo[]> Layouts = [];

    public static ISyncVar[] Discover(object owner, Type baseType)
    {
        var type = owner.GetType();
        if (!Layouts.TryGetValue(type, out var layout))
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            var fields = new List<FieldInfo>();
            for (var current = type; current != baseType; current = current.BaseType)
                fields.AddRange(current.GetFields(flags).Where(f => typeof(ISyncVar).IsAssignableFrom(f.FieldType)));

            if (fields.Count > 64)
                throw new InvalidOperationException($"{type.Name} has {fields.Count} SyncVars. At most 64 are supported.");

            layout = fields.OrderBy(f => f.Name, StringComparer.Ordinal)
                .ThenBy(f => f.DeclaringType.FullName, StringComparer.Ordinal).ToArray();
            Layouts.Add(type, layout);
        }

        var values = new ISyncVar[layout.Length];
        for (var i = 0; i < layout.Length; i++)
            values[i] = (ISyncVar)layout[i].GetValue(owner) ?? throw new InvalidOperationException($"{type.Name}.{layout[i].Name} must be initialized.");
        return values;
    }

    public static bool AnyDirty(ISyncVar[] fields)
    {
        foreach (var field in fields)
            if (field.IsDirty) return true;
        return false;
    }

    public static void ClearDirty(ISyncVar[] fields)
    {
        foreach (var field in fields)
            if (field.IsDirty) field.ClearDirty();
    }

    public static void Write(ISyncVar[] fields, NetworkWriter w, bool full)
    {
        ulong mask = 0;
        for (var i = 0; i < fields.Length; i++)
            if (full || fields[i].IsDirty)
                mask |= 1UL << i;

        w.WriteULongVar(mask);
        for (var i = 0; i < fields.Length; i++)
        {
            if ((mask & (1UL << i)) == 0) continue;
            if (full) fields[i].SerializeFull(w);
            else fields[i].SerializeDelta(w);
        }
    }

    public static void Read(ISyncVar[] fields, NetworkReader r, bool full)
    {
        var mask = r.ReadULongVar();
        for (var i = 0; i < fields.Length; i++)
        {
            if ((mask & (1UL << i)) == 0) continue;
            if (full) fields[i].DeserializeFull(r);
            else fields[i].DeserializeDelta(r);
        }
    }
}

using System;
using System.Collections;
using System.Collections.Generic;
using FlaxEngine;

namespace Reflect;

public sealed class SyncList<T> : ISyncVar, IReadOnlyList<T>
{
    private enum Op : byte
    {
        Add, Set, Insert, RemoveAt, Clear, Update
    }

    private readonly List<T> _items = [];
    private readonly List<(Op, int index, T value)> _ops = [];

    private static readonly bool TracksFields = typeof(SyncObject).IsAssignableFrom(typeof(T));
    private readonly HashSet<SyncObject> _fullItems = TracksFields ? new(ReferenceEqualityComparer.Instance) : null;
    private readonly List<int> _updates = TracksFields ? [] : null;

    public event Action<int, T> OnAdd;
    public event Action<int, T, T> OnSet;
    public event Action<int, T> OnRemove;
    public event Action OnClear;
    
    public bool IsDirty
    {
        get
        {
            if (_ops.Count > 0) return true;
            if (!TracksFields) return false;
            foreach (var item in _items)
                if (item is SyncObject { IsDirty: true }) return true;
            return false;
        }
    }

    public void ClearDirty()
    {
        _ops.Clear();
        if (!TracksFields) return;
        _fullItems.Clear();
        foreach (var item in _items)
            if (item is SyncObject { IsDirty: true } child) child.ClearDirty();
    }

    private static void ValidateItem(T item)
    {
        if (!TracksFields) return;
        if (item is not SyncObject child || child.GetType() != typeof(T))
            throw new ArgumentException($"Expected a non-null instance of {typeof(T).Name}.", nameof(item));
    }

    public void Add(T item)
    {
        ValidateItem(item);
        _items.Add(item);
        _ops.Add((Op.Add, _items.Count - 1, item));
    }

    public void Insert(int index, T item)
    {
        ValidateItem(item);
        _items.Insert(index, item);
        _ops.Add((Op.Insert, index, item));
    }
    
    public void RemoveAt(int index)
    {
        _items.RemoveAt(index);
        _ops.Add((Op.RemoveAt, index, default));
    }
    
    public bool Remove(T item)
    {
        var i = _items.IndexOf(item);
        if (i < 0) return false;
        RemoveAt(i);
        return true;
    }

    public void Clear()
    {
        _items.Clear();
        _ops.Add((Op.Clear, 0, default));
    }

    [NoSerialize]
    public T this[int index]
    {
        get => _items[index];
        set
        {
            ValidateItem(value);
            _items[index] = value;
            _ops.Add((Op.Set, index, value));
        }
    }

    public int Count => _items.Count;
    public int IndexOf(T item) => _items.IndexOf(item);
    public bool Contains(T item) => _items.Contains(item);
    public IEnumerator<T> GetEnumerator() => _items.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    
    private static void WriteItem(NetworkWriter w, T item)
    {
        if (TracksFields && item is SyncObject child) child.SerializeFull(w);
        else w.Write(item);
    }

    private static T ReadItem(NetworkReader r)
    {
        if (!TracksFields) return r.Read<T>();
        var item = Activator.CreateInstance<T>();
        var child = (SyncObject)(object)item;
        child.DeserializeFull(r);
        child.ClearDirty();
        return item;
    }

    public void SerializeFull(NetworkWriter w)
    {
        w.WriteUIntVar((uint)_items.Count);
        foreach (var item in _items)
            WriteItem(w, item);
    }

    public void DeserializeFull(NetworkReader r)
    {
        _items.Clear();
        var n = (int)r.ReadUIntVar();
        for (var i = 0; i < n; i++)
            _items.Add(ReadItem(r));
    }

    public void SerializeDelta(NetworkWriter w)
    {
        // Structural operations carry full values. Update surviving objects at their final indices.
        if (TracksFields)
        {
            _updates.Clear();
            foreach (var (_, _, value) in _ops)
                if (value is SyncObject item) _fullItems.Add(item);
            for (var i = 0; i < _items.Count; i++)
                if (_items[i] is SyncObject { IsDirty: true } child && !_fullItems.Contains(child))
                    _updates.Add(i);
        }

        w.WriteUIntVar((uint)(_ops.Count + (_updates?.Count ?? 0)));
        foreach (var (op, index, value) in _ops)
        {
            w.WriteByte((byte)op);
            switch (op)
            {
                case Op.Add: WriteItem(w, value); break;
                case Op.Insert:
                case Op.Set: w.WriteUIntVar((uint)index); WriteItem(w, value); break;
                case Op.RemoveAt: w.WriteUIntVar((uint)index); break;
                case Op.Clear: break;
            }
        }

        if (!TracksFields) return;
        foreach (var index in _updates)
        {
            w.WriteByte((byte)Op.Update);
            w.WriteUIntVar((uint)index);
            ((SyncObject)(object)_items[index]).SerializeDelta(w);
        }
    }

    public void DeserializeDelta(NetworkReader r)
    {
        var count = (int)r.ReadUIntVar();
        for (var n = 0; n < count; n++)
        {
            var op = (Op)r.ReadByte();
            switch (op)
            {
                case Op.Add:
                {
                    var v = ReadItem(r);
                    _items.Add(v);
                    OnAdd?.Invoke(_items.Count - 1, v);
                    break;
                }
                case Op.Insert:
                {
                    var i = (int)r.ReadUIntVar();
                    var v = ReadItem(r);
                    _items.Insert(i, v);
                    OnAdd?.Invoke(i, v);
                    break;
                }
                case Op.Set:
                {
                    var i = (int)r.ReadUIntVar();
                    var v = ReadItem(r);
                    var old = _items[i];
                    _items[i] = v;
                    OnSet?.Invoke(i, old, v);
                    break;
                }
                case Op.Update:
                {
                    var i = (int)r.ReadUIntVar();
                    ((SyncObject)(object)_items[i]).DeserializeDelta(r);
                    break;
                }
                case Op.RemoveAt:
                {
                    var i = (int)r.ReadUIntVar();
                    var removed = _items[i];
                    _items.RemoveAt(i);
                    OnRemove?.Invoke(i, removed);
                    break;
                }
                case Op.Clear:
                    _items.Clear();
                    OnClear?.Invoke();
                    break;
            }
        }
    }
}

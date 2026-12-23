using System.Numerics;

namespace Overcore.Netcode;

/// <summary>A 64-bit FNV-1a hash over exact float bits.</summary>
public struct StateHash
{
    private const ulong Offset = 14695981039346656037UL;
    private const ulong Prime = 1099511628211UL;

    private ulong _value;
    private bool _used;

    public readonly ulong Value => _used ? _value : Offset;

    public void Add(uint data)
    {
        ulong hash = Value;
        for (int shift = 0; shift < 32; shift += 8)
        {
            hash = (hash ^ ((data >> shift) & 0xFF)) * Prime;
        }

        _value = hash;
        _used = true;
    }

    public void Add(int data) => Add(unchecked((uint)data));

    public void Add(bool data) => Add(data ? 1u : 0u);

    public void Add(float data) => Add(BitConverter.SingleToUInt32Bits(data));

    public void Add(Vector2 data)
    {
        Add(data.X);
        Add(data.Y);
    }

    public void Add(Vector3 data)
    {
        Add(data.X);
        Add(data.Y);
        Add(data.Z);
    }
}

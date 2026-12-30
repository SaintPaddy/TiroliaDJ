namespace TiroliaDJ.Core.Streaming;

/// <summary>
/// The audio on its way from the audio thread to the stream (audit 26 dec). Before, the audio thread made a new byte
/// array for every block (about 13 a second, for as long as the stream ran) and handed it over through a
/// <c>BlockingCollection</c>, which takes a lock. Now there is a fixed ring of slots: the audio thread writes 16-bit PCM
/// into the next free slot, the encoder thread reads it and gives the slot back. No locks, and no new memory once each
/// slot has been used once (only a longer block than before makes a slot grow).
/// <para>One writer (the audio thread) and one reader (the encoder thread), like the old queue. A full ring drops the
/// newest block, as the old queue's limit did: the stream then lags behind and the encoder catches up.</para>
/// </summary>
internal sealed class PcmRing
{
    private readonly byte[]?[] _slots;
    private readonly int[] _lengths;
    private long _written;          // blocks written; only the audio thread changes it
    private long _read;             // blocks handed back; only the encoder thread changes it
    private int _allocations;

    public PcmRing(int capacity)
    {
        _slots = new byte[]?[capacity];
        _lengths = new int[capacity];
    }

    public int Capacity => _slots.Length;

    /// <summary>Blocks waiting for the encoder.</summary>
    public int Count => (int)(Volatile.Read(ref _written) - Volatile.Read(ref _read));

    /// <summary>How often a slot got new memory (tests: it stops once the ring is warm).</summary>
    public int Allocations => Volatile.Read(ref _allocations);

    /// <summary>Set when the stream stops: the audio thread then writes nothing more.</summary>
    public volatile bool Closed;

    /// <summary>
    /// Audio thread: converts <paramref name="count"/> float samples to 16-bit PCM in the next free slot. False when the
    /// ring is full (the block is dropped) or closed. Never waits, never takes a lock.
    /// </summary>
    public bool TryWrite(float[] buf, int offset, int count)
    {
        if (Closed || count <= 0) return false;
        long w = _written;
        if (w - Volatile.Read(ref _read) >= _slots.Length) return false;
        int i = (int)(w % _slots.Length);
        int bytes = count * 2;
        var slot = _slots[i];
        if (slot == null || slot.Length < bytes)
        {
            _slots[i] = slot = new byte[bytes];
            Interlocked.Increment(ref _allocations);
        }
        for (int k = 0; k < count; k++)
        {
            float f = Math.Clamp(buf[offset + k], -1f, 1f);
            short v = (short)(f * 32767f);
            slot[k * 2] = (byte)(v & 0xFF);
            slot[k * 2 + 1] = (byte)((v >> 8) & 0xFF);
        }
        _lengths[i] = bytes;
        Volatile.Write(ref _written, w + 1);            // the slot is filled before the reader can see it
        return true;
    }

    /// <summary>Encoder thread: the oldest block, without taking it; <see cref="Release"/> when done with it.</summary>
    public bool TryPeek(out byte[] data, out int length)
    {
        long r = _read;
        if (r == Volatile.Read(ref _written)) { data = Array.Empty<byte>(); length = 0; return false; }
        int i = (int)(r % _slots.Length);
        data = _slots[i]!;
        length = _lengths[i];
        return true;
    }

    /// <summary>Encoder thread: gives the block of <see cref="TryPeek"/> back to the audio thread.</summary>
    public void Release() => Volatile.Write(ref _read, _read + 1);

    /// <summary>Encoder thread: drops everything waiting (stale audio from before a reconnect).</summary>
    public void Clear() => Volatile.Write(ref _read, Volatile.Read(ref _written));
}

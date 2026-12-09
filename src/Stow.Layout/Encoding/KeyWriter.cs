using System;

namespace Stow.Layout.Encoding;

/// <summary>
/// Writes into one buffer. Components are not allocated on their own;
/// the finished key is copied out once.
/// </summary>
internal ref struct KeyWriter
{
    private readonly Span<byte> _buffer;
    private int _pos;

    public KeyWriter(Span<byte> buffer)
    {
        _buffer = buffer;
        _pos = 0;
    }

    public int Position => _pos;

    public void WriteByte(byte value)
    {
        _buffer[_pos++] = value;
    }

    public void Write(scoped ReadOnlySpan<byte> bytes)
    {
        bytes.CopyTo(_buffer[_pos..]);
        _pos += bytes.Length;
    }

    public void ComplementFrom(int start)
    {
        for (var i = start; i < _pos; i++)
        {
            _buffer[i] = (byte)~_buffer[i];
        }
    }
}

/// <summary>Reads a key written by <see cref="KeyWriter"/>.</summary>
internal ref struct KeyReader
{
    private readonly ReadOnlySpan<byte> _buffer;
    private int _pos;

    public KeyReader(ReadOnlySpan<byte> buffer)
    {
        _buffer = buffer;
        _pos = 0;
    }

    public bool Exhausted => _pos >= _buffer.Length;

    public int Position => _pos;

    public byte ReadByte(bool descending)
    {
        var value = _buffer[_pos++];
        return descending ? (byte)~value : value;
    }
}

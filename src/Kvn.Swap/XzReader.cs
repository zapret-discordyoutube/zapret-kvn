namespace Kvn.Swap;

/// Reads the installer's payload stream: a standard .xz file with one block, made by 7-Zip at build time (x86 filter + LZMA2). Only that form is read, front to back; the whole of it is here because .NET has no LZMA and the
/// one library tried (SharpCompress 1.0.0, 2026-12-22) unpacked the x86 filter to wrong bytes without an error. The checksum of the container is not read: every file of the payload is checked against its own SHA-256.
/// Memory: the dictionary the stream was made with (128 MB in the payload).
public sealed class XzReader : Stream
{
    const int MaxDictionary = 256 << 20;
    readonly Stream _in; readonly byte[] _inBuf = new byte[1 << 16]; int _inPos, _inLen;
    readonly LzmaState _lzma; readonly bool _x86; bool _end;
    // the filter works on a window of unpacked bytes: [_outPos, _ready) is filtered and may be given out, [_ready, _filled) waits for the bytes after it (an address is four bytes long)
    readonly byte[] _out = new byte[1 << 16]; int _outPos, _ready, _filled; uint _x86Pos, _x86Mask;

    public XzReader(Stream packed)
    {
        _in = packed; Span<byte> head = stackalloc byte[12]; Fill(head);
        if (!head[..6].SequenceEqual((ReadOnlySpan<byte>)[0xFD, (byte)'7', (byte)'z', (byte)'X', (byte)'Z', 0])) throw new InvalidDataException("not an xz stream");
        int size = Next() * 4; if (size == 0) throw new InvalidDataException("the xz stream is empty");
        var block = new byte[size + 3]; Fill(block); int at = 0;   // the rest of the block header with its CRC32: flags, sizes, filters
        int flags = block[at++]; if ((flags & 0x40) != 0) VarInt(block, ref at); if ((flags & 0x80) != 0) VarInt(block, ref at);
        int dictionary = 0;
        for (int i = 0; i <= (flags & 3); i++)
        {
            ulong id = VarInt(block, ref at), props = VarInt(block, ref at);
            if (id == 0x04 && props == 0 && i == 0) _x86 = true;
            else if (id == 0x21 && props == 1 && i == (flags & 3)) { int bits = block[at] & 0x3F; long d = bits >= 40 ? uint.MaxValue : (long)(2 | (bits & 1)) << (bits / 2 + 11); if (d > MaxDictionary) throw new InvalidDataException("the dictionary of the xz stream is too large"); dictionary = (int)d; at++; }
            else throw new InvalidDataException($"unknown filter {id:x} in the xz stream");
        }
        if (dictionary == 0) throw new InvalidDataException("the xz stream has no LZMA2 filter");
        _lzma = new LzmaState(this, dictionary);
    }

    static ulong VarInt(byte[] b, ref int at) { ulong v = 0; for (int shift = 0; ; shift += 7) { byte x = b[at++]; v |= (ulong)(x & 0x7F) << shift; if (x < 0x80) return v; if (shift > 56) throw new InvalidDataException("the xz header is damaged"); } }

    byte Next() { if (_inPos == _inLen) { _inLen = _in.Read(_inBuf, 0, _inBuf.Length); _inPos = 0; if (_inLen == 0) throw new EndOfStreamException("the payload is cut short"); } return _inBuf[_inPos++]; }
    void Fill(Span<byte> to) { for (int i = 0; i < to.Length; i++) to[i] = Next(); }

    public override int Read(Span<byte> buffer)
    {
        while (_outPos == _ready)
        {
            if (_ready == _filled && _end) return 0;
            if (buffer.Length == 0) return 0;
            int tail = _filled - _ready; Buffer.BlockCopy(_out, _ready, _out, 0, tail); _outPos = _ready = 0; _filled = tail;
            while (_filled < _out.Length && !_end) { int n = _lzma.Read(_out.AsSpan(_filled)); if (n == 0) _end = true; _filled += n; }
            _ready = _x86 ? X86(_out.AsSpan(0, _filled)) : _filled;
            if (_end) _ready = _filled;   // the last bytes cannot hold a whole address: they were stored as they are
        }
        int give = Math.Min(buffer.Length, _ready - _outPos); _out.AsSpan(_outPos, give).CopyTo(buffer); _outPos += give; return give;
    }
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// Undoes the x86 filter (the absolute addresses behind E8/E9 back to relative ones); returns how many bytes are final. The same rules as x86_Convert of the LZMA SDK.
    int X86(Span<byte> d)
    {
        int size = d.Length; if (size < 5) return 0;
        size -= 4; uint ip = _x86Pos + 5; int pos = 0; uint mask = _x86Mask & 7;
        while (true)
        {
            int p = pos; while (p < size && (d[p] & 0xFE) != 0xE8) p++;
            int skipped = p - pos; pos = p;
            if (p >= size) { _x86Mask = skipped > 2 ? 0 : mask >> skipped; _x86Pos += (uint)pos; return pos; }
            if (skipped > 2) mask = 0;
            else { mask >>= skipped; if (mask != 0 && (mask > 4 || mask == 3 || Edge(d[p + (int)(mask >> 1) + 1]))) { mask = (mask >> 1) | 4; pos++; continue; } }
            if (Edge(d[p + 4]))
            {
                uint v = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(d[(p + 1)..]), cur = ip + (uint)pos; pos += 5;
                v -= cur;
                if (mask != 0) { int sh = (int)(mask & 6) << 2; if (Edge((byte)(v >> sh))) { v ^= ((uint)0x100 << sh) - 1; v -= cur; } mask = 0; }
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(d[(p + 1)..], v & 0x1FFFFFF | (0u - ((v >> 24) & 1)) << 24);
            }
            else { mask = (mask >> 1) | 4; pos++; }
        }
        static bool Edge(byte b) => ((b + 1) & 0xFE) == 0;
    }

    public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { } public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException(); public override void SetLength(long v) => throw new NotSupportedException(); public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();

    /// LZMA2: chunks, each stored as it is or LZMA-coded, over one dictionary. The coder follows the LZMA specification (Igor Pavlov, public domain).
    sealed class LzmaState(XzReader input, int dictionary)
    {
        const int States = 12, PosMax = 16, LenLow = 0, LenMid = PosMax * 8, LenHigh = LenMid + PosMax * 8, LenChoice = LenHigh + 256, LenSize = LenChoice + 2;
        readonly byte[] _dict = new byte[dictionary]; int _at; long _total;
        int _left; bool _stored, _ended, _needProps = true, _needDict = true; int _copy;   // bytes of the current chunk still to come; the rest of a match cut by the caller's buffer
        uint _range, _code; int _state; uint _rep0, _rep1, _rep2, _rep3; int _lc, _lp, _pb;
        readonly ushort[] _isMatch = new ushort[States * PosMax], _isRep = new ushort[States], _isRepG0 = new ushort[States], _isRepG1 = new ushort[States], _isRepG2 = new ushort[States], _isRep0Long = new ushort[States * PosMax];
        readonly ushort[] _posSlot = new ushort[4 * 64], _posSpecial = new ushort[115], _align = new ushort[16], _len = new ushort[LenSize], _repLen = new ushort[LenSize], _literal = new ushort[0x300 << 4];

        public int Read(Span<byte> to)
        {
            int done = 0;
            while (done < to.Length)
            {
                if (_left == 0 && !Chunk()) break;
                int n = Math.Min(_left, to.Length - done); if (n == 0) break;
                if (_stored) { for (int i = 0; i < n; i++) Put(to[done + i] = input.Next()); } else Decode(to.Slice(done, n));
                done += n; _left -= n;
            }
            return done;
        }

        bool Chunk()
        {
            if (_ended) return false;
            int c = input.Next(); if (c == 0) { _ended = true; return false; }
            if (_copy != 0) throw Damaged();
            if (c >= 0xE0 || c == 1) { _needDict = false; _at = 0; _total = 0; } else if (_needDict) throw Damaged();
            if (c < 0x80) { if (c > 2) throw Damaged(); _stored = true; _left = (input.Next() << 8 | input.Next()) + 1; return true; }
            _stored = false; _left = ((c & 0x1F) << 16 | input.Next() << 8 | input.Next()) + 1; _ = input.Next(); _ = input.Next();   // the packed size is not needed: the coder reads exactly its bytes
            int reset = (c >> 5) & 3;
            if (reset >= 2) { int p = input.Next(); if (p >= 9 * 5 * 5) throw Damaged(); _lc = p % 9; p /= 9; _lp = p % 5; _pb = p / 5; if (_lc + _lp > 4) throw Damaged(); _needProps = false; } else if (_needProps) throw Damaged();
            if (reset >= 1) Reset();
            if (input.Next() != 0) throw Damaged();
            _range = 0xFFFFFFFF; _code = 0; for (int i = 0; i < 4; i++) _code = _code << 8 | input.Next();
            return true;
        }
        static InvalidDataException Damaged() => new("the payload is damaged");

        void Reset()
        {
            foreach (var a in new[] { _isMatch, _isRep, _isRepG0, _isRepG1, _isRepG2, _isRep0Long, _posSlot, _posSpecial, _align, _len, _repLen, _literal }) Array.Fill(a, (ushort)1024);
            _state = 0; _rep0 = _rep1 = _rep2 = _rep3 = 0;
        }

        void Put(byte b) { _dict[_at] = b; if (++_at == _dict.Length) _at = 0; _total++; }
        byte Back(uint distance) { int i = _at - (int)distance - 1; if (i < 0) i += _dict.Length; return _dict[i]; }

        uint Bit(ref ushort p)
        {
            uint bound = (_range >> 11) * p, bit;
            if (_code < bound) { p += (ushort)((2048 - p) >> 5); _range = bound; bit = 0; } else { p -= (ushort)(p >> 5); _code -= bound; _range -= bound; bit = 1; }
            if (_range < 1u << 24) { _range <<= 8; _code = _code << 8 | input.Next(); }
            return bit;
        }
        uint Direct(int bits) { uint r = 0; while (bits-- > 0) { _range >>= 1; uint t = 0u - ((_code -= _range) >> 31); _code += _range & t; if (_range < 1u << 24) { _range <<= 8; _code = _code << 8 | input.Next(); } r = (r << 1) + t + 1; } return r; }
        uint Tree(Span<ushort> p, int bits) { uint m = 1; for (int i = 0; i < bits; i++) m = m << 1 | Bit(ref p[(int)m]); return m - (1u << bits); }
        uint Reverse(Span<ushort> p, int bits) { uint m = 1, r = 0; for (int i = 0; i < bits; i++) { uint b = Bit(ref p[(int)m]); m = m << 1 | b; r |= b << i; } return r; }
        int Length(ushort[] p, int posState) => Bit(ref p[LenChoice]) == 0 ? (int)Tree(p.AsSpan(LenLow + posState * 8, 8), 3) : Bit(ref p[LenChoice + 1]) == 0 ? 8 + (int)Tree(p.AsSpan(LenMid + posState * 8, 8), 3) : 16 + (int)Tree(p.AsSpan(LenHigh, 256), 8);

        void Decode(Span<byte> to)
        {
            int done = 0;
            while (done < to.Length)
            {
                if (_copy > 0) { int n = Math.Min(_copy, to.Length - done); _copy -= n; for (; n > 0; n--) { byte b = Back(_rep0); Put(b); to[done++] = b; } continue; }
                int posState = (int)_total & ((1 << _pb) - 1), at = _state << 4 | posState;
                if (Bit(ref _isMatch[at]) == 0)
                {
                    uint prev = _total == 0 ? 0u : Back(0), lit = (((uint)_total & ((1u << _lp) - 1)) << _lc) + (prev >> (8 - _lc)); var probs = _literal.AsSpan((int)lit * 0x300, 0x300); uint m = 1;
                    if (_state >= 7) { uint match = Back(_rep0); do { uint mb = match >> 7 & 1; match <<= 1; uint b = Bit(ref probs[(int)((1 + mb << 8) + m)]); m = m << 1 | b; if (mb != b) break; } while (m < 0x100); }
                    while (m < 0x100) m = m << 1 | Bit(ref probs[(int)m]);
                    Put((byte)m); to[done++] = (byte)m; _state = _state < 4 ? 0 : _state < 10 ? _state - 3 : _state - 6; continue;
                }
                int len;
                if (Bit(ref _isRep[_state]) != 0)
                {
                    if (_total == 0) throw Damaged();
                    if (Bit(ref _isRepG0[_state]) == 0) { if (Bit(ref _isRep0Long[at]) == 0) { _state = _state < 7 ? 9 : 11; _copy = 1; continue; } }
                    else { uint d; if (Bit(ref _isRepG1[_state]) == 0) d = _rep1; else { if (Bit(ref _isRepG2[_state]) == 0) d = _rep2; else { d = _rep3; _rep3 = _rep2; } _rep2 = _rep1; } _rep1 = _rep0; _rep0 = d; }
                    len = Length(_repLen, posState); _state = _state < 7 ? 8 : 11;
                }
                else
                {
                    _rep3 = _rep2; _rep2 = _rep1; _rep1 = _rep0; len = Length(_len, posState); _state = _state < 7 ? 7 : 10;
                    uint slot = Tree(_posSlot.AsSpan(Math.Min(len, 3) * 64, 64), 6);
                    if (slot < 4) _rep0 = slot;
                    else { int bits = (int)(slot >> 1) - 1; uint d = (2 | slot & 1) << bits; if (slot < 14) d += Reverse(_posSpecial.AsSpan((int)(d - slot)), bits); else { d += Direct(bits - 4) << 4; d += Reverse(_align, 4); } _rep0 = d; }
                }
                if (_rep0 >= _total || _rep0 >= (uint)_dict.Length) throw Damaged();
                _copy = len + 2;
            }
        }
    }
}

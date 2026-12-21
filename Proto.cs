using System.Buffers.Binary;
using System.Text;

namespace Sts2Tool;

public static class Proto
{
    public class Reader
    {
        private readonly byte[] _data;
        private int _pos;
        public Reader(byte[] data) { _data = data; }
        public bool Eof => _pos >= _data.Length;

        public ulong ReadVarint()
        {
            ulong result = 0; int shift = 0;
            while (true)
            {
                byte b = _data[_pos++];
                result |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) return result;
                shift += 7;
            }
        }

        public (int field, int wire) ReadTag()
        {
            ulong tag = ReadVarint();
            return ((int)(tag >> 3), (int)(tag & 7));
        }

        public byte[] ReadBytes()
        {
            int len = (int)ReadVarint();
            var slice = new byte[len];
            Array.Copy(_data, _pos, slice, 0, len);
            _pos += len;
            return slice;
        }

        public string ReadString() => Encoding.UTF8.GetString(ReadBytes());

        public uint ReadFixed32()
        {
            var v = BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(_pos, 4));
            _pos += 4; return v;
        }

        public void Skip(int wire)
        {
            switch (wire)
            {
                case 0: ReadVarint(); break;
                case 1: _pos += 8; break;
                case 2: { int len = (int)ReadVarint(); _pos += len; break; }
                case 5: _pos += 4; break;
                case 3:
                    while (!Eof)
                    {
                        var (_, w) = ReadTag();
                        if (w == 4) break;
                        Skip(w);
                    }
                    break;
                case 4: break;
                default: throw new Exception($"unknown wire {wire}");
            }
        }
    }
}

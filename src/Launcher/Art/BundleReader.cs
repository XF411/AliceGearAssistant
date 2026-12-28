using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AliceGearAssistant.Launcher
{
    sealed class BundleReader
    {
        readonly byte[] b; int p;
        public BundleReader(byte[] data) { b = data; }
        public byte Byte() => b[p++];
        public int Int() { p += 4; return BitConverter.ToInt32(b, p - 4); }
        public long Long() { p += 8; return BitConverter.ToInt64(b, p - 8); }
        public float[] Floats(int n) { var f = new float[n]; for (var i = 0; i < n; i++, p += 4) f[i] = BitConverter.ToSingle(b, p); return f; }
        public byte[] Bytes(int n) { var o = new byte[n]; Buffer.BlockCopy(b, p, o, 0, n); p += n; return o; }
        public void Skip(int n) => p += n;
        public void Align() => p = p + 3 & ~3;
        public string Text() { var n = Int(); p += n; var s = Encoding.UTF8.GetString(b, p - n, n); Align(); return s; }
        public void Text0() => p = Array.IndexOf(b, (byte)0, p) + 1;
    }
}

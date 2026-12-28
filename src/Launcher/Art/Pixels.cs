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
    sealed class Pixels
    {
        public int Width, Height; public byte[] Bgra;
        /// <summary>
        /// 只看上面 keep 行（底栏图标下面带倒影，不要），再裁掉四周的透明。
        /// multiply：游戏里靠叠底混合的白底图，换算成普通透明图，透明度 = 1 − 最暗的通道。
        /// </summary>
        public BitmapSource Crop(int x, int y, int w, int h, int keep, bool multiply)
        {
            h = Math.Min(h, keep);
            var all = new byte[w * h * 4];
            for (var r = 0; r < h; r++) Buffer.BlockCopy(Bgra, ((y + r) * Width + x) * 4, all, r * w * 4, w * 4);
            if (multiply)
                for (var i = 0; i < all.Length; i += 4)
                {
                    var a = 255 - Math.Min(all[i], Math.Min(all[i + 1], all[i + 2]));
                    for (var c = 0; c < 3; c++) all[i + c] = (byte)(a == 0 ? 0 : (all[i + c] - 255 + a) * 255 / a);
                    all[i + 3] = (byte)a;
                }
            int left = w, top = h, right = -1, bottom = -1;
            for (var r = 0; r < h; r++)
                for (var c = 0; c < w; c++)
                    if (all[(r * w + c) * 4 + 3] > 8) { left = Math.Min(left, c); right = Math.Max(right, c); top = Math.Min(top, r); bottom = r; }
            if (right < 0) return null;
            int cw = right - left + 1, ch = bottom - top + 1;
            var o = new byte[cw * ch * 4];
            for (var r = 0; r < ch; r++) Buffer.BlockCopy(all, ((top + r) * w + left) * 4, o, r * cw * 4, cw * 4);
            var s = BitmapSource.Create(cw, ch, 96, 96, PixelFormats.Bgra32, null, o, cw * 4);
            s.Freeze();
            return s;
        }
    }
}

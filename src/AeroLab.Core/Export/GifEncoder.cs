namespace AeroLab.Core.Export;

/// <summary>
/// Кодер анімованого GIF89a без сторонніх бібліотек: локальна палітра 256 кольорів для кожного кадру
/// (популярність 15-бітних кольорів + найближчий колір), стиснення LZW, нескінченний повтор.
/// Кадри записуються одразу в потік — пам'ять не накопичується.
/// </summary>
public sealed class GifEncoder
{
    private readonly Stream _s;
    private readonly int _w, _h, _delay;
    private bool _finished;

    public int Frames { get; private set; }

    public GifEncoder(Stream stream, int width, int height, int delayCentiseconds = 8)
    {
        if (width <= 0 || height <= 0 || width > 65535 || height > 65535) throw new ArgumentException("Некоректний розмір кадру GIF.");
        _s = stream; _w = width; _h = height; _delay = Math.Clamp(delayCentiseconds, 2, 65535);
        WriteAscii("GIF89a");
        Word(_w); Word(_h);
        _s.WriteByte(0x70); // без глобальної палітри, 8 біт на канал
        _s.WriteByte(0);
        _s.WriteByte(0);
        // NETSCAPE2.0: нескінченний повтор
        _s.Write(new byte[] { 0x21, 0xFF, 0x0B });
        WriteAscii("NETSCAPE2.0");
        _s.Write(new byte[] { 0x03, 0x01, 0x00, 0x00, 0x00 });
    }

    /// <summary>Кадр у форматі ARGB (рядки зверху вниз, довжина width·height).</summary>
    public void AddFrame(int[] argb)
    {
        if (_finished) throw new InvalidOperationException("GIF уже завершено.");
        if (argb.Length != _w * _h) throw new ArgumentException("Розмір кадру не збігається з розміром GIF.");
        var (palette, indices) = Quantize(argb);
        _s.Write(new byte[] { 0x21, 0xF9, 0x04, 0x00 });
        Word(_delay);
        _s.Write(new byte[] { 0x00, 0x00 });
        _s.WriteByte(0x2C);
        Word(0); Word(0); Word(_w); Word(_h);
        _s.WriteByte(0x87); // локальна палітра 2^(7+1) = 256
        _s.Write(palette);
        _s.WriteByte(8);
        Lzw(indices);
        Frames++;
    }

    public void Finish()
    {
        if (_finished) return;
        _s.WriteByte(0x3B);
        _s.Flush();
        _finished = true;
    }

    private void Word(int v) { _s.WriteByte((byte)(v & 255)); _s.WriteByte((byte)((v >> 8) & 255)); }
    private void WriteAscii(string t) { foreach (char c in t) _s.WriteByte((byte)c); }

    private static int Key15(int c) => ((c >> 19) & 31) << 10 | ((c >> 11) & 31) << 5 | ((c >> 3) & 31);

    private static (byte[] Palette, byte[] Indices) Quantize(int[] argb)
    {
        var hist = new int[32768];
        foreach (int c in argb) hist[Key15(c)]++;
        var top = Enumerable.Range(0, 32768).Where(k => hist[k] > 0).OrderByDescending(k => hist[k]).Take(256).ToArray();
        var pal = new byte[256 * 3];
        var pr = new int[top.Length];
        var pg = new int[top.Length];
        var pb = new int[top.Length];
        for (int i = 0; i < top.Length; i++)
        {
            int k = top[i];
            pr[i] = ((k >> 10) & 31) * 255 / 31; pg[i] = ((k >> 5) & 31) * 255 / 31; pb[i] = (k & 31) * 255 / 31;
            pal[3 * i] = (byte)pr[i]; pal[3 * i + 1] = (byte)pg[i]; pal[3 * i + 2] = (byte)pb[i];
        }
        var map = new short[32768];
        Array.Fill(map, (short)-1);
        var idx = new byte[argb.Length];
        for (int p = 0; p < argb.Length; p++)
        {
            int k = Key15(argb[p]);
            int m = map[k];
            if (m < 0)
            {
                int r = ((k >> 10) & 31) * 255 / 31, g = ((k >> 5) & 31) * 255 / 31, b = (k & 31) * 255 / 31;
                int best = 0, bd = int.MaxValue;
                for (int i = 0; i < top.Length; i++)
                {
                    int dr = r - pr[i], dg = g - pg[i], db = b - pb[i];
                    int d = 2 * dr * dr + 4 * dg * dg + 3 * db * db;
                    if (d < bd) { bd = d; best = i; if (d == 0) break; }
                }
                map[k] = (short)best;
                m = best;
            }
            idx[p] = (byte)m;
        }
        return (pal, idx);
    }

    // ---------------------------------------------------------------- LZW (за схемою GIFENCOD)

    private void Lzw(byte[] data)
    {
        const int maxBits = 12, maxMaxCode = 1 << maxBits, initBits = 9, clearCode = 256, eofCode = 257;
        var table = new Dictionary<int, int>(5003);
        int nBits = initBits, maxCode = (1 << nBits) - 1, freeEnt = clearCode + 2;
        bool clearFlag = false;
        int accum = 0, accBits = 0;
        var block = new byte[255];
        int blockLen = 0;

        void Byte(byte b)
        {
            block[blockLen++] = b;
            if (blockLen == 255) { _s.WriteByte(255); _s.Write(block, 0, 255); blockLen = 0; }
        }
        void Output(int code)
        {
            accum |= code << accBits;
            accBits += nBits;
            while (accBits >= 8) { Byte((byte)(accum & 255)); accum >>= 8; accBits -= 8; }
            if (freeEnt > maxCode || clearFlag)
            {
                if (clearFlag) { nBits = initBits; maxCode = (1 << nBits) - 1; clearFlag = false; }
                else { nBits++; maxCode = nBits == maxBits ? maxMaxCode : (1 << nBits) - 1; }
            }
        }

        Output(clearCode);
        int ent = data[0];
        for (int i = 1; i < data.Length; i++)
        {
            int c = data[i];
            int key = (c << maxBits) + ent;
            if (table.TryGetValue(key, out int code)) { ent = code; continue; }
            Output(ent);
            ent = c;
            if (freeEnt < maxMaxCode) table[key] = freeEnt++;
            else
            {
                table.Clear();
                freeEnt = clearCode + 2;
                clearFlag = true;
                Output(clearCode);
            }
        }
        Output(ent);
        Output(eofCode);
        if (accBits > 0) Byte((byte)(accum & 255));
        if (blockLen > 0) { _s.WriteByte((byte)blockLen); _s.Write(block, 0, blockLen); }
        _s.WriteByte(0);
    }
}

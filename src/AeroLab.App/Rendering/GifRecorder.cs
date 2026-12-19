using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using AeroLab.Core.Export;

namespace AeroLab.App.Rendering;

/// <summary>
/// Запис анімації: кадри знімаються в потоці інтерфейсу, кодуються у фоновому ланцюжку задач
/// у тимчасовий файл GIF (пам'ять не накопичується).
/// </summary>
public sealed class GifRecorder : IDisposable
{
    private readonly string _temp;
    private readonly FileStream _fs;
    private readonly GifEncoder _enc;
    private Task _chain = Task.CompletedTask;
    private bool _closed;

    public GifRecorder(int width, int height, int delayCentiseconds, int maxFrames = 600)
    {
        Width = width;
        Height = height;
        MaxFrames = maxFrames;
        _temp = Path.Combine(Path.GetTempPath(), $"aerolab_{Guid.NewGuid():N}.gif");
        _fs = new FileStream(_temp, FileMode.Create, FileAccess.Write);
        _enc = new GifEncoder(_fs, width, height, delayCentiseconds);
    }

    public int Width { get; }
    public int Height { get; }
    public int MaxFrames { get; }
    public int Frames { get; private set; }
    public bool Full => Frames >= MaxFrames;

    public void Add(Bitmap bmp)
    {
        if (Full || _closed) return;
        var px = new int[Width * Height];
        var data = bmp.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < Height; y++) Marshal.Copy(data.Scan0 + y * data.Stride, px, y * Width, Width);
        }
        finally { bmp.UnlockBits(data); }
        Frames++;
        _chain = _chain.ContinueWith(_ => _enc.AddFrame(px), TaskScheduler.Default);
    }

    /// <summary>Завершує кодування; повертає шлях до тимчасового файлу.</summary>
    public async Task<string> FinishAsync()
    {
        _closed = true;
        await _chain;
        _enc.Finish();
        await _fs.DisposeAsync();
        return _temp;
    }

    public void Dispose()
    {
        _closed = true;
        try { _chain.Wait(2000); _fs.Dispose(); if (File.Exists(_temp)) File.Delete(_temp); }
        catch (IOException) { }
        catch (AggregateException) { }
    }
}

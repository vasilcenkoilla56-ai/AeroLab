using System.Collections.Concurrent;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace AeroLab.App.Rendering;

/// <summary>
/// Запис відео MP4 (H.264) засобами Windows — Media Foundation, без сторонніх бібліотек. Кадри (RGB32, рядки згори вниз)
/// кодуються в окремому потоці; методи COM-інтерфейсів (IMFSinkWriter, IMFMediaType, IMFSample, IMFMediaBuffer)
/// викликаються за номером у таблиці методів.
/// </summary>
public sealed class Mp4Writer : IDisposable
{
    private readonly BlockingCollection<int[]> _queue = new(boundedCapacity: 6);
    private readonly Thread _thread;
    private readonly TaskCompletionSource<bool> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<bool> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile Exception? _error;
    private int _frames;

    public int Width { get; }
    public int Height { get; }
    public int Fps { get; }
    public string Path { get; }
    /// <summary>Записано кадрів.</summary>
    public int Frames => _frames;
    public Exception? Error => _error;

    public Mp4Writer(string path, int width, int height, int fps = 30, int bitrate = 12_000_000)
    {
        if (width % 2 != 0 || height % 2 != 0) throw new ArgumentException("Розміри кадру MP4 мають бути парними.");
        Path = path; Width = width; Height = height; Fps = fps;
        _thread = new Thread(() => Run(bitrate)) { IsBackground = true, Name = "MP4 encoder" };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
        _ready.Task.GetAwaiter().GetResult(); // помилка налаштування кодека — одразу тут
    }

    /// <summary>Додає кадр (копіюються пікселі); false — черга кодування переповнена (кадр пропущено).</summary>
    public bool Add(Bitmap bmp)
    {
        if (_error != null) throw new InvalidOperationException("Помилка запису відео: " + _error.Message, _error);
        if (bmp.Width != Width || bmp.Height != Height) throw new ArgumentException("Розмір кадру не збігається з розміром відео.");
        var px = new int[Width * Height];
        var data = bmp.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            for (int y = 0; y < Height; y++) Marshal.Copy(data.Scan0 + y * data.Stride, px, y * Width, Width);
        }
        finally { bmp.UnlockBits(data); }
        if (!_queue.TryAdd(px, 2000)) return false;
        return true;
    }

    /// <summary>Завершує файл (дописує індекс MP4).</summary>
    public async Task FinishAsync()
    {
        _queue.CompleteAdding();
        await _done.Task.ConfigureAwait(false);
        if (_error != null) throw new InvalidOperationException("Помилка запису відео: " + _error.Message, _error);
    }

    public void Dispose()
    {
        if (!_queue.IsAddingCompleted) _queue.CompleteAdding();
        _thread.Join(5000);
        _queue.Dispose();
    }

    // ---------------------------------------------------------------- кодування (потік MTA)

    private unsafe void Run(int bitrate)
    {
        IntPtr writer = 0, outType = 0, inType = 0, attr = 0;
        bool started = false;
        try
        {
            CoInitializeEx(0, 0);
            Check(MFStartup(0x00020070, 0), "MFStartup");
            started = true;
            Check(MFCreateAttributes(out attr, 2), "MFCreateAttributes");
            SetUInt32(attr, MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, 1);
            if (File.Exists(Path)) File.Delete(Path);
            Check(MFCreateSinkWriterFromURL(Path, 0, attr, out writer), "MFCreateSinkWriterFromURL");

            Check(MFCreateMediaType(out outType), "MFCreateMediaType");
            SetGuid(outType, MF_MT_MAJOR_TYPE, MFMediaType_Video);
            SetGuid(outType, MF_MT_SUBTYPE, MFVideoFormat_H264);
            SetUInt32(outType, MF_MT_AVG_BITRATE, (uint)bitrate);
            SetUInt32(outType, MF_MT_INTERLACE_MODE, 2); // MFVideoInterlace_Progressive
            SetUInt64(outType, MF_MT_FRAME_SIZE, ((ulong)Width << 32) | (uint)Height);
            SetUInt64(outType, MF_MT_FRAME_RATE, ((ulong)Fps << 32) | 1);
            SetUInt64(outType, MF_MT_PIXEL_ASPECT_RATIO, (1UL << 32) | 1);
            uint stream;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint*, int>)Slot(writer, 3))(writer, outType, &stream), "AddStream");

            Check(MFCreateMediaType(out inType), "MFCreateMediaType");
            SetGuid(inType, MF_MT_MAJOR_TYPE, MFMediaType_Video);
            SetGuid(inType, MF_MT_SUBTYPE, MFVideoFormat_RGB32);
            SetUInt32(inType, MF_MT_INTERLACE_MODE, 2);
            SetUInt64(inType, MF_MT_FRAME_SIZE, ((ulong)Width << 32) | (uint)Height);
            SetUInt64(inType, MF_MT_FRAME_RATE, ((ulong)Fps << 32) | 1);
            SetUInt64(inType, MF_MT_PIXEL_ASPECT_RATIO, (1UL << 32) | 1);
            SetUInt32(inType, MF_MT_DEFAULT_STRIDE, (uint)(4 * Width)); // додатний крок — рядки згори вниз
            Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, int>)Slot(writer, 4))(writer, stream, inType, 0), "SetInputMediaType");
            Check(((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(writer, 5))(writer), "BeginWriting");
            _ready.TrySetResult(true);

            long duration = 10_000_000L / Fps;
            uint bytes = (uint)(4 * Width * Height);
            foreach (var px in _queue.GetConsumingEnumerable())
            {
                IntPtr buf = 0, sample = 0;
                try
                {
                    Check(MFCreateMemoryBuffer(bytes, out buf), "MFCreateMemoryBuffer");
                    byte* dst;
                    uint max, cur;
                    Check(((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)Slot(buf, 3))(buf, &dst, &max, &cur), "Lock");
                    Marshal.Copy(px, 0, (IntPtr)dst, px.Length);
                    ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(buf, 4))(buf);
                    Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Slot(buf, 6))(buf, bytes), "SetCurrentLength");
                    Check(MFCreateSample(out sample), "MFCreateSample");
                    Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Slot(sample, 42))(sample, buf), "AddBuffer");
                    Check(((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Slot(sample, 36))(sample, _frames * duration), "SetSampleTime");
                    Check(((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Slot(sample, 38))(sample, duration), "SetSampleDuration");
                    Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, int>)Slot(writer, 6))(writer, stream, sample), "WriteSample");
                    Interlocked.Increment(ref _frames);
                }
                finally { Release(sample); Release(buf); }
            }
            if (_frames > 0) Check(((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(writer, 11))(writer), "Finalize");
        }
        catch (Exception ex)
        {
            _error = ex;
            _ready.TrySetException(ex);
            // звільняємо чергу, щоб Add не чекав
            try { while (_queue.TryTake(out _)) { } } catch { }
        }
        finally
        {
            Release(inType); Release(outType); Release(attr); Release(writer);
            if (started) MFShutdown();
            _done.TrySetResult(true);
        }
    }

    private static unsafe void* Slot(IntPtr obj, int index) => (*(void***)obj)[index];

    private static unsafe void Release(IntPtr obj)
    {
        if (obj != 0) ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(obj, 2))(obj);
    }

    private static unsafe void SetGuid(IntPtr attrs, Guid key, Guid value) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Slot(attrs, 24))(attrs, &key, &value), "SetGUID");

    private static unsafe void SetUInt32(IntPtr attrs, Guid key, uint value) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)Slot(attrs, 21))(attrs, &key, value), "SetUINT32");

    private static unsafe void SetUInt64(IntPtr attrs, Guid key, ulong value) =>
        Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong, int>)Slot(attrs, 22))(attrs, &key, value), "SetUINT64");

    private static void Check(int hr, string what)
    {
        if (hr < 0) throw new InvalidOperationException($"Media Foundation: {what} — помилка 0x{hr:X8}.");
    }

    private static readonly Guid MF_MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid MF_MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid MF_MT_AVG_BITRATE = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    private static readonly Guid MF_MT_INTERLACE_MODE = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    private static readonly Guid MF_MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid MF_MT_FRAME_RATE = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    private static readonly Guid MF_MT_PIXEL_ASPECT_RATIO = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    private static readonly Guid MF_MT_DEFAULT_STRIDE = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    private static readonly Guid MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS = new("a634a91c-822b-41b9-a494-4de4643612b0");
    private static readonly Guid MFMediaType_Video = new("73646976-0000-0010-8000-00aa00389b71");
    private static readonly Guid MFVideoFormat_H264 = new("34363248-0000-0010-8000-00aa00389b71");
    private static readonly Guid MFVideoFormat_RGB32 = new("00000016-0000-0010-8000-00aa00389b71");

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr reserved, uint coInit);
    [DllImport("mfplat.dll")] private static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")] private static extern int MFShutdown();
    [DllImport("mfplat.dll")] private static extern int MFCreateAttributes(out IntPtr attributes, uint initialSize);
    [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out IntPtr type);
    [DllImport("mfplat.dll")] private static extern int MFCreateSample(out IntPtr sample);
    [DllImport("mfplat.dll")] private static extern int MFCreateMemoryBuffer(uint maxLength, out IntPtr buffer);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
    private static extern int MFCreateSinkWriterFromURL(string url, IntPtr byteStream, IntPtr attributes, out IntPtr writer);
}

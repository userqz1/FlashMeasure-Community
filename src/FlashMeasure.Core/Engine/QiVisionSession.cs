using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using FlashMeasure.Core.Hardware;
using QiVision;
using O = QiVision.QOperatorSet;

namespace FlashMeasure.Core;

/// <summary>
/// Dedicated single-thread native execution host and image/model I/O boundary for QiVision SDK.
/// Every native handle is created, used, and disposed on this single worker thread to guarantee native thread affinity.
/// </summary>
internal sealed class QiVisionSession : IDisposable
{
    private readonly BlockingCollection<Action> _work = new();
    private readonly Thread _thread;
    private int _disposed;

    public QiVisionSession()
    {
        _thread = new Thread(() =>
        {
            foreach (var work in _work.GetConsumingEnumerable())
                work();
        })
        {
            IsBackground = true,
            Name = "FlashMeasure.QiVision"
        };
        _thread.Start();
    }

    public Task<T> Schedule<T>(Func<T> work)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (Volatile.Read(ref _disposed) != 0)
        {
            completion.SetException(new ObjectDisposedException(nameof(QiVisionSession)));
            return completion.Task;
        }
        try
        {
            _work.Add(() =>
            {
                try { completion.SetResult(work()); }
                catch (Exception e) { completion.SetException(e); }
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            completion.SetException(new ObjectDisposedException(nameof(QiVisionSession)));
        }
        return completion.Task;
    }

    public static QTuple Numbers(params double[] values) { var tuple = new QTuple(); tuple.Assign(values); return tuple; }
    public static QTuple Integers(params long[] values) { var tuple = new QTuple(); tuple.Assign(values); return tuple; }
    public static QTuple Strings(params string[] values) { var tuple = new QTuple(); tuple.Assign(values); return tuple; }

    public static string GetAsciiTempDirectory(params string[] subdirs)
    {
        static bool IsPureAscii(string s) => !string.IsNullOrWhiteSpace(s) && s.All(c => c < 128);
        var roots = new[]
        {
            Path.GetTempPath(),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FlashMeasure", "tmp"),
            Path.Combine(Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\", "FlashMeasureTmp")
        };
        foreach (var root in roots)
        {
            if (!IsPureAscii(root)) continue;
            var dir = subdirs.Length > 0 ? Path.Combine([root, .. subdirs]) : root;
            if (!IsPureAscii(dir)) continue;
            try
            {
                Directory.CreateDirectory(dir);
                return dir;
            }
            catch { }
        }
        var fallback = subdirs.Length > 0 ? Path.Combine([Path.GetTempPath(), .. subdirs]) : Path.GetTempPath();
        Directory.CreateDirectory(fallback);
        return fallback;
    }

    /// <summary>
    /// Passes the file path directly to QiVision native I/O operators.
    /// QiVision Form-B SDK (commit 65fd61b0+, Operator API 2.2.0) natively supports Windows UTF-8 paths
    /// via LPUTF8Str marshaling, so temporary ASCII staging copies are not required.
    /// </summary>
    public static T WithNativePath<T>(string path, Func<string, T> operation) => operation(path);

    public static void WriteGenericModel(QGenericShapeModel model, string path)
    {
        var full = Path.GetFullPath(path);
        var parent = Path.GetDirectoryName(full);
        if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
        O.WriteGenericShapeModel(model, full);
    }

    public static QImage ReadImage(string path) => WithNativePath(path, p => { O.ReadImage(out var image, p); return image; });

    public static QImage ReadGrayImage(string path)
    {
        var src = ReadImage(path);
        try
        {
            O.CountChannels(src, out var ch);
            if (ch == 1)
            {
                var owned = src;
                src = null!;
                return owned;
            }
            if (ch == 3)
            {
                O.Rgb1ToGray(src, out var gray, "bt601");
                return gray;
            }
        }
        finally
        {
            src?.Dispose();
        }
        return WithNativePath(path, p => { O.ReadImageGray(out var gray, p); return gray; });
    }

    /// <summary>
    /// Wraps an unmanaged 8-bit grayscale buffer with arbitrary (including non-compact/padded) row stride
    /// via Form-B <c>QV_ImageCreateFromExternalBuffer</c> without copying pixel bytes.
    /// Copy-on-write protects the caller buffer on mutating ops; <paramref name="onRelease"/> fires once when
    /// the last native reference drops (never invoked on validation/creation failure).
    /// </summary>
    public static QImage CreateGrayImageFromExternalBuffer(
        IntPtr data,
        nuint dataSize,
        nuint rowStride,
        int width,
        int height,
        Action? onRelease = null) =>
        QImage.FromExternalBuffer(data, dataSize, rowStride, width, height, "byte", 1, "gray", onRelease);

    /// <summary>
    /// Converts an in-memory BGRA32 CameraFrame into an 8-bit grayscale QImage without touching disk,
    /// using Form-B zero-copy <c>QImage.FromExternalBuffer</c> over the pinned luminance buffer (no second
    /// native pixel copy; GC pin is freed deterministically when <c>QImage.Dispose()</c> runs).
    /// </summary>
    public static QImage ReadGrayImage(CameraFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (frame.Width <= 0 || frame.Height <= 0 || frame.BgraPixels is null || frame.BgraPixels.Length < frame.Stride * frame.Height)
            throw new ArgumentException("无效的内存相机帧数据。", nameof(frame));

        var w = frame.Width;
        var h = frame.Height;
        var stride = frame.Stride;
        var src = frame.BgraPixels;
        var gray = new byte[w * h];
        for (var y = 0; y < h; y++)
        {
            var srcRow = y * stride;
            var dstRow = y * w;
            for (var x = 0; x < w; x++)
            {
                var p = srcRow + x * 4;
                // BT.601 integer luminance: 0.299 R + 0.587 G + 0.114 B
                gray[dstRow + x] = (byte)((29 * src[p] + 150 * src[p + 1] + 77 * src[p + 2] + 128) >> 8);
            }
        }
        var pin = GCHandle.Alloc(gray, GCHandleType.Pinned);
        try
        {
            return QImage.FromExternalBuffer(
                pin.AddrOfPinnedObject(),
                (nuint)gray.Length,
                (nuint)w,
                w,
                h,
                "byte",
                1,
                "gray",
                onRelease: () => pin.Free());
        }
        catch
        {
            pin.Free();
            throw;
        }
    }

    public static string GetVersion()
    {
        O.GetSystem("version", out var val);
        using (val) return val.Count > 0 ? val.GetString(0) : "";
    }

    public static int GetThreadNum()
    {
        O.GetSystem("thread_num", out var val);
        using (val) return checked((int)val.GetInt64(0));
    }

    public static int SetThreadNum(int threadNum)
    {
        using var arg = threadNum <= 0 ? Strings("default") : Integers(threadNum);
        O.SetSystem("thread_num", arg);
        return GetThreadNum();
    }

    public static long GetGlobalMemCacheUsed()
    {
        O.GetSystem("global_mem_cache_used", out var val);
        using (val) return val.GetInt64(0);
    }

    public static long ReleaseMemoryCache(bool keepSharedMode = true)
    {
        using (var idle = Strings("idle"))
            O.SetSystem("global_mem_cache", idle);
        var usedAfterIdle = GetGlobalMemCacheUsed();
        if (keepSharedMode)
        {
            using var shared = Strings("shared");
            O.SetSystem("global_mem_cache", shared);
        }
        return usedAfterIdle;
    }

    public static string SetComputeDevicePolicy(string policy)
    {
        var normalized = string.IsNullOrWhiteSpace(policy) ? "default" : policy.Trim().ToLowerInvariant();
        using (var arg = Strings(normalized))
            O.SetSystem("tsp_compute_device_policy", arg);
        O.GetSystem("tsp_compute_device_policy", out var res);
        using (res) return res.Count > 0 ? res.GetString(0) : "";
    }

    public static string GetGlobalComputeDevicePolicy()
    {
        O.GetSystem("compute_device_policy", out var res);
        using (res) return res.Count > 0 ? res.GetString(0) : "";
    }

    public static void SetOperatorTimeoutMs(long timeoutMs)
    {
        using var arg = timeoutMs <= 0 ? Strings("off") : Integers(timeoutMs);
        O.SetSystem("operator_timeout_ms", arg);
    }

    /// <summary>Returns true when a native QiVision operator aborted due to <c>QV_STATUS_TIMEOUT (14)</c>.</summary>
    public static bool IsTimeout(QiVisionException ex) => ex.Status == Status.Timeout;

    public static void SetCancelRequested(bool requested)
    {
        using var arg = Strings(requested ? "true" : "false");
        O.SetSystem("cancel_requested", arg);
    }

    public static bool GetCancelRequested()
    {
        O.GetSystem("cancel_requested", out var val);
        using (val) return val.Count > 0 && string.Equals(val.GetString(0), "true", StringComparison.OrdinalIgnoreCase);
    }

    public static (string[] Packages, string[] Operators) DiscoverExtensions(string? directoryOverride = null)
    {
        var packages = QExtensionPackages.DiscoverAndLoad(directoryOverride);
        var operators = QExtensionPackages.ListOperators();
        return (packages, operators);
    }

    public static QGenericShapeModel ReadGenericModel(string path) => WithNativePath(path, p => { O.ReadGenericShapeModel(p, out var model); return model; });

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _work.CompleteAdding();
        if (Thread.CurrentThread != _thread) _thread.Join();
        _work.Dispose();
    }
}

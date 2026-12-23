using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.Recording;

/// <summary>
/// 一次录制的全部小地图，一张一个文件，认出位置了也留着：以后认法变好了，或者认错了，都能从头再认。
/// 磁盘写不进去时先放在内存里，腾出空间后接着写。没有 UID，那一块不在小地图里
/// </summary>
/// <param name="folder">放在哪个文件夹，用到时才建</param>
/// <param name="getFreeSpace">这个文件夹所在的磁盘还剩多少字节，不给时问系统</param>
internal sealed class MiniMapStore(string folder, Func<long>? getFreeSpace = null)
{
    /// <summary>磁盘至少留这么多：写到一点不剩，脚本和系统自己的文件也会存不下</summary>
    internal const long MinFreeSpace = 500L << 20;

    /// <summary>积了很多时每个样本最多写这么多张，不耽误看下一帧</summary>
    internal const int WritesPerSample = 20;

    /// <summary>还没写进磁盘的</summary>
    private readonly ConcurrentDictionary<double, byte[]> _unsaved = new();

    private readonly object _lock = new();
    private long _unsavedBytes;

    /// <summary>某次录制的图，放在原始记录旁边的同名文件夹里</summary>
    /// <param name="journal">原始记录的路径</param>
    internal static MiniMapStore For(string journal) => new(Path.ChangeExtension(journal, null));

    /// <summary>有多少字节还只在内存里</summary>
    internal long UnsavedBytes => Interlocked.Read(ref _unsavedBytes);

    /// <summary>存下一张</summary>
    /// <param name="time">这一帧的时刻，也是它的名字</param>
    /// <param name="miniMap">小地图</param>
    /// <returns>磁盘写不进去、只能先放在内存里时为原因</returns>
    internal string? Save(double time, Mat miniMap)
    {
        // OpenCV 自己写文件时认不得中文路径
        Cv2.ImEncode(".png", miniMap, out var png);
        _unsaved[time] = png;
        Interlocked.Add(ref _unsavedBytes, png.Length);
        return Flush(WritesPerSample);
    }

    /// <summary>把还在内存里的写进磁盘。别处正在写时，等它写完</summary>
    /// <param name="limit">这次最多写几张</param>
    /// <returns>写不进去时为原因</returns>
    internal string? Flush(int limit = int.MaxValue)
    {
        lock (_lock)
        {
            foreach (var time in _unsaved.Keys.Order().Take(limit).ToList())
            {
                if (GetFreeSpace() < MinFreeSpace)
                {
                    return $"磁盘剩余空间不到 {MinFreeSpace >> 20} MB";
                }

                try
                {
                    Directory.CreateDirectory(folder);
                    File.WriteAllBytes(GetPath(time), _unsaved[time]);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    return exception.Message;
                }

                if (_unsaved.TryRemove(time, out var png))
                {
                    Interlocked.Add(ref _unsavedBytes, -png.Length);
                }
            }

            return null;
        }
    }

    internal bool Contains(double time) => _unsaved.ContainsKey(time) || File.Exists(GetPath(time));

    /// <summary>取出一张，由调用方释放</summary>
    internal Mat Load(double time) => Cv2.ImDecode(_unsaved.TryGetValue(time, out var png) ? png : File.ReadAllBytes(GetPath(time)), ImreadModes.Color);

    /// <summary>占了多少磁盘</summary>
    internal long GetSize() => Directory.Exists(folder) ? new DirectoryInfo(folder).EnumerateFiles().Sum(x => x.Length) : 0;

    /// <summary>全部删掉，只在用户要求时用</summary>
    internal void Delete()
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, true);
        }
    }

    /// <summary>某个文件夹所在的磁盘还剩多少字节，问不出来时当作够用</summary>
    internal static long GetFreeSpace(string path)
    {
        try
        {
            return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return long.MaxValue;
        }
    }

    private long GetFreeSpace() => getFreeSpace?.Invoke() ?? GetFreeSpace(folder);

    private string GetPath(double time) => Path.Combine(folder, time.ToString("00000.00", CultureInfo.InvariantCulture) + ".png");
}

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace SysMon;

/// <summary>
/// Скорости чтения и записи физических дисков через Performance Counters (PDH).
/// Счётчики берутся по каноническим английским именам:
/// \PhysicalDisk(*)\Disk Read Bytes/sec и \PhysicalDisk(*)\Disk Write Bytes/sec.
/// PdhAddEnglishCounter нужен потому, что на русской Windows категория называется
/// «Физический диск» и обычный PdhAddCounter английский путь не понимает.
/// </summary>
public static class DiskPerformance
{
    private const string ReadPath = @"\PhysicalDisk(*)\Disk Read Bytes/sec";
    private const string WritePath = @"\PhysicalDisk(*)\Disk Write Bytes/sec";

    private const uint PdhFmtDouble = 0x00000200;
    private const uint PdhMoreData = 0x800007D2;
    private const uint PdhCstatusValidData = 0x00000000;
    private const uint PdhCstatusNewData = 0x00000001;

    /// <summary>Счётчики пропали (например, выключены) — не дёргаем их чаще раза в полминуты.</summary>
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);

    private static readonly object _sync = new();
    private static IntPtr _query;
    private static IntPtr _readCounter;
    private static IntPtr _writeCounter;
    private static bool _failed;
    private static DateTime _failedAtUtc;

    /// <summary>
    /// Читает текущие скорости. Ключ — номер PhysicalDrive (0, 1, …),
    /// значения — МБ/с (1 МБ = 1024 × 1024 байт).
    /// </summary>
    public static Dictionary<int, (float? Read, float? Write)> Read()
    {
        var result = new Dictionary<int, (float?, float?)>();

        lock (_sync)
        {
            if (!EnsureReady()) return result;

            if (PdhCollectQueryData(_query) != 0)
            {
                Reset();
                return result;
            }

            Dictionary<int, float> reads = ReadArray(_readCounter);
            Dictionary<int, float> writes = ReadArray(_writeCounter);

            foreach (KeyValuePair<int, float> kv in reads)
                result[kv.Key] = (kv.Value, writes.TryGetValue(kv.Key, out float w) ? w : null);

            foreach (KeyValuePair<int, float> kv in writes)
                if (!result.ContainsKey(kv.Key))
                    result[kv.Key] = (null, kv.Value);
        }

        return result;
    }

    private static bool EnsureReady()
    {
        if (_query != IntPtr.Zero) return true;

        if (_failed && DateTime.UtcNow - _failedAtUtc < RetryDelay) return false;

        if (PdhOpenQuery(null, IntPtr.Zero, out IntPtr query) != 0)
        {
            MarkFailed();
            return false;
        }

        IntPtr read = IntPtr.Zero;
        IntPtr write = IntPtr.Zero;

        uint status = PdhAddEnglishCounter(query, ReadPath, IntPtr.Zero, out read);
        if (status == 0)
            status = PdhAddEnglishCounter(query, WritePath, IntPtr.Zero, out write);

        if (status != 0)
        {
            PdhCloseQuery(query);
            MarkFailed();
            return false;
        }

        _query = query;
        _readCounter = read;
        _writeCounter = write;
        _failed = false;
        return true;
    }

    /// <summary>Читает массив инстансов одного счётчика (у wildcard-пути их несколько).</summary>
    private static Dictionary<int, float> ReadArray(IntPtr counter)
    {
        var values = new Dictionary<int, float>();
        if (counter == IntPtr.Zero) return values;

        uint size = 0;
        uint status = PdhGetFormattedCounterArray(counter, PdhFmtDouble, ref size, out uint count, IntPtr.Zero);
        if (status != PdhMoreData || size == 0 || count == 0) return values;

        IntPtr buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            status = PdhGetFormattedCounterArray(counter, PdhFmtDouble, ref size, out count, buffer);
            if (status != 0) return values;

            int itemSize = Marshal.SizeOf<CounterValueItem>();
            for (int i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<CounterValueItem>(IntPtr.Add(buffer, i * itemSize));

                uint state = item.FmtValue.CStatus;
                if (state != PdhCstatusValidData && state != PdhCstatusNewData) continue;

                int index = InstanceIndex(item.Name);
                if (index < 0) continue;

                double bytesPerSecond = item.FmtValue.DoubleValue;
                if (double.IsNaN(bytesPerSecond) || double.IsInfinity(bytesPerSecond)) continue;

                values[index] = (float)(bytesPerSecond / (1024.0 * 1024.0));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        return values;
    }

    /// <summary>Имя инстанса выглядит как «0 C:» или «1 D: E:»; номер — PhysicalDrive.</summary>
    private static int InstanceIndex(string instance)
    {
        if (string.IsNullOrEmpty(instance)) return -1;
        if (instance.Equals("_Total", StringComparison.OrdinalIgnoreCase)) return -1;

        int space = instance.IndexOf(' ');
        string head = space > 0 ? instance.Substring(0, space) : instance;
        return int.TryParse(head, out int index) ? index : -1;
    }

    private static void MarkFailed()
    {
        _failed = true;
        _failedAtUtc = DateTime.UtcNow;
    }

    private static void Reset()
    {
        if (_query != IntPtr.Zero)
        {
            try { PdhCloseQuery(_query); } catch { /* библиотека уже могла закрыть */ }
        }

        _query = IntPtr.Zero;
        _readCounter = IntPtr.Zero;
        _writeCounter = IntPtr.Zero;
        _failed = false; // ошибка сбора обычно разовая — пробуем снова на следующем такте
    }

    public static void Dispose()
    {
        lock (_sync)
        {
            if (_query != IntPtr.Zero)
            {
                try { PdhCloseQuery(_query); } catch { /* ignore */ }
            }

            _query = IntPtr.Zero;
            _readCounter = IntPtr.Zero;
            _writeCounter = IntPtr.Zero;
        }
    }

    // ── PDH (pdh.dll) ──────────────────────────────────────────────────────

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterValue
    {
        public uint CStatus;
        public double DoubleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterValueItem
    {
        [MarshalAs(UnmanagedType.LPWStr)]
        public string Name;
        public CounterValue FmtValue;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQuery(string dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounter(IntPtr query, string fullCounterPath,
        IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format,
        ref uint bufferSize, out uint itemCount, IntPtr itemBuffer);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);
}

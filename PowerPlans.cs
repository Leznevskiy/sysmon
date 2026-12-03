using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace SysMon;

/// <summary>Одна схема питания Windows.</summary>
public sealed record PowerScheme(Guid Guid, string Name, bool Active);

/// <summary>Три параметра процессора, которыми управляет SysMon.</summary>
public sealed record PowerSettings(int MinState, int MaxState, int BoostMode);

/// <summary>
/// Схемы питания через powrprof.dll: перечисление, активация, копия,
/// чтение и запись параметров процессора. Все вызовы — без админских прав,
/// схема и параметры принадлежат текущему пользователю.
/// </summary>
public static class PowerPlans
{
    private const uint AccessScheme = 16;
    private const uint ErrorSuccess = 0;
    private const uint ErrorMoreData = 234;
    private const uint ErrorNoMoreItems = 259;

    private static readonly Guid SubProcessor =
        new("54533251-82be-4824-96c1-47b60b740d00");

    private static readonly Guid SettingMinThrottle =
        new("893dee8e-2bef-41e0-89c6-b55d0929964c");

    private static readonly Guid SettingMaxThrottle =
        new("bc5038f7-23e0-4960-96da-33abaf5935ec");

    private static readonly Guid SettingBoostMode =
        new("be337238-0d82-4146-a960-4f3749d470c7");

    public static IReadOnlyList<PowerScheme> List()
    {
        var result = new List<PowerScheme>();
        Guid? active = Active();

        for (uint index = 0; ; index++)
        {
            uint size = 16;
            IntPtr buffer = Marshal.AllocHGlobal(16);
            uint status;

            try
            {
                status = PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                    AccessScheme, index, buffer, ref size);

                if (status == ErrorMoreData)
                {
                    Marshal.FreeHGlobal(buffer);
                    buffer = Marshal.AllocHGlobal((int)size);
                    status = PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                        AccessScheme, index, buffer, ref size);
                }

                if (status == ErrorNoMoreItems) break;
                if (status != ErrorSuccess) break;

                Guid guid = Marshal.PtrToStructure<Guid>(buffer);
                result.Add(new PowerScheme(guid, ReadName(guid), active.HasValue && active.Value == guid));
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        return result;
    }

    public static Guid? Active()
    {
        uint status = PowerGetActiveScheme(IntPtr.Zero, out IntPtr ptr);

        if (status != ErrorSuccess)
        {
            if (ptr != IntPtr.Zero) LocalFree(ptr);
            return null;
        }

        if (ptr == IntPtr.Zero) return null;

        try
        {
            return Marshal.PtrToStructure<Guid>(ptr);
        }
        finally
        {
            LocalFree(ptr);
        }
    }

    public static bool SetActive(Guid guid)
    {
        Guid g = guid;
        return PowerSetActiveScheme(IntPtr.Zero, ref g) == ErrorSuccess;
    }

    /// <summary>Копия указанной схемы. Возвращает GUID новой схемы.</summary>
    public static bool Duplicate(Guid source, out Guid created)
    {
        created = Guid.Empty;
        Guid src = source;

        uint status = PowerDuplicateScheme(IntPtr.Zero, ref src, out IntPtr dst);

        if (status != ErrorSuccess)
        {
            if (dst != IntPtr.Zero) LocalFree(dst);
            return false;
        }

        if (dst == IntPtr.Zero) return false;

        try
        {
            created = Marshal.PtrToStructure<Guid>(dst);
            return true;
        }
        finally
        {
            LocalFree(dst);
        }
    }

    public static bool Rename(Guid guid, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;

        byte[] bytes = Encoding.Unicode.GetBytes(name + "\0");
        IntPtr buffer = Marshal.AllocHGlobal(bytes.Length);

        try
        {
            Marshal.Copy(bytes, 0, buffer, bytes.Length);
            Guid g = guid;
            return PowerWriteFriendlyName(IntPtr.Zero, ref g, IntPtr.Zero, IntPtr.Zero,
                buffer, (uint)bytes.Length) == ErrorSuccess;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>
    /// Читает минимальное/максимальное состояние и boost. Если параметра boost
    /// в схеме нет, возвращает 1 (включён) и не считает это ошибкой.
    /// </summary>
    public static bool ReadSettings(Guid guid, out PowerSettings settings)
    {
        settings = new PowerSettings(0, 0, 1);

        Guid g = guid;
        Guid sub = SubProcessor;

        Guid minId = SettingMinThrottle;
        if (PowerReadACValueIndex(IntPtr.Zero, ref g, ref sub, ref minId, out uint min) != ErrorSuccess)
            return false;

        Guid maxId = SettingMaxThrottle;
        if (PowerReadACValueIndex(IntPtr.Zero, ref g, ref sub, ref maxId, out uint max) != ErrorSuccess)
            return false;

        uint boost = 1;
        Guid boostId = SettingBoostMode;
        if (PowerReadACValueIndex(IntPtr.Zero, ref g, ref sub, ref boostId, out uint boostValue) == ErrorSuccess)
            boost = boostValue;

        settings = new PowerSettings((int)min, (int)max, (int)boost);
        return true;
    }

    /// <summary>
    /// Пишет параметры в AC-профиль схемы. Ошибка записи boost не отменяет
    /// запись min/max: на части систем этого параметра просто нет.
    /// </summary>
    public static bool WriteSettings(Guid guid, PowerSettings settings)
    {
        Guid g = guid;
        Guid sub = SubProcessor;

        Guid minId = SettingMinThrottle;
        bool minOk = PowerWriteACValueIndex(IntPtr.Zero, ref g, ref sub, ref minId,
            (uint)Math.Clamp(settings.MinState, 0, 100)) == ErrorSuccess;

        Guid maxId = SettingMaxThrottle;
        bool maxOk = PowerWriteACValueIndex(IntPtr.Zero, ref g, ref sub, ref maxId,
            (uint)Math.Clamp(settings.MaxState, 0, 100)) == ErrorSuccess;

        Guid boostId = SettingBoostMode;
        PowerWriteACValueIndex(IntPtr.Zero, ref g, ref sub, ref boostId,
            (uint)Math.Clamp(settings.BoostMode, 0, 4));

        return minOk && maxOk;
    }

    private static string ReadName(Guid guid)
    {
        Guid g = guid;
        uint size = 0;

        uint status = PowerReadFriendlyName(IntPtr.Zero, ref g, IntPtr.Zero, IntPtr.Zero,
            IntPtr.Zero, ref size);

        if ((status != ErrorSuccess && status != ErrorMoreData) || size == 0)
            return guid.ToString();

        IntPtr buffer = Marshal.AllocHGlobal((int)size);

        try
        {
            status = PowerReadFriendlyName(IntPtr.Zero, ref g, IntPtr.Zero, IntPtr.Zero,
                buffer, ref size);

            if (status != ErrorSuccess) return guid.ToString();

            string name = Marshal.PtrToStringUni(buffer);
            return string.IsNullOrWhiteSpace(name) ? guid.ToString() : name.TrimEnd('\0');
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    // ── powrprof.dll ────────────────────────────────────────────────────────

    [DllImport("powrprof.dll")]
    private static extern uint PowerEnumerate(IntPtr rootPowerKey, IntPtr schemeGuid,
        IntPtr subGroupGuid, uint accessFlags, uint index, IntPtr buffer, ref uint bufferSize);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerDuplicateScheme(IntPtr rootPowerKey, ref Guid sourceSchemeGuid,
        out IntPtr destinationSchemeGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadFriendlyName(IntPtr rootPowerKey, ref Guid schemeGuid,
        IntPtr subGroupGuid, IntPtr powerSettingGuid, IntPtr buffer, ref uint bufferSize);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteFriendlyName(IntPtr rootPowerKey, ref Guid schemeGuid,
        IntPtr subGroupGuid, IntPtr powerSettingGuid, IntPtr buffer, uint bufferSize);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid,
        ref Guid subGroupGuid, ref Guid powerSettingGuid, out uint valueIndex);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteACValueIndex(IntPtr rootPowerKey, ref Guid schemeGuid,
        ref Guid subGroupGuid, ref Guid powerSettingGuid, uint valueIndex);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);
}

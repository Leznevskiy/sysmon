using System;
using System.Runtime.InteropServices;
using LibreHardwareMonitor.Hardware;

namespace SysMon;

/// <summary>
/// Напряжение ядра NVIDIA. В LibreHardwareMonitor 0.9.4 его ещё нет, поэтому
/// вызываем NVAPI напрямую — тем же способом, что и свежая версия библиотеки
/// (NvAPI_GPU_ClientVoltRailsGetStatus). На не-NVIDIA машинах просто ничего не показывает.
/// </summary>
public static class GpuVoltage
{
    public const string SensorId = "gpu/nvidia/voltage";

    // id функций NVAPI (из Interop/NvApi.cs актуальной версии библиотеки)
    private const uint IdInitialize = 0x0150E828;
    private const uint IdEnumPhysicalGPUs = 0xE5AC921F;
    private const uint IdVoltRailsGetStatus = 0x465F9BCF;

    private const int MaxPhysicalGpus = 64;

    private static readonly object _sync = new();
    private static bool _tried;
    private static IntPtr[] _gpus;
    private static VoltRailsDelegate _voltRailsFn;
    private static float? _voltage;

    public static bool Available
    {
        get { lock (_sync) return _voltRailsFn != null; }
    }

    public static void Update()
    {
        lock (_sync)
        {
            if (!_tried) Init();
            if (_voltRailsFn == null) return;

            foreach (IntPtr gpu in _gpus)
            {
                var status = new NvVoltRailsStatus { Version = Version1 };
                try
                {
                    int result = _voltRailsFn(gpu, ref status);

                    if (result == 0 && status.CoreMicrovolts > 0)
                    {
                        float volts = status.CoreMicrovolts / 1_000_000f;
                        _voltage = volts is > 0.2f and < 2.0f ? volts : null;
                        return;
                    }
                }
                catch
                {
                    _voltage = null;
                }
            }

            _voltage = null;
        }
    }

    public static SensorInfo Sensor()
    {
        lock (_sync)
        {
            return new SensorInfo
            {
                Id = SensorId,
                Hardware = "Видеокарта",
                Name = "Напряжение",
                Type = SensorType.Voltage,
                Unit = "В",
                Value = _voltage,
            };
        }
    }

    private static void Init()
    {
        _tried = true;

        if (!Environment.Is64BitProcess) return; // у 32-битного процесса другая DLL

        try
        {
            IntPtr initPtr = QueryInterface(IdInitialize);
            if (initPtr == IntPtr.Zero) return;

            var initialize = Marshal.GetDelegateForFunctionPointer<InitializeDelegate>(initPtr);
            if (initialize() != 0) return; // NVAPI не инициализировался (нет NVIDIA)

            IntPtr enumPtr = QueryInterface(IdEnumPhysicalGPUs);
            IntPtr voltPtr = QueryInterface(IdVoltRailsGetStatus);
            if (enumPtr == IntPtr.Zero || voltPtr == IntPtr.Zero) return;

            var handles = new IntPtr[MaxPhysicalGpus];
            var enumGpus = Marshal.GetDelegateForFunctionPointer<EnumGpusDelegate>(enumPtr);
            if (enumGpus(handles, out int count) != 0 || count <= 0) return;

            _gpus = new IntPtr[count];
            Array.Copy(handles, _gpus, count);
            _voltRailsFn = Marshal.GetDelegateForFunctionPointer<VoltRailsDelegate>(voltPtr);
        }
        catch
        {
            _voltRailsFn = null;
        }
    }

    private static IntPtr QueryInterface(uint id)
    {
        try
        {
            return Nvapi64QueryInterface(id);
        }
        catch (DllNotFoundException)
        {
            return IntPtr.Zero;
        }
        catch (EntryPointNotFoundException)
        {
            return IntPtr.Zero;
        }
    }

    // NVAPI_VERSION(struct, 1) = sizeof(struct) | (1 << 16)
    private const uint Version1 = 0x4C | (1u << 16);

    [StructLayout(LayoutKind.Explicit, Size = 0x4C)]
    private struct NvVoltRailsStatus
    {
        [FieldOffset(0x00)] public uint Version;
        [FieldOffset(0x28)] public uint CoreMicrovolts;
        [FieldOffset(0x2C)] public uint CoreMicrovoltsHigh;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int InitializeDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int EnumGpusDelegate([Out] IntPtr[] handles, out int count);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int VoltRailsDelegate(IntPtr gpuHandle, ref NvVoltRailsStatus status);

    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr Nvapi64QueryInterface(uint id);
}

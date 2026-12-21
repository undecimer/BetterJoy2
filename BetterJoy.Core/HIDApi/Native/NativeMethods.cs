using System;
using System.Reflection;
using System.Runtime.InteropServices;

namespace BetterJoy.HIDApi.Native;

internal static partial class NativeMethods
{
    private const string Dll = "hidapi";
    private static IntPtr _resolvedHandle;
    private static int _readInterruptSupport; // 0 = unknown, 1 = supported, -1 = unsupported

    static NativeMethods()
    {
        NativeLibrary.SetDllImportResolver(typeof(NativeMethods).Assembly, ResolveHidApi);
    }

    public static bool IsReadInterruptSupported
    {
        get
        {
            if (_readInterruptSupport == 0)
            {
                _ = ResolveHidApi(Dll, typeof(NativeMethods).Assembly, null);
                if (_readInterruptSupport == 0)
                {
                    _readInterruptSupport = -1;
                }
            }

            return _readInterruptSupport == 1;
        }
    }

    private static IntPtr ProbeLibrary(IntPtr handle)
    {
        if (handle != IntPtr.Zero)
        {
            _resolvedHandle = handle;
            var hasInterrupt =
                NativeLibrary.TryGetExport(handle, "hid_read_interrupt", out _) &&
                NativeLibrary.TryGetExport(handle, "hid_read_clear_interrupt", out _);
            _readInterruptSupport = hasInterrupt ? 1 : -1;
        }

        return handle;
    }

    private static IntPtr ResolveHidApi(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (libraryName != Dll)
        {
            return IntPtr.Zero;
        }

        if (_resolvedHandle != IntPtr.Zero)
        {
            return _resolvedHandle;
        }

        if (OperatingSystem.IsLinux())
        {
            string[] candidates =
            [
                "libhidapi-hidraw.so.0",
                "libhidapi-hidraw.so",
                "libhidapi-libusb.so.0",
                "libhidapi-libusb.so"
            ];

            foreach (var candidate in candidates)
            {
                if (NativeLibrary.TryLoad(candidate, assembly, searchPath, out var handle))
                {
                    return ProbeLibrary(handle);
                }
            }

            return IntPtr.Zero;
        }

        if (OperatingSystem.IsWindows())
        {
            var archDir = Environment.Is64BitProcess ? "x64" : "x86";
            var archPath = System.IO.Path.Combine(AppContext.BaseDirectory, archDir, "hidapi.dll");
            if (NativeLibrary.TryLoad(archPath, out var handle))
            {
                return ProbeLibrary(handle);
            }

            if (NativeLibrary.TryLoad("hidapi.dll", assembly, searchPath, out handle))
            {
                return ProbeLibrary(handle);
            }
        }

        return IntPtr.Zero;
    }

    [LibraryImport(Dll, EntryPoint = "hid_init")]
    public static partial int Init();

    [LibraryImport(Dll, EntryPoint = "hid_exit")]
    public static partial int Exit();

    [LibraryImport(Dll, EntryPoint = "hid_enumerate")]
    public static partial IntPtr Enumerate(ushort vendorId, ushort productId);

    [LibraryImport(Dll, EntryPoint = "hid_free_enumeration")]
    public static partial void FreeEnumeration(IntPtr phidDeviceInfo);

    [LibraryImport(Dll, EntryPoint = "hid_open")]
    public static partial IntPtr OpenRaw(ushort vendorId, ushort productId, IntPtr serialNumberWchar);

    public static IntPtr Open(ushort vendorId, ushort productId, string? serialNumber)
    {
        if (string.IsNullOrEmpty(serialNumber))
        {
            return OpenRaw(vendorId, productId, IntPtr.Zero);
        }

        var encoded = StringUtils.EncodeWcharNullTerminated(serialNumber);
        unsafe
        {
            fixed (byte* ptr = encoded)
            {
                return OpenRaw(vendorId, productId, (IntPtr)ptr);
            }
        }
    }

    [LibraryImport(Dll, EntryPoint = "hid_open_path", StringMarshalling = StringMarshalling.Utf8)]
    public static partial IntPtr OpenPath(string path);

    [LibraryImport(Dll, EntryPoint = "hid_write")]
    public static partial int Write(IntPtr device, ref byte data, nuint length);

    [LibraryImport(Dll, EntryPoint = "hid_read_timeout")]
    public static partial int ReadTimeout(IntPtr dev, ref byte data, nuint length, int milliseconds);

    [LibraryImport(Dll, EntryPoint = "hid_read")]
    public static partial int Read(IntPtr device, ref byte data, nuint length);

    [LibraryImport(Dll, EntryPoint = "hid_read_interrupt")]
    public static partial void ReadInterrupt(IntPtr device);

    [LibraryImport(Dll, EntryPoint = "hid_read_clear_interrupt")]
    public static partial void ReadClearInterrupt(IntPtr device);

    [LibraryImport(Dll, EntryPoint = "hid_set_nonblocking")]
    public static partial int SetNonBlocking(IntPtr device, int nonblock);

    [LibraryImport(Dll, EntryPoint = "hid_send_feature_report")]
    public static partial int SendFeatureReport(IntPtr device, ref byte data, nuint length);

    [LibraryImport(Dll, EntryPoint = "hid_get_feature_report")]
    public static partial int GetFeatureReport(IntPtr device, ref byte data, nuint length);

    [LibraryImport(Dll, EntryPoint = "hid_close")]
    public static partial void Close(IntPtr device);

    [LibraryImport(Dll, EntryPoint = "hid_get_manufacturer_string")]
    public static partial int GetManufacturerString(IntPtr device, ref byte str, nuint maxlen);

    [LibraryImport(Dll, EntryPoint = "hid_get_product_string")]
    public static partial int GetProductString(IntPtr device, ref byte str, nuint maxlen);

    [LibraryImport(Dll, EntryPoint = "hid_get_serial_number_string")]
    public static partial int GetSerialNumberString(IntPtr device, ref byte str, nuint maxlen);

    [LibraryImport(Dll, EntryPoint = "hid_get_indexed_string")]
    public static partial int GetIndexedString(IntPtr device, int stringIndex, ref byte str, nuint maxlen);

    [LibraryImport(Dll, EntryPoint = "hid_error")]
    public static partial IntPtr Error(IntPtr device);

    // Windows-only functions from d3xMachina/hidapi fork
    [LibraryImport(Dll, EntryPoint = "hid_error_code")]
    public static partial int ErrorCode(IntPtr device);

    [LibraryImport(Dll, EntryPoint = "hid_winapi_get_container_id")]
    public static partial int GetContainerId(IntPtr device, out Guid containerId);

    [LibraryImport(Dll, EntryPoint = "hid_winapi_get_instance_string")]
    public static partial int GetInstanceString(IntPtr device, ref byte str, nuint maxlen);

    [LibraryImport(Dll, EntryPoint = "hid_winapi_get_parent_instance_string")]
    public static partial int GetParentInstanceString(IntPtr device, ref byte str, nuint maxlen);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int NativeHotplugCallback(int callbackHandle, NativeDeviceInfo deviceInfo, int events, IntPtr userData);

    [LibraryImport(Dll, EntryPoint = "hid_hotplug_register_callback")]
    public static partial int HotplugRegisterCallback(
        ushort vendorId,
        ushort productId,
        int events,
        int flags,
        NativeHotplugCallback callback,
        IntPtr userData,
        out int callbackHandle
    );

    [LibraryImport(Dll, EntryPoint = "hid_hotplug_deregister_callback")]
    public static partial int HotplugDeregisterCallback(int callbackHandle);
}

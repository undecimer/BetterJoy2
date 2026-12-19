using BetterJoy.Memory;
using System;
using System.Runtime.InteropServices;
using System.Text;

namespace BetterJoy.HIDApi;

public static class StringUtils
{
    private const int MaxStringLength = 200;

    public static readonly int WcharSize = OperatingSystem.IsWindows() ? 2 : 4;

    public delegate int GetStringDelegate(Span<byte> b, nuint length);

    public static string GetUnicodeString(GetStringDelegate getStringFunc)
    {
        var byteLen = MaxStringLength * WcharSize;
        using var bufferOwner = ArrayPoolHelper<byte>.Shared.Rent(byteLen);
        var buffer = bufferOwner.Span[..byteLen];
        buffer.Clear();

        var ret = getStringFunc(buffer, MaxStringLength);
        if (ret < 0)
        {
            return string.Empty;
        }

        if (WcharSize == 2)
        {
            var nullPos = FindNullTerminator16(buffer);
            return Encoding.Unicode.GetString(buffer[..nullPos]);
        }

        var nullPos32 = FindNullTerminator32(buffer);
        return Encoding.UTF32.GetString(buffer[..nullPos32]);
    }

    public static string PtrToWcharString(IntPtr ptr)
    {
        if (ptr == IntPtr.Zero)
        {
            return string.Empty;
        }

        if (WcharSize == 2)
        {
            return Marshal.PtrToStringUni(ptr) ?? string.Empty;
        }

        unsafe
        {
            var p = (uint*)ptr;
            var len = 0;
            while (len < 1024 && p[len] != 0)
            {
                len++;
            }

            if (len == 0)
            {
                return string.Empty;
            }

            return Encoding.UTF32.GetString((byte*)ptr, len * 4);
        }
    }

    public static byte[] EncodeWcharNullTerminated(string value)
    {
        if (WcharSize == 2)
        {
            var bytes = new byte[(value.Length + 1) * 2];
            Encoding.Unicode.GetBytes(value, bytes);
            return bytes;
        }

        var utf32 = Encoding.UTF32.GetBytes(value);
        var terminated = new byte[utf32.Length + 4];
        utf32.CopyTo(terminated, 0);
        return terminated;
    }

    private static int FindNullTerminator16(ReadOnlySpan<byte> buffer)
    {
        for (int i = 0; i < buffer.Length - 1; i += 2)
        {
            if (buffer[i] == 0 && buffer[i + 1] == 0)
            {
                return i;
            }
        }

        return buffer.Length;
    }

    private static int FindNullTerminator32(ReadOnlySpan<byte> buffer)
    {
        for (int i = 0; i < buffer.Length - 3; i += 4)
        {
            if (buffer[i] == 0 && buffer[i + 1] == 0 && buffer[i + 2] == 0 && buffer[i + 3] == 0)
            {
                return i;
            }
        }

        return buffer.Length;
    }
}

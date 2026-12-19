using System.Runtime.InteropServices;
using BetterJoy.Linux.UInput;
using Xunit;

namespace BetterJoy.Tests;

public sealed class LinuxUinputAbiTests
{
    [Fact]
    public void StructSizes_MatchLinux64BitKernelHeaders()
    {
        Assert.Equal(8, Marshal.SizeOf<LinuxUinputNative.InputId>());
        Assert.Equal(24, Marshal.SizeOf<LinuxUinputNative.InputAbsInfo>());
        Assert.Equal(24, Marshal.SizeOf<LinuxUinputNative.InputEvent>());
        Assert.Equal(92, Marshal.SizeOf<LinuxUinputNative.UInputSetup>());
        Assert.Equal(28, Marshal.SizeOf<LinuxUinputNative.UInputAbsSetup>());
        Assert.Equal(4, Marshal.SizeOf<LinuxUinputNative.FfRumbleEffect>());
        Assert.Equal(48, Marshal.SizeOf<LinuxUinputNative.FfEffect>());
        Assert.Equal(104, Marshal.SizeOf<LinuxUinputNative.UInputFfUpload>());
        Assert.Equal(12, Marshal.SizeOf<LinuxUinputNative.UInputFfErase>());
    }

    [Fact]
    public void StructOffsets_MatchLinux64BitKernelHeaders()
    {
        Assert.Equal(8, Marshal.OffsetOf<LinuxUinputNative.UInputSetup>("Name").ToInt32());
        Assert.Equal(88, Marshal.OffsetOf<LinuxUinputNative.UInputSetup>("FfEffectsMax").ToInt32());
        Assert.Equal(4, Marshal.OffsetOf<LinuxUinputNative.UInputAbsSetup>("AbsInfo").ToInt32());
        Assert.Equal(16, Marshal.OffsetOf<LinuxUinputNative.FfEffect>("Rumble").ToInt32());
        Assert.Equal(8, Marshal.OffsetOf<LinuxUinputNative.UInputFfUpload>("Effect").ToInt32());
        Assert.Equal(56, Marshal.OffsetOf<LinuxUinputNative.UInputFfUpload>("Old").ToInt32());
        Assert.Equal(8, Marshal.OffsetOf<LinuxUinputNative.UInputFfErase>("EffectId").ToInt32());
        Assert.Equal(16, Marshal.OffsetOf<LinuxUinputNative.InputEvent>("Type").ToInt32());
        Assert.Equal(18, Marshal.OffsetOf<LinuxUinputNative.InputEvent>("Code").ToInt32());
        Assert.Equal(20, Marshal.OffsetOf<LinuxUinputNative.InputEvent>("Value").ToInt32());
    }

    [Fact]
    public void IoctlConstants_MatchLinux64BitKernelHeaders()
    {
        Assert.Equal((nuint)0x5501, LinuxUinputNative.UI_DEV_CREATE);
        Assert.Equal((nuint)0x5502, LinuxUinputNative.UI_DEV_DESTROY);
        Assert.Equal((nuint)0x405c5503, LinuxUinputNative.UI_DEV_SETUP);
        Assert.Equal((nuint)0x401c5504, LinuxUinputNative.UI_ABS_SETUP);
        Assert.Equal((nuint)0xc06855c8u, LinuxUinputNative.UI_BEGIN_FF_UPLOAD);
        Assert.Equal((nuint)0x406855c9u, LinuxUinputNative.UI_END_FF_UPLOAD);
        Assert.Equal((nuint)0xc00c55cau, LinuxUinputNative.UI_BEGIN_FF_ERASE);
        Assert.Equal((nuint)0x400c55cbu, LinuxUinputNative.UI_END_FF_ERASE);
        Assert.Equal((nuint)0x40044590, LinuxUinputNative.EVIOCGRAB);
    }

    [Fact]
    public void InvertLinuxYAxis_HandlesMinValueWithoutOverflow()
    {
        Assert.Equal(short.MaxValue, LinuxUinputGamepadBase.InvertLinuxYAxis(short.MinValue));
        Assert.Equal(-short.MaxValue, LinuxUinputGamepadBase.InvertLinuxYAxis(short.MaxValue));
        Assert.Equal(0, LinuxUinputGamepadBase.InvertLinuxYAxis(0));
        Assert.Equal(-1234, LinuxUinputGamepadBase.InvertLinuxYAxis(1234));
    }
}

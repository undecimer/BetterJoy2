using System;
using System.Runtime.InteropServices;
using BetterJoy.Controller.Switch2;
using BetterJoy.Linux.Switch2.Ble;
using Xunit;

namespace BetterJoy.Tests;

public sealed class LinuxL2capAttTests
{
    [Fact]
    public void SockAddrL2_Is14BytesWithReversedMac()
    {
        Assert.Equal(14, Marshal.SizeOf<LinuxL2capAttClient.SockAddrL2>());

        var sa = LinuxL2capAttClient.BuildSockAddrL2("AA:BB:CC:DD:EE:FF", LinuxL2capAttClient.ATT_CID, LinuxL2capAttClient.LE_PUBLIC);
        Assert.Equal(LinuxL2capAttClient.AF_BLUETOOTH, sa.Family);
        Assert.Equal(LinuxL2capAttClient.ATT_CID, sa.Cid);
        Assert.Equal(LinuxL2capAttClient.LE_PUBLIC, sa.AddrType);
        Assert.Equal(0xFF, sa.Addr0);
        Assert.Equal(0xEE, sa.Addr1);
        Assert.Equal(0xDD, sa.Addr2);
        Assert.Equal(0xCC, sa.Addr3);
        Assert.Equal(0xBB, sa.Addr4);
        Assert.Equal(0xAA, sa.Addr5);
    }

    [Fact]
    public void ParseAttUuid_Decodes16BitAnd128BitUuids()
    {
        var pnp = LinuxL2capAttClient.ParseAttUuid([0x50, 0x2A]);
        Assert.Equal(Ns2Protocol.PnpIdCharGuid, pnp);

        // Switch 2 service UUID reversed for ATT little-endian wire order
        var expected = Ns2Protocol.ServiceGuid.ToByteArray(bigEndian: true);
        Array.Reverse(expected);
        var parsed = LinuxL2capAttClient.ParseAttUuid(expected);
        Assert.Equal(Ns2Protocol.ServiceGuid, parsed);
    }

    [Fact]
    public void TryParseErrorResponse_ParsesStandardAttError()
    {
        byte[] pdu = [LinuxL2capAttClient.ATT_ERROR_RSP, 0x10, 0x05, 0x00, 0x0A];
        Assert.True(LinuxL2capAttClient.TryParseErrorResponse(pdu, out var op, out var handle, out var code));
        Assert.Equal(0x10, op);
        Assert.Equal(0x0005, handle);
        Assert.Equal(0x0A, code);
    }

    [Fact]
    public void TryParseNintendoManufacturerData_DistinguishesPairingFromReconnect()
    {
        // Pairing ad: reconnect MAC is all zeros
        var pairAd = new byte[16];
        pairAd[3] = 0x7E; pairAd[4] = 0x05; // VID 0x057E
        pairAd[5] = 0x69; pairAd[6] = 0x20; // PID 0x2069 (Pro 2)

        Assert.True(LinuxBleScanner.TryParseNintendoManufacturerData(pairAd, out var vid, out var pid, out var isPairing, out _));
        Assert.Equal(Ns2Protocol.VendorId, vid);
        Assert.Equal(Ns2Protocol.PidPro2, pid);
        Assert.True(isPairing);

        // Reconnect ad: non-zero MAC at bytes 10..15
        pairAd[10] = 0x11;
        Assert.True(LinuxBleScanner.TryParseNintendoManufacturerData(pairAd, out _, out _, out isPairing, out var recMac));
        Assert.False(isPairing);
        Assert.NotNull(recMac);
        Assert.Equal(0x11, recMac![0]);
    }
}

using System.Buffers.Binary;
using System.Text;
using MpcOrderManager.Services;
using Xunit;

namespace MpcOrderManager.Tests;

public sealed class EpsonColorControlsTests
{
    private static byte[] DevMode(string model = "EPSON ET-8500 Series", int length = 8192)
    {
        var bytes = new byte[length];
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(66), 0x0300);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(68), 220);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(70), 7972);
        Encoding.Unicode.GetBytes(model).CopyTo(bytes, 280);
        return bytes;
    }

    private static short At(byte[] devMode, int offset) => BinaryPrimitives.ReadInt16LittleEndian(devMode.AsSpan(offset));

    [Fact]
    public void IsSupported_RequiresTheMappedLayout()
    {
        Assert.True(EpsonColorControls.IsSupported(DevMode()));
        Assert.False(EpsonColorControls.IsSupported(DevMode("EPSON ET-8550 Series")));
        Assert.False(EpsonColorControls.IsSupported(DevMode(length: 4096)));
    }

    [Fact]
    public void WriteDriver_RoundTripsAndDerivesTheDriverValues()
    {
        var devMode = DevMode();
        var settings = new EpsonColorSettings(EpsonColorMode.Standard, 5, -4, 9, 7, -4, 10);

        EpsonColorControls.WriteDriver(devMode, settings);

        Assert.Equal(settings, EpsonColorControls.Read(devMode));
        Assert.Equal(ColorCorrectionMode.Driver, EpsonColorControls.ReadMode(devMode));
        Assert.Equal([-19, 15, 4], [At(devMode, 428), At(devMode, 430), At(devMode, 432)]);
    }

    [Theory]
    [InlineData(3, 4, 0, 2, -9, 2)]
    [InlineData(10, 0, 10, -17, 12, 7)]
    [InlineData(25, 0, 0, -43, -27, 8)]
    [InlineData(0, 0, -25, 0, -48, -8)]
    [InlineData(1, 0, 0, -2, -3, 0)]
    [InlineData(0, 0, 2, 0, 6, 1)]
    public void WriteDriver_MatchesCapturedDriverValues(int c, int m, int y, int x, int derivedY, int z)
    {
        var devMode = DevMode();

        EpsonColorControls.WriteDriver(devMode, new EpsonColorSettings(Cyan: c, Magenta: m, Yellow: y));

        Assert.Equal([x, derivedY, z], [At(devMode, 428), At(devMode, 430), At(devMode, 432)]);
    }

    [Fact]
    public void WriteNoAdjustment_ReadsBackAsInApp()
    {
        var devMode = DevMode();

        EpsonColorControls.WriteNoAdjustment(devMode);

        Assert.Equal(ColorCorrectionMode.InApp, EpsonColorControls.ReadMode(devMode));
        Assert.Equal(3, At(devMode, 412));
    }

    [Fact]
    public void WritePrinterDefault_ResetsTheSliders()
    {
        var devMode = DevMode();
        EpsonColorControls.WriteDriver(devMode, new EpsonColorSettings(Brightness: 5, Cyan: 7));

        EpsonColorControls.WritePrinterDefault(devMode);

        Assert.Equal(ColorCorrectionMode.PrinterDefault, EpsonColorControls.ReadMode(devMode));
        Assert.Equal(2, At(devMode, 434));
        Assert.All(Enumerable.Range(416, 9).Where(i => i % 2 == 0), offset => Assert.Equal(0, At(devMode, offset)));
    }

    [Fact]
    public void ReadMode_IsNullForPhotoEnhance()
    {
        var devMode = DevMode();
        EpsonColorControls.WriteDriver(devMode, new EpsonColorSettings());
        BinaryPrimitives.WriteInt16LittleEndian(devMode.AsSpan(410), 1);

        Assert.Null(EpsonColorControls.ReadMode(devMode));
    }

    [Fact]
    public void Write_RejectsUnsupportedDevModes()
    {
        var devMode = DevMode("Other printer");

        Assert.Throws<ArgumentException>(() => EpsonColorControls.WriteDriver(devMode, new EpsonColorSettings()));
        Assert.Throws<ArgumentException>(() => EpsonColorControls.WriteNoAdjustment(devMode));
        Assert.Throws<ArgumentException>(() => EpsonColorControls.WritePrinterDefault(devMode));
    }
}

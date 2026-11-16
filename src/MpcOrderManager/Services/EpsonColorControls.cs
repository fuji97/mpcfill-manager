using System.Buffers.Binary;
using System.Text;

namespace MpcOrderManager.Services;

public enum EpsonColorMode : short { Vivid = 16, Standard = 1, AdobeRgb = 10 }

public sealed record EpsonColorSettings(
    EpsonColorMode ColorMode = EpsonColorMode.Vivid,
    int Brightness = 0, int Contrast = 0, int Saturation = 0, int Cyan = 0, int Magenta = 0, int Yellow = 0);

/// <summary>
/// Reads and writes Epson ET-8500 Color Controls inside the driver's private DEVMODE. The offsets were mapped
/// from the driver's own dialog; only DEVMODEs that match the mapped layout are touched.
/// </summary>
public static class EpsonColorControls
{
    private const int Length = 8192;
    private const int DriverVersionOffset = 66;
    private const int SizeOffset = 68;
    private const int DriverExtraOffset = 70;
    private const int ModelOffset = 280;
    private const int Correction = 408;       // 1 = Automatic, 2 = Custom
    private const int CustomMethod = 410;     // 0 = Color Controls, 1 = PhotoEnhance, 2 = ICM, 4 = No color adjustment
    private const int ColorModeField = 412;
    private const int Brightness = 416;
    private const int Contrast = 418;
    private const int Saturation = 420;
    private const int Cyan = 422;
    private const int Magenta = 424;
    private const int Yellow = 426;
    private const int DerivedX = 428;
    private const int DerivedY = 430;
    private const int DerivedZ = 432;
    private const int AdjustmentUi = 434;     // 1 = sliders, 2 = color circle

    private static readonly byte[] Model = Encoding.Unicode.GetBytes("EPSON ET-8500 Series");

    public static bool IsSupported(ReadOnlySpan<byte> devMode) =>
        devMode.Length >= Length
        && Get(devMode, DriverVersionOffset) == 0x0300
        && Get(devMode, SizeOffset) == 220
        && Get(devMode, DriverExtraOffset) == 7972
        && devMode.Slice(ModelOffset, Model.Length).SequenceEqual(Model);

    /// <summary>The mode the DEVMODE is in; null when it uses PhotoEnhance or ICM (set in Printer preferences).</summary>
    public static ColorCorrectionMode? ReadMode(ReadOnlySpan<byte> devMode) =>
        (Get(devMode, Correction), Get(devMode, CustomMethod)) switch
        {
            (1, _) => ColorCorrectionMode.PrinterDefault,
            (2, 0) => ColorCorrectionMode.Driver,
            (2, 4) => ColorCorrectionMode.InApp,
            _ => null,
        };

    public static EpsonColorSettings Read(ReadOnlySpan<byte> devMode)
    {
        var mode = (EpsonColorMode)Get(devMode, ColorModeField);
        return new EpsonColorSettings(
            Enum.IsDefined(mode) ? mode : EpsonColorMode.Vivid,
            Slider(devMode, Brightness), Slider(devMode, Contrast), Slider(devMode, Saturation),
            Slider(devMode, Cyan), Slider(devMode, Magenta), Slider(devMode, Yellow));
    }

    public static void WriteDriver(Span<byte> devMode, EpsonColorSettings settings)
    {
        Require(devMode);
        int c = Math.Clamp(settings.Cyan, -25, 25), m = Math.Clamp(settings.Magenta, -25, 25), y = Math.Clamp(settings.Yellow, -25, 25);
        Set(devMode, Correction, 2);
        Set(devMode, CustomMethod, 0);
        Set(devMode, ColorModeField, (short)settings.ColorMode);
        Set(devMode, Brightness, (short)Math.Clamp(settings.Brightness, -25, 25));
        Set(devMode, Contrast, (short)Math.Clamp(settings.Contrast, -25, 25));
        Set(devMode, Saturation, (short)Math.Clamp(settings.Saturation, -25, 25));
        Set(devMode, Cyan, (short)c);
        Set(devMode, Magenta, (short)m);
        Set(devMode, Yellow, (short)y);
        Set(devMode, DerivedX, (short)Math.Round(Math.Sqrt(3) * (m - c)));
        Set(devMode, DerivedY, (short)(6 * (int)Math.Round((c + m + y) / 3.0) - 3 * (c + m)));
        Set(devMode, DerivedZ, (short)Math.Round((c + m + y) / 3.0));
        Set(devMode, AdjustmentUi, 1);
    }

    public static void WritePrinterDefault(Span<byte> devMode)
    {
        Require(devMode);
        Set(devMode, Correction, 1);
        Set(devMode, AdjustmentUi, 2);
        devMode[Brightness..(DerivedZ + 2)].Clear();
    }

    public static void WriteNoAdjustment(Span<byte> devMode)
    {
        Require(devMode);
        Set(devMode, Correction, 2);
        Set(devMode, CustomMethod, 4);
        Set(devMode, ColorModeField, 3);
    }

    private static void Require(ReadOnlySpan<byte> devMode)
    {
        if (!IsSupported(devMode))
            throw new ArgumentException("The DEVMODE is not a known Epson ET-8500 layout.", nameof(devMode));
    }

    private static short Get(ReadOnlySpan<byte> devMode, int offset) =>
        devMode.Length >= offset + 2 ? BinaryPrimitives.ReadInt16LittleEndian(devMode[offset..]) : (short)0;

    private static void Set(Span<byte> devMode, int offset, short value) =>
        BinaryPrimitives.WriteInt16LittleEndian(devMode[offset..], value);

    private static int Slider(ReadOnlySpan<byte> devMode, int offset) => Math.Clamp((int)Get(devMode, offset), -25, 25);
}

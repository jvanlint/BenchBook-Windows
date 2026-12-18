using System.Runtime.InteropServices;
using BenchBook.Pdf;

namespace BenchBook.App.Services;

/// <summary>
/// The default printer's paper size, in points, for the entry sheet
/// (behaviour.md, "Entry sheet PDF": "Windows: the default printer's paper,
/// else A4"). Portrait.
/// </summary>
internal static partial class DefaultPaper
{
    public static (double Width, double Height) Size()
    {
        try
        {
            return FromPrinter() ?? EntrySheetPdf.A4;
        }
        catch (Exception)
        {
            return EntrySheetPdf.A4; // No printer, or a driver that won't say.
        }
    }

    // DEVMODEW: dmDeviceName is 32 UTF-16 characters, then four WORDs and dmFields.
    private const int FieldsOffset = 72;
    private const int PaperSizeOffset = 78;
    private const int PaperLengthOffset = 80;
    private const int PaperWidthOffset = 82;
    private const int PaperSizeField = 0x2, PaperLengthField = 0x4, PaperWidthField = 0x8;
    private const int OutBuffer = 2;

    private const double PointsPerTenthMillimetre = 72 / 254.0;

    /// <summary>Paper sizes by their DMPAPER number.</summary>
    private static readonly Dictionary<short, (double, double)> Papers = new()
    {
        [1] = (612, 792), // Letter
        [2] = (612, 792), // Letter small
        [5] = (612, 1008), // Legal
        [8] = (841.89, 1190.55), // A3
        [9] = EntrySheetPdf.A4,
        [10] = EntrySheetPdf.A4, // A4 small
        [11] = (419.53, 595.28), // A5
        [13] = (708.66, 1000.63), // B4 (JIS)
        [14] = (515.91, 728.50), // B5 (JIS)
    };

    private static (double, double)? FromPrinter()
    {
        var length = 0;
        GetDefaultPrinterW(null, ref length);
        if (length <= 0) return null;
        var name = new char[length];
        if (!GetDefaultPrinterW(name, ref length)) return null;
        var printer = new string(name, 0, Math.Max(0, length - 1));
        if (!OpenPrinterW(printer, out var handle, IntPtr.Zero)) return null;
        try
        {
            var size = DocumentPropertiesW(IntPtr.Zero, handle, printer, IntPtr.Zero, IntPtr.Zero, 0);
            if (size < PaperWidthOffset + 2) return null;
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (DocumentPropertiesW(IntPtr.Zero, handle, printer, buffer, IntPtr.Zero, OutBuffer) < 0) return null;
                var fields = Marshal.ReadInt32(buffer, FieldsOffset);
                if ((fields & PaperSizeField) != 0 && Papers.TryGetValue(Marshal.ReadInt16(buffer, PaperSizeOffset), out var paper)) return paper;
                if ((fields & (PaperLengthField | PaperWidthField)) == (PaperLengthField | PaperWidthField))
                {
                    var (width, height) = (Marshal.ReadInt16(buffer, PaperWidthOffset), Marshal.ReadInt16(buffer, PaperLengthOffset));
                    if (width > 500 && height > 500) // At least 5 cm each way.
                        return (Math.Min(width, height) * PointsPerTenthMillimetre, Math.Max(width, height) * PointsPerTenthMillimetre);
                }
                return null;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            ClosePrinter(handle);
        }
    }

    [LibraryImport("winspool.drv", EntryPoint = "GetDefaultPrinterW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetDefaultPrinterW([Out] char[]? buffer, ref int size);

    [LibraryImport("winspool.drv", EntryPoint = "OpenPrinterW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenPrinterW(string name, out IntPtr handle, IntPtr defaults);

    [LibraryImport("winspool.drv")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ClosePrinter(IntPtr handle);

    [LibraryImport("winspool.drv", EntryPoint = "DocumentPropertiesW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int DocumentPropertiesW(IntPtr window, IntPtr printer, string deviceName, IntPtr output, IntPtr input, int mode);
}

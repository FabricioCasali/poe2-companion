using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;
using static PoeCompanion.Service.Ocr.NativeMethods;

namespace PoeCompanion.Service.Ocr;

/// <summary>Result of one OCR pass over a screen region: the joined text and the individual lines.</summary>
public sealed record OcrReading(string Text, IReadOnlyList<string> Lines);

/// <summary>
/// Grabs a fractional region of a window's client area (via GDI BitBlt/StretchBlt) and runs the
/// built-in Windows OCR engine over it. Windowed/borderless captures fine; exclusive fullscreen
/// DirectX blits black — the known limitation we accept for now (PoE2 defaults to borderless).
/// </summary>
public sealed class ScreenOcr
{
    private readonly OcrEngine? _engine;

    public ScreenOcr(string language)
    {
        _engine = !string.IsNullOrWhiteSpace(language) && OcrEngine.IsLanguageSupported(new Language(language))
            ? OcrEngine.TryCreateFromLanguage(new Language(language))
            : OcrEngine.TryCreateFromUserProfileLanguages();
    }

    /// <summary>Whether an OCR engine is available on this machine (some SKUs ship no language pack).</summary>
    public bool Available => _engine is not null;

    /// <summary>BCP-47 tag of the language model the engine is actually using (e.g. "pt", "en-US").</summary>
    public string Language => _engine?.RecognizerLanguage.LanguageTag ?? "";

    /// <summary>Language tags for which an OCR model is installed on this machine.</summary>
    public static IReadOnlyList<string> AvailableLanguages =>
        OcrEngine.AvailableRecognizerLanguages.Select(l => l.LanguageTag).ToList();

    /// <summary>
    /// Capture the given fractional sub-rectangle (0..1) of <paramref name="hWnd"/>'s client area,
    /// upscaled by <paramref name="scale"/>, and OCR it. Returns null when capture/OCR yields nothing.
    /// When <paramref name="debugPngPath"/> is set, the captured crop is saved there first (to eyeball
    /// exactly what region is being read).
    /// </summary>
    public async Task<OcrReading?> ReadRegionAsync(IntPtr hWnd, double left, double top, double right,
        double bottom, int scale, string? debugPngPath = null)
    {
        if (_engine is null) return null;
        var bmp = Capture(hWnd, left, top, right, bottom, Math.Max(1, scale));
        if (bmp is null) return null;
        try
        {
            if (!string.IsNullOrEmpty(debugPngPath))
                await SavePngAsync(bmp, debugPngPath).ConfigureAwait(false);
            var result = await _engine.RecognizeAsync(bmp);
            var lines = result.Lines.Select(l => l.Text.Trim()).Where(s => s.Length > 0).ToList();
            var text = string.Join("\n", lines);
            return string.IsNullOrWhiteSpace(text) ? null : new OcrReading(text, lines);
        }
        catch { return null; }
        finally { bmp.Dispose(); }
    }

    /// <summary>Encode a SoftwareBitmap to a PNG file (debug aid for region calibration).</summary>
    private static async Task SavePngAsync(SoftwareBitmap bmp, string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var ras = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, ras);
            encoder.SetSoftwareBitmap(bmp);
            await encoder.FlushAsync();
            ras.Seek(0);
            var bytes = new byte[ras.Size];
            var reader = new DataReader(ras.GetInputStreamAt(0));
            await reader.LoadAsync((uint)ras.Size);
            reader.ReadBytes(bytes);
            await File.WriteAllBytesAsync(path, bytes);
        }
        catch { /* debug only — never break a capture over the dump */ }
    }

    /// <summary>GDI blit of the region into a top-down BGRA SoftwareBitmap. Null if the rect is degenerate.</summary>
    private static SoftwareBitmap? Capture(IntPtr hWnd, double left, double top, double right, double bottom, int scale)
    {
        if (!GetClientRect(hWnd, out var cr)) return null;
        int cw = cr.Right - cr.Left, ch = cr.Bottom - cr.Top;
        if (cw <= 0 || ch <= 0) return null;

        var origin = new POINT { X = 0, Y = 0 };
        if (!ClientToScreen(hWnd, ref origin)) return null;

        int sx = origin.X + (int)(cw * left);
        int sy = origin.Y + (int)(ch * top);
        int sw = (int)(cw * (right - left));
        int sh = (int)(ch * (bottom - top));
        if (sw <= 1 || sh <= 1) return null;

        int dw = sw * scale, dh = sh * scale;

        IntPtr screenDc = GetDC(IntPtr.Zero);
        IntPtr memDc = CreateCompatibleDC(screenDc);
        IntPtr hbmp = CreateCompatibleBitmap(screenDc, dw, dh);
        IntPtr old = SelectObject(memDc, hbmp);
        try
        {
            if (scale == 1)
            {
                if (!BitBlt(memDc, 0, 0, dw, dh, screenDc, sx, sy, SRCCOPY | CAPTUREBLT)) return null;
            }
            else
            {
                SetStretchBltMode(memDc, HALFTONE);
                if (!StretchBlt(memDc, 0, 0, dw, dh, screenDc, sx, sy, sw, sh, SRCCOPY | CAPTUREBLT)) return null;
            }

            var bmi = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = dw,
                biHeight = -dh, // negative → top-down rows (matches SoftwareBitmap layout)
                biPlanes = 1,
                biBitCount = 32,
                biCompression = BI_RGB,
            };
            var buf = new byte[dw * dh * 4];
            if (GetDIBits(memDc, hbmp, 0, (uint)dh, buf, ref bmi, DIB_RGB_COLORS) == 0) return null;

            return SoftwareBitmap.CreateCopyFromBuffer(
                buf.AsBuffer(), BitmapPixelFormat.Bgra8, dw, dh, BitmapAlphaMode.Premultiplied);
        }
        finally
        {
            SelectObject(memDc, old);
            DeleteObject(hbmp);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }
}

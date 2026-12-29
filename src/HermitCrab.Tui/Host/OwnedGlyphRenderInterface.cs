using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Avalonia.Platform;

namespace HermitCrab.Tui.Host;

/// <summary>
/// Consolonia's render interface, except that a glyph run keeps a copy of its glyphs. Consolonia's <c>GlyphRunImpl</c>
/// keeps the list it's given, which for shaped text is Avalonia's pooled <c>ShapedBuffer</c>. A <c>TextBlock</c> frees
/// that buffer when its text changes, but the compositor still holds the old draw commands and replays them when
/// something behind the text repaints, and a run whose glyphs are gone draws nothing. A virtualized list's recycled
/// rows change their text all the time, so holding ↓ drew blank frames (docs/consolonia-findings.md,
/// finding 16). Avalonia's own Skia run copies its glyphs the same way. Still needed on Consolonia 12.1.4.21.
/// </summary>
internal sealed class OwnedGlyphRenderInterface(IPlatformRenderInterface inner) : IPlatformRenderInterface
{
    public IGlyphRunImpl CreateGlyphRun(GlyphTypeface glyphTypeface, double fontRenderingEmSize,
        IReadOnlyList<GlyphInfo> glyphInfos, Point baselineOrigin) =>
        inner.CreateGlyphRun(glyphTypeface, fontRenderingEmSize, [.. glyphInfos], baselineOrigin);

    public IGeometryImpl CreateEllipseGeometry(Rect rect) => inner.CreateEllipseGeometry(rect);

    public IGeometryImpl CreateLineGeometry(Point p1, Point p2) => inner.CreateLineGeometry(p1, p2);

    public IGeometryImpl CreateRectangleGeometry(Rect rect) => inner.CreateRectangleGeometry(rect);

    public IStreamGeometryImpl CreateStreamGeometry() => inner.CreateStreamGeometry();

    public IGeometryImpl CreateGeometryGroup(FillRule fillRule, IReadOnlyList<IGeometryImpl> children) =>
        inner.CreateGeometryGroup(fillRule, children);

    public IGeometryImpl CreateCombinedGeometry(GeometryCombineMode combineMode, IGeometryImpl g1, IGeometryImpl g2) =>
        inner.CreateCombinedGeometry(combineMode, g1, g2);

    public IGeometryImpl BuildGlyphRunGeometry(GlyphRun glyphRun) => inner.BuildGlyphRunGeometry(glyphRun);

    public IRenderTargetBitmapImpl CreateRenderTargetBitmap(PixelSize size, Vector dpi) =>
        inner.CreateRenderTargetBitmap(size, dpi);

    public IWriteableBitmapImpl CreateWriteableBitmap(PixelSize size, Vector dpi, PixelFormat format, AlphaFormat alphaFormat) =>
        inner.CreateWriteableBitmap(size, dpi, format, alphaFormat);

    public IBitmapImpl LoadBitmap(string fileName) => inner.LoadBitmap(fileName);

    public IBitmapImpl LoadBitmap(Stream stream) => inner.LoadBitmap(stream);

    public IWriteableBitmapImpl LoadWriteableBitmapToHeight(Stream stream, int height, BitmapInterpolationMode interpolationMode) =>
        inner.LoadWriteableBitmapToHeight(stream, height, interpolationMode);

    public IWriteableBitmapImpl LoadWriteableBitmapToWidth(Stream stream, int width, BitmapInterpolationMode interpolationMode) =>
        inner.LoadWriteableBitmapToWidth(stream, width, interpolationMode);

    public IWriteableBitmapImpl LoadWriteableBitmap(string fileName) => inner.LoadWriteableBitmap(fileName);

    public IWriteableBitmapImpl LoadWriteableBitmap(Stream stream) => inner.LoadWriteableBitmap(stream);

    public IBitmapImpl LoadBitmapToWidth(Stream stream, int width, BitmapInterpolationMode interpolationMode) =>
        inner.LoadBitmapToWidth(stream, width, interpolationMode);

    public IBitmapImpl LoadBitmapToHeight(Stream stream, int height, BitmapInterpolationMode interpolationMode) =>
        inner.LoadBitmapToHeight(stream, height, interpolationMode);

    public IBitmapImpl ResizeBitmap(IBitmapImpl bitmapImpl, PixelSize destinationSize, BitmapInterpolationMode interpolationMode) =>
        inner.ResizeBitmap(bitmapImpl, destinationSize, interpolationMode);

    public IBitmapImpl LoadBitmap(PixelFormat format, AlphaFormat alphaFormat, IntPtr data, PixelSize size, Vector dpi, int stride) =>
        inner.LoadBitmap(format, alphaFormat, data, size, dpi, stride);

    public IPlatformRenderInterfaceContext CreateBackendContext(IPlatformGraphicsContext? graphicsApiContext) =>
        inner.CreateBackendContext(graphicsApiContext);

    public bool IsSupportedBitmapPixelFormat(PixelFormat format) => inner.IsSupportedBitmapPixelFormat(format);

    public IPlatformRenderInterfaceRegion CreateRegion() => inner.CreateRegion();

    public bool SupportsIndividualRoundRects => inner.SupportsIndividualRoundRects;

    public AlphaFormat DefaultAlphaFormat => inner.DefaultAlphaFormat;

    public PixelFormat DefaultPixelFormat => inner.DefaultPixelFormat;

    public bool SupportsRegions => inner.SupportsRegions;
}

internal static class OwnedGlyphRuns
{
    /// <summary>Put <see cref="OwnedGlyphRenderInterface"/> in front of Consolonia's render interface. Call after
    /// <c>UseConsolonia</c>, which sets up the one this wraps.</summary>
    public static AppBuilder UseOwnedGlyphRuns(this AppBuilder builder)
    {
        var initialize = builder.RenderingSubsystemInitializer;
        return builder.UseRenderingSubsystem(() =>
        {
            initialize?.Invoke();
            var consolonia = AvaloniaLocator.Current.GetRequiredService<IPlatformRenderInterface>();
            AvaloniaLocator.CurrentMutable.Bind<IPlatformRenderInterface>().ToConstant(new OwnedGlyphRenderInterface(consolonia));
        }, builder.RenderingSubsystemName ?? nameof(OwnedGlyphRenderInterface));
    }
}

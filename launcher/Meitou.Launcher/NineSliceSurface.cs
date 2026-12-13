using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Meitou.Launcher;

/// <summary>
/// Draws a 9-sliced <see cref="Bitmap"/> clipped to <see cref="CornerRadius"/> with an overlaid 1px inner rim and top bevel highlight
/// (matching <c>MeitouUiShader</c> Mode 4 and <c>KitCanvas.ForgedPlate</c>), falling back to <see cref="FallbackBrush"/> when no Kenshi atlas
/// is loaded.
/// </summary>
public sealed class NineSliceSurface : Control
{
    #region Properties

    /// <summary>
    /// Styled property for <see cref="Source"/>.
    /// </summary>
    public static readonly StyledProperty<Bitmap?> SourceProperty =
        AvaloniaProperty.Register<NineSliceSurface, Bitmap?>(nameof(Source));

    /// <summary>
    /// Styled property for <see cref="FallbackBrush"/>.
    /// </summary>
    public static readonly StyledProperty<IBrush?> FallbackBrushProperty =
        AvaloniaProperty.Register<NineSliceSurface, IBrush?>(nameof(FallbackBrush));

    /// <summary>
    /// Styled property for <see cref="TintOverlay"/>.
    /// </summary>
    public static readonly StyledProperty<IBrush?> TintOverlayProperty =
        AvaloniaProperty.Register<NineSliceSurface, IBrush?>(nameof(TintOverlay));

    /// <summary>
    /// Styled property for <see cref="RimBrush"/>.
    /// </summary>
    public static readonly StyledProperty<IBrush?> RimBrushProperty =
        AvaloniaProperty.Register<NineSliceSurface, IBrush?>(nameof(RimBrush));

    /// <summary>
    /// Styled property for <see cref="TopHighlightOpacity"/>.
    /// </summary>
    public static readonly StyledProperty<double> TopHighlightOpacityProperty =
        AvaloniaProperty.Register<NineSliceSurface, double>(nameof(TopHighlightOpacity), 0);

    /// <summary>
    /// Styled property for <see cref="SliceX"/>.
    /// </summary>
    public static readonly StyledProperty<double> SliceXProperty =
        AvaloniaProperty.Register<NineSliceSurface, double>(nameof(SliceX), 5);

    /// <summary>
    /// Styled property for <see cref="SliceY"/>.
    /// </summary>
    public static readonly StyledProperty<double> SliceYProperty =
        AvaloniaProperty.Register<NineSliceSurface, double>(nameof(SliceY), 5);

    /// <summary>
    /// Styled property for <see cref="CornerRadius"/>.
    /// </summary>
    public static readonly StyledProperty<CornerRadius> CornerRadiusProperty =
        AvaloniaProperty.Register<NineSliceSurface, CornerRadius>(nameof(CornerRadius));

    /// <summary>
    /// Paper-light highlight colour used for the 1px top inner bevel sheen (<c>MeitouUiShader</c> <c>topLine</c>).
    /// </summary>
    static readonly Color TopHighlightColor = Color.FromRgb(217, 206, 184);

    /// <summary>
    /// Registers visual-invalidation hooks for all rendering properties.
    /// </summary>
    static NineSliceSurface()
    {
        AffectsRender<NineSliceSurface>(SourceProperty, FallbackBrushProperty, TintOverlayProperty, RimBrushProperty,
            TopHighlightOpacityProperty, SliceXProperty, SliceYProperty, CornerRadiusProperty);
    }

    /// <summary>
    /// The bitmap drawn in 9 slices, or null to draw <see cref="FallbackBrush"/>.
    /// </summary>
    public Bitmap? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    /// <summary>
    /// Gradient or solid fallback brush drawn when <see cref="Source"/> is null.
    /// </summary>
    public IBrush? FallbackBrush
    {
        get => GetValue(FallbackBrushProperty);
        set => SetValue(FallbackBrushProperty, value);
    }

    /// <summary>
    /// Optional translucent overlay drawn over the sliced surface (e.g. a bronze or slate wash).
    /// </summary>
    public IBrush? TintOverlay
    {
        get => GetValue(TintOverlayProperty);
        set => SetValue(TintOverlayProperty, value);
    }

    /// <summary>
    /// Optional 1px inner rim blended directly over the outer 1px edge of the surface (eliminating double borders).
    /// </summary>
    public IBrush? RimBrush
    {
        get => GetValue(RimBrushProperty);
        set => SetValue(RimBrushProperty, value);
    }

    /// <summary>
    /// Opacity (<c>0..1</c>) of the 1px <c>PaperLight</c> top inner bevel hairline (matching <c>MeitouUiShader</c> Mode 4).
    /// </summary>
    public double TopHighlightOpacity
    {
        get => GetValue(TopHighlightOpacityProperty);
        set => SetValue(TopHighlightOpacityProperty, value);
    }

    /// <summary>
    /// Horizontal 9-slice corner inset in pixels.
    /// </summary>
    public double SliceX
    {
        get => GetValue(SliceXProperty);
        set => SetValue(SliceXProperty, value);
    }

    /// <summary>
    /// Vertical 9-slice corner inset in pixels.
    /// </summary>
    public double SliceY
    {
        get => GetValue(SliceYProperty);
        set => SetValue(SliceYProperty, value);
    }

    /// <summary>
    /// Rounded corner clip applied around the rendered surface.
    /// </summary>
    public CornerRadius CornerRadius
    {
        get => GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    #endregion

    #region Rendering

    /// <inheritdoc/>
    public override void Render(DrawingContext context)
    {
        double w = Bounds.Width;
        double h = Bounds.Height;
        if (w <= 0 || h <= 0) return;

        var dst = new Rect(0, 0, w, h);
        var rounded = new RoundedRect(dst, CornerRadius.TopLeft, CornerRadius.TopRight, CornerRadius.BottomRight, CornerRadius.BottomLeft);
        using var clip = context.PushClip(rounded);

        if (Source is { PixelSize: { Width: > 0, Height: > 0 } } bitmap) DrawNineSlice(context, bitmap, w, h);
        else if (FallbackBrush is { } fallback) context.DrawRectangle(fallback, null, dst);

        if (TintOverlay is { } overlay) context.DrawRectangle(overlay, null, dst);

        if (TopHighlightOpacity > 0.001 && w > 4 && h > 2)
        {
            byte alpha = (byte)Math.Clamp((int)Math.Round(TopHighlightOpacity * 255), 0, 255);
            var sheen = new SolidColorBrush(Color.FromArgb(alpha, TopHighlightColor.R, TopHighlightColor.G, TopHighlightColor.B));
            context.FillRectangle(sheen, new Rect(1, 1, Math.Max(0, w - 2), 1));
        }

        if (RimBrush is { } rim)
        {
            var inset = new Rect(0.5, 0.5, Math.Max(0, w - 1), Math.Max(0, h - 1));
            var insetRound = new RoundedRect(inset,
                Math.Max(0, CornerRadius.TopLeft - 0.5), Math.Max(0, CornerRadius.TopRight - 0.5),
                Math.Max(0, CornerRadius.BottomRight - 0.5), Math.Max(0, CornerRadius.BottomLeft - 0.5));
            context.DrawRectangle(null, new Pen(rim, 1), insetRound);
        }
    }

    /// <summary>
    /// Draws <paramref name="bitmap"/> split into 3x3 regions preserving its corner borders.
    /// </summary>
    void DrawNineSlice(DrawingContext context, Bitmap bitmap, double dstW, double dstH)
    {
        double srcW = bitmap.PixelSize.Width;
        double srcH = bitmap.PixelSize.Height;
        double sx = Math.Clamp(SliceX, 0, srcW * 0.45);
        double sy = Math.Clamp(SliceY, 0, srcH * 0.45);
        double dx = Math.Min(sx, dstW * 0.5);
        double dy = Math.Min(sy, dstH * 0.5);

        Span<double> srcXs = [0, sx, srcW - sx, srcW];
        Span<double> srcYs = [0, sy, srcH - sy, srcH];
        Span<double> dstXs = [0, dx, dstW - dx, dstW];
        Span<double> dstYs = [0, dy, dstH - dy, dstH];

        for (int row = 0; row < 3; row++)
        {
            double sh = srcYs[row + 1] - srcYs[row];
            double dh = dstYs[row + 1] - dstYs[row];
            if (sh <= 0 || dh <= 0) continue;

            for (int col = 0; col < 3; col++)
            {
                double sw = srcXs[col + 1] - srcXs[col];
                double dw = dstXs[col + 1] - dstXs[col];
                if (sw <= 0 || dw <= 0) continue;

                var sRect = new Rect(srcXs[col], srcYs[row], sw, sh);
                var dRect = new Rect(dstXs[col], dstYs[row], dw, dh);
                context.DrawImage(bitmap, sRect, dRect);
            }
        }
    }

    #endregion
}

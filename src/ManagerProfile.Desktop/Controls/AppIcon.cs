using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using ManagerProfile.Desktop.ViewModels;

namespace ManagerProfile.Desktop.Controls;

/// <summary>
/// Renders catalog icon geometry the way the approved web demo draws it:
/// line icons are stroked (round caps/joins, transparent fill), while a small
/// set of solid glyphs (play/stop, overflow dots, OS logos) is filled.
/// Avalonia's <see cref="PathIcon"/> only fills, which turned every stroke
/// icon in the catalog into a solid black blob, so views must use this
/// control instead of <see cref="PathIcon"/> for catalog geometry.
/// Foreground inherits through <see cref="TextElement.ForegroundProperty"/>,
/// so an icon inside a button follows the button's foreground (including
/// active/hover states) unless a brush is set explicitly.
/// </summary>
public sealed class AppIcon : Control
{
    public static readonly StyledProperty<string?> DataProperty =
        AvaloniaProperty.Register<AppIcon, string?>(nameof(Data));

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner<AppIcon>();

    /// <summary>Forces fill (true) or stroke (false); null = auto by geometry.</summary>
    public static readonly StyledProperty<bool?> IsFilledProperty =
        AvaloniaProperty.Register<AppIcon, bool?>(nameof(IsFilled));

    /// <summary>Stroke width in view-box units (24-unit grid by default).</summary>
    public static readonly StyledProperty<double> StrokeThicknessProperty =
        AvaloniaProperty.Register<AppIcon, double>(nameof(StrokeThickness), 1.8);

    /// <summary>Coordinate grid the geometry was authored on (24, or 64 for illustrations).</summary>
    public static readonly StyledProperty<double> ViewBoxSizeProperty =
        AvaloniaProperty.Register<AppIcon, double>(nameof(ViewBoxSize), 24d);

    private static readonly HashSet<string> FilledGeometries = new(StringComparer.Ordinal)
    {
        AppIconCatalog.Play,
        AppIconCatalog.Stop,
        AppIconCatalog.MoreVertical,
        AppIconCatalog.OsWindows,
        AppIconCatalog.OsMacOs,
        AppIconCatalog.OsLinux,
        AppIconCatalog.OsAndroid,
        AppIconCatalog.OsIos,
    };

    private string? _parsedData;
    private StreamGeometry? _geometry;

    static AppIcon()
    {
        AffectsRender<AppIcon>(DataProperty, ForegroundProperty, IsFilledProperty,
            StrokeThicknessProperty, ViewBoxSizeProperty);
    }

    public string? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public bool? IsFilled
    {
        get => GetValue(IsFilledProperty);
        set => SetValue(IsFilledProperty, value);
    }

    public double StrokeThickness
    {
        get => GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    public double ViewBoxSize
    {
        get => GetValue(ViewBoxSizeProperty);
        set => SetValue(ViewBoxSizeProperty, value);
    }

    /// <summary>Auto fill/stroke decision, kept testable without a render surface.</summary>
    public static bool IsFilledByDefault(string? data) =>
        data is not null && FilledGeometries.Contains(data);

    public bool ResolvedIsFilled => IsFilled ?? IsFilledByDefault(Data);

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        if (string.IsNullOrWhiteSpace(Data) || Bounds.Width <= 0 || Bounds.Height <= 0)
        {
            return;
        }

        if (!string.Equals(_parsedData, Data, StringComparison.Ordinal))
        {
            _parsedData = Data;
            _geometry = StreamGeometry.Parse(Data);
        }

        if (_geometry is null)
        {
            return;
        }

        var brush = Foreground ?? Brushes.Black;
        var viewBox = ViewBoxSize > 0 ? ViewBoxSize : 24d;
        var scale = Math.Min(Bounds.Width, Bounds.Height) / viewBox;
        var offsetX = (Bounds.Width - (viewBox * scale)) / 2;
        var offsetY = (Bounds.Height - (viewBox * scale)) / 2;

        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(offsetX, offsetY)))
        {
            if (ResolvedIsFilled)
            {
                context.DrawGeometry(brush, null, _geometry);
            }
            else
            {
                var pen = new Pen(brush, StrokeThickness, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
                context.DrawGeometry(null, pen, _geometry);
            }
        }
    }
}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using MpcOrderManager.Models;
using Windows.Foundation;

namespace MpcOrderManager.Views;

/// <summary>
/// One trimmed card face. Full-bleed artwork is sized from MPC's canonical 816x1110 canvas and
/// clipped to its centered 744x1038 trim rectangle.
/// </summary>
public sealed partial class CardImage : UserControl
{
    public static readonly DependencyProperty CardWidthProperty =
        DependencyProperty.Register(nameof(CardWidth), typeof(double), typeof(CardImage),
            new PropertyMetadata(196.0, OnGeometryChanged));

    public static readonly DependencyProperty CardHeightProperty =
        DependencyProperty.Register(nameof(CardHeight), typeof(double), typeof(CardImage),
            new PropertyMetadata(273.5, OnGeometryChanged));

    public static readonly DependencyProperty CardCornerRadiusProperty =
        DependencyProperty.Register(nameof(CardCornerRadius), typeof(CornerRadius), typeof(CardImage),
            new PropertyMetadata(new CornerRadius(9)));

    public static readonly DependencyProperty ImageSourceProperty =
        DependencyProperty.Register(nameof(ImageSource), typeof(ImageSource), typeof(CardImage),
            new PropertyMetadata(null));

    public static readonly DependencyProperty IsLoadingProperty =
        DependencyProperty.Register(nameof(IsLoading), typeof(bool), typeof(CardImage),
            new PropertyMetadata(false));

    public static readonly DependencyProperty IsFailedProperty =
        DependencyProperty.Register(nameof(IsFailed), typeof(bool), typeof(CardImage),
            new PropertyMetadata(false, OnGeometryChanged));

    public CardImage()
    {
        InitializeComponent();
    }

    public double CardWidth
    {
        get => (double)GetValue(CardWidthProperty);
        set => SetValue(CardWidthProperty, value);
    }

    public double CardHeight
    {
        get => (double)GetValue(CardHeightProperty);
        set => SetValue(CardHeightProperty, value);
    }

    public CornerRadius CardCornerRadius
    {
        get => (CornerRadius)GetValue(CardCornerRadiusProperty);
        set => SetValue(CardCornerRadiusProperty, value);
    }

    public ImageSource? ImageSource
    {
        get => (ImageSource?)GetValue(ImageSourceProperty);
        set => SetValue(ImageSourceProperty, value);
    }

    public bool IsLoading
    {
        get => (bool)GetValue(IsLoadingProperty);
        set => SetValue(IsLoadingProperty, value);
    }

    public bool IsFailed
    {
        get => (bool)GetValue(IsFailedProperty);
        set => SetValue(IsFailedProperty, value);
    }

    public double FullBleedDisplayWidth =>
        CardWidth * MpcCardDimensions.FullBleedToTrimWidth;

    public double FullBleedDisplayHeight =>
        CardHeight * MpcCardDimensions.FullBleedToTrimHeight;

    public Rect ClipRect => new(0, 0, CardWidth, CardHeight);

    public double SpinnerSize => Math.Min(CardWidth, CardHeight) * 0.14;

    public Visibility FailedVisibility => IsFailed ? Visibility.Visible : Visibility.Collapsed;

    private static void OnGeometryChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // CenterX/CenterY/ClipRect/SpinnerSize are derived from CardWidth/CardHeight but aren't
        // themselves dependency properties (nothing outside this control binds to them with
        // Mode=OneWay against a settable source), so x:Bind's generated code re-evaluates them
        // only when told to.
        var control = (CardImage)d;
        control.Bindings.Update();
    }
}

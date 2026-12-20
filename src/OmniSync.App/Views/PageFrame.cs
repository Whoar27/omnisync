using System.Windows;
using System.Windows.Controls;

namespace OmniSync.App.Views;

/// <summary>
/// Marco común de las pantallas: título y descripción fijos arriba, el contenido en medio
/// (cada pantalla decide si se desplaza) y el pie solo si hay acciones.
/// </summary>
public sealed class PageFrame : ContentControl
{
    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(PageFrame), new PropertyMetadata(""));

    public static readonly DependencyProperty DescriptionProperty =
        DependencyProperty.Register(nameof(Description), typeof(string), typeof(PageFrame), new PropertyMetadata(""));

    public static readonly DependencyProperty ActionsProperty =
        DependencyProperty.Register(nameof(Actions), typeof(object), typeof(PageFrame), new PropertyMetadata(null));

    static PageFrame() => DefaultStyleKeyProperty.OverrideMetadata(typeof(PageFrame), new FrameworkPropertyMetadata(typeof(PageFrame)));

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Description
    {
        get => (string)GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    /// <summary>Los botones del pie; sin ellos, el pie no aparece.</summary>
    public object? Actions
    {
        get => GetValue(ActionsProperty);
        set => SetValue(ActionsProperty, value);
    }
}

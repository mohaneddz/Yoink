using System.Windows;
using System.Windows.Controls;

namespace Yoink.Presentation.Controls;

/// <summary>
/// Shows one page at a time and keeps the others alive but collapsed. Returning to a page only flips its
/// visibility, so its controls, scroll position and images are reused instead of being built again.
/// </summary>
public sealed class PageHost : Grid
{
    public static readonly DependencyProperty PageProperty = DependencyProperty.Register(
        nameof(Page), typeof(object), typeof(PageHost), new PropertyMetadata(null, OnPageChanged));

    private readonly Dictionary<object, ContentPresenter> _presenters = new(ReferenceEqualityComparer.Instance);

    public object? Page
    {
        get => GetValue(PageProperty);
        set => SetValue(PageProperty, value);
    }

    /// <summary>Builds a page's controls ahead of its first visit.</summary>
    public void Prepare(object page) => PresenterFor(page).ApplyTemplate();

    private ContentPresenter PresenterFor(object page)
    {
        if (_presenters.TryGetValue(page, out var existing)) return existing;
        var presenter = new ContentPresenter { Content = page, Visibility = Visibility.Collapsed };
        _presenters[page] = presenter;
        Children.Add(presenter);
        return presenter;
    }

    private static void OnPageChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var host = (PageHost)sender;
        if (args.OldValue is { } old && host._presenters.TryGetValue(old, out var previous))
            previous.Visibility = Visibility.Collapsed;
        if (args.NewValue is { } page) host.PresenterFor(page).Visibility = Visibility.Visible;
    }
}

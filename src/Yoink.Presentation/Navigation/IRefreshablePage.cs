namespace Yoink.Presentation.Navigation;

/// <summary>A page that checks for newer data when the user comes back to it.</summary>
public interface IRefreshablePage
{
    Task RefreshIfChangedAsync();
}

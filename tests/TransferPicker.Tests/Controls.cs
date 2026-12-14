// Offline event doubles. Text assignment and delivery of TextChanged are
// independent, as are button confirmation and completion of ShowAsync.
using Windows.System;
namespace Windows.System { public enum VirtualKey { Up, Down, Enter } }
namespace Windows.UI
{
    public record Color(byte A, byte R, byte G, byte B)
    {
        public static Color FromArgb(byte a, byte r, byte g, byte b) => new(a, r, g, b);
    }
}
namespace Microsoft.UI.Xaml.Media
{
    public abstract class ImageSource { }
    public record SolidColorBrush(global::Windows.UI.Color Color);
}
namespace Microsoft.UI.Xaml
{
    public class RoutedEventArgs { }
    public enum Visibility { Visible, Collapsed }
    public enum TextWrapping { Wrap }
    public enum FocusState { Programmatic }
    public class DataTemplate { }
}
namespace Microsoft.UI.Xaml.Controls
{
    public enum ContentDialogButton { None, Primary, Secondary, Close }
    public enum ContentDialogResult { None, Primary, Secondary }
    public enum ListViewSelectionMode { Single }
    public class KeyArgs(VirtualKey key) { public VirtualKey Key = key; public bool Handled; }
    public class ItemArgs(object item) { public object ClickedItem = item; }
    public class ClickArgs { public bool Cancel; }
    public class StackPanel
    {
        public int Spacing;
        public List<object> Children = [];
        public Dictionary<string, object> Resources = new() { ["TransferTargetTemplate"] = new DataTemplate() };
    }
    public class TextBlock { public string Text = ""; public Visibility Visibility; public TextWrapping TextWrapping; }
    public class TextBox
    {
        public string Text = "", Header = "", PlaceholderText = "";
        public bool IsSpellCheckEnabled, Focused, AllSelected;
        public int MaxLength;
        public event Action<TextBox, KeyArgs>? PreviewKeyDown;
        public event Action<TextBox, RoutedEventArgs>? TextChanged;
        public void Focus(FocusState state) => Focused = true;
        public void SelectAll() => AllSelected = true;
        public void DeliverChange() => TextChanged?.Invoke(this, new());
        public void Type(string text) { Text = text; DeliverChange(); }
        public void Press(VirtualKey key)
        {
            var args = new KeyArgs(key);
            PreviewKeyDown?.Invoke(this, args);
            if (!args.Handled) throw new Exception($"Key {key} unhandled");
        }
    }
    public class ListView
    {
        public object[] ItemsSource = [];
        public DataTemplate? ItemTemplate;
        public Visibility Visibility;
        public ListViewSelectionMode SelectionMode;
        public bool IsItemClickEnabled;
        public int MaxHeight, SelectedIndex = -1;
        public object? SelectedItem => SelectedIndex < 0 ? null : ItemsSource[SelectedIndex];
        public event Action<ListView, ItemArgs>? ItemClick;
        public void Click(object item)
        {
            if (!IsItemClickEnabled) throw new Exception("Click disabled");
            ItemClick?.Invoke(this, new(item));
        }
        public object? Scrolled;
        public void ScrollIntoView(object item) => Scrolled = item;
    }
    public class ContentDialog(StackPanel form, string primary)
    {
        public string PrimaryButtonText = primary, SecondaryButtonText = "";
        public ContentDialogButton DefaultButton = ContentDialogButton.Primary;
        public bool IsPrimaryButtonEnabled, IsSecondaryButtonEnabled;
        public TextBox Field => form.Children.OfType<TextBox>().Single();
        public ListView List => form.Children.OfType<ListView>().Single();
        public TextBlock Hint => form.Children.OfType<TextBlock>().Single();
        public event Action<ContentDialog, RoutedEventArgs>? Opened;
        public event Action<ContentDialog, ClickArgs>? PrimaryButtonClick, SecondaryButtonClick;
        private readonly TaskCompletionSource<ContentDialogResult> done = new();
        public Task<ContentDialogResult> ShowAsync() { Opened?.Invoke(this, new()); return done.Task; }
        public void Hide() => done.TrySetResult(ContentDialogResult.None);
        public bool Click(bool consult, Action? beforeCompletion = null)
        {
            if (!(consult ? IsPrimaryButtonEnabled : IsSecondaryButtonEnabled)) return false;
            var args = new ClickArgs();
            if (consult) PrimaryButtonClick?.Invoke(this, args);
            else SecondaryButtonClick?.Invoke(this, args);
            if (args.Cancel) return false;
            beforeCompletion?.Invoke();
            return done.TrySetResult(consult ? ContentDialogResult.Primary : ContentDialogResult.Secondary);
        }
    }
}

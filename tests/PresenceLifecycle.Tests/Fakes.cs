using Fonado.Windows.Accounts;
using Fonado.Windows.Telephony;
using Fonado.Windows.Desktop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Windowing;
using Microsoft.UI.Dispatching;
namespace Windows.UI
{
    public record Color(byte A, byte R, byte G, byte B)
    {
        public static Color FromArgb(byte a, byte r, byte g, byte b) => new(a, r, g, b);
        public string Hex => $"#{R:X2}{G:X2}{B:X2}";
    }
}
namespace Microsoft.UI.Xaml.Media
{
    public record SolidColorBrush(global::Windows.UI.Color Color);
    public class ImageSource;
}
namespace Microsoft.UI.Xaml
{
    public enum Visibility { Visible, Collapsed }
    public enum WindowActivationState { Deactivated, PointerActivated }
    public record ActivationArgs(WindowActivationState WindowActivationState);
    public class RoutedEventArgs;
    public class Control
    {
        public object? ItemsSource, SelectedItem, Content;
        public string Text = "";
        public bool IsEnabled, IsOpen;
        public Visibility Visibility;
    }
}
namespace Microsoft.UI.Windowing
{
    public enum OverlappedPresenterState { Restored, Minimized }
    public class OverlappedPresenter { public OverlappedPresenterState State; }
    public class TestWindow { public bool IsVisible = true; public OverlappedPresenter Presenter = new(); }
}
namespace Microsoft.UI.Dispatching
{
    public class DispatcherQueue
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<Action> callbacks = new();
        public DispatcherQueueTimer CreateTimer() => new();
        public bool TryEnqueue(Action callback) { callbacks.Enqueue(callback); return true; }
        public void Drain() { while (callbacks.TryDequeue(out var callback)) callback(); }
    }
    public class DispatcherQueueTimer
    {
        public TimeSpan Interval;
        public bool IsRunning;
        public event Action<object, object>? Tick;
        public void Start() => IsRunning = true;
        public void Stop() => IsRunning = false;
        public void Fire() { if (IsRunning) Tick?.Invoke(this, new object()); }
    }
}
namespace Fonado.Windows
{
    sealed class FakeEngine
    {
        public Task ValidateCallPullAudioAsync(CancellationToken ct) => Task.CompletedTask;
        public Task PullCallAsync(CallPullGrant grant, CancellationToken ct) => throw new InvalidOperationException();
    }
    sealed class FakeAccount
    {
        public bool SignedIn = true;
        public int SessionGeneration = 1, Polls;
        public CancellationToken LastToken;
        public Func<Task<PresenceSnapshot>> Next = () => throw new InvalidOperationException();
        public TaskCompletionSource<CallPullGrant> Pull = new();
        public Task<CallPullGrant> RequestCallPullAsync(string tenant, CallPullOffer offer, CancellationToken ct) => Pull.Task;
        public Task<TeamSnapshot> GetTeamAsync(string tenant, string user, CancellationToken ct) => throw new InvalidOperationException();
        public Task<PresenceSnapshot> GetPresenceAsync(string tenant, string user, CancellationToken ct)
        {
            Polls++; LastToken = ct;
            return Next();
        }
    }
    public sealed partial class MainWindow
    {
        private readonly DispatcherQueue DispatcherQueue = new();
        private readonly TestWindow AppWindow = new();
        private event Action<object, ActivationArgs>? Activated;
        private readonly FakeAccount account = new();
        private readonly FakeEngine? engine = new();
        private readonly SipSnapshot snapshot = new(true, false, false, false, "", "");
        private readonly string activeTenant = "test", accountId = "me", microsoftCompany = "", microsoftOwner = "";
        private readonly object? operation = null, microsoftPolicy = null, favoritesStore = null;
        private readonly Action? refreshTransferDialog = null;
        private CancellationTokenSource? callDirectoryRequest { get; set; }
        private readonly bool previewMode = false, closed = false, closingWithEngine = false,
            modalOpen = false, callActionPending = false, audioDialogOpen = false, quitDialogOpen = false;
        private readonly Control TeamPanel = new(), FavoritesPanel = new(),
            TeamList = new(), TeamMessage = new(), FavoriteSections = new(),
            NoFavorites = new(), AddFavoriteButton = new(), AddFavoriteGroupButton = new(), FavoriteOrderHint = new(),
            TeamPresenceStatus = new(), TeamDetailPresence = new(), CallPullButton = new(), CallPullPanel = new(),
            CallPullCaption = new(), Notice = new();
        private readonly List<Favorite> favorites = [new("team:test:other", "Other", "123")];
        private readonly List<FavoriteGroup> favoriteGroups = [];
        private FavoriteListItem[] favoriteRows = [];
        private TeamSnapshot? teamSnapshot = new() { TenantId = "test", SelfUserId = "me", Revision = 1,
            Members = [new() { Id = "other", Name = "Other", Number = "123" }, new() { Id = "me", Name = "Self", Number = "124" }] };
        private readonly ContactRow[] contacts = [], outlookContacts = [];
        private void CheckWindowsContactAccess() {}
        private void StopMicrophoneMeter() {}
        private void StopSpeakerTest() {}
        private void ShowNotice(string message) {}
        private void RefreshPeerDisplay() {}
        private void RefreshAddressBookHistoryNames() {}
        private AddressBookDirectorySession? addressBookDirectory;
        private bool AddressBookIncomingEnabled => addressBookDirectory?.CanResolveIncoming == true;
        private bool AddressBookContextIsCurrent(long epoch, string owner, string tenant) =>
            account.SignedIn && owner == accountId && tenant == activeTenant && addressBookDirectory?.Epoch == epoch;
        private void RenderTeam() => throw new InvalidOperationException();
        private bool TryApplyDirectory(TeamPresenceState state, TeamSnapshot next) => false;
        private void ResetSession() => throw new InvalidOperationException();
    }
}
namespace Microsoft.UI.Xaml.Controls
{
    public class ListViewBase;
    public record ContainerContentChangingEventArgs(object Item, bool InRecycleQueue = false);
}
namespace Fonado.Windows.Desktop
{
    using Microsoft.UI.Xaml.Media;
    internal static class ProfilePictureImage
    {
        internal static Func<string, Task<ImageSource?>> Decode = _ => throw new InvalidOperationException();
        internal static Task<ImageSource?> FromTeamPictureAsync(string picture, CancellationToken ct) => Decode(picture);
    }
}

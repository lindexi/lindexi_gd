using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using XiaoXiIme.Foundation;
using XiaoXiIme.ImeIpc;

namespace XiaoXiIme.ImeUi.Avalonia;

internal sealed class ProductUiController : IDisposable
{
    private readonly XiaoXiImeIpcClient _client;
    private readonly bool _controlsDemandStart;
    private readonly CandidateDiagnostics? _diagnostics;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _modeTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly StatusBarWindow _bar;
    private readonly TrayIcon _tray;
    private ImeProductSettingsResponse? _state;
    private ImeHostStatus? _host;
    private ProductSettingsWindow? _settings;
    private Window? _about;
    private TextBlock? _aboutText;
    private bool _refreshing, _saving, _disposed, _connected, _temporaryVisible;
    private ImeSaveProductSettingsRequest? _uncertain;
    private ProductSettingsWindow? _uncertainWindow;

    internal ProductUiController(XiaoXiImeIpcOptions options, bool controlsDemandStart, CandidateDiagnostics? diagnostics)
    {
        if (controlsDemandStart) ArgumentNullException.ThrowIfNull(diagnostics);
        _diagnostics = diagnostics;
        _client = new(options);
        _controlsDemandStart = controlsDemandStart;
        _bar = new(this);
        var menu = new NativeMenu();
        AddMenu(menu, LocalizedText.Current.Product.Visible, () => ChangeVisibilityAsync(true));
        AddMenu(menu, LocalizedText.Current.Product.Hide, () => ChangeVisibilityAsync(false));
        AddMenu
        (
            menu, LocalizedText.Current.Product.Settings, () =>
            {
                OpenSettings();
                return Task.CompletedTask;
            }
        );
        AddMenu
        (
            menu, LocalizedText.Current.Product.About, () =>
            {
                OpenAbout();
                return Task.CompletedTask;
            }
        );
        AddMenu
        (
            menu, LocalizedText.Current.Product.Exit, () =>
            {
                Exit();
                return Task.CompletedTask;
            }
        );
        if (CanForceExit)
        {
            AddMenu
            (
                menu, LocalizedText.Current.Product.ForceExit, () =>
                {
                    ForceExit();
                    return Task.CompletedTask;
                }
            );
        }

        using var iconStream = AssetLoader.Open(new Uri("avares://XiaoXiIme.ImeUi.Avalonia/Assets/XiaoXiIme.ico"));
        _tray = new TrayIcon
        {
            Icon = new WindowIcon(iconStream),
            ToolTipText = LocalizedText.Current.Product.Title,
            Menu = menu,
            IsVisible = true
        };
        _tray.Clicked += OnTrayClicked;
        _timer.Tick += OnTick;
        _timer.Start();
        _modeTimer.Tick += (_, _) => UpdateInputMode();
        _modeTimer.Start();
        _bar.ApplyPosition(null);
        _bar.Show();
        UpdateInputMode();
    }

    private static void AddMenu(NativeMenu menu, string label, Func<Task> action)
    {
        var item = new NativeMenuItem(label);
        item.Click += async (_, _) => await action();
        menu.Items.Add(item);
    }

    private async void OnTrayClicked(object? sender, EventArgs e) => await ChangeVisibilityAsync(true);
    private async void OnTick(object? sender, EventArgs e) => await RefreshAsync();

    internal async Task RefreshAsync()
    {
        if (_refreshing || _saving || _disposed)
        {
            return;
        }

        _refreshing = true;
        try
        {
            var state = await _client.GetProductSettingsAsync();
            var host = await _client.GetHostStatusAsync();
            if (_disposed || _saving)
            {
                return;
            }

            _connected = true;
            if (_uncertain is { } pending)
            {
                if (state.HostInstanceId != pending.HostInstanceId)
                {
                    _uncertain = null;
                    _uncertainWindow?.SetBusy(false);
                    _uncertainWindow?.Message(LocalizedText.Current.Product.HostChanged);
                    _uncertainWindow = null;
                }
                else if (state.LastOperationId == pending.OperationId)
                {
                    _uncertain = null;
                    _uncertainWindow?.Saved(state);
                    _uncertainWindow?.SetBusy(false);
                    _uncertainWindow = null;
                }
                else
                {
                    // A read can precede the in-flight commit. Only an idempotent replay resolves it.
                    var confirmation = await _client.SaveProductSettingsAsync(pending);
                    state = await _client.GetProductSettingsAsync();
                    if (_disposed)
                    {
                        return;
                    }

                    _uncertain = null;
                    if (confirmation.Error == ImeProductSettingsError.None &&
                        confirmation.HostInstanceId == state.HostInstanceId &&
                        confirmation.Settings.Revision == state.Settings.Revision)
                    {
                        _uncertainWindow?.Saved(state);
                    }
                    else
                    {
                        _uncertainWindow?.Message
                        (
                            confirmation.Error == ImeProductSettingsError.None
                                ? LocalizedText.Current.Product.Conflict
                                : ProductSettingsWindow.GetErrorText(confirmation.Error)
                        );
                    }

                    _uncertainWindow?.SetBusy(false);
                    _uncertainWindow = null;
                }
            }

            Accept(state, host);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or InvalidOperationException
                                       or System.ComponentModel.Win32Exception)
        {
            if (_disposed)
            {
                return;
            }

            _connected = false;
            _settings?.Message(_uncertain is null ? LocalizedText.Current.Product.Offline : LocalizedText.Current.Product.Uncertain);
            UpdateDisplay();
        }
        finally
        {
            _refreshing = false;
            if (!_disposed)
            {
                _settings?.SetAvailable(_connected && _uncertain is null && !_saving);
            }
        }
    }

    private void Accept(ImeProductSettingsResponse state, ImeHostStatus? host)
    {
        if (_disposed)
        {
            return;
        }

        if (_state is { } previous && previous.HostInstanceId == state.HostInstanceId &&
            previous.Settings.Revision > state.Settings.Revision)
        {
            return;
        }

        _state = state;
        _host = host;
        _settings?.Observe(state);
        _bar.ApplyPosition(state.Settings.StatusBarPosition);
        if (state.Settings.StatusBarVisible || _temporaryVisible || _tray.NativeMenuExporter is null)
        {
            _bar.Show();
        }
        else
        {
            _bar.Hide();
        }

        if (!state.Settings.StatusBarVisible && _tray.NativeMenuExporter is null)
        {
            _settings?.Message(LocalizedText.Current.Product.TrayUnavailable);
        }

        UpdateDisplay();
    }

    private string Summary => !_connected
        ? LocalizedText.Current.Product.Offline
        :
        _host is { IsUsingFallbackDictionary: true } || !string.IsNullOrEmpty(_host?.DictionaryLoadError)
            ?
            LocalizedText.Current.Product.Fallback
            :
            !string.IsNullOrEmpty(_host?.UserDictionaryError)
                ? LocalizedText.Current.Product.UserError
                : LocalizedText.Current.Product.Ready;

    private void UpdateDisplay()
    {
        if (_aboutText is not null)
        {
            _aboutText.Text = Diagnostics();
        }
    }

    private static string VersionText => LocalizedText.Current.Product.Version.ToString
    (
        typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                 ?? LocalizedText.Current.Product.UnknownVersion
    );

    private string Diagnostics() => LocalizedText.Current.Product.DiagnosticSummary.ToString
    (
        VersionText,
        SchemeNames.Get(_connected ? _state?.CurrentInputScheme : null) + " · " + Summary,
        !string.IsNullOrEmpty(_host?.DictionaryLoadError)
            ? LocalizedText.Current.Product.Yes : LocalizedText.Current.Product.No,
        !string.IsNullOrEmpty(_host?.UserDictionaryError)
            ? LocalizedText.Current.Product.Yes : LocalizedText.Current.Product.No,
        ProductSettingsWindow.GetErrorText(_state?.LoadError ?? ImeProductSettingsError.None)
    );

    internal void UpdateInputMode(bool toggle = false)
    {
        if (!_disposed && _bar.IsVisible && OperatingSystem.IsWindows())
        {
            var (mode, canToggle) = ForegroundInputMode.Read(toggle);
            _bar.SetInputMode(mode, canToggle);
        }
    }

    internal bool CanForceExit => OperatingSystem.IsWindows() && _controlsDemandStart;

    internal void Restart()
    {
        if (!OperatingSystem.IsWindows() || !_controlsDemandStart || _disposed ||
            Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;

        try
        {
            var launcher = Environment.ProcessPath;
            if (launcher is null || !ImeHostActivationSettings.IsLocalLauncher(launcher))
            {
                launcher = ImeHostActivationSettings.ReadLauncher();
            }
            if (launcher is null) throw new InvalidOperationException("输入法启动器不可用。");
            var start = new ProcessStartInfo(launcher) { UseShellExecute = false, ArgumentList = { "ui", "--restart" } };
            using var successor = Process.Start(start);
            if (successor is null) throw new InvalidOperationException("输入法重启失败。");
            desktop.Shutdown();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException
                                      or Win32Exception or InvalidOperationException)
        {
            _diagnostics?.WriteError("product-restart-failed", error);
        }
    }

    internal void ForceExit()
    {
        if (!OperatingSystem.IsWindows() || !_controlsDemandStart || _disposed)
        {
            return;
        }

        var owner = _bar.TryGetPlatformHandle()?.Handle ?? 0;
        if (MessageBox(owner, LocalizedText.Current.Product.ForceExitConfirm, LocalizedText.Current.Product.ForceExit, 0x124) != 6)
        {
            return;
        }

        try
        {
            ImeHostActivationSettings.SetSuppressed(true);
            // The installed UI and engine share this process. Applications loading the IME DLL do not.
            using var process = Process.GetCurrentProcess();
            process.Kill();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException
                                      or Win32Exception or InvalidOperationException)
        {
            _diagnostics?.WriteError("product-force-exit-failed", error);
            MessageBox(owner, LocalizedText.Current.Product.ForceExitFailed, LocalizedText.Current.Product.ForceExit, 0x10);
        }
    }

    [DllImport("user32.dll", EntryPoint = "MessageBoxW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBox(nint owner, string text, string caption, uint type);

    internal void Exit()
    {
        if (OperatingSystem.IsWindows() && _controlsDemandStart)
        {
            ImeHostActivationSettings.SetSuppressed(true);
        }

        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
        }
        else
        {
            Dispose();
        }
    }

    internal void OpenSettings()
    {
        if (_disposed)
        {
            return;
        }

        if (_settings is null)
        {
            _settings = new(this);
            _settings.Closed += (_, _) => _settings = null;
            if (_state is not null)
            {
                _settings.Observe(_state);
            }

            _settings.SetAvailable(_connected && _uncertain is null);
        }

        _settings.Show();
        _settings.Activate();
    }

    internal void OpenAbout()
    {
        if (_disposed)
        {
            return;
        }

        if (_about is null)
        {
            _about = new Window { Title = LocalizedText.Current.Product.About, Width = 460, Height = 340 };
            var panel = new StackPanel { Margin = new Thickness(20), Spacing = 12 };
            panel.Children.Add(new TextBlock { Text = LocalizedText.Current.Product.Title, FontSize = 22 });
            panel.Children.Add
                (new TextBlock { Text = LocalizedText.Current.Product.Attribution.ToString(ImeAboutState.SeWzc.SourceName) });
            panel.Children.Add
            (
                new TextBlock
                {
                    Text = VersionText,
                    TextWrapping = TextWrapping.Wrap
                }
            );
            _aboutText = new TextBlock { Text = Diagnostics(), TextWrapping = TextWrapping.Wrap };
            panel.Children.Add(new Expander { Header = LocalizedText.Current.Product.Diagnostics, Content = _aboutText });
            var copy = new Button { Content = LocalizedText.Current.Product.Copy };
            copy.Click += async (_, _) =>
            {
                if (_about?.Clipboard is { } clipboard)
                {
                    await clipboard.SetTextAsync(Diagnostics());
                }
            };
            panel.Children.Add(copy);
            _about.Content = panel;
            _about.Closed += (_, _) =>
            {
                _about = null;
                _aboutText = null;
            };
        }

        _about.Show();
        _about.Activate();
    }

    internal async Task<bool> SaveAsync
        (ImeProductSettingsResponse baseline, ImeProductSettings draft, ProductSettingsWindow? submittingWindow = null)
    {
        if (_disposed || _saving || !_connected || _uncertain is not null)
        {
            return false;
        }

        var request = new ImeSaveProductSettingsRequest
            (baseline.HostInstanceId, Guid.NewGuid(), baseline.Settings.Revision, draft);
        _saving = true;
        _settings?.SetBusy(true);
        _settings?.Message(LocalizedText.Current.Product.Saving);
        try
        {
            var response = await _client.SaveProductSettingsAsync(request);
            if (_disposed)
            {
                return false;
            }

            if (response.Error != ImeProductSettingsError.None)
            {
                _settings?.Message(ProductSettingsWindow.GetErrorText(response.Error));
                return false;
            }

            _temporaryVisible = false;
            var latest = await _client.GetProductSettingsAsync();
            if (_disposed)
            {
                return false;
            }

            if (latest.HostInstanceId == response.HostInstanceId &&
                latest.Settings.Revision == response.Settings.Revision)
            {
                submittingWindow?.Saved(latest);
            }
            else
            {
                submittingWindow?.Message(LocalizedText.Current.Product.Conflict);
                Accept(latest, _host);
                return false;
            }

            Accept(latest, _host);
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or InvalidOperationException
                                       or System.ComponentModel.Win32Exception)
        {
            if (_disposed)
            {
                return false;
            }

            _uncertain = request;
            _uncertainWindow = submittingWindow;
            _settings?.Message(LocalizedText.Current.Product.Uncertain);
            return false;
        }
        finally
        {
            _saving = false;
            if (!_disposed)
            {
                _settings?.SetBusy(_uncertain is not null);
                _settings?.SetAvailable(_connected && _uncertain is null);
            }
        }
    }

    internal async Task ChangeVisibilityAsync(bool visible)
    {
        if (_disposed)
        {
            return;
        }

        if (visible)
        {
            _temporaryVisible = true;
            _bar.Show();
            UpdateInputMode();
        }

        if (_state is { } state)
        {
            await SaveAsync(state, state.Settings with { StatusBarVisible = visible });
        }
    }

    internal async Task SavePositionAsync()
    {
        if (_state is { } state)
        {
            var saved = await SaveAsync
                (state, state.Settings with { StatusBarPosition = new(_bar.Position.X, _bar.Position.Y) });
            if (!saved && !_disposed)
            {
                _bar.ApplyPosition(state.Settings.StatusBarPosition, force: true);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer.Stop();
        _modeTimer.Stop();
        _timer.Tick -= OnTick;
        _tray.Clicked -= OnTrayClicked;
        _tray.Dispose();
        _settings?.SetBusy(false);
        _settings?.Close();
        _about?.Close();
        _bar.Close();
        _client.Dispose();
    }
}
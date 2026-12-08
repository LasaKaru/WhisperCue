using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HelaO2WhisperCue.Models;
using HelaO2WhisperCue.Native;
using HelaO2WhisperCue.ViewModels;

namespace HelaO2WhisperCue;

public partial class MainWindow : Window
{
    private const double StackedLayoutWidth = 680;

    private readonly MainViewModel _vm;
    private readonly AppSettings _settings;
    private readonly WindowStealthHelper _stealth;
    private readonly DispatcherTimer _teleprompterTimer;
    private bool _closingHandled;
    private (bool Stacked, bool Compact)? _layout;
    private int _lastQuickLength;

    /// <summary>Started with --screenshot: renders demo screens to PNG and exits, without touching user settings.</summary>
    public string? ScreenshotDirectory { get; init; }

    public MainWindow(MainViewModel viewModel, AppSettings settings)
    {
        InitializeComponent();
        _vm = viewModel;
        _settings = settings;
        DataContext = _vm;
        _stealth = new WindowStealthHelper(this);

        RestoreWindowBounds(settings);

        SourceInitialized += OnSourceInitialized;
        SizeChanged += (_, _) => UpdateResponseLayout();
        Loaded += OnLoaded;
        Closing += OnClosing;
        _vm.PropertyChanged += OnViewModelPropertyChanged;

        // Teleprompter: scroll the QUICK answer slowly so it can be read at speaking pace.
        _teleprompterTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(40) };
        _teleprompterTimer.Tick += (_, _) =>
        {
            if (!_vm.Teleprompter || QuickBox.ExtentHeight <= QuickBox.ViewportHeight) return;
            QuickBox.ScrollToVerticalOffset(QuickBox.VerticalOffset + 0.45 * _vm.TeleprompterSpeed);
        };
        _teleprompterTimer.Start();
        QuickBox.TextChanged += (_, _) =>
        {
            // A new answer started: back to the top.
            if (QuickBox.Text.Length < _lastQuickLength) QuickBox.ScrollToHome();
            _lastQuickLength = QuickBox.Text.Length;
        };
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateResponseLayout();
        if (ScreenshotDirectory is not null)
        {
            _ = CaptureScreenshotsAsync(ScreenshotDirectory);
            return;
        }
        if (_settings.ShowSplash) PlaySplash();
    }

    /// <summary>HelaO2 splash: logo card fades out after a moment.</summary>
    private void PlaySplash()
    {
        Splash.Visibility = Visibility.Visible;
        Splash.Opacity = 1;
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(450))
        {
            BeginTime = TimeSpan.FromMilliseconds(1300),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
        };
        fade.Completed += (_, _) => Splash.Visibility = Visibility.Collapsed;
        Splash.BeginAnimation(OpacityProperty, fade);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _stealth.Attach();
        ApplyCaptureProtection();
        ApplyTaskbarVisibility();

        var failures = new List<string>();
        Register(ModifierKeys.Control | ModifierKeys.Shift, Key.H, "Ctrl+Shift+H", TogglePanicHide, failures);
        Register(ModifierKeys.Control | ModifierKeys.Shift, Key.Space, "Ctrl+Shift+Space", () => Execute(_vm.TriggerNowCommand), failures);
        Register(ModifierKeys.Control | ModifierKeys.Shift, Key.L, "Ctrl+Shift+L", () => Execute(_vm.ToggleListeningCommand), failures);
        Register(ModifierKeys.Control | ModifierKeys.Shift, Key.K, "Ctrl+Shift+K", () => _vm.IsClickThrough = !_vm.IsClickThrough, failures);
        if (failures.Count > 0)
            _vm.StatusDetail = $"Hotkey already used by another app: {string.Join(", ", failures)}";
    }

    private void Register(ModifierKeys modifiers, Key key, string label, Action action, List<string> failures)
    {
        if (!_stealth.RegisterGlobalHotKey(modifiers, key, action, out _)) failures.Add(label);
    }

    private static void Execute(System.Windows.Input.ICommand command)
    {
        if (command.CanExecute(null)) command.Execute(null);
    }

    /// <summary>Ctrl+Shift+H: hide instantly / bring back on top.</summary>
    private void TogglePanicHide()
    {
        if (IsVisible)
        {
            Hide();
            return;
        }

        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        // Re-apply in case Windows reset the affinity or tool-window style while hidden.
        ApplyCaptureProtection();
        ApplyTaskbarVisibility();
        Topmost = false;
        Topmost = _vm.IsTopmost;
        Activate();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.IsInvisible):
                ApplyCaptureProtection();
                break;
            case nameof(MainViewModel.HideFromTaskbar):
                ApplyTaskbarVisibility();
                break;
            case nameof(MainViewModel.IsSetupOpen):
            case nameof(MainViewModel.CompactMode):
                UpdateResponseLayout();
                break;
            case nameof(MainViewModel.IsClickThrough):
                if (_stealth.IsAttached) _stealth.SetClickThrough(_vm.IsClickThrough);
                break;
        }
    }

    private void ApplyCaptureProtection()
    {
        if (!_stealth.IsAttached) return;
        var result = _stealth.SetExcludeFromCapture(_vm.IsInvisible);
        _vm.CaptureProtectionText = result switch
        {
            CaptureProtectionResult.Excluded => "● hidden from screen share",
            CaptureProtectionResult.BlackedOut => "◐ shows as black box (needs Win10 2004+)",
            CaptureProtectionResult.Disabled => "○ VISIBLE in screen share",
            _ => "⚠ capture protection failed",
        };
    }

    private void ApplyTaskbarVisibility()
    {
        if (!_stealth.IsAttached) return;
        ShowInTaskbar = !_vm.HideFromTaskbar;
        _stealth.SetHideFromAltTab(_vm.HideFromTaskbar);
    }

    /// <summary>Side-by-side cards on wide windows, stacked on narrow ones; compact mode shows QUICK only.</summary>
    private void UpdateResponseLayout()
    {
        bool stacked = ActualWidth > 0 && ActualWidth < StackedLayoutWidth;
        bool compact = _vm.CompactMode;
        if (_layout == (stacked, compact)) return;
        _layout = (stacked, compact);

        DeepCard.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        if (compact)
        {
            QuickColumn.Width = new GridLength(1, GridUnitType.Star);
            GapColumn.Width = new GridLength(0);
            DeepColumn.Width = new GridLength(0);
            QuickRow.Height = new GridLength(1, GridUnitType.Star);
            GapRow.Height = new GridLength(0);
            DeepRow.Height = new GridLength(0);
        }
        else if (stacked)
        {
            QuickColumn.Width = new GridLength(1, GridUnitType.Star);
            GapColumn.Width = new GridLength(0);
            DeepColumn.Width = new GridLength(0);
            QuickRow.Height = new GridLength(1, GridUnitType.Star);
            GapRow.Height = new GridLength(8);
            DeepRow.Height = new GridLength(1.3, GridUnitType.Star);
            Grid.SetRow(DeepCard, 2);
            Grid.SetColumn(DeepCard, 0);
        }
        else
        {
            QuickColumn.Width = new GridLength(1, GridUnitType.Star);
            GapColumn.Width = new GridLength(8);
            DeepColumn.Width = new GridLength(1, GridUnitType.Star);
            QuickRow.Height = new GridLength(1, GridUnitType.Star);
            GapRow.Height = new GridLength(0);
            DeepRow.Height = new GridLength(0);
            Grid.SetRow(DeepCard, 0);
            Grid.SetColumn(DeepCard, 2);
        }
    }

    private void RestoreWindowBounds(AppSettings settings)
    {
        Width = settings.WindowWidth;
        Height = settings.WindowHeight;

        if (double.IsFinite(settings.WindowLeft) && double.IsFinite(settings.WindowTop))
        {
            // Only restore if the saved position is still on a connected screen.
            var virtualScreen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            var titleArea = new Rect(settings.WindowLeft, settings.WindowTop, Math.Min(200, Width), 40);
            if (virtualScreen.IntersectsWith(titleArea))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = settings.WindowLeft;
                Top = settings.WindowTop;
                return;
            }
        }

        // Default: top-right corner of the primary work area.
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = SystemParameters.WorkArea.Right - Width - 24;
        Top = SystemParameters.WorkArea.Top + 24;
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && IsInteractive(source)) return;
        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            return;
        }
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try
            {
                DragMove();
            }
            catch (InvalidOperationException)
            {
                // Mouse was released before the drag started.
            }
        }
    }

    private static bool IsInteractive(DependencyObject element)
    {
        for (var current = element; current is not null; current = System.Windows.Media.VisualTreeHelper.GetParent(current))
        {
            if (current is System.Windows.Controls.Primitives.ButtonBase or Slider or TextBox) return true;
            if (current is Window) break;
        }
        return false;
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_closingHandled) return;
        if (ScreenshotDirectory is not null) return; // demo run: never save over the user's settings

        // Dispose native resources (audio device, whisper, llama) before the process exits.
        e.Cancel = true;
        _closingHandled = true;
        Hide();

        if (WindowState == WindowState.Normal)
        {
            _settings.WindowLeft = Left;
            _settings.WindowTop = Top;
            _settings.WindowWidth = Width;
            _settings.WindowHeight = Height;
        }
        _vm.SaveSettings();

        _vm.PropertyChanged -= OnViewModelPropertyChanged;
        try
        {
            await _vm.DisposeAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Shutdown cleanup failed: {ex}");
        }
        finally
        {
            _teleprompterTimer.Stop();
            _stealth.Dispose();
            Application.Current.Shutdown();
        }
    }

    // ------------------------------------------------------------------ screenshots (CI / docs)

    private async Task CaptureScreenshotsAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        try
        {
            PlaySplash();
            await Task.Delay(700);
            Save("01-splash.png");
            await Task.Delay(1400);

            _vm.LoadDemoContent();
            _vm.IsSetupOpen = false;
            await Task.Delay(600);
            Save("02-main.png");

            string[] tabs = { "cv-job", "stories", "prep", "tech-answers", "practice", "history", "audio-voice", "models-answers", "appearance", "about" };
            _vm.IsSetupOpen = true;
            for (int i = 0; i < tabs.Length; i++)
            {
                _vm.SetupTabIndex = i;
                await Task.Delay(500);
                Save($"{i + 3:00}-setup-{tabs[i]}.png");
            }
            _vm.IsSetupOpen = false;

            // A technical question outside the demo CV, answered from the expert library.
            _vm.SelectedTechAnswer = Services.TechAnswerLibrary.All.First(t => t.Topic == "Kafka");
            _vm.ShowTechAnswerOnCardsCommand.Execute(null);
            await Task.Delay(600);
            Save("13-tech-answer.png");

            _vm.CompactMode = true;
            Width = 520;
            Height = 420;
            await Task.Delay(500);
            Save("14-compact.png");
        }
        catch (Exception ex)
        {
            File.WriteAllText(Path.Combine(directory, "screenshot-error.txt"), ex.ToString());
        }
        finally
        {
            Environment.Exit(0);
        }

        void Save(string name)
        {
            UpdateLayout();
            var root = (FrameworkElement)Content;
            var dpi = VisualTreeHelper.GetDpi(this);
            var bitmap = new RenderTargetBitmap(
                (int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY),
                dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(directory, name));
            encoder.Save(file);
        }
    }
}

using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
    private bool _closingHandled;
    private bool? _stacked;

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
        Loaded += (_, _) => UpdateResponseLayout();
        Closing += OnClosing;
        _vm.PropertyChanged += OnViewModelPropertyChanged;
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
                UpdateResponseLayout();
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

    /// <summary>Side-by-side cards on wide windows, stacked cards on narrow ones.</summary>
    private void UpdateResponseLayout()
    {
        bool stacked = ActualWidth > 0 && ActualWidth < StackedLayoutWidth;
        if (_stacked == stacked) return;
        _stacked = stacked;

        if (stacked)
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
            _stealth.Dispose();
            Application.Current.Shutdown();
        }
    }
}

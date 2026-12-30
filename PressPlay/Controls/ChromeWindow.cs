using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Shell;
using System.Windows.Threading;

namespace PressPlay.Controls;

/// <summary>A window with the program's own title bar. It still snaps, resizes and maximizes like any other.</summary>
public class ChromeWindow : Window
{
    public static readonly DependencyProperty TitleBarProperty = DependencyProperty.Register(nameof(TitleBar), typeof(object), typeof(ChromeWindow),
        new PropertyMetadata(null, (o, e) => o.SetValue(HasTitleBarPropertyKey, e.NewValue is not null)));

    private static readonly DependencyPropertyKey HasTitleBarPropertyKey = DependencyProperty.RegisterReadOnly(nameof(HasTitleBar), typeof(bool), typeof(ChromeWindow), new PropertyMetadata(false));
    public static readonly DependencyProperty HasTitleBarProperty = HasTitleBarPropertyKey.DependencyProperty;

    public static readonly DependencyProperty TitleHeightProperty = DependencyProperty.Register(nameof(TitleHeight), typeof(GridLength), typeof(ChromeWindow), new PropertyMetadata(new GridLength(40)));
    public static readonly DependencyProperty IsDialogProperty = DependencyProperty.Register(nameof(IsDialog), typeof(bool), typeof(ChromeWindow), new PropertyMetadata(false));

    /// <summary>What goes in the title bar instead of the title.</summary>
    public object? TitleBar { get => GetValue(TitleBarProperty); set => SetValue(TitleBarProperty, value); }
    public bool HasTitleBar => (bool)GetValue(HasTitleBarProperty);
    public GridLength TitleHeight { get => (GridLength)GetValue(TitleHeightProperty); set => SetValue(TitleHeightProperty, value); }

    /// <summary>Only has a close button, closes with Escape and doesn't show in the task bar.</summary>
    public bool IsDialog { get => (bool)GetValue(IsDialogProperty); set => SetValue(IsDialogProperty, value); }

    /// <summary>Windows makes a maximized window a little larger than the screen; this brings the content back in.</summary>
    public Thickness MaximizedMargin
    {
        get
        {
            var resize = SystemParameters.WindowResizeBorderThickness;
            double extra = 4;
            return new Thickness(resize.Left + extra, resize.Top + extra, resize.Right + extra, resize.Bottom + extra);
        }
    }

    public ChromeWindow()
    {
        // Implicit styles don't reach classes that derive from the one they name.
        SetResourceReference(StyleProperty, typeof(ChromeWindow));
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 40, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0, 0, 0, 1), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false });
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (GetTemplateChild("PART_Minimize") is Button minimize)
            minimize.Click += (_, _) => SystemCommands.MinimizeWindow(this);
        if (GetTemplateChild("PART_Maximize") is Button maximize)
            maximize.Click += (_, _) =>
            {
                if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
                else SystemCommands.MaximizeWindow(this);
            };
        if (GetTemplateChild("PART_Close") is Button close)
            close.Click += (_, _) => Close();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (IsDialog && e.Key == Key.Escape && !e.Handled && Keyboard.FocusedElement is not ComboBoxItem)
        {
            e.Handled = true;
            Close();
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (IsDialog)
            ShowInTaskbar = false;
        if (PresentationSource.FromVisual(this) is not HwndSource { CompositionTarget: { } target } source)
            return;
        target.BackgroundColor = Themes.Palette.Bg1.Color;
        // It was measured with the borders of Windows, which it doesn't have: without this it stays larger than its content.
        if (SizeToContent != SizeToContent.Manual)
            InvalidateMeasure();
        HideUntilDrawn(source.Handle);
    }

    // ── No white flash ──────────────────────────────────────────────────────

    private const int CloakAttribute = 13;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    /// <summary>The window can be seen, with its content.</summary>
    public event EventHandler? Revealed;

    /// <summary>
    /// Windows shows a new window at once, empty, and a dark program would flash white every time it opens one.
    /// It is kept out of sight until its first picture is ready; it already has the keyboard in the meantime.
    /// </summary>
    private void HideUntilDrawn(IntPtr handle)
    {
        int cloaked = 1;
        bool isHidden = DwmSetWindowAttribute(handle, CloakAttribute, ref cloaked, sizeof(int)) == 0;
        // The picture is composed on another thread shortly after the event; the long wait is in case the event never comes.
        var timer = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            int visible = 0;
            if (isHidden)
                DwmSetWindowAttribute(handle, CloakAttribute, ref visible, sizeof(int));
            Revealed?.Invoke(this, EventArgs.Empty);
        };
        timer.Start();
        ContentRendered += (_, _) =>
        {
            if (timer.IsEnabled)
                timer.Interval = TimeSpan.FromMilliseconds(35);
        };
        Closed += (_, _) => timer.Stop();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        // Without this Windows sometimes brings another program to the front when a dialog closes.
        if (!e.Cancel && IsDialog)
            Owner?.Activate();
    }
}

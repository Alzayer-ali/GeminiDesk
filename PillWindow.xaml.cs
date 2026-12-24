using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GeminiDesk.Services;
using Microsoft.Win32;

namespace GeminiDesk;

public sealed record PillSubmissionRequest(
    string Prompt,
    IReadOnlyList<AttachmentItem> Attachments,
    bool StartNewChat,
    bool IsTaskMode,
    Rect CardScreenAnchorDip);

public partial class PillWindow : Window
{
    public const double CompactCardWidthDip = 500;
    public const double ExpandedCardWidthDip = 550;
    public const double CardOuterMarginLeftDip = 24;
    public const double CardOuterMarginTopDip = 20;
    public const double CardOuterMarginBottomDip = 28;
    private const double CompactWindowTotalWidthDip = 548;

    private static readonly FontFamily LatinFontFamily = new("Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily ArabicFontFamily = new("Tajawal, Segoe UI");
    private static readonly FontFamily ResponseArabicFontFamily = new("Segoe UI");

    private static readonly Brush DarkInactiveSendBgBrush = CreateFrozenBrush(0x2A, 0x2C, 0x2E);
    private static readonly Brush DarkInactiveSendStrokeBrush = CreateFrozenBrush(0x78, 0x7B, 0x80);
    private static readonly Brush DarkActiveSendBgBrush = CreateFrozenBrush(0xA8, 0xC7, 0xFA);
    private static readonly Brush DarkActiveSendStrokeBrush = CreateFrozenBrush(0x06, 0x2E, 0x6F);
    private static readonly Brush DarkStopBgBrush = CreateFrozenBrush(0x3B, 0x3E, 0x42);
    private static readonly Brush DarkStopStrokeBrush = CreateFrozenBrush(0xF1, 0xF3, 0xF4);
    private static readonly Brush DarkUserBubbleBgBrush = CreateFrozenBrush(0x1C, 0x1D, 0x20);
    private static readonly Brush DarkUserBubbleBorderBrush = CreateFrozenBrush(0x28, 0x2A, 0x2E);
    private static readonly Brush DarkUserBubbleTextBrush = CreateFrozenBrush(0xF1, 0xF3, 0xF4);
    private static readonly Brush DarkErrorTextBrush = CreateFrozenBrush(0xF2, 0x8B, 0x82);
    private static readonly Brush DarkMutedTextBrush = CreateFrozenBrush(0x9A, 0xA0, 0xA6);
    private static readonly Brush DarkCopiedFeedbackBrush = CreateFrozenBrush(0xA8, 0xC7, 0xFA);

    private static readonly Brush LightInactiveSendBgBrush = CreateFrozenBrush(0xE8, 0xEC, 0xF2);
    private static readonly Brush LightInactiveSendStrokeBrush = CreateFrozenBrush(0x8A, 0x90, 0x99);
    private static readonly Brush LightActiveSendBgBrush = CreateFrozenBrush(0x0B, 0x57, 0xD0);
    private static readonly Brush LightActiveSendStrokeBrush = CreateFrozenBrush(0xFF, 0xFF, 0xFF);
    private static readonly Brush LightStopBgBrush = CreateFrozenBrush(0xE2, 0xE7, 0xEF);
    private static readonly Brush LightStopStrokeBrush = CreateFrozenBrush(0x1F, 0x1F, 0x1F);
    private static readonly Brush LightUserBubbleBgBrush = CreateFrozenBrush(0xE9, 0xEE, 0xF6);
    private static readonly Brush LightUserBubbleBorderBrush = CreateFrozenBrush(0xD8, 0xE0, 0xEC);
    private static readonly Brush LightUserBubbleTextBrush = CreateFrozenBrush(0x1F, 0x1F, 0x1F);
    private static readonly Brush LightErrorTextBrush = CreateFrozenBrush(0xC5, 0x22, 0x1F);
    private static readonly Brush LightMutedTextBrush = CreateFrozenBrush(0x5F, 0x63, 0x68);
    private static readonly Brush LightCopiedFeedbackBrush = CreateFrozenBrush(0x0B, 0x57, 0xD0);

    private static readonly Brush SelectionCyanBrush = CreateFrozenBrush(0x35, 0xCD, 0xCD);

    private Brush InactiveSendBgBrush => _isLightTheme ? LightInactiveSendBgBrush : DarkInactiveSendBgBrush;
    private Brush InactiveSendStrokeBrush => _isLightTheme ? LightInactiveSendStrokeBrush : DarkInactiveSendStrokeBrush;
    private Brush ActiveSendBgBrush => _isLightTheme ? LightActiveSendBgBrush : DarkActiveSendBgBrush;
    private Brush ActiveSendStrokeBrush => _isLightTheme ? LightActiveSendStrokeBrush : DarkActiveSendStrokeBrush;
    private Brush StopBgBrush => _isLightTheme ? LightStopBgBrush : DarkStopBgBrush;
    private Brush StopStrokeBrush => _isLightTheme ? LightStopStrokeBrush : DarkStopStrokeBrush;
    private Brush UserBubbleBgBrush => _isLightTheme ? LightUserBubbleBgBrush : DarkUserBubbleBgBrush;
    private Brush UserBubbleBorderBrush => _isLightTheme ? LightUserBubbleBorderBrush : DarkUserBubbleBorderBrush;
    private Brush UserBubbleTextBrush => _isLightTheme ? LightUserBubbleTextBrush : DarkUserBubbleTextBrush;
    private Brush ErrorTextBrush => _isLightTheme ? LightErrorTextBrush : DarkErrorTextBrush;
    private Brush MutedTextBrush => _isLightTheme ? LightMutedTextBrush : DarkMutedTextBrush;
    private Brush CopiedFeedbackBrush => _isLightTheme ? LightCopiedFeedbackBrush : DarkCopiedFeedbackBrush;

    private static readonly Geometry SendArrowGeometry = Geometry.Parse("M 8,13 L 8,3.2 M 3.8,7.2 L 8,3 L 12.2,7.2");
    private static readonly Geometry StopSquareGeometry = Geometry.Parse("M 4.5,4.5 H 11.5 V 11.5 H 4.5 Z");
    private static readonly Geometry CopyIconGeometry = Geometry.Parse("M 5.5,5.5 H 12.5 A 1.3,1.3 0 0 1 13.8,6.8 V 12.5 A 1.3,1.3 0 0 1 12.5,13.8 H 6.8 A 1.3,1.3 0 0 1 5.5,12.5 Z M 3.2,10.2 H 2.7 A 1.3,1.3 0 0 1 1.4,8.9 V 3.2 A 1.3,1.3 0 0 1 2.7,1.9 H 8.4 A 1.3,1.3 0 0 1 9.7,3.2 V 3.7");
    private static readonly Geometry CheckIconGeometry = Geometry.Parse("M 2.5,8.2 L 6.1,11.8 L 13.2,4.2");
    private static readonly Geometry MicroExpandGeometry = Geometry.Parse("M 8.2,2.0 L 12.0,2.0 L 12.0,5.8 M 5.8,12.0 L 2.0,12.0 L 2.0,8.2");

    private sealed class ResponseTurnUi
    {
        public required TextBlock ThinkingText { get; init; }
        public required RichTextBox ResponseBox { get; init; }
        public required StackPanel ActionBar { get; init; }
        public string Markdown { get; set; } = string.Empty;
    }

    private readonly AppSettings _settings;
    private readonly ObservableCollection<AttachmentChipViewModel> _attachments = new();
    private readonly MicLevelMonitor _micLevelMonitor = new();
    private readonly DispatcherTimer _voiceWaveTimer;
    private readonly Border[] _voiceWaveBars;
    private double _voiceWavePhase;
    private double _smoothedMicLevel;
    private bool _isVoiceListening;
    private DateTime _lastShownUtc = DateTime.MinValue;
    private IntPtr _hwnd = IntPtr.Zero;
    private bool _isCapturingScreen;
    private bool _isOpeningFileDialog;
    private bool _isProgrammaticPositioning;
    private bool _isDragging;
    private bool _isExpanded;
    private bool _isLightTheme;
    private bool _isStreaming;
    private bool _autoScrollEnabled = true;
    private double _anchoredBottomDip = double.NaN;
    private double _anchoredCenterXDip = double.NaN;
    private string _lastRenderedMarkdown = string.Empty;
    private string? _liveConversationTitle;
    private string? _fallbackTitle;
    private int _voiceBannerVersion;
    private ResponseTurnUi? _activeTurn;

    public bool IsCapturingScreen => _isCapturingScreen;
    public bool IsOpeningFileDialog => _isOpeningFileDialog;
    public bool IsTaskMode => TaskModeButton.IsChecked == true;
    public bool IsExpanded => _isExpanded;

    public event Action<PillSubmissionRequest>? PromptSubmitted;
    public event Action? ExpandToFullRequested;
    public event Action? StopGenerationRequested;
    public event Action? NewChatRequested;

    public PillWindow(AppSettings settings)
    {
        InitializeComponent();

        _settings = settings ?? throw new ArgumentNullException(nameof(settings));

        _voiceWaveBars = new[]
        {
            VoiceWaveBar0,
            VoiceWaveBar1,
            VoiceWaveBar2,
            VoiceWaveBar3,
            VoiceWaveBar4,
            VoiceWaveBar5,
            VoiceWaveBar6,
            VoiceWaveBar7,
            VoiceWaveBar8
        };
        _voiceWaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _voiceWaveTimer.Tick += OnVoiceWaveTick;

        AttachmentsItemsControl.ItemsSource = _attachments;
        _attachments.CollectionChanged += (_, _) => OnAttachmentsChanged();

        DataObject.AddPastingHandler(PromptTextBox, OnPromptTextBoxPasting);

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
        };

        LocationChanged += PillWindow_LocationChanged;
        SizeChanged += PillWindow_SizeChanged;
        Deactivated += PillWindow_Deactivated;
        Closing += PillWindow_Closing;
        Closed += (_, _) =>
        {
            _voiceWaveTimer.Stop();
            _micLevelMonitor.Dispose();
        };

        UpdatePromptDirectionAndFont();
        UpdateSendButtonState();
    }

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush CreateFrozenArgbBrush(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    public void ApplyTheme(bool isLight)
    {
        _isLightTheme = isLight;

        if (isLight)
        {
            Resources["PillSurfaceBrush"] = CreateFrozenBrush(0xFF, 0xFF, 0xFF);
            Resources["PillBorderBrush"] = CreateFrozenBrush(0xDC, 0xE1, 0xE8);
            Resources["ExpandedBorderBrush"] = CreateFrozenBrush(0xDC, 0xE1, 0xE8);
            Resources["ExpandedHeaderDividerBrush"] = CreateFrozenBrush(0xE8, 0xEC, 0xF2);

            var expandedBg = new RadialGradientBrush
            {
                Center = new Point(0.5, 0.72),
                GradientOrigin = new Point(0.5, 0.78),
                RadiusX = 0.78,
                RadiusY = 0.62
            };
            expandedBg.GradientStops.Add(new GradientStop(Color.FromRgb(0xF0, 0xF6, 0xFF), 0.0));
            expandedBg.GradientStops.Add(new GradientStop(Color.FromRgb(0xF8, 0xFA, 0xFE), 0.45));
            expandedBg.GradientStops.Add(new GradientStop(Color.FromRgb(0xFF, 0xFF, 0xFF), 1.0));
            expandedBg.Freeze();
            Resources["ExpandedShellBackgroundBrush"] = expandedBg;

            var composerBg = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            composerBg.GradientStops.Add(new GradientStop(Color.FromRgb(0xF7, 0xF9, 0xFC), 0.0));
            composerBg.GradientStops.Add(new GradientStop(Color.FromRgb(0xF2, 0xF5, 0xFA), 1.0));
            composerBg.Freeze();
            Resources["ComposerCardSurfaceBrush"] = composerBg;

            Resources["ComposerCardBorderBrush"] = CreateFrozenBrush(0xDC, 0xE2, 0xEC);
            Resources["SubtleHoverBrush"] = CreateFrozenBrush(0xEE, 0xF2, 0xF7);
            Resources["SubtlePressedBrush"] = CreateFrozenBrush(0xE2, 0xE7, 0xEF);
            Resources["CaptureCircleBrush"] = CreateFrozenBrush(0xF0, 0xF4, 0xF9);
            Resources["CaptureCircleExpandedBrush"] = CreateFrozenBrush(0xE9, 0xEE, 0xF6);
            Resources["CaptureCircleHoverBrush"] = CreateFrozenBrush(0xE2, 0xE8, 0xF2);
            Resources["CaptureCirclePressedBrush"] = CreateFrozenBrush(0xD6, 0xDF, 0xEC);
            Resources["PrimaryTextBrush"] = CreateFrozenBrush(0x1F, 0x1F, 0x1F);
            Resources["PlaceholderTextBrush"] = CreateFrozenBrush(0x5F, 0x63, 0x68);
            Resources["ExpandedPlaceholderTextBrush"] = CreateFrozenBrush(0x5F, 0x63, 0x68);
            Resources["MutedIconBrush"] = CreateFrozenBrush(0x5F, 0x63, 0x68);
            Resources["AccentBrush"] = CreateFrozenBrush(0x0B, 0x57, 0xD0);
            Resources["AccentDarkTextBrush"] = CreateFrozenBrush(0xFF, 0xFF, 0xFF);
            Resources["AccentTintBrush"] = CreateFrozenBrush(0xD3, 0xE3, 0xFD);
            Resources["ChipSurfaceBrush"] = CreateFrozenBrush(0xEE, 0xF2, 0xF7);
            Resources["ChipBorderBrush"] = CreateFrozenBrush(0xD8, 0xDF, 0xE8);
            Resources["TooltipBgBrush"] = CreateFrozenBrush(0xFF, 0xFF, 0xFF);
            Resources["TooltipFgBrush"] = CreateFrozenBrush(0x1F, 0x1F, 0x1F);
            Resources["TooltipBorderBrush"] = CreateFrozenBrush(0xDC, 0xE1, 0xE8);
            Resources["IconForegroundBrush"] = CreateFrozenBrush(0x44, 0x47, 0x46);
            Resources["IconHoverForegroundBrush"] = CreateFrozenBrush(0x11, 0x13, 0x15);
            Resources["HeaderTitleBrush"] = CreateFrozenBrush(0x1F, 0x1F, 0x1F);
            Resources["HeaderIconFgBrush"] = CreateFrozenBrush(0x44, 0x47, 0x46);
            Resources["HeaderHoverBgBrush"] = CreateFrozenArgbBrush(0x10, 0x0F, 0x17, 0x2A);
            Resources["HeaderPressedBgBrush"] = CreateFrozenArgbBrush(0x1C, 0x0F, 0x17, 0x2A);
            Resources["ModeTrackBgBrush"] = CreateFrozenBrush(0xF0, 0xF4, 0xF9);
            Resources["ModeTrackBorderBrush"] = CreateFrozenBrush(0xDC, 0xE1, 0xE8);
            Resources["ModeSegHoverBgBrush"] = CreateFrozenBrush(0xE6, 0xEC, 0xF4);
            Resources["ModeSegActiveBgBrush"] = CreateFrozenBrush(0xFF, 0xFF, 0xFF);
            Resources["ModeSegActiveBorderBrush"] = CreateFrozenBrush(0xD5, 0xDC, 0xE6);
            Resources["ScrollThumbBrush"] = CreateFrozenBrush(0xC2, 0xC8, 0xD2);
        }
        else
        {
            Resources["PillSurfaceBrush"] = CreateFrozenBrush(0x1E, 0x1F, 0x20);
            Resources["PillBorderBrush"] = CreateFrozenBrush(0x30, 0x32, 0x35);
            Resources["ExpandedBorderBrush"] = CreateFrozenBrush(0x24, 0x27, 0x2D);
            Resources["ExpandedHeaderDividerBrush"] = CreateFrozenBrush(0x1C, 0x1E, 0x22);

            var expandedBg = new RadialGradientBrush
            {
                Center = new Point(0.5, 0.72),
                GradientOrigin = new Point(0.5, 0.78),
                RadiusX = 0.78,
                RadiusY = 0.62
            };
            expandedBg.GradientStops.Add(new GradientStop(Color.FromRgb(0x12, 0x1F, 0x38), 0.0));
            expandedBg.GradientStops.Add(new GradientStop(Color.FromRgb(0x09, 0x10, 0x20), 0.36));
            expandedBg.GradientStops.Add(new GradientStop(Color.FromRgb(0x03, 0x05, 0x0A), 0.72));
            expandedBg.GradientStops.Add(new GradientStop(Color.FromRgb(0x01, 0x02, 0x04), 1.0));
            expandedBg.Freeze();
            Resources["ExpandedShellBackgroundBrush"] = expandedBg;

            var composerBg = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            composerBg.GradientStops.Add(new GradientStop(Color.FromRgb(0x1D, 0x1E, 0x22), 0.0));
            composerBg.GradientStops.Add(new GradientStop(Color.FromRgb(0x1A, 0x1B, 0x1E), 1.0));
            composerBg.Freeze();
            Resources["ComposerCardSurfaceBrush"] = composerBg;

            Resources["ComposerCardBorderBrush"] = CreateFrozenBrush(0x2F, 0x32, 0x38);
            Resources["SubtleHoverBrush"] = CreateFrozenBrush(0x2C, 0x2E, 0x30);
            Resources["SubtlePressedBrush"] = CreateFrozenBrush(0x37, 0x3A, 0x3D);
            Resources["CaptureCircleBrush"] = CreateFrozenBrush(0x33, 0x35, 0x37);
            Resources["CaptureCircleExpandedBrush"] = CreateFrozenBrush(0x30, 0x32, 0x35);
            Resources["CaptureCircleHoverBrush"] = CreateFrozenBrush(0x42, 0x45, 0x48);
            Resources["CaptureCirclePressedBrush"] = CreateFrozenBrush(0x4D, 0x51, 0x55);
            Resources["PrimaryTextBrush"] = CreateFrozenBrush(0xE3, 0xE3, 0xE3);
            Resources["PlaceholderTextBrush"] = CreateFrozenBrush(0xC4, 0xC7, 0xC5);
            Resources["ExpandedPlaceholderTextBrush"] = CreateFrozenBrush(0xAE, 0xB1, 0xB6);
            Resources["MutedIconBrush"] = CreateFrozenBrush(0x8E, 0x91, 0x96);
            Resources["AccentBrush"] = CreateFrozenBrush(0xA8, 0xC7, 0xFA);
            Resources["AccentDarkTextBrush"] = CreateFrozenBrush(0x06, 0x2E, 0x6F);
            Resources["AccentTintBrush"] = CreateFrozenBrush(0x1F, 0x2F, 0x46);
            Resources["ChipSurfaceBrush"] = CreateFrozenBrush(0x2A, 0x2C, 0x2E);
            Resources["ChipBorderBrush"] = CreateFrozenBrush(0x3D, 0x40, 0x43);
            Resources["TooltipBgBrush"] = CreateFrozenBrush(0x25, 0x27, 0x29);
            Resources["TooltipFgBrush"] = CreateFrozenBrush(0xE8, 0xEA, 0xED);
            Resources["TooltipBorderBrush"] = CreateFrozenBrush(0x3E, 0x41, 0x45);
            Resources["IconForegroundBrush"] = CreateFrozenBrush(0xE3, 0xE3, 0xE3);
            Resources["IconHoverForegroundBrush"] = CreateFrozenBrush(0xFF, 0xFF, 0xFF);
            Resources["HeaderTitleBrush"] = CreateFrozenBrush(0xF1, 0xF3, 0xF4);
            Resources["HeaderIconFgBrush"] = CreateFrozenBrush(0xD8, 0xDB, 0xDF);
            Resources["HeaderHoverBgBrush"] = CreateFrozenArgbBrush(0x1A, 0xFF, 0xFF, 0xFF);
            Resources["HeaderPressedBgBrush"] = CreateFrozenArgbBrush(0x28, 0xFF, 0xFF, 0xFF);
            Resources["ModeTrackBgBrush"] = CreateFrozenBrush(0x0C, 0x0D, 0x0E);
            Resources["ModeTrackBorderBrush"] = CreateFrozenBrush(0x35, 0x37, 0x39);
            Resources["ModeSegHoverBgBrush"] = CreateFrozenBrush(0x22, 0x24, 0x26);
            Resources["ModeSegActiveBgBrush"] = CreateFrozenBrush(0x3A, 0x3C, 0x3F);
            Resources["ModeSegActiveBorderBrush"] = CreateFrozenBrush(0x4A, 0x4D, 0x51);
            Resources["ScrollThumbBrush"] = CreateFrozenBrush(0x47, 0x4A, 0x4E);
        }

        // Refresh mode-dependent surfaces and soft shadow intensity
        SetExpandedMode(_isExpanded);
        ModeSwitcherShadow.Opacity = isLight ? 0.16 : 0.52;
        UpdateSendButtonState();
    }

    public void ShowAndFocus()
    {
        _lastShownUtc = DateTime.UtcNow;
        _isProgrammaticPositioning = true;
        try
        {
            PositionOnActiveMonitor();
            ShowActivated = true;
            Show();
        }
        finally
        {
            _isProgrammaticPositioning = false;
        }

        if (_hwnd == IntPtr.Zero)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
        }

        if (_hwnd != IntPtr.Zero)
        {
            NativeMethods.ForceForegroundWindow(_hwnd);
        }

        Activate();
        UpdatePromptDirectionAndFont();

        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            PromptTextBox.Focus();
            Keyboard.Focus(PromptTextBox);
            PromptTextBox.CaretIndex = PromptTextBox.Text.Length;
        });
    }

    public void HidePill()
    {
        if (IsVisible)
        {
            Hide();
        }
    }

    private void PillWindow_Deactivated(object? sender, EventArgs e)
    {
        if (!IsVisible ||
            _isCapturingScreen ||
            _isOpeningFileDialog ||
            _isVoiceListening ||
            _isDragging ||
            _isProgrammaticPositioning)
        {
            return;
        }

        if (DateTime.UtcNow - _lastShownUtc < TimeSpan.FromMilliseconds(180))
            return;

        HidePill();
    }

    private void PositionOnActiveMonitor()
    {
        bool prev = _isProgrammaticPositioning;
        _isProgrammaticPositioning = true;
        try
        {
            double windowHeight = ActualHeight > 100 ? ActualHeight : (_isExpanded ? 480 : 244);

            if (_settings.PillLeft.HasValue && _settings.PillTop.HasValue)
            {
                double vLeft = SystemParameters.VirtualScreenLeft;
                double vTop = SystemParameters.VirtualScreenTop;
                double vRight = vLeft + SystemParameters.VirtualScreenWidth;
                double vBottom = vTop + SystemParameters.VirtualScreenHeight;

                double currentCardWidth = _isExpanded ? ExpandedCardWidthDip : CompactCardWidthDip;
                double minLeft = vLeft - CardOuterMarginLeftDip;
                double maxLeft = Math.Max(minLeft, vRight - (CardOuterMarginLeftDip + currentCardWidth));
                double minTop = vTop - CardOuterMarginTopDip;
                double maxTop = Math.Max(minTop, vBottom - Math.Max(180, windowHeight - CardOuterMarginBottomDip));

                Left = Math.Clamp(_settings.PillLeft.Value, minLeft, maxLeft);
                Top = Math.Clamp(_settings.PillTop.Value, minTop, maxTop);
            }
            else
            {
                var workArea = NativeMethods.GetCursorMonitorWorkAreaDip();
                double currentTotalWidth = ActualWidth > 100 ? ActualWidth : (_isExpanded ? ExpandedCardWidthDip + CardOuterMarginLeftDip * 2 : CompactWindowTotalWidthDip);
                double cardPlusSwitcherHeight = ActualHeight > (CardOuterMarginTopDip + CardOuterMarginBottomDip)
                    ? ActualHeight - (CardOuterMarginTopDip + CardOuterMarginBottomDip)
                    : (_isExpanded ? 440 : 196);

                Left = workArea.Left + Math.Max(0, (workArea.Width - currentTotalWidth) / 2.0);

                // Comfortable lower-center floating position (~90px above taskbar/work area bottom).
                double desiredCardTop = workArea.Top + workArea.Height - cardPlusSwitcherHeight - 90;
                double minCardTop = workArea.Top + 24;
                double maxCardTop = Math.Max(minCardTop, workArea.Top + workArea.Height - cardPlusSwitcherHeight - 16);
                double cardTop = Math.Clamp(desiredCardTop, minCardTop, maxCardTop);
                Top = cardTop - CardOuterMarginTopDip;
            }

            if (ActualWidth > 0 && ActualHeight > 0)
            {
                _anchoredCenterXDip = Left + ActualWidth / 2.0;
                _anchoredBottomDip = Top + ActualHeight;
            }
        }
        finally
        {
            _isProgrammaticPositioning = prev;
        }
    }

    private void PillWindow_LocationChanged(object? sender, EventArgs e)
    {
        if (_isProgrammaticPositioning || _isDragging || !IsLoaded || !IsVisible)
            return;

        if (!_isExpanded)
        {
            SavePillPosition();
        }
    }

    private void PillWindow_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!IsVisible || _isDragging)
            return;

        if (double.IsNaN(_anchoredBottomDip) || double.IsNaN(_anchoredCenterXDip))
        {
            if (ActualWidth > 0 && ActualHeight > 0)
            {
                _isProgrammaticPositioning = true;
                try
                {
                    var workArea = NativeMethods.GetCursorMonitorWorkAreaDip();
                    double minLeft = workArea.Left - CardOuterMarginLeftDip + 8;
                    double maxLeft = Math.Max(minLeft, workArea.Left + workArea.Width - ActualWidth + CardOuterMarginLeftDip - 8);
                    double minTop = workArea.Top - CardOuterMarginTopDip + 8;
                    double maxTop = Math.Max(minTop, workArea.Top + workArea.Height - ActualHeight + CardOuterMarginBottomDip - 8);
                    Left = Math.Clamp(Left, minLeft, maxLeft);
                    Top = Math.Clamp(Top, minTop, maxTop);
                    _anchoredCenterXDip = Left + ActualWidth / 2.0;
                    _anchoredBottomDip = Top + ActualHeight;
                }
                finally
                {
                    _isProgrammaticPositioning = false;
                }
            }
            return;
        }

        // Grow upward from the anchored bottom edge & keep horizontally centered so the
        // expanded response card stays comfortably above the taskbar and never falls off-screen.
        _isProgrammaticPositioning = true;
        try
        {
            var workArea = NativeMethods.GetCursorMonitorWorkAreaDip();
            double desiredLeft = _anchoredCenterXDip - (ActualWidth / 2.0);
            double desiredTop = _anchoredBottomDip - ActualHeight;

            double minLeft = workArea.Left - CardOuterMarginLeftDip + 8;
            double maxLeft = Math.Max(minLeft, workArea.Left + workArea.Width - ActualWidth + CardOuterMarginLeftDip - 8);
            double minTop = workArea.Top - CardOuterMarginTopDip + 8;
            double maxTop = Math.Max(minTop, workArea.Top + workArea.Height - ActualHeight + CardOuterMarginBottomDip - 8);

            Left = Math.Clamp(desiredLeft, minLeft, maxLeft);
            Top = Math.Clamp(desiredTop, minTop, maxTop);
        }
        finally
        {
            _isProgrammaticPositioning = false;
        }
    }

    private void SavePillPosition()
    {
        if (double.IsNaN(Left) || double.IsNaN(Top) || double.IsInfinity(Left) || double.IsInfinity(Top))
            return;

        _settings.PillLeft = Left;
        _settings.PillTop = Top;
        _settings.Save();
    }

    private Rect GetCardScreenAnchorDip()
    {
        double cardWidth = _isExpanded ? ExpandedCardWidthDip : CompactCardWidthDip;
        double cardHeight = PillCard.ActualHeight > 0 ? PillCard.ActualHeight : 150;
        return new Rect(
            Left + CardOuterMarginLeftDip,
            Top + CardOuterMarginTopDip,
            cardWidth,
            cardHeight);
    }

    // =========================================================================
    // INPUT DIRECTION (STRICT CONTENT-ONLY RTL) & SEND STATE
    // =========================================================================

    private void PromptTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        PromptPlaceholder.Visibility = string.IsNullOrEmpty(PromptTextBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;

        UpdatePromptDirectionAndFont();
        UpdateSendButtonState();
    }

    private void UpdatePromptDirectionAndFont()
    {
        // Placeholder "Ask Gemini" is ALWAYS English and ALWAYS LeftToRight.
        // Only switch the TextBox itself to RTL when the user has actually typed
        // non-empty text whose content is RTL (Arabic/Hebrew). Never check keyboard layout!
        bool isRtl = DetectRtlFromContent(PromptTextBox.Text);

        PromptTextBox.FlowDirection = isRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        if (isRtl)
        {
            PromptTextBox.FontFamily = ArabicFontFamily;
            PromptTextBox.FontSize = _isExpanded ? 18.5 : 20;
        }
        else
        {
            PromptTextBox.FontFamily = LatinFontFamily;
            PromptTextBox.FontSize = _isExpanded ? 17.5 : 19;
        }
    }

    private static bool DetectRtlFromContent(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return false;

        foreach (char c in text)
        {
            if (IsRtlChar(c))
                return true;
            if (IsStrongLtrChar(c))
                return false;
        }

        return false;
    }

    private static bool IsRtlChar(char c) =>
        (c >= '\u0590' && c <= '\u08FF') ||
        (c >= '\uFB1D' && c <= '\uFDFF') ||
        (c >= '\uFE70' && c <= '\uFEFF');

    private static bool IsStrongLtrChar(char c) =>
        (c >= 'A' && c <= 'Z') ||
        (c >= 'a' && c <= 'z') ||
        (c >= '\u00C0' && c <= '\u024F') ||
        (c >= '\u0370' && c <= '\u04FF');

    private void UpdateSendButtonState()
    {
        if (_isStreaming)
        {
            PillSendButton.Background = StopBgBrush;
            PillSendButton.ToolTip = "Stop generating";
            PillSendIconPath.Data = StopSquareGeometry;
            PillSendIconPath.Fill = StopStrokeBrush;
            PillSendIconPath.Stroke = StopStrokeBrush;
            return;
        }

        PillSendIconPath.Data = SendArrowGeometry;
        PillSendIconPath.Fill = null;
        PillSendButton.ToolTip = "Send to Gemini (Enter)";

        bool canSend = !string.IsNullOrWhiteSpace(PromptTextBox.Text) || _attachments.Count > 0;
        if (canSend)
        {
            PillSendButton.Background = ActiveSendBgBrush;
            PillSendIconPath.Stroke = ActiveSendStrokeBrush;
        }
        else
        {
            PillSendButton.Background = InactiveSendBgBrush;
            PillSendIconPath.Stroke = InactiveSendStrokeBrush;
        }
    }

    private void OnAttachmentsChanged()
    {
        AttachmentsStrip.Visibility = _attachments.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateSendButtonState();
    }

    // =========================================================================
    // KEYBOARD, CLIPBOARD, DRAG-AND-DROP & SUBMISSION
    // =========================================================================

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            HidePill();
        }
    }

    private void PromptTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        try
        {
            if (e.Key == Key.Enter)
            {
                if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
                {
                    int caret = PromptTextBox.CaretIndex;
                    PromptTextBox.Text = PromptTextBox.Text.Insert(caret, Environment.NewLine);
                    PromptTextBox.CaretIndex = caret + Environment.NewLine.Length;
                    e.Handled = true;
                }
                else
                {
                    e.Handled = true;
                    SubmitCurrentPrompt();
                }
                return;
            }

            if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                if (TryAttachFromClipboard())
                {
                    e.Handled = true;
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("PillWindow PromptTextBox_PreviewKeyDown error.", ex);
        }
    }

    private void OnPromptTextBoxPasting(object sender, DataObjectPastingEventArgs e)
    {
        try
        {
            if (e.DataObject.GetDataPresent(DataFormats.Bitmap) ||
                e.DataObject.GetDataPresent(DataFormats.FileDrop))
            {
                if (TryAttachFromClipboard())
                {
                    e.CancelCommand();
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"PillWindow clipboard paste inspection failed: {ex.Message}");
        }
    }

    private bool TryAttachFromClipboard()
    {
        try
        {
            if (Clipboard.ContainsImage())
            {
                BitmapSource? image = Clipboard.GetImage();
                if (image is not null)
                {
                    byte[] pngBytes = EncodeBitmapSourceToPng(image);
                    var item = AttachmentItem.FromPngBytes(pngBytes, $"pasted-{DateTime.Now:HHmmss}.png");
                    _attachments.Add(AttachmentChipViewModel.FromItem(item));
                    AppLogger.Info($"Attached clipboard image ({pngBytes.Length} bytes).");
                    return true;
                }
            }

            if (Clipboard.ContainsFileDropList())
            {
                var files = Clipboard.GetFileDropList();
                bool addedAny = false;
                foreach (string? file in files)
                {
                    if (!string.IsNullOrWhiteSpace(file) && File.Exists(file))
                    {
                        AddFileAttachment(file);
                        addedAny = true;
                    }
                }
                return addedAny;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"PillWindow TryAttachFromClipboard warning: {ex.Message}");
        }

        return false;
    }

    private static byte[] EncodeBitmapSourceToPng(BitmapSource source)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private void AddFileAttachment(string filePath)
    {
        try
        {
            var item = AttachmentItem.FromFile(filePath);
            _attachments.Add(AttachmentChipViewModel.FromItem(item));
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Failed to attach file '{filePath}': {ex.Message}");
        }
    }

    private void SubmitCurrentPrompt()
    {
        if (_isStreaming)
        {
            StopGenerationRequested?.Invoke();
            return;
        }

        string prompt = PromptTextBox.Text.Trim();
        var attachments = _attachments.Select(a => a.Item).ToList();
        bool startNewChat = PillNewChatToggle.IsChecked == true;
        bool isTaskMode = IsTaskMode;

        if (string.IsNullOrWhiteSpace(prompt) && attachments.Count == 0)
            return;

        // Capture anchor BEFORE expanding so the card grows smoothly upward from its bottom edge.
        if (!_isExpanded && ActualWidth > 0 && ActualHeight > 0)
        {
            _anchoredCenterXDip = Left + ActualWidth / 2.0;
            _anchoredBottomDip = Top + ActualHeight;
        }

        if (startNewChat)
        {
            ConversationTurnsPanel.Children.Clear();
            _liveConversationTitle = null;
            _fallbackTitle = null;
        }

        if (string.IsNullOrWhiteSpace(_fallbackTitle))
        {
            _fallbackTitle = BuildFallbackTitle(prompt, attachments);
        }

        Rect anchor = GetCardScreenAnchorDip();

        PromptTextBox.Clear();
        _attachments.Clear();
        PillNewChatToggle.IsChecked = false;

        // Expand IN-PLACE inside PillWindow into the OLED-black floating card!
        SetExpandedMode(true);
        AppendTurnUi(prompt, attachments);

        _isStreaming = true;
        _autoScrollEnabled = true;
        _lastRenderedMarkdown = string.Empty;
        UpdateHeaderPresentation(isStreaming: true, isThinking: true);
        UpdateSendButtonState();

        PromptSubmitted?.Invoke(new PillSubmissionRequest(prompt, attachments, startNewChat, isTaskMode, anchor));
    }

    // =========================================================================
    // PUSH-TO-TALK VOICE LISTENING (COPILOT KEY HOLD)
    // =========================================================================

    public void BeginVoiceListening()
    {
        _voiceBannerVersion++;
        _isVoiceListening = true;
        ShowAndFocus();
        PromptTextBox.Clear();
        VoiceStatusLabel.Visibility = Visibility.Collapsed;
        VoiceStatusLabel.Text = string.Empty;
        VoiceWaveformPanel.Visibility = Visibility.Visible;
        VoiceWaveformPanel.Opacity = 1.0;
        VoiceListeningBanner.Visibility = Visibility.Visible;

        _micLevelMonitor.Reset();
        _voiceWavePhase = 0;
        _smoothedMicLevel = 0.15;
        _voiceWaveTimer.Start();
    }

    private void OnVoiceWaveTick(object? sender, EventArgs e)
    {
        _voiceWavePhase += 0.34;

        // Read live WASAPI microphone peak (0..1) and amplify speaking range smoothly
        double rawPeak = _micLevelMonitor.GetPeakLevel();
        double targetLevel = Math.Clamp(rawPeak * 3.5, 0.0, 1.0);
        double smoothing = targetLevel > _smoothedMicLevel ? 0.58 : 0.22;
        _smoothedMicLevel += (targetLevel - _smoothedMicLevel) * smoothing;

        // Symmetric bell profile so center bars peak tallest like a liquid Gemini voice wave
        ReadOnlySpan<double> weights = stackalloc double[] { 0.38, 0.58, 0.78, 0.94, 1.0, 0.94, 0.78, 0.58, 0.38 };

        for (int i = 0; i < _voiceWaveBars.Length; i++)
        {
            double wave = 0.5 + 0.5 * Math.Sin(_voiceWavePhase + i * 0.85);
            double harmonic = 0.5 + 0.5 * Math.Sin(_voiceWavePhase * 1.65 - i * 0.62);
            double motion = 0.62 * wave + 0.38 * harmonic;

            // Gentle idle ripple when quiet + expressive live bounce when speaking
            double idleHeight = 4.0 + 4.5 * motion * weights[i];
            double voiceBoost = _smoothedMicLevel * 15.5 * (0.42 + 0.58 * motion) * weights[i];
            _voiceWaveBars[i].Height = Math.Clamp(idleHeight + voiceBoost, 3.5, 24.0);
        }
    }

    public void UpdateVoiceTranscript(string transcript)
    {
        if (VoiceListeningBanner.Visibility != Visibility.Visible)
            return;

        if (!string.IsNullOrEmpty(transcript) && !string.Equals(PromptTextBox.Text, transcript, StringComparison.Ordinal))
        {
            PromptTextBox.Text = transcript;
            PromptTextBox.CaretIndex = PromptTextBox.Text.Length;
        }
    }

    public void CommitVoiceTurn(string finalTranscript)
    {
        StopVoiceBanner();

        if (string.IsNullOrWhiteSpace(finalTranscript))
            return;

        if (!_isExpanded && ActualWidth > 0 && ActualHeight > 0)
        {
            _anchoredCenterXDip = Left + ActualWidth / 2.0;
            _anchoredBottomDip = Top + ActualHeight;
        }

        if (string.IsNullOrWhiteSpace(_fallbackTitle))
        {
            _fallbackTitle = BuildFallbackTitle(finalTranscript, Array.Empty<AttachmentItem>());
        }

        PromptTextBox.Clear();
        SetExpandedMode(true);
        AppendTurnUi(finalTranscript, Array.Empty<AttachmentItem>());

        _isStreaming = true;
        _autoScrollEnabled = true;
        _lastRenderedMarkdown = string.Empty;
        UpdateHeaderPresentation(isStreaming: true, isThinking: true);
        UpdateSendButtonState();
    }

    public async void EndVoiceListeningWithoutSend(string? notice = null)
    {
        int version = ++_voiceBannerVersion;
        _isVoiceListening = false;
        if (!string.IsNullOrWhiteSpace(notice))
        {
            _voiceWaveTimer.Stop();
            VoiceWaveformPanel.Visibility = Visibility.Collapsed;
            VoiceStatusLabel.Text = notice;
            VoiceStatusLabel.Visibility = Visibility.Visible;
            await Task.Delay(1400);
            if (_voiceBannerVersion != version)
                return;
        }

        StopVoiceBanner();
        PromptTextBox.Focus();
    }

    private void StopVoiceBanner()
    {
        _isVoiceListening = false;
        _voiceWaveTimer.Stop();
        VoiceWaveformPanel.Visibility = Visibility.Visible;
        VoiceWaveformPanel.Opacity = 1.0;
        VoiceStatusLabel.Visibility = Visibility.Collapsed;
        VoiceStatusLabel.Text = string.Empty;
        foreach (var bar in _voiceWaveBars)
        {
            bar.Height = 4.0;
        }
        VoiceListeningBanner.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// Updates the live streaming response inside the expanded Pill card.
    /// Must be called on the WPF UI thread.
    /// </summary>
    public void UpdateStreamingResponse(GeminiResponseUpdate update)
    {
        if (!_isExpanded || _activeTurn is null)
            return;

        if (!string.IsNullOrWhiteSpace(update.ConversationTitle))
        {
            _liveConversationTitle = update.ConversationTitle.Trim();
        }

        if (!string.IsNullOrWhiteSpace(update.Markdown))
        {
            _activeTurn.Markdown = update.Markdown;
            _activeTurn.ThinkingText.Visibility = Visibility.Collapsed;
            _activeTurn.ResponseBox.Visibility = Visibility.Visible;

            if (!string.Equals(update.Markdown, _lastRenderedMarkdown, StringComparison.Ordinal))
            {
                _lastRenderedMarkdown = update.Markdown;
                _activeTurn.ResponseBox.Document = PillMarkdownRenderer.Render(update.Markdown, _isLightTheme);
                if (_autoScrollEnabled)
                {
                    ConversationScrollViewer.ScrollToEnd();
                }
            }
        }
        else if (!string.IsNullOrWhiteSpace(update.ErrorMessage))
        {
            _activeTurn.ThinkingText.Text = update.ErrorMessage;
            _activeTurn.ThinkingText.Foreground = ErrorTextBrush;
            _activeTurn.ThinkingText.Visibility = Visibility.Visible;
        }
        else if (update.IsThinking)
        {
            _activeTurn.ThinkingText.Text = "Thinking...";
            _activeTurn.ThinkingText.Foreground = MutedTextBrush;
            _activeTurn.ThinkingText.Visibility = Visibility.Visible;
        }

        if (update.IsComplete)
        {
            _isStreaming = false;
            UpdateHeaderPresentation(isStreaming: false, isThinking: false);

            if (!string.IsNullOrWhiteSpace(_activeTurn.Markdown))
            {
                bool responseRtl = PillMarkdownRenderer.IsRtlText(_activeTurn.Markdown);
                _activeTurn.ActionBar.HorizontalAlignment = responseRtl ? HorizontalAlignment.Right : HorizontalAlignment.Left;
                _activeTurn.ActionBar.Margin = responseRtl ? new Thickness(0, 4, -4, 6) : new Thickness(-4, 4, 0, 6);
                _activeTurn.ActionBar.Visibility = Visibility.Visible;
                if (_autoScrollEnabled)
                {
                    ConversationScrollViewer.ScrollToEnd();
                }
            }
            else if (string.IsNullOrWhiteSpace(update.ErrorMessage))
            {
                _activeTurn.ThinkingText.Text = "Response ready — click Expand to view in full.";
                _activeTurn.ThinkingText.Foreground = MutedTextBrush;
                _activeTurn.ThinkingText.Visibility = Visibility.Visible;
            }

            UpdateSendButtonState();
            PromptTextBox.Focus();
        }
        else
        {
            UpdateHeaderPresentation(isStreaming: true, isThinking: update.IsThinking);
        }
    }

    /// <summary>
    /// Renders a realistic Expanded Pill preview locally (zero network / zero Gemini chat history mutation).
    /// </summary>
    public void ShowExpandedPreview(
        string title = "ترحيب وتحية",
        string userPrompt = "هلا",
        string assistantMarkdown = "هلا والله! شلون أقدر أساعدك اليوم؟")
    {
        ResetToCompactPill();
        _liveConversationTitle = title;
        _fallbackTitle = userPrompt;

        SetExpandedMode(true);
        AppendTurnUi(userPrompt, Array.Empty<AttachmentItem>());
        UpdateStreamingResponse(new GeminiResponseUpdate(
            Markdown: assistantMarkdown,
            IsThinking: false,
            IsStreaming: false,
            IsComplete: true,
            ErrorMessage: null,
            ConversationTitle: title));

        ShowAndFocus();
    }

    public void ResetToCompactPill()
    {
        _isStreaming = false;
        _lastRenderedMarkdown = string.Empty;
        _liveConversationTitle = null;
        _fallbackTitle = null;
        _activeTurn = null;
        ConversationTurnsPanel.Children.Clear();
        SetExpandedMode(false);
        SetHeaderSparkActive(false);
        UpdateSendButtonState();
    }

    private void SetExpandedMode(bool expanded)
    {
        _isExpanded = expanded;

        PillCard.Width = expanded ? ExpandedCardWidthDip : CompactCardWidthDip;
        PillCard.Padding = expanded ? new Thickness(0) : new Thickness(26, 22, 20, 18);
        PillCard.Background = (Brush)FindResource(expanded ? "ExpandedShellBackgroundBrush" : "PillSurfaceBrush");
        PillCard.BorderBrush = (Brush)FindResource(expanded ? "ExpandedBorderBrush" : "PillBorderBrush");

        PillCardShadow.BlurRadius = expanded ? 34 : 24;
        PillCardShadow.ShadowDepth = expanded ? 10 : 7;
        PillCardShadow.Opacity = _isLightTheme
            ? (expanded ? 0.22 : 0.18)
            : (expanded ? 0.72 : 0.56);

        ExpandedHeaderBar.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        ConversationArea.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        PillExpandButton.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
        PillNewChatToggle.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
        ModeSwitcherBorder.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;

        if (expanded)
        {
            ComposerCard.Background = (Brush)FindResource("ComposerCardSurfaceBrush");
            ComposerCard.BorderBrush = (Brush)FindResource("ComposerCardBorderBrush");
            ComposerCard.BorderThickness = new Thickness(1);
            ComposerCard.CornerRadius = new CornerRadius(24);
            ComposerCard.Padding = new Thickness(20, 15, 16, 13);
            ComposerCard.Margin = new Thickness(12, 8, 12, 12);

            ComposerInputRow.MinHeight = 42;
            PromptInputContainer.Margin = new Thickness(0, 0, 4, 2);
            PromptPlaceholder.Text = "Ask a follow-up";
            PromptPlaceholder.FontSize = 17.5;
            PromptPlaceholder.Foreground = (Brush)FindResource("ExpandedPlaceholderTextBrush");
            ScreenCaptureButton.Background = (Brush)FindResource("CaptureCircleExpandedBrush");
        }
        else
        {
            ComposerCard.Background = Brushes.Transparent;
            ComposerCard.BorderBrush = Brushes.Transparent;
            ComposerCard.BorderThickness = new Thickness(0);
            ComposerCard.CornerRadius = new CornerRadius(0);
            ComposerCard.Padding = new Thickness(0);
            ComposerCard.Margin = new Thickness(0);

            ComposerInputRow.MinHeight = 58;
            PromptInputContainer.Margin = new Thickness(0, 5, 12, 4);
            PromptPlaceholder.Text = "Ask Gemini";
            PromptPlaceholder.FontSize = 19;
            PromptPlaceholder.Foreground = (Brush)FindResource("PlaceholderTextBrush");
            ScreenCaptureButton.Background = (Brush)FindResource("CaptureCircleBrush");
        }

        UpdatePromptDirectionAndFont();
    }

    private void UpdateHeaderPresentation(bool isStreaming, bool isThinking)
    {
        string displayTitle = !string.IsNullOrWhiteSpace(_liveConversationTitle)
            ? _liveConversationTitle!
            : !string.IsNullOrWhiteSpace(_fallbackTitle)
                ? _fallbackTitle!
                : isThinking ? "Thinking..." : "Gemini";

        bool titleRtl = PillMarkdownRenderer.IsRtlText(displayTitle);
        PillHeaderTitleText.FlowDirection = titleRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        PillHeaderTitleText.Text = displayTitle;
        PillHeaderTitleText.ToolTip = displayTitle;

        SetHeaderSparkActive(isStreaming);
    }

    private void SetHeaderSparkActive(bool active)
    {
        if (active)
        {
            if (PillHeaderStreamingSpark.Visibility != Visibility.Visible)
            {
                PillHeaderStreamingSpark.Visibility = Visibility.Visible;
                var pulse = new DoubleAnimation(1.0, 0.32, TimeSpan.FromMilliseconds(750))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                };
                PillHeaderStreamingSpark.BeginAnimation(OpacityProperty, pulse);
            }
        }
        else
        {
            PillHeaderStreamingSpark.BeginAnimation(OpacityProperty, null);
            PillHeaderStreamingSpark.Opacity = 1.0;
            PillHeaderStreamingSpark.Visibility = Visibility.Collapsed;
        }
    }

    private static string BuildFallbackTitle(string prompt, IReadOnlyList<AttachmentItem> attachments)
    {
        if (!string.IsNullOrWhiteSpace(prompt))
        {
            string firstLine = prompt.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault()?.Trim() ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(firstLine))
            {
                return firstLine.Length > 34 ? firstLine[..33].TrimEnd() + "…" : firstLine;
            }
        }

        if (attachments.Count > 0)
        {
            string name = attachments[0].FileName;
            return name.Length > 30 ? name[..29] + "…" : name;
        }

        return "Gemini";
    }

    private void AppendTurnUi(string prompt, IReadOnlyList<AttachmentItem> attachments)
    {
        // 1) User Prompt Bubble (plush matte dark pill matching official Gemini)
        string displayPrompt = prompt;
        if (attachments.Count > 0)
        {
            string attachSummary = string.Join(", ", attachments.Select(a => a.FileName));
            displayPrompt = string.IsNullOrWhiteSpace(displayPrompt)
                ? $"📎 {attachSummary}"
                : $"{displayPrompt}\n📎 {attachSummary}";
        }

        bool promptRtl = PillMarkdownRenderer.IsRtlText(displayPrompt);
        bool isShortSingleLine = displayPrompt.Length <= 10 && !displayPrompt.Contains('\n');

        var userBubble = new Border
        {
            Background = UserBubbleBgBrush,
            BorderBrush = UserBubbleBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(22),
            MinWidth = isShortSingleLine ? 64 : 0,
            Padding = new Thickness(18, 10, 18, 10),
            Margin = new Thickness(
                promptRtl ? 48 : 0,
                ConversationTurnsPanel.Children.Count > 0 ? 18 : 4,
                promptRtl ? 0 : 48,
                18),
            HorizontalAlignment = promptRtl ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Child = new TextBlock
            {
                Text = displayPrompt,
                TextWrapping = TextWrapping.Wrap,
                FlowDirection = promptRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                HorizontalAlignment = isShortSingleLine ? HorizontalAlignment.Center : HorizontalAlignment.Stretch,
                TextAlignment = isShortSingleLine ? TextAlignment.Center : TextAlignment.Left,
                FontFamily = promptRtl ? ResponseArabicFontFamily : LatinFontFamily,
                FontSize = promptRtl ? 15 : 14.5,
                Foreground = UserBubbleTextBrush
            }
        };
        ConversationTurnsPanel.Children.Add(userBubble);

        // 2) Live Gemini Response Container
        var thinkingText = new TextBlock
        {
            Text = "Thinking...",
            FontFamily = LatinFontFamily,
            FontSize = 13.5,
            FontStyle = FontStyles.Italic,
            Foreground = MutedTextBrush,
            Margin = new Thickness(4, 2, 4, 8)
        };

        var responseBox = new RichTextBox
        {
            IsReadOnly = true,
            IsDocumentEnabled = true,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(2, 0, 2, 2),
            Margin = new Thickness(0, 0, 0, 2),
            SelectionBrush = SelectionCyanBrush,
            SelectionOpacity = 0.45,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Visibility = Visibility.Collapsed
        };

        // Forward mouse wheel events so scrolling anywhere over the response scrolls the conversation cleanly.
        responseBox.PreviewMouseWheel += (_, e) =>
        {
            e.Handled = true;
            ConversationScrollViewer.ScrollToVerticalOffset(ConversationScrollViewer.VerticalOffset - e.Delta * 0.6);
        };

        // 3) Per-Response Subtle Action Row (hidden until response completes)
        var actionBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 6, 0, 6)
        };

        var turnUi = new ResponseTurnUi
        {
            ThinkingText = thinkingText,
            ResponseBox = responseBox,
            ActionBar = actionBar
        };

        // Copy button with inline checkmark + "Copied" micro-feedback
        var copyPath = new System.Windows.Shapes.Path
        {
            Data = CopyIconGeometry,
            StrokeThickness = 1.45,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };
        var copyCanvas = new Canvas { Width = 15, Height = 15 };
        copyCanvas.Children.Add(copyPath);

        var copyFeedbackLabel = new TextBlock
        {
            Text = "Copied",
            FontFamily = LatinFontFamily,
            FontSize = 11.5,
            FontWeight = FontWeights.Medium,
            Foreground = CopiedFeedbackBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(5, 0, 2, 0),
            Visibility = Visibility.Collapsed
        };

        var copyContent = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        copyContent.Children.Add(copyCanvas);
        copyContent.Children.Add(copyFeedbackLabel);

        var copyButton = new Button
        {
            Style = (Style)FindResource("ResponseActionButtonStyle"),
            ToolTip = "Copy response",
            Content = copyContent
        };
        copyPath.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground")
        {
            Source = copyButton
        });

        copyButton.Click += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(turnUi.Markdown)) return;
            try
            {
                Clipboard.SetText(turnUi.Markdown);
                copyPath.Data = CheckIconGeometry;
                copyButton.Foreground = CopiedFeedbackBrush;
                copyFeedbackLabel.Visibility = Visibility.Visible;
                await Task.Delay(1400);
                copyPath.Data = CopyIconGeometry;
                copyButton.ClearValue(ForegroundProperty);
                copyFeedbackLabel.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Turn copy failed: {ex.Message}");
            }
        };

        // Subtle Continue in Full Window micro-button
        var expandPath = new System.Windows.Shapes.Path
        {
            Data = MicroExpandGeometry,
            StrokeThickness = 1.5,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };
        var expandCanvas = new Canvas { Width = 14, Height = 14 };
        expandCanvas.Children.Add(expandPath);

        var expandMicroButton = new Button
        {
            Style = (Style)FindResource("ResponseActionButtonStyle"),
            Margin = new Thickness(4, 0, 0, 0),
            ToolTip = "Continue in Full Window",
            Content = expandCanvas
        };
        expandPath.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new System.Windows.Data.Binding("Foreground")
        {
            Source = expandMicroButton
        });
        expandMicroButton.Click += ExpandToFull_Click;

        actionBar.Children.Add(copyButton);
        actionBar.Children.Add(expandMicroButton);

        ConversationTurnsPanel.Children.Add(thinkingText);
        ConversationTurnsPanel.Children.Add(responseBox);
        ConversationTurnsPanel.Children.Add(actionBar);

        _activeTurn = turnUi;

        ConversationScrollViewer.ScrollToEnd();
    }

    private void ConversationScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentHeightChange == 0)
        {
            double distFromBottom = ConversationScrollViewer.ExtentHeight - ConversationScrollViewer.ViewportHeight - ConversationScrollViewer.VerticalOffset;
            _autoScrollEnabled = distFromBottom <= 28;
        }
    }

    private void ResetConversation_Click(object sender, RoutedEventArgs e)
    {
        StopGenerationRequested?.Invoke();
        ResetToCompactPill();
        NewChatRequested?.Invoke();
        PromptTextBox.Focus();
    }

    private void ClosePill_Click(object sender, RoutedEventArgs e)
    {
        HidePill();
    }

    // =========================================================================
    // BUTTON, DRAG & WINDOW HANDLERS
    // =========================================================================

    private void PillCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.ButtonState == MouseButtonState.Pressed)
        {
            double prevLeft = Left;
            double prevTop = Top;
            _isDragging = true;
            try
            {
                DragMove();
            }
            catch
            {
            }
            finally
            {
                _isDragging = false;
            }

            if (Math.Abs(Left - prevLeft) > 0.5 || Math.Abs(Top - prevTop) > 0.5)
            {
                _anchoredCenterXDip = Left + ActualWidth / 2.0;
                _anchoredBottomDip = Top + ActualHeight;
                if (!_isExpanded)
                {
                    SavePillPosition();
                }
            }
        }
    }

    private void AttachFile_Click(object sender, RoutedEventArgs e)
    {
        if (_isOpeningFileDialog) return;
        _isOpeningFileDialog = true;
        try
        {
            var dialog = new OpenFileDialog
            {
                Title = "Attach files to Gemini",
                Multiselect = true,
                Filter = "All Supported Files|*.png;*.jpg;*.jpeg;*.webp;*.gif;*.pdf;*.txt;*.md;*.csv;*.json;*.docx;*.xlsx;*.pptx;*.cs;*.py;*.js;*.ts;*.html;*.css|Images|*.png;*.jpg;*.jpeg;*.webp;*.gif;*.bmp|All Files|*.*"
            };

            if (dialog.ShowDialog(this) == true)
            {
                foreach (string file in dialog.FileNames)
                {
                    AddFileAttachment(file);
                }
            }
        }
        finally
        {
            _isOpeningFileDialog = false;
        }

        PromptTextBox.Focus();
    }

    private async void CaptureScreen_Click(object sender, RoutedEventArgs e)
    {
        if (_isCapturingScreen) return;
        _isCapturingScreen = true;

        try
        {
            // Temporarily hide the Pill so it doesn't appear inside the captured screenshot.
            Hide();
            await Task.Delay(110);

            AttachmentItem item = await Task.Run(ScreenCaptureService.CaptureActiveMonitorAttachment);

            Show();
            _attachments.Add(AttachmentChipViewModel.FromItem(item));

            if (_hwnd != IntPtr.Zero)
            {
                NativeMethods.ForceForegroundWindow(_hwnd);
            }
            Activate();
            PromptTextBox.Focus();

            AppLogger.Info($"Captured active screen ({item.Data.Length} bytes).");
        }
        catch (Exception ex)
        {
            AppLogger.Error("Screen capture failed.", ex);
            Show();
            Activate();
            PromptTextBox.Focus();
        }
        finally
        {
            _isCapturingScreen = false;
        }
    }

    private void RemoveAttachment_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: AttachmentChipViewModel chip })
        {
            _attachments.Remove(chip);
        }
        PromptTextBox.Focus();
    }

    private void SendPrompt_Click(object sender, RoutedEventArgs e)
    {
        SubmitCurrentPrompt();
    }

    private void ModeSegment_Click(object sender, RoutedEventArgs e)
    {
        PromptTextBox.Focus();
    }

    private void ExpandToFull_Click(object sender, RoutedEventArgs e)
    {
        HidePill();
        ExpandToFullRequested?.Invoke();
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            {
                foreach (string file in files)
                {
                    if (File.Exists(file))
                    {
                        AddFileAttachment(file);
                    }
                }
            }
            e.Handled = true;
            PromptTextBox.Focus();
        }
    }

    private void PillWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!App.IsShuttingDown)
        {
            e.Cancel = true;
            HidePill();
        }
    }

    // =========================================================================
    // ATTACHMENT CHIP VIEW MODEL
    // =========================================================================

    private sealed class AttachmentChipViewModel
    {
        public AttachmentItem Item { get; }
        public string FileName => Item.FileName;
        public ImageSource? Thumbnail { get; }
        public Visibility ThumbnailVisibility => Thumbnail is not null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility FileIconVisibility => Thumbnail is null ? Visibility.Visible : Visibility.Collapsed;

        private AttachmentChipViewModel(AttachmentItem item, ImageSource? thumbnail)
        {
            Item = item;
            Thumbnail = thumbnail;
        }

        public static AttachmentChipViewModel FromItem(AttachmentItem item)
        {
            ImageSource? thumb = null;
            if (item.IsImage && item.Data.Length > 0)
            {
                try
                {
                    using var ms = new MemoryStream(item.Data);
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 48;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                    bmp.Freeze();
                    thumb = bmp;
                }
                catch
                {
                    thumb = null;
                }
            }

            return new AttachmentChipViewModel(item, thumb);
        }
    }
}

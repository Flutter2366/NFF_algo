using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Envelope.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using LocalText = Envelope.Demo.L10n.Text;

namespace Envelope.Demo;

public sealed partial class MainWindow : Window
{
    private enum FlowMode { Seal, Open }

    private sealed class FlowNode
    {
        public required Border Card { get; init; }
        public required Ellipse Dot { get; init; }
        public required TextBlock Title { get; init; }
        public required TextBlock Hint { get; init; }
        public required TextBlock Detail { get; init; }
        public required TextBlock Time { get; init; }
        private LocalText _detail = new("—", "—");

        public bool HasDetail => _detail.Zh != "—";

        public void SetDetail(LocalText detail)
        {
            _detail = detail;
            Detail.Text = _detail.Value;
        }

        public void AppendDetail(LocalText suffix) => SetDetail(_detail.Append(suffix));

        public void Reset()
        {
            Dot.Fill = PendingBrush;
            SetDetail(new("—", "—"));
            Time.Text = "";
        }

        public void Mark(LocalText detail, TimeSpan? duration = null, bool failed = false, bool showDuration = true)
        {
            Dot.Fill = failed ? FailedBrush : DoneBrush;
            if (detail.Value.Length > 0)
                SetDetail(detail);
            if (showDuration && duration is { } d)
                Time.Text = $"{d.TotalMilliseconds:F3} ms";
        }

        public void MarkRunning()
        {
            Dot.Fill = RunningBrush;
        }

        public void SetLabels(string title, string hint)
        {
            Title.Text = title;
            Hint.Text = hint;
            Detail.Text = _detail.Value;
            AutomationProperties.SetName(Card, title);
        }
    }

    private const int LogCapacity = 400;
    private static readonly Brush PendingBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 150, 150, 150));
    private static readonly Brush RunningBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0, 120, 212));
    private static readonly Brush DoneBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 16, 137, 62));
    private static readonly Brush FailedBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 196, 43, 28));
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas");

    private readonly Queue<(DateTime Time, LocalText Text)> _log = new();
    private readonly DispatcherQueue _dispatcher;
    private LocalText _flowPhase = new("待执行", "Pending");
    private (InfoBarSeverity Severity, LocalText Title, LocalText Message) _status =
        (InfoBarSeverity.Informational, new("等待校验", "Awaiting verification"), default);
    private TimeSpan? _base64Duration;
    private bool _refreshingSelectors;
    private int? _inspectedField;
    private FlowNode _sealPlain = null!;
    private FlowNode _sealUtf8 = null!;
    private FlowNode _sealToken = null!;
    private FlowNode _sealHkdf = null!;
    private FlowNode _sealGcm = null!;
    private FlowNode _sealInnerB64 = null!;
    private FlowNode _sealOuterB64 = null!;
    private TextBlock _sealB64CombinedTime = null!;
    private TextBlock _anatomyFieldDetail = null!;

    private FlowNode _openParse = null!;
    private FlowNode _openToken = null!;
    private FlowNode _openHkdf = null!;
    private FlowNode _openGcm = null!;
    private FlowNode _openUtf8 = null!;

    private readonly List<Panel> _flowPanelsToClear = [];
    private readonly List<Border> _flowBordersToClear = [];

    // Real measurements recorded per envelope (A/B) so switching the selector can replay true numbers.
    private readonly Dictionary<string, List<(string Name, string Details, TimeSpan Duration)>> _sealSteps = new();
    private readonly Dictionary<string, List<(string Name, string Details, TimeSpan Duration)>> _openSteps = new();
    private (string Details, TimeSpan Duration)? _sealTokenStep;
    private readonly Dictionary<LocalText, (int Count, double TotalMs, double MaxMs)> _stepStats = new();
    private List<(string Source, string Name, string Details, TimeSpan Duration)>? _lastReplaySteps;
    private FlowMode _lastReplayMode = FlowMode.Seal;
    private string _lastPlainA = "";
    private string _lastPlainB = "";
    private int _lastBytesA;
    private int _lastBytesB;
    private bool _openVerified;
    private bool _replaying;
    private CancellationTokenSource? _replayCts;
    private bool _flowUserExpanded;

    private DemoEnvelope? _envelope;
    private bool _ready;
    private bool _busy;
    private bool _closed;
    private int _workbenchColumns = 1;
    private int _flowLayoutBucket = -1;
    private FlowMode _flowView = FlowMode.Seal;
    private FlowMode _activeOperation = FlowMode.Seal;

    public MainWindow()
    {
        _dispatcher = DispatcherQueue;
        InitializeComponent();
        ApplyWindowIcon();
        AttachTextBoxResizers();
        BuildFlowNodes();
        SetFlowView(FlowMode.Seal, forceLayout: true);
        ApplyLanguage();
        L10n.Changed += ApplyLanguage;
        SizeWindow();
        Closed += (_, _) =>
        {
            L10n.Changed -= ApplyLanguage;
            _closed = true;
            if (!_busy)
                DropEnvelope();
        };
        _ready = true;
        WriteLog(new("就绪 · 可选择场景随机填充示例或直接输入两段信息。", "Ready · pick a preset and fill a random sample, or type two messages."));
    }

    private void ApplyWindowIcon()
    {
        string iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "nff.ico");
        if (File.Exists(iconPath))
            AppWindow.SetIcon(iconPath);
    }

    private void AttachTextBoxResizers()
    {
        BindVerticalResizer(InputAGrip, InputA, 88, 460);
        BindVerticalResizer(InputBGrip, InputB, 88, 460);
        BindVerticalResizer(WireGrip, WireText, 88, 460);
        BindVerticalResizer(OutputAGrip, OutputA, 88, 460);
        BindVerticalResizer(OutputBGrip, OutputB, 88, 460);
        BindVerticalResizer(LogGrip, LogText, 120, 520);
    }

    private void BindVerticalResizer(Border grip, TextBox target, double minHeight, double maxHeight)
    {
        bool dragging = false;
        double startY = 0;
        double startHeight = 0;
        var pill = grip.Child as Border;

        grip.PointerEntered += (_, _) =>
        {
            if (pill is not null)
                pill.Opacity = 0.9;
        };
        grip.PointerExited += (_, _) =>
        {
            if (!dragging && pill is not null)
                pill.Opacity = 0.45;
        };
        grip.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed)
                return;
            dragging = true;
            startY = e.GetCurrentPoint(Shell).Position.Y;
            startHeight = double.IsNaN(target.Height) ? target.ActualHeight : target.Height;
            grip.CapturePointer(e.Pointer);
            if (pill is not null)
                pill.Opacity = 1.0;
            e.Handled = true;
        };
        grip.PointerMoved += (_, e) =>
        {
            if (!dragging)
                return;
            double delta = e.GetCurrentPoint(Shell).Position.Y - startY;
            target.Height = Math.Clamp(startHeight + delta, minHeight, maxHeight);
            e.Handled = true;
        };
        grip.PointerReleased += (_, e) =>
        {
            if (!dragging)
                return;
            dragging = false;
            grip.ReleasePointerCapture(e.Pointer);
            if (pill is not null)
                pill.Opacity = 0.45;
            e.Handled = true;
        };
        grip.PointerCaptureLost += (_, _) =>
        {
            dragging = false;
            if (pill is not null)
                pill.Opacity = 0.45;
        };
    }

    private void ScrollToTop(TextBox box)
    {
        box.SelectionStart = 0;
        box.SelectionLength = 0;
        _dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (!_closed && FindScrollViewer(box) is { } scroll)
                scroll.ChangeView(null, 0, null, disableAnimation: true);
        });
    }

    private void SizeWindow()
    {
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        uint dpi = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
        double scale = dpi == 0 ? 1 : dpi / 96d;
        int inset = (int)Math.Round(24 * scale);
        int width = Math.Min((int)Math.Round(1280 * scale), Math.Max(1, work.Width - inset));
        int height = Math.Min((int)Math.Round(940 * scale), Math.Max(1, work.Height - inset));
        AppWindow.MoveAndResize(new RectInt32(work.X + (work.Width - width) / 2,
            work.Y + (work.Height - height) / 2, width, height));
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    // ---------------------------------------------------------------- 算法流程带

    private void BuildFlowNodes()
    {
        _sealPlain = CreateFlowNode(
            L10n.T("明文", "Plaintext"),
            L10n.T("输入文本 · 不参与密钥派生", "Input text · never feeds key derivation"),
            "SealPlainNode", "SealPlainDetail");
        _sealUtf8 = CreateFlowNode(
            L10n.T("UTF-8 编码", "UTF-8 encoding"),
            L10n.T("字符 → 字节序列，中文 3 B/字 · Emoji 4 B/字", "chars → bytes; CJK 3 B/char · emoji 4 B/char"),
            "SealUtf8Node", "SealUtf8Detail");
        _sealToken = CreateFlowNode(
            L10n.T("临时 token", "Temporary token"),
            L10n.T("会话级随机熵 · 32 B → 64 B hex · 流程图不展示值", "Session entropy · 32 B → 64 hex chars · value omitted here"),
            "SealTokenNode", "SealTokenDetail");
        _sealHkdf = CreateFlowNode(
            L10n.T("HKDF-SHA-256", "HKDF-SHA-256"),
            L10n.T("RFC 5869 · salt=∅ · info=entry-response → 32 B 密钥", "RFC 5869 · salt=∅ · info=entry-response → 32 B key"),
            "SealHkdfNode", "SealHkdfDetail");
        _sealGcm = CreateFlowNode(
            L10n.T("AES-256-GCM", "AES-256-GCM"),
            L10n.T("AEAD · 256-bit Key · 96-bit 随机 Nonce · 128-bit Tag · AAD=entry-response", "AEAD · 256-bit key · 96-bit random nonce · 128-bit tag · AAD=entry-response"),
            "SealGcmNode", "SealGcmDetail");
        _sealInnerB64 = CreateFlowNode(
            L10n.T("内层 Base64", "Inner Base64"),
            L10n.T("B64(nonce)‖B64(tag)‖B64(密文) · 偏移 0 / 16 / 40", "B64(nonce)‖B64(tag)‖B64(ct) · offsets 0 / 16 / 40"),
            "SealInnerB64Node", "SealInnerB64Detail");
        _sealOuterB64 = CreateFlowNode(
            L10n.T("外层 Base64", "Outer Base64"),
            L10n.T("对内层 ASCII 字符串再编码 · 仅为文本化传输（非加密）", "encodes the inner ASCII again · transport text only (not encryption)"),
            "SealOuterB64Node", "SealOuterB64Detail");
        _sealB64CombinedTime = new TextBlock
        {
            Text = L10n.T("双层封装合计：—", "Double-Base64 total: —"),
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
        };
        AutomationProperties.SetAutomationId(_sealB64CombinedTime, "SealB64CombinedTime");

        _openParse = CreateFlowNode(
            L10n.T("解析信封 · 严格 Base64", "Parse envelope · strict Base64"),
            L10n.T("外层解码 → 偏移 16 / 40 切分 nonce、tag、密文并校验长度", "outer decode → split nonce/tag/ct at 16 / 40, validate lengths"),
            "OpenParseNode", "OpenParseDetail");
        _openToken = CreateFlowNode(
            L10n.T("临时 token", "Temporary token"),
            L10n.T("读取本次会话 token · 与加密时完全一致", "reads this session's token · identical to sealing"),
            "OpenTokenNode", "OpenTokenDetail");
        _openHkdf = CreateFlowNode(
            L10n.T("HKDF-SHA-256", "HKDF-SHA-256"),
            L10n.T("同款派生参数 → 得到同一把 32 B 密钥", "same derivation parameters → the same 32 B key"),
            "OpenHkdfNode", "OpenHkdfDetail");
        _openGcm = CreateFlowNode(
            L10n.T("验证 tag 并解密", "Verify tag & decrypt"),
            L10n.T("AES-256-GCM · 先验 128-bit Tag，失配即中止（619）· 不输出明文", "AES-256-GCM · verify 128-bit tag first; mismatch aborts (619) · no plaintext"),
            "OpenGcmNode", "OpenGcmDetail");
        _openUtf8 = CreateFlowNode(
            L10n.T("还原文本 · UTF-8", "Decode text · UTF-8"),
            L10n.T("严格 UTF-8 解码 · 非法序列拒绝（620）", "strict UTF-8 decode · invalid sequences rejected (620)"),
            "OpenUtf8Node", "OpenUtf8Detail");

        ResetFlow();
    }

    private FlowNode CreateFlowNode(string titleText, string hintText, string cardId, string detailId)
    {
        var dot = new Ellipse { Width = 9, Height = 9, Fill = PendingBrush, VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock
        {
            Text = titleText,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap
        };
        var hint = new TextBlock
        {
            Text = hintText,
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
        };
        var detail = new TextBlock
        {
            Text = "—",
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = MonoFont
        };
        AutomationProperties.SetAutomationId(detail, detailId);
        var time = new TextBlock
        {
            Text = "",
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
        };

        var head = new Grid { ColumnSpacing = 6 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.Children.Add(dot);
        Grid.SetColumn(title, 1);
        head.Children.Add(title);

        var body = new StackPanel { Spacing = 3, Margin = new Thickness(0, 5, 0, 0) };
        body.Children.Add(hint);
        body.Children.Add(detail);
        body.Children.Add(time);

        var card = new Border
        {
            Style = (Style)Application.Current.Resources["FlowCard"],
            Child = new StackPanel { Children = { head, body } },
            MinWidth = 0
        };
        AutomationProperties.SetName(card, titleText);
        AutomationProperties.SetAutomationId(card, cardId);

        return new FlowNode { Card = card, Dot = dot, Title = title, Hint = hint, Detail = detail, Time = time };
    }

    private void FlowModeSeal_Click(object sender, RoutedEventArgs e) => SetFlowView(FlowMode.Seal);

    private void FlowModeOpen_Click(object sender, RoutedEventArgs e) => SetFlowView(FlowMode.Open);

    private void SetFlowView(FlowMode mode, bool forceLayout = false)
    {
        bool changed = _flowView != mode;
        _flowView = mode;
        var accent = (Style)Application.Current.Resources["AccentButtonStyle"];
        FlowModeSealButton.Style = mode == FlowMode.Seal ? accent : null;
        FlowModeOpenButton.Style = mode == FlowMode.Open ? accent : null;
        if (changed || forceLayout)
        {
            // The grid must be rebuilt on every view switch: seal and open attach different cards,
            // even when the width bucket (and therefore the layout shape) is unchanged.
            int bucket = FlowBucketForWidth(FlowHostPanel.ActualWidth > 0 ? FlowHostPanel.ActualWidth : 900);
            _flowLayoutBucket = bucket;
            ApplyFlowVisibility(bucket);
            LayoutFlow(bucket);
        }
        RefreshFlowForSelection();
    }

    private static int FlowBucketForWidth(double width) => width >= 820 ? 2 : width >= 460 ? 1 : 0;

    private void FlowHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        int bucket = FlowBucketForWidth(e.NewSize.Width);
        if (bucket != _flowLayoutBucket)
        {
            _flowLayoutBucket = bucket;
            ApplyFlowVisibility(bucket);
            LayoutFlow(bucket);
        }
    }

    private void FlowExpandToggle_Click(object sender, RoutedEventArgs e)
    {
        _flowUserExpanded = !_flowUserExpanded;
        ApplyFlowVisibility(_flowLayoutBucket < 0 ? FlowBucketForWidth(FlowHostPanel.ActualWidth) : _flowLayoutBucket);
    }

    private void ApplyFlowVisibility(int bucket)
    {
        bool compact = bucket == 0 && !_flowUserExpanded;
        FlowSummaryBar.Visibility = bucket == 0 ? Visibility.Visible : Visibility.Collapsed;
        FlowGrid.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        FlowExpandToggle.Content = _flowUserExpanded ? L10n.T("收起", "Collapse") : L10n.T("展开流程", "Expand flow");
        if (bucket >= 1)
            _flowUserExpanded = false;
    }

    private void DetachFlowContainers()
    {
        foreach (var panel in _flowPanelsToClear)
            panel.Children.Clear();
        foreach (var border in _flowBordersToClear)
            border.Child = null;
        _flowPanelsToClear.Clear();
        _flowBordersToClear.Clear();
        FlowGrid.Children.Clear();
        FlowGrid.ColumnDefinitions.Clear();
        FlowGrid.RowDefinitions.Clear();
    }

    private Border TrackBorder(Border border)
    {
        _flowBordersToClear.Add(border);
        return border;
    }

    private T TrackPanel<T>(T panel) where T : Panel
    {
        _flowPanelsToClear.Add(panel);
        return panel;
    }

    private static FontIcon FlowArrow(bool horizontal) => new()
    {
        Glyph = horizontal ? "\uE76C" : "\uE74B",
        FontSize = 11,
        Opacity = 0.6,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };

    private StackPanel MergeBadge(bool horizontal)
    {
        var label = new TextBlock
        {
            Text = horizontal ? L10n.T("汇入", "merge") : L10n.T("两条支线汇入", "both branches merge"),
            FontSize = 11,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var panel = TrackPanel(new StackPanel
        {
            Orientation = horizontal ? Orientation.Vertical : Orientation.Horizontal,
            Spacing = horizontal ? 2 : 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });
        panel.Children.Add(label);
        panel.Children.Add(FlowArrow(horizontal));
        return panel;
    }

    private Border BuildBranchBox(string branchTitle, bool pairHorizontal, params FrameworkElement[] nodes)
    {
        var heading = new TextBlock
        {
            Text = branchTitle,
            FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
        };

        var content = TrackPanel(new Grid { RowSpacing = 6, ColumnSpacing = 6 });
        if (nodes.Length == 1)
        {
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.Children.Add(nodes[0]);
        }
        else if (pairHorizontal)
        {
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int i = 0; i < nodes.Length; i++)
            {
                if (i > 0)
                    content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }
            for (int i = 0; i < nodes.Length; i++)
            {
                if (i > 0)
                {
                    var arrow = FlowArrow(horizontal: true);
                    Grid.SetColumn(arrow, i * 2 - 1);
                    content.Children.Add(arrow);
                }
                Grid.SetColumn(nodes[i], i * 2);
                content.Children.Add(nodes[i]);
            }
        }
        else
        {
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < nodes.Length; i++)
            {
                if (i > 0)
                    content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }
            for (int i = 0; i < nodes.Length; i++)
            {
                if (i > 0)
                {
                    var arrow = FlowArrow(horizontal: false);
                    Grid.SetRow(arrow, i * 2 - 1);
                    content.Children.Add(arrow);
                }
                Grid.SetRow(nodes[i], i * 2);
                content.Children.Add(nodes[i]);
            }
        }

        var stack = TrackPanel(new StackPanel { Spacing = 6 });
        stack.Children.Add(heading);
        stack.Children.Add(content);

        return TrackBorder(new Border
        {
            Style = (Style)Application.Current.Resources["FlowGroupCard"],
            MinWidth = 0,
            Child = stack
        });
    }

    private Border BuildDoubleBase64Box()
    {
        var heading = new TextBlock
        {
            Text = L10n.T("双层 Base64 封装（编码非加密）", "Double Base64 wrapping (encoding, not encryption)"),
            FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            TextWrapping = TextWrapping.Wrap
        };
        var stack = TrackPanel(new StackPanel { Spacing = 6 });
        stack.Children.Add(heading);
        stack.Children.Add(_sealInnerB64.Card);
        stack.Children.Add(FlowArrow(horizontal: false));
        stack.Children.Add(_sealOuterB64.Card);
        stack.Children.Add(_sealB64CombinedTime);
        return TrackBorder(new Border
        {
            Style = (Style)Application.Current.Resources["FlowGroupCard"],
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Stretch,
            Child = stack
        });
    }

    private void LayoutFlow(int bucket)
    {
        DetachFlowContainers();

        bool wide = bucket == 2;
        bool pairHorizontal = bucket >= 1;

        if (_flowView == FlowMode.Seal)
        {
            var plainBranch = BuildBranchBox(
                L10n.T("支线 1 · 明文路径", "Branch 1 · plaintext path"), pairHorizontal, _sealPlain.Card, _sealUtf8.Card);
            var keyBranch = BuildBranchBox(
                L10n.T("支线 2 · 密钥路径（独立于明文）", "Branch 2 · key path (independent of plaintext)"),
                pairHorizontal, _sealToken.Card, _sealHkdf.Card);
            var b64Box = BuildDoubleBase64Box();

            if (wide)
            {
                FlowGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                FlowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.25, GridUnitType.Star) });
                FlowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                FlowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
                FlowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                FlowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.65, GridUnitType.Star) });

                var branches = TrackPanel(new StackPanel { Spacing = 8 });
                branches.Children.Add(plainBranch);
                branches.Children.Add(keyBranch);

                _sealGcm.Card.VerticalAlignment = VerticalAlignment.Stretch;
                AddToFlowGrid(branches, 0, 0);
                AddToFlowGrid(MergeBadge(horizontal: true), 0, 1);
                AddToFlowGrid(_sealGcm.Card, 0, 2);
                AddToFlowGrid(FlowArrow(horizontal: true), 0, 3);
                AddToFlowGrid(b64Box, 0, 4);
            }
            else
            {
                FlowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                for (int i = 0; i < 6; i++)
                    FlowGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                _sealGcm.Card.VerticalAlignment = VerticalAlignment.Top;
                AddToFlowGrid(plainBranch, 0, 0);
                AddToFlowGrid(keyBranch, 1, 0);
                AddToFlowGrid(MergeBadge(horizontal: false), 2, 0);
                AddToFlowGrid(_sealGcm.Card, 3, 0);
                AddToFlowGrid(FlowArrow(horizontal: false), 4, 0);
                AddToFlowGrid(b64Box, 5, 0);
            }
        }
        else
        {
            var parseBranch = BuildBranchBox(
                L10n.T("支线 1 · 解析信封结构", "Branch 1 · parse envelope structure"), pairHorizontal: false, _openParse.Card);
            var keyBranch = BuildBranchBox(
                L10n.T("支线 2 · 密钥路径（同会话 token）", "Branch 2 · key path (same session token)"),
                pairHorizontal, _openToken.Card, _openHkdf.Card);

            if (wide)
            {
                FlowGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                FlowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.2, GridUnitType.Star) });
                FlowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                FlowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.35, GridUnitType.Star) });
                FlowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                FlowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star) });

                var branches = TrackPanel(new StackPanel { Spacing = 8 });
                branches.Children.Add(parseBranch);
                branches.Children.Add(keyBranch);

                _openGcm.Card.VerticalAlignment = VerticalAlignment.Stretch;
                _openUtf8.Card.VerticalAlignment = VerticalAlignment.Stretch;
                AddToFlowGrid(branches, 0, 0);
                AddToFlowGrid(MergeBadge(horizontal: true), 0, 1);
                AddToFlowGrid(_openGcm.Card, 0, 2);
                AddToFlowGrid(FlowArrow(horizontal: true), 0, 3);
                AddToFlowGrid(_openUtf8.Card, 0, 4);
            }
            else
            {
                FlowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                for (int i = 0; i < 6; i++)
                    FlowGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                _openGcm.Card.VerticalAlignment = VerticalAlignment.Top;
                _openUtf8.Card.VerticalAlignment = VerticalAlignment.Top;
                AddToFlowGrid(parseBranch, 0, 0);
                AddToFlowGrid(keyBranch, 1, 0);
                AddToFlowGrid(MergeBadge(horizontal: false), 2, 0);
                AddToFlowGrid(_openGcm.Card, 3, 0);
                AddToFlowGrid(FlowArrow(horizontal: false), 4, 0);
                AddToFlowGrid(_openUtf8.Card, 5, 0);
            }
        }
    }

    private void AddToFlowGrid(FrameworkElement element, int row, int column)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        FlowGrid.Children.Add(element);
    }

    private string SelectedSource => EnvelopeSelector.SelectedIndex == 1 ? "B" : "A";

    private void ResetSealFlow()
    {
        _sealPlain.Reset();
        _sealUtf8.Reset();
        _sealToken.Reset();
        _sealHkdf.Reset();
        _sealGcm.Reset();
        _sealInnerB64.Reset();
        _sealOuterB64.Reset();
        _base64Duration = null;
        UpdateBase64Time();
    }

    private void UpdateBase64Time() => _sealB64CombinedTime.Text =
        L10n.T("双层封装合计：", "Double-Base64 total: ") +
        (_base64Duration is { } duration ? $"{duration.TotalMilliseconds:F3} ms" : "—");

    private void SetPhase(LocalText phase)
    {
        _flowPhase = phase;
        FlowPhase.Text = phase.Value;
    }

    private void ResetOpenFlow()
    {
        _openParse.Reset();
        _openToken.Reset();
        _openHkdf.Reset();
        _openGcm.Reset();
        _openUtf8.Reset();
    }

    private void ResetFlow()
    {
        ResetSealFlow();
        ResetOpenFlow();
        SetPhase(new("待执行", "Pending"));
    }

    private void ClearRecordings()
    {
        _sealSteps.Clear();
        _openSteps.Clear();
        _sealTokenStep = null;
        _openVerified = false;
        _lastReplaySteps = null;
        ReplayFlowButton.IsEnabled = false;
    }

    private void ApplySealStepNode(string name, string details, TimeSpan duration, bool finalize = true)
    {
        switch (name)
        {
            case "编码明文 · UTF-8":
                MarkNode(_sealUtf8, details, duration, finalize);
                break;
            case "HKDF-SHA-256 派生":
                MarkNode(_sealHkdf, details, duration, finalize);
                break;
            case "AES-256-GCM 加密":
                MarkNode(_sealGcm, details, duration, finalize);
                break;
            case "封装双层 Base64":
                MarkNode(_sealInnerB64, "", null, finalize);
                MarkNode(_sealOuterB64, "", null, finalize);
                if (finalize)
                {
                    _base64Duration = duration;
                    UpdateBase64Time();
                }
                break;
        }
    }

    private void ApplyOpenStepNode(string name, string details, TimeSpan duration, bool finalize = true)
    {
        switch (name)
        {
            case "解析信封 · 严格 Base64":
                MarkNode(_openParse, details, duration, finalize);
                break;
            case "HKDF-SHA-256 派生":
                if (finalize)
                    _openToken.Mark(new("会话内存 · 流程图不展示值", "session memory · value omitted here"), showDuration: false);
                else
                    _openToken.MarkRunning();
                MarkNode(_openHkdf, details, duration, finalize);
                break;
            case "AES-256-GCM 认证并解密":
                MarkNode(_openGcm, details, duration, finalize);
                break;
            case "AES-256-GCM 认证失败":
                if (finalize)
                    _openGcm.Mark(new("标签不通过 · 未输出明文", "tag mismatch · no plaintext"), duration, failed: true);
                else
                    _openGcm.MarkRunning();
                break;
            case "还原文本 · UTF-8":
                MarkNode(_openUtf8, details, duration, finalize);
                break;
        }
    }

    private void MarkNode(FlowNode node, string details, TimeSpan? duration, bool finalize)
    {
        if (!finalize)
        {
            node.MarkRunning();
            return;
        }
        node.Mark(L10n.TraceDetails(details), duration);
    }

    private static LocalText CharacterCount(int count) => new($"{count:N0} 字符", $"{count:N0} chars");

    private void ApplySealFlowToNodes(string source)
    {
        ResetSealFlow();
        _sealPlain.Mark(CharacterCount(source == "B" ? _lastPlainB.Length : _lastPlainA.Length));
        if (_sealTokenStep is { } tokenStep)
            _sealToken.Mark(new("32 B 随机熵 · 流程图不展示值", "32 B random entropy · value omitted here"), tokenStep.Duration);
        if (_sealSteps.TryGetValue(source, out var steps))
            foreach (var (name, details, duration) in steps)
                ApplySealStepNode(name, details, duration);
        if (_envelope is { } env && (source == "B" ? env.B : env.A) is { } value)
        {
            int inner = value.Nonce.Length + value.Tag.Length + value.Ciphertext.Length;
            _sealInnerB64.SetDetail(CharacterCount(inner));
            _sealOuterB64.SetDetail(CharacterCount(value.Wire.Length));
        }
    }

    private void ApplyOpenFlowToNodes(string source)
    {
        ResetOpenFlow();
        _openToken.Mark(new("会话内存 · 流程图不展示值", "session memory · value omitted here"), showDuration: false);
        if (_openSteps.TryGetValue(source, out var steps))
            foreach (var (name, details, duration) in steps)
                ApplyOpenStepNode(name, details, duration);
        if (_openVerified && _openSteps.ContainsKey(source) && _openUtf8.HasDetail)
            _openUtf8.AppendDetail(new(" · 逐字节一致", " · byte-exact match"));
    }

    private void RefreshFlowLabels()
    {
        string source = SelectedSource;
        FlowSubtitle.Text = L10n.T($"信封 {source} · ", $"Envelope {source} · ")
            + (_flowView == FlowMode.Seal
                ? L10n.T("明文与临时 token 两条支线汇入 AES-GCM，再做双层 Base64",
                         "plaintext and the temporary token merge into AES-GCM, then double Base64")
                : L10n.T("先解析结构与派生密钥，认证标签通过后才输出明文",
                         "parse structure, derive the key; plaintext only after the tag verifies"));
        FlowSummaryText.Text = _flowView == FlowMode.Seal
            ? L10n.T("明文 → UTF-8 ↘ AES-GCM ← HKDF ← 临时 token · 两层 Base64 封装",
                     "plaintext → UTF-8 ↘ AES-GCM ← HKDF ← token · double Base64")
            : L10n.T("解析信封与派生密钥 → 验证标签并解密 → UTF-8",
                     "parse envelope and derive key → verify tag and decrypt → UTF-8");
    }

    private void RefreshFlowForSelection()
    {
        RefreshFlowLabels();
        string source = SelectedSource;
        if (_flowView == FlowMode.Seal && _sealSteps.ContainsKey(source))
            ApplySealFlowToNodes(source);
        if (_flowView == FlowMode.Open && _openSteps.ContainsKey(source))
            ApplyOpenFlowToNodes(source);
    }

    private void RecordStats(LocalText name, TimeSpan duration)
    {
        var stats = _stepStats.TryGetValue(name, out var existing) ? existing : (Count: 0, TotalMs: 0.0, MaxMs: 0.0);
        stats.Count += 1;
        stats.TotalMs += duration.TotalMilliseconds;
        stats.MaxMs = Math.Max(stats.MaxMs, duration.TotalMilliseconds);
        _stepStats[name] = stats;
        RefreshStatsPanel();
    }

    private void RefreshStatsPanel()
    {
        if (TimingStatsHost is null)
            return;
        TimingStatsHost.Children.Clear();
        foreach (var (name, stats) in _stepStats.OrderByDescending(pair => pair.Value.Count).Take(10))
        {
            TimingStatsHost.Children.Add(new TextBlock
            {
                Text = $"{name.Value} × {stats.Count} · {L10n.T("平均", "avg")} {stats.TotalMs / stats.Count:F3} ms · {L10n.T("最大", "max")} {stats.MaxMs:F3} ms",
                FontSize = 11,
                FontFamily = MonoFont,
                TextWrapping = TextWrapping.Wrap
            });
        }
    }

    private void ReplayFlow_Click(object sender, RoutedEventArgs e)
    {
        _ = ReplayFlowAsync();
    }

    private async Task ReplayFlowAsync()
    {
        if (_busy || _replaying || _lastReplaySteps is not { Count: > 0 } steps)
            return;
        _replaying = true;
        ReplayFlowButton.IsEnabled = false;
        _replayCts?.Dispose();
        _replayCts = new CancellationTokenSource();
        var token = _replayCts.Token;
        SetFlowView(_lastReplayMode);
        if (_lastReplayMode == FlowMode.Seal)
        {
            ResetSealFlow();
            _sealPlain.Mark(CharacterCount(_lastPlainA.Length));
        }
        else
        {
            ResetOpenFlow();
            _openToken.Mark(new("会话内存 · 流程图不展示值", "session memory · value omitted here"), showDuration: false);
        }
        SetPhase(new("重放中…", "Replaying…"));
        try
        {
            foreach (var (source, name, details, duration) in steps)
            {
                if (source != "A" && source != "会话")
                    continue;
                token.ThrowIfCancellationRequested();
                if (_lastReplayMode == FlowMode.Seal)
                {
                    if (source == "会话")
                        MarkNode(_sealToken, details, duration, finalize: false);
                    else
                        ApplySealStepNode(name, details, duration, finalize: false);
                }
                else
                {
                    ApplyOpenStepNode(name, details, duration, finalize: false);
                }
                await Task.Delay(420, token);
                if (_lastReplayMode == FlowMode.Seal)
                {
                    if (source == "会话")
                        MarkNode(_sealToken, details, duration, finalize: true);
                    else
                        ApplySealStepNode(name, details, duration, finalize: true);
                }
                else
                {
                    ApplyOpenStepNode(name, details, duration, finalize: true);
                }
                await Task.Delay(140, token);
            }
            if (!token.IsCancellationRequested)
                SetPhase(_lastReplayMode == FlowMode.Seal
                    ? new("加密完成（重放）", "Sealed (replay)")
                    : new("解封完成（重放）", "Opened (replay)"));
        }
        catch (OperationCanceledException)
        {
            // A new operation started; the live run owns the flow view again.
        }
        finally
        {
            _replaying = false;
            ReplayFlowButton.IsEnabled = _lastReplaySteps is { Count: > 0 } && !_busy;
        }
    }

    // ---------------------------------------------------------------- 信封解剖图

    private void RenderAnatomy(SealedEnvelope? value)
    {
        AnatomyHost.Children.Clear();
        if (value is null)
        {
            AnatomyHost.Children.Add(new TextBlock
            {
                Text = L10n.T("加密后可在这里看到信封的三层结构。", "The envelope's three fields appear here after sealing."),
                Style = (Style)Application.Current.Resources["Caption"],
                FontSize = 12
            });
            return;
        }

        int innerLength = value.Nonce.Length + value.Tag.Length + value.Ciphertext.Length;
        byte[] nonceBytes = Convert.FromBase64String(value.Nonce);
        byte[] tagBytes = Convert.FromBase64String(value.Tag);
        byte[] cipherBytes = Convert.FromBase64String(value.Ciphertext);
        var colors = new[]
        {
            new SolidColorBrush(Windows.UI.Color.FromArgb(255, 79, 141, 247)),
            new SolidColorBrush(Windows.UI.Color.FromArgb(255, 155, 109, 255)),
            new SolidColorBrush(Windows.UI.Color.FromArgb(255, 46, 168, 138))
        };
        var segmentBytes = new[] { nonceBytes, tagBytes, cipherBytes };
        var segmentLabels = new[]
        {
            (L10n.T("nonce", "nonce"), "12 B"),
            (L10n.T("tag", "tag"), "16 B"),
            (L10n.T("密文", "ciphertext"), $"{cipherBytes.Length:N0} B")
        };

        var bar = new Grid { Height = 14, CornerRadius = new CornerRadius(5) };
        // Proportions follow the real byte lengths: 12 B nonce, 16 B tag, then the ciphertext.
        for (int i = 0; i < segmentBytes.Length; i++)
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1, segmentBytes[i].Length), GridUnitType.Star) });
        for (int i = 0; i < segmentLabels.Length; i++)
        {
            int index = i;
            var block = new Button
            {
                Background = colors[i],
                CornerRadius = new CornerRadius(i == 0 ? 5 : 0),
                MinHeight = 14,
                Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                BorderThickness = new Thickness(0)
            };
            var tip = new ToolTip { Content = $"{segmentLabels[i].Item1} · {segmentLabels[i].Item2}" };
            ToolTipService.SetToolTip(block, tip.Content);
            AutomationProperties.SetAutomationId(block, $"AnatomyField{i}");
            block.Click += (_, _) => ShowAnatomyField(value, index, nonceBytes, tagBytes, cipherBytes, innerLength);
            Grid.SetColumn(block, i);
            bar.Children.Add(block);
        }
        if (segmentLabels.Length > 0)
            ((Button)bar.Children[^1]).CornerRadius = new CornerRadius(0, 5, 5, 0);

        var legend = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 6, 0, 0) };
        for (int i = 0; i < segmentLabels.Length; i++)
            legend.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        for (int i = 0; i < segmentLabels.Length; i++)
        {
            var dot = new Ellipse { Width = 8, Height = 8, Fill = colors[i], VerticalAlignment = VerticalAlignment.Center };
            var label = new TextBlock { Text = $"{segmentLabels[i].Item1} {segmentLabels[i].Item2}", FontSize = 11, Margin = new Thickness(5, 0, 0, 0) };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { dot, label } };
            Grid.SetColumn(row, i);
            legend.Children.Add(row);
        }

        _anatomyFieldDetail = new TextBlock
        {
            Text = L10n.T("点击上方色块查看该字段的内层 Base64、偏移、字节与指纹。",
                          "Click a segment above to inspect that field's inner Base64, offset, bytes and digest."),
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = MonoFont,
            Margin = new Thickness(0, 6, 0, 0)
        };
        AutomationProperties.SetAutomationId(_anatomyFieldDetail, "AnatomyFieldDetail");

        var innerCard = new Border
        {
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorSecondaryBrush"],
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8),
            Child = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new TextBlock { Text = L10n.T($"内层 ASCII · {innerLength:N0} 字符", $"Inner ASCII · {innerLength:N0} chars"), FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                    new TextBlock { Text = L10n.T("按 16 / 40 两个偏移切分为 nonce、tag、密文", "split into nonce/tag/ciphertext at offsets 16 / 40"), Style = (Style)Application.Current.Resources["Caption"], FontSize = 11 },
                    bar,
                    legend,
                    _anatomyFieldDetail
                }
            }
        };

        var outerCard = new Border
        {
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 10, 10),
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new TextBlock
                    {
                        Text = L10n.T($"外层 Base64 · {value.Wire.Length:N0} 字符", $"Outer Base64 · {value.Wire.Length:N0} chars"),
                        FontSize = 11,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
                    },
                    innerCard
                }
            }
        };
        if (outerCard.Child is StackPanel panel && panel.Children[0] is TextBlock title)
            AutomationProperties.SetAutomationId(title, "AnatomyTitle");
        AutomationProperties.SetAutomationId(outerCard, "EnvelopeAnatomy");
        AnatomyHost.Children.Add(outerCard);
        if (_inspectedField is int selectedField)
            ShowAnatomyField(value, selectedField, nonceBytes, tagBytes, cipherBytes, innerLength);
    }

    private void ShowAnatomyField(SealedEnvelope value, int index, byte[] nonceBytes, byte[] tagBytes, byte[] cipherBytes, int innerLength)
    {
        if (_anatomyFieldDetail is null)
            return;
        _inspectedField = index;
        (string name, string b64, byte[] bytes, int start) = index switch
        {
            0 => (L10n.T("nonce", "nonce"), value.Nonce, nonceBytes, 0),
            1 => (L10n.T("tag", "tag"), value.Tag, tagBytes, 16),
            _ => (L10n.T("密文", "ciphertext"), value.Ciphertext, cipherBytes, 40)
        };
        int end = index == 0 ? 16 : index == 1 ? 40 : innerLength;
        string preview = b64.Length <= 48 ? b64 : b64[..48] + "…";
        int hexCount = Math.Min(16, bytes.Length);
        var hex = new StringBuilder();
        for (int i = 0; i < hexCount; i++)
            hex.Append(bytes[i].ToString("X2")).Append(' ');
        string digest = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        _anatomyFieldDetail.Text =
            $"{name} · {L10n.T("内层偏移", "inner offset")} {start}–{end} · Base64 {b64.Length} {L10n.T("字符", "chars")} «{preview}»\n" +
            $"HEX({L10n.T("前", "first ")}{hexCount} B): {hex.ToString().TrimEnd()}({L10n.T("共", "of ")}{bytes.Length:N0} B)\n" +
            $"SHA-256: {digest[..40]}…";
    }

    // ---------------------------------------------------------------- 布局

    private void Workbench_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double width = e.NewSize.Width;
        int columns = width >= 834 ? 3 : width >= 554 ? 2 : 1;
        if (columns != _workbenchColumns)
        {
            _workbenchColumns = columns;
            WorkbenchGrid.ColumnDefinitions.Clear();
            for (int i = 0; i < columns; i++)
                WorkbenchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            WorkbenchGrid.RowDefinitions.Clear();
            for (int i = 0; i < 4 - columns; i++)
                WorkbenchGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            Grid.SetRow(EnvelopeCard, columns == 1 ? 1 : 0);
            Grid.SetColumn(EnvelopeCard, columns == 1 ? 0 : 1);
            Grid.SetRow(ResultCard, 3 - columns);
            Grid.SetColumn(ResultCard, columns == 3 ? 2 : 0);
            Grid.SetColumnSpan(ResultCard, columns == 2 ? 2 : 1);

            bool across = columns == 2;
            ResultInputs.ColumnDefinitions[1].Width = across ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            ResultInputs.ColumnSpacing = across ? 10 : 0;
            ResultInputs.RowSpacing = across ? 0 : 9;
            Grid.SetRow(OutputBHost, across ? 0 : 1);
            Grid.SetColumn(OutputBHost, across ? 1 : 0);
        }

        PageHeader.Margin = Navigation.DisplayMode == NavigationViewDisplayMode.Minimal
            ? new Thickness(0, 48, 0, 0)
            : default(Thickness);
        ResetLabel.Visibility = width >= 360 ? Visibility.Visible : Visibility.Collapsed;
        bool inlineFlowHeader = width >= 700;
        Grid.SetRow(FlowHeaderControls, inlineFlowHeader ? 0 : 1);
        Grid.SetColumn(FlowHeaderControls, inlineFlowHeader ? 1 : 0);
        Grid.SetColumnSpan(FlowHeaderControls, inlineFlowHeader ? 1 : 2);
        FlowHeaderControls.Margin = inlineFlowHeader ? default(Thickness) : new Thickness(0, 6, 0, 0);

        // Design notes: two columns when there is room, otherwise stacked in one column.
        bool sideBySideNotes = width >= 720;
        DesignNotesGrid.ColumnDefinitions[1].Width = sideBySideNotes
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(0);
        DesignNotesGrid.ColumnSpacing = sideBySideNotes ? 14 : 0;
        Grid.SetRow(DesignWhyCard, 0);
        Grid.SetColumn(DesignWhyCard, 0);
        Grid.SetColumnSpan(DesignWhyCard, sideBySideNotes ? 1 : 2);
        Grid.SetRow(DesignCryptoCard, sideBySideNotes ? 0 : 1);
        Grid.SetColumn(DesignCryptoCard, sideBySideNotes ? 1 : 0);
        Grid.SetColumnSpan(DesignCryptoCard, sideBySideNotes ? 1 : 2);

        bool inlineActions = width >= 440;
        Grid.SetRow(LogActions, inlineActions ? 0 : 1);
        Grid.SetColumn(LogActions, inlineActions ? 1 : 0);
        Grid.SetColumnSpan(LogActions, inlineActions ? 1 : 2);
        LogActions.Margin = inlineActions ? new Thickness(12, 0, 0, 0) : new Thickness(0, 8, 0, 0);
    }

    private async void Navigation_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (!_ready)
            return;
        if (args.InvokedItemContainer == LogsNav)
        {
            LogCard.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0 });
        }
        else if (args.InvokedItemContainer == WorkbenchNav)
        {
            PageScroller.ChangeView(null, 0, null, disableAnimation: true);
        }
        else if (args.InvokedItemContainer == AboutNav)
        {
            await ShowAboutAsync();
        }
    }

    // ---------------------------------------------------------------- 交互

    private void SamplePreset_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_ready && !_busy && !_refreshingSelectors && SamplePresetSelector.SelectedIndex >= 0)
            FillRandomSample();
    }

    private void Sample_Click(object sender, RoutedEventArgs e) => FillRandomSample();

    private void FillRandomSample()
    {
        int preset = SamplePresetSelector.SelectedIndex;
        var (a, b) = GenerateSample(preset);
        InputA.Text = a;
        InputB.Text = b;
        ScrollToTop(InputA);
        ScrollToTop(InputB);
        var label = PresetLabel(preset);
        WriteLog(new($"已随机生成示例 · {label.Zh}（本地仿真数据）",
                     $"Random sample generated · {label.En} (local simulated data)"));
    }

    private static LocalText PresetLabel(int preset) => preset switch
    {
        1 => new("日常玩玩版", "Casual demo"),
        2 => new("接口载荷版（JSON）", "API payload (JSON)"),
        _ => new("机场还原版（仿真）", "Airport-style (simulated)")
    };

    private static (string A, string B) GenerateSample(int preset)
    {
        var rng = Random.Shared;
        return preset switch
        {
            1 => GenerateCasualSample(rng),
            2 => GenerateApiPayloadSample(rng),
            _ => GenerateAirportSample(rng)
        };
    }

    private static (string A, string B) GenerateAirportSample(Random rng)
    {
        (string Region, string Prefix, string Subnet)[] nodes =
        [
            (L10n.T("香港 IPLC 01 🇭🇰", "Hong Kong IPLC 01 🇭🇰"), "hk-iplc", "203.0.113"),
            (L10n.T("东京软银 02 🇯🇵", "Tokyo SoftBank 02 🇯🇵"), "jp-tyo", "198.51.100"),
            (L10n.T("新加坡专线 03 🇸🇬", "Singapore private line 03 🇸🇬"), "sg-sin", "192.0.2"),
            (L10n.T("台北原生 04 🇹🇼", "Taipei native 04 🇹🇼"), "tw-tpe", "203.0.113"),
            (L10n.T("大阪 BGP 05 🇯🇵", "Osaka BGP 05 🇯🇵"), "jp-osa", "198.51.100"),
            (L10n.T("狮城 CN2 06 🇸🇬", "Singapore CN2 06 🇸🇬"), "sg-edge", "192.0.2")
        ];
        int[] ports = [443, 8443, 2053, 2083, 2096];
        string[] transports = ["ws+tls", "grpc+tls", "xhttp+tls"];
        string[] plans = L10n.English
            ? ["Speed Demo Pro", "Learning Lite", "Global Line Demo"]
            : ["极速演示 Pro", "轻量教学 Lite", "全球专线 Demo"];

        int primaryIdx = rng.Next(nodes.Length);
        int backupIdx = (primaryIdx + 1 + rng.Next(nodes.Length - 1)) % nodes.Length;
        var primary = nodes[primaryIdx];
        var backup = nodes[backupIdx];

        int nodeNum = rng.Next(10, 99);
        int backupNum = rng.Next(10, 99);
        int ipLast = rng.Next(12, 245);
        int backupIpLast = rng.Next(12, 245);
        int port = ports[rng.Next(ports.Length)];
        int backupPort = ports[rng.Next(ports.Length)];
        string uuid = Guid.NewGuid().ToString("D");
        string transport = transports[rng.Next(transports.Length)];
        int cdnIdx = rng.Next(1, 10);
        string pathTag = rng.Next(0x1000, 0xFFFF).ToString("x4");

        int totalGb = rng.Next(2, 11) * 100;
        int remainGb = rng.Next(totalGb / 4, totalGb - 15);
        int groupNo = rng.Next(1, 16);
        string expire = $"{rng.Next(2027, 2029)}-{rng.Next(1, 13):D2}-{rng.Next(1, 29):D2}";
        string plan = plans[rng.Next(plans.Length)];

        string a =
            L10n.T($"[演示节点] {primary.Region}\r", $"[Demo node] {primary.Region}\r") +
            $"entry_host: {primary.Prefix}-{nodeNum}.entry.example.invalid\r" +
            $"entry_ip: {primary.Subnet}.{ipLast}:{port}\r" +
            $"uuid: {uuid}\r" +
            $"transport: {transport} · sni=cdn-{cdnIdx}.demo.example.invalid · path=/demo/{pathTag}";

        string b =
            L10n.T("[仿真订阅响应 · 仅本地教学]\r", "[Simulated subscription response · offline teaching only]\r") +
            L10n.T($"plan: {plan} · 剩余 {remainGb} GB / {totalGb} GB · 到期 {expire}\r",
                   $"plan: {plan} · {remainGb} GB / {totalGb} GB remaining · expires {expire}\r") +
            $"backup_entry: {backup.Prefix}-{backupNum}.entry.example.invalid ({backup.Subnet}.{backupIpLast}:{backupPort})\r" +
            L10n.T($"route_policy: CN 直连 · 流媒体分流优先 · 节点组 #{groupNo:D2}",
                   $"route_policy: direct for CN · prioritize media routing · node group #{groupNo:D2}");

        return (a, b);
    }

    private static (string A, string B) GenerateCasualSample(Random rng)
    {
        string[] codenames = L10n.English
            ? ["Polaris", "Bluebird", "Paper Crane", "Stardust", "Double Envelope", "Cloud Courier"]
            : ["北极星", "青鸾", "折纸鹤", "星尘", "双层信封", "云端邮差"];
        string[] cities = L10n.English
            ? ["Chengdu", "Hangzhou", "Shenzhen", "Kyoto", "Iceland", "Mars Base"]
            : ["成都", "杭州", "深圳", "京都", "冰岛", "火星基地"];
        string[] emojis = ["🧪", "✉️", "🔐", "🚀", "🌙", "☕"];
        string[] quotes =
        [
            L10n.T("明文先转 UTF-8，token 单独走 HKDF，两条线再汇进 AES-GCM。",
                   "Plaintext becomes UTF-8 bytes. The token goes through HKDF. Both meet at AES-GCM."),
            L10n.T("Base64 只是编码不是加密，真靠认证标签防篡改。",
                   "Base64 is encoding, not encryption. The authentication tag detects tampering."),
            L10n.T("保留中英文、标点、换行与空格，解封后逐字节 100% 对齐。",
                   "Text, punctuation, line breaks and spaces survive the round trip byte for byte.")
        ];

        string code = codenames[rng.Next(codenames.Length)];
        string city = cities[rng.Next(cities.Length)];
        string emoji = emojis[rng.Next(emojis.Length)];
        string quote = quotes[rng.Next(quotes.Length)];
        int ticket = rng.Next(1000, 9999);
        string codeId = Guid.NewGuid().ToString("N")[..12];

        string a = L10n.T($"日常演示 A：代号「{code}」#{ticket} {emoji}\r坐标 {city} · Hello WinUI 3 · 本地随机文本",
                         $"Casual demo A: {code} #{ticket} {emoji}\rLocation: {city} · Hello WinUI 3 · random local sample");
        string b = L10n.T($"日常演示 B：{quote}\r随机校验码：{codeId} · 空格与换行保持原样。",
                         $"Casual demo B: {quote}\rRandom check code: {codeId} · spaces and line breaks are preserved.");
        return (a, b);
    }

    private static (string A, string B) GenerateApiPayloadSample(Random rng)
    {
        string traceId = Guid.NewGuid().ToString("N")[..16];
        string sessionId = Guid.NewGuid().ToString("D");
        int uid = rng.Next(10000, 99999);
        int shard = rng.Next(1, 9);
        int ttl = rng.Next(15, 120) * 60;
        string now = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss");

        string a =
            $"{{\"type\":\"entry-config\",\"trace_id\":\"{traceId}\",\"uid\":{uid},\"session\":\"{sessionId}\"," +
            $"\"gateway\":\"gw-{shard}.api.example.invalid:443\",\"ttl_sec\":{ttl}}}";

        string note = L10n.T("仅离线演示 · 不含真实凭据", "Offline demo only · no real credentials");
        string b =
            $"{{\"type\":\"dispatch-meta\",\"issued_at\":\"{now}\",\"env\":\"offline-demo\"," +
            $"\"region\":\"ap-east-{shard}\",\"note\":\"{note}\"}}";

        return (a, b);
    }

    private void Input_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready || _busy)
            return;
        if (_envelope is not null)
        {
            DropEnvelope();
            ClearRecordings();
            ResetFlow();
            SetFlowView(FlowMode.Seal);
            ShowStatus(InfoBarSeverity.Informational, new("输入已更新", "Input updated"), new("请重新加密生成信封。", "Seal again to produce a new envelope."));
            WriteLog(new("明文已更改 · 旧信封和校验结果已清除。", "Plaintext changed · previous envelope and verification cleared."));
        }
        else
        {
            ShowStatus(InfoBarSeverity.Informational, new("等待校验", "Awaiting verification"));
        }
    }

    private async void Seal_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;
        _replayCts?.Cancel();
        DropEnvelope();
        ClearRecordings();
        string a = InputA.Text, b = InputB.Text;
        _lastPlainA = a;
        _lastPlainB = b;
        _lastBytesA = Encoding.UTF8.GetByteCount(a);
        _lastBytesB = Encoding.UTF8.GetByteCount(b);
        _activeOperation = FlowMode.Seal;
        ResetFlow();
        SetFlowView(FlowMode.Seal);
        _sealPlain.Mark(CharacterCount(a.Length));
        SetPhase(new("加密中…", "Sealing…"));
        await RunAsync(new("加密", "Seal"), async () =>
        {
            _envelope = await Task.Run(() => DemoEnvelope.Create(a, b, Trace));
            if (_closed)
                return;
            _lastReplaySteps = [.. CaptureReplaySteps()];
            ReplayFlowButton.IsEnabled = true;
            EnvelopeSelector.SelectedIndex = 0;
            DisplayEnvelope();
            SetPhase(new("加密完成", "Sealed"));
            ShowStatus(InfoBarSeverity.Informational, new("信封已生成", "Envelope created"), new("点击「解封并还原」校验两段信息。", "Click \"Open & verify\" to check both messages."));
        });
    }

    private async void Open_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _envelope is not { } envelope)
            return;
        _replayCts?.Cancel();
        string a = InputA.Text, b = InputB.Text;
        OutputA.Text = OutputB.Text = "";
        _activeOperation = FlowMode.Open;
        _openSteps.Clear();
        _openVerified = false;
        _lastReplayMode = FlowMode.Open;
        _lastReplaySteps = [];
        ResetOpenFlow();
        SetFlowView(FlowMode.Open);
        SetPhase(new("解封中…", "Opening…"));
        await RunAsync(new("解封", "Open"), async () =>
        {
            var result = await Task.Run(() => envelope.Open(Trace));
            if (_closed)
                return;
            OutputA.Text = result.A;
            OutputB.Text = result.B;
            ScrollToTop(OutputA);
            ScrollToTop(OutputB);

            long start = Stopwatch.GetTimestamp();
            // The codec rejects invalid UTF-8, so ordinal equality also guarantees equality of UTF-8 bytes.
            bool sameA = string.Equals(a, result.A, StringComparison.Ordinal);
            bool sameB = string.Equals(b, result.B, StringComparison.Ordinal);
            int restoredBytesA = Encoding.UTF8.GetByteCount(result.A);
            int restoredBytesB = Encoding.UTF8.GetByteCount(result.B);
            var matchA = MatchLabel(sameA);
            var matchB = MatchLabel(sameB);
            LogTrace(new("校验", "Verify"), new("逐字节一致性", "Byte-exact comparison"),
                new($"A {restoredBytesA:N0} B：{matchA.Zh} · B {restoredBytesB:N0} B：{matchB.Zh}",
                    $"A {restoredBytesA:N0} B: {matchA.En} · B {restoredBytesB:N0} B: {matchB.En}"),
                Stopwatch.GetElapsedTime(start));
            _lastReplaySteps = [.. CaptureReplaySteps()];
            ReplayFlowButton.IsEnabled = true;
            if (sameA && sameB)
            {
                _openVerified = true;
                _openUtf8.AppendDetail(new(" · 逐字节一致", " · byte-exact match"));
                SetPhase(new("校验通过", "Verified"));
                ShowStatus(InfoBarSeverity.Success, new("校验通过：数据 100% 还原一致", "Verified: data restored 100% byte-exact"));
            }
            else
            {
                _openUtf8.Mark(new("还原结果与原输入不一致", "restored output differs from the input"), failed: true);
                SetPhase(new("校验失败", "Verification failed"));
                ShowStatus(InfoBarSeverity.Error, new("校验失败", "Verification failed"), new("至少一段还原信息与原始输入不一致。", "At least one restored message differs from the original input."));
            }
        });
    }

    private static LocalText MatchLabel(bool same) => same ? new("一致", "match") : new("不一致", "mismatch");

    private IEnumerable<(string Source, string Name, string Details, TimeSpan Duration)> CaptureReplaySteps()
    {
        var steps = new List<(string Source, string Name, string Details, TimeSpan Duration)>();
        if (_activeOperation == FlowMode.Seal)
        {
            if (_sealTokenStep is { } tokenStep)
                steps.Add(("会话", "生成临时演示 token", tokenStep.Details, tokenStep.Duration));
            if (_sealSteps.TryGetValue("A", out var seal))
                foreach (var (name, details, duration) in seal)
                    steps.Add(("A", name, details, duration));
        }
        else if (_openSteps.TryGetValue("A", out var open))
        {
            foreach (var (name, details, duration) in open)
                steps.Add(("A", name, details, duration));
        }
        return steps;
    }

    private async void TamperDemo_Click(object sender, RoutedEventArgs e) =>
        await RunFailureDemo(
            new("篡改信封演示", "Tamper demo"),
            () => _envelope!.OpenTampered(Trace));

    private async void WrongTokenDemo_Click(object sender, RoutedEventArgs e) =>
        await RunFailureDemo(
            new("错 token 演示", "Wrong-token demo"),
            () => _envelope!.OpenWithToken("wrong-token-演示", Trace));

    private async Task RunFailureDemo(LocalText label, Action run)
    {
        if (_busy || _envelope is null)
            return;
        _replayCts?.Cancel();
        _activeOperation = FlowMode.Open;
        _openSteps.Clear();
        _openVerified = false;
        _lastReplayMode = FlowMode.Open;
        _lastReplaySteps = [];
        ResetOpenFlow();
        SetFlowView(FlowMode.Open);
        SetPhase(new("验证中…", "Verifying…"));
        await RunAsync(label, () => Task.Run(run));
    }

    private async Task RunAsync(LocalText operation, Func<Task> action)
    {
        SetBusy(true);
        long start = Stopwatch.GetTimestamp();
        ShowStatus(InfoBarSeverity.Informational, new($"正在{operation.Zh}…", $"{operation.En} in progress…"));
        WriteLog(new($"开始{operation.Zh} · 信息 A / 信息 B", $"Started {operation.En} · messages A / B"));
        try
        {
            await action();
            if (!_closed)
                LogTrace(new("结果", "Result"), new($"{operation.Zh}完成", $"{operation.En} finished"),
                    new("信息 A / 信息 B", "messages A / B"), Stopwatch.GetElapsedTime(start));
        }
        catch (Exception ex)
        {
            if (_closed)
                return;
            LocalText message = ex switch
            {
                EnvelopeFormatException format => L10n.FormatError(format),
                EncoderFallbackException => new("输入包含不能编码为 UTF-8 的字符。", "The input contains characters that cannot be encoded as UTF-8."),
                _ => new($"无法完成操作 ({ex.GetType().Name})。", $"The operation failed ({ex.GetType().Name}).")
            };
            bool authFailed = _activeOperation == FlowMode.Open && ex is EnvelopeFormatException { Code: 619 };
            if (authFailed)
            {
                SetPhase(new("认证失败 · 未输出明文", "Auth failed · no plaintext"));
                if (_openSteps.TryGetValue("A", out var failedSteps))
                {
                    _lastReplaySteps = [.. failedSteps.Select(step => ("A", step.Name, step.Details, step.Duration))];
                    ReplayFlowButton.IsEnabled = true;
                }
            }
            else if (_activeOperation == FlowMode.Seal && !_sealUtf8.HasDetail)
            {
                _sealUtf8.Mark(new("输入校验未通过 · 未进入加密", "input validation failed · encryption not reached"), failed: true);
            }
            ShowStatus(InfoBarSeverity.Error, _activeOperation == FlowMode.Open
                ? new("校验失败", "Verification failed")
                : new("加密失败", "Sealing failed"), message);
            if (!authFailed)
                SetPhase(new("已中断", "Interrupted"));
            LogTrace(new("错误", "Error"), new($"{operation.Zh}失败", $"{operation.En} failed"),
                message, Stopwatch.GetElapsedTime(start));
        }
        finally
        {
            if (_closed)
            {
                _envelope?.Dispose();
                _envelope = null;
            }
            else
            {
                SetBusy(false);
            }
        }
    }

    private void ManualOpen_Click(object sender, RoutedEventArgs e) => ShowManualOpenDialog();

    private void ShowManualOpenDialog()
    {
        var wireBox = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 130,
            FontFamily = MonoFont,
            Header = L10n.T("完整信封（Base64）", "Full envelope (Base64)"),
            PlaceholderText = L10n.T("粘贴单封 Base64", "Paste a single Base64 envelope")
        };
        AutomationProperties.SetAutomationId(wireBox, "ManualWire");
        var tokenBox = new TextBox
        {
            Header = L10n.T("封装时使用的 token", "Token used to seal the envelope"),
            PlaceholderText = L10n.T("粘贴 token 原文，大小写和空格须一致", "Paste the original token, preserving case and spaces"),
            FontFamily = MonoFont
        };
        AutomationProperties.SetAutomationId(tokenBox, "ManualToken");
        var result = new InfoBar
        {
            IsOpen = false,
            IsClosable = false
        };
        AutomationProperties.SetAutomationId(result, "ManualResult");
        var tryButton = new Button
        {
            Content = L10n.T("尝试解封", "Try to open"),
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetAutomationId(tryButton, "ManualTry");
        bool running = false;
        tryButton.Click += async (_, _) =>
        {
            if (running)
                return;
            running = true;
            tryButton.IsEnabled = false;
            result.IsOpen = false;
            string wire = wireBox.Text.Trim();
            string tokenText = tokenBox.Text;
            try
            {
                string plain = await Task.Run(() => EnvelopeLab.Open(wire, tokenText, step => Trace("手动", step)));
                result.Severity = InfoBarSeverity.Success;
                result.Title = L10n.T("解封成功 · 认证标签有效", "Opened · tag verified");
                result.Message = L10n.T($"还原 {Encoding.UTF8.GetByteCount(plain):N0} 字节：", $"restored {Encoding.UTF8.GetByteCount(plain):N0} B: ")
                    + (plain.Length <= 220 ? plain : plain[..220] + "…");
                result.IsOpen = true;
            }
            catch (Exception ex)
            {
                string message = ex is EnvelopeFormatException format
                    ? L10n.FormatError(format).Value
                    : L10n.T("无法解封。", "Could not open the envelope.");
                result.Severity = InfoBarSeverity.Error;
                result.Title = L10n.T("解封失败", "Failed to open");
                result.Message = message;
                result.IsOpen = true;
            }
            finally
            {
                running = false;
                tryButton.IsEnabled = true;
            }
        };

        var panel = new StackPanel { Spacing = 8, MaxWidth = 620 };
        panel.Children.Add(new TextBlock
        {
            Text = L10n.T("试工作台示例：从「完整信封」框复制当前单封 Base64，再点「显示 token」并复制。请勿粘贴「复制两封」产生的合并文本。",
                          "To try a workbench example, copy one envelope from the wire box, then use Show token to copy its token. Do not paste the combined text from Copy both."),
            Style = (Style)Application.Current.Resources["Caption"],
            TextWrapping = TextWrapping.Wrap
        });
        panel.Children.Add(wireBox);
        panel.Children.Add(tokenBox);
        panel.Children.Add(tryButton);
        panel.Children.Add(result);

        var dialog = new ContentDialog
        {
            Title = L10n.T("手动解封试验台", "Manual open lab"),
            Content = new ScrollViewer
            {
                Content = panel,
                HorizontalScrollMode = ScrollMode.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollMode = ScrollMode.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            },
            CloseButtonText = L10n.T("关闭", "Close"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Shell.XamlRoot
        };
        AutomationProperties.SetAutomationId(dialog, "ManualDialog");
        _ = dialog.ShowAsync();
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        InputA.IsReadOnly = InputB.IsReadOnly = busy;
        SealButton.IsEnabled = SampleButton.IsEnabled = SamplePresetSelector.IsEnabled = ResetButton.IsEnabled = !busy;
        UpdateEnvelopeButtons();
    }

    private void UpdateEnvelopeButtons()
    {
        OpenButton.IsEnabled = CopyWireButton.IsEnabled = EnvelopeSelector.IsEnabled =
        TamperDemoButton.IsEnabled = WrongTokenDemoButton.IsEnabled = !_busy && _envelope is not null;
        ManualOpenButton.IsEnabled = !_busy;
        ToggleTokenButton.IsEnabled = CopyTokenButton.IsEnabled = !_busy && _envelope is not null;
    }

    private void ShowStatus(InfoBarSeverity severity, LocalText title, LocalText message = default)
    {
        _status = (severity, title, message);
        RenderStatus();
    }

    private void RenderStatus()
    {
        Verification.Severity = _status.Severity;
        Verification.Title = _status.Title.Value;
        Verification.Message = _status.Message.Value;
    }

    private void EnvelopeSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_ready && !_refreshingSelectors && EnvelopeSelector.SelectedIndex >= 0)
            DisplayEnvelope();
    }

    private SealedEnvelope? SelectedEnvelope => SelectedSource == "B" ? _envelope?.B : _envelope?.A;

    private void DisplayEnvelope()
    {
        var value = SelectedEnvelope;
        _inspectedField = null;
        WireText.Text = value?.Wire ?? "";
        ScrollToTop(WireText);
        RenderAnatomy(value);
        RefreshFlowForSelection();
    }

    private void ToggleToken_Click(object sender, RoutedEventArgs e) =>
        SetDemoTokenVisible(TokenDetails.Visibility != Visibility.Visible);

    private void SetDemoTokenVisible(bool visible)
    {
        DemoTokenText.Text = visible ? _envelope?.GetDemoTokenText() ?? "" : "";
        TokenDetails.Visibility = DemoTokenText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        RelabelDemoTokenToggle();
    }

    private void RelabelDemoTokenToggle() => ToggleTokenButton.Content = TokenDetails.Visibility == Visibility.Visible
        ? L10n.T("隐藏 token", "Hide token")
        : L10n.T("显示 token", "Show token");

    private void CopyToken_Click(object sender, RoutedEventArgs e) =>
        Copy(DemoTokenText.Text, new("已复制当前演示 token。", "Copied the current demo token."));

    private void DropEnvelope()
    {
        SetDemoTokenVisible(false);
        _envelope?.Dispose();
        _envelope = null;
        OutputA.Text = OutputB.Text = "";
        DisplayEnvelope();
        UpdateEnvelopeButtons();
    }

    private void CopyWire_Click(object sender, RoutedEventArgs e)
    {
        if (_envelope is { } envelope)
            Copy($"A\r\n{envelope.A.Wire}\r\n\r\nB\r\n{envelope.B.Wire}",
                new("已复制两封完整的 Base64 信封。", "Copied both Base64 envelopes."));
    }

    private void CopyLog_Click(object sender, RoutedEventArgs e) => Copy(RenderLog("\r\n"), new("已复制日志。", "Log copied."));

    private async void ExportLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FileSavePicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            picker.SuggestedFileName = $"NFF-{DateTime.Now:yyyyMMdd-HHmmss}";
            picker.FileTypeChoices.Add(L10n.T("日志文件", "Log file"), new List<string> { ".log", ".txt" });
            var file = await picker.PickSaveFileAsync();
            if (file is null)
                return;
            await Windows.Storage.FileIO.WriteTextAsync(file, RenderLog("\r\n") + "\r\n");
            WriteLog(new($"已导出日志 → {file.Name}", $"Log exported → {file.Name}"));
        }
        catch (Exception ex)
        {
            WriteLog(new($"导出失败 ({ex.GetType().Name})。", $"Export failed ({ex.GetType().Name})."));
        }
    }

    private void Copy(string text, LocalText label)
    {
        if (text.Length == 0)
            return;
        try
        {
            var data = new DataPackage();
            data.SetText(text);
            Clipboard.SetContent(data);
            Clipboard.Flush();
            WriteLog(label);
        }
        catch (COMException)
        {
            WriteLog(new("复制失败 · 剪贴板暂不可用。", "Copy failed · clipboard unavailable."));
        }
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        DropEnvelope();
        ClearRecordings();
        InputA.Text = InputB.Text = "";
        EnvelopeSelector.SelectedIndex = 0;
        ResetFlow();
        SetFlowView(FlowMode.Seal);
        ShowStatus(InfoBarSeverity.Informational, new("等待校验", "Awaiting verification"));
        ClearLog();
        InputA.Focus(FocusState.Programmatic);
    }

    private void ClearLog_Click(object sender, RoutedEventArgs e) => ClearLog();

    private void ClearLog()
    {
        _log.Clear();
        LogText.Text = "";
    }

    private void Trace(string source, EnvelopeStep step)
    {
        DateTime time = DateTime.Now;
        if (_dispatcher.HasThreadAccess)
            ApplyTrace(source, step, time);
        else
            _dispatcher.TryEnqueue(() => ApplyTrace(source, step, time));
    }

    private void LogTrace(LocalText source, LocalText name, LocalText details, TimeSpan duration, DateTime? time = null)
    {
        if (_closed)
            return;
        string measured = $"{duration.TotalMilliseconds:F3} ms";
        WriteLog(new($"{source.Zh}  /  {name.Zh}  ·  {details.Zh}  ·  {measured}",
                     $"{source.En}  /  {name.En}  ·  {details.En}  ·  {measured}"), time);
        RecordStats(name, duration);
    }

    private void ApplyTrace(string source, EnvelopeStep step, DateTime time)
    {
        if (_closed)
            return;
        LocalText displaySource = source switch
        {
            "会话" => new("会话", "Session"),
            "手动" => new("手动", "Manual"),
            _ => new(source, source)
        };
        LogTrace(displaySource, L10n.TraceName(step.Name), L10n.TraceDetails(step.Details), step.Duration, time);

        bool forSeal = _activeOperation == FlowMode.Seal;
        var dict = forSeal ? _sealSteps : _openSteps;
        if (source is "A" or "B")
        {
            if (!dict.TryGetValue(source, out var list))
                dict[source] = list = [];
            list.Add((step.Name, step.Details, step.Duration));
            if (forSeal && source == "会话")
                _sealTokenStep = (step.Details, step.Duration);
            if ((_lastReplaySteps?.Count ?? 0) == 0 || _lastReplayMode != _activeOperation)
                _lastReplayMode = _activeOperation;
            _lastReplaySteps ??= [];
            _lastReplaySteps.Add((source, step.Name, step.Details, step.Duration));
        }
        if (forSeal && source == "会话")
        {
            _sealTokenStep = (step.Details, step.Duration);
            _sealToken.Mark(new("32 B 随机熵 · 流程图不展示值", "32 B random entropy · value omitted here"), step.Duration);
            _lastReplaySteps ??= [];
            if (!_lastReplaySteps.Any(s => s.Source == "会话"))
                _lastReplaySteps.Add(("会话", "生成临时演示 token", step.Details, step.Duration));
        }

        string display = SelectedSource;
        if (forSeal)
        {
            if (source == display)
                ApplySealStepNode(step.Name, step.Details, step.Duration);
        }
        else if (source == display)
        {
            ApplyOpenStepNode(step.Name, step.Details, step.Duration);
        }
    }

    private string RenderLog(string separator) => string.Join(separator,
        _log.Select(entry => $"[{entry.Time:HH:mm:ss.fff}] {entry.Text.Value}"));

    private void RefreshLogText() => LogText.Text = RenderLog("\r");

    private void WriteLog(LocalText entry, DateTime? time = null)
    {
        if (_closed)
            return;
        if (_log.Count == LogCapacity)
            _log.Dequeue();
        _log.Enqueue((time ?? DateTime.Now, entry));
        RefreshLogText();
        _dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (!_closed && FindScrollViewer(LogText) is { } scroll)
                scroll.ChangeView(null, scroll.ScrollableHeight, null, disableAnimation: true);
        });
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer viewer)
                return viewer;
            if (FindScrollViewer(child) is { } nested)
                return nested;
        }
        return null;
    }

    // ---------------------------------------------------------------- 关于

    private static string ProductVersion
    {
        get
        {
            // The csproj pins three-part versions; fall back only when the attribute is absent.
            var version = typeof(MainWindow).Assembly.GetName().Version ?? new Version(0, 0, 0);
            return version.ToString(3);
        }
    }

    private bool _aboutOpen;

    private async Task ShowAboutAsync()
    {
        if (_aboutOpen || Shell.XamlRoot is null)
            return;

        string iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "nff.png");
        var logo = new Image { Width = 72, Height = 72 };
        if (File.Exists(iconPath))
            logo.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(iconPath));

        var heading = new TextBlock
        {
            FontSize = 22,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        };
        var version = new TextBlock
        {
            FontSize = 13,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
        };
        AutomationProperties.SetAutomationId(version, "AboutVersionText");

        var identity = new Grid { ColumnSpacing = 16 };
        identity.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        identity.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        identity.Children.Add(logo);
        var headingHost = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        headingHost.Children.Add(heading);
        headingHost.Children.Add(version);
        Grid.SetColumn(headingHost, 1);
        identity.Children.Add(headingHost);

        var intro = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        var specs = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, FontFamily = MonoFont };
        var note = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
        };
        var langButton = new Button { HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetAutomationId(langButton, "AboutLanguageToggle");

        var panel = new StackPanel { Spacing = 10, MaxWidth = 520 };
        panel.Children.Add(identity);
        panel.Children.Add(intro);
        panel.Children.Add(specs);
        panel.Children.Add(note);
        panel.Children.Add(langButton);

        var dialog = new ContentDialog
        {
            Content = new ScrollViewer
            {
                Content = panel,
                HorizontalScrollMode = ScrollMode.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollMode = ScrollMode.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            },
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Shell.XamlRoot
        };
        AutomationProperties.SetAutomationId(dialog, "AboutDialog");

        void ApplyAboutLanguage()
        {
            dialog.Title = L10n.T("关于", "About");
            dialog.CloseButtonText = L10n.T("确定", "OK");
            heading.Text = L10n.T("NFF · 数字信封算法演示台", "NFF · Digital Envelope Demo Bench");
            version.Text = L10n.T("版本 ", "Version ") + ProductVersion;
            intro.Text = L10n.T(
                "离线教学演示：输入两段文本，查看从 UTF-8、HKDF-SHA-256 派生、AES-256-GCM 认证加密到双层 Base64 封装的完整过程，并校验还原结果。",
                "Offline teaching demo: enter two messages and watch UTF-8 encoding, HKDF-SHA-256 derivation, AES-256-GCM authenticated encryption and double Base64 wrapping, then verify the restored output.");
            specs.Text = L10n.T(
                "• 密钥派生：HKDF-SHA-256（RFC 5869），salt 为空，info = entry-response，输出 32 B 密钥\n" +
                "• 认证加密：AES-256-GCM（NIST SP 800-38D），每封独立 12 B 随机 Nonce，16 B Tag，AAD = entry-response\n" +
                "• 封装格式：分别 Base64 编码 nonce、tag 和密文，拼接后再做外层 Base64。Base64 不是加密。\n" +
                "• 安全边界：Tag 校验失败即拒绝（619）且不输出明文；密码运算用到的密钥与明文字节缓冲用后清零。",
                "• Key derivation: HKDF-SHA-256 (RFC 5869), empty salt, info = entry-response, 32 B key\n" +
                "• AEAD: AES-256-GCM (NIST SP 800-38D), per-envelope 12 B random nonce, 16 B tag, AAD = entry-response\n" +
                "• Wire format: Base64-encode the nonce, tag and ciphertext separately, concatenate, then Base64-encode again. Base64 is not encryption.\n" +
                "• Safety: tag mismatch aborts (619) with no plaintext output. The codec zeroes its key and plaintext byte buffers after use.");
            note.Text = L10n.T(
                "本项目仅用于离线教学，不接入真实服务或凭据。演示 token 默认隐藏，可按需复制到系统剪贴板，应用不会保存或记录它；派生密钥不显示、不保存。域名、IP、UUID 均为虚构示例。",
                "Offline teaching demo only, with no real services or credentials. The demo token is hidden by default and can be copied to the system clipboard; the app does not save or log it. The derived key is never shown or saved. Domains, IPs and UUIDs are fictional samples.");
            langButton.Content = L10n.T("Switch to English", "切换到中文");
        }

        langButton.Click += (_, _) =>
        {
            L10n.Toggle();
            ApplyAboutLanguage();
        };
        ApplyAboutLanguage();
        _aboutOpen = true;
        try
        {
            await dialog.ShowAsync();
        }
        finally
        {
            _aboutOpen = false;
        }
    }

    // ---------------------------------------------------------------- 双语界面

    private void RelabelSelectors()
    {
        _refreshingSelectors = true;
        try
        {
            Relabel(SamplePresetSelector, PresetLabel(0), PresetLabel(1), PresetLabel(2));
            Relabel(EnvelopeSelector, new("信封 A", "Envelope A"), new("信封 B", "Envelope B"));
        }
        finally
        {
            _refreshingSelectors = false;
        }

        static void Relabel(ComboBox selector, params LocalText[] labels)
        {
            int selected = selector.SelectedIndex;
            // Replacing the items also refreshes the closed ComboBox's selection presenter.
            selector.Items.Clear();
            foreach (var label in labels)
                selector.Items.Add(new ComboBoxItem { Content = label.Value });
            selector.SelectedIndex = selected;
        }
    }

    private void ApplyLanguage()
    {
        Title = L10n.T("NFF · 数字信封算法演示台", "NFF · Digital Envelope Demo Bench");
        WorkbenchNav.Content = L10n.T("演示工作台", "Demo bench");
        LogsNav.Content = L10n.T("运行日志", "Run log");
        AboutNav.Content = L10n.T("关于 NFF", "About NFF");
        ToolTipService.SetToolTip(AboutNav, L10n.T("关于 NFF", "About NFF"));

        PageTitle.Text = L10n.T("数字信封算法演示台", "Digital Envelope Demo Bench");
        PageSubtitle.Text = L10n.T(
            "输入两段明文，生成信封并校验还原结果 · 离线演示 · HKDF-SHA-256 / AES-256-GCM",
            "Enter two messages, seal envelopes and verify the restored output · offline demo · HKDF-SHA-256 / AES-256-GCM");
        ResetLabel.Text = L10n.T("重置全部", "Reset all");
        ToolTipService.SetToolTip(ResetButton, ResetLabel.Text);
        AutomationProperties.SetName(ResetButton, ResetLabel.Text);
        foreach (var grip in new[] { InputAGrip, InputBGrip, WireGrip, OutputAGrip, OutputBGrip, LogGrip })
            ToolTipService.SetToolTip(grip, L10n.T("上下拖动调整高度", "Drag up or down to resize"));

        FlowCardTitle.Text = L10n.T("算法流程", "Algorithm flow");
        FlowModeSealButton.Content = L10n.T("加密流程", "Seal flow");
        FlowModeOpenButton.Content = L10n.T("解封流程", "Open flow");
        ReplayFlowLabel.Text = L10n.T("重放", "Replay");
        ToolTipService.SetToolTip(ReplayFlowButton, L10n.T("按真实计时重放最近一次操作的流程动画", "Replay the latest operation using its real recorded timings"));
        FlowExpandToggle.Content = _flowUserExpanded ? L10n.T("收起", "Collapse") : L10n.T("展开流程", "Expand flow");

        RelabelSelectors();
        SampleButtonText.Text = L10n.T("随机填充", "Random fill");
        AutomationProperties.SetName(SampleButton, SampleButtonText.Text);
        AutomationProperties.SetName(SamplePresetSelector, L10n.T("示例场景", "Demo preset"));
        AutomationProperties.SetName(EnvelopeSelector, L10n.T("选择信封", "Choose envelope"));
        ToolTipService.SetToolTip(SampleButton, L10n.T("按当前场景随机生成一组演示明文", "Generate a random demo message pair for the preset"));

        InputTitle.Text = L10n.T("输入明文", "Plaintext input");
        InputCaption.Text = L10n.T("步骤 1 · 准备演示数据", "Step 1 · prepare demo data");
        InputA.Header = L10n.T("信息 A", "Message A");
        InputA.PlaceholderText = L10n.T("输入第一段明文", "Enter the first message");
        InputB.Header = L10n.T("信息 B", "Message B");
        InputB.PlaceholderText = L10n.T("输入第二段明文", "Enter the second message");
        SealButton.Content = L10n.T("加密生成信封", "Seal envelopes");

        EnvelopeTitle.Text = L10n.T("数字信封", "Digital envelope");
        EnvelopeCaption.Text = L10n.T("步骤 2 · 查看原格式与结构", "Step 2 · inspect format & structure");
        CopyWireButton.Content = L10n.T("复制两封", "Copy both");
        RelabelDemoTokenToggle();
        CopyTokenButton.Content = L10n.T("复制 token", "Copy token");
        DemoTokenText.Header = L10n.T("A/B 共用 · 只读", "Shared by A/B · read-only");
        AutomationProperties.SetName(DemoTokenText, L10n.T("当前演示 token", "Current demo token"));
        WireText.Header = L10n.T("完整信封 · Base64", "Full envelope · Base64");
        WireText.PlaceholderText = L10n.T("加密后可查看", "Visible after sealing");
        OpenButton.Content = L10n.T("解封并还原", "Open & verify");
        TamperDemoButton.Content = L10n.T("篡改演示", "Tamper demo");
        WrongTokenDemoButton.Content = L10n.T("错误 token", "Wrong token");
        ManualOpenLabel.Text = L10n.T("手动解封", "Manual open");
        ManualOpenDescription.Text = L10n.T("粘贴信封和 token", "Paste an envelope and token");
        AutomationProperties.SetName(ManualOpenButton, ManualOpenLabel.Text);
        AutomationProperties.SetHelpText(ManualOpenButton, ManualOpenDescription.Text);
        ToolTipService.SetToolTip(TamperDemoButton, L10n.T("翻转密文第一个字符后用正确 token 解封：解析通过、认证失败（619）",
            "Change the first ciphertext character and open with the correct token: parsing succeeds, authentication fails (619)."));
        ToolTipService.SetToolTip(WrongTokenDemoButton, L10n.T("用另一段 token 解封原信封：认证失败（619）",
            "Open the original envelope with a different token: authentication fails (619)."));

        ResultTitle.Text = L10n.T("还原与校验", "Restore & verify");
        ResultCaption.Text = L10n.T("步骤 3 · 确认明文一致", "Step 3 · confirm the plaintext matches");
        OutputA.Header = L10n.T("还原信息 A", "Restored A");
        OutputB.Header = L10n.T("还原信息 B", "Restored B");

        LogTitle.Text = L10n.T("运行日志", "Run log");
        LogCaption.Text = L10n.T("时间戳、处理步骤、字节数和用时", "timestamps, steps, byte counts and durations");
        ClearLogButton.Content = L10n.T("清空日志", "Clear log");
        CopyLogButton.Content = L10n.T("复制日志", "Copy log");
        ExportLogButton.Content = L10n.T("导出日志", "Export log");
        LogText.PlaceholderText = L10n.T("运行加密或解封后，处理步骤将显示在这里。", "Seal or open an envelope and the steps will appear here.");
        TimingStatsTitle.Text = L10n.T("耗时统计（本次会话 · 真实测量）", "Timing stats (this session · real measurements)");
        RefreshStatsPanel();

        _sealPlain.SetLabels(
            L10n.T("明文", "Plaintext"),
            L10n.T("输入文本 · 不参与密钥派生", "Input text · never feeds key derivation"));
        _sealUtf8.SetLabels(
            L10n.T("UTF-8 编码", "UTF-8 encoding"),
            L10n.T("字符 → 字节序列，中文 3 B/字 · Emoji 4 B/字", "chars → bytes; CJK 3 B/char · emoji 4 B/char"));
        _sealToken.SetLabels(
            L10n.T("临时 token", "Temporary token"),
            L10n.T("会话级随机熵 · 32 B → 64 B hex · 流程图不展示值", "Session entropy · 32 B → 64 hex chars · value omitted here"));
        _sealHkdf.SetLabels(
            L10n.T("HKDF-SHA-256", "HKDF-SHA-256"),
            L10n.T("RFC 5869 · salt=∅ · info=entry-response → 32 B 密钥", "RFC 5869 · salt=∅ · info=entry-response → 32 B key"));
        _sealGcm.SetLabels(
            L10n.T("AES-256-GCM", "AES-256-GCM"),
            L10n.T("AEAD · 256-bit Key · 96-bit 随机 Nonce · 128-bit Tag · AAD=entry-response", "AEAD · 256-bit key · 96-bit random nonce · 128-bit tag · AAD=entry-response"));
        _sealInnerB64.SetLabels(
            L10n.T("内层 Base64", "Inner Base64"),
            L10n.T("B64(nonce)‖B64(tag)‖B64(密文) · 偏移 0 / 16 / 40", "B64(nonce)‖B64(tag)‖B64(ct) · offsets 0 / 16 / 40"));
        _sealOuterB64.SetLabels(
            L10n.T("外层 Base64", "Outer Base64"),
            L10n.T("对内层 ASCII 字符串再编码 · 仅为文本化传输（非加密）", "encodes the inner ASCII again · transport text only (not encryption)"));
        _openParse.SetLabels(
            L10n.T("解析信封 · 严格 Base64", "Parse envelope · strict Base64"),
            L10n.T("外层解码 → 偏移 16 / 40 切分 nonce、tag、密文并校验长度", "outer decode → split nonce/tag/ct at 16 / 40, validate lengths"));
        _openToken.SetLabels(
            L10n.T("临时 token", "Temporary token"),
            L10n.T("读取本次会话 token · 与加密时完全一致", "reads this session's token · identical to sealing"));
        _openHkdf.SetLabels(
            L10n.T("HKDF-SHA-256", "HKDF-SHA-256"),
            L10n.T("同款派生参数 → 得到同一把 32 B 密钥", "same derivation parameters → the same 32 B key"));
        _openGcm.SetLabels(
            L10n.T("验证 tag 并解密", "Verify tag & decrypt"),
            L10n.T("AES-256-GCM · 先验 128-bit Tag，失配即中止（619）· 不输出明文", "AES-256-GCM · verify the 128-bit tag first; mismatch aborts (619) · no plaintext"));
        _openUtf8.SetLabels(
            L10n.T("还原文本 · UTF-8", "Decode text · UTF-8"),
            L10n.T("严格 UTF-8 解码 · 非法序列拒绝（620）", "strict UTF-8 decode · invalid sequences rejected (620)"));

        DesignNotesHeader.Text = L10n.T(
            "为什么设计信息 A / B？查看通俗原理与密码学详细规格",
            "Why two messages (A/B)? Plain-language rationale and full cryptographic specs");
        DesignWhyTitle.Text = L10n.T(
            "通俗解读 · 为什么要分「信息 A」和「信息 B」？",
            "Plain reading · why split into messages A and B?");
        DesignWhy1.Text = L10n.T(
            "1. 还原真实分块下发：实际系统常把「入口节点参数（域名 / IP / UUID）」与「订阅套餐 / 分流策略」拆成两段独立载荷分别装封，互不串扰。",
            "1. Mirrors real chunked delivery: production systems often seal entry parameters (domains / IPs / UUIDs) and plan/routing policy as two independent payloads.");
        DesignWhy2.Text = L10n.T(
            "2. 直观演示「同密钥、不同 Nonce」：信息 A 与 B 共享同一次会话的临时 token（派生同一把 256-bit 密钥），但每封信封都会重新随机生成 12 字节 Nonce。即使把完全一样的明文填进 A 和 B，密文也会完全不同，防止关联分析与重放。",
            "2. Demonstrates \"same key, different nonce\": A and B share the session token (one 256-bit key), yet every envelope draws a fresh 12-byte nonce. Identical plaintext in both still yields totally different ciphertext, defeating correlation and replay.");
        DesignWhy3.Text = L10n.T(
            "3. 看清「加密」与「编码」的分工：真正保密和防篡改的是 AES-256-GCM；内/外两层 Base64 只负责把二进制字节编码成可传输的纯文本字符串，本身没有任何保密性。",
            "3. Separates \"encryption\" from \"encoding\": AES-256-GCM provides secrecy and tamper detection; the two Base64 layers only carry binary bytes as text and add no secrecy.");
        DesignCryptoTitle.Text = L10n.T(
            "专业规格 · 算法参数、格式布局与安全边界",
            "Specs · algorithm parameters, wire layout and safety boundaries");
        DesignCrypto1.Text = L10n.T(
            "• KDF：HKDF-SHA-256 (RFC 5869) · IKM = 64 B ASCII hex (32 B CSPRNG 熵) · salt = ∅ · info = \"entry-response\" (14 B) → 32 B 密钥；明文不参与派生。",
            "• KDF: HKDF-SHA-256 (RFC 5869) · IKM = 64 ASCII hex chars (32 B CSPRNG entropy) · salt = ∅ · info = \"entry-response\" (14 B) → 32 B key; plaintext never feeds derivation.");
        DesignCrypto2.Text = L10n.T(
            "• AEAD：AES-256-GCM (NIST SP 800-38D) · 256-bit Key · 96-bit 独立随机 Nonce (12 B/封) · 128-bit Tag (16 B) · AAD = \"entry-response\"。",
            "• AEAD: AES-256-GCM (NIST SP 800-38D) · 256-bit key · 96-bit independent random nonce (12 B each) · 128-bit tag (16 B) · AAD = \"entry-response\".");
        DesignCrypto3.Text = L10n.T(
            "• 模式：GCM = CTR 计数器加密 + GHASH 认证；AES-256 主体为 14 轮置换（SubBytes / ShiftRows / MixColumns / AddRoundKey），分组 128-bit。",
            "• Mode: GCM = CTR counter encryption + GHASH authentication; the AES-256 core applies 14 rounds (SubBytes / ShiftRows / MixColumns / AddRoundKey) on 128-bit blocks.");
        DesignCrypto4.Text = L10n.T(
            "• 封装格式：Inner = B64(nonce)[0..16] ‖ B64(tag)[16..40] ‖ B64(ct)[40..]；Wire = B64(ASCII(Inner))，无独立封装密钥头，上限 262,144 B。",
            "• Wire format: Inner = B64(nonce)[0..16] ‖ B64(tag)[16..40] ‖ B64(ct)[40..]; Wire = B64(ASCII(Inner)); no separate envelope-key header; 262,144 B cap.");
        DesignCrypto5.Text = L10n.T(
            "• 校验与擦除：解封严格校验规范 Base64 (612-615) → 认证 Tag 失败即抛 619 且零明文输出 → 严格 UTF-8 (620)；密钥与明文缓冲退出即 ZeroMemory。",
            "• Checks & scrubbing: strict canonical Base64 on open (612-615) → tag mismatch throws 619 with zero plaintext output → strict UTF-8 (620); key and plaintext buffers are ZeroMemory'd on exit.");

        RefreshFlowLabels();
        LayoutFlow(_flowLayoutBucket);
        UpdateBase64Time();
        FlowPhase.Text = _flowPhase.Value;
        RenderStatus();
        RefreshLogText();
        RenderAnatomy(SelectedEnvelope);
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Backseat.App.Infrastructure;

namespace Backseat.App.Controls.Live;

public partial class MarkdownContentView : UserControl
{
    public const int StreamingRenderIntervalMs = 80;

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text),
        typeof(string),
        typeof(MarkdownContentView),
        new PropertyMetadata(string.Empty, OnTextChanged));

    public static readonly DependencyProperty IsStreamingProperty = DependencyProperty.Register(
        nameof(IsStreaming),
        typeof(bool),
        typeof(MarkdownContentView),
        new PropertyMetadata(false, OnIsStreamingChanged));

    private DispatcherTimer? _streamTimer;
    private bool _renderPending;
    private IReadOnlyList<MarkdownBlock> _renderedBlocks = [];

    public MarkdownContentView()
    {
        InitializeComponent();
        Unloaded += OnUnloaded;
    }

    public string Text
    {
        get => (string?)GetValue(TextProperty) ?? string.Empty;
        set => SetValue(TextProperty, value ?? string.Empty);
    }

    public bool IsStreaming
    {
        get => (bool)GetValue(IsStreamingProperty);
        set => SetValue(IsStreamingProperty, value);
    }

    internal void RenderNow()
    {
        _renderPending = false;
        IReadOnlyList<MarkdownBlock> blocks = MarkdownBubbleParser.Parse(Text);

        bool sameStructure = blocks.Count == _renderedBlocks.Count && ContentPanel.Children.Count == blocks.Count;
        if (sameStructure)
        {
            for (int index = 0; index < blocks.Count; index++)
            {
                if (blocks[index].GetType() != _renderedBlocks[index].GetType())
                {
                    sameStructure = false;
                    break;
                }
            }
        }

        if (sameStructure)
        {
            for (int index = 0; index < blocks.Count; index++)
            {
                if (!MarkdownBlockRenderer.BlocksEqual(_renderedBlocks[index], blocks[index])
                    && ContentPanel.Children[index] is FrameworkElement element)
                {
                    MarkdownBlockRenderer.UpdateBlock(element, blocks[index], this);
                }
            }
        }
        else
        {
            ContentPanel.Children.Clear();
            foreach (MarkdownBlock block in blocks)
            {
                FrameworkElement element = MarkdownBlockRenderer.CreateBlock(block, this);
                ContentPanel.Children.Add(element);
            }
        }

        _renderedBlocks = blocks;
        ApplyMargins(blocks);
    }

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        ((MarkdownContentView)d).ScheduleOrRender();
    }

    private static void OnIsStreamingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (MarkdownContentView)d;
        if (view.IsStreaming)
        {
            view.ScheduleStreamRender();
            return;
        }

        view.StopStreamTimer();
        view.RenderNow();
    }

    private void ScheduleOrRender()
    {
        if (!IsStreaming)
        {
            StopStreamTimer();
            RenderNow();
            return;
        }

        ScheduleStreamRender();
    }

    private void ScheduleStreamRender()
    {
        if (_streamTimer is null)
        {
            _streamTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(StreamingRenderIntervalMs),
            };
            _streamTimer.Tick += OnStreamTimerTick;
        }

        _renderPending = true;
        if (!_streamTimer.IsEnabled)
        {
            _streamTimer.Start();
        }
    }

    private void OnStreamTimerTick(object? sender, EventArgs e)
    {
        if (_streamTimer is not null)
        {
            _streamTimer.Stop();
        }

        if (_renderPending)
        {
            RenderNow();
        }
    }

    private void StopStreamTimer()
    {
        _renderPending = false;
        if (_streamTimer is not null)
        {
            _streamTimer.Stop();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        StopStreamTimer();
    }

    private void ApplyMargins(IReadOnlyList<MarkdownBlock> blocks)
    {
        double spacing = ResolveSpacing();
        for (int index = 0; index < blocks.Count && index < ContentPanel.Children.Count; index++)
        {
            if (blocks[index] is MarkdownRule)
            {
                continue;
            }

            if (ContentPanel.Children[index] is FrameworkElement element)
            {
                element.Margin = index == blocks.Count - 1
                    ? new Thickness(0)
                    : new Thickness(0, 0, 0, spacing);
            }
        }
    }

    private double ResolveSpacing()
    {
        if (TryFindResource("Sp2") is double local)
        {
            return local;
        }

        if (Application.Current?.TryFindResource("Sp2") is double application)
        {
            return application;
        }

        return 0;
    }
}

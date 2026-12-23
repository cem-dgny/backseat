using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Backseat.App.Infrastructure;

namespace Backseat.App.Controls.Live;

internal static class MarkdownBlockRenderer
{
    private const double ParagraphLineHeight = 22.5;
    private const double CodeLineHeight = 19.5;
    private const double ListMarkerMinWidth = 18;

    public static FrameworkElement CreateBlock(MarkdownBlock block, FrameworkElement owner)
    {
        ArgumentNullException.ThrowIfNull(block);
        ArgumentNullException.ThrowIfNull(owner);

        return block switch
        {
            MarkdownParagraph paragraph => CreateParagraph(paragraph, owner),
            MarkdownCodeBlock codeBlock => CreateCodeBlock(codeBlock, owner),
            MarkdownList list => CreateList(list, owner),
            MarkdownTable table => CreateTable(table, owner),
            MarkdownRule => CreateRule(owner),
            _ => throw new NotSupportedException($"Unsupported markdown block '{block.GetType().Name}'."),
        };
    }

    public static void UpdateBlock(FrameworkElement element, MarkdownBlock block, FrameworkElement owner)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(block);
        ArgumentNullException.ThrowIfNull(owner);

        switch (block)
        {
            case MarkdownParagraph paragraph when element is TextBlock textBlock:
                ApplyParagraph(textBlock, paragraph, owner);
                break;
            case MarkdownCodeBlock codeBlock when element is Border border && border.Child is TextBlock codeText:
                if (!string.Equals(codeText.Text, codeBlock.Code, StringComparison.Ordinal))
                {
                    codeText.Text = codeBlock.Code;
                }

                break;
            case MarkdownList list when element is StackPanel panel:
                UpdateList(panel, list, owner);
                break;
            case MarkdownTable table when element is Border tableBorder:
                UpdateTable(tableBorder, table, owner);
                break;
            case MarkdownRule:
                break;
        }
    }

    public static bool BlocksEqual(MarkdownBlock? left, MarkdownBlock? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null || left.GetType() != right.GetType())
        {
            return false;
        }

        return (left, right) switch
        {
            (MarkdownParagraph a, MarkdownParagraph b) =>
                a.IsHeading == b.IsHeading && InlinesEqual(a.Inlines, b.Inlines),
            (MarkdownCodeBlock a, MarkdownCodeBlock b) =>
                string.Equals(a.Code, b.Code, StringComparison.Ordinal)
                && string.Equals(a.Language, b.Language, StringComparison.Ordinal),
            (MarkdownList a, MarkdownList b) => ListsEqual(a, b),
            (MarkdownTable a, MarkdownTable b) => TablesEqual(a, b),
            (MarkdownRule, MarkdownRule) => true,
            _ => false,
        };
    }

    private static TextBlock CreateParagraph(MarkdownParagraph paragraph, FrameworkElement owner)
    {
        TextBlock textBlock = CreateBodyTextBlock(owner);
        ApplyParagraph(textBlock, paragraph, owner);
        return textBlock;
    }

    private static TextBlock CreateBodyTextBlock(FrameworkElement owner)
    {
        return new TextBlock
        {
            FontFamily = Res<FontFamily>(owner, "FontUi"),
            FontSize = Res<double>(owner, "FsMd"),
            Foreground = Res<Brush>(owner, "TextPrimaryBrush"),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = ParagraphLineHeight,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            Focusable = false,
        };
    }

    private static void ApplyParagraph(TextBlock textBlock, MarkdownParagraph paragraph, FrameworkElement owner)
    {
        textBlock.FontWeight = paragraph.IsHeading ? FontWeights.SemiBold : FontWeights.Normal;
        SetInlines(textBlock, paragraph.Inlines, owner);
    }

    private static void SetInlines(
        TextBlock textBlock,
        IReadOnlyList<MarkdownInline> inlines,
        FrameworkElement owner)
    {
        textBlock.Text = string.Empty;
        textBlock.Inlines.Clear();
        if (inlines.Count == 0)
        {
            return;
        }

        if (inlines.Count == 1 && inlines[0] is MarkdownTextInline plain)
        {
            textBlock.Text = plain.Text;
            return;
        }

        AppendInlines(textBlock.Inlines, inlines, owner);
    }

    private static void SetInlinesIfChanged(
        TextBlock textBlock,
        IReadOnlyList<MarkdownInline> inlines,
        FrameworkElement owner)
    {
        if (textBlock.Tag is IReadOnlyList<MarkdownInline> previous && InlinesEqual(previous, inlines))
        {
            return;
        }

        SetInlines(textBlock, inlines, owner);
        textBlock.Tag = inlines;
    }

    private static Border CreateCodeBlock(MarkdownCodeBlock codeBlock, FrameworkElement owner)
    {
        var text = new TextBlock
        {
            FontFamily = Res<FontFamily>(owner, "FontMono"),
            FontSize = Res<double>(owner, "FsSm"),
            Foreground = Res<Brush>(owner, "TextPrimaryBrush"),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = CodeLineHeight,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            Focusable = false,
            Text = codeBlock.Code,
        };

        return new Border
        {
            Background = Res<Brush>(owner, "BgInsetBrush"),
            CornerRadius = Res<CornerRadius>(owner, "RSm"),
            Padding = Res<Thickness>(owner, "PadInset"),
            SnapsToDevicePixels = true,
            Child = text,
        };
    }

    private static StackPanel CreateList(MarkdownList list, FrameworkElement owner)
    {
        var panel = new StackPanel
        {
            Focusable = false,
        };
        UpdateList(panel, list, owner);
        return panel;
    }

    private static void UpdateList(StackPanel panel, MarkdownList list, FrameworkElement owner)
    {
        FontFamily fontUi = Res<FontFamily>(owner, "FontUi");
        double fontSize = Res<double>(owner, "FsMd");
        Brush markerBrush = Res<Brush>(owner, "TextSecondaryBrush");
        double markerGap = Res<double>(owner, "Sp2");
        var contentMargin = new Thickness(0, 0, 0, 4);

        while (panel.Children.Count > list.Items.Count)
        {
            panel.Children.RemoveAt(panel.Children.Count - 1);
        }

        for (int index = 0; index < list.Items.Count; index++)
        {
            MarkdownListItem item = list.Items[index];
            if (index < panel.Children.Count
                && panel.Children[index] is Grid grid
                && grid.Children.Count == 2
                && grid.Children[0] is TextBlock marker
                && grid.Children[1] is TextBlock content)
            {
                if (!string.Equals(marker.Text, item.Marker, StringComparison.Ordinal))
                {
                    marker.Text = item.Marker;
                }

                SetInlinesIfChanged(content, item.Inlines, owner);
                continue;
            }

            Grid created = CreateListItem(
                item,
                owner,
                fontUi,
                fontSize,
                markerBrush,
                markerGap,
                contentMargin);
            if (index < panel.Children.Count)
            {
                panel.Children[index] = created;
            }
            else
            {
                panel.Children.Add(created);
            }
        }
    }

    private static Grid CreateListItem(
        MarkdownListItem item,
        FrameworkElement owner,
        FontFamily fontUi,
        double fontSize,
        Brush markerBrush,
        double markerGap,
        Thickness contentMargin)
    {
        var grid = new Grid
        {
            Focusable = false,
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var marker = new TextBlock
        {
            Text = item.Marker,
            FontFamily = fontUi,
            FontSize = fontSize,
            Foreground = markerBrush,
            MinWidth = ListMarkerMinWidth,
            Margin = new Thickness(0, 0, markerGap, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Focusable = false,
        };
        Grid.SetColumn(marker, 0);
        grid.Children.Add(marker);

        TextBlock content = CreateBodyTextBlock(owner);
        content.Margin = contentMargin;
        SetInlinesIfChanged(content, item.Inlines, owner);
        Grid.SetColumn(content, 1);
        grid.Children.Add(content);

        return grid;
    }

    private static Border CreateTable(MarkdownTable table, FrameworkElement owner)
    {
        return new Border
        {
            Background = Res<Brush>(owner, "BgInsetBrush"),
            CornerRadius = Res<CornerRadius>(owner, "RSm"),
            Padding = Res<Thickness>(owner, "PadControlSm"),
            SnapsToDevicePixels = true,
            Child = BuildTableGrid(table, owner),
        };
    }

    private static void UpdateTable(Border tableBorder, MarkdownTable table, FrameworkElement owner)
    {
        int columnCount = Math.Min(table.Header.Count, 8);
        if (tableBorder.Child is Grid grid && grid.ColumnDefinitions.Count == columnCount)
        {
            UpdateTableGrid(grid, table, owner, columnCount);
            return;
        }

        tableBorder.Child = BuildTableGrid(table, owner);
    }

    private static Grid BuildTableGrid(MarkdownTable table, FrameworkElement owner)
    {
        var grid = new Grid
        {
            Focusable = false,
        };

        int columnCount = Math.Min(table.Header.Count, 8);
        for (int column = 0; column < columnCount; column++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        UpdateTableGrid(grid, table, owner, columnCount);
        return grid;
    }

    private static void UpdateTableGrid(
        Grid grid,
        MarkdownTable table,
        FrameworkElement owner,
        int columnCount)
    {
        IReadOnlyList<IReadOnlyList<IReadOnlyList<MarkdownInline>>> cellRows = ResolveCellRows(table);
        int desiredRowCount = 1 + cellRows.Count;
        while (grid.RowDefinitions.Count < desiredRowCount)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        while (grid.RowDefinitions.Count > desiredRowCount)
        {
            grid.RowDefinitions.RemoveAt(grid.RowDefinitions.Count - 1);
        }

        foreach (UIElement child in grid.Children.Cast<UIElement>().ToList())
        {
            if (Grid.GetRow(child) >= desiredRowCount)
            {
                grid.Children.Remove(child);
            }
        }

        var headerCells = new Dictionary<int, Border>();
        var dataCells = new Dictionary<(int Row, int Column), TextBlock>();
        foreach (UIElement child in grid.Children)
        {
            int row = Grid.GetRow(child);
            int column = Grid.GetColumn(child);
            if (row == 0 && child is Border border && border.Child is TextBlock)
            {
                headerCells[column] = border;
            }
            else if (row > 0 && child is TextBlock text)
            {
                dataCells[(row, column)] = text;
            }
        }

        FontFamily fontUi = Res<FontFamily>(owner, "FontUi");
        double cellFontSize = Res<double>(owner, "FsSm");
        Brush headerBrush = Res<Brush>(owner, "TextSecondaryBrush");
        Brush dataBrush = Res<Brush>(owner, "TextPrimaryBrush");
        Brush dividerBrush = Res<Brush>(owner, "DividerBrush");
        var cellMargin = new Thickness(0, 2, 0, 2);

        for (int column = 0; column < columnCount; column++)
        {
            IReadOnlyList<MarkdownInline> headerInlines = column < table.Header.Count
                ? table.Header[column]
                : [];
            if (headerCells.TryGetValue(column, out Border? existingHeader)
                && existingHeader.Child is TextBlock existingHeaderText)
            {
                SetInlinesIfChanged(existingHeaderText, headerInlines, owner);
                continue;
            }

            var headerText = new TextBlock
            {
                FontFamily = fontUi,
                FontSize = cellFontSize,
                FontWeight = FontWeights.SemiBold,
                Foreground = headerBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = cellMargin,
                Focusable = false,
            };
            SetInlinesIfChanged(headerText, headerInlines, owner);

            var headerBorder = new Border
            {
                BorderBrush = dividerBrush,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Margin = new Thickness(0, 0, 0, 4),
                SnapsToDevicePixels = true,
                Child = headerText,
            };
            Grid.SetRow(headerBorder, 0);
            Grid.SetColumn(headerBorder, column);
            grid.Children.Add(headerBorder);
        }

        for (int row = 0; row < cellRows.Count; row++)
        {
            IReadOnlyList<IReadOnlyList<MarkdownInline>> cells = cellRows[row];
            for (int column = 0; column < columnCount; column++)
            {
                IReadOnlyList<MarkdownInline> cellInlines = column < cells.Count ? cells[column] : [];
                if (dataCells.TryGetValue((row + 1, column), out TextBlock? existingCell))
                {
                    SetInlinesIfChanged(existingCell, cellInlines, owner);
                    continue;
                }

                var cellText = new TextBlock
                {
                    FontFamily = fontUi,
                    FontSize = cellFontSize,
                    Foreground = dataBrush,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = cellMargin,
                    Focusable = false,
                };
                SetInlinesIfChanged(cellText, cellInlines, owner);
                Grid.SetRow(cellText, row + 1);
                Grid.SetColumn(cellText, column);
                grid.Children.Add(cellText);
            }
        }
    }

    private static Border CreateRule(FrameworkElement owner)
    {
        double spacing = Res<double>(owner, "Sp2");
        return new Border
        {
            Height = 1,
            Background = Res<Brush>(owner, "DividerBrush"),
            Margin = new Thickness(0, spacing, 0, spacing),
            SnapsToDevicePixels = true,
        };
    }

    private static void AppendInlines(
        InlineCollection target,
        IReadOnlyList<MarkdownInline> inlines,
        FrameworkElement owner)
    {
        foreach (MarkdownInline inline in inlines)
        {
            switch (inline)
            {
                case MarkdownTextInline text:
                    target.Add(new Run(text.Text));
                    break;
                case MarkdownCodeInline code:
                    target.Add(CreateCodeRun(code.Code, owner));
                    break;
                case MarkdownBoldInline bold:
                    var boldInline = new Bold();
                    AppendInlines(boldInline.Inlines, bold.Children, owner);
                    target.Add(boldInline);
                    break;
                case MarkdownItalicInline italic:
                    var italicInline = new Italic();
                    AppendInlines(italicInline.Inlines, italic.Children, owner);
                    target.Add(italicInline);
                    break;
                case MarkdownLineBreakInline:
                    target.Add(new LineBreak());
                    break;
            }
        }
    }

    private static Run CreateCodeRun(string code, FrameworkElement owner)
    {
        return new Run("\u200A" + code + "\u200A")
        {
            FontFamily = Res<FontFamily>(owner, "FontMono"),
            FontSize = Res<double>(owner, "FsSm"),
            Background = Res<Brush>(owner, "BgInsetBrush"),
            Foreground = Res<Brush>(owner, "TextPrimaryBrush"),
        };
    }

    private static bool ListsEqual(MarkdownList left, MarkdownList right)
    {
        if (left.Ordered != right.Ordered
            || left.StartNumber != right.StartNumber
            || left.Items.Count != right.Items.Count)
        {
            return false;
        }

        for (int index = 0; index < left.Items.Count; index++)
        {
            MarkdownListItem a = left.Items[index];
            MarkdownListItem b = right.Items[index];
            if (!string.Equals(a.Marker, b.Marker, StringComparison.Ordinal)
                || !InlinesEqual(a.Inlines, b.Inlines))
            {
                return false;
            }
        }

        return true;
    }

    private static IReadOnlyList<IReadOnlyList<IReadOnlyList<MarkdownInline>>> ResolveCellRows(MarkdownTable table)
    {
        if (table.CellRows.Count > 0)
        {
            return table.CellRows;
        }

        var fallback = new List<IReadOnlyList<IReadOnlyList<MarkdownInline>>>(table.Rows.Count);
        foreach (IReadOnlyList<MarkdownInline> row in table.Rows)
        {
            fallback.Add([row]);
        }

        return fallback;
    }

    private static bool TablesEqual(MarkdownTable left, MarkdownTable right)
    {
        if (!RowsEqual(left.Header, right.Header))
        {
            return false;
        }

        IReadOnlyList<IReadOnlyList<IReadOnlyList<MarkdownInline>>> leftRows = ResolveCellRows(left);
        IReadOnlyList<IReadOnlyList<IReadOnlyList<MarkdownInline>>> rightRows = ResolveCellRows(right);
        if (leftRows.Count != rightRows.Count)
        {
            return false;
        }

        for (int index = 0; index < leftRows.Count; index++)
        {
            if (!RowsEqual(leftRows[index], rightRows[index]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool RowsEqual(
        IReadOnlyList<IReadOnlyList<MarkdownInline>> left,
        IReadOnlyList<IReadOnlyList<MarkdownInline>> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (int index = 0; index < left.Count; index++)
        {
            if (!InlinesEqual(left[index], right[index]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool InlinesEqual(IReadOnlyList<MarkdownInline> left, IReadOnlyList<MarkdownInline> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        for (int index = 0; index < left.Count; index++)
        {
            if (!InlineEqual(left[index], right[index]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool InlineEqual(MarkdownInline left, MarkdownInline right)
    {
        return (left, right) switch
        {
            (MarkdownTextInline a, MarkdownTextInline b) => string.Equals(a.Text, b.Text, StringComparison.Ordinal),
            (MarkdownCodeInline a, MarkdownCodeInline b) => string.Equals(a.Code, b.Code, StringComparison.Ordinal),
            (MarkdownBoldInline a, MarkdownBoldInline b) => InlinesEqual(a.Children, b.Children),
            (MarkdownItalicInline a, MarkdownItalicInline b) => InlinesEqual(a.Children, b.Children),
            (MarkdownLineBreakInline, MarkdownLineBreakInline) => true,
            _ => false,
        };
    }

    private static T Res<T>(FrameworkElement owner, string key)
    {
        if (owner.TryFindResource(key) is T local)
        {
            return local;
        }

        if (Application.Current?.TryFindResource(key) is T application)
        {
            return application;
        }

        throw new InvalidOperationException($"Theme resource '{key}' was not found.");
    }
}

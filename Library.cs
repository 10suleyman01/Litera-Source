namespace Litera;

public partial class MainWindow {
    TextBlock LabelOf(string text, double size = 14, string tint = "Ink", bool bold = false) => new() {
        Text = text, FontSize = size, Foreground = Paint(tint),
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
    };

    Button Tool(string glyph, string hint, Action run) {
        var icon = new TextBlock { Text = glyph, Style = (Style)FindResource("Glyph"), FontSize = 15 };
        var button = new Button {
            Content = icon, Style = (Style)FindResource("Icon"), ToolTip = hint, Foreground = Paint("Sub"), Width = 32,
            Height = 32
        };
        System.Windows.Automation.AutomationProperties.SetName(button, hint);
        button.Click += (_, _) => run();
        return button;
    }

    static void DockChild(DockPanel parent, UIElement child, Dock where) {
        DockPanel.SetDock(child, where);
        parent.Children.Add(child);
    }

    Button RowButton(object content, Action click, string title) {
        var b = new Button {
            Content = content, HorizontalContentAlignment = HorizontalAlignment.Stretch, ToolTip = title,
            Padding = new Thickness(10, 9, 10, 9)
        };
        System.Windows.Automation.AutomationProperties.SetName(b, title);
        b.Click += (_, _) => click();
        return b;
    }

    void FilterChanged(object sender, TextChangedEventArgs e) {
        if (ClearQuery != null && Empty != null) RefreshShelf();
    }

    void ClearQuery_Click(object sender, RoutedEventArgs e) {
        Query.Clear();
        Query.Focus();
    }

    void RefreshShelf() {
        Active(Library, !homePins);
        Active(Bookmarks, homePins);
        bool welcome = !homePins && db.Books.Count == 0;
        Show(Welcome, welcome);
        Show(LibraryView, !welcome);
        Rows.Children.Clear();
        if (welcome) return;
        PageHeading.Text = homePins ? "Закладки" : "Моя библиотека";
        string text = Query.Text.Trim();
        Show(Hint, Query.Text.Length == 0);
        Show(ClearQuery, Query.Text.Length != 0);
        bool Matches(string? x) => x?.Contains(text, StringComparison.CurrentCultureIgnoreCase) == true;
        if (homePins) {
            foreach (var pair in db.Books.SelectMany(rec => rec.Marks.Select(mark => (rec, mark)))
                         .Where(x => Matches(x.rec.Name) || Matches(x.mark.Title)).OrderByDescending(x => x.mark.Made))
                Rows.Children.Add(BookRow(pair.rec, pair.mark, false));
        }
        else {
            foreach (var rec in db.Books.Where(b => Matches(b.Name)))
                Rows.Children.Add(BookRow(rec, null, Rows.Children.Count == 0 && text.Length == 0));
        }

        Show(Empty, Rows.Children.Count == 0);
        EmptyTitle.Text = text.Length > 0 ? "Ничего не найдено" : "Закладок пока нет";
        EmptyText.Text = text.Length > 0
            ? "Введите другую часть названия."
            : "Во время чтения нажмите Ctrl+D, чтобы сохранить страницу.";
    }

    Border BookRow(Entry rec, Mark? mark, bool latest) {
        var row = new DockPanel();
        var tools = new StackPanel {
            Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 9, 0)
        };
        if (mark != null) {
            tools.Children.Add(Tool("\uE70F", "Изменить название", () => Rename(rec, mark)));
            tools.Children.Add(Tool("\uE74D", "Удалить закладку", () => DeleteMark(rec, mark)));
        }
        else {
            if (rec.Marks.Count > 0) {
                var nb = Tool("\uE734", $"Закладки книги · {rec.Marks.Count}", async () => {
                    await OpenBook(rec.FileName);
                    if (entry == rec) {
                        panePins = true;
                        Show(Pane);
                        RefreshPane();
                    }
                });
                nb.Foreground = Paint("Accent");
                nb.Content = new System.Windows.Shapes.Path {
                    Data = Geometry.Parse("M4,2 L16,2 Q17,2 17,3 V18 L10,13.8 3,18 V3 Q3,2 4,2Z"),
                    Style = (Style)FindResource("LineIcon")
                };
                tools.Children.Add(nb);
            }

            tools.Children.Add(Tool("\uE8BB", "Убрать из библиотеки", () => Dialog("Убрать книгу?",
                $"«{Short(rec.Name)}» исчезнет из библиотеки вместе с закладками и прогрессом чтения. Файл останется на диске.",
                "Убрать", () => {
                    db.Books.Remove(rec);
                    Save();
                    RefreshShelf();
                    try {
                        File.Delete(rec.ThumbPath);
                    }
                    catch (IOException) {
                    }
                    catch (UnauthorizedAccessException) {
                    }
                })));
        }

        DockChild(row, tools, Dock.Right);
        var main = new DockPanel();
        var preview = new Grid {
            Width = latest ? 76 : 49, Height = latest ? 102 : 65, Margin = new Thickness(0, 0, 18, 0),
            Background = Paint("Edge")
        };
        var badge = LabelOf(rec.Type, 12, "Sub", true);
        badge.HorizontalAlignment = HorizontalAlignment.Center;
        preview.Children.Add(badge);
        if (rec.Cover is BitmapImage source) {
            var image = new Image { Source = source, Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            preview.Children.Add(image);
        }

        DockChild(main, preview, Dock.Left);
        if (mark == null) {
            var status = new StackPanel {
                VerticalAlignment = VerticalAlignment.Center, Width = latest ? 150 : 136,
                Margin = new Thickness(18, 0, 7, 0)
            };
            if (latest) {
                var go = LabelOf("Продолжить   →", 15, "Ink", true);
                go.Foreground = Brushes.White;
                go.HorizontalAlignment = HorizontalAlignment.Center;
                status.Children.Add(new Border {
                    Background = ColorOf("#166352"), Padding = new Thickness(9, 11, 9, 11),
                    CornerRadius = new CornerRadius(8), Child = go
                });
            }
            else {
                var info = new DockPanel();
                DockChild(info, LabelOf(rec.Percentage, 13, "Accent", true), Dock.Right);
                info.Children.Add(LabelOf(rec.LastRead, 13, "Sub"));
                status.Children.Add(info);
                status.Children.Add(Meter(rec.Percent, 136));
            }

            DockChild(main, status, Dock.Right);
        }
        else {
            DockChild(main, LabelOf(mark.Made.ToString("dd MMM yyyy"), 13, "Sub"), Dock.Right);
        }

        var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0) };
        if (latest) {
            var subtitle = LabelOf("ПОСЛЕДНЯЯ КНИГА", 11, "Accent", true);
            subtitle.Margin = new Thickness(0, 0, 0, 5);
            body.Children.Add(subtitle);
        }

        var title = LabelOf(mark?.Title ?? rec.Name, latest ? 21 : 17, "Ink", true);
        if (latest) title.FontFamily = new FontFamily("Georgia");
        body.Children.Add(title);
        var small = LabelOf(mark == null ? rec.Details + (latest ? "    ·    " + rec.Percentage : "") :
            string.IsNullOrWhiteSpace(mark.Label) ? rec.Name : $"Стр. {mark.Page}    ·    {rec.Name}", 14, "Sub");
        small.Margin = new Thickness(0, 5, 0, 0);
        body.Children.Add(small);
        if (latest) body.Children.Add(Meter(rec.Percent, 185));
        main.Children.Add(body);
        var open = RowButton(main, async () => await OpenBook(rec.FileName, mark?.Page), rec.FileName);
        open.Padding = new Thickness(15, latest ? 17 : 12, 10, latest ? 17 : 12);
        row.Children.Add(open);
        return new Border {
            Child = row, Background = Paint(latest ? "Mist" : "Panel"), CornerRadius = new CornerRadius(12),
            BorderBrush = Paint(latest ? "Mist" : "Edge"), BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, latest ? 18 : 10)
        };
    }

    Border Meter(double percent, double width) => new() {
        Width = width, Height = 5, HorizontalAlignment = HorizontalAlignment.Left, Background = Paint("Edge"),
        CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 10, 0, 0),
        Child = new Border {
            Width = width * percent / 100, CornerRadius = new CornerRadius(3),
            HorizontalAlignment = HorizontalAlignment.Left, Background = Paint("Accent")
        }
    };

    static string Short(string? name) => name == null ? "" : name.Length > 82 ? name[..81] + "…" : name;

    void AddMark_Click(object sender, RoutedEventArgs e) {
        if (entry == null) return;
        int n = entry.Page;
        var found = entry.Marks.FirstOrDefault(x => x.Page == n);
        if (found == null) {
            entry.Marks.Add(new Mark { Page = n });
            Say($"Закладка добавлена   ·   Стр. {n}");
        }
        else if (!string.IsNullOrEmpty(found.Label)) {
            DeleteMark(entry, found);
            return;
        }
        else {
            entry.Marks.Remove(found);
            Say($"Закладка снята   ·   Стр. {n}");
        }

        UpdateMarks();
    }

    void Rename(Entry owner, Mark mark) => Dialog("Название закладки", $"{Short(owner.Name)}   ·   Стр. {mark.Page}",
        "Сохранить",
        () => {
            mark.Label = NoteInput.Text.Trim();
            UpdateMarks();
        }, mark.Label);

    void DeleteMark(Entry owner, Mark mark) => Dialog("Удалить закладку?",
        $"«{Short(mark.Title)}»   ·   {Short(owner.Name)}", "Удалить",
        () => {
            owner.Marks.Remove(mark);
            UpdateMarks();
        });

    void UpdateMarks() {
        Save();
        if (doc != null) {
            UpdateBar();
            RefreshPane();
        }
        else RefreshShelf();
    }

    void ShowPane_Click(object sender, RoutedEventArgs e) {
        Show(Pane, !VisibleNow(Pane));
        RefreshPane();
    }

    void Toc_Click(object sender, RoutedEventArgs e) {
        panePins = false;
        RefreshPane();
        PaneScroll.ScrollToTop();
    }

    void Pins_Click(object sender, RoutedEventArgs e) {
        panePins = true;
        RefreshPane();
        PaneScroll.ScrollToTop();
    }

    void RefreshPane() {
        Active(ShowPane, VisibleNow(Pane));
        if (entry == null || doc == null || !VisibleNow(Pane)) return;
        Active(Toc, !panePins);
        Active(Pins, panePins);
        PanelRows.Children.Clear();
        if (panePins) {
            var owner = entry;
            foreach (var mark in entry.Marks.OrderBy(x => x.Page)) {
                var line = new DockPanel { Margin = new Thickness(0, 2, 3, 2) };
                DockChild(line, Tool("\uE74D", "Удалить закладку", () => DeleteMark(owner, mark)), Dock.Right);
                DockChild(line, Tool("\uE70F", "Изменить название", () => Rename(owner, mark)), Dock.Right);
                var content = new StackPanel();
                content.Children.Add(LabelOf(mark.Title, 14, "Ink", true));
                content.Children.Add(LabelOf(
                    mark.Label.Length > 0
                        ? $"Стр. {mark.Page}   ·   {mark.Made:dd.MM.yy}"
                        : mark.Made.ToString("dd.MM.yyyy"), 12, "Sub"));
                var link = RowButton(content, async () => await Go(mark.Page), mark.Title);
                Active(link, mark.Page == entry.Page);
                line.Children.Add(link);
                PanelRows.Children.Add(line);
            }
        }
        else {
            foreach (var c in doc.Chapters) {
                var content = new DockPanel();
                DockChild(content, LabelOf(c.Page.ToString(), 13, "Sub"), Dock.Right);
                var title = LabelOf(c.Name, 14);
                title.Margin = new Thickness(Math.Min(4, c.Level) * 9, 0, 6, 0);
                content.Children.Add(title);
                var link = RowButton(content, async () => await Go(c.Page), c.Name);
                Active(link, c.Page == entry.Page);
                PanelRows.Children.Add(link);
            }
        }

        if (PanelRows.Children.Count == 0) {
            var text = LabelOf(
                panePins
                    ? "Нажмите Ctrl+D, чтобы добавить закладку на текущей странице."
                    : "В книге нет доступного оглавления.", 14, "Sub");
            text.TextWrapping = TextWrapping.Wrap;
            text.Margin = new Thickness(11, 16, 14, 0);
            PanelRows.Children.Add(text);
        }
    }
}
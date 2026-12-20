global using System.Windows;
global using System.Windows.Media;
global using System.Windows.Input;
global using System.Windows.Controls;
global using System.Windows.Threading;
global using Microsoft.Win32;
global using System.Windows.Media.Imaging;
using System.ComponentModel;
using System.Windows.Shell;

namespace Litera;

public partial class MainWindow : Window {
    readonly Shelf db = Shelf.Load();
    readonly DispatcherTimer toast = new() { Interval = TimeSpan.FromSeconds(2.4) };
    readonly DispatcherTimer saveDelay = new() { Interval = TimeSpan.FromMilliseconds(380) };
    Action? dialogAction;
    bool closed, homePins, panePins = true, full;
    WindowState oldState;
    Book? doc;
    Entry? entry;
    CancellationTokenSource? loading;
    readonly SemaphoreSlim engine = new(1, 1);

    public MainWindow() {
        InitializeComponent();
        ApplyTheme();
        Width = Math.Clamp(db.Width, MinWidth, Math.Max(MinWidth, SystemParameters.WorkArea.Width - 24));
        Height = Math.Clamp(db.Height, MinHeight, Math.Max(MinHeight, SystemParameters.WorkArea.Height - 20));
        if (db.Maximized) WindowState = WindowState.Maximized;
        SizeChanged += (_, _) => {
            Artwork.Height = Math.Clamp(ActualHeight - 400, 116, 212);
            UpdateTrack();
        };
        Track.SizeChanged += (_, _) => UpdateTrack();
        toast.Tick += (_, _) => {
            toast.Stop();
            Hide(Notice);
        };
        saveDelay.Tick += (_, _) => Save();
        ((TextBlock)MaxBtn.Content).FontSize = 12;
        ((TextBlock)MinBtn.Content).FontSize = 12;
        RefreshShelf();
    }

    public async Task Start(string path) {
        if (db.Recovered) Say("Не удалось прочитать основной файл библиотеки. Проверена резервная копия.", 5);
        var last = db.Books.Find(x => x.Id == db.Resume);
        if (path.Length > 0) await OpenBook(path);
        else if (last != null && File.Exists(last.FileName)) await OpenBook(last.FileName);
    }

    public async void Receive(string? path) {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (!string.IsNullOrEmpty(path) && !VisibleNow(Overlay)) await OpenBook(path);
    }

    public static bool VisibleNow(UIElement item) => item.Visibility == Visibility.Visible;

    static void Show(UIElement item, bool visible = true) =>
        item.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    static void Hide(UIElement item) => Show(item, false);
    static SolidColorBrush ColorOf(string hex) => new((Color)ColorConverter.ConvertFromString(hex));
    Brush Paint(string name) => (Brush)FindResource(name);

    void ApplyTheme() {
        void Set(string key, string day, string night) => Resources[key] = ColorOf(db.Dark ? night : day);
        Set("Ink", "#203B35", "#E6EFEA");
        Set("Sub", "#5D706C", "#ADC1BA");
        Set("Paper", "#F9F9F5", "#17211F");
        Set("Desk", "#E8EBE8", "#101615");
        Set("Panel", "#FFFFFF", "#212E2B");
        Set("Mist", "#E4EFE9", "#2D4840");
        Set("Hover", "#EAF1EE", "#30463F");
        Set("Edge", "#DAE3DD", "#3B4B46");
        Set("Accent", "#156351", "#80D6BA");
        ((TextBlock)Theme.Content).Text = db.Dark ? "\uE706" : "\uE708";
        Theme.ToolTip = db.Dark ? "Светлая тема" : "Тёмная тема";
        System.Windows.Automation.AutomationProperties.SetName(Theme, (string)Theme.ToolTip);
    }

    void Active(Button button, bool selected) {
        button.Background = selected ? Paint("Mist") : Brushes.Transparent;
        button.Foreground = Paint(selected ? "Accent" : "Ink");
    }

    void Theme_Click(object sender, RoutedEventArgs e) {
        db.Dark = !db.Dark;
        ApplyTheme();
        Save();
        if (doc == null) RefreshShelf();
        else {
            UpdateBar();
            RefreshPane();
            _ = DrawPage(true);
        }
    }

    void Save() {
        saveDelay.Stop();
        if (!db.Save()) Say("Не удалось сохранить данные. Проверьте свободное место и доступ к папке LiteraReader.", 6);
    }

    void Later() {
        saveDelay.Stop();
        saveDelay.Start();
    }

    void Say(string text, double seconds = 2.4) {
        toast.Stop();
        NoticeText.Text = text;
        Show(Notice);
        toast.Interval = TimeSpan.FromSeconds(seconds);
        toast.Start();
    }

    void Dialog(string title, string info, string ok = "Понятно", Action? action = null, string? input = null,
        bool tips = false) {
        Hide(Notice);
        dialogAction = action;
        DialogHeading.Text = title;
        DialogInfo.Text = info;
        Show(DialogInfo, info.Length > 0);
        ConfirmDialog.Content = ok;
        Show(InputFrame, input != null);
        Show(Tips, tips);
        Show(CancelDialog, action != null);
        Body.IsEnabled = false;
        Show(Overlay);
        if (input != null) {
            NoteInput.Text = input;
            NoteInput.Focus();
            NoteInput.SelectAll();
        }
        else ConfirmDialog.Focus();
    }

    void CloseDialog_Click(object sender, RoutedEventArgs e) {
        dialogAction = null;
        Hide(Overlay);
        Body.IsEnabled = true;
        Focus();
    }

    void Confirm_Click(object sender, RoutedEventArgs e) {
        var next = dialogAction;
        CloseDialog_Click(sender, e);
        next?.Invoke();
    }

    void Help_Click(object sender, RoutedEventArgs e) {
        Tips.Children.Clear();
        foreach (var (label, keys) in new (string, string)[] {
                     ("Открыть книгу", "Ctrl + O"), ("Листать страницы", "←   →   /   PgUp   PgDn"),
                     ("Перейти к странице", "Ctrl + G"), ("Поставить или снять закладку", "Ctrl + D"),
                     ("Содержание и закладки", "Ctrl + B"), ("Изменить масштаб", "Ctrl + колесо"),
                     ("Страница целиком / по ширине", "Ctrl + 0   /   Ctrl + 1"),
                     ("На весь экран", "F11"), ("Назад / выйти из режима", "Esc")
                 }) {
            var item = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            item.Children.Add(LabelOf(keys, 14, "Accent", true));
            DockPanel.SetDock(item.Children[0], Dock.Right);
            item.Children.Add(LabelOf(label, 14));
            Tips.Children.Add(item);
        }

        var detail =
            LabelOf("Книги остаются на диске. Прогресс чтения и закладки сохраняются автоматически на этом компьютере.",
                13, "Sub");
        detail.TextWrapping = TextWrapping.Wrap;
        detail.Margin = new Thickness(0, 13, 0, 0);
        Tips.Children.Add(detail);
        Dialog("Управление", "", tips: true);
    }

    async void Open_Click(object sender, RoutedEventArgs e) {
        var o = new OpenFileDialog {
            Title = "Открыть книгу",
            Filter = "Все книги|*.pdf;*.djvu;*.djv;*.epub|PDF|*.pdf|DjVu|*.djvu;*.djv|EPUB|*.epub",
            CheckFileExists = true
        };
        if (o.ShowDialog(this) == true) await OpenBook(o.FileName);
    }

    void DragFile(object sender, DragEventArgs e) {
        e.Effects = !VisibleNow(Overlay) && e.Data.GetData(DataFormats.FileDrop) is string[] files &&
                    files.Any(Book.Supports)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    async void DropFile(object sender, DragEventArgs e) {
        if (!VisibleNow(Overlay) && e.Data.GetData(DataFormats.FileDrop) is string[] files &&
            files.FirstOrDefault(Book.Supports) is string path)
            await OpenBook(path);
    }

    void CancelOpen_Click(object sender, RoutedEventArgs e) {
        loading?.Cancel();
        loading = null;
        Hide(Busy);
    }

    async Task OpenBook(string path, int? page = null) {
        loading?.Cancel();
        if (!File.Exists(path)) {
            Hide(Busy);
            Dialog("Книга не найдена",
                "Если файл перемещён или переименован, откройте его по новому пути. Закладки и последняя страница сохранятся.",
                "Выбрать файл", () => Open_Click(this, new RoutedEventArgs()));
            return;
        }

        if (doc != null && string.Equals(doc.FileName, path, StringComparison.OrdinalIgnoreCase)) {
            Hide(Busy);
            if (page != null) await Go(page.Value);
            return;
        }

        using var session = new CancellationTokenSource();
        loading = session;
        var token = session.Token;
        Show(Busy);
        try {
            Book book = await Task.Run(() => Book.Open(path, token));
            if (closed || token.IsCancellationRequested) {
                book.Dispose();
                return;
            }

            ReleaseBook();
            doc = book;
            entry = db.Visit(book, page);
            Save();
            Hide(Home);
            Hide(HomeTop);
            Hide(Pane);
            Show(Reader);
            Show(ReaderTop);
            Show(AddMark);
            Show(OpenSmall);
            Hide(Busy);
            Hide(Notice);
            Focus();
            Title = entry.Name + " — Литера";
            BookTitle.Text = entry.Name;
            BookTitle.ToolTip = entry.FileName;
            panePins = book.Chapters.Count == 0;
            UpdateBar();
            Reader.UpdateLayout();
            await DrawPage(true);
            if (doc == book && entry != null && !File.Exists(entry.ThumbPath))
                _ = MakeCover(book, entry);
        }
        catch (OperationCanceledException) {
        }
        catch (Exception ex) {
            if (!closed && !token.IsCancellationRequested)
                Dialog("Не удалось открыть книгу",
                    ex is InvalidDataException && ex.Message.Any(c => c >= 'А' && c <= 'я')
                        ? ex.Message
                        :
                        ex is IOException or UnauthorizedAccessException
                            ?
                            "Проверьте, что файл доступен для чтения и не заблокирован другой программой."
                            :
                            "Проверьте формат и целостность файла. Книги с защитой DRM и составные DjVu из нескольких файлов не поддерживаются.");
        }
        finally {
            if (loading == session) {
                loading = null;
                Hide(Busy);
            }
        }
    }

    async Task MakeCover(Book book, Entry rec) {
        await engine.WaitAsync();
        try {
            if (doc == book) await Task.Run(() => rec.SaveCover(book.Render(1, 275)));
        }
        catch (Exception) {
        }
        finally {
            engine.Release();
        }
    }

    void ReleaseBook() {
        prefetch?.Cancel();
        prefetch = null;
        resizeTimer.Stop();
        renderToken?.Cancel();
        renderToken = null;
        drawnPage = 0;
        var old = doc;
        doc = null;
        entry = null;
        PaperImage.Source = null;
        if (old != null) _ = DisposeLater(old);
    }

    async Task DisposeLater(Book old) {
        await engine.WaitAsync();
        try {
            old.Dispose();
        }
        finally {
            engine.Release();
        }
    }

    void GoHome(bool pins) {
        if (full) ChangeFull();
        ReleaseBook();
        db.Resume = null;
        Save();
        Title = "Литера";
        homePins = pins;
        PanelRows.Children.Clear();
        Hide(Reader);
        Hide(ReaderTop);
        Hide(AddMark);
        Hide(OpenSmall);
        Hide(Notice);
        Show(Home);
        Show(HomeTop);
        Query.Clear();
        RefreshShelf();
        HomeScroll.ScrollToTop();
        Focus();
    }

    void Library_Click(object sender, RoutedEventArgs e) => GoHome(false);
    void Bookmarks_Click(object sender, RoutedEventArgs e) => GoHome(true);
    void MinBtn_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    void MaxBtn_Click(object sender, RoutedEventArgs e) {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    void ExitBtn_Click(object sender, RoutedEventArgs e) => Close();

    void WindowChanged(object? sender, EventArgs e) {
        if (Root == null) return;
        bool max = WindowState == WindowState.Maximized;
        ((TextBlock)MaxBtn.Content).Text = max ? "\uE923" : "\uE922";
        MaxBtn.ToolTip = max ? "Восстановить" : "Развернуть";
        var border = SystemParameters.WindowResizeBorderThickness;
        Root.Margin = max && !full
            ? new Thickness(border.Left + 4, border.Top + 4, border.Right + 4, border.Bottom + 4)
            : new Thickness(0);
    }

    void WindowClosing(object? sender, CancelEventArgs e) {
        closed = true;
        loading?.Cancel();
        saveDelay.Stop();
        if (WindowState == WindowState.Normal && !full) {
            db.Width = ActualWidth;
            db.Height = ActualHeight;
        }

        if (WindowState != WindowState.Minimized)
            db.Maximized = (full ? oldState : WindowState) == WindowState.Maximized;
        if (!db.Save())
            MessageBox.Show(this, "Данные чтения не удалось записать на диск.", "Литера", MessageBoxButton.OK,
                MessageBoxImage.Warning);
        ReleaseBook();
    }
}
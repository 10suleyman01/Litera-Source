using System.Windows.Shell;

namespace Litera;

public partial class MainWindow {
    CancellationTokenSource? renderToken;

    CancellationTokenSource? prefetch;

    // Leave the decoder idle while the user is changing pages quickly.
    async Task WarmNext(Book book, int n, int size) {
        if (n >= book.Count || size > 2750 ||
            Path.GetExtension(book.FileName).ToLowerInvariant() is not (".djvu" or ".djv")) return;
        using var request = new CancellationTokenSource();
        prefetch = request;
        var token = request.Token;
        try {
            await Task.Delay(480, token);
            await engine.WaitAsync(token);
            try {
                if (doc == book && entry?.Page == n) await Task.Run(() => book.Render(n + 1, size, token), token);
            }
            finally {
                engine.Release();
            }
        }
        catch (Exception) {
            /* A background preview never blocks reading. */
        }
        finally {
            if (prefetch == request) prefetch = null;
        }
    }

    bool positioning;
    int drawnPage, seekPage;
    long wheelAt;
    double zoomBase = 1;
    readonly DispatcherTimer resizeTimer = new() { Interval = TimeSpan.FromMilliseconds(225) };
    WindowChrome? normalChrome;

    void UpdateBar() {
        if (entry == null) return;
        Number.Text = entry.Page.ToString();
        Total.Text = "из " + entry.Count;
        Prev.IsEnabled = entry.Page > 1;
        Next.IsEnabled = entry.Page < entry.Count;
        Active(Fit, !entry.FitWidth && entry.Zoom == 1);
        Active(Wide, entry.FitWidth);
        ZoomText.Content = $"{Math.Round(entry.Zoom * 100)}%";
        Plus.IsEnabled = entry.Zoom < 5;
        Minus.IsEnabled = entry.Zoom > .5;
        bool marked = entry.Marks.Any(x => x.Page == entry.Page);
        Active(AddMark, marked);
        ((System.Windows.Shapes.Path)AddMark.Content).Fill = marked ? Paint("Accent") : Brushes.Transparent;
        AddMark.ToolTip = marked ? "Снять закладку (Ctrl+D)" : "Поставить закладку (Ctrl+D)";
        System.Windows.Automation.AutomationProperties.SetName(AddMark, (string)AddMark.ToolTip);
        UpdateTrack();
    }

    void UpdateTrack() {
        if (entry == null || Track == null) return;
        double fraction = entry.Count == 1 ? 1 : (entry.Page - 1d) / (entry.Count - 1);
        double x = fraction * Math.Max(0, Track.ActualWidth - 13);
        Thumb.Margin = new Thickness(x, 0, 0, 0);
        Progress.Width = x + 6;
    }

    void PreviewSeek(object sender, MouseEventArgs e) {
        if (!Track.IsMouseCaptured || entry == null) return;
        double t = Math.Clamp((e.GetPosition(Track).X - 6.5) / Math.Max(1, Track.ActualWidth - 13), 0, 1);
        seekPage = (int)Math.Round(1 + t * (entry.Count - 1));
        SeekNumber.Text = "Стр. " + seekPage;
        SeekLabel.Margin = new Thickness(Math.Max(-15, t * Track.ActualWidth - 30), -28, 0, 0);
        Show(SeekLabel);
        Thumb.Margin = new Thickness(Math.Max(0, t * (Track.ActualWidth - 13)), 0, 0, 0);
        Progress.Width = Thumb.Margin.Left + 6;
    }

    void Seek(object sender, MouseButtonEventArgs e) {
        Track.CaptureMouse();
        PreviewSeek(sender, e);
        e.Handled = true;
    }

    async void EndSeek(object sender, MouseButtonEventArgs e) {
        if (!Track.IsMouseCaptured) return;
        PreviewSeek(sender, e);
        Track.ReleaseMouseCapture();
        Hide(SeekLabel);
        await Go(seekPage);
    }

    async Task Go(int page, bool end = false) {
        if (entry == null) return;
        if (page < 1 || page > entry.Count) {
            Number.Text = entry.Page.ToString();
            Say($"Введите номер от 1 до {entry.Count}.");
            return;
        }

        Hide(Notice);
        entry.Page = page;
        entry.Offset = end ? 1 : 0;
        UpdateBar();
        Save();
        if (VisibleNow(Pane)) RefreshPane();
        await DrawPage(true);
    }

    void Turn(int by, bool bottom = false) {
        if (entry == null) return;
        var n = entry.Page + by;
        if (n >= 1 && n <= entry.Count) _ = Go(n, bottom);
    }

    void Prev_Click(object sender, RoutedEventArgs e) => Turn(-1);
    void Next_Click(object sender, RoutedEventArgs e) => Turn(1);
    void SelectNumber(object sender, KeyboardFocusChangedEventArgs e) => Number.SelectAll();

    void FocusNumber(object sender, MouseButtonEventArgs e) {
        if (!Number.IsKeyboardFocusWithin) {
            e.Handled = true;
            Number.Focus();
            Number.SelectAll();
        }
    }

    void ResetNumber(object sender, KeyboardFocusChangedEventArgs e) {
        if (entry != null) Number.Text = entry.Page.ToString();
    }

    static BitmapSource Night(BitmapSource source) {
        var bgr = new FormatConvertedBitmap(source, PixelFormats.Bgr32, null, 0);
        var w = bgr.PixelWidth;
        var h = bgr.PixelHeight;
        var data = new byte[w * h * 4];
        bgr.CopyPixels(data, w * 4, 0);
        for (int i = 0; i < data.Length; i += 4) {
            int b = data[i], g = data[i + 1], r = data[i + 2];
            int hi = Math.Max(r, Math.Max(g, b)), lo = Math.Min(r, Math.Min(g, b));
            int delta = 255 - hi - lo;
            data[i] = (byte)(31 + (b + delta) * 183 / 255);
            data[i + 1] = (byte)(32 + (g + delta) * 197 / 255);
            data[i + 2] = (byte)(27 + (r + delta) * 206 / 255);
        }

        var result = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, data, w * 4);
        result.Freeze();
        return result;
    }

    async Task DrawPage(bool reposition) {
        if (entry == null || doc == null || closed) return;
        resizeTimer.Stop();
        prefetch?.Cancel();
        renderToken?.Cancel();
        using var request = new CancellationTokenSource();
        renderToken = request;
        var token = request.Token;
        int n = entry.Page;
        bool night = db.Dark;
        var book = doc;
        if (drawnPage != n || PaperImage.Source == null) {
            positioning = true;
            Hide(Sheet);
            RenderMessage.Text = "Загрузка страницы…";
            Show(RenderMessage);
        }

        double dpi = VisualTreeHelper.GetDpi(Stage).DpiScaleX;
        int size = (int)Math.Clamp(
            Math.Ceiling(
                Math.Max(1250, Math.Max(Stage.ActualWidth, Stage.ActualHeight) * dpi * 1.35 * entry.Zoom) / 250) * 250,
            1250, 4250);
        try {
            await engine.WaitAsync(token);
            BitmapSource picture;
            try {
                picture = await Task.Run(() => {
                    var src = book.Render(n, size, token);
                    token.ThrowIfCancellationRequested();
                    return night ? Night(src) : src;
                }, token);
            }
            finally {
                engine.Release();
            }

            if (token.IsCancellationRequested || closed) return;
            var expected = entry.Offset;
            positioning = true;
            PaperImage.Source = picture;
            drawnPage = n;
            Show(Sheet);
            Hide(RenderMessage);
            LayoutSheet();
            View.UpdateLayout();
            if (reposition) View.ScrollToHorizontalOffset(View.ScrollableWidth / 2);
            View.ScrollToVerticalOffset(expected * View.ScrollableHeight);
            View.UpdateLayout();
            if (reposition && View.ScrollableHeight < 1 && entry != null) entry.Offset = 0;
            _ = WarmNext(book, n, size);
        }
        catch (OperationCanceledException) {
        }
        catch (Exception) {
            if (!token.IsCancellationRequested && !closed) {
                Hide(Sheet);
                Show(RenderMessage);
                RenderMessage.Text = $"Не удалось показать страницу {n}.\nПопробуйте перейти на другую страницу.";
            }
        }
        finally {
            if (renderToken == request) {
                renderToken = null;
                positioning = false;
            }
        }
    }

    void LayoutSheet() {
        if (entry == null || PaperImage.Source is not BitmapSource picture || Stage.ActualHeight < 10) return;
        double ratio = picture.PixelWidth / (double)picture.PixelHeight;
        double fit = Math.Max(1, Math.Min(Stage.ActualWidth - 44, (Stage.ActualHeight - 36) * ratio));
        double wide = Math.Max(1, Stage.ActualWidth - 45 - SystemParameters.VerticalScrollBarWidth);
        zoomBase = Math.Clamp(wide / fit, .5, 5);
        if (entry.FitWidth) entry.Zoom = zoomBase;
        Sheet.Width = fit * entry.Zoom;
        Sheet.Height = Sheet.Width / ratio;
        UpdateBar();
    }

    void StageResized(object sender, SizeChangedEventArgs e) {
        if (entry == null || Stage.ActualWidth <= 1 || Stage.ActualHeight <= 1) return;
        if (PaperImage.Source != null && drawnPage == entry.Page) {
            positioning = true;
            LayoutSheet();
            resizeTimer.Stop();
            resizeTimer.Tick -= ResizeDone;
            resizeTimer.Tick += ResizeDone;
            resizeTimer.Start();
        }
    }

    void ResizeDone(object? sender, EventArgs e) {
        resizeTimer.Stop();
        _ = DrawPage(true);
    }

    void ViewScrolled(object sender, ScrollChangedEventArgs e) {
        if (entry == null || positioning || drawnPage != entry.Page || e.VerticalChange == 0 ||
            e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0) return;
        entry.Offset = View.ScrollableHeight <= 0 ? 0 : Math.Clamp(View.VerticalOffset / View.ScrollableHeight, 0, 1);
        Later();
    }

    void Zoom(double level, bool wide = false) {
        if (entry == null) return;
        entry.FitWidth = wide;
        entry.Zoom = Math.Clamp(Math.Round(level, 2), .5, 5);
        positioning = true;
        LayoutSheet();
        Later();
        _ = DrawPage(true);
    }

    void ZoomStep(int dir) {
        if (entry == null) return;
        double[] levels = { .5, .65, .8, .9, 1, 1.15, 1.3, 1.5, 1.75, 2, 2.25, 2.5, 3, 3.5, 4, 4.5, 5 };
        Zoom(dir > 0
            ? levels.FirstOrDefault(v => v > entry.Zoom + .01, 5)
            : levels.LastOrDefault(v => v < entry.Zoom - .01, .5));
    }

    void Plus_Click(object sender, RoutedEventArgs e) => ZoomStep(1);
    void Minus_Click(object sender, RoutedEventArgs e) => ZoomStep(-1);
    void Fit_Click(object sender, RoutedEventArgs e) => Zoom(1);
    void Wide_Click(object sender, RoutedEventArgs e) => Zoom(zoomBase, true);

    void Step(int dir, double pixels, bool wheel = false) {
        double remaining = dir > 0 ? View.ScrollableHeight - View.VerticalOffset : View.VerticalOffset;
        if (remaining > 1) {
            View.ScrollToVerticalOffset(View.VerticalOffset + dir * pixels);
            wheelAt = Environment.TickCount64;
        }
        else if (!wheel || Environment.TickCount64 - wheelAt >= 215) {
            wheelAt = Environment.TickCount64;
            Turn(dir, dir < 0);
        }
    }

    void Wheel(object sender, MouseWheelEventArgs e) {
        if (entry == null || e.Delta == 0) return;
        e.Handled = true;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) ZoomStep(Math.Sign(e.Delta));
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            View.ScrollToHorizontalOffset(View.HorizontalOffset - e.Delta);
        else Step(-Math.Sign(e.Delta), Math.Abs(e.Delta) * .88, true);
    }

    void StageClicked(object sender, MouseButtonEventArgs e) {
        Stage.Focus();
        if (e.ClickCount == 2) {
            if (full) ChangeFull();
            else if (entry != null) Zoom(1, !entry.FitWidth);
        }
    }

    void ChangeFull() {
        if (doc == null) return;
        full = !full;
        if (full) {
            oldState = WindowState;
            normalChrome = WindowChrome.GetWindowChrome(this);
            WindowState = WindowState.Normal;
            WindowChrome.SetWindowChrome(this, null);
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
            Hide(Header);
            Hide(Controls);
            Hide(Pane);
            Say("Чтобы выйти, нажмите Esc или F11", 3.3);
        }
        else {
            WindowState = WindowState.Normal;
            ResizeMode = ResizeMode.CanResize;
            WindowStyle = WindowStyle.SingleBorderWindow;
            WindowChrome.SetWindowChrome(this, normalChrome);
            WindowState = oldState;
            Show(Header);
            Show(Controls);
            Hide(Notice);
        }

        WindowChanged(this, EventArgs.Empty);
        Focus();
    }

    void Full_Click(object sender, RoutedEventArgs e) => ChangeFull();

    void KeyPressed(object sender, KeyEventArgs e) {
        if (VisibleNow(Overlay)) {
            if (e.Key == Key.Escape) {
                CloseDialog_Click(this, e);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && Keyboard.FocusedElement is not Button) {
                Confirm_Click(this, e);
                e.Handled = true;
            }

            return;
        }

        if (VisibleNow(Busy)) {
            if (e.Key == Key.Escape) CancelOpen_Click(this, e);
            e.Handled = true;
            return;
        }

        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (e.Key == Key.O && ctrl) {
            Open_Click(this, e);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F1) {
            Help_Click(this, e);
            e.Handled = true;
            return;
        }

        if (entry == null) {
            if (e.Key == Key.Escape) {
                if (Query.Text.Length > 0) Query.Clear();
                else if (homePins) GoHome(false);
                e.Handled = true;
            }

            if (ctrl && e.Key == Key.F && VisibleNow(LibraryView)) {
                Query.Focus();
                Query.SelectAll();
                e.Handled = true;
            }

            return;
        }

        if (ctrl && e.Key == Key.G) {
            if (full) ChangeFull();
            Number.Focus();
            Number.SelectAll();
            e.Handled = true;
            return;
        }

        if (Number.IsKeyboardFocusWithin) {
            if (e.Key == Key.Enter) {
                bool valid = int.TryParse(Number.Text, out int n);
                Stage.Focus();
                _ = Go(valid ? n : 0);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape) {
                Stage.Focus();
                e.Handled = true;
            }

            return;
        }

        if (ctrl) {
            switch (e.Key) {
                case Key.D: AddMark_Click(this, e); break;
                case Key.B: ShowPane_Click(this, e); break;
                case Key.D0:
                case Key.NumPad0: Zoom(1); break;
                case Key.D1:
                case Key.NumPad1: Zoom(1, true); break;
                case Key.Add:
                case Key.OemPlus: ZoomStep(1); break;
                case Key.Subtract:
                case Key.OemMinus: ZoomStep(-1); break;
                default: return;
            }
        }
        else {
            switch (e.Key) {
                case Key.Right:
                case Key.PageDown: Turn(1); break;
                case Key.Left:
                case Key.PageUp: Turn(-1); break;
                case Key.Up: Step(-1, 75); break;
                case Key.Down: Step(1, 75); break;
                case Key.Space:
                    Step(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1, View.ViewportHeight * .88); break;
                case Key.Home: _ = Go(1); break;
                case Key.End: _ = Go(entry.Count); break;
                case Key.Escape:
                    if (full) ChangeFull();
                    else if (VisibleNow(Pane)) ShowPane_Click(this, e);
                    else GoHome(false);
                    break;
                case Key.F11: ChangeFull(); break;
                default: return;
            }
        }

        e.Handled = true;
    }
}
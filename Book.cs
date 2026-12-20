global using System.IO;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MuPDFCore;
using OfficeIMO.DjVu;
using Format = System.Windows.Media.PixelFormats;

namespace Litera;

public record Chapter(string Name, int Page, int Level);

public record Frame(int Index, int Size, BitmapSource Image);

public sealed class Book : IDisposable {
    MuPDFContext? context;
    MuPDFDocument? mupdf;
    DjVuDocument? djvu;
    public string Id { get; private set; } = "";
    public string FileName { get; private set; } = "";
    public int Count { get; private set; }
    public List<Chapter> Chapters { get; } = new();
    readonly LinkedList<Frame> cache = new();
    int renders;

    public static bool Supports(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".djv" or ".djvu" or ".pdf" or ".epub";

    public static Book Open(string path, CancellationToken token = default) {
        if (!Supports(path)) throw new InvalidDataException("Выберите книгу в формате PDF, DjVu или EPUB.");
        var file = new Book { FileName = Path.GetFullPath(path) };
        try {
            using (var stream = File.OpenRead(path)) {
                if (stream.Length == 0) throw new InvalidDataException("Этот файл пуст.");
                // An identity independent of the file name without reading a large scan in full.
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                hash.AppendData(BitConverter.GetBytes(stream.Length));
                var block = new byte[Math.Min(65536, stream.Length)];
                foreach (long at in new long[] { 0, (stream.Length - block.Length) / 2, stream.Length - block.Length }
                             .Distinct()) {
                    stream.Position = at;
                    stream.ReadExactly(block);
                    hash.AppendData(block);
                }

                file.Id = Convert.ToHexString(hash.GetHashAndReset());
            }

            token.ThrowIfCancellationRequested();
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext is ".djvu" or ".djv") {
                file.djvu = DjVuDocument.Load(path, new DjVuLoadOptions { MaxSourceBytes = 1024 * 1024 * 1024 }, token);
                file.Count = file.djvu.Pages.Count;
            }
            else {
                file.context = new MuPDFContext(128u * 1024 * 1024);
                file.mupdf = new MuPDFDocument(file.context, file.FileName);
                if (file.mupdf.EncryptionState == EncryptionState.Encrypted)
                    throw new InvalidDataException("Книга защищена паролем. Откройте копию без защиты.");
                if (ext == ".epub") file.mupdf.Layout(450, 600, 15);
                file.Count = file.mupdf.Pages.Count;
            }

            if (file.Count < 1) throw new InvalidDataException("В книге не найдено ни одной страницы.");
            token.ThrowIfCancellationRequested();
            try {
                if (file.mupdf != null) file.Collect(file.mupdf.Outline, 0);
                if (file.djvu != null) file.Collect(file.djvu.Bookmarks, 0);
            }
            catch (Exception) {
                /* A missing or malformed outline is optional. */
            }

            return file;
        }
        catch {
            file.Dispose();
            throw;
        }
    }

    void Collect(IEnumerable<MuPDFOutlineItem>? items, int level) {
        if (items == null || level > 12) return;
        foreach (var c in items) {
            if (Chapters.Count >= 6000) break;
            if (c.PageNumber >= 0 && c.PageNumber < Count && !string.IsNullOrWhiteSpace(c.Title))
                Chapters.Add(new(c.Title.Trim(), c.PageNumber + 1, level));
            Collect(c.Children, level + 1);
        }
    }

    void Collect(IEnumerable<DjVuBookmark>? items, int level) {
        if (items == null || level > 12) return;
        foreach (var c in items) {
            if (Chapters.Count >= 6000) break;
            if (c.PageNumber is int n && n >= 1 && n <= Count && !string.IsNullOrWhiteSpace(c.Title))
                Chapters.Add(new(c.Title.Trim(), n, level));
            Collect(c.Children, level + 1);
        }
    }

    // One worker per document calls these methods serially. Only frozen images cross to the UI.
    public BitmapSource Render(int page, int size, CancellationToken cancel = default) {
        cancel.ThrowIfCancellationRequested();
        int i = page - 1;
        if (i < 0 || i >= Count) throw new ArgumentOutOfRangeException(nameof(page));
        size = Math.Clamp(size, 128, 4300);
        var hit = cache.FirstOrDefault(x => x.Index == i && x.Size >= size && x.Size <= size * 2);
        if (hit != null) {
            cache.Remove(hit);
            cache.AddFirst(hit);
            return hit.Image;
        }

        BitmapSource bitmap;
        if (mupdf != null) {
            var bounds = mupdf.Pages[i].Bounds;
            if (!(bounds.Width > 0 && bounds.Height > 0))
                throw new InvalidDataException("Некорректный размер страницы.");
            double zoom = size / (double)Math.Max(bounds.Width, bounds.Height);
            var pixel = bounds.Round(zoom);
            var bytes = mupdf.Render(i, zoom, MuPDFCore.PixelFormats.RGB, true);
            if (pixel.Width < 1 || pixel.Height < 1 || bytes.Length != 3L * pixel.Width * pixel.Height)
                throw new InvalidDataException("Не удалось определить размер изображения.");
            bitmap = BitmapSource.Create(pixel.Width, pixel.Height, 96, 96, Format.Rgb24, null, bytes, pixel.Width * 3);
            if (++renders % 12 == 0) mupdf.ClearCache();
        }
        else {
            var p = djvu!.Pages[i];
            int dpi = Math.Clamp((int)Math.Round(p.Dpi * (double)size / Math.Max(p.DisplayWidth, p.DisplayHeight)), 1,
                p.Dpi);
            var r = p.Render(new DjVuRenderOptions { Dpi = dpi }, cancel).Image;
            var bytes = r.GetPixels();
            for (int j = 0; j < bytes.Length; j += 4) (bytes[j], bytes[j + 2]) = (bytes[j + 2], bytes[j]);
            bitmap = BitmapSource.Create(r.Width, r.Height, 96, 96, Format.Bgra32, null, bytes, r.Width * 4);
        }

        bitmap.Freeze();
        if (size >= 1000) {
            cache.AddFirst(new Frame(i, size, bitmap));
            while (cache.Count > 4 || (cache.Count > 1 &&
                                       cache.Sum(f => (long)f.Image.PixelWidth * f.Image.PixelHeight) > 22_000_000))
                cache.RemoveLast();
        }

        return bitmap;
    }

    public void Dispose() {
        cache.Clear();
        djvu = null;
        mupdf?.Dispose();
        mupdf = null;
        context?.Dispose();
        context = null;
    }
}
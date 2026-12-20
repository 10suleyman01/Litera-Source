using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media.Imaging;

namespace Litera;

public class Mark {
    public int Page { get; set; }
    public string Label { get; set; } = "";
    public DateTime Made { get; set; } = DateTime.Now;
    [JsonIgnore] public string Title => string.IsNullOrWhiteSpace(Label) ? $"Страница {Page}" : Label;
}

public class Entry {
    public string Id { get; set; } = "";
    public string FileName { get; set; } = "";
    public int Page { get; set; } = 1;
    public int Count { get; set; } = 1;
    public double Offset { get; set; }
    public double Zoom { get; set; } = 1;
    public bool FitWidth { get; set; }
    public DateTime Opened { get; set; } = DateTime.Now;
    public List<Mark> Marks { get; set; } = new();
    [JsonIgnore] public string Name => Path.GetFileNameWithoutExtension(FileName);

    [JsonIgnore]
    public string Type =>
        Path.GetExtension(FileName).ToLowerInvariant() switch { ".pdf" => "PDF", ".epub" => "EPUB", _ => "DjVu" };

    [JsonIgnore] public string Position => $"Стр. {Page} из {Count}";
    [JsonIgnore] public double Percent => Math.Clamp(100d * Page / Math.Max(1, Count), 0, 100);
    [JsonIgnore] public string Percentage => $"{Math.Round(Percent)}%";
    [JsonIgnore] public string Details => $"{Type}    ·    {Position}";

    [JsonIgnore]
    public string LastRead => Opened.Date == DateTime.Today ? "Сегодня" :
        Opened.Date == DateTime.Today.AddDays(-1) ? "Вчера" : Opened.ToString("dd MMM yyyy");

    [JsonIgnore] public string ThumbPath => Path.Combine(Shelf.Root, "Covers", Id + ".jpg");

    [JsonIgnore]
    public BitmapImage? Cover {
        get {
            try {
                if (!File.Exists(ThumbPath)) return null;
                using var stream = File.OpenRead(ThumbPath);
                var img = new BitmapImage();
                img.BeginInit();
                img.CacheOption = BitmapCacheOption.OnLoad;
                img.StreamSource = stream;
                img.EndInit();
                img.Freeze();
                return img;
            }
            catch {
                return null;
            }
        }
    }

    public void SaveCover(BitmapSource image) {
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(ThumbPath)!);
            var scaled = new System.Windows.Media.Imaging.TransformedBitmap(image,
                new System.Windows.Media.ScaleTransform(
                    240.0 / Math.Max(image.PixelWidth, image.PixelHeight),
                    240.0 / Math.Max(image.PixelWidth, image.PixelHeight)));
            var enc = new JpegBitmapEncoder { QualityLevel = 87 };
            enc.Frames.Add(BitmapFrame.Create(scaled));
            using var stream = File.Create(ThumbPath);
            enc.Save(stream);
        }
        catch {
           
        }
    }
}

public class Shelf {
    public static string Root { get; internal set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LiteraReader");

    static string FilePath => Path.Combine(Root, "library.json");
    public List<Entry> Books { get; set; } = new();
    public string? Resume { get; set; }
    public bool Dark { get; set; }
    public bool Maximized { get; set; }
    public double Width { get; set; } = 1120;
    public double Height { get; set; } = 780;
    [JsonIgnore] public bool Recovered { get; set; }

    public Entry Visit(Book book, int? page = null) {
        var entry = Books.Find(x => x.Id == book.Id) ?? new Entry { Id = book.Id };
        Books.Remove(entry);
        entry.FileName = book.FileName;
        entry.Count = book.Count;
        entry.Page = Math.Clamp(page ?? entry.Page, 1, book.Count);
        if (page != null) entry.Offset = 0;
        entry.Opened = DateTime.Now;
        Books.Insert(0, entry);
        Resume = book.Id;
        return entry;
    }

    public static Shelf Load() {
        bool recovered = false;
        foreach (var name in new[] { FilePath, FilePath + ".bak" }) {
            if (!File.Exists(name)) continue;
            try {
                var db = JsonSerializer.Deserialize<Shelf>(File.ReadAllText(name)) ?? throw new InvalidDataException();
                db.Books.RemoveAll(b =>
                    b == null || b.Id?.Length != 64 || !b.Id.All(Uri.IsHexDigit) ||
                    string.IsNullOrWhiteSpace(b.FileName) || b.Count <= 0);
                foreach (var e in db.Books) {
                    e.Zoom = Math.Clamp(e.Zoom, .5, 5);
                    e.Page = Math.Clamp(e.Page, 1, e.Count);
                    e.Marks ??= new();
                    e.Marks.RemoveAll(m => m == null || m.Page < 1 || m.Page > e.Count);
                }

                db.Recovered = recovered;
                return db;
            }
            catch {
                recovered = true;
            }
        }

        return new Shelf { Recovered = recovered };
    }

    public bool Save() {
        var tmp = FilePath + ".tmp";
        try {
            Directory.CreateDirectory(Root);
            using (var output = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None)) {
                JsonSerializer.Serialize(output, this);
                output.Flush(true);
            }

            if (File.Exists(FilePath)) File.Replace(tmp, FilePath, Recovered ? null : FilePath + ".bak");
            else File.Move(tmp, FilePath);
            Recovered = false;
            return true;
        }
        catch (IOException) {
            return false;
        }
        catch (UnauthorizedAccessException) {
            return false;
        }
    }
}
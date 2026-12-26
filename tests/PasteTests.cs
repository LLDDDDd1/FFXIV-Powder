using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using PowderGif;

static class PasteTests
{
    public static void Run(string root, string gif)
    {
        var gallery = new Gallery(Path.Combine(root, "gallery"), []);
        var data = new DataObject();
        using var image = new Bitmap(16, 16);
        image.SetPixel(3, 4, Color.FromArgb(73, 240, 100, 0));
        using var png = new MemoryStream();
        image.Save(png, ImageFormat.Png);
        data.SetData("PNG", false, png);
        using var other = new Bitmap(1, 1);
        data.SetImage(other);
        var stored = ClipboardImage.Import(data, gallery);
        string FileOf(Stored value) => gallery.Source(value.Hash, value.Extension);
        using (var copy = new Bitmap(FileOf(stored)))
            Check(copy.Width == 16 && copy.GetPixel(3, 4).A == 73, "PNG alpha and format priority");
        var raw = new DataObject();
        raw.SetImage(new Bitmap(image));
        using (var copy = new Bitmap(FileOf(ClipboardImage.Import(raw, gallery))))
            Check(copy.Width == 16 && copy.Height == 16, "screenshot");
        var files = new DataObject();
        files.SetFileDropList(new() { "ignore.txt", gif });
        var file = ClipboardImage.Import(files, gallery);
        var encoded = new DataObject();
        encoded.SetData("image/gif", false, new MemoryStream(File.ReadAllBytes(gif)));
        Check(file == ClipboardImage.Import(encoded, gallery), "file drop and encoded GIF deduplicate");
        using (var frames = Frames.Open(FileOf(file)))
            Check(frames.Delays.Length == 126, "animated GIF preserved");
        var empty = new DataObject();
        empty.SetText("not an image");
        Reject(empty);
        var broken = new DataObject();
        broken.SetData("PNG", false, new MemoryStream(new byte[30]));
        Reject(broken);
        Check(!Directory.EnumerateFiles(root, "*.tmp", SearchOption.AllDirectories).Any(), "no temp files");
        void Reject(DataObject input)
        {
            try { ClipboardImage.Import(input, gallery); throw new Exception("Invalid image accepted"); }
            catch (InvalidDataException) { }
        }
    }

    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
        Console.WriteLine(message);
    }
}

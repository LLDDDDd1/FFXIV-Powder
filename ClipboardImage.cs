using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
namespace PowderGif;

static class ClipboardImage
{
    // Win32 clipboard access requires an STA. Never wait for the clipboard on the game thread.
    public static Task<Stored> Read(Gallery gallery, CancellationToken token)
    {
        var result = new TaskCompletionSource<Stored>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                token.ThrowIfCancellationRequested();
                var data = Clipboard.GetDataObject() as ITypedDataObject;
                if (data == null) throw Empty();
                result.TrySetResult(Import(data, gallery));
            }
            catch (OperationCanceledException) { result.TrySetCanceled(token); }
            catch (Exception e) { result.TrySetException(e); }
        }) { IsBackground = true, Name = "Powder clipboard" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task;
    }

    static InvalidDataException Empty() => new(L.T("剪切板中没有图片。请先复制图片或图片文件。", "Copy an image or image file first."));

    public static Stored Import(ITypedDataObject data, Gallery gallery)
    {
        // Explorer file copies keep the original animation and timing.
        if (data.TryGetData<string[]>(DataFormats.FileDrop, false, out var files))
        {
            var file = files.FirstOrDefault(f => File.Exists(f) && Path.GetExtension(f).ToLowerInvariant() is
                ".gif" or ".apng" or ".png" or ".jpg" or ".jpeg" or ".jfif");
            if (file != null) return gallery.Import(file);
        }

        // Stage outside gallery/ so Gallery.Hash hashes the contents, not the temporary name.
        var root = Directory.CreateDirectory(Path.GetDirectoryName(gallery.Folder)!);
        var tmp = Path.Combine(root.FullName, $"paste-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                Write(data, output);
            return gallery.Import(tmp);
        }
        finally { File.Delete(tmp); }
    }

    static void Write(ITypedDataObject data, Stream output)
    {
        // Prefer encoded data over a flattened Windows bitmap to preserve transparency.
        foreach (var format in new[] { "image/gif", "GIF", "image/apng", "PNG", "image/png", "image/jpeg" })
        {
            if (!data.TryGetData<MemoryStream>(format, false, out var stream)) continue;
            using (stream)
            {
                if (stream.Length == 0) continue;
                stream.Position = 0;
                stream.CopyTo(output);
                return;
            }
        }
        if (!data.TryGetData<Bitmap>(DataFormats.Bitmap, true, out var bitmap)) throw Empty();
        using (bitmap) bitmap.Save(output, ImageFormat.Png);
    }
}

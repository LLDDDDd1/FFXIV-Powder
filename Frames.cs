using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
namespace PowderGif;

/// 按顺序逐帧解码 GIF、APNG、PNG、JPG，格式看文件内容而不是扩展名。
abstract class Frames : IDisposable
{
    /// 静态图的一轮时长。太短会频繁循环，没有意义。
    public const int StillMs = 10000;
    const int MaxFrames = 8192;

    public int Width { get; protected init; }
    public int Height { get; protected init; }
    /// 每帧毫秒数
    public int[] Delays { get; protected init; } = [];
    /// 图库副本使用的扩展名。图库里 .png 是缩略图，PNG 原图用 .full.png 区分。
    public string Extension { get; protected init; } = "";
    /// 解码下一帧。返回的图像在下次调用前有效。
    public abstract Image Next();
    public abstract void Dispose();

    public static Frames Open(string path)
    {
        Span<byte> head = stackalloc byte[8];
        using (var input = File.OpenRead(path)) input.ReadAtLeast(head, 8, false);
        Frames frames = Apng.Find(path, head) is { } apng ? apng : new Native(path);
        try
        {
            // 静态大图只画一次，放宽到一亿像素，手机照片也能用
            long limit = frames.Delays.Length == 1 ? 100_000_000 : 40_000_000;
            if (frames.Delays.Length > MaxFrames) throw new InvalidDataException(L.T($"动图超过 {MaxFrames} 帧，请先缩短。", $"Animation exceeds {MaxFrames} frames. Shorten it first."));
            if ((long)frames.Width * frames.Height > limit) throw new InvalidDataException(L.T("图片尺寸过大，请先缩小。", "Image too large. Resize it first."));
            return frames;
        }
        catch { frames.Dispose(); throw; }
    }

    // GDI+ 遇到坏文件会报内存不足或未知错误，换成看得懂的说法
    static Image Decode(Func<Image> open)
    {
        try { return open(); }
        catch (Exception e) when (e is OutOfMemoryException or System.Runtime.InteropServices.ExternalException or ArgumentException)
        {
            throw new InvalidDataException(L.T("文件不是有效的图片，或已损坏。只支持 GIF、APNG、PNG 和 JPG。", "Invalid or damaged image. Use GIF, APNG, PNG or JPG."), e);
        }
    }

    /// 系统解码器能处理的格式
    sealed class Native : Frames
    {
        readonly Image image;
        int next;

        public Native(string path)
        {
            image = Decode(() => Image.FromFile(path));
            var format = image.RawFormat.Guid;
            bool gif = format == ImageFormat.Gif.Guid;
            if (gif) Extension = "gif";
            else if (format == ImageFormat.Png.Guid) Extension = "full.png";
            else if (format == ImageFormat.Jpeg.Guid) Extension = "jpg";
            else { image.Dispose(); throw new InvalidDataException(L.T("只支持 GIF、APNG、PNG 和 JPG。", "Only GIF, APNG, PNG and JPG are supported.")); }

            // 手机照片用 EXIF 记录拍摄方向
            if (!gif && Property(0x0112) is { Length: >= 2 } o)
                image.RotateFlip(BitConverter.ToUInt16(o) switch
                {
                    2 => RotateFlipType.RotateNoneFlipX, 3 => RotateFlipType.Rotate180FlipNone, 4 => RotateFlipType.RotateNoneFlipY,
                    5 => RotateFlipType.Rotate90FlipX, 6 => RotateFlipType.Rotate90FlipNone, 7 => RotateFlipType.Rotate270FlipX,
                    8 => RotateFlipType.Rotate270FlipNone, _ => RotateFlipType.RotateNoneFlipNone,
                });
            (Width, Height) = (image.Width, image.Height);
            int count = gif ? image.GetFrameCount(FrameDimension.Time) : 1;
            var data = gif ? Property(0x5100) : null;
            Delays = new int[count];
            for (int i = 0; i < count; i++)
            {
                int d = data?.Length >= (i + 1) * 4 ? BitConverter.ToInt32(data, 4 * i) : 10;
                Delays[i] = d is > 0 and <= int.MaxValue / 10 ? d * 10 : 100;
            }
            if (count == 1) Delays = [StillMs];
        }

        byte[]? Property(int id) => image.PropertyIdList.Contains(id) ? image.GetPropertyItem(id)?.Value : null;

        public override Image Next()
        {
            if (Delays.Length > 1) image.SelectActiveFrame(FrameDimension.Time, next++); // 逐帧解码，保证叠加帧正确
            return image;
        }

        public override void Dispose() => image.Dispose();
    }

    /// 系统解码器只认 APNG 的默认图。这里把每帧重组成独立 PNG 解码，再按规范合成到画布。
    sealed class Apng : Frames
    {
        record Part(Rectangle Box, byte Dispose, byte Blend, List<(int At, int Length)> Data);

        static readonly byte[] Magic = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        static readonly uint[] Table = Enumerable.Range(0, 256).Select(n =>
        {
            uint c = (uint)n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ c >> 1 : c >> 1;
            return c;
        }).ToArray();

        readonly byte[] file;
        readonly List<Part> parts;
        readonly byte[] header;
        readonly List<(int At, int Length)> shared;
        readonly Bitmap canvas;
        readonly Graphics paint;
        Bitmap? saved;
        int next;

        static int ReadU31(ReadOnlySpan<byte> b, int o)
        {
            uint v = BinaryPrimitives.ReadUInt32BigEndian(b[o..]);
            return v <= int.MaxValue ? (int)v : throw new InvalidDataException(L.T("APNG 尺寸无效。", "Invalid APNG dimensions."));
        }

        // 按规范 acTL 必在首个 IDAT 之前，先流式扫头避免为大静态 PNG 整文件读入内存
        static bool HasAcTL(string path)
        {
            using var stream = File.OpenRead(path);
            stream.Position = 8;
            Span<byte> chunk = stackalloc byte[8];
            while (stream.ReadAtLeast(chunk, 8, false) == 8)
            {
                uint size = BinaryPrimitives.ReadUInt32BigEndian(chunk);
                var type = chunk[4..8];
                if (type.SequenceEqual("acTL"u8)) return true;
                if (type.SequenceEqual("IDAT"u8) || type.SequenceEqual("IEND"u8)) return false;
                long next = stream.Position + (long)size + 4;
                if (next > stream.Length) return false;
                stream.Position = next;
            }
            return false;
        }

        /// 不是 PNG，或 PNG 里没有动画时返回 null
        public static Apng? Find(string path, ReadOnlySpan<byte> head)
        {
            if (!head.SequenceEqual(Magic) || !HasAcTL(path)) return null;
            var file = File.ReadAllBytes(path);
            byte[]? header = null;
            var shared = new List<(int, int)>();
            var parts = new List<Part>();
            var times = new List<double>();
            bool animated = false;
            for (int at = 8; at + 12 <= file.Length;)
            {
                uint size = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));
                if (size > file.Length - at - 12) throw new InvalidDataException(L.T("PNG 文件不完整。", "Incomplete PNG file."));
                int length = (int)size, data = at + 8;
                var body = file.AsSpan(data, length);
                switch (System.Text.Encoding.ASCII.GetString(file, at + 4, 4))
                {
                    case "IHDR" when length == 13: header = body.ToArray(); break;
                    case "acTL": animated = true; break;
                    case "PLTE" or "tRNS": shared.Add((at, length + 12)); break;
                    case "fcTL" when length == 26 && header != null:
                        var box = new Rectangle(ReadU31(body, 12), ReadU31(body, 16), ReadU31(body, 4), ReadU31(body, 8));
                        if (box.Width == 0 || box.Height == 0 || (long)box.X + box.Width > ReadU31(header, 0) || (long)box.Y + box.Height > ReadU31(header, 4))
                            throw new InvalidDataException(L.T("APNG 的帧超出画布。", "APNG frame exceeds the canvas."));
                        int num = BinaryPrimitives.ReadUInt16BigEndian(body[20..]), den = BinaryPrimitives.ReadUInt16BigEndian(body[22..]);
                        times.Add(num == 0 ? 100 : num * 1000d / (den == 0 ? 100 : den));
                        parts.Add(new(box, body[24], body[25], []));
                        break;
                    // 第一个 fcTL 之前的 IDAT 是给不支持动画的软件看的，不属于动画
                    case "IDAT" when parts.Count > 0: parts[^1].Data.Add((data, length)); break;
                    case "fdAT" when length > 4 && parts.Count > 0: parts[^1].Data.Add((data + 4, length - 4)); break;
                }
                at += length + 12;
            }
            if (!animated || parts.Count == 0 || header == null) return null;
            if (parts.Any(p => p.Data.Count == 0)) throw new InvalidDataException(L.T("APNG 有缺失的帧。", "Missing APNG frames."));

            // 毫秒取整的误差不累积
            var delays = new int[parts.Count];
            double total = 0;
            long done = 0;
            for (int i = 0; i < delays.Length; i++)
            {
                total += times[i];
                delays[i] = (int)Math.Max(1, Math.Round(total) - done);
                done += delays[i];
            }
            if (delays.Length == 1) delays = [StillMs];
            return new(file, header, shared, parts, delays);
        }

        Apng(byte[] file, byte[] header, List<(int, int)> shared, List<Part> parts, int[] delays)
        {
            (this.file, this.header, this.shared, this.parts, Delays, Extension) = (file, header, shared, parts, delays, "full.png");
            Width = ReadU31(header, 0);
            Height = ReadU31(header, 4);
            long limit = delays.Length == 1 ? 100_000_000 : 40_000_000;
            if (Width == 0 || Height == 0 || (long)Width * Height > limit) throw new InvalidDataException(L.T("图片尺寸过大，请先缩小。", "Image too large. Resize it first."));
            canvas = new(Width, Height, PixelFormat.Format32bppPArgb);
            paint = Graphics.FromImage(canvas);
            paint.InterpolationMode = InterpolationMode.NearestNeighbor;
            paint.PixelOffsetMode = PixelOffsetMode.Half;
        }

        public override Image Next()
        {
            // 先处理上一帧的收尾，再画这一帧
            if (next > 0)
            {
                var last = parts[next - 1];
                if (last.Dispose == 2 && saved != null) Copy(saved, new(0, 0, last.Box.Width, last.Box.Height), paint, last.Box, CompositingMode.SourceCopy);
                else if (last.Dispose is 1 or 2) // 第一帧要求还原到之前时，之前就是空白
                {
                    paint.CompositingMode = CompositingMode.SourceCopy;
                    paint.FillRectangle(Brushes.Transparent, last.Box);
                }
            }
            saved?.Dispose();
            saved = null;
            var part = parts[next];
            if (part.Dispose == 2 && next > 0)
            {
                saved = new(part.Box.Width, part.Box.Height, PixelFormat.Format32bppPArgb);
                using var keep = Graphics.FromImage(saved);
                keep.InterpolationMode = InterpolationMode.NearestNeighbor;
                keep.PixelOffsetMode = PixelOffsetMode.Half;
                Copy(canvas, part.Box, keep, new(0, 0, part.Box.Width, part.Box.Height), CompositingMode.SourceCopy);
            }
            using (var stream = new MemoryStream(Single(part)))
            using (var image = Decode(() => Image.FromStream(stream)))
                Copy(image, new(0, 0, part.Box.Width, part.Box.Height), paint, part.Box, part.Blend == 0 ? CompositingMode.SourceCopy : CompositingMode.SourceOver);
            paint.Flush(FlushIntention.Sync);
            next++;
            return canvas;
        }

        static void Copy(Image from, Rectangle area, Graphics to, Rectangle box, CompositingMode mode)
        {
            to.CompositingMode = mode;
            to.DrawImage(from, box, area.X, area.Y, area.Width, area.Height, GraphicsUnit.Pixel);
        }

        // 用这一帧的尺寸和数据拼出普通 PNG，调色板与透明色沿用原文件
        byte[] Single(Part part)
        {
            var ms = new MemoryStream();
            ms.Write(Magic);
            var head = (byte[])header.Clone();
            BinaryPrimitives.WriteInt32BigEndian(head, part.Box.Width);
            BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), part.Box.Height);
            Chunk(ms, "IHDR"u8, head);
            foreach (var (at, length) in shared) ms.Write(file, at, length);
            foreach (var (at, length) in part.Data) Chunk(ms, "IDAT"u8, file.AsSpan(at, length));
            Chunk(ms, "IEND"u8, []);
            return ms.ToArray();
        }

        static void Chunk(MemoryStream ms, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
        {
            Span<byte> number = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
            ms.Write(number);
            ms.Write(type);
            ms.Write(data);
            uint crc = 0xFFFFFFFF;
            foreach (byte b in type) crc = Table[(byte)(crc ^ b)] ^ crc >> 8;
            foreach (byte b in data) crc = Table[(byte)(crc ^ b)] ^ crc >> 8;
            BinaryPrimitives.WriteUInt32BigEndian(number, ~crc);
            ms.Write(number);
        }

        public override void Dispose()
        {
            saved?.Dispose();
            paint.Dispose();
            canvas.Dispose();
        }
    }
}

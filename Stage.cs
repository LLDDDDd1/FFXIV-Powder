using System.Numerics;
namespace PowderGif;

/// 预览用的人物轮廓，由 tools/make_figures.py 从游戏原版素体生成。身高、肩宽含发型与手臂，单位米。
record Figure(string Chinese, string English, string File, float Height, float Width)
{
    public string Name => L.T(Chinese, English);
    public static readonly Figure[] All =
    [
        new("人族男性", "Hyur (M)", "c0101", 1.79f, .83f),
        new("人族女性", "Hyur (F)", "c0201", 1.67f, .71f),
        new("鲁加族男性", "Roegadyn (M)", "c0901", 2.27f, 1.47f),
        new("拉拉菲尔族", "Lalafell", "c1101", .94f, .48f),
    ];
    /// 轮廓图覆盖的范围，脚底在图片下边缘
    public static readonly Vector2 Canvas = new(1.8f, 2.4f);
}

/// 一张图在世界里占的位置，单位米。X 是相对角色的左右偏移，Height 是中心离地高度。
record Box(float X, float Height, Vector2 Size, float Foot = 1)
{
    /// 可见内容伸到地面以下的深度
    public float Sunk => Math.Max(0, Size.Y * (Foot - .5f) - Height);
}

/// 把所有图和人物按同一比例摆进预览区。人物在正中，与游戏里的位置一致。Origin 是角色脚底，坐标以预览区左上角为原点。
record Stage(float Scale, Vector2 Origin)
{
    /// 特效面片是正负 1 米的正方形，乘以大小；原图长边占满它
    public static Vector2 Meters(int width, int height, float size) => new Vector2(width, height) * (2 * size / Math.Max(width, height));

    public static Stage Fit(Vector2 area, IReadOnlyList<Box> boxes, Figure figure)
    {
        const float margin = .12f;
        // 至少留出 2.3 米高，小幅调节时比例不变，变化的是图本身
        float left = -figure.Width / 2, right = figure.Width / 2, bottom = 0, top = Math.Max(2.3f, figure.Height);
        foreach (var b in boxes)
        {
            left = Math.Min(left, b.X - b.Size.X / 2);
            right = Math.Max(right, b.X + b.Size.X / 2);
            bottom = Math.Min(bottom, b.Height - b.Size.Y / 2);
            top = Math.Max(top, b.Height + b.Size.Y / 2);
        }
        float scale = Math.Min(area.Y / (top - bottom + 2 * margin), area.X / (right - left + 2 * margin));
        return new(scale, new(area.X / 2 - (left + right) / 2 * scale, area.Y + (bottom - margin) * scale));
    }

    public Vector2 Middle(Box b) => Origin + new Vector2(b.X, -b.Height) * Scale;
    public Vector2 Min(Box b) => Middle(b) - b.Size * Scale / 2;
    public Vector2 Max(Box b) => Middle(b) + b.Size * Scale / 2;
    public Vector2 FigureMin => Origin - new Vector2(Figure.Canvas.X / 2, Figure.Canvas.Y) * Scale;
    public Vector2 FigureMax => Origin + new Vector2(Figure.Canvas.X / 2 * Scale, 0);
}

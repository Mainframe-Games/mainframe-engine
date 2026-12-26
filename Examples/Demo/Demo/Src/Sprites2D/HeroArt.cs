using MainframeEngine;

namespace Demo;

/// <summary>
/// The dummies (docs/tools/demo.md#the-dummies) as pixel art, for the Sprites 2D scene (CC0): a 4×4 sheet of 32 px cells for each — idling, running and jumping, and a
/// spinning coin — every frame numbered 1–4 in its bottom-right corner. Drawn by code, so that a change is a diff. Written by <c>--write-scenes</c> to
/// <c>Assets/Sprites2D/hero.png</c> and <c>hero_female.png</c>.
/// </summary>
public static class HeroArt
{
    public const int Cell = 32, Columns = 4, Rows = 4;
    public const int Width = Cell * Columns, Height = Cell * Rows;

    /// <summary>The animations, one per row of the sheet: name, frames per second, loops.</summary>
    public static readonly (string Name, float Speed, bool Loop)[] Animations =
    [
        ("idle", 4f, true),
        ("run", 10f, true),
        ("jump", 8f, true),
        ("coin", 8f, true),
    ];

    private static readonly (byte R, byte G, byte B) Gold = (250, 200, 60), GoldShade = (190, 130, 30), Digit = (255, 255, 255), Outline = (20, 26, 44);

    // W is the shell, K the dark of the face, G its eyes, J a hand or foot and j a far one.
    private static readonly string[] s_head =
    [
        "..WWWWWW..",
        ".WWWWWWWW.",
        "WWWKKKKKKK",
        "WWWKGKKGKK",
        "WWWKGKKGKK",
        "WWWKKKKKKK",
        ".WWWWWWWW.",
    ];

    private static readonly string[] s_body = ["WWWWWW", "WWWWWW", ".WWWW."];

    private static readonly string[] s_femaleBody = [".WWWW.", ".WWWW.", "WWWWWW"];

    // How far the body is down and to the front. The hands are from the middle of the shoulders; the feet are from the middle and how far off the ground.
    private static readonly Pose[][] s_poses =
    [
        // Breathing.
        [
            new(0, 0, (4, 1), (1, 0), (-3, 0), (-5, 1)), new(1, 0, (4, 0), (1, 0), (-3, 0), (-5, 0)),
            new(1, 0, (4, 0), (1, 0), (-3, 0), (-5, 0)), new(0, 0, (4, 1), (1, 0), (-3, 0), (-5, 1)),
        ],
        // Two strides, the second as the first with the other foot.
        [
            new(1, 1, (4, -1), (-6, 1), (2, 0), (-6, -1)), new(0, 1, (3, 0), (1, 1), (-3, 0), (-4, 0)),
            new(1, 1, (-6, -1), (2, 0), (-6, 1), (3, 0)), new(0, 1, (3, 0), (-3, 0), (1, 1), (-4, 0)),
        ],
        // Crouch, take off, apex, land.
        [
            new(2, 0, (4, -1), (1, 0), (-3, 0), (-5, -1)), new(0, 0, (5, -1), (1, 0), (-3, 0), (-6, -1)),
            new(0, 0, (5, 0), (1, 2), (-3, 1), (-6, 0)), new(1, 0, (5, 0), (2, 0), (-4, 0), (-6, 0)),
        ],
    ];

    public static byte[] Pixels(bool female)
    {
        var pixels = new byte[Width * Height * 4];
        for (var frame = 0; frame < Columns; frame++)
        {
            for (var row = 0; row < s_poses.Length; row++)
                new Figure2D(pixels, frame * Cell, row * Cell, female).Draw(s_poses[row][frame]);
            Coin(pixels, frame * Cell, Cell * 3, frame);
            for (var row = 0; row < Rows; row++)
                Number(pixels, frame * Cell + Cell - 5, row * Cell + Cell - 7, frame + 1);
        }

        return pixels;
    }

    public static void Write(string path, bool female)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Png.WriteRgba8(path, Width, Height, Pixels(female));
    }

    private readonly record struct Pose(int Down, int Lean, (int X, int Y) FarHand, (int X, int Up) FarFoot, (int X, int Up) NearFoot, (int X, int Y) NearHand);

    // One frame of a dummy that faces right. Its pixels are twice as large as those of the sheet.
    private readonly struct Figure2D(byte[] pixels, int x0, int y0, bool female)
    {
        private const int Size = Cell / 2, Middle = 7, Ground = 12;

        public void Draw(in Pose pose)
        {
            var (x, top) = (Middle + pose.Lean, 1 + pose.Down);
            var body = top + s_head.Length;
            Block(x + pose.FarHand.X, body + pose.FarHand.Y, 2, 2, 'j');
            Foot(pose.FarFoot, body, 'j');
            Art(female ? s_femaleBody : s_body, x - 3, body);
            Art(s_head, x - 5, top);
            Foot(pose.NearFoot, body, 'J');
            Block(x + pose.NearHand.X, body + pose.NearHand.Y, 2, 2, 'J');
            Surround();
        }

        private void Foot((int X, int Up) foot, int body, char color)
        {
            var (x, y, hip) = (Middle + foot.X, Ground - foot.Up, body + s_body.Length);
            Block(x + 1, hip, 1, y - hip, 'W');
            Block(x, y, 3, 2, color);
        }

        private void Block(int x, int y, int width, int height, char color)
        {
            for (var dy = 0; dy < height; dy++)
                for (var dx = 0; dx < width; dx++)
                    Put(x + dx, y + dy, Color(color));
        }

        private void Art(string[] rows, int x, int y)
        {
            for (var dy = 0; dy < rows.Length; dy++)
                for (var dx = 0; dx < rows[dy].Length; dx++)
                    if (rows[dy][dx] != '.')
                        Put(x + dx, y + dy, Color(rows[dy][dx]));
        }

        // A dark line around it all, which shows it on any background.
        private void Surround()
        {
            Span<bool> filled = stackalloc bool[Size * Size];
            for (var i = 0; i < filled.Length; i++)
                filled[i] = pixels[((y0 + i / Size * 2) * Width + x0 + i % Size * 2) * 4 + 3] != 0;
            for (var i = 0; i < filled.Length; i++)
            {
                var (x, y) = (i % Size, i / Size);
                if (!filled[i] && (x > 0 && filled[i - 1] || x < Size - 1 && filled[i + 1] || y > 0 && filled[i - Size] || y < Size - 1 && filled[i + Size]))
                    Put(x, y, Outline);
            }
        }

        private void Put(int x, int y, (byte R, byte G, byte B) color)
        {
            if ((uint)x >= Size || (uint)y >= Size)
                return;
            for (var i = 0; i < 4; i++)
                Set(pixels, x0 + 2 * x + i % 2, y0 + 2 * y + i / 2, color);
        }

        private (byte R, byte G, byte B) Color(char color) => (color, female) switch
        {
            ('W', _) => (242, 244, 248),
            ('K', _) => (30, 39, 64),
            ('J', false) => (70, 205, 214),
            ('j', false) => (44, 140, 152),
            ('G', false) => (140, 255, 246),
            ('J', true) => (236, 104, 160),
            ('j', true) => (160, 66, 112),
            _ => (255, 179, 212),
        };
    }

    // A coin turning: its width narrows to an edge and back.
    private static void Coin(byte[] p, int x0, int y0, int frame)
    {
        var rx = frame switch { 0 => 10, 1 => 6, 2 => 2, _ => 6 };
        Ellipse(p, x0 + 15, y0 + 15, rx + 1, 11, GoldShade);
        Ellipse(p, x0 + 15, y0 + 15, rx, 10, Gold);
        if (rx > 3)
            Ellipse(p, x0 + 15, y0 + 15, Math.Max(1, rx / 3), 5, GoldShade);
    }

    private static void Ellipse(byte[] p, int cx, int cy, int rx, int ry, (byte R, byte G, byte B) color)
    {
        for (var y = cy - ry; y <= cy + ry; y++)
            for (var x = cx - rx; x <= cx + rx; x++)
            {
                var dx = (x - cx) / (rx + 0.5f);
                var dy = (y - cy) / (ry + 0.5f);
                if (dx * dx + dy * dy <= 1f)
                    Set(p, x, y, color);
            }
    }

    // A 3×5 digit (1–4).
    private static void Number(byte[] p, int x0, int y0, int digit)
    {
        string[] glyph = digit switch
        {
            1 => [".#.", "##.", ".#.", ".#.", "###"],
            2 => ["##.", "..#", ".#.", "#..", "###"],
            3 => ["##.", "..#", ".#.", "..#", "##."],
            _ => ["#.#", "#.#", "###", "..#", "..#"],
        };
        for (var y = 0; y < 5; y++)
            for (var x = 0; x < 3; x++)
                if (glyph[y][x] == '#')
                    Set(p, x0 + x, y0 + y, Digit);
    }

    private static void Set(byte[] p, int x, int y, (byte R, byte G, byte B) c)
    {
        if ((uint)x >= Width || (uint)y >= Height)
            return;
        var i = (y * Width + x) * 4;
        (p[i], p[i + 1], p[i + 2], p[i + 3]) = (c.R, c.G, c.B, 255);
    }
}

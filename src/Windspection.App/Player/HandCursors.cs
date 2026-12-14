using System.IO;
using System.Windows.Input;

namespace Windspection.App.Player;

/// <summary>
/// "Open hand" (ready to look around) and "grabbing hand" (dragging) cursors. Windows has no
/// built-in grab cursor, so they are drawn from 16×16 pixel art (outline '#', inside filled
/// white) and turned into .cur data at start-up, doubled to 32×32.
/// </summary>
public static class HandCursors
{
    private const string Open = """
        .......##.......
        ...##.#..###....
        ..#..##..#..#...
        ..#..##..#..#.#.
        ...#..#..#..##.#
        ...#..#..#..#..#
        .##.#.......#..#
        #..##..........#
        #...#.........#.
        .#............#.
        ..#...........#.
        ..#..........#..
        ...#.........#..
        ....#.......#...
        .....#......#...
        .....########...
        """;

    private const string Closed = """
        ................
        ................
        ................
        ....##.##.##....
        ...#..#..#..##..
        ...#........#.#.
        ....#.........#.
        ...##.........#.
        ..#.#.........#.
        ..#...........#.
        ...#.........#..
        ....#........#..
        .....#......#...
        ......#.....#...
        ......#######...
        ................
        """;

    public static Cursor OpenHand { get; } = Build(Open);
    public static Cursor Grabbing { get; } = Build(Closed);

    private static Cursor Build(string art)
    {
        try { return new Cursor(new MemoryStream(ToCur(art, scale: 2, hotX: 16, hotY: 16))); }
        catch { return Cursors.Hand; }   // never block the viewer over a cursor
    }

    /// <summary>0 = transparent, 1 = black outline, 2 = white fill.</summary>
    private static int[,] Pixels(string art)
    {
        var rows = art.Split('\n').Select(r => r.Trim()).Where(r => r.Length > 0).ToArray();
        int h = rows.Length, w = rows[0].Length;
        var outside = new bool[w, h];
        var stack = new Stack<(int X, int Y)>();
        for (var x = 0; x < w; x++) { stack.Push((x, 0)); stack.Push((x, h - 1)); }
        for (var y = 0; y < h; y++) { stack.Push((0, y)); stack.Push((w - 1, y)); }
        while (stack.Count > 0)
        {
            var (x, y) = stack.Pop();
            if (x < 0 || y < 0 || x >= w || y >= h || outside[x, y] || rows[y][x] == '#') continue;
            outside[x, y] = true;
            stack.Push((x + 1, y)); stack.Push((x - 1, y)); stack.Push((x, y + 1)); stack.Push((x, y - 1));
        }
        var px = new int[w, h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                px[x, y] = rows[y][x] == '#' ? 1 : outside[x, y] ? 0 : 2;
        return px;
    }

    private static byte[] ToCur(string art, int scale, short hotX, short hotY)
    {
        var src = Pixels(art);
        int size = src.GetLength(0) * scale;
        var xor = new byte[size * size * 4];                 // 32-bit BGRA, bottom-up
        var andStride = (size + 31) / 32 * 4;
        var and = new byte[andStride * size];                // 1 = transparent, bottom-up
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                var v = src[x / scale, y / scale];
                var row = size - 1 - y;
                var i = (row * size + x) * 4;
                if (v == 0) { and[row * andStride + x / 8] |= (byte)(0x80 >> (x % 8)); continue; }
                var c = v == 1 ? (byte)0 : (byte)255;
                xor[i] = c; xor[i + 1] = c; xor[i + 2] = c; xor[i + 3] = 255;
            }

        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        // ICONDIR
        w.Write((short)0); w.Write((short)2); w.Write((short)1);
        // ICONDIRENTRY
        var imageSize = 40 + xor.Length + and.Length;
        w.Write((byte)size); w.Write((byte)size); w.Write((byte)0); w.Write((byte)0);
        w.Write(hotX); w.Write(hotY); w.Write(imageSize); w.Write(6 + 16);
        // BITMAPINFOHEADER (height doubled: XOR + AND)
        w.Write(40); w.Write(size); w.Write(size * 2); w.Write((short)1); w.Write((short)32);
        w.Write(0); w.Write(xor.Length + and.Length); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
        w.Write(xor); w.Write(and);
        w.Flush();
        return ms.ToArray();
    }
}

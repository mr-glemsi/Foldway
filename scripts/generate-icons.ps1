param(
    [string]$PreviewSheetPath = ""
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
$AssetsDir = Join-Path $RepoRoot "assets"
$SparseAssetsDir = Join-Path $RepoRoot "installer\sparse\Assets"

New-Item -ItemType Directory -Path $AssetsDir -Force | Out-Null
New-Item -ItemType Directory -Path $SparseAssetsDir -Force | Out-Null

$csharp = @'
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

public sealed class FoldwayIconLayer
{
    public int Size;
    public Bitmap Bitmap;
}

public static class FoldwayIconRenderer
{
    public static void GenerateAll(string assetsDir, string sparseAssetsDir, string previewSheetPath)
    {
        using (var png512 = RenderIcon(512, false))
            png512.Save(Path.Combine(assetsDir, "foldway-512.png"), ImageFormat.Png);

        using (var png256 = RenderIcon(256, false))
            png256.Save(Path.Combine(assetsDir, "foldway-256.png"), ImageFormat.Png);

        using (var sparse150 = RenderIcon(150, false))
            sparse150.Save(Path.Combine(sparseAssetsDir, "Square150x150Logo.png"), ImageFormat.Png);

        using (var sparse50 = RenderIcon(50, false))
            sparse50.Save(Path.Combine(sparseAssetsDir, "StoreLogo.png"), ImageFormat.Png);

        using (var sparse44 = RenderIcon(44, false))
            sparse44.Save(Path.Combine(sparseAssetsDir, "Square44x44Logo.png"), ImageFormat.Png);

        int[] icoSizes = { 16, 20, 24, 32, 48, 64, 128, 256 };
        var layers = new List<FoldwayIconLayer>();
        try
        {
            foreach (int sz in icoSizes)
            {
                bool tight = sz <= 24;
                layers.Add(new FoldwayIconLayer { Size = sz, Bitmap = RenderIcon(sz, tight) });
            }

            WriteMultiLayerIco(Path.Combine(assetsDir, "foldway.ico"), layers);

            if (!string.IsNullOrWhiteSpace(previewSheetPath))
            {
                WritePreviewSheet(previewSheetPath, layers);
            }
        }
        finally
        {
            foreach (var l in layers)
            {
                if (l.Bitmap != null)
                    l.Bitmap.Dispose();
            }
        }
    }

    public static Bitmap RenderIcon(int targetSize, bool tightSmall)
    {
        int ss = Math.Max(4, targetSize <= 32 ? 8 : 4);
        int hiSize = targetSize * ss;
        using (var hi = new Bitmap(hiSize, hiSize, PixelFormat.Format32bppArgb))
        {
            hi.SetResolution(96, 96);

            using (var g = Graphics.FromImage(hi))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;

                float scale = hiSize / 512f;
                g.ScaleTransform(scale, scale);

                // 1) Continuous AMOLED Squircle (#0D0D10)
                float squircleRadius = tightSmall ? 248f : 234f;
                float squircleExp = 4.6f;
                using (var squirclePath = CreateSuperellipsePath(256f, 256f, squircleRadius, squircleRadius, squircleExp, 160))
                using (var squircleBrush = new SolidBrush(Color.FromArgb(255, 13, 13, 16)))
                {
                    g.FillPath(squircleBrush, squirclePath);
                }

                // Tighten padding & boost readability for <=24px Explorer/Tray sizes
                if (tightSmall)
                {
                    g.TranslateTransform(256f, 256f);
                    g.ScaleTransform(1.13f, 1.13f);
                    g.TranslateTransform(-256f, -256f);
                }

                // 2) Bold Rounded Cyan -> Electric Blue "F"
                using (var fPath = CreateRoundedFPath())
                using (var gradBrush = new LinearGradientBrush(
                    new PointF(114f, 97f),
                    new PointF(414f, 405f),
                    Color.FromArgb(255, 0, 245, 255),
                    Color.FromArgb(255, 20, 82, 240)))
                {
                    var cb = new ColorBlend(4);
                    cb.Positions = new[] { 0f, 0.32f, 0.68f, 1f };
                    cb.Colors = new[]
                    {
                        Color.FromArgb(255, 0, 245, 255),
                        Color.FromArgb(255, 0, 184, 255),
                        Color.FromArgb(255, 10, 120, 255),
                        Color.FromArgb(255, 20, 82, 240)
                    };
                    gradBrush.InterpolationColors = cb;
                    g.FillPath(gradBrush, fPath);
                }

                // 3) Pure White Double-Headed Arrow
                using (var arrowPath = CreateDoubleArrowPath(tightSmall))
                using (var whiteBrush = new SolidBrush(Color.White))
                {
                    g.FillPath(whiteBrush, arrowPath);
                }
            }

            if (targetSize == hiSize)
                return new Bitmap(hi);

            var dst = new Bitmap(targetSize, targetSize, PixelFormat.Format32bppArgb);
            dst.SetResolution(96, 96);
            using (var gDst = Graphics.FromImage(dst))
            {
                gDst.Clear(Color.Transparent);
                gDst.InterpolationMode = InterpolationMode.HighQualityBicubic;
                gDst.SmoothingMode = SmoothingMode.HighQuality;
                gDst.PixelOffsetMode = PixelOffsetMode.HighQuality;
                gDst.CompositingMode = CompositingMode.SourceCopy;
                gDst.DrawImage(hi, new Rectangle(0, 0, targetSize, targetSize),
                    new Rectangle(0, 0, hiSize, hiSize), GraphicsUnit.Pixel);
            }

            return dst;
        }
    }

    private static GraphicsPath CreateSuperellipsePath(float cx, float cy, float rx, float ry, float n, int steps)
    {
        var pts = new PointF[steps];
        for (int i = 0; i < steps; i++)
        {
            double t = (2.0 * Math.PI * i) / steps;
            double cosT = Math.Cos(t);
            double sinT = Math.Sin(t);
            double x = cx + rx * Math.Sign(cosT) * Math.Pow(Math.Abs(cosT), 2.0 / n);
            double y = cy + ry * Math.Sign(sinT) * Math.Pow(Math.Abs(sinT), 2.0 / n);
            pts[i] = new PointF((float)x, (float)y);
        }
        var path = new GraphicsPath();
        path.AddClosedCurve(pts, 0f);
        return path;
    }

    private static GraphicsPath CreateRoundedFPath()
    {
        var path = new GraphicsPath();
        path.AddArc(114f, 97f, 156f, 156f, 180f, 90f);
        path.AddLine(192f, 97f, 375f, 97f);
        path.AddArc(336f, 97f, 78f, 78f, 270f, 180f);
        path.AddLine(375f, 175f, 206f, 175f);
        path.AddArc(180f, 175f, 52f, 52f, 270f, -90f);
        path.AddLine(180f, 201f, 180f, 264f);
        path.AddLine(180f, 264f, 317f, 264f);
        path.AddArc(284f, 264f, 66f, 66f, 270f, 180f);
        path.AddLine(317f, 330f, 180f, 330f);
        path.AddLine(180f, 330f, 180f, 389f);
        path.AddArc(148f, 373f, 32f, 32f, 0f, 90f);
        path.AddLine(164f, 405f, 130f, 405f);
        path.AddArc(114f, 373f, 32f, 32f, 90f, 90f);
        path.CloseFigure();
        return path;
    }

    private static GraphicsPath CreateDoubleArrowPath(bool boldSmall)
    {
        float shaftHalf = boldSmall ? 14f : 11.5f;
        float headHalf = boldSmall ? 33f : 28.5f;
        float cy = 219.5f;
        float leftTip = boldSmall ? 186f : 193f;
        float leftBase = boldSmall ? 234f : 231f;
        float rightBase = boldSmall ? 306f : 309f;
        float rightTip = boldSmall ? 354f : 347f;

        var raw = new PointF[]
        {
            new PointF(leftTip, cy),
            new PointF(leftBase, cy - headHalf),
            new PointF(leftBase, cy - shaftHalf),
            new PointF(rightBase, cy - shaftHalf),
            new PointF(rightBase, cy - headHalf),
            new PointF(rightTip, cy),
            new PointF(rightBase, cy + headHalf),
            new PointF(rightBase, cy + shaftHalf),
            new PointF(leftBase, cy + shaftHalf),
            new PointF(leftBase, cy + headHalf)
        };

        return CreateRoundedPolygon(raw, boldSmall ? 4.5f : 3.5f);
    }

    private static GraphicsPath CreateRoundedPolygon(PointF[] pts, float radius)
    {
        var path = new GraphicsPath();
        int n = pts.Length;
        for (int i = 0; i < n; i++)
        {
            var prev = pts[(i - 1 + n) % n];
            var curr = pts[i];
            var next = pts[(i + 1) % n];

            float dx1 = prev.X - curr.X;
            float dy1 = prev.Y - curr.Y;
            float len1 = (float)Math.Sqrt(dx1 * dx1 + dy1 * dy1);

            float dx2 = next.X - curr.X;
            float dy2 = next.Y - curr.Y;
            float len2 = (float)Math.Sqrt(dx2 * dx2 + dy2 * dy2);

            float r = Math.Min(radius, Math.Min(len1, len2) * 0.4f);
            var pA = new PointF(curr.X + (dx1 / len1) * r, curr.Y + (dy1 / len1) * r);
            var pB = new PointF(curr.X + (dx2 / len2) * r, curr.Y + (dy2 / len2) * r);

            if (i == 0)
                path.StartFigure();
            path.AddBezier(pA, curr, curr, pB);
        }
        path.CloseFigure();
        return path;
    }

    private static void WriteMultiLayerIco(string outPath, List<FoldwayIconLayer> layers)
    {
        using (var fs = File.Create(outPath))
        using (var bw = new BinaryWriter(fs))
        {
            bw.Write((ushort)0);
            bw.Write((ushort)1);
            bw.Write((ushort)layers.Count);

            var encoded = new List<byte[]>(layers.Count);
            foreach (var layer in layers)
            {
                if (layer.Size >= 256)
                {
                    using (var ms = new MemoryStream())
                    {
                        layer.Bitmap.Save(ms, ImageFormat.Png);
                        encoded.Add(ms.ToArray());
                    }
                }
                else
                {
                    encoded.Add(EncodeDib32WithAndMask(layer.Bitmap));
                }
            }

            int offset = 6 + (16 * layers.Count);
            for (int i = 0; i < layers.Count; i++)
            {
                int sz = layers[i].Size;
                byte[] data = encoded[i];
                bw.Write((byte)(sz >= 256 ? 0 : sz));
                bw.Write((byte)(sz >= 256 ? 0 : sz));
                bw.Write((byte)0);
                bw.Write((byte)0);
                bw.Write((ushort)1);
                bw.Write((ushort)32);
                bw.Write((uint)data.Length);
                bw.Write((uint)offset);
                offset += data.Length;
            }

            foreach (byte[] data in encoded)
                bw.Write(data);
        }
    }

    private static byte[] EncodeDib32WithAndMask(Bitmap bmp)
    {
        int w = bmp.Width;
        int h = bmp.Height;
        int andRowBytes = ((w + 31) / 32) * 4;
        int xorBytes = w * h * 4;
        int andBytes = andRowBytes * h;

        using (var ms = new MemoryStream(40 + xorBytes + andBytes))
        using (var bw = new BinaryWriter(ms))
        {
            bw.Write((uint)40);
            bw.Write((int)w);
            bw.Write((int)(h * 2));
            bw.Write((ushort)1);
            bw.Write((ushort)32);
            bw.Write((uint)0);
            bw.Write((uint)(xorBytes + andBytes));
            bw.Write((int)0);
            bw.Write((int)0);
            bw.Write((uint)0);
            bw.Write((uint)0);

            var rect = new Rectangle(0, 0, w, h);
            var bd = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                byte[] raw = new byte[Math.Abs(bd.Stride) * h];
                Marshal.Copy(bd.Scan0, raw, 0, raw.Length);

                for (int y = h - 1; y >= 0; y--)
                {
                    int rowStart = y * bd.Stride;
                    bw.Write(raw, rowStart, w * 4);
                }

                byte[] rowMask = new byte[andRowBytes];
                for (int y = h - 1; y >= 0; y--)
                {
                    Array.Clear(rowMask, 0, rowMask.Length);
                    int rowStart = y * bd.Stride;
                    for (int x = 0; x < w; x++)
                    {
                        byte alpha = raw[rowStart + x * 4 + 3];
                        if (alpha == 0)
                            rowMask[x >> 3] |= (byte)(0x80 >> (x & 7));
                    }
                    bw.Write(rowMask);
                }
            }
            finally
            {
                bmp.UnlockBits(bd);
            }

            return ms.ToArray();
        }
    }

    private static void WritePreviewSheet(string path, List<FoldwayIconLayer> layers)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        using (var sheet = new Bitmap(680, 180, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(sheet))
            {
                g.Clear(Color.FromArgb(255, 226, 232, 240));
                using (var darkBg = new SolidBrush(Color.FromArgb(255, 24, 24, 27)))
                {
                    g.FillRectangle(darkBg, 0, 90, 680, 90);
                }

                int x = 16;
                foreach (var layer in layers)
                {
                    if (layer.Size > 128) continue;
                    g.DrawImage(layer.Bitmap, x, 16, layer.Size, layer.Size);
                    g.DrawImage(layer.Bitmap, x, 102, layer.Size, layer.Size);
                    x += layer.Size + 18;
                }
            }
            sheet.Save(path, ImageFormat.Png);
        }
    }
}
'@

Add-Type -AssemblyName System.Drawing
$refs = if ($PSVersionTable.PSEdition -eq 'Core') { @("System.Drawing.Common", "System.Drawing.Primitives") } else { @("System.Drawing") }
Add-Type -TypeDefinition $csharp -ReferencedAssemblies $refs
[FoldwayIconRenderer]::GenerateAll($AssetsDir, $SparseAssetsDir, $PreviewSheetPath)
Write-Output "Generated SVG/ICO/PNG assets in $AssetsDir and $SparseAssetsDir"

param(
    [Parameter(Mandatory = $true)]
    [string]$SourcePath,
    [string]$OutIco = '',
    [string]$OutPng = '',
    [string]$PreviewSheet = ''
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutIco)) { $OutIco = Join-Path $repoRoot 'assets\TatchiPenRingu.ico' }
if ([string]::IsNullOrWhiteSpace($OutPng)) { $OutPng = Join-Path $repoRoot 'assets\TatchiPenRingu.png' }

New-Item -ItemType Directory -Path (Split-Path -Parent $OutIco) -Force | Out-Null
New-Item -ItemType Directory -Path (Split-Path -Parent $OutPng) -Force | Out-Null

Add-Type -AssemblyName System.Drawing

$csharp = @"
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

public static class IconBuilder
{
    public static void Build(string srcPath, string outIco, string outPng, string previewPath)
    {
        using (var orig = new Bitmap(srcPath))
        using (var argb = new Bitmap(orig.Width, orig.Height, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(argb))
            {
                g.DrawImage(orig, 0, 0, orig.Width, orig.Height);
            }

            int w = argb.Width;
            int h = argb.Height;
            var rect = new Rectangle(0, 0, w, h);
            var data = argb.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            int stride = data.Stride;
            byte[] buf = new byte[stride * h];
            Marshal.Copy(data.Scan0, buf, 0, buf.Length);

            // Sample corner background color (top-left)
            byte bgB = buf[0], bgG = buf[1], bgR = buf[2];
            bool hasAlphaAlready = buf[3] < 250;

            if (!hasAlphaAlready)
            {
                // Flood-fill outer background starting from all 4 borders so inner highlights stay untouched
                bool[] visited = new bool[w * h];
                bool[] isBg = new bool[w * h];
                var q = new Queue<int>();

                Func<int, int, bool> nearBg = (x, y) =>
                {
                    int o = y * stride + x * 4;
                    int db = Math.Abs(buf[o] - bgB);
                    int dg = Math.Abs(buf[o + 1] - bgG);
                    int dr = Math.Abs(buf[o + 2] - bgR);
                    return (dr + dg + db) <= 72; // catches pure bg + JPEG edge compression
                };

                Action<int, int> enqueue = (x, y) =>
                {
                    int idx = y * w + x;
                    if (!visited[idx] && nearBg(x, y))
                    {
                        visited[idx] = true;
                        isBg[idx] = true;
                        q.Enqueue(idx);
                    }
                };

                for (int x = 0; x < w; x++) { enqueue(x, 0); enqueue(x, h - 1); }
                for (int y = 0; y < h; y++) { enqueue(0, y); enqueue(w - 1, y); }

                int[] dx = { -1, 1, 0, 0 };
                int[] dy = { 0, 0, -1, 1 };

                while (q.Count > 0)
                {
                    int idx = q.Dequeue();
                    int cx = idx % w;
                    int cy = idx / w;
                    for (int k = 0; k < 4; k++)
                    {
                        int nx = cx + dx[k];
                        int ny = cy + dy[k];
                        if (nx >= 0 && nx < w && ny >= 0 && ny < h)
                        {
                            int nidx = ny * w + nx;
                            if (!visited[nidx] && nearBg(nx, ny))
                            {
                                visited[nidx] = true;
                                isBg[nidx] = true;
                                q.Enqueue(nidx);
                            }
                        }
                    }
                }

                // Clear outer background to full alpha 0
                for (int y = 0; y < h; y++)
                {
                    for (int x = 0; x < w; x++)
                    {
                        if (isBg[y * w + x])
                        {
                            int o = y * stride + x * 4;
                            buf[o] = 0; buf[o + 1] = 0; buf[o + 2] = 0; buf[o + 3] = 0;
                        }
                    }
                }

                // Anti-aliased 2-pixel fringe cleanup on border pixels touching transparent background
                byte[] alphaCopy = new byte[w * h];
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                        alphaCopy[y * w + x] = buf[y * stride + x * 4 + 3];

                for (int pass = 0; pass < 2; pass++)
                {
                    for (int y = 1; y < h - 1; y++)
                    {
                        for (int x = 1; x < w - 1; x++)
                        {
                            int idx = y * w + x;
                            if (alphaCopy[idx] == 0) continue;

                            bool touchesTrans =
                                alphaCopy[idx - 1] == 0 || alphaCopy[idx + 1] == 0 ||
                                alphaCopy[idx - w] == 0 || alphaCopy[idx + w] == 0;
                            if (!touchesTrans) continue;

                            int o = y * stride + x * 4;
                            double b = buf[o], g = buf[o + 1], r = buf[o + 2];
                            double dist = Math.Sqrt((r - bgR) * (r - bgR) + (g - bgG) * (g - bgG) + (b - bgB) * (b - bgB));

                            // Compute smooth alpha from color distance to background and un-premultiply bg color
                            double a = Math.Min(1.0, Math.Max(0.0, (dist - 14.0) / 145.0));
                            if (pass == 0 && a < 0.08)
                            {
                                buf[o] = 0; buf[o + 1] = 0; buf[o + 2] = 0; buf[o + 3] = 0;
                            }
                            else if (a < 0.98)
                            {
                                double fgR = Math.Min(255.0, Math.Max(0.0, (r - (1.0 - a) * bgR) / Math.Max(a, 0.05)));
                                double fgG = Math.Min(255.0, Math.Max(0.0, (g - (1.0 - a) * bgG) / Math.Max(a, 0.05)));
                                double fgB = Math.Min(255.0, Math.Max(0.0, (b - (1.0 - a) * bgB) / Math.Max(a, 0.05)));
                                buf[o] = (byte)fgB;
                                buf[o + 1] = (byte)fgG;
                                buf[o + 2] = (byte)fgR;
                                buf[o + 3] = (byte)(a * 255.0);
                            }
                        }
                    }

                    for (int y = 0; y < h; y++)
                        for (int x = 0; x < w; x++)
                            alphaCopy[y * w + x] = buf[y * stride + x * 4 + 3];
                }
            }

            // Detect tight opaque bounding box
            int minX = w, minY = h, maxX = 0, maxY = 0;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    if (buf[y * stride + x * 4 + 3] > 20)
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            }

            Marshal.Copy(buf, 0, data.Scan0, buf.Length);
            argb.UnlockBits(data);

            int bw = Math.Max(1, maxX - minX + 1);
            int bh = Math.Max(1, maxY - minY + 1);
            int side = Math.Max(bw, bh);
            int pad = (int)Math.Round(side * 0.025); // Crisp ~2.5% native Windows 11 icon breathing room
            int canvasSide = side + pad * 2;
            int offsetX = (canvasSide - bw) / 2;
            int offsetY = (canvasSide - bh) / 2;

            using (var master = new Bitmap(canvasSide, canvasSide, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(master))
                {
                    g.Clear(Color.Transparent);
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(argb, new Rectangle(offsetX, offsetY, bw, bh), new Rectangle(minX, minY, bw, bh), GraphicsUnit.Pixel);
                }

                // Save crisp 256x256 PNG asset for WPF window/header icons
                using (var png256 = ResizeCrisp(master, 256))
                {
                    png256.Save(outPng, ImageFormat.Png);
                }

                // Build multi-resolution Windows .ICO: 16, 24, 32, 48, 64, 128 (32-bit BGRA DIB), 256 (PNG)
                int[] sizes = new[] { 16, 24, 32, 48, 64, 128, 256 };
                var frames = new List<byte[]>();
                var bitmaps = new List<Bitmap>();

                foreach (int sz in sizes)
                {
                    var bmp = ResizeCrisp(master, sz);
                    bitmaps.Add(bmp);
                    if (sz >= 256)
                    {
                        using (var ms = new MemoryStream())
                        {
                            bmp.Save(ms, ImageFormat.Png);
                            frames.Add(ms.ToArray());
                        }
                    }
                    else
                    {
                        frames.Add(Encode32BitDibFrame(bmp));
                    }
                }

                WriteIcoFile(outIco, sizes, frames);

                if (!string.IsNullOrWhiteSpace(previewPath))
                {
                    WritePreviewSheet(bitmaps, sizes, previewPath);
                }

                foreach (var b in bitmaps) b.Dispose();
            }
        }
    }

    private static Bitmap ResizeCrisp(Bitmap src, int targetSize)
    {
        // Step-down halving before final resample keeps small sizes (16/24/32) razor-sharp
        Bitmap cur = src;
        bool ownsCur = false;
        try
        {
            while (cur.Width / 2 >= targetSize * 2)
            {
                int nextSz = cur.Width / 2;
                var next = new Bitmap(nextSz, nextSz, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(next))
                {
                    g.Clear(Color.Transparent);
                    g.CompositingQuality = CompositingQuality.HighQuality;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    using (var ia = new ImageAttributes())
                    {
                        ia.SetWrapMode(WrapMode.TileFlipXY);
                        g.DrawImage(cur, new Rectangle(0, 0, nextSz, nextSz), 0, 0, cur.Width, cur.Height, GraphicsUnit.Pixel, ia);
                    }
                }
                if (ownsCur) cur.Dispose();
                cur = next;
                ownsCur = true;
            }

            var dst = new Bitmap(targetSize, targetSize, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(dst))
            {
                g.Clear(Color.Transparent);
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                using (var ia = new ImageAttributes())
                {
                    ia.SetWrapMode(WrapMode.TileFlipXY);
                    g.DrawImage(cur, new Rectangle(0, 0, targetSize, targetSize), 0, 0, cur.Width, cur.Height, GraphicsUnit.Pixel, ia);
                }
            }
            return dst;
        }
        finally
        {
            if (ownsCur) cur.Dispose();
        }
    }

    private static byte[] Encode32BitDibFrame(Bitmap bmp)
    {
        int w = bmp.Width;
        int h = bmp.Height;
        int xorSize = w * h * 4;
        int andRowBytes = ((w + 31) / 32) * 4;
        int andSize = andRowBytes * h;

        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        byte[] src = new byte[data.Stride * h];
        Marshal.Copy(data.Scan0, src, 0, src.Length);
        int srcStride = data.Stride;
        bmp.UnlockBits(data);

        using (var ms = new MemoryStream(40 + xorSize + andSize))
        using (var bw = new BinaryWriter(ms))
        {
            // BITMAPINFOHEADER (40 bytes)
            bw.Write((uint)40);              // biSize
            bw.Write((int)w);                // biWidth
            bw.Write((int)(h * 2));          // biHeight (XOR + AND)
            bw.Write((ushort)1);             // biPlanes
            bw.Write((ushort)32);            // biBitCount
            bw.Write((uint)0);               // biCompression (BI_RGB)
            bw.Write((uint)(xorSize + andSize));
            bw.Write((int)0);
            bw.Write((int)0);
            bw.Write((uint)0);
            bw.Write((uint)0);

            // XOR mask: bottom-up BGRA pixels
            byte[] andMask = new byte[andSize];
            for (int y = h - 1; y >= 0; y--)
            {
                int dstRow = h - 1 - y;
                for (int x = 0; x < w; x++)
                {
                    int o = y * srcStride + x * 4;
                    byte b = src[o], g = src[o + 1], r = src[o + 2], a = src[o + 3];
                    bw.Write(b); bw.Write(g); bw.Write(r); bw.Write(a);
                    if (a < 16)
                    {
                        andMask[dstRow * andRowBytes + (x / 8)] |= (byte)(0x80 >> (x % 8));
                    }
                }
            }

            // AND mask: bottom-up 1bpp
            bw.Write(andMask);
            return ms.ToArray();
        }
    }

    private static void WriteIcoFile(string path, int[] sizes, List<byte[]> frames)
    {
        using (var fs = File.Create(path))
        using (var bw = new BinaryWriter(fs))
        {
            // ICONDIR (6 bytes)
            bw.Write((ushort)0);
            bw.Write((ushort)1); // Type 1 = ICO
            bw.Write((ushort)sizes.Length);

            int offset = 6 + sizes.Length * 16;
            for (int i = 0; i < sizes.Length; i++)
            {
                int sz = sizes[i];
                bw.Write((byte)(sz >= 256 ? 0 : sz)); // bWidth
                bw.Write((byte)(sz >= 256 ? 0 : sz)); // bHeight
                bw.Write((byte)0);                    // bColorCount
                bw.Write((byte)0);                    // bReserved
                bw.Write((ushort)1);                  // wPlanes
                bw.Write((ushort)32);                 // wBitCount
                bw.Write((uint)frames[i].Length);     // dwBytesInRes
                bw.Write((uint)offset);               // dwImageOffset
                offset += frames[i].Length;
            }

            for (int i = 0; i < frames.Count; i++)
            {
                bw.Write(frames[i]);
            }
        }
    }

    private static void WritePreviewSheet(List<Bitmap> bitmaps, int[] sizes, string path)
    {
        int w = 780, h = 620;
        using (var sheet = new Bitmap(w, h, PixelFormat.Format32bppArgb))
        using (var g = Graphics.FromImage(sheet))
        {
            // Top half: Dark Windows 11 taskbar/desktop theme; Bottom half: Light Explorer theme
            g.FillRectangle(new SolidBrush(Color.FromArgb(18, 22, 30)), 0, 0, w, h / 2);
            g.FillRectangle(new SolidBrush(Color.FromArgb(243, 246, 250)), 0, h / 2, w, h / 2);

            using (var font = new Font("Segoe UI", 9.5f))
            {
                int x = 24;
                for (int i = sizes.Length - 1; i >= 0; i--)
                {
                    int sz = sizes[i];
                    int yDark = (h / 4) - (sz / 2);
                    int yLight = (3 * h / 4) - (sz / 2);
                    g.DrawImage(bitmaps[i], x, yDark, sz, sz);
                    g.DrawImage(bitmaps[i], x, yLight, sz, sz);
                    g.DrawString(sz.ToString(), font, Brushes.LightGray, x, h / 2 - 22);
                    g.DrawString(sz.ToString(), font, Brushes.DimGray, x, h - 22);
                    x += sz + 22;
                }
            }

            sheet.Save(path, ImageFormat.Png);
        }
    }
}
"@

Add-Type -TypeDefinition $csharp -ReferencedAssemblies System.Drawing
[IconBuilder]::Build($SourcePath, $OutIco, $OutPng, $PreviewSheet)

Write-Host "Built crisp multi-size ICO: $OutIco ($((Get-Item $OutIco).Length) bytes)" -ForegroundColor Green
Write-Host "Built transparent 256px PNG: $OutPng ($((Get-Item $OutPng).Length) bytes)" -ForegroundColor Green

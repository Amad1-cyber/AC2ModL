// SPDX-License-Identifier: AGPL-3.0-only
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace MODAC2.UI;

/// <summary>
/// The Beginner's Manual on a parchment (0.4.75, your "all keys are shown in the manual parchment image, a "Beginners manual""): every
/// key of the 2002 game (BeginnersManualText, from its own key maps) drawn as a page of old parchment, in MOD-AC2S and the Player. It
/// opens by itself the first time either starts the game on this PC (a mark beside their settings), and from their "Beginner's
/// Manual" button. <see cref="Render"/> draws the page alone (the tests save it as a picture).
/// </summary>
public sealed class BeginnersManualForm : Form
{
    private const int PageWidth = 1800, PageHeight = 1190;

    /// <summary>The mark that the manual has opened once on this PC.</summary>
    private static string SeenMark => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MOD-AC2S", "beginners-manual-seen");

    private BeginnersManualForm(Bitmap page)
    {
        Text = BeginnersManualText.Title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.FromArgb(28, 22, 16);
        KeyPreview = true;
        // The page as large as the screen allows, its proportions kept.
        var screen = Screen.FromPoint(Cursor.Position).WorkingArea;
        var scale = Math.Min(1f, Math.Min((screen.Width - 60f) / page.Width, (screen.Height - 90f) / page.Height));
        ClientSize = new Size((int)(page.Width * scale), (int)(page.Height * scale));
        var picture = new PictureBox { Dock = DockStyle.Fill, Image = page, SizeMode = PictureBoxSizeMode.Zoom, BackColor = BackColor, Cursor = Cursors.Hand };
        picture.Click += (_, _) => Close();
        Controls.Add(picture);
        KeyDown += (_, e) => { if (e.KeyCode is Keys.Escape or Keys.Enter or Keys.Space) Close(); };
        FormClosed += (_, _) => page.Dispose();
    }

    /// <summary>Shows the manual (its button).</summary>
    public static void ShowManual(IWin32Window? owner)
    {
        using var form = new BeginnersManualForm(Render());
        if (owner is null) form.ShowDialog(); else form.ShowDialog(owner);
        MarkSeen();
    }

    /// <summary>Shows the manual if it has never opened on this PC (the first start of the game).</summary>
    public static void ShowOnce(IWin32Window? owner)
    {
        try { if (File.Exists(SeenMark)) return; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        ShowManual(owner);
    }

    private static void MarkSeen()
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(SeenMark)!); File.WriteAllText(SeenMark, DateTime.Now.ToString("O")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static FontFamily Serif()
    {
        using var installed = new InstalledFontCollection();
        foreach (var wanted in new[] { "Palatino Linotype", "Book Antiqua", "Georgia", "Times New Roman" })
            if (installed.Families.FirstOrDefault(f => f.Name == wanted) is { } family) return new FontFamily(family.Name);
        return FontFamily.GenericSerif;
    }

    /// <summary>The parchment page with the whole manual on it.</summary>
    public static Bitmap Render()
    {
        var page = new Bitmap(PageWidth, PageHeight);
        using var g = Graphics.FromImage(page);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.Clear(Color.FromArgb(28, 22, 16));
        var random = new Random(2002); // the same page every time

        // The sheet: a rounded shape with a slightly torn edge.
        var edge = new List<PointF>();
        const float margin = 22;
        void Side(float x0, float y0, float x1, float y1, int steps)
        {
            for (var i = 0; i < steps; i++)
            {
                var t = i / (float)steps;
                var jitter = (float)(random.NextDouble() * 5 - 2.5);
                var (nx, ny) = (y1 - y0, x0 - x1); var length = MathF.Sqrt(nx * nx + ny * ny);
                edge.Add(new PointF(x0 + (x1 - x0) * t + nx / length * jitter, y0 + (y1 - y0) * t + ny / length * jitter));
            }
        }
        Side(margin, margin, PageWidth - margin, margin, 90);
        Side(PageWidth - margin, margin, PageWidth - margin, PageHeight - margin, 70);
        Side(PageWidth - margin, PageHeight - margin, margin, PageHeight - margin, 90);
        Side(margin, PageHeight - margin, margin, margin, 70);
        using var sheet = new GraphicsPath();
        sheet.AddClosedCurve(edge.ToArray(), 0.2f);
        using (var shadow = new GraphicsPath())
        {
            shadow.AddClosedCurve(edge.Select(p => new PointF(p.X + 7, p.Y + 9)).ToArray(), 0.2f);
            using var dark = new SolidBrush(Color.FromArgb(120, 0, 0, 0));
            g.FillPath(dark, shadow);
        }
        using (var paper = new PathGradientBrush(sheet)
        {
            CenterColor = Color.FromArgb(247, 236, 204),
            SurroundColors = [Color.FromArgb(214, 184, 128)],
            FocusScales = new PointF(0.72f, 0.66f),
        })
            g.FillPath(paper, sheet);

        // Its age: soft stains and fibres, kept inside the sheet.
        g.SetClip(sheet);
        for (var i = 0; i < 45; i++)
        {
            var size = 30 + random.Next(150);
            using var stain = new SolidBrush(Color.FromArgb(4 + random.Next(6), 120, 80, 30));
            g.FillEllipse(stain, random.Next(PageWidth) - size / 2, random.Next(PageHeight) - size / 2, size, size * (0.5f + (float)random.NextDouble()));
        }
        using (var fibre = new Pen(Color.FromArgb(18, 90, 60, 20), 1))
            for (var i = 0; i < 400; i++)
            {
                var x = random.Next(PageWidth); var y = random.Next(PageHeight);
                g.DrawLine(fibre, x, y, x + random.Next(-14, 15), y + random.Next(-3, 4));
            }
        g.ResetClip();
        // A scorched rim.
        using (var rim = new Pen(Color.FromArgb(150, 92, 56, 20), 7)) g.DrawPath(rim, sheet);
        using (var line = new Pen(Color.FromArgb(200, 60, 34, 12), 1.6f)) g.DrawPath(line, sheet);

        // The writing.
        var serif = Serif();
        var ink = Color.FromArgb(48, 30, 14);
        var red = Color.FromArgb(112, 30, 16);
        using var title = new Font(serif, 38, FontStyle.Bold, GraphicsUnit.Pixel);
        using var subtitle = new Font(serif, 19, FontStyle.Italic, GraphicsUnit.Pixel);
        using var heading = new Font(serif, 23, FontStyle.Bold, GraphicsUnit.Pixel);
        using var keyFont = new Font(serif, 17, FontStyle.Bold, GraphicsUnit.Pixel);
        using var textFont = new Font(serif, 17, FontStyle.Regular, GraphicsUnit.Pixel);
        using var inkBrush = new SolidBrush(ink);
        using var redBrush = new SolidBrush(red);
        var centre = new StringFormat { Alignment = StringAlignment.Center };
        g.DrawString(BeginnersManualText.Title, title, redBrush, new RectangleF(0, 52, PageWidth, 50), centre);
        g.DrawString(BeginnersManualText.Subtitle + " — Kingsland, www.mod-ac2.net", subtitle, inkBrush, new RectangleF(0, 104, PageWidth, 30), centre);
        using (var rule = new Pen(Color.FromArgb(160, red), 2))
        {
            g.DrawLine(rule, 150, 144, PageWidth - 150, 144);
            g.DrawLine(rule, 150, 149, PageWidth - 150, 149);
        }

        // Three columns: the sections in order, split where the three come out nearest the same height.
        const float top = 172, columnGap = 46, keyWidth = 150, lineGap = 3;
        const int columns = 3;
        var columnWidth = (PageWidth - 2 * 80 - (columns - 1) * columnGap) / columns;
        var sections = BeginnersManualText.Sections;
        float HeightOf((string Heading, (string Keys, string Does)[] Lines) section)
        {
            var h = heading.GetHeight(g) + 4;
            foreach (var (keys, does) in section.Lines)
            {
                var keySize = g.MeasureString(keys, keyFont, (int)keyWidth);
                var doesSize = g.MeasureString(does, textFont, (int)(columnWidth - keyWidth - 8));
                h += Math.Max(keySize.Height, doesSize.Height) + lineGap;
            }
            return h + 14;
        }
        var heights = sections.Select(HeightOf).ToArray();
        var (cutA, cutB) = (from a in Enumerable.Range(1, sections.Length - 2) from b in Enumerable.Range(a + 1, sections.Length - a - 1)
                            orderby Math.Max(heights.Take(a).Sum(), Math.Max(heights.Skip(a).Take(b - a).Sum(), heights.Skip(b).Sum())) select (a, b)).First();
        for (var column = 0; column < columns; column++)
        {
            var x = 80 + column * (columnWidth + columnGap);
            var y = top;
            foreach (var (name, lines) in column == 0 ? sections.Take(cutA) : column == 1 ? sections.Skip(cutA).Take(cutB - cutA) : sections.Skip(cutB))
            {
                g.DrawString(name, heading, redBrush, x, y);
                y += heading.GetHeight(g) + 4;
                using (var underline = new Pen(Color.FromArgb(110, red), 1)) g.DrawLine(underline, x, y - 2, x + columnWidth, y - 2);
                foreach (var (keys, does) in lines)
                {
                    var keySize = g.MeasureString(keys, keyFont, (int)keyWidth);
                    var doesSize = g.MeasureString(does, textFont, (int)(columnWidth - keyWidth - 8));
                    g.DrawString(keys, keyFont, inkBrush, new RectangleF(x, y, keyWidth, keySize.Height + 2));
                    g.DrawString(does, textFont, inkBrush, new RectangleF(x + keyWidth + 8, y, columnWidth - keyWidth - 8, doesSize.Height + 2));
                    y += Math.Max(keySize.Height, doesSize.Height) + lineGap;
                }
                y += 14;
            }
        }
        g.DrawString("Press a key or click to close. Your Beginner's Manual is also in your pack: double-click it, examine it (E), or say @manual.",
            subtitle, inkBrush, new RectangleF(60, PageHeight - 78, PageWidth - 120, 30), centre);
        return page;
    }
}

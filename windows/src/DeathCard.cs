using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;

namespace DeathRecapPoster
{
    /// <summary>
    /// The class icons: one badge per class (drawn in a 64 x 64 box), with the class's colour.
    /// Ascendancies are drawn as their class; a class it doesn't know gets a skull.
    /// </summary>
    internal static class ClassArt
    {
        static readonly Dictionary<string, string> BaseOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        static ClassArt()
        {
            Add("Warrior", "Titan", "Warbringer", "Smith of Kitava");
            Add("Ranger", "Deadeye", "Pathfinder");
            Add("Huntress", "Amazon", "Ritualist");
            Add("Mercenary", "Witchhunter", "Gemling Legionnaire", "Tactician");
            Add("Sorceress", "Stormweaver", "Chronomancer", "Disciple of Varashta");
            Add("Witch", "Infernalist", "Blood Mage", "Lich", "Abyssal Lich");
            Add("Monk", "Invoker", "Acolyte of Chayula");
            Add("Druid", "Oracle", "Shaman");
            Add("Shadow");
            Add("Duelist");
        }

        static void Add(string baseClass, params string[] ascendancies)
        {
            BaseOf[baseClass] = baseClass;
            foreach (string a in ascendancies) BaseOf[a] = baseClass;
        }

        /// <summary>The base class of a class or ascendancy name from the log, or null if it isn't known.</summary>
        public static string ClassOf(string logged)
        {
            string b;
            return logged != null && BaseOf.TryGetValue(logged.Trim(), out b) ? b : null;
        }

        static Color C(int rgb)
        {
            return Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);
        }

        /// <summary>The class's colour (its badge's ring; the post's side bar).</summary>
        public static Color ColorOf(string logged)
        {
            switch (ClassOf(logged))
            {
                case "Warrior": return C(0xC0392B);
                case "Ranger": return C(0x7AA83A);
                case "Huntress": return C(0xD9822B);
                case "Mercenary": return C(0x8A96A8);
                case "Sorceress": return C(0x3D8BFD);
                case "Witch": return C(0x9B59D0);
                case "Monk": return C(0xD4B106);
                case "Druid": return C(0xB07D45);
                case "Shadow": return C(0x2E8B9A);
                case "Duelist": return C(0xD4537E);
                default: return C(0xB22222);
            }
        }

        /// <summary>Draws the class's badge in the box (x, y, size), at any size.</summary>
        public static void Draw(Graphics g, string logged, float x, float y, float size)
        {
            Draw(g, logged, x, y, size, true);
        }

        /// <summary>Draws the class's symbol alone, without its round badge, in the box (x, y, size).</summary>
        public static void DrawSymbol(Graphics g, string logged, float x, float y, float size)
        {
            Draw(g, logged, x, y, size, false);
        }

        static void Draw(Graphics g, string logged, float x, float y, float size, bool badge)
        {
            GraphicsState saved = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TranslateTransform(x, y);
            g.ScaleTransform(size / 64f, size / 64f);
            string cls = ClassOf(logged);
            Color ring = ColorOf(logged);
            if (badge) Badge(g, ring, cls == "Druid" ? 0.25f : 0.22f);
            switch (cls)
            {
                case "Warrior": Warrior(g); break;
                case "Ranger": Ranger(g); break;
                case "Huntress": Huntress(g); break;
                case "Mercenary": Mercenary(g); break;
                case "Sorceress": Sorceress(g); break;
                case "Witch": Witch(g); break;
                case "Monk": Monk(g); break;
                case "Druid": Druid(g); break;
                case "Shadow": Shadow(g); break;
                case "Duelist": Duelist(g); break;
                default: Skull(g); break;
            }
            g.Restore(saved);
        }

        // --- drawing helpers, in the 64 x 64 box -----------------------------------

        static void Badge(Graphics g, Color ring, float fill)
        {
            using (var b = new SolidBrush(Color.FromArgb((int)(fill * 255), ring))) g.FillEllipse(b, 3, 3, 58, 58);
            using (var p = new Pen(ring, 2.5f)) g.DrawEllipse(p, 3, 3, 58, 58);
        }

        static Pen RoundPen(Color c, float w)
        {
            var p = new Pen(c, w);
            p.StartCap = LineCap.Round;
            p.EndCap = LineCap.Round;
            p.LineJoin = LineJoin.Round;
            return p;
        }

        static void Line(Graphics g, int rgb, float w, float x1, float y1, float x2, float y2, int alpha = 255)
        {
            using (Pen p = RoundPen(Color.FromArgb(alpha, C(rgb)), w)) g.DrawLine(p, x1, y1, x2, y2);
        }

        static void Poly(Graphics g, int rgb, params float[] xy)
        {
            var pts = new PointF[xy.Length / 2];
            for (int i = 0; i < pts.Length; i++) pts[i] = new PointF(xy[2 * i], xy[2 * i + 1]);
            using (var b = new SolidBrush(C(rgb))) g.FillPolygon(b, pts);
        }

        static void Circle(Graphics g, int rgb, float cx, float cy, float r)
        {
            using (var b = new SolidBrush(C(rgb))) g.FillEllipse(b, cx - r, cy - r, 2 * r, 2 * r);
        }

        static GraphicsPath RoundRect(float x, float y, float w, float h, float r)
        {
            var path = new GraphicsPath();
            float d = Math.Min(2 * r, Math.Min(w, h));
            if (d <= 0)
            {
                path.AddRectangle(new RectangleF(x, y, w, h));
                return path;
            }
            path.AddArc(x, y, d, d, 180, 90);
            path.AddArc(x + w - d, y, d, d, 270, 90);
            path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            path.AddArc(x, y + h - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        /// <summary>A rounded rectangle, turned by deg (clockwise) around (cx, cy).</summary>
        static void Rect(Graphics g, int rgb, float x, float y, float w, float h, float r, float deg = 0, float cx = 32, float cy = 32)
        {
            using (GraphicsPath path = RoundRect(x, y, w, h, r))
            using (var b = new SolidBrush(C(rgb)))
            {
                if (deg != 0)
                {
                    using (var m = new Matrix())
                    {
                        m.RotateAt(deg, new PointF(cx, cy));
                        path.Transform(m);
                    }
                }
                g.FillPath(b, path);
            }
        }

        /// <summary>An SVG quadratic curve (p0, control q, p2) added to path as a cubic one.</summary>
        static void Quad(GraphicsPath path, float x0, float y0, float qx, float qy, float x2, float y2)
        {
            path.AddBezier(x0, y0, x0 + 2f / 3 * (qx - x0), y0 + 2f / 3 * (qy - y0), x2 + 2f / 3 * (qx - x2), y2 + 2f / 3 * (qy - y2), x2, y2);
        }

        static void QuadLine(Graphics g, int rgb, float w, float x0, float y0, float qx, float qy, float x2, float y2, int alpha = 255)
        {
            using (var path = new GraphicsPath())
            using (Pen p = RoundPen(Color.FromArgb(alpha, C(rgb)), w))
            {
                Quad(path, x0, y0, qx, qy, x2, y2);
                g.DrawPath(p, path);
            }
        }

        /// <summary>A crescent: the disc (cx, cy, r) without the disc (bx, by, br).</summary>
        static void Crescent(Graphics g, int rgb, float cx, float cy, float r, float bx, float by, float br)
        {
            using (var outer = new GraphicsPath())
            using (var bite = new GraphicsPath())
            using (var region = new Region())
            using (var b = new SolidBrush(C(rgb)))
            {
                outer.AddEllipse(cx - r, cy - r, 2 * r, 2 * r);
                bite.AddEllipse(bx - br, by - br, 2 * br, 2 * br);
                region.MakeEmpty();
                region.Union(outer);
                region.Exclude(bite);
                g.FillRegion(b, region);
            }
        }

        // --- the classes ------------------------------------------------------------

        static void Warrior(Graphics g)
        {
            Rect(g, 0xF08A7E, 30, 20, 4.5f, 34, 2, -38);
            Rect(g, 0xF08A7E, 19, 11, 26, 13, 2.5f, -38);
            Rect(g, 0xF08A7E, 27, 51, 10.5f, 4, 2, -38);
        }

        static void Ranger(Graphics g)
        {
            const int c = 0xC4E391;
            QuadLine(g, c, 3.5f, 24, 12, 46, 32, 24, 52);
            Line(g, c, 1.5f, 24, 12, 24, 52);
            Line(g, c, 2.5f, 13, 32, 47, 32);
            Line(g, c, 1.8f, 13, 32, 10, 28);
            Line(g, c, 1.8f, 13, 32, 10, 36);
            Line(g, c, 1.8f, 17, 32, 14, 28);
            Line(g, c, 1.8f, 17, 32, 14, 36);
            Poly(g, c, 53, 32, 45, 27.5f, 45, 36.5f);
        }

        static void Huntress(Graphics g)
        {
            Line(g, 0xF5B878, 3.5f, 15, 51, 41, 23);
            Poly(g, 0xF5B878, 51, 11, 47, 27, 41, 23, 37, 17);
            Rect(g, 0xD9822B, 20, 41, 8, 4, 1, -47, 24, 43);
        }

        static void Mercenary(Graphics g)
        {
            const int c = 0xD3DAE4;
            Line(g, c, 4.5f, 32, 22, 32, 54);
            QuadLine(g, c, 3.5f, 13, 27, 32, 13, 51, 27);
            Line(g, c, 1.4f, 13, 27, 32, 36);
            Line(g, c, 1.4f, 32, 36, 51, 27);
            Line(g, c, 2.2f, 32, 14, 32, 34);
            Poly(g, c, 32, 7, 27.5f, 15, 36.5f, 15);
        }

        static void Sorceress(Graphics g)
        {
            Poly(g, 0xA8CBFF, 37, 8, 18, 36, 30, 36, 25, 56, 47, 25, 34, 25, 41, 8);
        }

        static void Witch(Graphics g)
        {
            Crescent(g, 0x9B59D0, 24, 25, 13, 30, 21, 10.5f);
            Line(g, 0xD2B0F2, 4, 17, 50, 40, 27);
            Line(g, 0x7A3FAE, 4, 17, 50, 23, 44);
            Poly(g, 0xF0DCFF, 44, 14, 46.4f, 20.2f, 53, 20.6f, 47.9f, 24.8f, 49.6f, 31.2f, 44, 27.6f, 38.4f, 31.2f, 40.1f, 24.8f, 35, 20.6f, 41.6f, 20.2f);
            Circle(g, 0xF0DCFF, 52, 35, 1.6f);
            Circle(g, 0xF0DCFF, 35, 11, 1.3f);
        }

        static void Monk(Graphics g)
        {
            using (var p = new Pen(C(0xF2DC6B), 3)) g.DrawEllipse(p, 21, 21, 22, 22);
            Rect(g, 0xF2DC6B, 30, 8, 4.5f, 48, 2.2f, 35);
            Rect(g, 0xD4B106, 29, 15, 6.5f, 4, 1.5f, 35);
            Rect(g, 0xD4B106, 29, 45, 6.5f, 4, 1.5f, 35);
        }

        static void Druid(Graphics g)
        {
            Poly(g, 0xE6C496, 19, 13, 27, 24, 37, 24, 45, 13, 47, 31, 41, 41, 32, 53, 23, 41, 17, 31);
            Poly(g, 0x5A3A16, 23, 31, 29, 33, 27, 35);
            Poly(g, 0x5A3A16, 41, 31, 35, 33, 37, 35);
            Poly(g, 0x5A3A16, 28, 44, 32, 48, 36, 44);
            using (Pen p = RoundPen(C(0xE6C496), 2))
            {
                p.DashPattern = new[] { 1.5f, 1.5f };
                g.DrawArc(p, 9, 9, 46, 46, 195, 49);
                g.DrawArc(p, 9, 9, 46, 46, 15, 49);
            }
        }

        static void Shadow(Graphics g)
        {
            using (var mask = new GraphicsPath())
            using (var b = new SolidBrush(C(0x9FD8E0)))
            {
                Quad(mask, 12, 26, 32, 16, 52, 26);
                Quad(mask, 52, 26, 50, 36, 40, 37);
                Quad(mask, 40, 37, 34, 33, 32, 33);
                Quad(mask, 32, 33, 30, 33, 24, 37);
                Quad(mask, 24, 37, 14, 36, 12, 26);
                mask.CloseFigure();
                g.FillPath(b, mask);
            }
            Poly(g, 0x10262A, 19, 27, 28, 29, 20, 31);
            Poly(g, 0x10262A, 45, 27, 36, 29, 44, 31);
            Poly(g, 0x5FF0FF, 20, 28.5f, 25, 29, 21, 30);
            Poly(g, 0x5FF0FF, 44, 28.5f, 39, 29, 43, 30);
            QuadLine(g, 0x9FD8E0, 2, 16, 44, 32, 52, 48, 44, 140);
            QuadLine(g, 0x9FD8E0, 1.6f, 20, 50, 32, 56, 44, 50, 90);
        }

        static void Duelist(Graphics g)
        {
            Crescent(g, 0x8F2C50, 36, 32, 21, 45, 27, 17);
            GraphicsState s = g.Save();
            using (var m = new Matrix())
            {
                m.RotateAt(-30, new PointF(34, 32));
                g.MultiplyTransform(m);
            }
            Poly(g, 0xFFE3EC, 34, 6, 38.5f, 15, 37, 40, 31, 40, 29.5f, 15);
            Line(g, 0xD4537E, 1, 34, 12, 34, 38);
            Rect(g, 0xF6B8CD, 26, 40, 16, 3.4f, 1.7f);
            Rect(g, 0xF6B8CD, 32.2f, 43.4f, 3.6f, 9, 1.2f);
            Circle(g, 0xFF8FB5, 34, 54.5f, 2.4f);
            g.Restore(s);
        }

        static void Skull(Graphics g)
        {
            const int bone = 0xE6E1D6, dark = 0x2C2C2A;
            Circle(g, bone, 32, 28, 15);
            Rect(g, bone, 23, 34, 18, 14, 4);
            Circle(g, dark, 26, 28, 4.2f);
            Circle(g, dark, 38, 28, 4.2f);
            Poly(g, dark, 32, 33, 29.5f, 38, 34.5f, 38);
            for (int i = 0; i < 3; i++) Rect(g, dark, 26.5f + 4.5f * i, 42, 2, 6, 0.8f);
        }
    }

    /// <summary>
    /// The picture posted for a death, in the spirit of the game's own death banner: a dark stone
    /// band with a red glow and bronze rails, the class's badge carved in a headstone, the name in
    /// blood-red small capitals, then the level and class on a plaque and where they fell. The
    /// Death Summary screenshot, if any, goes under it. Drawn on the posting thread only.
    /// </summary>
    internal static class DeathCard
    {
        // Narrow enough that Discord, which shows pictures about 400 pixels wide, keeps the text readable.
        const int W = 760, H = 300;
        /// <summary>The middle of the text, right of the headstone.</summary>
        const float Cx = 500;
        static readonly string[] Serifs = { "Palatino Linotype", "Book Antiqua", "Georgia", "Times New Roman" };
        static readonly Color Bronze = Color.FromArgb(138, 98, 56), BronzeDark = Color.FromArgb(74, 52, 28), BronzeLight = Color.FromArgb(196, 152, 92);
        static readonly Color Blood = Color.FromArgb(214, 52, 40), Bone = Color.FromArgb(226, 211, 176), BoneDim = Color.FromArgb(160, 142, 112);
        static readonly Color Highlight = Color.FromArgb(255, 238, 200);

        public static Bitmap Render(Death d)
        {
            var card = new Bitmap(W, H);
            using (Graphics g = Graphics.FromImage(card)) DrawCard(g, d);
            return card;
        }

        static string serif;

        /// <summary>Typographic measuring that keeps spaces at the end of a run, so small-caps words stay apart.</summary>
        static readonly StringFormat Typo = MakeTypo();

        static StringFormat MakeTypo()
        {
            var f = (StringFormat)StringFormat.GenericTypographic.Clone();
            f.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
            return f;
        }

        static string Serif()
        {
            return serif ?? (serif = FirstInstalled(Serifs));
        }

        static string plaqueSerif;

        /// <summary>The plaque's font: Cambria, whose bold figures read most clearly; else the card's serif.</summary>
        static string PlaqueSerif()
        {
            return plaqueSerif ?? (plaqueSerif = FirstInstalled(new[] { "Cambria", Serif() }));
        }

        static string FirstInstalled(string[] names)
        {
            using (var fonts = new InstalledFontCollection())
            {
                foreach (string name in names)
                {
                    foreach (FontFamily f in fonts.Families)
                    {
                        if (string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)) return name;
                    }
                }
            }
            return FontFamily.GenericSerif.Name;
        }

        static void DrawCard(Graphics g, Death d)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            Backdrop(g);
            Glow(g, new RectangleF(210, 30, 580, 240), Color.FromArgb(120, 160, 18, 18));
            Vignette(g);
            Rail(g, 28);
            string family = Serif();
            Headstone(g, d, family);
            Ground(g);
            Mist(g);
            Rail(g, 272);  // in front of the ground, like a frame

            const float cx = Cx, room = 470;
            // Without a level there is one line fewer: the rest sits lower, centred between the rails.
            bool known = d.CharLevel > 0;
            float dy = known ? 16 : 34;
            string name = d.Character ?? "";
            float px = FitSmallCaps(g, family, name, 66, room);
            using (var glow = new SolidBrush(Color.FromArgb(34, 255, 60, 40)))
            {
                for (int i = 0; i < 8; i++)
                {
                    double a = i * Math.PI / 4;
                    DrawSmallCaps(g, family, name, px, glow, cx + 3 * (float)Math.Cos(a), 96 + dy + 3 * (float)Math.Sin(a), true);
                }
            }
            using (var shadow = new SolidBrush(Color.FromArgb(210, 0, 0, 0))) DrawSmallCaps(g, family, name, px, shadow, cx + 2, 99 + dy, true);
            using (var red = new SolidBrush(Blood)) DrawSmallCaps(g, family, name, px, red, cx, 96 + dy, true);

            // The level and the zone are the key parts: heavier and brighter than the words around them.
            string level = d.CharLevel.ToString(CultureInfo.InvariantCulture);
            string lead = d.Suicide ? "fell to their own hand in " : "fell in ", zone = GameState.Where(d);
            if (known) Plaque(g, PlaqueSerif(), "Level ", level, "", cx, 124 + dy, room);  // the emblem on the stone says the class
            else Plaque(g, PlaqueSerif(), lead, zone, "", cx, 124 + dy, room);
            if (known)
            {
                float size = 32;
                Font plain, strong;
                while (true)
                {
                    plain = new Font(family, size, FontStyle.Italic, GraphicsUnit.Pixel);
                    strong = new Font(family, size + 4, FontStyle.Italic | FontStyle.Bold, GraphicsUnit.Pixel);  // the zone: a size up
                    if (size <= 14 || Width(g, lead, plain) + Width(g, zone, strong) + 2 <= room) break;
                    plain.Dispose();
                    strong.Dispose();
                    size -= 2;
                }
                using (plain)
                using (strong)
                using (var dim = new SolidBrush(BoneDim))
                using (var bright = new SolidBrush(Highlight))
                {
                    float x = cx - (Width(g, lead, plain) + Width(g, zone, strong)) / 2, baseline = 224 + dy;
                    g.DrawString(lead, plain, dim, x, baseline - Ascent(plain), Typo);
                    // heavier than the font's bold: its outline traced in the same colour
                    using (var heavy = new GraphicsPath())
                    using (var stroke = new Pen(Highlight, 1.3f) { LineJoin = LineJoin.Round })
                    {
                        heavy.AddString(zone, strong.FontFamily, (int)strong.Style, strong.Size, new PointF(x + Width(g, lead, plain) + 1, baseline - Ascent(strong)), Typo);
                        g.FillPath(bright, heavy);
                        g.DrawPath(stroke, heavy);
                    }
                }
            }
        }

        // --- the parts ----------------------------------------------------------------

        /// <summary>The dark backdrop.</summary>
        static void Backdrop(Graphics g)
        {
            using (var bg = new SolidBrush(Color.FromArgb(18, 14, 12))) g.FillRectangle(bg, 0, 0, W, H);
        }

        static void Glow(Graphics g, RectangleF r, Color center)
        {
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(r);
                using (var brush = new PathGradientBrush(path))
                {
                    brush.CenterColor = center;
                    brush.SurroundColors = new[] { Color.FromArgb(0, center) };
                    g.FillPath(brush, path);
                }
            }
        }

        static void Vignette(Graphics g)
        {
            using (var path = new GraphicsPath())
            {
                path.AddRectangle(new RectangleF(-60, -60, W + 120, H + 120));
                using (var brush = new PathGradientBrush(path))
                {
                    brush.CenterColor = Color.FromArgb(0, 0, 0, 0);
                    brush.SurroundColors = new[] { Color.FromArgb(200, 0, 0, 0) };
                    brush.FocusScales = new PointF(0.55f, 0.35f);
                    g.FillRectangle(brush, 0, 0, W, H);
                }
            }
        }

        /// <summary>A bronze rail across the card at y, with studs, and a skull at its middle.</summary>
        static void Rail(Graphics g, float y)
        {
            using (var dark = new Pen(BronzeDark, 7)) g.DrawLine(dark, 14, y, W - 14, y);
            using (var mid = new Pen(Bronze, 3)) g.DrawLine(mid, 14, y - 1, W - 14, y - 1);
            using (var light = new Pen(BronzeLight, 1)) g.DrawLine(light, 14, y - 2.5f, W - 14, y - 2.5f);
            using (var stud = new SolidBrush(Bronze))
            using (var studLight = new SolidBrush(BronzeLight))
            {
                for (float x = 40; x < W - 20; x += 60)
                {
                    if (Math.Abs(x - Cx) < 24) continue;
                    g.FillPolygon(stud, new[] { new PointF(x, y - 7), new PointF(x + 6, y), new PointF(x, y + 7), new PointF(x - 6, y) });
                    g.FillEllipse(studLight, x - 1.5f, y - 3.5f, 3, 3);
                }
            }
            SmallSkull(g, Cx, y, 10);
        }

        /// <summary>
        /// A small skull cast in bronze: shaded metal, dark sockets with a faint red ember in each,
        /// at (cx, cy) with radius r.
        /// </summary>
        static void SmallSkull(Graphics g, float cx, float cy, float r)
        {
            using (var skull = new GraphicsPath(FillMode.Winding))
            {
                skull.AddEllipse(cx - r, cy - r * 1.1f, 2 * r, 1.8f * r);
                skull.AddRectangle(new RectangleF(cx - r * 0.55f, cy + r * 0.3f, r * 1.1f, r * 0.5f));
                skull.AddEllipse(cx - r * 0.55f, cy + r * 0.55f, r * 1.1f, r * 0.45f);
                using (var outline = new Pen(Color.FromArgb(34, 22, 12), 2.4f) { LineJoin = LineJoin.Round }) g.DrawPath(outline, skull);
                using (var metal = new LinearGradientBrush(new RectangleF(cx - r, cy - r * 1.1f, 2 * r, 2.1f * r), Color.FromArgb(232, 196, 136), Color.FromArgb(96, 66, 34), 70f))
                    g.FillPath(metal, skull);
                using (var shine = new SolidBrush(Color.FromArgb(90, 255, 240, 210))) g.FillEllipse(shine, cx - r * 0.6f, cy - r * 0.95f, r * 0.7f, r * 0.4f);
            }
            using (var hole = new SolidBrush(Color.FromArgb(22, 14, 10)))
            {
                g.FillEllipse(hole, cx - r * 0.62f, cy - r * 0.35f, r * 0.5f, r * 0.55f);
                g.FillEllipse(hole, cx + r * 0.12f, cy - r * 0.35f, r * 0.5f, r * 0.55f);
                g.FillPolygon(hole, new[] { new PointF(cx, cy + r * 0.22f), new PointF(cx - r * 0.14f, cy + r * 0.5f), new PointF(cx + r * 0.14f, cy + r * 0.5f) });
                for (int i = -1; i <= 1; i++) g.FillRectangle(hole, cx + i * r * 0.3f - r * 0.055f, cy + r * 0.66f, r * 0.11f, r * 0.26f);
            }
            using (var glow = new SolidBrush(Color.FromArgb(110, 214, 52, 40)))
            using (var ember = new SolidBrush(Color.FromArgb(255, 112, 72)))
            {
                foreach (float ex in new[] { cx - r * 0.37f, cx + r * 0.37f })
                {
                    float ey = cy - r * 0.07f;
                    g.FillEllipse(glow, ex - r * 0.2f, ey - r * 0.2f, r * 0.4f, r * 0.4f);
                    g.FillEllipse(ember, ex - r * 0.09f, ey - r * 0.09f, r * 0.18f, r * 0.18f);
                }
            }
        }

        /// <summary>A headstone on the left, with the class's badge carved into it.</summary>
        static void Headstone(Graphics g, Death d, string family)
        {
            using (var shadow = new SolidBrush(Color.FromArgb(150, 0, 0, 0))) g.FillEllipse(shadow, 40, 236, 210, 26);
            using (var stone = new GraphicsPath())
            {
                stone.AddLine(62, 246, 62, 138);
                stone.AddArc(62, 52, 166, 172, 180, 180);
                stone.AddLine(228, 138, 228, 246);
                stone.CloseFigure();
                using (var fill = new LinearGradientBrush(new RectangleF(62, 52, 166, 194), Color.FromArgb(92, 87, 80), Color.FromArgb(48, 45, 42), 70f))
                    g.FillPath(fill, stone);
                using (Bitmap grain = Grain(200, 220, 7))
                {
                    Textured(g, stone, grain, 45, 40);
                    // worn edges: light catches the upper left, the lower right falls into shadow
                    Region saved = g.Clip;
                    g.SetClip(stone, CombineMode.Intersect);
                    using (var lit = new Pen(Color.FromArgb(32, 220, 210, 196), 5f))
                    {
                        g.TranslateTransform(2.5f, 3f);
                        g.DrawPath(lit, stone);
                        g.TranslateTransform(-2.5f, -3f);
                    }
                    for (int i = 0; i < 3; i++)
                    {
                        using (var dark = new Pen(Color.FromArgb(60 - i * 18, 0, 0, 0), 6f + i * 6))
                        {
                            g.TranslateTransform(-3f, -2f);
                            g.DrawPath(dark, stone);
                            g.TranslateTransform(3f, 2f);
                        }
                    }
                    g.Clip = saved;
                    saved.Dispose();
                }
                using (var edge = new Pen(Color.FromArgb(28, 26, 24), 3)) g.DrawPath(edge, stone);
            }
            using (var carve = new GraphicsPath())
            {
                carve.AddLine(76, 240, 76, 140);
                carve.AddArc(76, 66, 138, 148, 180, 180);
                carve.AddLine(214, 140, 214, 240);
                using (var groove = new Pen(Color.FromArgb(38, 35, 32), 2.5f)) g.DrawPath(groove, carve);
                using (var lit = new Pen(Color.FromArgb(70, 160, 150, 140), 1))
                {
                    g.TranslateTransform(1.5f, 1.5f);
                    g.DrawPath(lit, carve);
                    g.TranslateTransform(-1.5f, -1.5f);
                }
            }
            using (var crack = new Pen(Color.FromArgb(34, 31, 28), 1.6f))
            {
                g.DrawLines(crack, new[] { new PointF(210, 96), new PointF(202, 112), new PointF(206, 124), new PointF(198, 140) });
                g.DrawLines(crack, new[] { new PointF(70, 200), new PointF(80, 210), new PointF(76, 224) });
            }
            using (var slab = new SolidBrush(Color.FromArgb(40, 37, 34))) g.FillRectangle(slab, 48, 244, 194, 14);
            using (var base_ = new GraphicsPath())
            using (Bitmap grain = Grain(200, 20, 11))
            {
                base_.AddRectangle(new RectangleF(48, 244, 194, 14));
                Textured(g, base_, grain, 45, 242);
            }
            using (var slabLight = new Pen(Color.FromArgb(78, 73, 67), 1.5f)) g.DrawLine(slabLight, 48, 244.5f, 242, 244.5f);
            // R · I · P carved along the arch, above the class's emblem
            Curved(g, family, "R·I·P", 21, 145, 142, 58, 7);
            WornBadge(g, d.CharClass, 145, 141, 90);
            // Which death of the session this is, in Roman numerals, cut into the stone and lit from within.
            if (d.Number > 0) Energy(g, family, Roman(d.Number), 34, 145, 234, ClassArt.ColorOf(d.CharClass));
        }

        /// <summary>
        /// The class's badge as worn enamel set into the stone, centred on (cx, cy), size across:
        /// the class colour darkening toward the rim, grain, patches worn thin where the stone shows
        /// through, the symbol raised with a bevel and a few chips, a weathered ring, and the cut
        /// around it. Built pixel by pixel as one see-through layer.
        /// </summary>
        static void WornBadge(Graphics g, string logged, float cx, float cy, float size)
        {
            int n = (int)Math.Ceiling(size) + 16;
            float k = size / 64f, r = 29 * k, half = n / 2f, s = k / 1.875f;  // s: sizes were tuned at 120
            var a = new float[n * n];
            var gr = new float[n * n];
            var gg = new float[n * n];
            var gb = new float[n * n];
            using (var symbol = new Bitmap(n, n, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (Graphics sg = Graphics.FromImage(symbol)) ClassArt.DrawSymbol(sg, logged, half - 32 * k, half - 32 * k, size);
                int[] px = ReadPixels(symbol);
                for (int i = 0; i < px.Length; i++)
                {
                    a[i] = ((px[i] >> 24) & 255) / 255f;
                    gr[i] = ((px[i] >> 16) & 255) / 255f;
                    gg[i] = ((px[i] >> 8) & 255) / 255f;
                    gb[i] = (px[i] & 255) / 255f;
                }
            }
            var lum = new float[n * n];
            for (int i = 0; i < lum.Length; i++) lum[i] = (0.3f * gr[i] + 0.59f * gg[i] + 0.11f * gb[i]) * a[i];
            float[] soft = Blur(a, n, 1, 2), softL = Blur(lum, n, 1, 2), noise = Speckle(n, 5 * s + 1, 11);
            Color c = ClassArt.ColorOf(logged);
            float cr = c.R / 255f, cg = c.G / 255f, cb = c.B / 255f;
            var argb = new int[n * n];
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    int i = y * n + x;
                    float dx = x + 0.5f - half, dy = y + 0.5f - half, dist = (float)Math.Sqrt(dx * dx + dy * dy);
                    float ang = (float)Math.Atan2(dy, dx), m = a[i], nz = noise[i];
                    // light from the upper left, on the symbol's outline and between its parts
                    float lit = 0.7f * (Sample(soft, n, x + 1, y) - Sample(soft, n, x - 1, y) + Sample(soft, n, x, y + 1) - Sample(soft, n, x, y - 1))
                              + 0.56f * (Sample(softL, n, x + 1, y) - Sample(softL, n, x - 1, y) + Sample(softL, n, x, y + 1) - Sample(softL, n, x, y - 1));
                    // the enamel, darker toward the rim, worn thin in patches
                    float t = Math.Min(1, dist / r), depth = 0.42f + (0.26f - 0.42f) * t * t;
                    float er = cr * depth, eg = cg * depth, eb = cb * depth;
                    float shadow = Sample(soft, n, x - 1.5f * s, y - 2f * s) * 0.45f * (1 - m);
                    er *= 1 - shadow; eg *= 1 - shadow; eb *= 1 - shadow;
                    float wear = Step01((nz + 0.15f) * 3f);
                    float disc = Cover(r - 1.2f - dist), enamel = disc * (1 - wear * 0.35f);
                    // the raised symbol: bevelled, grainy, a few chips showing the enamel
                    float sh = 0.85f + lit * 2.4f + nz * 0.10f;
                    float pr = gr[i] * sh, pg = gg[i] * sh, pb = gb[i] * sh;
                    float chip = m * (nz > 0.55f ? 0.6f : 0);
                    pr += (er - pr) * chip; pg += (eg - pg) * chip; pb += (eb - pb) * chip;
                    float fr = er + (pr - er) * m, fg = eg + (pg - eg) * m, fb = eb + (pb - eb) * m;
                    float fa = disc * (enamel / Math.Max(disc, 0.001f) + (1 - enamel / Math.Max(disc, 0.001f)) * m);
                    // layers, bottom up, premultiplied: the cut, the enamel and symbol, the ring
                    float cut = Band(dist, r + 1.6f, r + 3.2f) * 0.5f;
                    float or = 0, og = 0, ob = 0, oa = cut;
                    or = fr * fa + or * (1 - fa); og = fg * fa + og * (1 - fa); ob = fb * fa + ob * (1 - fa); oa = fa + oa * (1 - fa);
                    float ring = Band(dist, r - 1.6f, r + 1.6f) * (nz > 0.5f ? 0.55f : 1f);
                    float face = 0.75f + 0.25f * (float)Math.Cos(ang + 2.36f);
                    or = cr * face * ring + or * (1 - ring); og = cg * face * ring + og * (1 - ring); ob = cb * face * ring + ob * (1 - ring); oa = ring + oa * (1 - ring);
                    if (oa <= 0.002f) continue;
                    argb[i] = (Byte(oa) << 24) | (Byte(or / oa) << 16) | (Byte(og / oa) << 8) | Byte(ob / oa);
                }
            }
            using (var layer = new Bitmap(n, n, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                WritePixels(layer, argb);
                g.DrawImage(layer, cx - half, cy - half, n, n);
            }
        }

        static int Byte(float v)
        {
            return Math.Max(0, Math.Min(255, (int)(v * 255 + 0.5f)));
        }

        static float Cover(float d)
        {
            return Math.Max(0, Math.Min(1, d + 0.5f));
        }

        /// <summary>How much of a pixel at distance d lies between a and b.</summary>
        static float Band(float d, float a, float b)
        {
            return Math.Min(Cover(d - a), Cover(b - d));
        }

        static float Step01(float t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return t * t * (3 - 2 * t);
        }

        /// <summary>v at (x, y), blended between pixels; 0 outside.</summary>
        static float Sample(float[] v, int n, float x, float y)
        {
            int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
            float tx = x - x0, ty = y - y0;
            float top = Pixel(v, n, x0, y0) + (Pixel(v, n, x0 + 1, y0) - Pixel(v, n, x0, y0)) * tx;
            float bottom = Pixel(v, n, x0, y0 + 1) + (Pixel(v, n, x0 + 1, y0 + 1) - Pixel(v, n, x0, y0 + 1)) * tx;
            return top + (bottom - top) * ty;
        }

        static float Pixel(float[] v, int n, int x, int y)
        {
            return x < 0 || y < 0 || x >= n || y >= n ? 0 : v[y * n + x];
        }

        /// <summary>A box blur of radius r, passes times over.</summary>
        static float[] Blur(float[] v, int n, int r, int passes)
        {
            float[] cur = v;
            for (int p = 0; p < passes; p++)
            {
                var across = new float[n * n];
                var down = new float[n * n];
                for (int y = 0; y < n; y++)
                {
                    for (int x = 0; x < n; x++)
                    {
                        float sum = 0;
                        for (int j = -r; j <= r; j++) sum += Pixel(cur, n, x + j, y);
                        across[y * n + x] = sum / (2 * r + 1);
                    }
                }
                for (int y = 0; y < n; y++)
                {
                    for (int x = 0; x < n; x++)
                    {
                        float sum = 0;
                        for (int j = -r; j <= r; j++) sum += Pixel(across, n, x, y + j);
                        down[y * n + x] = sum / (2 * r + 1);
                    }
                }
                cur = down;
            }
            return cur;
        }

        /// <summary>Soft blotches the size of cell, with grain on top: values about -1 to 1.</summary>
        static float[] Speckle(int n, float cell, int seed)
        {
            var rnd = new Random(seed);
            float[,] l = Lattice(rnd, (int)(n / cell) + 3, (int)(n / cell) + 3);
            var v = new float[n * n];
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++) v[y * n + x] = Smooth(l, x / cell, y / cell) * 0.7f + (float)(rnd.NextDouble() * 2 - 1) * 0.3f;
            }
            return v;
        }

        static int[] ReadPixels(Bitmap bmp)
        {
            var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            var px = new int[bmp.Width * bmp.Height];
            try
            {
                for (int y = 0; y < bmp.Height; y++) System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, px, y * bmp.Width, bmp.Width);
            }
            finally
            {
                bmp.UnlockBits(data);
            }
            return px;
        }

        static void WritePixels(Bitmap bmp, int[] px)
        {
            var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < bmp.Height; y++) System.Runtime.InteropServices.Marshal.Copy(px, y * bmp.Width, data.Scan0 + y * data.Stride, bmp.Width);
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }

        /// <summary>
        /// A low mound of earth the headstone stands in: it covers the foot of the base, with a
        /// shadow where stone meets earth, and fades into the dark at its sides.
        /// </summary>
        static void Ground(Graphics g)
        {
            using (var mound = new GraphicsPath())
            {
                mound.AddBezier(-20, 284, 40, 242, 250, 236, 330, 284);
                mound.AddLine(330, 284, 330, H + 10);
                mound.AddLine(330, H + 10, -20, H + 10);
                mound.CloseFigure();
                using (var earth = new LinearGradientBrush(new RectangleF(0, 248, 10, 52), Color.FromArgb(44, 37, 31), Color.FromArgb(16, 13, 11), 90f))
                    g.FillPath(earth, mound);
                using (Bitmap grain = Grain(360, 60, 17)) Textured(g, mound, grain, -20, 246);
                // the base sinks in: a dark seam where it meets the earth
                Region saved = g.Clip;
                g.SetClip(mound, CombineMode.Intersect);
                Glow(g, new RectangleF(30, 244, 230, 22), Color.FromArgb(190, 6, 5, 4));
                g.Clip = saved;
                saved.Dispose();
                // the mound's crest catches a little light, and its ends fade into the dark
                using (var crest = new Pen(Color.FromArgb(40, 150, 136, 120), 1.2f))
                {
                    using (var top = new GraphicsPath())
                    {
                        top.AddBezier(-20, 284, 40, 242, 250, 236, 330, 284);
                        g.DrawPath(crest, top);
                    }
                }
                using (var fade = new LinearGradientBrush(new RectangleF(250, 0, 80, 10), Color.FromArgb(0, 18, 14, 12), Color.FromArgb(255, 18, 14, 12), 0f))
                {
                    g.SetClip(mound, CombineMode.Intersect);
                    g.FillRectangle(fade, 251, 240, 80, 70);
                    g.ResetClip();
                }
            }
        }

        /// <summary>
        /// Low mist around the foot of the headstone: densest on the ground beside it, thinning out
        /// smoothly upward and to the sides over a long way, broken into soft wisps.
        /// </summary>
        static void Mist(Graphics g)
        {
            const int w = 800, h = 130, left = -200, top = 160;
            const float groundX = 145 - left, groundY = 252 - top;
            var rnd = new Random(23);
            float[,] wisps = Lattice(rnd, w / 48 + 3, h / 18 + 3), drift = Lattice(rnd, w / 20 + 3, h / 10 + 3);
            var argb = new int[w * h];
            for (int y = 0; y < h; y++)
            {
                float dy = y - groundY;
                float up = dy < 0 ? (float)Math.Exp(-(dy * dy) / (2 * 38f * 38f)) : (float)Math.Exp(-(dy * dy) / (2 * 16f * 16f));
                for (int x = 0; x < w; x++)
                {
                    float dx = x - groundX;
                    float side = (float)Math.Exp(-(dx * dx) / (2 * 230f * 230f)) * Math.Min(1f, (w - 1 - x) / 140f);  // no hard edge on the right
                    float n = 0.62f + 0.28f * Smooth(wisps, x / 48f, y / 18f) + 0.10f * Smooth(drift, x / 20f, y / 10f);
                    int alpha = (int)(46 * up * side * Math.Max(0f, n));
                    argb[y * w + x] = (Math.Min(255, alpha) << 24) | (170 << 16) | (160 << 8) | 158;
                }
            }
            using (var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                var data = bmp.LockBits(new Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                try
                {
                    for (int y = 0; y < h; y++) System.Runtime.InteropServices.Marshal.Copy(argb, y * w, data.Scan0 + y * data.Stride, w);
                }
                finally
                {
                    bmp.UnlockBits(data);
                }
                g.DrawImage(bmp, left, top, w, h);
            }
        }

        /// <summary>
        /// Text carved into the stone along a circle around (cx, cy): the letters stand on the
        /// circle at radius r, upright at its top, spread evenly with spacing between them.
        /// </summary>
        static void Curved(Graphics g, string family, string text, float px, float cx, float cy, float r, float spacing)
        {
            using (var f = new Font(family, px, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var lit = new SolidBrush(Color.FromArgb(80, 170, 160, 150)))
            using (var cut = new SolidBrush(Color.FromArgb(30, 28, 26)))
            {
                float ascent = Ascent(f), total = spacing * (text.Length - 1);
                var widths = new float[text.Length];
                for (int i = 0; i < text.Length; i++) total += widths[i] = Width(g, text[i].ToString(), f);
                float at = -total / 2;
                for (int i = 0; i < text.Length; i++)
                {
                    float angle = (float)((at + widths[i] / 2) / r * 180 / Math.PI);
                    GraphicsState state = g.Save();
                    g.TranslateTransform(cx, cy);
                    g.RotateTransform(angle);
                    g.TranslateTransform(-widths[i] / 2, -r - ascent);
                    string c = text[i].ToString();
                    g.DrawString(c, f, lit, 1, 1.2f, Typo);
                    g.DrawString(c, f, cut, 0, 0, Typo);
                    g.Restore(state);
                    at += widths[i] + spacing;
                }
            }
        }

        /// <summary>Text cut into the stone and lit with energy from within, centred on cx.</summary>
        static void Energy(Graphics g, string family, string text, float px, float cx, float baseline, Color energy)
        {
            using (var ff = new FontFamily(family))
            using (var path = new GraphicsPath())
            {
                FontStyle style = ff.IsStyleAvailable(FontStyle.Bold) ? FontStyle.Bold : FontStyle.Regular;
                path.AddString(text, ff, (int)style, px, PointF.Empty, Typo);
                float ascent = px * ff.GetCellAscent(style) / ff.GetEmHeight(style);
                RectangleF b = path.GetBounds();
                using (var m = new Matrix())
                {
                    m.Translate(cx - (b.Left + b.Width / 2), baseline - ascent);
                    path.Transform(m);
                }
                b = path.GetBounds();
                // the cut into the stone: a lit lip on its lower edge, a deep shadow on its upper edge,
                // and a dark hollow around the letters, so the light sits down in the groove
                using (var lip = new Pen(Color.FromArgb(70, 190, 180, 168), 3f) { LineJoin = LineJoin.Round })
                {
                    g.TranslateTransform(0.9f, 1.3f);
                    g.DrawPath(lip, path);
                    g.TranslateTransform(-0.9f, -1.3f);
                }
                using (var shade = new Pen(Color.FromArgb(150, 10, 9, 8), 3.5f) { LineJoin = LineJoin.Round })
                {
                    g.TranslateTransform(-0.7f, -1.1f);
                    g.DrawPath(shade, path);
                    g.TranslateTransform(0.7f, 1.1f);
                }
                using (var hollow = new Pen(Color.FromArgb(200, 18, 16, 15), 2.4f) { LineJoin = LineJoin.Round }) g.DrawPath(hollow, path);
                Color core = Mix(energy, Color.White, 0.5f);
                using (var fill = new LinearGradientBrush(RectangleF.Inflate(b, 0, 2), Color.White, core, 90f)) g.FillPath(fill, path);
                using (var rim = new Pen(Mix(energy, Color.White, 0.35f), 1f) { LineJoin = LineJoin.Round }) g.DrawPath(rim, path);
            }
        }

        static Color Mix(Color a, Color b, float t)
        {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        /// <summary>Draws grain over the area inside path, its top left corner at (x, y), pixel for pixel.</summary>
        static void Textured(Graphics g, GraphicsPath path, Bitmap grain, float x, float y)
        {
            Region saved = g.Clip;
            InterpolationMode mode = g.InterpolationMode;
            g.SetClip(path, CombineMode.Intersect);
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.DrawImage(grain, x, y, grain.Width, grain.Height);
            g.InterpolationMode = mode;
            g.Clip = saved;
            saved.Dispose();
        }

        /// <summary>
        /// Weathered stone, as a see-through layer: broad mottling, finer blotches, grain, and the
        /// odd pit or fleck. Lighter spots are white and darker ones black, at an alpha for how
        /// strong they are. The same seed gives the same stone.
        /// </summary>
        static Bitmap Grain(int w, int h, int seed)
        {
            var rnd = new Random(seed);
            float[,] coarse = Lattice(rnd, w / 16 + 3, h / 16 + 3), fine = Lattice(rnd, w / 5 + 3, h / 5 + 3);
            var argb = new int[w * h];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float v = Smooth(coarse, x / 16f, y / 16f) * 26 + Smooth(fine, x / 5f, y / 5f) * 12 + (float)(rnd.NextDouble() * 2 - 1) * 15;
                    double pit = rnd.NextDouble();
                    if (pit < 0.007) v -= 45;
                    else if (pit < 0.010) v += 25;
                    int alpha = Math.Min(90, (int)(Math.Abs(v) * 1.0f));
                    argb[y * w + x] = (alpha << 24) | (v >= 0 ? 0xFFFFFF : 0);
                }
            }
            var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            var data = bmp.LockBits(new Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < h; y++) System.Runtime.InteropServices.Marshal.Copy(argb, y * w, data.Scan0 + y * data.Stride, w);
            }
            finally
            {
                bmp.UnlockBits(data);
            }
            return bmp;
        }

        static float[,] Lattice(Random rnd, int w, int h)
        {
            var l = new float[w, h];
            for (int x = 0; x < w; x++)
            {
                for (int y = 0; y < h; y++) l[x, y] = (float)(rnd.NextDouble() * 2 - 1);
            }
            return l;
        }

        /// <summary>The lattice's values blended smoothly between its points, at (x, y) in lattice units.</summary>
        static float Smooth(float[,] l, float x, float y)
        {
            int x0 = (int)x, y0 = (int)y;
            float tx = x - x0, ty = y - y0;
            tx = tx * tx * (3 - 2 * tx);
            ty = ty * ty * (3 - 2 * ty);
            float top = l[x0, y0] + (l[x0 + 1, y0] - l[x0, y0]) * tx;
            float bottom = l[x0, y0 + 1] + (l[x0 + 1, y0 + 1] - l[x0, y0 + 1]) * tx;
            return top + (bottom - top) * ty;
        }

        /// <summary>A dark plaque with a bronze rim, centred on cx below top, with text in small capitals.</summary>
        /// <summary>
        /// A dark plaque with a bronze rim, centred on cx below top, with text in small capitals:
        /// before, then mark in bold and brighter, then after.
        /// </summary>
        static void Plaque(Graphics g, string family, string before, string mark, string after, float cx, float top, float room)
        {
            // even capitals, all one height (no taller first letter), sized like the small capitals were
            before = before.ToUpperInvariant();
            mark = mark.ToUpperInvariant();
            after = after.ToUpperInvariant();
            float px = 28, big = 1.3f;  // the mark (the level) a size bigger than the words
            Func<float, float> width = size => SmallCapsWidth(g, family, before, size, FontStyle.Regular) + SmallCapsWidth(g, family, mark, size * big, FontStyle.Bold) + SmallCapsWidth(g, family, after, size, FontStyle.Regular);
            while (px > 14 && width(px) > room - 76) px -= 2;
            float text = width(px), w = text + 76, h = 60;
            var r = new RectangleF(cx - w / 2, top, w, h);
            using (var fill = new SolidBrush(Color.FromArgb(230, 26, 18, 15))) g.FillRectangle(fill, r);
            using (var rim = new Pen(Bronze, 2.5f)) g.DrawRectangle(rim, r.X, r.Y, r.Width, r.Height);
            using (var inner = new Pen(BronzeDark, 1.5f)) g.DrawRectangle(inner, r.X + 4, r.Y + 4, r.Width - 8, r.Height - 8);
            using (var cap = new SolidBrush(Bronze))
            {
                foreach (float x in new[] { r.Left, r.Right })
                    g.FillPolygon(cap, new[] { new PointF(x, r.Top + h / 2 - 10), new PointF(x + 10, r.Top + h / 2), new PointF(x, r.Top + h / 2 + 10), new PointF(x - 10, r.Top + h / 2) });
            }
            using (var b = new SolidBrush(Bone))
            using (var hi = new SolidBrush(Highlight))
            {
                // one baseline, with the big figures' capitals centred in the box
                float baseline = top + h / 2 + px * big * 0.34f;
                float x = cx - text / 2;
                Outlined(g, family, before, px, FontStyle.Regular, b, x, baseline);
                x += SmallCapsWidth(g, family, before, px, FontStyle.Regular);
                Outlined(g, family, mark, px * big, FontStyle.Bold, hi, x, baseline);
                x += SmallCapsWidth(g, family, mark, px * big, FontStyle.Bold);
                Outlined(g, family, after, px, FontStyle.Regular, b, x, baseline);
            }
        }

        /// <summary>
        /// Text drawn as its outline, from x with its baseline at baseline. Unlike DrawString it isn't
        /// snapped to the pixel grid, so bold and regular letters side by side keep one baseline.
        /// </summary>
        static void Outlined(Graphics g, string family, string text, float px, FontStyle style, Brush b, float x, float baseline)
        {
            if (text.Length == 0) return;
            using (var ff = new FontFamily(family))
            using (var path = new GraphicsPath())
            {
                float ascent = px * ff.GetCellAscent(style) / ff.GetEmHeight(style);
                path.AddString(text, ff, (int)style, px, new PointF(x, baseline - ascent), Typo);
                g.FillPath(b, path);
            }
        }

        static float Width(Graphics g, string text, Font f)
        {
            return g.MeasureString(text, f, PointF.Empty, Typo).Width;
        }

        // --- text ---------------------------------------------------------------------

        /// <summary>n in Roman numerals (VII for 7), or in digits past 3999.</summary>
        internal static string Roman(int n)
        {
            if (n < 1 || n > 3999) return n.ToString(CultureInfo.InvariantCulture);
            int[] values = { 1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1 };
            string[] signs = { "M", "CM", "D", "CD", "C", "XC", "L", "XL", "X", "IX", "V", "IV", "I" };
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < values.Length; i++)
            {
                while (n >= values[i])
                {
                    sb.Append(signs[i]);
                    n -= values[i];
                }
            }
            return sb.ToString();
        }

        static float Ascent(Font f)
        {
            FontFamily fam = f.FontFamily;
            return f.Size * fam.GetCellAscent(f.Style) / fam.GetEmHeight(f.Style);
        }

        /// <summary>Small capitals: capitals and digits at px, other letters as capitals at 78%.</summary>
        static List<KeyValuePair<string, bool>> Runs(string text)
        {
            var runs = new List<KeyValuePair<string, bool>>();
            var sb = new System.Text.StringBuilder();
            bool? big = null;
            foreach (char c in text)
            {
                bool isBig = !char.IsLower(c);
                if (big.HasValue && big.Value != isBig)
                {
                    runs.Add(new KeyValuePair<string, bool>(sb.ToString(), big.Value));
                    sb.Length = 0;
                }
                big = isBig;
                sb.Append(char.ToUpperInvariant(c));
            }
            if (sb.Length > 0) runs.Add(new KeyValuePair<string, bool>(sb.ToString(), big.Value));
            return runs;
        }

        static float SmallCapsWidth(Graphics g, string family, string text, float px)
        {
            return SmallCapsWidth(g, family, text, px, FontStyle.Regular);
        }

        static float SmallCapsWidth(Graphics g, string family, string text, float px, FontStyle style)
        {
            float w = 0;
            using (var bigF = new Font(family, px, style, GraphicsUnit.Pixel))
            using (var smallF = new Font(family, px * 0.78f, style, GraphicsUnit.Pixel))
            {
                foreach (var run in Runs(text)) w += g.MeasureString(run.Key, run.Value ? bigF : smallF, PointF.Empty, Typo).Width;
            }
            return w;
        }

        /// <summary>Draws text in small capitals with its baseline at y, centred on x (or starting at x).</summary>
        static void DrawSmallCaps(Graphics g, string family, string text, float px, Brush b, float x, float baseline, bool centred)
        {
            DrawSmallCaps(g, family, text, px, b, x, baseline, centred, FontStyle.Regular);
        }

        static void DrawSmallCaps(Graphics g, string family, string text, float px, Brush b, float x, float baseline, bool centred, FontStyle style)
        {
            using (var bigF = new Font(family, px, style, GraphicsUnit.Pixel))
            using (var smallF = new Font(family, px * 0.78f, style, GraphicsUnit.Pixel))
            {
                float at = centred ? x - SmallCapsWidth(g, family, text, px, style) / 2 : x;
                foreach (var run in Runs(text))
                {
                    Font f = run.Value ? bigF : smallF;
                    g.DrawString(run.Key, f, b, at, baseline - Ascent(f), Typo);
                    at += g.MeasureString(run.Key, f, PointF.Empty, Typo).Width;
                }
            }
        }

        static float FitSmallCaps(Graphics g, string family, string text, float px, float width)
        {
            while (px > 14 && SmallCapsWidth(g, family, text, px) > width) px -= 2;
            return px;
        }

        /// <summary>The font at size px, or smaller so the text fits in width.</summary>
        static Font Fit(Graphics g, string family, string text, float px, FontStyle style, float width)
        {
            for (float size = px; ; size -= 2)
            {
                var f = new Font(family, size, style, GraphicsUnit.Pixel);
                if (size <= 14 || g.MeasureString(text, f, PointF.Empty, Typo).Width <= width) return f;
                f.Dispose();
            }
        }
    }
}

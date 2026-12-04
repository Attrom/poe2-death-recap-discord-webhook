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
            GraphicsState saved = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TranslateTransform(x, y);
            g.ScaleTransform(size / 64f, size / 64f);
            string cls = ClassOf(logged);
            Color ring = ColorOf(logged);
            Badge(g, ring, cls == "Druid" ? 0.25f : 0.22f);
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
            if (serif != null) return serif;
            using (var fonts = new InstalledFontCollection())
            {
                foreach (string name in Serifs)
                {
                    foreach (FontFamily f in fonts.Families)
                    {
                        if (string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)) return serif = name;
                    }
                }
            }
            return serif = FontFamily.GenericSerif.Name;
        }

        static void DrawCard(Graphics g, Death d)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            Stone(g);
            Glow(g, new RectangleF(210, 30, 580, 240), Color.FromArgb(120, 160, 18, 18));
            Vignette(g);
            Rail(g, 28);
            Rail(g, 272);
            string family = Serif();
            Headstone(g, d, family);
            Mist(g);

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
                    DrawSmallCaps(g, family, name, px, glow, cx + 3 * (float)Math.Cos(a), 110 + dy + 3 * (float)Math.Sin(a), true);
                }
            }
            using (var shadow = new SolidBrush(Color.FromArgb(210, 0, 0, 0))) DrawSmallCaps(g, family, name, px, shadow, cx + 2, 113 + dy, true);
            using (var red = new SolidBrush(Blood)) DrawSmallCaps(g, family, name, px, red, cx, 110 + dy, true);

            // The level and the zone are the key parts: heavier and brighter than the words around them.
            string level = d.CharLevel.ToString(CultureInfo.InvariantCulture);
            string lead = d.Suicide ? "fell to their own hand in " : "fell in ", zone = GameState.Where(d);
            if (known) Plaque(g, family, "Level ", level, (" " + (d.CharClass ?? "")).TrimEnd(), cx, 132 + dy, room);
            else Plaque(g, family, lead, zone, "", cx, 132 + dy, room);
            if (known)
            {
                float size = 32;
                Font plain, strong;
                while (true)
                {
                    plain = new Font(family, size, FontStyle.Italic, GraphicsUnit.Pixel);
                    strong = new Font(family, size, FontStyle.Italic | FontStyle.Bold, GraphicsUnit.Pixel);
                    if (size <= 14 || Width(g, lead, plain) + Width(g, zone, strong) <= room) break;
                    plain.Dispose();
                    strong.Dispose();
                    size -= 2;
                }
                using (plain)
                using (strong)
                using (var dim = new SolidBrush(BoneDim))
                using (var bright = new SolidBrush(Highlight))
                {
                    float x = cx - (Width(g, lead, plain) + Width(g, zone, strong)) / 2, baseline = 222 + dy;
                    g.DrawString(lead, plain, dim, x, baseline - Ascent(plain), Typo);
                    g.DrawString(zone, strong, bright, x + Width(g, lead, plain), baseline - Ascent(strong), Typo);
                }
            }
        }

        // --- the parts ----------------------------------------------------------------

        static void Stone(Graphics g)
        {
            using (var bg = new SolidBrush(Color.FromArgb(18, 14, 12))) g.FillRectangle(bg, 0, 0, W, H);
            using (var joint = new Pen(Color.FromArgb(40, 32, 27), 2))
            {
                float[][] rows =
                {
                    new float[] { 0, 60, 120, 68, 260, 56, 420, 72, 600, 60, 760, 70, 880, 62 },
                    new float[] { 0, 150, 160, 144, 300, 158, 480, 146, 640, 160, 880, 148 },
                    new float[] { 0, 236, 140, 244, 320, 232, 500, 248, 680, 234, 880, 242 },
                };
                foreach (float[] r in rows)
                {
                    for (int i = 0; i + 3 < r.Length; i += 2) g.DrawLine(joint, r[i], r[i + 1], r[i + 2], r[i + 3]);
                }
                float[] cuts = { 190, 0, 184, 60, 400, 72, 408, 146, 620, 60, 612, 160, 120, 150, 128, 240, 340, 158, 332, 232, 760, 148, 768, 242, 520, 248, 514, 300, 240, 244, 246, 300 };
                for (int i = 0; i + 3 < cuts.Length; i += 4) g.DrawLine(joint, cuts[i], cuts[i + 1], cuts[i + 2], cuts[i + 3]);
            }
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
                    if (Math.Abs(x - Cx) < 40) continue;
                    g.FillPolygon(stud, new[] { new PointF(x, y - 7), new PointF(x + 6, y), new PointF(x, y + 7), new PointF(x - 6, y) });
                    g.FillEllipse(studLight, x - 1.5f, y - 3.5f, 3, 3);
                }
            }
            SmallSkull(g, Cx, y, 13);
        }

        static void SmallSkull(Graphics g, float cx, float cy, float r)
        {
            using (var bone = new SolidBrush(Bone))
            using (var dark = new SolidBrush(Color.FromArgb(30, 22, 18)))
            using (var rim = new Pen(BronzeDark, 2))
            {
                g.FillEllipse(bone, cx - r, cy - r * 1.05f, 2 * r, 1.9f * r);
                g.FillRectangle(bone, cx - r * 0.6f, cy + r * 0.3f, r * 1.2f, r * 0.75f);
                g.DrawEllipse(rim, cx - r, cy - r * 1.05f, 2 * r, 1.9f * r);
                g.FillEllipse(dark, cx - r * 0.62f, cy - r * 0.35f, r * 0.5f, r * 0.55f);
                g.FillEllipse(dark, cx + r * 0.12f, cy - r * 0.35f, r * 0.5f, r * 0.55f);
                g.FillPolygon(dark, new[] { new PointF(cx, cy + r * 0.2f), new PointF(cx - r * 0.15f, cy + r * 0.5f), new PointF(cx + r * 0.15f, cy + r * 0.5f) });
                for (int i = -1; i <= 1; i++) g.FillRectangle(dark, cx + i * r * 0.32f - r * 0.06f, cy + r * 0.72f, r * 0.12f, r * 0.33f);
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
            using (var slabLight = new Pen(Color.FromArgb(78, 73, 67), 1.5f)) g.DrawLine(slabLight, 48, 244.5f, 242, 244.5f);
            // R · I · P carved along the arch, above the class's emblem
            Curved(g, family, "R·I·P", 21, 145, 142, 58, 7);
            Inlay(g, 145, 141, 42.5f, false);
            ClassArt.Draw(g, d.CharClass, 100, 96, 90);
            Inlay(g, 145, 141, 42.5f, true);
            // Which death of the session this is, in Roman numerals, cut into the stone and lit from within.
            if (d.Number > 0) Energy(g, family, Roman(d.Number), 34, 145, 234, ClassArt.ColorOf(d.CharClass));
        }

        /// <summary>
        /// Sets a round emblem (centre cx, cy, radius r) into the stone. Before it is drawn: the
        /// cut around it, shadowed above and lit below. After: a shadow inside its upper edge, and
        /// a slight dimming, so it sits down in the stone instead of on it.
        /// </summary>
        static void Inlay(Graphics g, float cx, float cy, float r, bool after)
        {
            if (!after)
            {
                using (var lip = new Pen(Color.FromArgb(80, 190, 180, 168), 3f)) g.DrawEllipse(lip, cx - r + 1f, cy - r + 1.5f, 2 * r, 2 * r);
                using (var shade = new Pen(Color.FromArgb(170, 10, 9, 8), 4f)) g.DrawEllipse(shade, cx - r - 0.8f, cy - r - 1.2f, 2 * r, 2 * r);
                return;
            }
            using (var circle = new GraphicsPath())
            {
                circle.AddEllipse(cx - r, cy - r, 2 * r, 2 * r);
                Region saved = g.Clip;
                g.SetClip(circle, CombineMode.Intersect);
                using (var dim = new SolidBrush(Color.FromArgb(40, 0, 0, 0))) g.FillEllipse(dim, cx - r, cy - r, 2 * r, 2 * r);
                for (int i = 0; i < 3; i++)
                {
                    using (var inner = new Pen(Color.FromArgb(70 - i * 20, 0, 0, 0), 4f + i * 4))
                        g.DrawEllipse(inner, cx - r + 2.5f, cy - r + 3.5f, 2 * r, 2 * r);
                }
                g.Clip = saved;
                saved.Dispose();
            }
        }

        /// <summary>Low mist drifting around the foot of the headstone.</summary>
        static void Mist(Graphics g)
        {
            float[][] puffs =
            {
                new float[] { 10, 224, 150, 46, 85 },
                new float[] { 96, 234, 190, 42, 95 },
                new float[] { 200, 226, 150, 44, 80 },
                new float[] { 50, 246, 200, 26, 70 },
                new float[] { 300, 238, 170, 36, 45 },
            };
            foreach (float[] m in puffs) Glow(g, new RectangleF(m[0], m[1], m[2], m[3]), Color.FromArgb((int)m[4], 170, 160, 158));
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

        /// <summary>A dark plaque with a bronze rim, centred on cx below top, with text in small capitals.</summary>
        /// <summary>
        /// A dark plaque with a bronze rim, centred on cx below top, with text in small capitals:
        /// before, then mark in bold and brighter, then after.
        /// </summary>
        static void Plaque(Graphics g, string family, string before, string mark, string after, float cx, float top, float room)
        {
            float px = 29;
            Func<float, float> width = size => SmallCapsWidth(g, family, before, size, FontStyle.Regular) + SmallCapsWidth(g, family, mark, size, FontStyle.Bold) + SmallCapsWidth(g, family, after, size, FontStyle.Regular);
            while (px > 14 && width(px) > room - 60) px -= 2;
            float text = width(px), w = text + 60, h = 48;
            var r = new RectangleF(cx - w / 2, top, w, h);
            using (var fill = new SolidBrush(Color.FromArgb(230, 26, 18, 15))) g.FillRectangle(fill, r);
            using (var rim = new Pen(Bronze, 2.5f)) g.DrawRectangle(rim, r.X, r.Y, r.Width, r.Height);
            using (var inner = new Pen(BronzeDark, 1.5f)) g.DrawRectangle(inner, r.X + 4, r.Y + 4, r.Width - 8, r.Height - 8);
            using (var cap = new SolidBrush(Bronze))
            {
                foreach (float x in new[] { r.Left, r.Right })
                    g.FillPolygon(cap, new[] { new PointF(x, r.Top + h / 2 - 9), new PointF(x + 9, r.Top + h / 2), new PointF(x, r.Top + h / 2 + 9), new PointF(x - 9, r.Top + h / 2) });
            }
            using (var b = new SolidBrush(Bone))
            using (var hi = new SolidBrush(Highlight))
            {
                float x = cx - text / 2;
                DrawSmallCaps(g, family, before, px, b, x, top + 34, false);
                x += SmallCapsWidth(g, family, before, px, FontStyle.Regular);
                DrawSmallCaps(g, family, mark, px, hi, x, top + 34, false, FontStyle.Bold);
                x += SmallCapsWidth(g, family, mark, px, FontStyle.Bold);
                DrawSmallCaps(g, family, after, px, b, x, top + 34, false);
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

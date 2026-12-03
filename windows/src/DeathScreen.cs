using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace DeathRecapPoster
{
    /// <summary>A grayscale picture (0 to 255 per pixel) for comparing parts of screenshots.</summary>
    internal sealed class GrayImage
    {
        public readonly int Width;
        public readonly int Height;
        public readonly float[] Px;

        public GrayImage(int width, int height)
        {
            if (width <= 0 || height <= 0) throw new ArgumentException("empty picture");
            Width = width;
            Height = height;
            Px = new float[width * height];
        }

        /// <summary>Part of a bitmap in gray. part is in the bitmap's pixels and is cut to fit it.</summary>
        public static GrayImage FromBitmap(Bitmap bmp, Rectangle part)
        {
            part.Intersect(new Rectangle(0, 0, bmp.Width, bmp.Height));
            if (part.Width <= 0 || part.Height <= 0) throw new ArgumentException("the part is outside the picture");
            var g = new GrayImage(part.Width, part.Height);
            BitmapData data = bmp.LockBits(part, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var row = new byte[part.Width * 4];
                for (int y = 0; y < part.Height; y++)
                {
                    Marshal.Copy(new IntPtr(data.Scan0.ToInt64() + (long)y * data.Stride), row, 0, row.Length);
                    int o = y * part.Width;
                    for (int x = 0; x < part.Width; x++)
                    {
                        int i = x * 4; // blue, green, red, alpha
                        g.Px[o + x] = 0.114f * row[i] + 0.587f * row[i + 1] + 0.299f * row[i + 2];
                    }
                }
            }
            finally
            {
                bmp.UnlockBits(data);
            }
            return g;
        }

        public static GrayImage FromBitmap(Bitmap bmp)
        {
            return FromBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
        }

        /// <summary>A copy of part of this picture (part inside it).</summary>
        public GrayImage Crop(Rectangle part)
        {
            if (part.X == 0 && part.Y == 0 && part.Width == Width && part.Height == Height) return this;
            if (part.X < 0 || part.Y < 0 || part.Right > Width || part.Bottom > Height) throw new ArgumentException("the part is outside the picture");
            var g = new GrayImage(part.Width, part.Height);
            for (int y = 0; y < part.Height; y++) Array.Copy(Px, (part.Y + y) * Width + part.X, g.Px, y * part.Width, part.Width);
            return g;
        }

        /// <summary>This picture at another size: averaged when shrinking, interpolated when growing.</summary>
        public GrayImage Resize(int width, int height)
        {
            if (width == Width && height == Height) return this;
            var across = new GrayImage(width, Height);
            for (int y = 0; y < Height; y++) Resample(Px, y * Width, 1, Width, across.Px, y * width, 1, width);
            var result = new GrayImage(width, height);
            for (int x = 0; x < width; x++) Resample(across.Px, x, width, Height, result.Px, x, width, height);
            return result;
        }

        /// <summary>n values (from s0, every ss) to m values (from d0, every ds).</summary>
        static void Resample(float[] src, int s0, int ss, int n, float[] dst, int d0, int ds, int m)
        {
            double scale = n / (double)m;
            for (int j = 0; j < m; j++)
            {
                double v;
                if (scale > 1)
                {
                    // Shrinking: the average of the source values this one covers.
                    double a = j * scale, b = Math.Min(n, a + scale), sum = 0;
                    for (int i = (int)a; i < b; i++)
                    {
                        double w = Math.Min(i + 1, b) - Math.Max(i, a);
                        if (w > 0) sum += w * src[s0 + i * ss];
                    }
                    v = sum / (b - a);
                }
                else
                {
                    // Growing: between the two nearest source values.
                    double c = Math.Max(0, (j + 0.5) * scale - 0.5);
                    int i = (int)c;
                    if (i >= n - 1) v = src[s0 + (n - 1) * ss];
                    else
                    {
                        double t = c - i;
                        v = src[s0 + i * ss] * (1 - t) + src[s0 + (i + 1) * ss] * t;
                    }
                }
                dst[d0 + j * ds] = (float)v;
            }
        }
    }

    /// <summary>
    /// A text the game always draws the same way, recognized by its picture. The picture and
    /// where it is were taken from a 2000 x 1125 frame of the game (DeathScreen.RefWidth and RefHeight).
    /// </summary>
    internal sealed class ScreenMark
    {
        public readonly string Name;
        public readonly string Resource;
        /// <summary>Where the picture is on the reference frame, in its pixels.</summary>
        public readonly Rectangle Where;
        readonly Lazy<GrayImage> picture;

        public ScreenMark(string name, string resource, Rectangle where)
        {
            Name = name;
            Resource = resource;
            Where = where;
            picture = new Lazy<GrayImage>(() =>
            {
                using (Bitmap bmp = LoadBitmap())
                {
                    if (bmp.Width != Where.Width || bmp.Height != Where.Height) throw new InvalidOperationException("the picture of " + Name + " has the wrong size");
                    return GrayImage.FromBitmap(bmp);
                }
            });
        }

        /// <summary>The picture in gray. Loaded once, then shared (it's never changed).</summary>
        public GrayImage Picture
        {
            get { return picture.Value; }
        }

        /// <summary>The picture as it's built into the app. The caller disposes it.</summary>
        public Bitmap LoadBitmap()
        {
            using (Stream s = typeof(ScreenMark).Assembly.GetManifestResourceStream("DeathRecapPoster.res." + Resource))
            {
                if (s == null) throw new InvalidOperationException("the picture of " + Name + " is missing from the app");
                using (var img = Image.FromStream(s))
                {
                    return new Bitmap(img);
                }
            }
        }
    }

    /// <summary>Where a mark was found on a screenshot, and how alike it is there.</summary>
    internal sealed class MarkMatch
    {
        /// <summary>
        /// The best likeness found, from -1 to 1 (1: the same picture). -1: nothing to compare
        /// with (the window is too small, or that part of the screenshot is plain, as when it's black).
        /// </summary>
        public double Score = -1;
        /// <summary>The mark's size on the screenshot compared with the reference frame.</summary>
        public double Scale;
        /// <summary>Where it was found, in the screenshot's pixels.</summary>
        public RectangleF Found;

        public bool Seen
        {
            get { return Score >= DeathScreen.Threshold; }
        }

        /// <summary>Not there, but too much like its picture to be sure (partly covered?).</summary>
        public bool HalfSeen
        {
            get { return !Seen && Score >= DeathScreen.UnsureFrom; }
        }

        /// <summary>There was nothing to compare it with: a plain (e.g. black) screenshot.</summary>
        public bool Blank
        {
            get { return Score <= -1; }
        }
    }

    /// <summary>What a screenshot taken after a click on the death screen shows.</summary>
    internal enum DeathView
    {
        /// <summary>Neither text: you resurrected (or the death screen isn't up yet).</summary>
        Neither,
        /// <summary>The death screen with the red YOU HAVE DIED: the click wasn't on the Death Summary button.</summary>
        YouHaveDied,
        /// <summary>The Death Summary panel is open.</summary>
        Summary,
        /// <summary>
        /// Can't tell: the screenshot is blank (the game in exclusive fullscreen?), or a text is
        /// half like its picture (partly covered?). Nothing is concluded from it.
        /// </summary>
        Unclear,
    }

    /// <summary>One screenshot of the death screen and what it shows.</summary>
    internal sealed class DeathScreenShot : IDisposable
    {
        public DeathView View;
        public MarkMatch Summary = new MarkMatch();
        public MarkMatch Died = new MarkMatch();
        /// <summary>Where the Death Summary panel is on the screenshot (only when it's open).</summary>
        public Rectangle PanelArea;
        /// <summary>The Death Summary panel, ready to post (only when it's open).</summary>
        public Bitmap Image;
        /// <summary>The whole screenshot, smaller, when asked for (to show it in the window).</summary>
        public Bitmap Screen;

        /// <summary>The screenshot is plain (e.g. black): nothing could be compared.</summary>
        public bool Blank
        {
            get { return Summary.Blank && Died.Blank; }
        }

        public string Describe()
        {
            string what;
            if (View == DeathView.Summary) what = "the Death Summary is open";
            else if (View == DeathView.YouHaveDied) what = "still on the death screen";
            else if (View == DeathView.Neither) what = "neither";
            else if (Blank) what = "can't tell, the screenshot is blank";
            else what = "can't tell, a text is only partly like its picture";
            return "DEATH SUMMARY " + Likeness(Summary.Score) + ", YOU HAVE DIED " + Likeness(Died.Score) +
                   " (" + Likeness(DeathScreen.Threshold) + " needed): " + what;
        }

        public static string Likeness(double score)
        {
            return Math.Max(0, score).ToString("0.00", CultureInfo.InvariantCulture);
        }

        public void Dispose()
        {
            if (Image != null) Image.Dispose();
            Image = null;
            if (Screen != null) Screen.Dispose();
            Screen = null;
        }
    }

    /// <summary>
    /// Tells from a screenshot of the game whether the Death Summary is open, the death screen
    /// ("YOU HAVE DIED") is still up, or neither (you resurrected). Two texts the game always
    /// draws the same way are looked for: the panel's title DEATH SUMMARY and the red YOU HAVE
    /// DIED. Their pictures come with the app. The game's interface grows with the window's
    /// height and is centered, so each text is looked for where it should be at a range of sizes
    /// (also for other aspect ratios and the game's interface scale), in gray and scaled down, so
    /// brightness and small shifts don't matter. One screenshot is all it needs.
    /// </summary>
    internal static class DeathScreen
    {
        public const int RefWidth = 2000;
        public const int RefHeight = 1125;

        /// <summary>How alike a text must be to its picture to count as there: 1 is the same picture, 0 unrelated.</summary>
        public const double Threshold = 0.7;

        /// <summary>
        /// Below Threshold but at least this alike, a text may be there but partly covered, so
        /// nothing is concluded (DeathView.Unclear). Texts that aren't there stay far below it.
        /// </summary>
        public const double UnsureFrom = 0.55;

        public static readonly ScreenMark SummaryTitle = new ScreenMark("DEATH SUMMARY", "death-summary.png", new Rectangle(898, 370, 202, 28));
        public static readonly ScreenMark YouHaveDied = new ScreenMark("YOU HAVE DIED", "you-have-died.png", new Rectangle(841, 747, 323, 39));

        /// <summary>
        /// The Death Summary panel on the reference frame, with a margin (its size is only known
        /// to about 1%, so its edges aren't cut off): what's posted.
        /// </summary>
        public static readonly Rectangle PanelRef = new Rectangle(626, 336, 748, 480);

        /// <summary>
        /// The game's Death Screen Visibility box and its label, under the death screen, on the
        /// reference frame. It hides the death screen while you're still dead, so a screenshot
        /// after a click on it shows neither text, although you didn't resurrect.
        /// </summary>
        public static readonly Rectangle VisibilityBoxRef = new Rectangle(893, 1073, 220, 33);

        /// <summary>
        /// Whether a click at p, in a game window of this size, may have been on the Death Screen
        /// Visibility box: at any interface size looked for, kept at the bottom (above the game's
        /// bar there) or in the middle like the death screen, give or take a few pixels.
        /// </summary>
        public static bool OnVisibilityBox(Point p, Size window)
        {
            Rectangle w = VisibilityBoxRef;
            const double Margin = 4;
            foreach (double s in Sizes(window.Width, window.Height))
            {
                double left = window.Width / 2.0 + (w.Left - RefWidth / 2.0) * s;
                double right = window.Width / 2.0 + (w.Right - RefWidth / 2.0) * s;
                if (p.X < left - Margin || p.X > right + Margin) continue;
                foreach (double y0 in new[] { window.Height / 2.0 - RefHeight / 2.0 * s, window.Height - RefHeight * s })
                {
                    if (p.Y >= y0 + w.Top * s - Margin && p.Y <= y0 + w.Bottom * s + Margin) return true;
                }
            }
            return false;
        }

        // The interface's size compared with the reference frame's, at the window's height:
        // this much smaller or bigger is still found (the game's interface scale, other aspect ratios).
        const double MinSize = 0.8;
        const double MaxSize = 1.25;
        const double SizeStep = 1.06;
        // A text is first looked for with its picture this many pixels wide, at sizes SizeStep
        // apart. The best spots are looked at again sharper (the picture at most FineWidth pixels
        // wide) at sizes in between, and the best of those once more (at most FinalWidth wide).
        const int RoughWidth = 80;
        const int FineWidth = 160;
        const int FinalWidth = 320;
        const int Candidates = 3;
        static readonly double[] FineSizes = { 0.97, 0.985, 1, 1.015, 1.03 };
        static readonly double[] FinalSizes = { 0.99, 0.995, 1, 1.005, 1.01 };

        /// <summary>
        /// Takes one screenshot of the game window and tells what it shows. capture(area, maxWidth)
        /// copies that area of the screen (maxWidth 0: full size). The Death Summary panel, if open,
        /// is cut out to post, at most maxImageWidth wide. keepScreen keeps a small copy of the whole picture.
        /// </summary>
        public static DeathScreenShot Take(Func<Rectangle, int, Bitmap> capture, Rectangle client, int maxImageWidth, bool keepScreen)
        {
            if (client.Width <= 0 || client.Height <= 0) throw new InvalidOperationException("the game window has no size");
            Bitmap full = capture(client, 0);
            try
            {
                if (full.Width != client.Width || full.Height != client.Height) throw new InvalidOperationException("the screenshot has the wrong size");
                return Analyze(full, maxImageWidth, keepScreen);
            }
            finally
            {
                full.Dispose();
            }
        }

        /// <summary>What a picture of the whole game window shows. The picture isn't changed or kept.</summary>
        public static DeathScreenShot Analyze(Bitmap screen, int maxImageWidth, bool keepScreen)
        {
            var shot = new DeathScreenShot();
            try
            {
                shot.Summary = Find(SummaryTitle, screen);
                shot.Died = Find(YouHaveDied, screen);
                // The panel covers YOU HAVE DIED, so if both seem to be there, the title is trusted.
                if (shot.Summary.Seen) shot.View = DeathView.Summary;
                else if (shot.Died.Seen) shot.View = DeathView.YouHaveDied;
                else if (shot.Blank || shot.Summary.HalfSeen || shot.Died.HalfSeen) shot.View = DeathView.Unclear;
                else shot.View = DeathView.Neither;
                if (shot.View == DeathView.Summary)
                {
                    shot.PanelArea = PanelArea(shot.Summary, screen.Size);
                    shot.Image = ScreenCapture.ScaleDown(ScreenCapture.Crop(screen, shot.PanelArea), maxImageWidth);
                }
                if (keepScreen) shot.Screen = ScreenCapture.ScaleDown(ScreenCapture.Crop(screen, new Rectangle(Point.Empty, screen.Size)), 1600);
                return shot;
            }
            catch
            {
                shot.Dispose();
                throw;
            }
        }

        /// <summary>The Death Summary panel on the screenshot, from where its title was found.</summary>
        public static Rectangle PanelArea(MarkMatch title, Size screen)
        {
            double s = title.Scale;
            Rectangle t = SummaryTitle.Where;
            int left = (int)Math.Round(title.Found.X + (PanelRef.Left - t.X) * s);
            int top = (int)Math.Round(title.Found.Y + (PanelRef.Top - t.Y) * s);
            int right = (int)Math.Round(title.Found.X + (PanelRef.Right - t.X) * s);
            int bottom = (int)Math.Round(title.Found.Y + (PanelRef.Bottom - t.Y) * s);
            Rectangle r = Rectangle.FromLTRB(left, top, right, bottom);
            r.Intersect(new Rectangle(Point.Empty, screen));
            if (r.Width <= 0 || r.Height <= 0) throw new InvalidOperationException("the Death Summary panel is outside the screenshot");
            return r;
        }

        /// <summary>The sizes the interface is looked for at, compared with the reference frame.</summary>
        public static List<double> Sizes(int width, int height)
        {
            double byHeight = height / (double)RefHeight, byWidth = width / (double)RefWidth;
            // Narrower than 16:9, the interface may follow the width instead.
            double lo = MinSize * Math.Min(byHeight, byWidth), hi = MaxSize * byHeight;
            int n = Math.Max(1, (int)Math.Ceiling(Math.Log(hi / lo) / Math.Log(SizeStep)));
            var sizes = new List<double>();
            for (int i = 0; i <= n; i++) sizes.Add(lo * Math.Pow(hi / lo, i / (double)n));
            return sizes;
        }

        /// <summary>
        /// Where a mark is looked for when the interface has size s: centered across, and from
        /// the top, the middle or the bottom (wherever the game keeps it when the size isn't the
        /// window's own), give or take a little. One area per place, joined where they overlap;
        /// none where it can't be.
        /// </summary>
        public static List<Rectangle> SearchAreas(ScreenMark mark, double s, int width, int height)
        {
            Rectangle w = mark.Where;
            double tw = w.Width * s, th = w.Height * s;
            double cx = width / 2.0 + (w.X + w.Width / 2.0 - RefWidth / 2.0) * s;
            double cy = w.Y + w.Height / 2.0;
            var ys = new List<double> { cy * s, height / 2.0 + (cy - RefHeight / 2.0) * s, height - (RefHeight - cy) * s };
            ys.Sort();
            double mx = Math.Max(8, width * 0.03), my = Math.Max(8, height * 0.04);
            var screen = new Rectangle(0, 0, width, height);
            var areas = new List<Rectangle>();
            double top = ys[0], bottom = ys[0];
            for (int i = 1; i <= ys.Count; i++)
            {
                if (i < ys.Count && ys[i] - bottom <= th + 2 * my)
                {
                    bottom = ys[i];
                    continue;
                }
                Rectangle r = Rectangle.FromLTRB((int)Math.Floor(cx - tw / 2 - mx), (int)Math.Floor(top - th / 2 - my),
                                                 (int)Math.Ceiling(cx + tw / 2 + mx), (int)Math.Ceiling(bottom + th / 2 + my));
                r.Intersect(screen);
                if (r.Width >= tw && r.Height >= th) areas.Add(r);
                if (i < ys.Count) top = bottom = ys[i];
            }
            return areas;
        }

        sealed class Spot
        {
            public double Score;
            public double Scale;
            public double X, Y;   // top left, in the screenshot's pixels
            public double Step;   // screenshot pixels per pixel searched
        }

        /// <summary>Where the mark looks most like its picture on the screenshot, and how alike.</summary>
        public static MarkMatch Find(ScreenMark mark, Bitmap screen)
        {
            GrayImage picture = mark.Picture;
            int width = screen.Width, height = screen.Height;
            var places = new List<KeyValuePair<double, Rectangle>>();
            Rectangle all = Rectangle.Empty;
            foreach (double s in Sizes(width, height))
            {
                foreach (Rectangle a in SearchAreas(mark, s, width, height))
                {
                    places.Add(new KeyValuePair<double, Rectangle>(s, a));
                    all = all.IsEmpty ? a : Rectangle.Union(all, a);
                }
            }
            var result = new MarkMatch();
            if (all.IsEmpty) return result;
            GrayImage gray = GrayImage.FromBitmap(screen, all);

            // A rough look at every size and place; a sharper one at the best spots, at sizes in
            // between; and a last, sharper still, around the best of those.
            var spots = new List<Spot>();
            foreach (KeyValuePair<double, Rectangle> place in places)
            {
                Spot spot = Search(picture, gray, all, place.Value, place.Key, RoughWidth);
                if (spot != null) spots.Add(spot);
            }
            spots.Sort((a, b) => b.Score.CompareTo(a.Score));
            Spot best = null;
            for (int k = 0; k < Math.Min(Candidates, spots.Count); k++)
            {
                foreach (double f in FineSizes)
                {
                    Spot sharp = Around(picture, gray, all, spots[k], spots[k].Scale * f, FineWidth, 0.03);
                    if (sharp != null && (best == null || sharp.Score > best.Score)) best = sharp;
                }
            }
            if (best == null) return result;
            Spot fine = best;
            foreach (double f in FinalSizes)
            {
                Spot sharp = Around(picture, gray, all, fine, fine.Scale * f, FinalWidth, 0);
                if (sharp != null && sharp.Score > best.Score) best = sharp;
            }
            result.Score = best.Score;
            result.Scale = best.Scale;
            result.Found = new RectangleF((float)best.X, (float)best.Y, (float)(picture.Width * best.Scale), (float)(picture.Height * best.Scale));
            return result;
        }

        /// <summary>
        /// The best spot for the picture at size s close to an earlier spot (within two of its
        /// steps, and grow times the picture's width), with the picture at most maxWidth wide.
        /// </summary>
        static Spot Around(GrayImage picture, GrayImage gray, Rectangle grayArea, Spot from, double s, int maxWidth, double grow)
        {
            double tw = picture.Width * s, th = picture.Height * s;
            int reach = (int)Math.Ceiling(2 * from.Step + 2 + tw * grow);
            var near = new Rectangle((int)Math.Floor(from.X) - reach, (int)Math.Floor(from.Y) - reach,
                                     (int)Math.Ceiling(tw) + 2 * reach, (int)Math.Ceiling(th) + 2 * reach);
            near.Intersect(grayArea);
            return Search(picture, gray, grayArea, near, s, maxWidth);
        }

        /// <summary>
        /// The best spot for the picture at size s inside area (screenshot pixels; gray covers
        /// grayArea), with the picture scaled to at most maxWidth pixels wide. Null if it doesn't fit.
        /// </summary>
        static Spot Search(GrayImage picture, GrayImage gray, Rectangle grayArea, Rectangle area, double s, int maxWidth)
        {
            double tw = picture.Width * s, th = picture.Height * s;
            if (tw < 8 || th < 4 || area.Width < tw || area.Height < th) return null;
            double f = Math.Min(1.0, maxWidth / tw);
            int w = Math.Max(4, (int)Math.Round(tw * f)), h = Math.Max(3, (int)Math.Round(th * f));
            // The area is scaled exactly like the picture (whose size was rounded to whole pixels).
            double fx = w / tw, fy = h / th;
            int sw = (int)Math.Round(area.Width * fx), sh = (int)Math.Round(area.Height * fy);
            if (sw < w || sh < h) return null;
            GrayImage part = gray.Crop(new Rectangle(area.X - grayArea.X, area.Y - grayArea.Y, area.Width, area.Height)).Resize(sw, sh);
            Point at;
            double score = BestMatch(picture.Resize(w, h), part, out at);
            if (score <= -1) return null;
            var spot = new Spot();
            spot.Score = score;
            spot.Scale = s;
            spot.X = area.X + at.X * area.Width / (double)sw;
            spot.Y = area.Y + at.Y * area.Height / (double)sh;
            spot.Step = area.Width / (double)sw;
            return spot;
        }

        /// <summary>
        /// The highest normalized cross-correlation of t at a position inside s (-1 if there's no
        /// spot to compare), and where.
        /// </summary>
        public static double BestMatch(GrayImage t, GrayImage s, out Point at)
        {
            at = Point.Empty;
            int n = t.Px.Length;
            double mean = 0;
            foreach (float v in t.Px) mean += v;
            mean /= n;
            var tc = new double[n];
            double tss = 0;
            for (int i = 0; i < n; i++)
            {
                tc[i] = t.Px[i] - mean;
                tss += tc[i] * tc[i];
            }
            if (tss < 1e-6) return 0;
            double best = -1;
            for (int oy = 0; oy <= s.Height - t.Height; oy++)
            {
                for (int ox = 0; ox <= s.Width - t.Width; ox++)
                {
                    double sum = 0, sum2 = 0, cross = 0;
                    for (int y = 0; y < t.Height; y++)
                    {
                        int so = (oy + y) * s.Width + ox, to = y * t.Width;
                        for (int x = 0; x < t.Width; x++)
                        {
                            double v = s.Px[so + x];
                            sum += v;
                            sum2 += v * v;
                            cross += v * tc[to + x];
                        }
                    }
                    double sss = sum2 - sum * sum / n;
                    if (sss < 1e-6) continue; // a plain spot is never a match
                    double ncc = cross / Math.Sqrt(tss * sss);
                    if (ncc > best)
                    {
                        best = ncc;
                        at = new Point(ox, oy);
                    }
                }
            }
            return best;
        }
    }
}

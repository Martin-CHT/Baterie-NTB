using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TokBaterie
{
    static class PowerBadge
    {
        internal static readonly Color Green = Color.FromArgb(0, 110, 67);
        internal static readonly Color Red = Color.FromArgb(182, 29, 47);
        static readonly CultureInfo Czech = CultureInfo.GetCultureInfo("cs-CZ");

        public static string Compact(double? watts)
        {
            if (!watts.HasValue || double.IsNaN(watts.Value) || double.IsInfinity(watts.Value)) return "—";
            double value = Math.Abs(watts.Value);
            if (value < 0.05) return "0";
            string sign = watts.Value < 0 ? "−" : "+";
            if (value < 1) return sign + value.ToString("0.#", Czech);
            if (value >= 999.5) return sign + (value / 1000).ToString("0.#", Czech) + "k";
            return sign + Math.Round(value, MidpointRounding.AwayFromZero).ToString("0", Czech);
        }

        public static Color ColorFor(double? watts)
        {
            if (watts >= 0.05) return Green;
            if (watts <= -0.05) return Red;
            return Color.FromArgb(62, 79, 106);
        }

        public static Icon NumberIcon(double? watts, int side) { return NumberIcon(watts, side, Compact(watts)); }

        public static Icon NumberIcon(double? watts, int side, string badgeText)
        {
            using (var bitmap = new Bitmap(side, side, PixelFormat.Format32bppArgb))
            using (var graphics = Graphics.FromImage(bitmap))
            using (var ink = new SolidBrush(ColorFor(watts)))
            using (var outline = new Pen(ColorFor(watts), Math.Max(0.7f, side / 24f)))
            using (var format = new StringFormat(StringFormat.GenericTypographic))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                var background = new RectangleF(side * 0.04f, side * 0.11f, side * 0.92f, side * 0.78f);
                graphics.FillRectangle(Brushes.White, background);
                graphics.DrawRectangle(outline, background.X, background.Y, background.Width, background.Height);
                string text = badgeText;
                bool signed = text.StartsWith("+", StringComparison.Ordinal) || text.StartsWith("−", StringComparison.Ordinal);
                var textArea = new RectangleF(side * 0.05f, 0, side * 0.90f, side);
                if (signed)
                {
                    using (var sign = new Pen(ColorFor(watts), Math.Max(1f, side * 0.075f)))
                    {
                        graphics.DrawLine(sign, side * 0.12f, side * 0.50f, side * 0.28f, side * 0.50f);
                        if (text[0] == '+')
                            graphics.DrawLine(sign, side * 0.20f, side * 0.42f, side * 0.20f, side * 0.58f);
                    }
                    text = text.Substring(1);
                    textArea = new RectangleF(side * 0.34f, 0, side * 0.59f, side);
                }
                format.Alignment = StringAlignment.Center;
                format.LineAlignment = StringAlignment.Center;
                format.FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip;
                float size = side * 0.70f;
                using (var probe = new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Pixel))
                {
                    float measuredWidth = graphics.MeasureString(text, probe, int.MaxValue, format).Width;
                    if (measuredWidth > textArea.Width * 0.92f) size *= textArea.Width * 0.92f / measuredWidth;
                }
                using (var font = new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Pixel))
                    graphics.DrawString(text, font, ink, textArea, format);
                return CopyIcon(bitmap);
            }
        }

        public static Icon AppIcon()
        {
            const int size = 32;
            using (var image = new Bitmap(size, size, PixelFormat.Format32bppArgb))
            using (var graphics = Graphics.FromImage(image))
            using (var fill = new SolidBrush(MonitorForm.Blue))
            using (var outline = new Pen(Color.White, 1.4f))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.FillRectangle(fill, 2, 7, 25, 18);
                graphics.FillRectangle(fill, 27, 12, 4, 8);
                graphics.DrawRectangle(outline, 2, 7, 25, 18);
                graphics.FillPolygon(Brushes.White, new[]
                {
                    new Point(15, 9), new Point(8, 17), new Point(14, 17),
                    new Point(12, 23), new Point(20, 14), new Point(14, 14)
                });
                return CopyIcon(image);
            }
        }

        static Icon CopyIcon(Bitmap bitmap)
        {
            IntPtr handle = bitmap.GetHicon();
            try
            {
                using (Icon borrowed = Icon.FromHandle(handle)) return (Icon)borrowed.Clone();
            }
            finally { DestroyIcon(handle); }
        }

        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr handle);
    }

    sealed class ShellPresentation : IDisposable
    {
        public const int ThumbnailMessage = 0x0323;
        public const int PreviewMessage = 0x0326;
        public static readonly int TaskbarButtonCreated = RegisterWindowMessage("TaskbarButtonCreated");
        const int ForceIconicRepresentation = 7;
        const int HasIconicBitmap = 10;
        readonly Icon baseIcon = PowerBadge.AppIcon();
        ITaskbarList3 taskbar;
        Icon overlay;
        string overlayKey;
        string title, percentText;
        double? watts, percent;
        bool estimated, ready;

        public Icon MainIcon { get { return baseIcon; } }
        public string Title { get { return title ?? "Tok baterie"; } }
        public bool OverlayAvailable { get; private set; }
        public int ThumbnailResult { get; private set; }
        public int OverlayResult { get; private set; }

        public bool Attach(IntPtr window)
        {
            if (window == IntPtr.Zero) return false;
            int enabled = 1;
            return DwmSetWindowAttribute(window, ForceIconicRepresentation, ref enabled, sizeof(int)) == 0 &&
                DwmSetWindowAttribute(window, HasIconicBitmap, ref enabled, sizeof(int)) == 0;
        }

        public bool SetTaskbarReady(IntPtr window)
        {
            ready = true;
            if (taskbar == null)
            {
                try
                {
                    taskbar = (ITaskbarList3)new TaskbarList();
                    if (taskbar.HrInit() < 0) ReleaseTaskbar();
                }
                catch (COMException) { ReleaseTaskbar(); }
                catch (InvalidCastException) { ReleaseTaskbar(); }
            }
            return Apply(window, true, true);
        }

        public void Detach()
        {
            ready = false;
            OverlayAvailable = false;
        }

        public void UseDefaultThumbnail(IntPtr window)
        {
            int disabled = 0;
            DwmSetWindowAttribute(window, ForceIconicRepresentation, ref disabled, sizeof(int));
            DwmSetWindowAttribute(window, HasIconicBitmap, ref disabled, sizeof(int));
        }

        public void Update(IntPtr window, double? current, double? level, bool fromEstimate) { Update(window, current, level, fromEstimate, PowerBadge.Compact(current)); }

        public void Update(IntPtr window, double? current, double? level, bool fromEstimate, string badgeText)
        {
            string nextTitle = "Tok baterie  ·  " + (fromEstimate ? "≈ " : "") + Forecast.Watts(current);
            string nextPercent = Forecast.Percent(level);
            bool changed = title != nextTitle || percentText != nextPercent;
            title = nextTitle;
            percentText = nextPercent;
            watts = current;
            percent = level;
            estimated = fromEstimate;
            string key = badgeText + ":" + PowerBadge.ColorFor(current).ToArgb();
            bool changedOverlay = key != overlayKey;
            if (changedOverlay)
            {
                Icon old = overlay;
                overlay = PowerBadge.NumberIcon(current, 16, badgeText);
                overlayKey = key;
                if (old != null) old.Dispose();
            }
            if (window != IntPtr.Zero && changed) DwmInvalidateIconicBitmaps(window);
            if (changed || changedOverlay) Apply(window, changedOverlay, changed);
        }

        bool Apply(IntPtr window, bool applyOverlay, bool applyTooltip)
        {
            if (!ready || taskbar == null || window == IntPtr.Zero) return false;
            try
            {
                if (applyOverlay)
                {
                    OverlayResult = taskbar.SetOverlayIcon(window, overlay == null ? IntPtr.Zero : overlay.Handle, Title);
                    OverlayAvailable = OverlayResult == 0;
                }
                int tooltipResult = applyTooltip ? taskbar.SetThumbnailTooltip(window, Title + "  ·  " + (percentText ?? Forecast.Missing)) : 0;
                return OverlayAvailable && tooltipResult == 0;
            }
            catch (COMException) { ReleaseTaskbar(); }
            return false;
        }

        public bool SupplyThumbnail(IntPtr window, Size maximum, bool live)
        {
            if (maximum.Width < 1 || maximum.Height < 1) return false;
            using (Bitmap image = CreatePreview(maximum))
            {
                IntPtr bitmap = ToDib(image);
                if (bitmap == IntPtr.Zero) return false;
                try
                {
                    ThumbnailResult = live ? DwmSetIconicLivePreviewBitmap(window, bitmap, IntPtr.Zero, 0)
                        : DwmSetIconicThumbnail(window, bitmap, 0);
                    return ThumbnailResult == 0;
                }
                finally { DeleteObject(bitmap); }
            }
        }

        static IntPtr ToDib(Bitmap image)
        {
            var header = new DibHeader
            {
                Size = Marshal.SizeOf(typeof(DibHeader)), Width = image.Width, Height = -image.Height,
                Planes = 1, BitCount = 32
            };
            IntPtr pixels;
            IntPtr handle = CreateDIBSection(IntPtr.Zero, ref header, 0, out pixels, IntPtr.Zero, 0);
            if (handle == IntPtr.Zero) return IntPtr.Zero;
            try
            {
                BitmapData data = image.LockBits(new Rectangle(0, 0, image.Width, image.Height),
                    ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    int rowLength = image.Width * 4;
                    byte[] row = new byte[rowLength];
                    for (int y = 0; y < image.Height; y++)
                    {
                        Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, rowLength);
                        Marshal.Copy(row, 0, IntPtr.Add(pixels, y * rowLength), rowLength);
                    }
                }
                finally { image.UnlockBits(data); }
                return handle;
            }
            catch
            {
                DeleteObject(handle);
                throw;
            }
        }

        public Bitmap CreatePreview(Size maximum)
        {
            int width = Math.Max(1, Math.Min(800, maximum.Width));
            int height = Math.Max(1, Math.Min(maximum.Height, (int)Math.Round(width * 0.53)));
            var image = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using (var graphics = Graphics.FromImage(image))
            using (var foreground = new SolidBrush(PowerBadge.ColorFor(watts)))
            using (var normal = new SolidBrush(MonitorForm.Ink))
            using (var accent = new SolidBrush(MonitorForm.Border))
            using (var titleFont = new Font("Segoe UI", Math.Max(1, height * 0.12f), FontStyle.Bold, GraphicsUnit.Pixel))
            using (var valueFont = new Font("Segoe UI", Math.Max(1, height * 0.34f), FontStyle.Bold, GraphicsUnit.Pixel))
            using (var detailFont = new Font("Segoe UI", Math.Max(1, height * 0.13f), FontStyle.Regular, GraphicsUnit.Pixel))
            {
                graphics.Clear(Color.FromArgb(248, 250, 254));
                graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                float left = width * 0.075f;
                graphics.DrawString("Tok baterie", titleFont, normal, left, height * 0.09f);
                graphics.DrawString((estimated ? "≈ " : "") + Forecast.Watts(watts), valueFont, foreground, left, height * 0.26f);
                graphics.FillRectangle(accent, left, height * 0.70f, width * 0.85f, Math.Max(1, height * 0.015f));
                graphics.DrawString((watts >= 0.05 ? "Nabíjení" : watts <= -0.05 ? "Vybíjení" : watts.HasValue ? "Bez toku" : "Výkon nedostupný") +
                    "  ·  " + Forecast.Percent(percent), detailFont, normal, left, height * 0.77f);
            }
            return image;
        }

        void ReleaseTaskbar()
        {
            if (taskbar == null) return;
            Marshal.ReleaseComObject(taskbar);
            taskbar = null;
            OverlayAvailable = false;
        }

        public void Dispose()
        {
            ReleaseTaskbar();
            if (overlay != null) overlay.Dispose();
            baseIcon.Dispose();
        }

        [ComImport, Guid("56FDF344-FD6D-11D0-958A-006097C9A090")]
        class TaskbarList { }

        [ComImport, Guid("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEFAF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ITaskbarList3
        {
            [PreserveSig] int HrInit();
            [PreserveSig] int AddTab(IntPtr hwnd);
            [PreserveSig] int DeleteTab(IntPtr hwnd);
            [PreserveSig] int ActivateTab(IntPtr hwnd);
            [PreserveSig] int SetActiveAlt(IntPtr hwnd);
            [PreserveSig] int MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool full);
            [PreserveSig] int SetProgressValue(IntPtr hwnd, ulong completed, ulong total);
            [PreserveSig] int SetProgressState(IntPtr hwnd, uint flag);
            [PreserveSig] int RegisterTab(IntPtr tab, IntPtr mdi);
            [PreserveSig] int UnregisterTab(IntPtr tab);
            [PreserveSig] int SetTabOrder(IntPtr tab, IntPtr insertBefore);
            [PreserveSig] int SetTabActive(IntPtr tab, IntPtr mdi, uint reserved);
            [PreserveSig] int ThumbBarAddButtons(IntPtr hwnd, uint count, IntPtr buttons);
            [PreserveSig] int ThumbBarUpdateButtons(IntPtr hwnd, uint count, IntPtr buttons);
            [PreserveSig] int ThumbBarSetImageList(IntPtr hwnd, IntPtr list);
            [PreserveSig] int SetOverlayIcon(IntPtr hwnd, IntPtr icon, [MarshalAs(UnmanagedType.LPWStr)] string description);
            [PreserveSig] int SetThumbnailTooltip(IntPtr hwnd, [MarshalAs(UnmanagedType.LPWStr)] string tooltip);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int RegisterWindowMessage(string message);
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
        [DllImport("dwmapi.dll")]
        static extern int DwmInvalidateIconicBitmaps(IntPtr hwnd);
        [DllImport("dwmapi.dll")]
        static extern int DwmSetIconicThumbnail(IntPtr hwnd, IntPtr bitmap, int flags);
        [DllImport("dwmapi.dll")]
        static extern int DwmSetIconicLivePreviewBitmap(IntPtr hwnd, IntPtr bitmap, IntPtr offset, int flags);
        [DllImport("gdi32.dll")]
        static extern bool DeleteObject(IntPtr handle);
        [DllImport("gdi32.dll")]
        static extern IntPtr CreateDIBSection(IntPtr dc, ref DibHeader header, uint usage, out IntPtr pixels,
            IntPtr section, uint offset);

        [StructLayout(LayoutKind.Sequential)]
        struct DibHeader
        {
            public int Size, Width, Height;
            public ushort Planes, BitCount;
            public uint Compression, SizeImage;
            public int XPixelsPerMeter, YPixelsPerMeter;
            public uint ColorsUsed, ImportantColors;
        }
    }
}

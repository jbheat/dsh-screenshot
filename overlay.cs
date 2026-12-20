// Native capture overlay for "Screenshot to chat".
//
// The screenshot is taken into memory first, then presented by this small,
// borderless, top-most WinForms window that spans the virtual desktop. The
// frozen desktop is already loaded before the window is shown, so its first
// composed frame is the complete selection surface. The Harness renderer is
// never resized or asked to enter full screen.
//
// After selecting, the same window hosts a shape toolbar: rectangle, ellipse,
// line, arrow and freehand pen, with a colour palette, stroke widths, undo,
// redo, clear and reselect. Confirmed shapes are baked into the cropped PNG
// with GDI+ (anti-aliased) so the preview and exported image match.
//
// On confirmation the chosen rectangle is cropped once into PNG bytes. The
// same bytes go to stdout for the Harness attachment and onto the Windows
// clipboard as both a bitmap (CF_BITMAP/CF_DIB) and a lossless "PNG" stream.
//
// Build (Windows PowerShell; see README for why the Medium integrity label
// matters when the plugin directory itself lives under a Low-integrity sandbox):
//   & "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\csc.exe" `
//     /nologo /optimize+ /nowarn:0649 /target:winexe /out:overlay.exe `
//     /r:System.Windows.Forms.dll /r:System.Drawing.dll `
//     /r:System.Web.Extensions.dll overlay.cs
//   icacls overlay.exe /setintegritylevel Medium

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace DshScreenshot
{
    internal static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        public static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder text, int maxCount);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern IntPtr SetFocus(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        public static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll", SetLastError = true)]
        public static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll", SetLastError = true)]
        public static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int width, int height);

        [DllImport("gdi32.dll")]
        public static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

        [DllImport("gdi32.dll", SetLastError = true)]
        public static extern bool BitBlt(IntPtr dst, int x, int y, int width, int height, IntPtr src, int srcX, int srcY, uint rop);

        [DllImport("gdi32.dll")]
        public static extern bool DeleteObject(IntPtr obj);

        [DllImport("gdi32.dll")]
        public static extern bool DeleteDC(IntPtr hdc);

        public static void EnableDpiAwareness()
        {
            // Per-monitor v2 keeps the virtual-desktop bounds and mouse
            // coordinates in physical pixels, including on mixed-DPI setups.
            try
            {
                if (SetProcessDpiAwarenessContext(new IntPtr(-4)))
                {
                    return;
                }
            }
            catch (EntryPointNotFoundException)
            {
            }
            catch (DllNotFoundException)
            {
            }

            try
            {
                SetProcessDPIAware();
            }
            catch
            {
                // A failed DPI call still leaves a usable default-scaled capture.
            }
        }

        public static IntPtr FindDshWindow()
        {
            IntPtr foreground = GetForegroundWindow();
            if (IsDshMainWindow(foreground, false))
            {
                return foreground;
            }

            IntPtr found = IntPtr.Zero;
            EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (IsDshMainWindow(hWnd, true))
                {
                    found = hWnd;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        /// <summary>
        /// Identifies the main Harness window by its native title/class instead
        /// of .NET Process APIs, which can be unavailable to a helper launched
        /// from a restricted environment. The foreground window only has to
        /// contain the app name; the z-order fallback requires the main
        /// window's "— DeepSeek Harness" suffix so browser tabs with similar
        /// titles are not mistaken for it.
        /// </summary>
        private static bool IsDshMainWindow(IntPtr hWnd, bool requireSuffix)
        {
            if (hWnd == IntPtr.Zero || !IsWindowVisible(hWnd) || IsIconic(hWnd))
            {
                return false;
            }
            StringBuilder title = new StringBuilder(512);
            GetWindowText(hWnd, title, title.Capacity);
            string text = title.ToString();
            if (text.Length == 0)
            {
                return false;
            }
            bool matches = requireSuffix
                ? text.EndsWith("DeepSeek Harness", StringComparison.OrdinalIgnoreCase)
                : text.IndexOf("DeepSeek Harness", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!matches)
            {
                return false;
            }
            StringBuilder className = new StringBuilder(256);
            GetClassName(hWnd, className, className.Capacity);
            return className.ToString().StartsWith("Chrome_WidgetWin", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Brings a window to the foreground even when Windows' foreground lock
        /// would otherwise ignore a plain SetForegroundWindow call.
        /// </summary>
        public static void ForceForegroundWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
            {
                return;
            }
            if (GetForegroundWindow() == hwnd)
            {
                return;
            }

            uint ignored;
            uint foregroundThread = GetWindowThreadProcessId(GetForegroundWindow(), out ignored);
            uint currentThread = GetCurrentThreadId();
            bool attached = false;
            if (foregroundThread != 0 && foregroundThread != currentThread)
            {
                attached = AttachThreadInput(currentThread, foregroundThread, true);
            }
            try
            {
                ShowWindow(hwnd, 5);
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
                SetFocus(hwnd);
            }
            finally
            {
                if (attached)
                {
                    AttachThreadInput(currentThread, foregroundThread, false);
                }
            }
        }
    }

    internal sealed class Labels
    {
        public string title;
        public string hintDrag;
        public string hintAnnotate;
        public string hintReady;
        public string cancel;
        public string confirm;
        public string toolRect;
        public string toolEllipse;
        public string toolLine;
        public string toolArrow;
        public string toolPen;
        public string undo;
        public string redo;
        public string clearShapes;
        public string reselect;
        public string strokeWidth;
    }

    internal sealed class Request
    {
        public bool hideWindow;
        public Labels labels;
    }

    internal enum OverlayOutcome
    {
        Cancelled,
        Confirmed
    }

    internal enum AnnotationTool
    {
        Rectangle,
        Ellipse,
        Line,
        Arrow,
        Pen
    }

    internal sealed class Annotation
    {
        public AnnotationTool Tool;
        public PointF Start;
        public PointF End;
        public Color StrokeColor;
        public float Width;
        public List<PointF> Points;

        public Annotation(AnnotationTool tool, PointF start, PointF end, Color strokeColor, float width)
        {
            Tool = tool;
            Start = start;
            End = end;
            StrokeColor = strokeColor;
            Width = width;
            if (tool == AnnotationTool.Pen)
            {
                Points = new List<PointF>();
                Points.Add(start);
            }
        }
    }

    /// <summary>
    /// Draws the same vector annotations in the live overlay and onto the
    /// confirmed crop. Everything is kept in full-screenshot coordinates; the
    /// crop renderer translates the graphics surface by the selection origin.
    /// </summary>
    internal static class AnnotationPainter
    {
        public static void Draw(Graphics g, IList<Annotation> annotations, Annotation draft, float uiScale)
        {
            SmoothingMode previousSmoothing = g.SmoothingMode;
            PixelOffsetMode previousPixelOffset = g.PixelOffsetMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            try
            {
                if (annotations != null)
                {
                    for (int i = 0; i < annotations.Count; i++)
                    {
                        DrawOne(g, annotations[i], uiScale);
                    }
                }
                if (draft != null)
                {
                    DrawOne(g, draft, uiScale);
                }
            }
            finally
            {
                g.SmoothingMode = previousSmoothing;
                g.PixelOffsetMode = previousPixelOffset;
            }
        }

        private static void DrawOne(Graphics g, Annotation shape, float uiScale)
        {
            if (shape == null) return;
            float width = Math.Max(1f, shape.Width);
            using (Pen pen = new Pen(shape.StrokeColor, width))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                switch (shape.Tool)
                {
                    case AnnotationTool.Rectangle:
                    {
                        RectangleF rect = ShapeBounds(shape, width);
                        if (rect.Width > 0f && rect.Height > 0f)
                        {
                            g.DrawRectangle(pen, rect.X, rect.Y, rect.Width, rect.Height);
                        }
                        break;
                    }
                    case AnnotationTool.Ellipse:
                    {
                        RectangleF rect = ShapeBounds(shape, width);
                        if (rect.Width > 0f && rect.Height > 0f)
                        {
                            g.DrawEllipse(pen, rect.X, rect.Y, rect.Width, rect.Height);
                        }
                        break;
                    }
                    case AnnotationTool.Line:
                        g.DrawLine(pen, shape.Start, shape.End);
                        break;
                    case AnnotationTool.Arrow:
                        DrawArrow(g, pen, shape, uiScale);
                        break;
                    case AnnotationTool.Pen:
                        DrawPen(g, pen, shape);
                        break;
                }
            }
        }

        private static RectangleF ShapeBounds(Annotation shape, float strokeWidth)
        {
            float x = Math.Min(shape.Start.X, shape.End.X);
            float y = Math.Min(shape.Start.Y, shape.End.Y);
            float width = Math.Abs(shape.End.X - shape.Start.X);
            float height = Math.Abs(shape.End.Y - shape.Start.Y);
            float inset = strokeWidth * 0.5f;
            if (width > strokeWidth * 1.5f && height > strokeWidth * 1.5f)
            {
                x += inset;
                y += inset;
                width -= strokeWidth;
                height -= strokeWidth;
            }
            return new RectangleF(x, y, width, height);
        }

        private static void DrawArrow(Graphics g, Pen pen, Annotation shape, float uiScale)
        {
            float dx = shape.End.X - shape.Start.X;
            float dy = shape.End.Y - shape.Start.Y;
            float length = (float)Math.Sqrt(dx * dx + dy * dy);
            if (length < 0.5f) return;
            float ux = dx / length;
            float uy = dy / length;
            float headLength = Math.Min(Math.Max(11f * uiScale, pen.Width * 2.8f), length * 0.6f);
            float headHalf = Math.Min(Math.Max(5f * uiScale, pen.Width * 1.7f), headLength * 0.8f);
            PointF baseCenter = new PointF(shape.End.X - ux * headLength, shape.End.Y - uy * headLength);
            PointF left = new PointF(baseCenter.X - uy * headHalf, baseCenter.Y + ux * headHalf);
            PointF right = new PointF(baseCenter.X + uy * headHalf, baseCenter.Y - ux * headHalf);
            g.DrawLine(pen, shape.Start, baseCenter);
            using (SolidBrush brush = new SolidBrush(shape.StrokeColor))
            {
                g.FillPolygon(brush, new PointF[] { shape.End, left, right });
            }
        }

        private static void DrawPen(Graphics g, Pen pen, Annotation shape)
        {
            if (shape.Points == null || shape.Points.Count == 0) return;
            if (shape.Points.Count == 1)
            {
                float radius = pen.Width / 2f;
                using (SolidBrush brush = new SolidBrush(shape.StrokeColor))
                {
                    g.FillEllipse(brush, shape.Points[0].X - radius, shape.Points[0].Y - radius, pen.Width, pen.Width);
                }
                return;
            }
            g.DrawLines(pen, shape.Points.ToArray());
        }
    }

    internal sealed class CaptureResult : IDisposable
    {
        private const uint SRCCOPY = 0x00CC0020;
        // SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE
        private const uint MOVE_FLAGS = 0x0001 | 0x0004 | 0x0010;

        public Bitmap Image;
        public readonly Rectangle Bounds;
        public readonly IntPtr TargetWindow;

        private readonly bool canHideWindow;

        private CaptureResult(Bitmap image, Rectangle bounds, IntPtr targetWindow, bool canHideWindow)
        {
            Image = image;
            Bounds = bounds;
            TargetWindow = targetWindow;
            this.canHideWindow = canHideWindow;
        }

        public bool CanHideWindow
        {
            get { return TargetWindow != IntPtr.Zero && canHideWindow; }
        }

        /// <summary>
        /// Grabs the whole virtual desktop as it is right now. The Harness
        /// window stays exactly where it is; this frame is used as the
        /// first, visually identical cover of the overlay.
        /// </summary>
        public static CaptureResult CaptureVisible()
        {
            Rectangle bounds = SystemInformation.VirtualScreen;
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                throw new InvalidOperationException("No display area is available to capture.");
            }

            IntPtr target = Native.FindDshWindow();
            Native.RECT original = new Native.RECT();
            bool hasRect = false;
            if (target != IntPtr.Zero && Native.IsWindowVisible(target) && !Native.IsIconic(target)
                && Native.GetWindowRect(target, out original))
            {
                hasRect = original.Right > original.Left && original.Bottom > original.Top;
            }
            if (!hasRect)
            {
                target = IntPtr.Zero;
            }

            IntPtr screenDc = IntPtr.Zero;
            IntPtr memoryDc = IntPtr.Zero;
            IntPtr bitmapHandle = IntPtr.Zero;
            IntPtr previousObject = IntPtr.Zero;
            try
            {
                screenDc = Native.GetDC(IntPtr.Zero);
                if (screenDc == IntPtr.Zero)
                {
                    throw new InvalidOperationException("Could not open the screen device context.");
                }
                memoryDc = Native.CreateCompatibleDC(screenDc);
                if (memoryDc == IntPtr.Zero)
                {
                    throw new InvalidOperationException("Could not create a capture device context.");
                }
                bitmapHandle = Native.CreateCompatibleBitmap(screenDc, bounds.Width, bounds.Height);
                if (bitmapHandle == IntPtr.Zero)
                {
                    throw new InvalidOperationException("Could not allocate a capture bitmap.");
                }
                previousObject = Native.SelectObject(memoryDc, bitmapHandle);
                if (previousObject == IntPtr.Zero || previousObject == new IntPtr(-1))
                {
                    throw new InvalidOperationException("Could not select the capture bitmap.");
                }
                if (!Native.BitBlt(memoryDc, 0, 0, bounds.Width, bounds.Height, screenDc, bounds.Left, bounds.Top, SRCCOPY))
                {
                    throw new InvalidOperationException("The desktop pixels could not be read.");
                }
                Bitmap image = System.Drawing.Image.FromHbitmap(bitmapHandle);
                return new CaptureResult(image, bounds, target, hasRect);
            }
            finally
            {
                if (previousObject != IntPtr.Zero && previousObject != new IntPtr(-1) && memoryDc != IntPtr.Zero)
                {
                    Native.SelectObject(memoryDc, previousObject);
                }
                if (bitmapHandle != IntPtr.Zero)
                {
                    Native.DeleteObject(bitmapHandle);
                }
                if (memoryDc != IntPtr.Zero)
                {
                    Native.DeleteDC(memoryDc);
                }
                if (screenDc != IntPtr.Zero)
                {
                    Native.ReleaseDC(IntPtr.Zero, screenDc);
                }
            }
        }

        /// <summary>
        /// Captures a fresh background while the overlay already covers the
        /// screen. The overlay is excluded from capture via
        /// WDA_EXCLUDEFROMCAPTURE, so the readback sees the desktop behind it.
        /// Only for this one readback is the Harness window moved just outside
        /// the virtual desktop; it is put straight back, under the overlay,
        /// before the bitmap is converted or painted. Returns null when the
        /// window is no longer available to hide.
        /// </summary>
        public Bitmap CaptureWithoutDsh()
        {
            if (!CanHideWindow || !Native.IsWindow(TargetWindow)
                || !Native.IsWindowVisible(TargetWindow) || Native.IsIconic(TargetWindow))
            {
                return null;
            }
            Native.RECT current;
            if (!Native.GetWindowRect(TargetWindow, out current))
            {
                return null;
            }
            int width = current.Right - current.Left;
            int height = current.Bottom - current.Top;
            if (width <= 0 || height <= 0)
            {
                return null;
            }
            int offX = Bounds.Left - width - 64;
            int offY = current.Top;

            IntPtr screenDc = IntPtr.Zero;
            IntPtr memoryDc = IntPtr.Zero;
            IntPtr bitmapHandle = IntPtr.Zero;
            IntPtr previousObject = IntPtr.Zero;
            bool isMoved = false;
            try
            {
                screenDc = Native.GetDC(IntPtr.Zero);
                if (screenDc == IntPtr.Zero)
                {
                    throw new InvalidOperationException("Could not open the screen device context.");
                }
                memoryDc = Native.CreateCompatibleDC(screenDc);
                if (memoryDc == IntPtr.Zero)
                {
                    throw new InvalidOperationException("Could not create a capture device context.");
                }
                bitmapHandle = Native.CreateCompatibleBitmap(screenDc, Bounds.Width, Bounds.Height);
                if (bitmapHandle == IntPtr.Zero)
                {
                    throw new InvalidOperationException("Could not allocate a capture bitmap.");
                }
                previousObject = Native.SelectObject(memoryDc, bitmapHandle);
                if (previousObject == IntPtr.Zero || previousObject == new IntPtr(-1))
                {
                    throw new InvalidOperationException("Could not select the capture bitmap.");
                }

                if (!Native.SetWindowPos(TargetWindow, IntPtr.Zero, offX, offY, 0, 0, MOVE_FLAGS))
                {
                    throw new InvalidOperationException(
                        "Could not move the Harness window out of the capture area (Win32 error " + Marshal.GetLastWin32Error() + ").");
                }
                isMoved = true;

                if (!Native.BitBlt(memoryDc, 0, 0, Bounds.Width, Bounds.Height, screenDc, Bounds.Left, Bounds.Top, SRCCOPY))
                {
                    throw new InvalidOperationException("The desktop pixels could not be read.");
                }

                // Put the window back underneath the already painted overlay
                // before doing any managed allocation or conversion work.
                isMoved = false;
                Native.SetWindowPos(TargetWindow, IntPtr.Zero, current.Left, current.Top, 0, 0, MOVE_FLAGS);
                Bitmap image = System.Drawing.Image.FromHbitmap(bitmapHandle);
                return image;
            }
            finally
            {
                if (isMoved)
                {
                    Native.SetWindowPos(TargetWindow, IntPtr.Zero, current.Left, current.Top, 0, 0, MOVE_FLAGS);
                }
                if (previousObject != IntPtr.Zero && previousObject != new IntPtr(-1) && memoryDc != IntPtr.Zero)
                {
                    Native.SelectObject(memoryDc, previousObject);
                }
                if (bitmapHandle != IntPtr.Zero)
                {
                    Native.DeleteObject(bitmapHandle);
                }
                if (memoryDc != IntPtr.Zero)
                {
                    Native.DeleteDC(memoryDc);
                }
                if (screenDc != IntPtr.Zero)
                {
                    Native.ReleaseDC(IntPtr.Zero, screenDc);
                }
            }
        }

        public void ReplaceImage(Bitmap image)
        {
            if (Image != null)
            {
                Image.Dispose();
            }
            Image = image;
        }

        public void Dispose()
        {
            if (Image != null)
            {
                Image.Dispose();
                Image = null;
            }
        }
    }

    internal sealed class OverlayForm : Form
    {
        private static readonly Color Brand = Color.FromArgb(0x3f, 0x7c, 0xff);
        private static readonly Color BrandHover = Color.FromArgb(0x35, 0x70, 0xf0);
        private static readonly Color BrandPressed = Color.FromArgb(0x2c, 0x63, 0xdd);
        private static readonly Color LabelPrimary = Color.FromArgb(0x1f, 0x23, 0x29);
        private static readonly Color LabelSecondary = Color.FromArgb(0x6b, 0x72, 0x80);
        private static readonly Color BorderColor = Color.FromArgb(0xdf, 0xe3, 0xea);
        private static readonly Color KeycapBg = Color.FromArgb(0xf3, 0xf5, 0xf8);
        private static readonly Color[] ShapePalette = new Color[]
        {
            Color.FromArgb(0xf2, 0x52, 0x4d),
            Color.FromArgb(0xff, 0x95, 0x00),
            Color.FromArgb(0xff, 0xd6, 0x0a),
            Color.FromArgb(0x34, 0xc7, 0x59),
            Color.FromArgb(0x3f, 0x7c, 0xff),
            Color.White,
            Color.FromArgb(0x1f, 0x23, 0x29)
        };
        private static readonly float[] ShapeStrokeWidths = new float[] { 2f, 4f, 6f, 9f };

        private const float DesignWidth = 2560f;
        private const float DesignHeight = 1440f;

        private enum Mode
        {
            Idle,
            Dragging,
            Selected,
            Annotating
        }

        private enum HitButton
        {
            None,
            Cancel,
            Confirm,
            Undo,
            Redo,
            ClearShapes,
            Reselect,
            ToolRectangle,
            ToolEllipse,
            ToolLine,
            ToolArrow,
            ToolPen,
            Width2,
            Width4,
            Width6,
            Width9,
            ColorRed,
            ColorOrange,
            ColorYellow,
            ColorGreen,
            ColorBlue,
            ColorWhite,
            ColorBlack
        }

        private struct BarHit
        {
            public HitButton Button;
            public RectangleF Rect;
            public string Label;
        }

        private readonly Request request;
        private readonly Labels labels;
        private readonly CaptureResult capture;
        private Bitmap screenshot;

        private Bitmap dimmed;
        private float scale = 1f;
        private Font titleFont;
        private Font textFont;
        private Font hintFont;
        private Font smallFont;
        private Font keyFont;
        private bool resourcesReady;

        private Mode mode = Mode.Idle;
        private Rectangle selection = Rectangle.Empty;
        private Point dragStart;
        private bool dragging;
        private HitButton hoverButton = HitButton.None;
        private HitButton pressedButton = HitButton.None;
        private RectangleF topBarRect = RectangleF.Empty;
        private RectangleF actionBarRect = RectangleF.Empty;
        private RectangleF cancelRect = RectangleF.Empty;
        private RectangleF confirmRect = RectangleF.Empty;
        private readonly List<BarHit> barHits = new List<BarHit>();

        private readonly List<Annotation> annotations = new List<Annotation>();
        private readonly Stack<Annotation> redoStack = new Stack<Annotation>();
        private Annotation draft;
        private AnnotationTool activeTool = AnnotationTool.Rectangle;
        private int activeColorIndex;
        private int activeWidthIndex = 1;

        private bool firstFramePainted;
        private bool hideAfterFirstPaint;
        private bool chromeVisible = true;
        private Exception fatalError;
        private Rectangle? selectedRect;
        private OverlayOutcome outcome = OverlayOutcome.Cancelled;

        public OverlayForm(Request request, CaptureResult capture)
        {
            this.request = request;
            this.labels = request.labels ?? new Labels();
            this.capture = capture;
            this.screenshot = capture.Image;

            SetStyle(
                ControlStyles.UserPaint
                | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.Opaque
                | ControlStyles.ResizeRedraw,
                true);
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.Black;
            Bounds = capture.Bounds;
            Text = Label(labels.title, "Screenshot to chat");
            KeyPreview = true;
            Cursor = Cursors.Cross;
            UpdateStyles();
        }

        public Rectangle? SelectedRect
        {
            get { return selectedRect; }
        }

        public int AnnotationCount
        {
            get { return annotations.Count; }
        }

        public OverlayOutcome Outcome
        {
            get { return outcome; }
        }

        public Exception FatalError
        {
            get { return fatalError; }
        }

        /// <summary>
        /// Opts this overlay into the two-phase capture used when the Harness
        /// window should be hidden. The overlay is excluded from screen
        /// readback, so after its first frame (the current desktop, including
        /// Harness) has been presented, the helper can hide Harness and read a
        /// fresh background from behind the still-covering overlay. If the OS
        /// or window does not support capture exclusion, this returns false
        /// and the already captured frame is shown as a normal overlay.
        /// </summary>
        public bool PrepareHideAfterFirstFrame()
        {
            if (!request.hideWindow || !capture.CanHideWindow)
            {
                return false;
            }
            try
            {
                IntPtr hwnd = Handle;
                if (!Native.SetWindowDisplayAffinity(hwnd, 0x00000011)) // WDA_EXCLUDEFROMCAPTURE
                {
                    return false;
                }
            }
            catch
            {
                return false;
            }
            hideAfterFirstPaint = true;
            chromeVisible = false;
            Cursor = Cursors.Default;
            return true;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW: no Alt-Tab / taskbar entry
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            EnsureResources();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Native.ForceForegroundWindow(Handle);
            Cursor = hideAfterFirstPaint && !chromeVisible ? Cursors.Default : Cursors.Cross;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // Opaque, fully custom double-buffered painting.
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            try
            {
                EnsureResources();
                PaintScene(e.Graphics);
            }
            catch (Exception error)
            {
                fatalError = error;
                TryClose();
                return;
            }

            if (!firstFramePainted)
            {
                firstFramePainted = true;
                try
                {
                    BeginInvoke(new Action(AfterFirstFramePaint));
                }
                catch
                {
                }
            }
        }

        /// <summary>
        /// The full-size, fully painted overlay is on screen now. For the
        /// hide-window path this is the moment to hide Harness behind the
        /// already-covering overlay, read a fresh background from behind it,
        /// and swap that frame in. The window stays covered for the whole
        /// exchange, so there is no uncovered frame of raw desktop and the
        /// Harness window itself is never resized, maximized or focused away.
        /// </summary>
        private void AfterFirstFramePaint()
        {
            if (IsDisposed)
            {
                return;
            }
            if (!hideAfterFirstPaint || chromeVisible)
            {
                return;
            }

            try
            {
                Bitmap fresh = capture.CaptureWithoutDsh();
                if (fresh != null)
                {
                    if (dimmed != null)
                    {
                        dimmed.Dispose();
                        dimmed = null;
                    }
                    capture.ReplaceImage(fresh);
                    screenshot = fresh;
                }
            }
            catch (Exception)
            {
                // Keep the already-painted cover frame: the selector remains
                // usable even if hiding or the second readback is unavailable.
            }

            chromeVisible = true;
            hideAfterFirstPaint = false;
            Cursor = Cursors.Cross;
            Invalidate();
        }

        private void TryClose()
        {
            try
            {
                if (!IsDisposed)
                {
                    Close();
                }
            }
            catch
            {
            }
        }

        private void EnsureResources()
        {
            if (resourcesReady)
            {
                return;
            }
            float dpi = 96f;
            try
            {
                dpi = DeviceDpi;
            }
            catch
            {
            }
            scale = Math.Max(0.8f, Math.Min(4f, dpi / 96f));

            string all = string.Join(" ", new string[]
            {
                Label(labels.title, ""),
                Label(labels.hintDrag, ""),
                Label(labels.hintAnnotate, ""),
                Label(labels.hintReady, ""),
                Label(labels.cancel, ""),
                Label(labels.confirm, ""),
                Label(labels.toolRect, ""),
                Label(labels.toolEllipse, ""),
                Label(labels.toolLine, ""),
                Label(labels.toolArrow, ""),
                Label(labels.toolPen, ""),
                Label(labels.undo, ""),
                Label(labels.redo, ""),
                Label(labels.clearShapes, ""),
                Label(labels.reselect, ""),
                Label(labels.strokeWidth, "")
            });
            string family;
            if (HasCjk(all))
            {
                family = PickFont("Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI");
            }
            else
            {
                family = PickFont("Segoe UI", "Microsoft YaHei UI", "Tahoma");
            }

            titleFont = new Font(family, 13f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            textFont = new Font(family, 13f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
            hintFont = new Font(family, 12.5f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
            smallFont = new Font(family, 11f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
            keyFont = new Font(family, 10f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            resourcesReady = true;
        }

        private static string Label(string value, string fallback)
        {
            return string.IsNullOrEmpty(value) ? fallback : value;
        }

        private static bool HasCjk(string text)
        {
            foreach (char c in text)
            {
                if (c >= 0x2E80)
                {
                    return true;
                }
            }
            return false;
        }

        private static string PickFont(params string[] names)
        {
            try
            {
                using (InstalledFontCollection collection = new InstalledFontCollection())
                {
                    foreach (string wanted in names)
                    {
                        foreach (FontFamily family in collection.Families)
                        {
                            if (string.Equals(family.Name, wanted, StringComparison.OrdinalIgnoreCase))
                            {
                                return family.Name;
                            }
                        }
                    }
                }
            }
            catch
            {
            }
            return SystemFonts.MessageBoxFont.FontFamily.Name;
        }

        private void EnsureDimmed()
        {
            if (dimmed != null)
            {
                return;
            }
            Bitmap layer = new Bitmap(screenshot.Width, screenshot.Height, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(layer))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.None;
                g.DrawImageUnscaled(screenshot, 0, 0);
                g.CompositingMode = CompositingMode.SourceOver;
                using (SolidBrush shade = new SolidBrush(Color.FromArgb(143, 4, 6, 10)))
                {
                    g.FillRectangle(shade, 0, 0, screenshot.Width, screenshot.Height);
                }
            }
            dimmed = layer;
        }

        private void PaintScene(Graphics g)
        {
            g.PageUnit = GraphicsUnit.Pixel;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.None;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            int width = screenshot.Width;
            int height = screenshot.Height;
            bool hasArea = chromeVisible && selection.Width > 0 && selection.Height > 0 && mode != Mode.Idle;

            g.SmoothingMode = SmoothingMode.None;
            if (hasArea)
            {
                EnsureDimmed();
                g.CompositingMode = CompositingMode.SourceCopy;
                g.DrawImageUnscaled(dimmed, 0, 0);
                g.CompositingMode = CompositingMode.SourceOver;
                g.SetClip(selection);
                g.DrawImageUnscaled(screenshot, 0, 0);
                AnnotationPainter.Draw(g, annotations, draft, scale);
                g.ResetClip();
                g.SmoothingMode = SmoothingMode.None;
                DrawSelectionFrame(g);
            }
            else
            {
                g.DrawImageUnscaled(screenshot, 0, 0);
            }

            if (chromeVisible)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                if (hasArea)
                {
                    DrawSizePill(g, width, height);
                }
                DrawTopBar(g, width);
                DrawActionBar(g, width, height);
            }
            else
            {
                topBarRect = RectangleF.Empty;
                actionBarRect = RectangleF.Empty;
                cancelRect = RectangleF.Empty;
                confirmRect = RectangleF.Empty;
                barHits.Clear();
            }
        }

        private void DrawSelectionFrame(Graphics g)
        {
            float x = selection.X;
            float y = selection.Y;
            float w = selection.Width;
            float h = selection.Height;
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.None;
            using (Pen outer = new Pen(Color.FromArgb(230, 255, 255, 255), 1f))
            {
                g.DrawRectangle(outer, x - 1, y - 1, w + 1, h + 1);
            }
            using (Pen blue = new Pen(Brand, 2f))
            {
                g.DrawRectangle(blue, x + 1, y + 1, w - 2, h - 2);
            }
            if (w >= 7 && h >= 7)
            {
                using (Pen inner = new Pen(Color.FromArgb(140, 255, 255, 255), 1f))
                {
                    g.DrawRectangle(inner, x + 3, y + 3, w - 5, h - 5);
                }
            }
            g.SmoothingMode = old;
        }

        private void DrawSizePill(Graphics g, int width, int height)
        {
            string template = Label(labels.hintReady, "已选 {width} × {height} px");
            string text = template
                .Replace("{width}", selection.Width.ToString())
                .Replace("{height}", selection.Height.ToString());
            SizeF measured = MeasureText(g, text, smallFont);
            float padX = 7f * scale;
            float pillHeight = 20f * scale;
            float pillWidth = Math.Max(28f * scale, measured.Width + padX * 2f);
            float x = Math.Max(4f * scale, Math.Min(width - 4f * scale - pillWidth, selection.X));
            bool below = selection.Y < 0.075f * height;
            float y = below ? selection.Bottom + 6f * scale : selection.Y - 6f * scale - pillHeight;
            if (y < 4f * scale)
            {
                y = selection.Bottom + 6f * scale;
            }
            if (y + pillHeight > height - 4f * scale)
            {
                y = selection.Y - 6f * scale - pillHeight;
            }
            y = Math.Max(4f * scale, Math.Min(height - 4f * scale - pillHeight, y));
            RectangleF pill = new RectangleF(x, y, pillWidth, pillHeight);
            FillRounded(g, pill, 5f * scale, Color.FromArgb(214, 8, 10, 14));
            DrawLabel(g, text, smallFont, Color.White, pill, StringAlignment.Center, StringAlignment.Center);
        }

        private void DrawTopBar(Graphics g, int width)
        {
            float s = scale;
            string title = Label(labels.title, "截图到对话");
            string hint = (mode == Mode.Selected || mode == Mode.Annotating)
                ? Label(labels.hintAnnotate, "在选区内拖动添加形状 · Esc 取消")
                : Label(labels.hintDrag, "拖动框选要发送的区域 · Esc 取消");

            float padLeft = 12f * s;
            float padRight = 15f * s;
            float gap = 9f * s;
            float iconSize = 16f * s;
            float dotSize = 3f * s;
            float barHeight = 36f * s;
            float maxWidth = Math.Min(width - 40f * s, 900f * s);

            SizeF titleSize = MeasureText(g, title, titleFont);
            SizeF hintSize = MeasureText(g, hint, hintFont);
            float hintWidth = hintSize.Width;
            float natural = padLeft + iconSize + gap + titleSize.Width + gap + dotSize + gap + hintWidth + padRight;
            if (natural > maxWidth)
            {
                hintWidth = Math.Max(0f, maxWidth - (natural - hintWidth));
                hint = TrimToWidth(g, hint, hintFont, hintWidth);
                hintWidth = MeasureText(g, hint, hintFont).Width;
                natural = padLeft + iconSize + gap + titleSize.Width + gap + dotSize + gap + hintWidth + padRight;
            }
            float barWidth = Math.Min(natural, maxWidth);
            float x = (width - barWidth) / 2f;
            float y = 18f * s;
            topBarRect = new RectangleF(x, y, barWidth, barHeight);

            DrawShadow(g, topBarRect, 18f * s, 10f * s, 5f * s, 18, 5);
            FillRounded(g, topBarRect, 18f * s, Color.White);
            DrawRoundedBorder(g, topBarRect, 18f * s, BorderColor, 1f * s);

            float centerY = y + barHeight / 2f;
            float cursor = x + padLeft;
            DrawScissors(g, new RectangleF(cursor, centerY - iconSize / 2f, iconSize, iconSize), Brand);
            cursor += iconSize + gap;
            DrawLabel(g, title, titleFont, LabelPrimary, new RectangleF(cursor, y, titleSize.Width, barHeight), StringAlignment.Near, StringAlignment.Center);
            cursor += titleSize.Width + gap;
            using (SolidBrush dot = new SolidBrush(Color.FromArgb(140, LabelSecondary)))
            {
                g.FillEllipse(dot, cursor, centerY - dotSize / 2f, dotSize, dotSize);
            }
            cursor += dotSize + gap;
            DrawLabel(g, hint, hintFont, LabelSecondary, new RectangleF(cursor, y, Math.Max(0f, hintWidth), barHeight), StringAlignment.Near, StringAlignment.Center);
        }

        private void DrawActionBar(Graphics g, int width, int height)
        {
            barHits.Clear();
            bool selectionActive = (mode == Mode.Selected || mode == Mode.Annotating) && selection.Width >= 4 && selection.Height >= 4;
            if (!selectionActive)
            {
                actionBarRect = RectangleF.Empty;
                cancelRect = RectangleF.Empty;
                confirmRect = RectangleF.Empty;
                return;
            }

            float s = scale;
            string cancelText = Label(labels.cancel, "取消");
            string confirmText = Label(labels.confirm, "添加到输入框");
            string escapeKey = "Esc";
            string enterKey = "Enter";

            SizeF cancelSize = MeasureText(g, cancelText, textFont);
            SizeF confirmSize = MeasureText(g, confirmText, textFont);
            SizeF escSize = MeasureText(g, escapeKey, keyFont);
            SizeF enterSize = MeasureText(g, enterKey, keyFont);
            float kbdPad = 5f * s;
            float kbdHeight = 16f * s;
            float escKbdWidth = Math.Max(kbdHeight, escSize.Width + kbdPad * 2f);
            float enterKbdWidth = Math.Max(kbdHeight, enterSize.Width + kbdPad * 2f);

            float padX = 12f * s;
            float buttonHeight = 32f * s;
            float gap = 6f * s;
            float iconSize = 14f * s;
            float buttonBorder = 1f * s;
            float cancelWidth = padX * 2f + cancelSize.Width + gap + escKbdWidth + buttonBorder * 2f;
            float confirmWidth = padX * 2f + iconSize + gap + confirmSize.Width + gap + enterKbdWidth + buttonBorder * 2f;
            float barGap = 10f * s;

            // Row 1: shape tools | colour palette | thickness | undo/redo/clear/reselect.
            float toolSize = 36f * s;
            float toolGap = 4f * s;
            float toolsWidth = 5f * toolSize + 4f * toolGap;
            float swatchHit = 24f * s;
            float swatchGap = 4f * s;
            float colorsWidth = ShapePalette.Length * swatchHit + (ShapePalette.Length - 1) * swatchGap;
            string strokeText = Label(labels.strokeWidth, "粗细");
            SizeF strokeSize = MeasureText(g, strokeText, smallFont);
            float strokeLabelGap = strokeSize.Width > 0f ? 6f * s : 0f;
            float widthHit = 26f * s;
            float widthGap = 2f * s;
            float widthsWidth = strokeSize.Width + strokeLabelGap + ShapeStrokeWidths.Length * widthHit + (ShapeStrokeWidths.Length - 1) * widthGap;
            float historyButton = 34f * s;
            float historyGap = 4f * s;
            float historyWidth = 4f * historyButton + 3f * historyGap;
            float separatorTotal = 17f * s;
            float row1Height = 34f * s;
            float row1Width = toolsWidth + colorsWidth + widthsWidth + historyWidth + separatorTotal * 3f;
            float actionRowWidth = cancelWidth + barGap + confirmWidth;

            float barPadX = 12f * s;
            float barPadY = 10f * s;
            float rowGap = 8f * s;
            float barWidth = Math.Max(row1Width, actionRowWidth) + barPadX * 2f + 2f * s;
            float barHeight = barPadY * 2f + row1Height + rowGap + buttonHeight + 2f * s;
            float barX = (width - barWidth) / 2f;
            if (barX < 8f * s) barX = 8f * s;
            float barY = height - 18f * s - barHeight;

            actionBarRect = new RectangleF(barX, barY, barWidth, barHeight);
            float contentX = barX + s + barPadX;
            float contentWidth = barWidth - 2f * s - barPadX * 2f;
            float row1X = contentX + (contentWidth - row1Width) / 2f;
            float row1Y = barY + s + barPadY;
            float row1CenterY = row1Y + row1Height / 2f;

            DrawShadow(g, actionBarRect, 14f * s, 12f * s, 6f * s, 24, 6);
            FillRounded(g, actionBarRect, 14f * s, Color.White);
            DrawRoundedBorder(g, actionBarRect, 14f * s, BorderColor, 1f * s);

            float toolsX = row1X;
            float colorsX = toolsX + toolsWidth + separatorTotal;
            float widthsX = colorsX + colorsWidth + separatorTotal;
            float historyX = widthsX + widthsWidth + separatorTotal;
            DrawBarSeparator(g, toolsX + toolsWidth + separatorTotal / 2f, row1Y, row1Height);
            DrawBarSeparator(g, colorsX + colorsWidth + separatorTotal / 2f, row1Y, row1Height);
            DrawBarSeparator(g, widthsX + widthsWidth + separatorTotal / 2f, row1Y, row1Height);

            AnnotationTool[] toolKinds = new AnnotationTool[]
            {
                AnnotationTool.Rectangle, AnnotationTool.Ellipse, AnnotationTool.Line, AnnotationTool.Arrow, AnnotationTool.Pen
            };
            HitButton[] toolHits = new HitButton[]
            {
                HitButton.ToolRectangle, HitButton.ToolEllipse, HitButton.ToolLine, HitButton.ToolArrow, HitButton.ToolPen
            };
            string[] toolLabels = new string[]
            {
                Label(labels.toolRect, "矩形"), Label(labels.toolEllipse, "椭圆"), Label(labels.toolLine, "直线"),
                Label(labels.toolArrow, "箭头"), Label(labels.toolPen, "画笔")
            };
            for (int i = 0; i < toolKinds.Length; i++)
            {
                RectangleF rect = new RectangleF(toolsX + i * (toolSize + toolGap), row1CenterY - toolSize / 2f, toolSize, toolSize);
                bool selected = activeTool == toolKinds[i];
                bool hover = hoverButton == toolHits[i];
                bool pressed = pressedButton == toolHits[i] && hover;
                if (selected)
                {
                    FillRounded(g, rect, 8f * s, pressed ? BrandPressed : (hover ? BrandHover : Brand));
                }
                else if (hover)
                {
                    FillRounded(g, rect, 8f * s, pressed ? Color.FromArgb(215, 220, 228) : Color.FromArgb(242, 244, 248));
                }
                float glyph = 21f * s;
                DrawToolIcon(g, toolKinds[i], new RectangleF(rect.X + (rect.Width - glyph) / 2f, rect.Y + (rect.Height - glyph) / 2f, glyph, glyph), selected ? Color.White : LabelPrimary);
                AddBarHit(toolHits[i], rect, toolLabels[i]);
            }

            HitButton[] colorHits = new HitButton[]
            {
                HitButton.ColorRed, HitButton.ColorOrange, HitButton.ColorYellow, HitButton.ColorGreen,
                HitButton.ColorBlue, HitButton.ColorWhite, HitButton.ColorBlack
            };
            for (int i = 0; i < ShapePalette.Length; i++)
            {
                RectangleF hit = new RectangleF(colorsX + i * (swatchHit + swatchGap), row1CenterY - swatchHit / 2f, swatchHit, swatchHit);
                float cx = hit.X + hit.Width / 2f;
                float cy = hit.Y + hit.Height / 2f;
                bool hover = hoverButton == colorHits[i];
                if (hover)
                {
                    FillRounded(g, hit, 6f * s, Color.FromArgb(242, 244, 248));
                }
                if (activeColorIndex == i)
                {
                    using (Pen ring = new Pen(Brand, 1.8f * s))
                    {
                        float d = 21f * s;
                        g.DrawEllipse(ring, cx - d / 2f, cy - d / 2f, d, d);
                    }
                }
                RectangleF swatch = new RectangleF(cx - 7.5f * s, cy - 7.5f * s, 15f * s, 15f * s);
                Color swatchColor = ShapePalette[i];
                if (swatchColor.R > 240 && swatchColor.G > 240 && swatchColor.B > 240)
                {
                    using (Pen outline = new Pen(Color.FromArgb(90, 0, 0, 0), 1f * s))
                    {
                        g.DrawEllipse(outline, swatch.X, swatch.Y, swatch.Width, swatch.Height);
                    }
                }
                using (SolidBrush brush = new SolidBrush(swatchColor))
                {
                    g.FillEllipse(brush, swatch.X, swatch.Y, swatch.Width, swatch.Height);
                }
                AddBarHit(colorHits[i], hit, null);
            }

            if (!string.IsNullOrEmpty(strokeText))
            {
                DrawLabel(g, strokeText, smallFont, LabelSecondary, new RectangleF(widthsX, row1Y, strokeSize.Width + 1f, row1Height), StringAlignment.Near, StringAlignment.Center);
            }
            HitButton[] widthHits = new HitButton[] { HitButton.Width2, HitButton.Width4, HitButton.Width6, HitButton.Width9 };
            float widthsStart = widthsX + strokeSize.Width + strokeLabelGap;
            for (int i = 0; i < ShapeStrokeWidths.Length; i++)
            {
                RectangleF hit = new RectangleF(widthsStart + i * (widthHit + widthGap), row1CenterY - 16f * s, widthHit, 32f * s);
                float cx = hit.X + hit.Width / 2f;
                float cy = hit.Y + hit.Height / 2f;
                bool hover = hoverButton == widthHits[i];
                if (hover)
                {
                    FillRounded(g, hit, 7f * s, Color.FromArgb(242, 244, 248));
                }
                if (activeWidthIndex == i)
                {
                    using (Pen ring = new Pen(Brand, 1.8f * s))
                    {
                        float d = 20f * s;
                        g.DrawEllipse(ring, cx - d / 2f, cy - d / 2f, d, d);
                    }
                }
                float dotSize = (4.5f + i * 2.2f) * s;
                using (SolidBrush dot = new SolidBrush(LabelPrimary))
                {
                    g.FillEllipse(dot, cx - dotSize / 2f, cy - dotSize / 2f, dotSize, dotSize);
                }
                AddBarHit(widthHits[i], hit, ShapeStrokeWidths[i].ToString("0.#") + " px");
            }

            HitButton[] historyHits = new HitButton[] { HitButton.Undo, HitButton.Redo, HitButton.ClearShapes, HitButton.Reselect };
            bool[] historyEnabled = new bool[] { annotations.Count > 0, redoStack.Count > 0, annotations.Count > 0, true };
            string[] historyLabels = new string[]
            {
                Label(labels.undo, "撤销 (Ctrl+Z)"), Label(labels.redo, "重做 (Ctrl+Y)"),
                Label(labels.clearShapes, "清空形状"), Label(labels.reselect, "重新框选")
            };
            for (int i = 0; i < historyHits.Length; i++)
            {
                RectangleF rect = new RectangleF(historyX + i * (historyButton + historyGap), row1CenterY - historyButton / 2f, historyButton, historyButton);
                bool enabled = historyEnabled[i];
                bool hover = enabled && hoverButton == historyHits[i];
                bool pressed = enabled && pressedButton == historyHits[i] && hover;
                if (enabled && hover)
                {
                    FillRounded(g, rect, 8f * s, pressed ? Color.FromArgb(215, 220, 228) : Color.FromArgb(242, 244, 248));
                }
                Color ink = enabled ? LabelPrimary : Color.FromArgb(0xc4, 0xca, 0xd3);
                float glyph = 21f * s;
                DrawHistoryIcon(g, historyHits[i], new RectangleF(rect.X + (rect.Width - glyph) / 2f, rect.Y + (rect.Height - glyph) / 2f, glyph, glyph), ink);
                if (enabled)
                {
                    AddBarHit(historyHits[i], rect, historyLabels[i]);
                }
            }

            float row2Y = row1Y + row1Height + rowGap;
            float actionX = contentX + (contentWidth - actionRowWidth) / 2f;
            cancelRect = new RectangleF(actionX, row2Y, cancelWidth, buttonHeight);
            confirmRect = new RectangleF(actionX + cancelWidth + barGap, row2Y, confirmWidth, buttonHeight);

            bool cancelHover = hoverButton == HitButton.Cancel;
            bool cancelPressed = pressedButton == HitButton.Cancel && cancelHover;
            if (cancelHover)
            {
                FillRounded(g, cancelRect, 8f * s, cancelPressed ? Color.FromArgb(28, 0, 0, 0) : Color.FromArgb(15, 0, 0, 0));
            }
            DrawRoundedBorder(g, cancelRect, 8f * s, BorderColor, buttonBorder);
            float cancelContent = cancelSize.Width + gap + escKbdWidth;
            float cancelContentX = cancelRect.X + (cancelRect.Width - cancelContent) / 2f;
            float cancelCenterY = cancelRect.Y + cancelRect.Height / 2f;
            DrawLabel(g, cancelText, textFont, LabelPrimary, new RectangleF(cancelContentX, cancelRect.Y, cancelSize.Width, cancelRect.Height), StringAlignment.Near, StringAlignment.Center);
            DrawKeycap(g, escapeKey, cancelContentX + cancelSize.Width + gap, cancelCenterY, escKbdWidth, false);

            bool confirmHover = hoverButton == HitButton.Confirm;
            bool confirmPressed = pressedButton == HitButton.Confirm && confirmHover;
            Color confirmFill = confirmPressed ? BrandPressed : confirmHover ? BrandHover : Brand;
            FillRounded(g, confirmRect, 8f * s, confirmFill);
            float confirmContent = iconSize + gap + confirmSize.Width + gap + enterKbdWidth;
            float confirmContentX = confirmRect.X + (confirmRect.Width - confirmContent) / 2f;
            float confirmCenterY = confirmRect.Y + confirmRect.Height / 2f;
            DrawCheck(g, new RectangleF(confirmContentX, confirmCenterY - iconSize / 2f, iconSize, iconSize), Color.White);
            float confirmTextX = confirmContentX + iconSize + gap;
            DrawLabel(g, confirmText, textFont, Color.White, new RectangleF(confirmTextX, confirmRect.Y, confirmSize.Width, confirmRect.Height), StringAlignment.Near, StringAlignment.Center);
            DrawKeycap(g, enterKey, confirmTextX + confirmSize.Width + gap, confirmCenterY, enterKbdWidth, true);

            AddBarHit(HitButton.Cancel, cancelRect, null);
            AddBarHit(HitButton.Confirm, confirmRect, null);
            DrawHoverTooltip(g, width, height);
        }

        private void AddBarHit(HitButton button, RectangleF rect, string label)
        {
            BarHit hit;
            hit.Button = button;
            hit.Rect = rect;
            hit.Label = label;
            barHits.Add(hit);
        }

        private void DrawBarSeparator(Graphics g, float x, float rowY, float rowHeight)
        {
            using (Pen pen = new Pen(BorderColor, Math.Max(1f, scale)))
            {
                g.DrawLine(pen, x, rowY + 8f * scale, x, rowY + rowHeight - 8f * scale);
            }
        }

        private void DrawHoverTooltip(Graphics g, int width, int height)
        {
            if (hoverButton == HitButton.None)
            {
                return;
            }
            string text = null;
            RectangleF target = RectangleF.Empty;
            for (int i = 0; i < barHits.Count; i++)
            {
                BarHit hit = barHits[i];
                if (hit.Button == hoverButton && !string.IsNullOrEmpty(hit.Label))
                {
                    text = hit.Label;
                    target = hit.Rect;
                    break;
                }
            }
            if (text == null)
            {
                return;
            }
            float s = scale;
            SizeF measured = MeasureText(g, text, smallFont);
            float padX = 9f * s;
            float tipHeight = 24f * s;
            float tipWidth = measured.Width + padX * 2f;
            float tipX = target.X + target.Width / 2f - tipWidth / 2f;
            tipX = Math.Max(4f * s, Math.Min(width - 4f * s - tipWidth, tipX));
            float tipY = actionBarRect.Top - 8f * s - tipHeight;
            if (tipY < 4f * s)
            {
                tipY = Math.Min(height - 4f * s - tipHeight, actionBarRect.Bottom + 6f * s);
            }
            RectangleF pill = new RectangleF(tipX, tipY, tipWidth, tipHeight);
            FillRounded(g, pill, 6f * s, Color.FromArgb(235, 24, 27, 34));
            DrawLabel(g, text, smallFont, Color.White, pill, StringAlignment.Center, StringAlignment.Center);
        }

        private void DrawKeycap(Graphics g, string text, float x, float centerY, float width, bool primary)
        {
            float s = scale;
            float height = 16f * s;
            RectangleF rect = new RectangleF(x, centerY - height / 2f, width, height);
            Color fill = primary ? Color.FromArgb(41, 255, 255, 255) : KeycapBg;
            Color border = primary ? Color.FromArgb(107, 255, 255, 255) : BorderColor;
            FillRounded(g, rect, 4f * s, fill);
            DrawRoundedBorder(g, rect, 4f * s, border, 1f * s);
            DrawLabel(g, text, keyFont, primary ? Color.White : LabelSecondary, rect, StringAlignment.Center, StringAlignment.Center);
        }

        private static void DrawScissors(Graphics g, RectangleF rect, Color color)
        {
            float sx = rect.Width / 24f;
            float sy = rect.Height / 24f;
            using (Pen pen = new Pen(color, 1.7f * Math.Min(sx, sy)))
            using (SolidBrush dot = new SolidBrush(color))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                g.DrawEllipse(pen, rect.X + 3.9f * sx, rect.Y + 4.4f * sy, 5.2f * sx, 5.2f * sy);
                g.DrawEllipse(pen, rect.X + 3.9f * sx, rect.Y + 14.4f * sy, 5.2f * sx, 5.2f * sy);
                g.DrawLine(pen, rect.X + 8.65f * sx, rect.Y + 8.35f * sy, rect.X + 20f * sx, rect.Y + 17.5f * sy);
                g.DrawLine(pen, rect.X + 8.65f * sx, rect.Y + 15.65f * sy, rect.X + 20f * sx, rect.Y + 6.5f * sy);
                g.FillEllipse(dot, rect.X + 11.7f * sx, rect.Y + 11.5f * sy, 1f * sx, 1f * sy);
            }
        }

        private static void DrawCheck(Graphics g, RectangleF rect, Color color)
        {
            float sx = rect.Width / 16f;
            float sy = rect.Height / 16f;
            using (Pen pen = new Pen(color, 1.9f * Math.Min(sx, sy)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                g.DrawLines(pen, new PointF[]
                {
                    new PointF(rect.X + 3.2f * sx, rect.Y + 8.4f * sy),
                    new PointF(rect.X + 6.4f * sx, rect.Y + 11.4f * sy),
                    new PointF(rect.X + 12.8f * sx, rect.Y + 4.8f * sy)
                });
            }
        }

        private static PointF IconPoint(RectangleF rect, float x, float y)
        {
            float u = rect.Width / 24f;
            return new PointF(rect.X + x * u, rect.Y + y * u);
        }

        private static void DrawToolIcon(Graphics g, AnnotationTool tool, RectangleF rect, Color color)
        {
            float u = rect.Width / 24f;
            using (Pen pen = new Pen(color, 1.9f * u))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                switch (tool)
                {
                    case AnnotationTool.Rectangle:
                        g.DrawRectangle(pen, rect.X + 4f * u, rect.Y + 5f * u, 16f * u, 14f * u);
                        break;
                    case AnnotationTool.Ellipse:
                        g.DrawEllipse(pen, rect.X + 4f * u, rect.Y + 5f * u, 16f * u, 14f * u);
                        break;
                    case AnnotationTool.Line:
                        g.DrawLine(pen, IconPoint(rect, 5f, 19f), IconPoint(rect, 19f, 5f));
                        break;
                    case AnnotationTool.Arrow:
                        g.DrawLine(pen, IconPoint(rect, 5f, 19f), IconPoint(rect, 19f, 5f));
                        g.DrawLine(pen, IconPoint(rect, 19f, 5f), IconPoint(rect, 11f, 5f));
                        g.DrawLine(pen, IconPoint(rect, 19f, 5f), IconPoint(rect, 19f, 13f));
                        break;
                    case AnnotationTool.Pen:
                        g.DrawLines(pen, new PointF[]
                        {
                            IconPoint(rect, 4f, 20f),
                            IconPoint(rect, 5.5f, 15.5f),
                            IconPoint(rect, 16.5f, 4.5f),
                            IconPoint(rect, 19.5f, 7.5f),
                            IconPoint(rect, 8.5f, 18.5f),
                            IconPoint(rect, 4f, 20f)
                        });
                        g.DrawLine(pen, IconPoint(rect, 5.5f, 15.5f), IconPoint(rect, 8.5f, 18.5f));
                        break;
                }
            }
        }

        private static void DrawHistoryIcon(Graphics g, HitButton button, RectangleF rect, Color color)
        {
            float u = rect.Width / 24f;
            using (Pen pen = new Pen(color, 1.85f * u))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                if (button == HitButton.Undo || button == HitButton.Redo)
                {
                    bool redo = button == HitButton.Redo;
                    using (GraphicsPath path = new GraphicsPath())
                    {
                        if (redo)
                        {
                            path.AddBezier(IconPoint(rect, 5f, 17f), IconPoint(rect, 5f, 10f), IconPoint(rect, 11f, 8f), IconPoint(rect, 17f, 10f));
                        }
                        else
                        {
                            path.AddBezier(IconPoint(rect, 19f, 17f), IconPoint(rect, 19f, 10f), IconPoint(rect, 13f, 8f), IconPoint(rect, 7f, 10f));
                        }
                        g.DrawPath(pen, path);
                    }
                    using (SolidBrush brush = new SolidBrush(color))
                    {
                        PointF[] head = redo
                            ? new PointF[] { IconPoint(rect, 20f, 10f), IconPoint(rect, 14f, 6f), IconPoint(rect, 14f, 14f) }
                            : new PointF[] { IconPoint(rect, 4f, 10f), IconPoint(rect, 10f, 6f), IconPoint(rect, 10f, 14f) };
                        g.FillPolygon(brush, head);
                    }
                }
                else if (button == HitButton.ClearShapes)
                {
                    g.DrawLine(pen, IconPoint(rect, 4f, 7f), IconPoint(rect, 20f, 7f));
                    g.DrawLines(pen, new PointF[]
                    {
                        IconPoint(rect, 9f, 7f), IconPoint(rect, 9f, 4.5f), IconPoint(rect, 15f, 4.5f), IconPoint(rect, 15f, 7f)
                    });
                    g.DrawLines(pen, new PointF[]
                    {
                        IconPoint(rect, 6.5f, 7f), IconPoint(rect, 7.5f, 20f), IconPoint(rect, 16.5f, 20f), IconPoint(rect, 17.5f, 7f)
                    });
                    g.DrawLine(pen, IconPoint(rect, 10f, 10.5f), IconPoint(rect, 10.5f, 16.5f));
                    g.DrawLine(pen, IconPoint(rect, 14f, 10.5f), IconPoint(rect, 13.5f, 16.5f));
                }
                else if (button == HitButton.Reselect)
                {
                    g.DrawLines(pen, new PointF[]
                    {
                        IconPoint(rect, 7f, 3f), IconPoint(rect, 7f, 17f), IconPoint(rect, 21f, 17f)
                    });
                    g.DrawLines(pen, new PointF[]
                    {
                        IconPoint(rect, 3f, 7f), IconPoint(rect, 17f, 7f), IconPoint(rect, 17f, 21f)
                    });
                }
            }
        }

        private static SizeF MeasureText(Graphics g, string text, Font font)
        {
            if (string.IsNullOrEmpty(text))
            {
                return SizeF.Empty;
            }
            using (StringFormat format = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                format.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces;
                return g.MeasureString(text, font, new SizeF(100000f, 100000f), format);
            }
        }

        private static void DrawLabel(Graphics g, string text, Font font, Color color, RectangleF rect, StringAlignment horizontal, StringAlignment vertical)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }
            using (StringFormat format = (StringFormat)StringFormat.GenericTypographic.Clone())
            using (SolidBrush brush = new SolidBrush(color))
            {
                format.Alignment = horizontal;
                format.LineAlignment = vertical;
                format.FormatFlags |= StringFormatFlags.NoWrap;
                format.Trimming = StringTrimming.None;
                g.DrawString(text, font, brush, rect, format);
            }
        }

        private static string TrimToWidth(Graphics g, string text, Font font, float maxWidth)
        {
            if (maxWidth <= 0f || string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }
            if (MeasureText(g, text, font).Width <= maxWidth)
            {
                return text;
            }
            const string ellipsis = "…";
            int low = 0;
            int high = text.Length;
            while (low < high)
            {
                int mid = (low + high + 1) / 2;
                float width = MeasureText(g, text.Substring(0, mid) + ellipsis, font).Width;
                if (width <= maxWidth)
                {
                    low = mid;
                }
                else
                {
                    high = mid - 1;
                }
            }
            return low <= 0 ? ellipsis : text.Substring(0, low) + ellipsis;
        }

        private static GraphicsPath RoundRect(RectangleF rect, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float diameter = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
            if (diameter <= 0.01f)
            {
                path.AddRectangle(rect);
                return path;
            }
            path.AddArc(rect.X, rect.Y, diameter, diameter, 180f, 90f);
            path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270f, 90f);
            path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0f, 90f);
            path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        private static void FillRounded(Graphics g, RectangleF rect, float radius, Color color)
        {
            if (rect.Width <= 0f || rect.Height <= 0f)
            {
                return;
            }
            using (GraphicsPath path = RoundRect(rect, radius))
            using (SolidBrush brush = new SolidBrush(color))
            {
                g.FillPath(brush, path);
            }
        }

        private static void DrawRoundedBorder(Graphics g, RectangleF rect, float radius, Color color, float width)
        {
            if (rect.Width <= width || rect.Height <= width)
            {
                return;
            }
            RectangleF inset = RectangleF.Inflate(rect, -width / 2f, -width / 2f);
            using (GraphicsPath path = RoundRect(inset, Math.Max(0f, radius - width / 2f)))
            using (Pen pen = new Pen(color, width))
            {
                pen.LineJoin = LineJoin.Round;
                g.DrawPath(pen, path);
            }
        }

        private static void DrawShadow(Graphics g, RectangleF rect, float radius, float spread, float offsetY, int alpha, int layers)
        {
            for (int i = layers; i >= 1; i--)
            {
                float grow = spread * i / layers;
                RectangleF layer = RectangleF.Inflate(rect, grow, grow);
                layer.Y += offsetY;
                using (GraphicsPath path = RoundRect(layer, radius + grow))
                using (SolidBrush brush = new SolidBrush(Color.FromArgb(alpha, 0, 0, 0)))
                {
                    g.FillPath(brush, path);
                }
            }
        }

        private static Point ClampPoint(Point point, int width, int height)
        {
            return new Point(
                Math.Max(0, Math.Min(width, point.X)),
                Math.Max(0, Math.Min(height, point.Y)));
        }

        private static Rectangle NormalizeRect(Point start, Point end)
        {
            int x = Math.Min(start.X, end.X);
            int y = Math.Min(start.Y, end.Y);
            return new Rectangle(x, y, Math.Abs(end.X - start.X), Math.Abs(end.Y - start.Y));
        }

        private HitButton ButtonAt(Point point)
        {
            if (mode != Mode.Selected && mode != Mode.Annotating)
            {
                return HitButton.None;
            }
            for (int i = barHits.Count - 1; i >= 0; i--)
            {
                BarHit hit = barHits[i];
                if (hit.Rect.Contains(point.X, point.Y))
                {
                    return hit.Button;
                }
            }
            return HitButton.None;
        }

        private bool IsChrome(Point point)
        {
            return topBarRect.Contains(point) || actionBarRect.Contains(point);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            Keys modifiers = keyData & Keys.Modifiers;
            bool control = (modifiers & Keys.Control) == Keys.Control;
            bool shift = (modifiers & Keys.Shift) == Keys.Shift;
            if (key == Keys.Escape)
            {
                Cancel();
                return true;
            }
            if (key == Keys.Enter && mode == Mode.Selected)
            {
                Confirm();
                return true;
            }
            if (control && mode == Mode.Selected && key == Keys.Z)
            {
                if (shift) Redo(); else Undo();
                return true;
            }
            if (control && mode == Mode.Selected && key == Keys.Y)
            {
                Redo();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (!chromeVisible)
            {
                return;
            }
            if (mode == Mode.Dragging || mode == Mode.Annotating)
            {
                return;
            }
            if (e.Button == MouseButtons.Right)
            {
                Cancel();
                return;
            }
            if (e.Button != MouseButtons.Left)
            {
                return;
            }

            HitButton hit = ButtonAt(e.Location);
            if (hit != HitButton.None)
            {
                pressedButton = hit;
                hoverButton = hit;
                Invalidate();
                return;
            }
            if (IsChrome(e.Location))
            {
                return;
            }

            if (mode == Mode.Selected)
            {
                if (selection.Contains(e.Location))
                {
                    BeginAnnotation(e.Location);
                }
                return;
            }

            mode = Mode.Dragging;
            dragging = true;
            draft = null;
            dragStart = ClampPoint(e.Location, screenshot.Width, screenshot.Height);
            selection = new Rectangle(dragStart.X, dragStart.Y, 0, 0);
            hoverButton = HitButton.None;
            pressedButton = HitButton.None;
            try
            {
                Capture = true;
            }
            catch
            {
            }
            Cursor = Cursors.Cross;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!chromeVisible)
            {
                return;
            }
            if (mode == Mode.Dragging && dragging)
            {
                Point end = ClampPoint(e.Location, screenshot.Width, screenshot.Height);
                selection = NormalizeRect(dragStart, end);
                Invalidate();
                return;
            }
            if (mode == Mode.Annotating && draft != null)
            {
                UpdateDraft(e.Location);
                Invalidate();
                return;
            }

            HitButton hit = ButtonAt(e.Location);
            if (hit != hoverButton)
            {
                hoverButton = hit;
                Invalidate();
            }
            UpdateCursor(e.Location, hit);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!chromeVisible)
            {
                return;
            }
            if (e.Button != MouseButtons.Left)
            {
                return;
            }
            if (mode == Mode.Annotating && draft != null)
            {
                UpdateDraft(e.Location);
                Annotation finished = draft;
                draft = null;
                try
                {
                    Capture = false;
                }
                catch
                {
                }
                if (IsAnnotationValid(finished))
                {
                    annotations.Add(finished);
                    redoStack.Clear();
                }
                mode = Mode.Selected;
                hoverButton = ButtonAt(e.Location);
                UpdateCursor(e.Location, hoverButton);
                Invalidate();
                return;
            }
            if (mode == Mode.Dragging && dragging)
            {
                dragging = false;
                Point end = ClampPoint(e.Location, screenshot.Width, screenshot.Height);
                selection = NormalizeRect(dragStart, end);
                try
                {
                    Capture = false;
                }
                catch
                {
                }
                if (selection.Width < 4 || selection.Height < 4)
                {
                    selection = Rectangle.Empty;
                    mode = Mode.Idle;
                }
                else
                {
                    annotations.Clear();
                    redoStack.Clear();
                    draft = null;
                    mode = Mode.Selected;
                }
                hoverButton = ButtonAt(e.Location);
                UpdateCursor(e.Location, hoverButton);
                Invalidate();
                return;
            }

            if (pressedButton != HitButton.None)
            {
                HitButton pressed = pressedButton;
                pressedButton = HitButton.None;
                HitButton released = ButtonAt(e.Location);
                if (released == pressed)
                {
                    if (pressed == HitButton.Cancel)
                    {
                        Cancel();
                        return;
                    }
                    if (pressed == HitButton.Confirm)
                    {
                        Confirm();
                        return;
                    }
                    ActivateButton(pressed);
                    hoverButton = HitButton.None;
                    UpdateCursor(e.Location, HitButton.None);
                    Invalidate();
                    return;
                }
                if (!IsDisposed)
                {
                    hoverButton = ButtonAt(e.Location);
                    UpdateCursor(e.Location, hoverButton);
                    Invalidate();
                }
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (mode != Mode.Dragging && mode != Mode.Annotating && pressedButton == HitButton.None && hoverButton != HitButton.None)
            {
                hoverButton = HitButton.None;
                Invalidate();
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (mode == Mode.Annotating && draft != null && !Capture)
            {
                draft = null;
                mode = Mode.Selected;
                hoverButton = HitButton.None;
                pressedButton = HitButton.None;
                Invalidate();
                return;
            }
            if (mode == Mode.Dragging && dragging && !Capture)
            {
                dragging = false;
                selection = Rectangle.Empty;
                mode = Mode.Idle;
                hoverButton = HitButton.None;
                Invalidate();
            }
        }

        private void UpdateCursor(Point point, HitButton hit)
        {
            if (hit != HitButton.None)
            {
                Cursor = Cursors.Hand;
                return;
            }
            if (mode == Mode.Selected)
            {
                Cursor = !IsChrome(point) && selection.Contains(point) ? Cursors.Cross : Cursors.Default;
                return;
            }
            if (mode == Mode.Dragging || mode == Mode.Annotating)
            {
                Cursor = Cursors.Cross;
                return;
            }
            Cursor = IsChrome(point) ? Cursors.Default : Cursors.Cross;
        }

        private float StrokeWidthForIndex(int index)
        {
            int safe = Math.Max(0, Math.Min(ShapeStrokeWidths.Length - 1, index));
            return ShapeStrokeWidths[safe] * scale;
        }

        private Point ClampToSelection(Point point)
        {
            int x = Math.Max(selection.Left, Math.Min(selection.Right, point.X));
            int y = Math.Max(selection.Top, Math.Min(selection.Bottom, point.Y));
            return new Point(x, y);
        }

        private void BeginAnnotation(Point location)
        {
            Point start = ClampPoint(location, screenshot.Width, screenshot.Height);
            draft = new Annotation(activeTool, start, start, ShapePalette[activeColorIndex], StrokeWidthForIndex(activeWidthIndex));
            mode = Mode.Annotating;
            hoverButton = HitButton.None;
            pressedButton = HitButton.None;
            try
            {
                Capture = true;
            }
            catch
            {
            }
            Cursor = Cursors.Cross;
            Invalidate();
        }

        private void UpdateDraft(Point location)
        {
            if (draft == null)
            {
                return;
            }
            Point point = ClampToSelection(location);
            if (draft.Tool == AnnotationTool.Pen)
            {
                PointF last = draft.Points[draft.Points.Count - 1];
                float dx = point.X - last.X;
                float dy = point.Y - last.Y;
                if (dx * dx + dy * dy >= 1f)
                {
                    draft.Points.Add(new PointF(point.X, point.Y));
                    draft.End = new PointF(point.X, point.Y);
                }
            }
            else
            {
                draft.End = new PointF(point.X, point.Y);
            }
        }

        private bool IsAnnotationValid(Annotation shape)
        {
            if (shape == null)
            {
                return false;
            }
            if (shape.Tool == AnnotationTool.Line || shape.Tool == AnnotationTool.Arrow)
            {
                float dx = shape.End.X - shape.Start.X;
                float dy = shape.End.Y - shape.Start.Y;
                return dx * dx + dy * dy >= 9f;
            }
            if (shape.Tool == AnnotationTool.Pen)
            {
                if (shape.Points == null || shape.Points.Count < 2)
                {
                    return false;
                }
                float length = 0f;
                for (int i = 1; i < shape.Points.Count; i++)
                {
                    float dx = shape.Points[i].X - shape.Points[i - 1].X;
                    float dy = shape.Points[i].Y - shape.Points[i - 1].Y;
                    length += (float)Math.Sqrt(dx * dx + dy * dy);
                }
                return length >= 2f;
            }
            return Math.Abs(shape.End.X - shape.Start.X) >= 3f && Math.Abs(shape.End.Y - shape.Start.Y) >= 3f;
        }

        private void Undo()
        {
            if (annotations.Count == 0)
            {
                return;
            }
            Annotation removed = annotations[annotations.Count - 1];
            annotations.RemoveAt(annotations.Count - 1);
            redoStack.Push(removed);
            Invalidate();
        }

        private void Redo()
        {
            if (redoStack.Count == 0)
            {
                return;
            }
            annotations.Add(redoStack.Pop());
            Invalidate();
        }

        private void ClearShapes()
        {
            if (annotations.Count == 0 && redoStack.Count == 0)
            {
                return;
            }
            annotations.Clear();
            redoStack.Clear();
            draft = null;
            Invalidate();
        }

        private void BeginReselect()
        {
            draft = null;
            annotations.Clear();
            redoStack.Clear();
            selection = Rectangle.Empty;
            mode = Mode.Idle;
            hoverButton = HitButton.None;
            pressedButton = HitButton.None;
            Cursor = Cursors.Cross;
            Invalidate();
        }

        private void ActivateButton(HitButton button)
        {
            switch (button)
            {
                case HitButton.Undo:
                    Undo();
                    break;
                case HitButton.Redo:
                    Redo();
                    break;
                case HitButton.ClearShapes:
                    ClearShapes();
                    break;
                case HitButton.Reselect:
                    BeginReselect();
                    break;
                case HitButton.ToolRectangle:
                    activeTool = AnnotationTool.Rectangle;
                    break;
                case HitButton.ToolEllipse:
                    activeTool = AnnotationTool.Ellipse;
                    break;
                case HitButton.ToolLine:
                    activeTool = AnnotationTool.Line;
                    break;
                case HitButton.ToolArrow:
                    activeTool = AnnotationTool.Arrow;
                    break;
                case HitButton.ToolPen:
                    activeTool = AnnotationTool.Pen;
                    break;
                case HitButton.Width2:
                    activeWidthIndex = 0;
                    break;
                case HitButton.Width4:
                    activeWidthIndex = 1;
                    break;
                case HitButton.Width6:
                    activeWidthIndex = 2;
                    break;
                case HitButton.Width9:
                    activeWidthIndex = 3;
                    break;
                case HitButton.ColorRed:
                    activeColorIndex = 0;
                    break;
                case HitButton.ColorOrange:
                    activeColorIndex = 1;
                    break;
                case HitButton.ColorYellow:
                    activeColorIndex = 2;
                    break;
                case HitButton.ColorGreen:
                    activeColorIndex = 3;
                    break;
                case HitButton.ColorBlue:
                    activeColorIndex = 4;
                    break;
                case HitButton.ColorWhite:
                    activeColorIndex = 5;
                    break;
                case HitButton.ColorBlack:
                    activeColorIndex = 6;
                    break;
            }
        }

        private void Confirm()
        {
            if (mode != Mode.Selected)
            {
                return;
            }
            Rectangle rect = Rectangle.Intersect(selection, new Rectangle(0, 0, screenshot.Width, screenshot.Height));
            if (rect.Width < 4 || rect.Height < 4)
            {
                return;
            }
            selectedRect = rect;
            outcome = OverlayOutcome.Confirmed;
            Close();
        }

        /// <summary>
        /// Renders the confirmed annotations onto the already-cropped bitmap.
        /// Their coordinates stay in full-screenshot space; only the graphics
        /// surface is translated so live preview and output share one painter.
        /// </summary>
        public void DrawAnnotations(Graphics g, Rectangle crop)
        {
            if (annotations.Count == 0)
            {
                return;
            }
            GraphicsState state = g.Save();
            try
            {
                g.PageUnit = GraphicsUnit.Pixel;
                g.TranslateTransform(-crop.X, -crop.Y);
                AnnotationPainter.Draw(g, annotations, null, scale);
            }
            finally
            {
                g.Restore(state);
            }
        }

        private void Cancel()
        {
            outcome = OverlayOutcome.Cancelled;
            selectedRect = null;
            Close();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (dimmed != null)
                {
                    dimmed.Dispose();
                    dimmed = null;
                }
                if (titleFont != null) titleFont.Dispose();
                if (textFont != null) textFont.Dispose();
                if (hintFont != null) hintFont.Dispose();
                if (smallFont != null) smallFont.Dispose();
                if (keyFont != null) keyFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal static class Program
    {
        private const string ClipboardFailureMarker = "DSH_SCREENSHOT_CLIPBOARD_FAILED: ";

        private static string ReadRequest()
        {
            using (Stream input = Console.OpenStandardInput())
            using (StreamReader reader = new StreamReader(input, Encoding.UTF8, false, 1024, true))
            {
                return reader.ReadToEnd();
            }
        }

        private static void WriteStderr(string text)
        {
            try
            {
                using (Stream error = Console.OpenStandardError())
                {
                    byte[] bytes = new UTF8Encoding(false).GetBytes(text ?? string.Empty);
                    error.Write(bytes, 0, bytes.Length);
                    error.Flush();
                }
            }
            catch
            {
            }
        }

        private static void WritePng(byte[] png)
        {
            using (Stream output = Console.OpenStandardOutput())
            {
                output.Write(png, 0, png.Length);
                output.Flush();
            }
        }

        /// <summary>
        /// Puts the confirmed crop on the Windows clipboard in the two forms
        /// desktop apps actually consume: a GDI bitmap (CF_BITMAP/CF_DIB) for
        /// classic editors and a lossless PNG stream for browsers, chat apps
        /// and clipboard managers. copy=true flushes the data to the clipboard
        /// so it survives this helper process exiting.
        /// </summary>
        private static void CopyToClipboard(Bitmap crop, byte[] pngBytes)
        {
            using (MemoryStream pngStream = new MemoryStream(pngBytes, false))
            {
                DataObject data = new DataObject();
                data.SetData(DataFormats.Bitmap, true, crop);
                data.SetData("PNG", false, pngStream);
                Clipboard.SetDataObject(data, true, 10, 100);
            }
        }

        [STAThread]
        public static int Main(string[] args)
        {
            Request request;
            try
            {
                string json = ReadRequest();
                request = new JavaScriptSerializer().Deserialize<Request>(json);
                if (request == null)
                {
                    throw new InvalidOperationException("Incomplete overlay request.");
                }
                if (request.labels == null)
                {
                    request.labels = new Labels();
                }
            }
            catch (Exception error)
            {
                WriteStderr("Could not read the overlay request: " + error.Message);
                return 2;
            }

            CaptureResult capture = null;
            OverlayForm form = null;
            try
            {
                Native.EnableDpiAwareness();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);

                capture = CaptureResult.CaptureVisible();
                form = new OverlayForm(request, capture);
                form.PrepareHideAfterFirstFrame();
                Application.Run(form);

                if (form.FatalError != null)
                {
                    throw form.FatalError;
                }
                if (form.Outcome == OverlayOutcome.Confirmed && form.SelectedRect.HasValue)
                {
                    Rectangle rect = Rectangle.Intersect(
                        form.SelectedRect.Value,
                        new Rectangle(0, 0, capture.Image.Width, capture.Image.Height));
                    if (rect.Width <= 0 || rect.Height <= 0)
                    {
                        throw new InvalidOperationException("The selected region is empty.");
                    }
                    using (Bitmap crop = capture.Image.Clone(rect, PixelFormat.Format32bppArgb))
                    using (MemoryStream png = new MemoryStream())
                    {
                        // Bake confirmed shapes into the crop once; the same
                        // annotated PNG bytes go to both Harness and clipboard.
                        if (form.AnnotationCount > 0)
                        {
                            using (Graphics canvas = Graphics.FromImage(crop))
                            {
                                form.DrawAnnotations(canvas, rect);
                            }
                        }
                        crop.Save(png, ImageFormat.Png);
                        byte[] pngBytes = png.ToArray();
                        // Copying is part of confirming the screenshot, but a
                        // locked/failed clipboard must not lose the attachment:
                        // report it on stderr and still send the PNG to Harness.
                        try
                        {
                            CopyToClipboard(crop, pngBytes);
                        }
                        catch (Exception clipboardError)
                        {
                            WriteStderr(ClipboardFailureMarker + clipboardError.Message);
                        }
                        WritePng(pngBytes);
                    }
                }
                return 0;
            }
            catch (Exception error)
            {
                WriteStderr(error.Message);
                return 1;
            }
            finally
            {
                if (form != null)
                {
                    form.Dispose();
                }
                if (capture != null)
                {
                    capture.Dispose();
                }
            }
        }
    }
}

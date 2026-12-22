using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace KeepPassword.App.Platform.Mac;

/// <summary>抓取当前屏幕像素，仅用于本地识别验证码二维码。</summary>
[SupportedOSPlatform("macos")]
internal static class MacOsScreenCapture
{
    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const uint OnScreenOnly = 1;
    private const uint ImageDefault = 0;
    private const uint BitmapByteOrder32Little = 2u << 12;
    private const uint ImageAlphaPremultipliedFirst = 2;

    public static bool RequestAccess()
    {
        try
        {
            return CGPreflightScreenCaptureAccess() || CGRequestScreenCaptureAccess();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return true;
        }
    }

    public static (byte[] Pixels, int Width, int Height)? Capture()
    {
        var image = CGWindowListCreateImage(CGRectInfinite, OnScreenOnly, 0, ImageDefault);
        if (image == 0)
        {
            return null;
        }

        try
        {
            var width = (int)CGImageGetWidth(image);
            var height = (int)CGImageGetHeight(image);
            if (width <= 0 || height <= 0)
            {
                return null;
            }

            var pixels = new byte[checked(width * height * 4)];
            var colorSpace = CGColorSpaceCreateDeviceRGB();
            if (colorSpace == 0)
            {
                return null;
            }

            try
            {
                var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                try
                {
                    var context = CGBitmapContextCreate(
                        handle.AddrOfPinnedObject(),
                        (nuint)width,
                        (nuint)height,
                        8,
                        (nuint)(width * 4),
                        colorSpace,
                        BitmapByteOrder32Little | ImageAlphaPremultipliedFirst);
                    if (context == 0)
                    {
                        return null;
                    }

                    try
                    {
                        CGContextDrawImage(context, new CGRect(0, 0, width, height), image);
                    }
                    finally
                    {
                        CGContextRelease(context);
                    }
                }
                finally
                {
                    handle.Free();
                }
            }
            finally
            {
                CGColorSpaceRelease(colorSpace);
            }

            return (pixels, width, height);
        }
        finally
        {
            CGImageRelease(image);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CGRect
    {
        public double X;
        public double Y;
        public double Width;
        public double Height;

        public CGRect(double x, double y, double width, double height)
        {
            X = x;
            Y = y;
            Width = width;
            Height = height;
        }
    }

    private static readonly CGRect CGRectInfinite = new(double.NegativeInfinity, double.NegativeInfinity, double.PositiveInfinity, double.PositiveInfinity);

    [DllImport(CoreGraphics)]
    private static extern nint CGWindowListCreateImage(CGRect screenBounds, uint listOption, uint windowId, uint imageOption);

    [DllImport(CoreGraphics)]
    private static extern nuint CGImageGetWidth(nint image);

    [DllImport(CoreGraphics)]
    private static extern nuint CGImageGetHeight(nint image);

    [DllImport(CoreGraphics)]
    private static extern void CGImageRelease(nint image);

    [DllImport(CoreGraphics)]
    private static extern nint CGColorSpaceCreateDeviceRGB();

    [DllImport(CoreGraphics)]
    private static extern void CGColorSpaceRelease(nint space);

    [DllImport(CoreGraphics)]
    private static extern nint CGBitmapContextCreate(nint data, nuint width, nuint height, nuint bitsPerComponent, nuint bytesPerRow, nint space, uint bitmapInfo);

    [DllImport(CoreGraphics)]
    private static extern void CGContextDrawImage(nint context, CGRect rect, nint image);

    [DllImport(CoreGraphics)]
    private static extern void CGContextRelease(nint context);

    [DllImport(CoreGraphics)]
    private static extern bool CGPreflightScreenCaptureAccess();

    [DllImport(CoreGraphics)]
    private static extern bool CGRequestScreenCaptureAccess();
}

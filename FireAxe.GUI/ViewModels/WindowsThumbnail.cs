using System;
using System.IO;
using System.Runtime.InteropServices;

namespace FireAxe.ViewModels;

// WIC pulls pixels through a scaler. Only the destination BGRA surface is allocated here.

internal sealed record WindowsThumbnail(int Width, int Height, byte[] Pixels)
{
    public static WindowsThumbnail Decode(string path, int edge)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var factory = (IFactory)Activator.CreateInstance(Type.GetTypeFromCLSID(
            new Guid("cacaf262-9370-4615-a13b-9f5539da4c0a"), true)!)!;
        IDecoder? decoder = null;
        ISource? frame = null;
        IScaler? scaler = null;
        IConverter? converter = null;
        try
        {
            factory.FromFile(Path.GetFullPath(path), 0, 0x80000000, 0, out decoder);
            decoder.GetFrame(0, out frame);
            frame.GetSize(out int w, out int h);
            if (w <= 0 || h <= 0) throw new InvalidDataException();
            double scale = Math.Min(1, (double)edge / Math.Max(w, h));
            int width = Math.Max(1, (int)Math.Round(w * scale));
            int height = Math.Max(1, (int)Math.Round(h * scale));
            factory.CreateScaler(out scaler);
            scaler.Initialize(frame, width, height, 2);
            factory.CreateConverter(out converter);
            Guid pbgra = new("6fddc324-4e03-4bfe-b185-3d77768dc910");
            converter.Initialize(scaler, ref pbgra, 0, 0, 0, 0);
            var pixels = new byte[checked(width * height * 4)];
            converter.CopyPixels(0, width * 4, pixels.Length, pixels);
            return new(width, height, pixels);
        }
        catch (COMException ex) { throw new InvalidDataException("Invalid preview image", ex); }
        finally
        {
            if (converter != null) Marshal.ReleaseComObject(converter);
            if (scaler != null) Marshal.ReleaseComObject(scaler);
            if (frame != null) Marshal.ReleaseComObject(frame);
            if (decoder != null) Marshal.ReleaseComObject(decoder);
            Marshal.ReleaseComObject(factory);
        }
    }

    // Keep unused methods in Windows SDK vtable order.
    [ComImport, Guid("ec5ec8a9-c395-4314-9c77-54d7a935ff70"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFactory
    {
        void FromFile([MarshalAs(UnmanagedType.LPWStr)] string path, nint vendor, uint access, int options, out IDecoder decoder);
        void FromStream();
        void FromHandle();
        void ComponentInfo();
        void Decoder();
        void Encoder();
        void Palette();
        void CreateConverter(out IConverter converter);
        void CreateScaler(out IScaler scaler);
    }

    [ComImport, Guid("9edde9e7-8dee-47ea-99df-e6faf2ed44bf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDecoder
    {
        void QueryCapability();
        void Initialize();
        void GetContainerFormat();
        void GetDecoderInfo();
        void CopyPalette();
        void GetMetadataQueryReader();
        void GetPreview();
        void GetColorContexts();
        void GetThumbnail();
        void GetFrameCount();
        void GetFrame(int index, out ISource frame);
    }

    [ComImport, Guid("00000120-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISource
    {
        void GetSize(out int width, out int height);
    }

    [ComImport, Guid("00000302-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IScaler
    {
        void GetSize();
        void GetPixelFormat();
        void GetResolution();
        void CopyPalette();
        void CopyPixels();
        void Initialize(ISource source, int width, int height, int mode);
    }

    [ComImport, Guid("00000301-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IConverter
    {
        void GetSize();
        void GetPixelFormat();
        void GetResolution();
        void CopyPalette();
        void CopyPixels(nint rect, int stride, int size, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] pixels);
        void Initialize(IScaler source, ref Guid format, int dither, nint palette, double threshold, int translate);
    }
}

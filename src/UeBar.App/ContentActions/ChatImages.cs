// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using UeBar.Core.Modules;

namespace UeBar.App.ContentActions;

/// <summary>An image ready for a chat message (PNG) or why not.</summary>
internal sealed record PreparedImage(byte[]? Png, string? Problem, bool WasScaled = false);

/// <summary>
/// Images for the chat (P3-3): from the clipboard, from dropped or chosen files. Every image becomes a PNG of at most
/// <see cref="ChatLimits.MaxImageBytes"/>; a bigger one is scaled down once (long side <see cref="ScaledLongSide"/>
/// pixels), and refused if it is still too big. Memory only – nothing is written to a file.
/// </summary>
internal static class ChatImages
{
    /// <summary>Files bigger than this are not read at all.</summary>
    public const long MaxFileBytes = 50L * 1024 * 1024;

    /// <summary>Long side of a scaled-down image.</summary>
    public const int ScaledLongSide = 2000;

    private static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".ico", ".webp", ".heic", ".jxr"];

    public static bool IsImageFile(string path) =>
        Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Image files in a drag or paste (file drop list), or none.</summary>
    public static IReadOnlyList<string> ImageFiles(IDataObject data)
    {
        try
        {
            return data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files
                ? [.. files.Where(f => IsImageFile(f) && File.Exists(f))]
                : [];
        }
        catch (Exception ex) when (ex is COMException or ExternalException or InvalidOperationException)
        {
            return [];
        }
    }

    /// <summary>Has the data a picture (bitmap) or image files.</summary>
    public static bool HasImage(IDataObject data)
    {
        try
        {
            return data.GetDataPresent(DataFormats.Bitmap) || data.GetDataPresent("PNG") || ImageFiles(data).Count > 0;
        }
        catch (Exception ex) when (ex is COMException or ExternalException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>The pictures of the data (clipboard or drop): files first, otherwise the bitmap.</summary>
    public static IReadOnlyList<(PreparedImage Image, string? Name)> Read(IDataObject data)
    {
        var files = ImageFiles(data);
        if (files.Count > 0)
        {
            return [.. files.Select(f => (FromFile(f), (string?)Path.GetFileName(f)))];
        }

        try
        {
            // "PNG" keeps transparency (browsers, Office); the bitmap is the fallback (screenshots).
            if (data.GetDataPresent("PNG") && data.GetData("PNG") is MemoryStream png)
            {
                return [(FromBytes(png.ToArray()), null)];
            }

            if (data.GetDataPresent(DataFormats.Bitmap) && data.GetData(DataFormats.Bitmap) is BitmapSource bitmap)
            {
                return [(FromBitmap(bitmap), null)];
            }
        }
        catch (Exception ex) when (ex is COMException or ExternalException or InvalidOperationException or OutOfMemoryException)
        {
            return [(new PreparedImage(null, ex.Message), null)];
        }

        return [];
    }

    public static PreparedImage FromFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.Length > MaxFileBytes)
            {
                return new PreparedImage(null, Localization.Loc.F("Chat_ImageFileTooBig", info.Name, MaxFileBytes / (1024 * 1024)));
            }

            return FromBytes(File.ReadAllBytes(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new PreparedImage(null, ex.Message);
        }
    }

    /// <summary>Any image file content → PNG (≤ 5 MB).</summary>
    public static PreparedImage FromBytes(byte[] data)
    {
        try
        {
            var decoder = BitmapDecoder.Create(new MemoryStream(data), BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0)
            {
                return new PreparedImage(null, Localization.Loc.Get("Chat_ImageUnreadable"));
            }

            // A PNG that is small enough goes as it is.
            if (decoder is PngBitmapDecoder && data.Length <= ChatLimits.MaxImageBytes)
            {
                return new PreparedImage(data, null);
            }

            return FromBitmap(decoder.Frames[0]);
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException or COMException or OverflowException)
        {
            return new PreparedImage(null, Localization.Loc.Get("Chat_ImageUnreadable"));
        }
    }

    public static PreparedImage FromBitmap(BitmapSource bitmap)
    {
        var png = Encode(bitmap);
        if (png.Length <= ChatLimits.MaxImageBytes)
        {
            return new PreparedImage(png, null);
        }

        var longSide = Math.Max(bitmap.PixelWidth, bitmap.PixelHeight);
        if (longSide > ScaledLongSide)
        {
            var scale = (double)ScaledLongSide / longSide;
            var scaled = new TransformedBitmap(bitmap, new ScaleTransform(scale, scale));
            png = Encode(scaled);
            if (png.Length <= ChatLimits.MaxImageBytes)
            {
                return new PreparedImage(png, null, WasScaled: true);
            }
        }

        return new PreparedImage(null, Localization.Loc.F("Chat_ImageTooBig", ChatLimits.MaxImageBytes / (1024 * 1024)));
    }

    public static byte[] Encode(BitmapSource bitmap)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>A small picture of the PNG (decoded at <paramref name="height"/> pixels), or null.</summary>
    public static BitmapImage? Thumbnail(byte[] png, int height)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = new MemoryStream(png);
            if (height > 0)
            {
                image.DecodePixelHeight = height;
            }

            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException or COMException)
        {
            return null;
        }
    }
}

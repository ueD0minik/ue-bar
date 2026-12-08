// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Dominik Poschinger

using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using UeBar.Bar;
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
    public static IReadOnlyList<string> ImageFiles(IDataObject data) => [.. Files(data).Where(f => IsImageFile(f) && File.Exists(f))];

    /// <summary>All files of a file drop list (Explorer "Copy"), or none.</summary>
    public static IReadOnlyList<string> Files(IDataObject data)
    {
        try
        {
            return data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files ? files : [];
        }
        catch (Exception ex) when (ex is COMException or ExternalException or InvalidOperationException)
        {
            return [];
        }
    }

    /// <summary>The text of the data, or null (only white space counts as none).</summary>
    public static string? Text(IDataObject data)
    {
        try
        {
            return data.GetDataPresent(DataFormats.UnicodeText, true) && data.GetData(DataFormats.UnicodeText, true) is string text && !string.IsNullOrWhiteSpace(text)
                ? text
                : null;
        }
        catch (Exception ex) when (ex is COMException or ExternalException or InvalidOperationException or OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>CF_DIBV5 (17) – WPF has no name of its own for it.</summary>
    private static string DibV5 => DataFormats.GetDataFormat(17).Name;

    /// <summary>
    /// P3-3-Fix 1: has the data a picture – PNG (browsers, Office, ue Bar), CF_DIBV5 / CF_DIB (snipping tool, most apps),
    /// CF_BITMAP, or a simple HTML with the picture right in it (data: URL). Image files are not a picture here.
    /// </summary>
    public static bool HasPicture(IDataObject data)
    {
        try
        {
            return data.GetDataPresent("PNG", false)
                || data.GetDataPresent(DibV5, false)
                || data.GetDataPresent(DataFormats.Dib, false)
                || data.GetDataPresent(DataFormats.Bitmap, true)
                || HtmlPicture(data) is not null;
        }
        catch (Exception ex) when (ex is COMException or ExternalException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Has the data a picture or image files (drag and drop).</summary>
    public static bool HasImage(IDataObject data) => HasPicture(data) || ImageFiles(data).Count > 0;

    /// <summary>What Ctrl+V in the chat does with the data (<see cref="ChatPasteRules"/>).</summary>
    public static ChatPaste Decide(IDataObject data)
    {
        var files = Files(data);
        var images = files.Count(f => IsImageFile(f) && File.Exists(f));
        return ChatPasteRules.Decide(Text(data) is not null, HasPicture(data), images, files.Count - images);
    }

    /// <summary>The pictures of the data (clipboard or drop): image files first, otherwise the picture.</summary>
    public static IReadOnlyList<(PreparedImage Image, string? Name)> Read(IDataObject data)
    {
        var files = ImageFiles(data);
        if (files.Count > 0)
        {
            return [.. files.Select(f => (FromFile(f), (string?)Path.GetFileName(f)))];
        }

        return ReadPicture(data) is { } picture ? [(picture, null)] : [];
    }

    /// <summary>The picture of the data (not files): PNG, then DIBV5/DIB, then the bitmap, then a picture in HTML.</summary>
    public static PreparedImage? ReadPicture(IDataObject data)
    {
        try
        {
            // "PNG" keeps transparency (browsers, Office).
            if (data.GetDataPresent("PNG", false) && Bytes(data.GetData("PNG", false)) is { Length: > 0 } png)
            {
                return FromBytes(png);
            }

            foreach (var format in new[] { DibV5, DataFormats.Dib })
            {
                if (data.GetDataPresent(format, false) && Bytes(data.GetData(format, false)) is { Length: > 40 } dib && FromDib(dib) is { Png: not null } fromDib)
                {
                    return fromDib;
                }
            }

            if (data.GetDataPresent(DataFormats.Bitmap, true) && data.GetData(DataFormats.Bitmap, true) is BitmapSource bitmap)
            {
                return FromBitmap(bitmap);
            }

            if (HtmlPicture(data) is { } embedded)
            {
                return FromBytes(embedded);
            }
        }
        catch (Exception ex) when (ex is COMException or ExternalException or InvalidOperationException or OutOfMemoryException or ArgumentException)
        {
            return new PreparedImage(null, ex.Message);
        }

        return null;
    }

    private static byte[]? Bytes(object? value) => value switch
    {
        MemoryStream stream => stream.ToArray(),
        byte[] bytes => bytes,
        _ => null,
    };

    /// <summary>A device independent bitmap (CF_DIB/CF_DIBV5: header, maybe colors and masks, pixels) made a BMP file and decoded.</summary>
    internal static PreparedImage? FromDib(byte[] dib)
    {
        var headerSize = BitConverter.ToInt32(dib, 0);
        if (headerSize < 40 || headerSize > dib.Length)
        {
            return null;
        }

        var bitCount = BitConverter.ToInt16(dib, 14);
        var compression = BitConverter.ToInt32(dib, 16);
        var colorsUsed = BitConverter.ToInt32(dib, 32);
        var colors = colorsUsed != 0 ? colorsUsed : bitCount <= 8 ? 1 << bitCount : 0;
        var masks = headerSize == 40 ? compression switch { 3 => 12, 6 => 16, _ => 0 } : 0; // BI_BITFIELDS / BI_ALPHABITFIELDS
        var offset = 14 + headerSize + masks + (colors * 4);
        var file = new byte[14 + dib.Length];
        file[0] = (byte)'B';
        file[1] = (byte)'M';
        BitConverter.GetBytes(file.Length).CopyTo(file, 2);
        BitConverter.GetBytes(offset).CopyTo(file, 10);
        dib.CopyTo(file, 14);
        return FromBytes(file);
    }

    /// <summary>A picture right in the HTML of the data (<c>&lt;img src="data:image/…;base64,…"&gt;</c>), or null – no download.</summary>
    internal static byte[]? HtmlPicture(IDataObject data)
    {
        try
        {
            if (!data.GetDataPresent(DataFormats.Html, false) || data.GetData(DataFormats.Html, false) is not string html)
            {
                return null;
            }

            var match = System.Text.RegularExpressions.Regex.Match(html, "src=[\"']data:image/(?:png|jpe?g|gif|bmp|webp);base64,([A-Za-z0-9+/=]+)[\"']", System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
            return match.Success && match.Groups[1].Length < MaxFileBytes ? Convert.FromBase64String(match.Groups[1].Value) : null;
        }
        catch (Exception ex) when (ex is COMException or ExternalException or InvalidOperationException or FormatException or System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            return null;
        }
    }

    /// <summary>
    /// P3-3-Fix 2: the single pictures of a document selection (Word, a browser) – from <c>HTML Format</c> (local
    /// <c>file:</c> pictures and <c>data:</c> URLs, in the order of the document; Word's second, VML copy of every picture
    /// is left out), otherwise from the RTF (<c>\pict</c> with PNG or JPEG). Nothing is loaded from the network.
    /// <paramref name="described"/> = the data has HTML or RTF at all: then their pictures are the truth (none = the text
    /// had no pictures – the bitmap is only a picture of the text); without either the caller may take the one bitmap.
    /// </summary>
    public static IReadOnlyList<byte[]> DocumentPictures(IDataObject data, out bool described)
    {
        described = false;
        try
        {
            if (data.GetDataPresent(DataFormats.Html, false) && data.GetData(DataFormats.Html, false) is string html && html.Length > 0)
            {
                described = true;
                var fromHtml = HtmlPictures(html);
                if (fromHtml.Count > 0)
                {
                    return fromHtml;
                }
            }

            if (data.GetDataPresent(DataFormats.Rtf, false) && data.GetData(DataFormats.Rtf, false) is string rtf && rtf.Length > 0)
            {
                described = true;
                return RtfPictures(rtf);
            }
        }
        catch (Exception ex) when (ex is COMException or ExternalException or InvalidOperationException or OutOfMemoryException)
        {
            return [];
        }

        return [];
    }

    /// <summary>Pictures of an HTML fragment: <c>&lt;img src&gt;</c> with a local file or a <c>data:</c> URL, in order, each once.</summary>
    internal static IReadOnlyList<byte[]> HtmlPictures(string html)
    {
        var options = System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline;
        var timeout = TimeSpan.FromSeconds(1);

        // Word writes every picture twice: as VML for itself (<!--[if gte vml 1]> … <v:imagedata src=…>) and as <img> for others.
        var plain = System.Text.RegularExpressions.Regex.Replace(html, "<!--\\[if gte vml 1\\]>.*?<!\\[endif\\]-->", "", options, timeout);
        var result = new List<byte[]>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(plain, "<img\\b[^>]*?\\bsrc\\s*=\\s*[\"']([^\"']+)[\"']", options, timeout))
        {
            if (result.Count >= ChatLimits.MaxImages)
            {
                break;
            }

            var source = System.Net.WebUtility.HtmlDecode(match.Groups[1].Value.Trim());
            if (!seen.Add(source))
            {
                continue;
            }

            if (source.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
            {
                var comma = source.IndexOf(',', StringComparison.Ordinal);
                if (comma > 0 && source[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        result.Add(Convert.FromBase64String(source[(comma + 1)..]));
                    }
                    catch (FormatException)
                    {
                        // not a picture after all
                    }
                }

                continue;
            }

            // Only a local picture file (Word's temporary copies) – never the network.
            if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.IsFile && IsImageFile(uri.LocalPath)
                && new FileInfo(uri.LocalPath) is { Exists: true } file && file.Length <= MaxFileBytes)
            {
                try
                {
                    result.Add(File.ReadAllBytes(file.FullName));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // gone or locked – left out
                }
            }
        }

        return result;
    }

    /// <summary>Pictures of RTF: every <c>\pict</c> with <c>\pngblip</c> or <c>\jpegblip</c> (Word's metafile copies are left out), in order.</summary>
    internal static IReadOnlyList<byte[]> RtfPictures(string rtf)
    {
        var result = new List<byte[]>();
        var index = 0;
        while (result.Count < ChatLimits.MaxImages && (index = rtf.IndexOf("\\pict", index, StringComparison.Ordinal)) >= 0)
        {
            index += 5;
            var end = index;
            var isPicture = false;

            // Control words up to the hex data: \pngblip or \jpegblip mark a picture we can use.
            while (end < rtf.Length && !IsHex(rtf[end]))
            {
                if (rtf[end] == '\\')
                {
                    var wordEnd = end + 1;
                    while (wordEnd < rtf.Length && (char.IsLetterOrDigit(rtf[wordEnd]) || rtf[wordEnd] == '-'))
                    {
                        wordEnd++;
                    }

                    var word = rtf[(end + 1)..wordEnd];
                    if (word is "pngblip" or "jpegblip")
                    {
                        isPicture = true;
                    }

                    end = wordEnd;
                    continue;
                }

                if (rtf[end] == '{')
                {
                    // a nested group (e.g. \*\blipuid) – skipped as a whole
                    var depth = 0;
                    do
                    {
                        depth += rtf[end] == '{' ? 1 : rtf[end] == '}' ? -1 : 0;
                        end++;
                    }
                    while (end < rtf.Length && depth > 0);
                    continue;
                }

                if (rtf[end] == '}')
                {
                    break;
                }

                end++;
            }

            var hex = new System.Text.StringBuilder();
            while (end < rtf.Length && rtf[end] != '}')
            {
                if (IsHex(rtf[end]))
                {
                    hex.Append(rtf[end]);
                }

                end++;
            }

            index = end;
            if (isPicture && hex.Length >= 16 && hex.Length % 2 == 0 && hex.Length / 2 <= MaxFileBytes)
            {
                result.Add(Convert.FromHexString(hex.ToString()));
            }
        }

        return result;
    }

    private static bool IsHex(char c) => char.IsAsciiHexDigit(c);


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

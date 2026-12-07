using System.IO.Compression;
using System.Text;

namespace Swash;

/// <summary>Small PNG codec so signature bitmaps do not go through System.Drawing, which is Windows-only under .NET 8.</summary>
public static class PngCodec
{
    private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];

    /// <summary>Encodes an RGBA buffer, top row first, as an 8-bit PNG.</summary>
    public static byte[] Encode(int width, int height, byte[] rgba)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width));
        if (rgba.Length < width * height * 4)
            throw new ArgumentException("RGBA buffer is shorter than width × height × 4.", nameof(rgba));

        var raw = new byte[(width * 4 + 1) * height];
        var source = 0;
        var dest = 0;
        for (var y = 0; y < height; y++)
        {
            raw[dest++] = 0;
            Buffer.BlockCopy(rgba, source, raw, dest, width * 4);
            source += width * 4;
            dest += width * 4;
        }

        using var output = new MemoryStream();
        output.Write(Signature);
        Chunk(output, "IHDR", Header(width, height));
        Chunk(output, "IDAT", Zlib(raw));
        Chunk(output, "IEND", []);
        return output.ToArray();
    }

    /// <summary>Reads the pixel size without keeping the pixels.</summary>
    public static (int Width, int Height) Size(byte[] png)
    {
        var (width, height, _) = Decode(png);
        return (width, height);
    }

    /// <summary>Decodes an 8-bit PNG to straight RGBA, top row first.</summary>
    public static (int Width, int Height, byte[] Rgba) Decode(byte[] png)
    {
        if (png.Length < 8 || !png.AsSpan(0, 8).SequenceEqual(Signature))
            throw new InvalidDataException("Not a PNG.");

        var width = 0;
        var height = 0;
        var bitDepth = 0;
        var colorType = 0;
        var interlace = 0;
        using var idat = new MemoryStream();
        var cursor = 8;
        while (cursor + 8 <= png.Length)
        {
            var length = ReadInt(png, cursor);
            var type = Encoding.ASCII.GetString(png, cursor + 4, 4);
            var data = cursor + 8;
            if (data + length + 4 > png.Length)
                throw new InvalidDataException("PNG chunk is truncated.");

            if (type == "IHDR")
            {
                width = ReadInt(png, data);
                height = ReadInt(png, data + 4);
                bitDepth = png[data + 8];
                colorType = png[data + 9];
                interlace = png[data + 12];
            }
            else if (type == "IDAT")
            {
                idat.Write(png, data, length);
            }
            else if (type == "IEND")
            {
                break;
            }

            cursor = data + length + 4;
        }

        if (width <= 0 || height <= 0)
            throw new InvalidDataException("PNG header is missing.");
        if (bitDepth != 8)
            throw new InvalidDataException($"PNG bit depth {bitDepth} is not supported.");
        if (interlace != 0)
            throw new InvalidDataException("Interlaced PNGs are not supported.");

        var channels = colorType switch
        {
            0 => 1,
            2 => 3,
            6 => 4,
            _ => throw new InvalidDataException($"PNG color type {colorType} is not supported."),
        };

        using var inflated = new MemoryStream();
        using (var zlib = new ZLibStream(new MemoryStream(idat.ToArray()), CompressionMode.Decompress))
            zlib.CopyTo(inflated);

        var samples = Unfilter(inflated.ToArray(), width, height, channels);
        if (channels == 4)
            return (width, height, samples);

        var rgba = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            if (channels == 1)
            {
                var gray = samples[i];
                rgba[i * 4] = gray;
                rgba[i * 4 + 1] = gray;
                rgba[i * 4 + 2] = gray;
            }
            else
            {
                rgba[i * 4] = samples[i * 3];
                rgba[i * 4 + 1] = samples[i * 3 + 1];
                rgba[i * 4 + 2] = samples[i * 3 + 2];
            }

            rgba[i * 4 + 3] = 255;
        }

        return (width, height, rgba);
    }

    /// <summary>Flips the PNG top to bottom. PDF stamps use a bottom-left origin, so some sources need this.</summary>
    public static byte[] FlipVertical(byte[] png)
    {
        var (width, height, rgba) = Decode(png);
        var stride = width * 4;
        var flipped = new byte[rgba.Length];
        for (var y = 0; y < height; y++)
            Buffer.BlockCopy(rgba, y * stride, flipped, (height - 1 - y) * stride, stride);
        return Encode(width, height, flipped);
    }

    private static byte[] Header(int width, int height)
    {
        var header = new byte[13];
        WriteInt(header, 0, width);
        WriteInt(header, 4, height);
        header[8] = 8;
        header[9] = 6;
        return header;
    }

    private static byte[] Zlib(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(data, 0, data.Length);
        return output.ToArray();
    }

    private static void Chunk(Stream stream, string type, byte[] data)
    {
        var length = new byte[4];
        WriteInt(length, 0, data.Length);
        stream.Write(length);
        var typeBytes = Encoding.ASCII.GetBytes(type);
        stream.Write(typeBytes);
        stream.Write(data);
        var crcSource = new byte[4 + data.Length];
        Buffer.BlockCopy(typeBytes, 0, crcSource, 0, 4);
        Buffer.BlockCopy(data, 0, crcSource, 4, data.Length);
        var crc = new byte[4];
        WriteInt(crc, 0, (int)Crc32(crcSource));
        stream.Write(crc);
    }

    private static byte[] Unfilter(byte[] raw, int width, int height, int channels)
    {
        var stride = width * channels;
        var expected = (stride + 1) * height;
        if (raw.Length < expected)
            throw new InvalidDataException("PNG image data is shorter than the header.");

        var output = new byte[stride * height];
        var source = 0;
        for (var y = 0; y < height; y++)
        {
            var filter = raw[source++];
            var row = output.AsSpan(y * stride, stride);
            var previous = y == 0 ? Span<byte>.Empty : output.AsSpan((y - 1) * stride, stride);
            var packed = raw.AsSpan(source, stride);
            source += stride;
            switch (filter)
            {
                case 0:
                    packed.CopyTo(row);
                    break;
                case 1:
                    for (var i = 0; i < stride; i++)
                        row[i] = (byte)(packed[i] + (i >= channels ? row[i - channels] : 0));
                    break;
                case 2:
                    for (var i = 0; i < stride; i++)
                        row[i] = (byte)(packed[i] + (previous.IsEmpty ? 0 : previous[i]));
                    break;
                case 3:
                    for (var i = 0; i < stride; i++)
                    {
                        var left = i >= channels ? row[i - channels] : 0;
                        var up = previous.IsEmpty ? 0 : previous[i];
                        row[i] = (byte)(packed[i] + ((left + up) / 2));
                    }
                    break;
                case 4:
                    for (var i = 0; i < stride; i++)
                    {
                        var left = i >= channels ? row[i - channels] : (byte)0;
                        var up = previous.IsEmpty ? (byte)0 : previous[i];
                        var upperLeft = previous.IsEmpty || i < channels ? (byte)0 : previous[i - channels];
                        row[i] = (byte)(packed[i] + Paeth(left, up, upperLeft));
                    }
                    break;
                default:
                    throw new InvalidDataException($"PNG filter {filter} is not supported.");
            }
        }

        return output;
    }

    private static byte Paeth(byte left, byte up, byte upperLeft)
    {
        var estimate = left + up - upperLeft;
        var leftDistance = Math.Abs(estimate - left);
        var upDistance = Math.Abs(estimate - up);
        var diagonal = Math.Abs(estimate - upperLeft);
        if (leftDistance <= upDistance && leftDistance <= diagonal)
            return left;
        return upDistance <= diagonal ? up : upperLeft;
    }

    private static uint Crc32(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
        }

        return crc ^ 0xFFFFFFFFu;
    }

    private static int ReadInt(byte[] data, int offset) =>
        (data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3];

    private static void WriteInt(byte[] data, int offset, int value)
    {
        data[offset] = (byte)(value >> 24);
        data[offset + 1] = (byte)(value >> 16);
        data[offset + 2] = (byte)(value >> 8);
        data[offset + 3] = (byte)value;
    }
}

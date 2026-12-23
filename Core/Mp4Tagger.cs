using System.Buffers.Binary;
using System.Text;

namespace VideoRenamer.Core;

/// <summary>The file isn't an MP4 this tagger can safely change; it is left exactly as it was.</summary>
public sealed class Mp4TagException(string message) : Exception(message);

/// <summary>
/// Adds poster art (covr) and a title (©nam) to an MP4 without ffmpeg and without touching the audio or video.
///
/// Only the "moov" box (the small index at the start or end of the file) changes. The new moov is appended at the
/// end of the file and the old one is then turned into a "free" box by changing its 4-byte type. The media data
/// never moves, so its chunk offsets stay valid, and at every moment the file is playable: before the last step
/// players read the old moov, after it the new one.
/// </summary>
public static class Mp4Tagger
{
    const int JpegType = 13, PngType = 14, Utf8Type = 1;
    const long MaxMoov = 256L * 1024 * 1024;
    static readonly byte[] NamType = [0xA9, (byte)'n', (byte)'a', (byte)'m'];

    sealed record TopBox(string Type, long Offset, int HeaderSize, long Size, bool ToEof);

    /// <summary>Writes the cover (JPEG or PNG file) and/or title. Throws <see cref="Mp4TagException"/> before changing anything if the file can't be tagged.</summary>
    public static void Write(string file, string? coverFile, string? title)
    {
        byte[]? cover = coverFile != null ? File.ReadAllBytes(coverFile) : null;
        int coverType = 0;
        if (cover != null)
        {
            if (cover.Length > 2 && cover[0] == 0xFF && cover[1] == 0xD8) coverType = JpegType;
            else if (cover.Length > 4 && cover[0] == 0x89 && cover[1] == 'P' && cover[2] == 'N' && cover[3] == 'G') coverType = PngType;
            else throw new Mp4TagException("the poster isn't a JPEG or PNG image");
        }
        if (cover == null && string.IsNullOrWhiteSpace(title)) return;

        using var fs = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 1 << 16);
        var boxes = ReadTopLevel(fs);
        if (boxes.Count == 0 || boxes[0].Type is not ("ftyp" or "free" or "skip" or "wide" or "moov" or "mdat"))
            throw new Mp4TagException("this doesn't look like an MP4 file");
        var moovs = boxes.Where(b => b.Type == "moov").ToList();
        if (moovs.Count != 1) throw new Mp4TagException(moovs.Count == 0 ? "the file has no index (moov)" : "the file has more than one index (moov)");
        if (boxes.Any(b => b.Type is "moof" or "mfra")) throw new Mp4TagException("fragmented MP4 files aren't supported");
        var moov = moovs[0];
        if (moov.Size > MaxMoov) throw new Mp4TagException("the file's index is unusually large");

        // Build the new moov in memory first; nothing on disk changes until it is complete.
        fs.Position = moov.Offset + moov.HeaderSize;
        var payload = new byte[moov.Size - moov.HeaderSize];
        fs.ReadExactly(payload);
        byte[] newMoov = Box("moov", RebuildMoov(payload, cover, coverType, title));

        // The last box may say "to end of file" (size 0); give it an explicit size so the appended moov isn't swallowed.
        var last = boxes[^1];
        if (last.ToEof)
        {
            if (last.HeaderSize != 8 || last.Size > uint.MaxValue)
                throw new Mp4TagException("the file's last section has no recorded size");
            WriteUInt32(fs, last.Offset, (uint)last.Size);
        }

        // 1) append the new moov, 2) retire the old one. Each step leaves a playable file.
        fs.Position = fs.Length;
        fs.Write(newMoov);
        fs.Flush(true);
        fs.Position = moov.Offset + 4;
        fs.Write("free"u8);
        fs.Flush(true);
    }

    // ------------------------------------------------------------------ reading

    static List<TopBox> ReadTopLevel(FileStream fs)
    {
        var list = new List<TopBox>();
        long pos = 0, len = fs.Length;
        Span<byte> h = stackalloc byte[16];
        while (pos < len)
        {
            if (len - pos < 8)
            {
                // A few stray bytes at the very end: harmless only if they're zero padding.
                fs.Position = pos;
                int n = fs.Read(h[..(int)(len - pos)]);
                if (h[..n].IndexOfAnyExcept((byte)0) >= 0) throw new Mp4TagException("the file ends with damaged data");
                break;
            }
            fs.Position = pos;
            fs.ReadExactly(h[..8]);
            long size = BinaryPrimitives.ReadUInt32BigEndian(h);
            string type = Encoding.Latin1.GetString(h.Slice(4, 4));
            int header = 8;
            bool toEof = false;
            if (size == 1)
            {
                if (len - pos < 16) throw new Mp4TagException("the file is damaged");
                fs.ReadExactly(h.Slice(8, 8));
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(h.Slice(8, 8));
                header = 16;
            }
            else if (size == 0) { size = len - pos; toEof = true; }
            if (size < header || pos + size > len) throw new Mp4TagException("the file is damaged or incomplete");
            list.Add(new TopBox(type, pos, header, size, toEof));
            pos += size;
        }
        return list;
    }

    /// <summary>Child boxes of a container payload, each as (type, whole box bytes including header).</summary>
    static List<(string type, byte[] box)> Children(ReadOnlySpan<byte> data)
    {
        var list = new List<(string, byte[])>();
        int pos = 0;
        while (pos < data.Length)
        {
            if (data.Length - pos < 8)
            {
                if (data[pos..].IndexOfAnyExcept((byte)0) >= 0) throw new Mp4TagException("the file's index is damaged");
                break;
            }
            long size = BinaryPrimitives.ReadUInt32BigEndian(data[pos..]);
            if (size == 1)
            {
                if (data.Length - pos < 16) throw new Mp4TagException("the file's index is damaged");
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(data[(pos + 8)..]);
            }
            else if (size == 0) size = data.Length - pos;
            if (size < 8 || pos + size > data.Length)
            {
                // A 32-bit zero terminator ends some QuickTime atom lists.
                if (size == 0 || (data.Length - pos == 4)) break;
                throw new Mp4TagException("the file's index is damaged");
            }
            string type = Encoding.Latin1.GetString(data.Slice(pos + 4, 4));
            list.Add((type, data.Slice(pos, (int)size).ToArray()));
            pos += (int)size;
        }
        return list;
    }

    static ReadOnlySpan<byte> PayloadOf(byte[] box)
    {
        uint s = BinaryPrimitives.ReadUInt32BigEndian(box);
        return box.AsSpan(s == 1 ? 16 : 8);
    }

    // ------------------------------------------------------------------ rebuilding

    static byte[] RebuildMoov(byte[] moovPayload, byte[]? cover, int coverType, string? title)
    {
        var kids = Children(moovPayload);
        int ui = kids.FindIndex(k => k.type == "udta");
        var udtaKids = ui >= 0 ? Children(PayloadOf(kids[ui].box)) : [];

        // The iTunes-style metadata lives in udta/meta (handler "mdir")/ilst.
        int mi = udtaKids.FindIndex(k => k.type == "meta" && IsItunesMeta(k.box));
        byte[] meta = RebuildMeta(mi >= 0 ? udtaKids[mi].box : null, cover, coverType, title);
        if (mi >= 0) udtaKids[mi] = ("meta", meta); else udtaKids.Add(("meta", meta));

        byte[] udta = Box("udta", Concat(udtaKids.Select(k => k.box)));
        if (ui >= 0) kids[ui] = ("udta", udta); else kids.Add(("udta", udta));
        return Concat(kids.Select(k => k.box));
    }

    /// <summary>meta is normally a "full box" (4 bytes of version/flags before its children); QuickTime files sometimes omit them.</summary>
    static (byte[] versionFlags, List<(string type, byte[] box)> kids) ReadMeta(byte[] metaBox)
    {
        var p = PayloadOf(metaBox);
        bool full = p.Length >= 4 && BinaryPrimitives.ReadUInt32BigEndian(p) == 0;
        return full ? (p[..4].ToArray(), Children(p[4..])) : ([], Children(p));
    }

    static bool IsItunesMeta(byte[] metaBox)
    {
        try
        {
            var (_, kids) = ReadMeta(metaBox);
            var hdlr = kids.FirstOrDefault(k => k.type == "hdlr").box;
            if (hdlr == null) return kids.Any(k => k.type == "ilst");
            var p = PayloadOf(hdlr);
            return p.Length >= 12 && Encoding.Latin1.GetString(p.Slice(8, 4)) == "mdir";
        }
        catch (Mp4TagException) { return false; }
    }

    static byte[] RebuildMeta(byte[]? oldMeta, byte[]? cover, int coverType, string? title)
    {
        byte[] vf; List<(string type, byte[] box)> kids;
        if (oldMeta != null) (vf, kids) = ReadMeta(oldMeta);
        else { vf = [0, 0, 0, 0]; kids = []; }

        if (!kids.Any(k => k.type == "hdlr")) kids.Insert(0, ("hdlr", ItunesHandler()));

        int li = kids.FindIndex(k => k.type == "ilst");
        var items = li >= 0 ? Children(PayloadOf(kids[li].box)) : [];
        if (cover != null) items.RemoveAll(i => i.type == "covr");
        bool setTitle = !string.IsNullOrWhiteSpace(title);
        if (setTitle) items.RemoveAll(i => i.box.AsSpan(4, 4).SequenceEqual(NamType));
        if (setTitle) items.Add(("\u00A9nam", Item(NamType, Utf8Type, Encoding.UTF8.GetBytes(title!))));
        if (cover != null) items.Add(("covr", Item("covr"u8.ToArray(), coverType, cover)));

        byte[] ilst = Box("ilst", Concat(items.Select(i => i.box)));
        if (li >= 0) kids[li] = ("ilst", ilst); else kids.Add(("ilst", ilst));
        return Box("meta", Concat([vf, .. kids.Select(k => k.box)]));
    }

    static byte[] ItunesHandler()
    {
        // version/flags, pre_defined, handler "mdir", reserved ("appl" + 8 zero bytes), empty name.
        var p = new byte[25];
        "mdir"u8.CopyTo(p.AsSpan(8));
        "appl"u8.CopyTo(p.AsSpan(12));
        return Box("hdlr", p);
    }

    /// <summary>An ilst item: [item box [data box: type indicator, locale, value]].</summary>
    static byte[] Item(byte[] itemType, int dataType, byte[] value)
    {
        var data = new byte[8 + value.Length];
        BinaryPrimitives.WriteUInt32BigEndian(data, (uint)dataType);
        value.CopyTo(data, 8);
        return Box(itemType, Box("data", data));
    }

    static byte[] Box(string type, byte[] payload) => Box(Encoding.Latin1.GetBytes(type), payload);

    static byte[] Box(byte[] type, byte[] payload)
    {
        long size = 8L + payload.Length;
        if (size > uint.MaxValue) throw new Mp4TagException("the metadata is too large");
        var b = new byte[size];
        BinaryPrimitives.WriteUInt32BigEndian(b, (uint)size);
        type.CopyTo(b, 4);
        payload.CopyTo(b, 8);
        return b;
    }

    static byte[] Concat(IEnumerable<byte[]> parts)
    {
        using var ms = new MemoryStream();
        foreach (var p in parts) ms.Write(p);
        return ms.ToArray();
    }

    static void WriteUInt32(FileStream fs, long offset, uint value)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, value);
        fs.Position = offset;
        fs.Write(b);
        fs.Flush(true);
    }
}

using System.IO;
using System.Runtime.InteropServices;

namespace Nightdeck;

/// <summary>Reads a local audio file's length through the Windows shell (System.Media.Duration).</summary>
static class AudioDuration
{
    [StructLayout(LayoutKind.Sequential)]
    struct PropertyKey
    {
        public Guid FormatId;
        public uint PropertyId;
    }

    // System.Media.Duration, in 100 ns units.
    static PropertyKey _durationKey = new() { FormatId = new Guid("64440490-4C8B-11D1-8B70-080036B11A03"), PropertyId = 3 };

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, IntPtr value);
        void SetValue(ref PropertyKey key, IntPtr value);
        void Commit();
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr bindCtx, uint flags, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);

    [DllImport("ole32.dll")]
    static extern int PropVariantClear(IntPtr value);

    /// <summary>Duration as m:ss or h:mm:ss, or "" when it cannot be read. Read-only; never writes to the file.</summary>
    public static string Read(string path)
    {
        IPropertyStore? store = null;
        IntPtr pv = Marshal.AllocCoTaskMem(24);
        try
        {
            for (int i = 0; i < 24; i++) Marshal.WriteByte(pv, i, 0);
            Guid iid = typeof(IPropertyStore).GUID;
            long units = 0;
            if (SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, 0, ref iid, out store) >= 0 && store.GetValue(ref _durationKey, pv) >= 0)
            {
                ushort vt = (ushort)Marshal.ReadInt16(pv, 0);
                if (vt == 21 || vt == 20) units = Marshal.ReadInt64(pv, 8); // VT_UI8 / VT_I8
            }
            // Windows has no duration property handler for AIFF and .alac, so read those headers.
            return units > 0 ? Format(TimeSpan.FromTicks(units)) : Format(TimeSpan.FromSeconds(ReadHeaderSeconds(path)));
        }
        catch
        {
            return "";
        }
        finally
        {
            PropVariantClear(pv);
            Marshal.FreeCoTaskMem(pv);
            if (store != null) Marshal.ReleaseComObject(store);
        }
    }

    static double ReadHeaderSeconds(string path)
    {
        using var f = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new BinaryReader(f);
        if (f.Length < 12) return 0;
        byte[] head = r.ReadBytes(12);
        string tag = System.Text.Encoding.ASCII.GetString(head, 0, 4);
        if (tag == "FORM")
        {
            string kind = System.Text.Encoding.ASCII.GetString(head, 8, 4);
            if (kind != "AIFF" && kind != "AIFC") return 0;
            while (f.Position + 8 <= f.Length)
            {
                string id = System.Text.Encoding.ASCII.GetString(r.ReadBytes(4));
                uint size = ReadUInt(r, true);
                long next = f.Position + size + (size & 1);
                if (id == "COMM" && size >= 18)
                {
                    r.ReadBytes(2);
                    uint frames = ReadUInt(r, true);
                    r.ReadBytes(2);
                    int exp = (r.ReadByte() << 8) | r.ReadByte();
                    ulong mant = ((ulong)ReadUInt(r, true) << 32) | ReadUInt(r, true);
                    double rate = mant * Math.Pow(2, (exp & 0x7FFF) - 16383 - 63);
                    return rate > 0 ? frames / rate : 0;
                }
                f.Position = next;
            }
            return 0;
        }
        if (System.Text.Encoding.ASCII.GetString(head, 4, 4) == "ftyp")
            return Mp4Seconds(f, r, 0, f.Length);
        return 0;
    }

    static double Mp4Seconds(FileStream f, BinaryReader r, long start, long end)
    {
        f.Position = start;
        while (f.Position + 8 <= end)
        {
            long pos = f.Position;
            long size = ReadUInt(r, true);
            string id = System.Text.Encoding.ASCII.GetString(r.ReadBytes(4));
            int header = 8;
            if (size == 1) { size = (long)(((ulong)ReadUInt(r, true) << 32) | ReadUInt(r, true)); header = 16; }
            else if (size == 0) size = end - pos;
            if (size < header) return 0;
            if (id == "moov") return Mp4Seconds(f, r, pos + header, pos + size);
            if (id == "mvhd")
            {
                int version = r.ReadByte();
                f.Position = pos + header + (version == 1 ? 20 : 12);
                uint scale = ReadUInt(r, true);
                long duration = version == 1 ? (long)(((ulong)ReadUInt(r, true) << 32) | ReadUInt(r, true)) : ReadUInt(r, true);
                return scale > 0 ? (double)duration / scale : 0;
            }
            f.Position = pos + size;
        }
        return 0;
    }

    static uint ReadUInt(BinaryReader r, bool bigEndian)
    {
        byte[] b = r.ReadBytes(4);
        return bigEndian
            ? (uint)((b[0] << 24) | (b[1] << 16) | (b[2] << 8) | b[3])
            : (uint)(b[0] | (b[1] << 8) | (b[2] << 16) | (b[3] << 24));
    }
    public static string Format(TimeSpan d)
    {
        long total = (long)Math.Round(d.TotalSeconds, MidpointRounding.AwayFromZero);
        if (total <= 0) return "";
        long h = total / 3600, m = total % 3600 / 60, s = total % 60;
        return h > 0 ? $"{h}:{m:00}:{s:00}" : $"{m}:{s:00}";
    }
}

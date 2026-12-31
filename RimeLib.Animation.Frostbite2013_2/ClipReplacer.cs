using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using RimeLib.Animation.EA.GenericData;
using RimeLib.IO;
using RimeLib.IO.Conversion;
using Rimelib.Animation.Frostbite2_0.Frostbite;

namespace RimeLib.Animation.Frostbite2013_2;

/// <summary>
/// Replaces the keys of clips in the bank that an AntStateAsset streams. The clips keep their GUIDs, their channels and
/// their number of keys, so everything that plays them stays as it is.
/// </summary>
/// <remarks>
/// Such a bank is [u32 packaging][header][GenericData stream]. The header's first word, big-endian, is its size, and the
/// word at 16 the memory that the game reserves for the objects.
/// </remarks>
public static class ClipReplacer
{
    private const int c_Header = 4;
    private const int c_ObjectMemory = c_Header + 16;
    private const int c_BlobHeader = 16;

    /// <summary>
    /// The bank with other keys for the clips with these GUIDs. The values are [key][channel], as
    /// <see cref="ClipSampler.Keys"/> gives them: rotations, then vectors, then floats.
    /// </summary>
    public static byte[] Replace(byte[] p_Bank, IReadOnlyDictionary<Guid, Vector4[][]> p_Clips)
    {
        if (p_Bank.Length < c_ObjectMemory + 4)
            throw new InvalidDataException("The bank is too short for its header.");

        var s_HeaderEnd = c_Header + (long)BinaryPrimitives.ReadUInt32BigEndian(p_Bank.AsSpan(c_Header));
        if (s_HeaderEnd < c_ObjectMemory + 4 || s_HeaderEnd > p_Bank.Length)
            throw new InvalidDataException("The bank has no header of a streamed bank.");

        var s_Start = (int)s_HeaderEnd;
        var s_Archive = new Archive();
        using (var s_Reader = new RimeReader(new MemoryStream(p_Bank, s_Start, p_Bank.Length - s_Start), Endianness.BigEndian, false))
            s_Archive.Deserialize(s_Reader);

        foreach (var (s_Id, s_Keys) in p_Clips)
        {
            var s_Clip = s_Archive.Objects.SingleOrDefault(p_Object => p_Object.Has("__guid") && p_Object["__guid"] is Guid s_Guid && s_Guid == s_Id)
                ?? throw new InvalidDataException($"The bank has no clip {s_Id}.");
            SetKeys(s_Clip, s_Keys);
        }

        // The game unpacks one blob at a time, into memory that has to have room for one that doesn't get smaller.
        var s_Sizes = s_Archive.Objects.Select(p_Object => new DataBlob(s_Archive.Reflection!, p_Object).ToBlob(s_Archive.BigEndian).Data.Length + c_BlobHeader).ToList();
        s_Archive.SizeOfLargestBlock = (uint)(s_Sizes.Max() * 10L / 9 + 142);

        using var s_Stream = new MemoryStream();
        using (var s_Writer = new RimeWriter(s_Stream, Endianness.BigEndian, true))
        {
            s_Writer.Write(p_Bank.AsSpan(0, s_Start).ToArray());
            s_Archive.Serialize(s_Writer);
        }

        var s_Result = s_Stream.ToArray();
        // Objects take less memory than their blobs.
        BinaryPrimitives.WriteUInt32BigEndian(s_Result.AsSpan(c_ObjectMemory), (uint)s_Sizes.Sum());
        return s_Result;
    }

    private static void SetKeys(Instance p_Record, Vector4[][] p_Keys)
    {
        var s_Clip = ClipRecord.Read(p_Record);
        var (s_Times, s_Values, s_Rotations, s_Vectors) = ClipSampler.Keys(s_Clip);
        var s_Channels = s_Values[0].Length;

        if (p_Keys.Length != s_Values.Length || p_Keys.Any(p_Key => p_Key.Length != s_Channels))
            throw new InvalidDataException($"{p_Record} needs {s_Values.Length} keys with {s_Channels} channels.");

        if (p_Keys.Any(p_Key => p_Key.Any(p_Value => !float.IsFinite(p_Value.X + p_Value.Y + p_Value.Z + p_Value.W))))
            throw new InvalidDataException($"{p_Record} got a value that is not a finite number.");

        ClipWriter.Write(s_Clip, s_Times, p_Keys, s_Rotations, s_Vectors);
        ClipRecord.Write(s_Clip, p_Record);
    }
}

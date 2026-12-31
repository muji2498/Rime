using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using RimeLib.Animation.EA.GenericData;
using RimeLib.Animation.Frostbite2_0;
using RimeLib.Animation.Frostbite2013_2;
using RimeLib.IO;
using RimeLib.IO.Conversion;
using Rimelib.Animation.Frostbite2_0.Frostbite;
using Xunit;

namespace RimeLib.Tests.Animation;

/// <summary>Other keys for the clips of a streamed bank with a frame, a raw clip and a DCT clip, each with one rotation and one position.</summary>
public class ClipReplacerTest
{
    private const int c_HeaderSize = 56;
    private const int c_KeyCount = 11;

    private static readonly Guid s_Frame = new("00000001-0000-0000-0000-000000000001");
    private static readonly Guid s_Raw = new("00000001-0000-0000-0000-000000000002");
    private static readonly Guid s_Dct = new("00000001-0000-0000-0000-000000000003");

    private static byte[] MakeBank()
    {
        var s_Layouts = AntLayouts.Create();
        Instance Clip(ant.AnimationAsset p_Clip, Guid p_Id, int p_KeyCount)
        {
            ClipWriter.Write(p_Clip, Enumerable.Range(0, p_KeyCount).Select(p_Key => (float)p_Key).ToArray(), Still(p_KeyCount), 1, 1);
            var s_Layout = s_Layouts[p_Clip.GetType().Name];
            var s_Record = Instance.Create(s_Layout);
            s_Record["__base"] = Instance.Create(s_Layouts["AnimationAsset"]);
            s_Record["__guid"] = p_Id;
            ClipRecord.Write(p_Clip, s_Record);
            // As this engine stores a true bool.
            ((Instance)s_Record["__base"]!)["Additive"] = (byte)1;
            return s_Record;
        }

        var s_Objects = new List<Instance>
        {
            Clip(new ant.FrameAnimationAsset(), s_Frame, 1),
            Clip(new ant.RawAnimationAsset(), s_Raw, c_KeyCount),
            Clip(new ant.DctAnimationAsset { QuantizeMultBlock = 4096, QuantizeMultSubblock = 1 }, s_Dct, c_KeyCount),
        };

        using var s_Stream = new MemoryStream();
        using (var s_Writer = new RimeWriter(s_Stream, Endianness.BigEndian, true))
        {
            var s_Header = Enumerable.Range(0, 4 + c_HeaderSize).Select(p_Index => (byte)p_Index).ToArray();
            BinaryPrimitives.WriteUInt32BigEndian(s_Header.AsSpan(4), c_HeaderSize);
            s_Writer.Write(s_Header);
            new Archive { BigEndian = true, Objects = s_Objects, Reflection = Reflection.Gather(s_Objects.Select(p_Object => p_Object.Layout).Append(s_Layouts["AnimationAsset"])) }.Serialize(s_Writer);
        }

        return s_Stream.ToArray();
    }

    private static Archive Read(byte[] p_Bank)
    {
        using var s_Reader = new RimeReader(new MemoryStream(p_Bank, 4 + c_HeaderSize, p_Bank.Length - 4 - c_HeaderSize), Endianness.BigEndian);
        var s_Archive = new Archive();
        s_Archive.Deserialize(s_Reader);
        return s_Archive;
    }

    private static Vector4[][] Keys(int p_Count) => Enumerable.Range(0, p_Count).Select(p_Key =>
    {
        var s_Turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.1f * p_Key);
        return new[] { new Vector4(s_Turn.X, s_Turn.Y, s_Turn.Z, s_Turn.W), new Vector4(0.02f * p_Key, 0.5f, -0.3f, 0) };
    }).ToArray();

    private static Vector4[][] Still(int p_Count) => Enumerable.Range(0, p_Count).Select(_ => new[] { new Vector4(0, 0, 0, 1), Vector4.Zero }).ToArray();

    private static byte[] Replace(byte[] p_Bank, Guid p_Clip, Vector4[][] p_Keys) =>
        ClipReplacer.Replace(p_Bank, new Dictionary<Guid, Vector4[][]> { [p_Clip] = p_Keys });

    private static IEnumerable<float> Numbers(Vector4[][] p_Keys) =>
        p_Keys.SelectMany(p_Key => p_Key).SelectMany(p_Value => new[] { p_Value.X, p_Value.Y, p_Value.Z, p_Value.W });

    [Theory]
    [InlineData(0, 1, 0)]
    [InlineData(1, c_KeyCount, 0)]
    [InlineData(2, c_KeyCount, 0.002f)]
    public void The_clip_has_the_keys(int p_Clip, int p_KeyCount, float p_Tolerance)
    {
        var s_Id = new[] { s_Frame, s_Raw, s_Dct }[p_Clip];
        var s_Record = Read(Replace(MakeBank(), s_Id, Keys(p_KeyCount))).Objects[p_Clip];
        var s_Values = ClipSampler.Keys(ClipRecord.Read(s_Record)).Values;

        Assert.Equal(s_Id, s_Record["__guid"]);
        Assert.Equal(p_KeyCount, s_Values.Length);
        Assert.Equal((byte)1, ((Instance)s_Record["__base"]!)["Additive"]);
        foreach (var (s_Expected, s_Actual) in Numbers(Keys(p_KeyCount)).Zip(Numbers(s_Values)))
            Assert.InRange(s_Actual, s_Expected - p_Tolerance, s_Expected + p_Tolerance);
    }

    [Fact]
    public void Leaves_the_other_objects_and_the_rest_of_the_header()
    {
        var s_Bank = MakeBank();
        var s_Result = Replace(s_Bank, s_Dct, Keys(c_KeyCount));
        var (s_Before, s_After) = (Read(s_Bank), Read(s_Result));

        for (var i = 0; i < 2; i++)
            Assert.Equal(new DataBlob(s_Before.Reflection!, s_Before.Objects[i]).ToBlob(true).Data, new DataBlob(s_After.Reflection!, s_After.Objects[i]).ToBlob(true).Data);

        Assert.Equal(s_Bank[..20], s_Result[..20]);
        Assert.Equal(s_Bank[24..(4 + c_HeaderSize)], s_Result[24..(4 + c_HeaderSize)]);
    }

    [Fact]
    public void Reserves_memory_for_all_objects_and_the_largest_one()
    {
        var s_Result = Replace(MakeBank(), s_Raw, Keys(c_KeyCount));
        var s_Archive = Read(s_Result);
        var s_Sizes = s_Archive.Objects.Select(p_Object => new DataBlob(s_Archive.Reflection!, p_Object).ToBlob(true).Data.Length).ToList();

        Assert.True(BinaryPrimitives.ReadUInt32BigEndian(s_Result.AsSpan(20)) >= s_Sizes.Sum());
        Assert.True(s_Archive.SizeOfLargestBlock > s_Sizes.Max());
    }

    [Fact]
    public void Refuses_what_does_not_fit_the_clip()
    {
        var s_Bank = MakeBank();
        var s_Infinite = Keys(1);
        s_Infinite[0][0].X = float.PositiveInfinity;

        Assert.Throws<InvalidDataException>(() => Replace(s_Bank, Guid.NewGuid(), Keys(1)));
        Assert.Throws<InvalidDataException>(() => Replace(s_Bank, s_Raw, Keys(c_KeyCount - 1)));
        Assert.Throws<InvalidDataException>(() => Replace(s_Bank, s_Dct, Keys(c_KeyCount).Select(p_Key => p_Key[..1]).ToArray()));
        Assert.Throws<InvalidDataException>(() => Replace(s_Bank, s_Frame, s_Infinite));
        Assert.Throws<InvalidDataException>(() => Replace(s_Bank[..40], s_Frame, Keys(1)));
    }
}

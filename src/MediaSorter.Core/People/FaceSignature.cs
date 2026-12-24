using System.Numerics.Tensors;

namespace MediaSorter.Core.People;

public static class FaceSignature
{
    public const int Length = 128;

    public static byte[] Pack(ReadOnlySpan<float> direction)
    {
        float scale = ScaleOf(direction);
        var packed = new byte[Length];
        for (int i = 0; i < Length; i++)
            packed[i] = (byte)(sbyte)MathF.Round(direction[i] * scale);
        return packed;
    }

    private static float ScaleOf(ReadOnlySpan<float> direction)
    {
        float largest = 0;
        foreach (var value in direction)
            largest = Math.Max(largest, Math.Abs(value));
        return largest > 0 ? sbyte.MaxValue / largest : 0;
    }

    public static float[] Unpack(ReadOnlySpan<byte> packed)
    {
        var direction = new float[Length];
        for (int i = 0; i < Length; i++)
            direction[i] = (sbyte)packed[i];
        float length = TensorPrimitives.Norm(direction);
        if (length > 0)
            TensorPrimitives.Divide(direction, length, direction);
        return direction;
    }
}

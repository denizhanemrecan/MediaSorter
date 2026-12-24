namespace MediaSorter.Core.People;

public sealed record FaceArea(float Left, float Top, float Width, float Height)
{
    public float CenterX => Left + Width / 2;
    public float CenterY => Top + Height / 2;
    public float Size => Width * Height;
}

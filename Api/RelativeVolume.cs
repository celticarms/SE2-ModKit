namespace SE2ML;

internal sealed class RelativeVolume(string path)
{
    internal string Path => path;
    internal float Original { get; private set; }
    private float? last;
    internal bool Owns(float value) => last == value;
    internal void Confirm(float measured) => last = measured;
    internal float Apply(float current, float factor)
    {
        if (!Owns(current)) Original = current;
        float target = Original * factor;
        last = target;
        return target;
    }
}

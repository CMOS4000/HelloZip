namespace HelloZip;

public sealed record Choice(string Label, string Value)
{
    public override string ToString() => Label;
}

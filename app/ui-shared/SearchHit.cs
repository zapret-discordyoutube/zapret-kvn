namespace Kvn.Ui;
/// One row of the global-search popup.
public sealed class SearchHit
{
    public string Title { get; init; } = ""; public string Sub { get; init; } = ""; public string Glyph { get; init; } = "\uE721"; public string Right { get; init; } = "";
    public string FlagCode { get; init; } = "";
    public bool HasFlag => Kvn.Core.Flags.File(FlagCode) != null;
    public Action? Run { get; init; }
    public override string ToString() => Title;
}
